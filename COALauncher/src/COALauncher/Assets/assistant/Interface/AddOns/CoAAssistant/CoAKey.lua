-- CoAKey.lua (CoAAssistant)
-- COA 键位与宏管理器：
--   1. 按当前职业 ID（UnitClass 第三返回值，COA 自定义职业 12..32）把 COA_KEYDATA 里的技能绑定到单修饰键
--   2. 绑定前检查冲突：已有键位（非本插件旧绑定）绝不覆盖，自动顺延到下一个空闲键
--   3. 实际使用的键位写入 SavedVariables 的 CoAAssistantDB.bindings，同时 SaveBindings 落盘
--      （外部引擎直接读取 bindings-cache.wtf 得到真实键位）

local COA_MACRO_ICON = 132261
local COA_MARK = "#coaassistantflag"

local COA_TIERS = { "ALT-", "CTRL-", "SHIFT-" }
-- 不用 W/A/S/D/Q/E 作基础键：它们是默认移动/平移键，发组合键时按下/抬起基础键会打断
-- 玩家按住移动键（例如 ALT-A/CTRL-D 技能键会打断移动/平移）
local COA_BASE_KEYS = {
    "B", "C", "F", "G", "H", "I", "J", "K", "L", "M",
    "N", "O", "P", "R", "T", "U", "V", "X", "Y", "Z",
    "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
    "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
}
local COA_BANNED = { ["ALT-F4"] = true }
local COA_UNSAFE_BASE = { W = true, A = true, S = true, D = true, Q = true, E = true }

local function coa_ensure_db()
    if type(CoAAssistantDB) ~= "table" then
        CoAAssistantDB = {}
    end
    return CoAAssistantDB
end

local function coa_unsafe_key(k)
    local parts = {}
    for part in string.gmatch(string.upper(tostring(k or "")), "[^-]+") do
        parts[#parts + 1] = part
    end
    local base = parts[#parts] or ""
    return COA_UNSAFE_BASE[base] == true
end

local function coa_class_index()
    local _, _eng, cid = UnitClass("player")
    return tonumber(cid) or 0
end

local function coa_action(key)
    if type(GetBindingAction) == "function" then
        local ok, act = pcall(GetBindingAction, key)
        if ok then return act or "" end
    end
    return ""
end

-- 当前职业宏体（统一带上插件标记）
local function coa_macro_body(e)
    local body = e.body or ""
    if not string.find(body, COA_MARK, 1, true) then
        body = COA_MARK .. "\n" .. body
    end
    return body
end

-- 原地确保单个宏存在且内容最新：已有宏只用 EditMacro 更新，保留宏索引
local function coa_ensure_macro_entry(e)
    local name = e.name
    if not name or name == "" then return "failed", 0 end
    local body = coa_macro_body(e)
    local idx = GetMacroIndexByName(name)
    if idx == 0 then
        local nGlobal, nChar = GetNumMacros()
        local isChar = (nChar < 18)
        if isChar or nGlobal < 36 then
            local okc, r = pcall(CreateMacro, name, COA_MACRO_ICON, body, isChar)
            if okc and type(r) == "number" and r ~= 0 then
                return "created", r
            end
        end
        return "failed", 0
    end
    local ok1, nm, icon, oldbody = pcall(GetMacroInfo, idx)
    if ok1 and type(oldbody) == "string" and oldbody ~= body then
        local oke = pcall(EditMacro, idx, name, COA_MACRO_ICON, body)
        if oke then return "updated", idx end
        return "failed", idx
    end
    return "existed", idx
end

local function coa_ensure_macros(entries)
    local created, updated, existed, failed = 0, 0, 0, 0
    for _, e in ipairs(entries) do
        if e.kind == "macro" and e.name and e.name ~= "" then
            local st = coa_ensure_macro_entry(e)
            if st == "created" then created = created + 1
            elseif st == "updated" then updated = updated + 1
            elseif st == "existed" then existed = existed + 1
            else failed = failed + 1 end
        end
    end
    return created, updated, existed, failed
end

local function coa_bound_keys(action)
    local keys = {}
    if type(GetBindingKey) == "function" then
        local ok, k1, k2 = pcall(GetBindingKey, action)
        if ok then
            if type(k1) == "string" and k1 ~= "" then keys[#keys + 1] = string.upper(k1) end
            if type(k2) == "string" and k2 ~= "" then keys[#keys + 1] = string.upper(k2) end
        end
    end
    return keys
end

local function coa_clear_duplicate_binds(target_action, chosen)
    if type(SetBinding) ~= "function" then return end
    for _, k in ipairs(coa_bound_keys(target_action)) do
        if k ~= chosen and coa_action(k) == target_action then
            pcall(SetBinding, k, "")
        end
    end
end

local function coa_our_macro_actions()
    local out = {}
    if type(GetMacroInfo) == "function" then
        for i = 1, 54 do
            local ok, name, _icon, body = pcall(GetMacroInfo, i)
            if ok and type(name) == "string" and name ~= "" and type(body) == "string"
                    and string.find(body, COA_MARK, 1, true) then
                out[string.upper("MACRO " .. name)] = true
            end
        end
    end
    return out
end

local function coa_reclaimable(act, target_action, other_actions)
    if act == "" then return true end
    if act == target_action then return true end
    if other_actions and other_actions[string.upper(act)] then return true end
    return false
end

local function coa_candidates(preferred)
    local list = {}
    if preferred and not COA_BANNED[preferred] and not coa_unsafe_key(preferred) then
        list[#list + 1] = preferred
    end
    for _, tier in ipairs(COA_TIERS) do
        for _, base in ipairs(COA_BASE_KEYS) do
            local k = tier .. base
            if not COA_BANNED[k] and k ~= preferred then
                list[#list + 1] = k
            end
        end
    end
    return list
end

local function coa_in_combat()
    if type(InCombatLockdown) == "function" then
        local ok, r = pcall(InCombatLockdown)
        if ok and r then return true end
    end
    if type(UnitAffectingCombat) == "function" then
        local ok, r = pcall(UnitAffectingCombat, "player")
        if ok and r then return true end
    end
    return false
end

-- 清理本插件旧版本/旧职业遗留的宏绑定与技能绑定（只清确属本插件动作，不动用户自己的键位）
local function coa_cleanup_stale_bindings(keep, known_actions)
    if type(GetNumBindings) ~= "function" or type(GetBinding) ~= "function" then return 0 end
    local our_actions = coa_our_macro_actions()
    if type(COA_KEYDATA) == "table" then
        for _, cdata in pairs(COA_KEYDATA) do
            if type(cdata) == "table" and type(cdata.entries) == "table" then
                for _, oe in ipairs(cdata.entries) do
                    if oe.kind == "spell" and oe.name and oe.name ~= "" then
                        our_actions[string.upper("SPELL " .. tostring(oe.name))] = true
                    elseif oe.kind == "macro" and oe.name and oe.name ~= "" then
                        our_actions[string.upper("MACRO " .. tostring(oe.name))] = true
                    end
                end
            end
        end
    end
    if type(known_actions) == "table" then
        for act in pairs(known_actions) do
            our_actions[string.upper(tostring(act))] = true
        end
    end
    local to_clear = {}
    local n = tonumber(GetNumBindings()) or 0
    for i = 1, n do
        local ok, r1, r2, r3, r4 = pcall(GetBinding, i)
        if ok then
            local vals = { r1, r2, r3, r4 }
            local action = nil
            for j = 1, #vals do
                local v = vals[j]
                if type(v) == "string" and our_actions[string.upper(v)] then
                    action = v
                end
            end
            if action and not keep[string.upper(action)] then
                for j = 1, #vals do
                    local v = vals[j]
                    if type(v) == "string" and v ~= "" and v ~= action and not string.find(v, " ", 1, true) then
                        to_clear[#to_clear + 1] = v
                    end
                end
            end
        end
    end
    local cleared = {}
    for _, k in ipairs(to_clear) do
        if not cleared[k] then
            cleared[k] = true
            pcall(SetBinding, k, "")
        end
    end
    return #to_clear
end

-- 同一英文技能名的不同 rank 可能有不同中文名；生成器给出按 spellLevel 升序排好的候选 ID，
-- 这里取“已学会的最高 rank”的真实 GetSpellInfo 名字再绑定。
local function coa_resolve_spell_name(e)
    local ids = e.ids
    if type(ids) == "table" and type(IsSpellKnown) == "function" then
        local chosen
        for _, sid in ipairs(ids) do
            local ok, known = pcall(IsSpellKnown, sid)
            if ok and known then chosen = sid end
        end
        if chosen then
            local ok, nm = pcall(GetSpellInfo, chosen)
            if ok and type(nm) == "string" and nm ~= "" then
                return nm, chosen
            end
        end
    end
    return e.name, nil
end

function CoASetClassBindings()
    local db = coa_ensure_db()
    if type(COA_KEYDATA) ~= "table" then
        print("|cffff3333[CoAAssistant]|r COA_KEYDATA missing")
        return 0, 0, 0, 1
    end
    if coa_in_combat() then
        db.pending_rebind = true
        print("|cffffcc00[CoAAssistant]|r 当前在战斗中，键位重绑已延后到脱战后自动执行")
        return 0, 0, 0, 1
    end
    db.pending_rebind = false
    local cidx = coa_class_index()
    local data = COA_KEYDATA[cidx]
    if not data then
        print(string.format("|cffff3333[CoAAssistant]|r no key data for class %d", cidx))
        return 0, 0, 0, 1
    end

    -- 先回收本插件上次记录的绑定键位
    if type(db.bindings) == "table" then
        for _, rec in ipairs(db.bindings) do
            if rec.key then
                local act = coa_action(rec.key)
                if rec.kind == "macro" and rec.macro and act == "MACRO " .. tostring(rec.macro) then
                    pcall(SetBinding, rec.key, "")
                elseif rec.kind == "spell" and type(rec.name) == "string" and act == "SPELL " .. rec.name then
                    pcall(SetBinding, rec.key, "")
                end
            end
        end
    end

    local entries = data.entries or {}
    local prev_owned = {}
    if type(db.bindings) == "table" then
        for _, rec in ipairs(db.bindings) do
            if type(rec) == "table" and rec.status == "ok" and type(rec.key) == "string" and rec.key ~= "" then
                local act = nil
                if rec.kind == "macro" and rec.name then act = "MACRO " .. tostring(rec.name)
                elseif rec.kind == "spell" and rec.name then act = "SPELL " .. tostring(rec.name) end
                if act then prev_owned[string.upper(rec.key)] = string.upper(act) end
            end
        end
    end

    local other_actions = coa_our_macro_actions()
    if type(COA_KEYDATA) == "table" then
        for idx, cdata in pairs(COA_KEYDATA) do
            if idx ~= cidx and type(cdata) == "table" and type(cdata.entries) == "table" then
                for _, oe in ipairs(cdata.entries) do
                    if oe.kind == "spell" and oe.name then
                        other_actions[string.upper("SPELL " .. tostring(oe.name))] = true
                    elseif oe.kind == "macro" and oe.name then
                        other_actions[string.upper("MACRO " .. tostring(oe.name))] = true
                    end
                end
            end
        end
    end
    local used = {}
    local record = {}
    local ok_n, fail_n, created, updated, existed, moved, kept = 0, 0, 0, 0, 0, 0, 0

    local ensure_fail
    created, updated, existed, ensure_fail = coa_ensure_macros(entries)

    for _, e in ipairs(entries) do
        local act_name = e.name
        local act_sid = nil
        if e.kind == "spell" then
            act_name, act_sid = coa_resolve_spell_name(e)
        end
        local target_action = ""
        if e.kind == "macro" then
            target_action = "MACRO " .. tostring(e.name)
        elseif e.kind == "spell" then
            target_action = "SPELL " .. tostring(act_name)
        end

        local chosen = nil
        if e.kind == "macro" or e.kind == "spell" then
            local cands = coa_candidates(e.key)
            for _, k in ipairs(cands) do
                if not used[k] then
                    local act = coa_action(k)
                    local prev = prev_owned[string.upper(k)]
                    local ours = prev and (string.upper(act) == prev or act == ""
                        or other_actions[string.upper(act)])
                    if ours or coa_reclaimable(act, target_action, other_actions) then
                        chosen = k
                        break
                    end
                end
            end
        end

        local status = "skip"
        if chosen then
            if chosen ~= e.key then moved = moved + 1 else kept = kept + 1 end
            if e.kind == "macro" then
                if GetMacroIndexByName(e.name) ~= 0 then
                    pcall(SetBindingMacro, chosen, e.name)
                    if coa_action(chosen) ~= target_action then
                        pcall(SetBindingMacro, e.name, chosen) -- 兼容旧参数顺序
                    end
                    if coa_action(chosen) == target_action then
                        used[chosen] = true
                        status = "ok"
                        ok_n = ok_n + 1
                        coa_clear_duplicate_binds(target_action, chosen)
                    else
                        status = "bind_failed"
                        fail_n = fail_n + 1
                    end
                else
                    status = "macro_failed"
                    fail_n = fail_n + 1
                end
            else
                pcall(SetBindingSpell, chosen, act_name)
                if coa_action(chosen) ~= target_action then
                    pcall(SetBindingSpell, act_name, chosen) -- 兼容旧参数顺序
                end
                if coa_action(chosen) == target_action then
                    used[chosen] = true
                    status = "ok"
                    ok_n = ok_n + 1
                    coa_clear_duplicate_binds(target_action, chosen)
                else
                    status = "bind_failed"
                    fail_n = fail_n + 1
                end
            end
        else
            status = (e.kind == "none") and "none" or "no_free_key"
            if status == "no_free_key" then fail_n = fail_n + 1 end
        end

        record[#record + 1] = {
            kind = e.kind,
            name = act_name,
            canonical = e.name,
            spell_id = act_sid,
            macro = (e.kind == "macro") and e.name or nil,
            want = e.key,
            key = chosen,
            status = status,
        }
    end

    local keep_actions = {}
    for _, rec in ipairs(record) do
        if rec.name and rec.name ~= "" then
            if rec.kind == "macro" then
                keep_actions[string.upper("MACRO " .. tostring(rec.name))] = true
            elseif rec.kind == "spell" then
                keep_actions[string.upper("SPELL " .. tostring(rec.name))] = true
            end
        end
    end
    local prev_actions = {}
    for _, act in pairs(prev_owned) do prev_actions[act] = true end
    local stale_cleared = coa_cleanup_stale_bindings(keep_actions, prev_actions)

    if type(SaveBindings) == "function" and type(GetCurrentBindingSet) == "function" then
        pcall(SaveBindings, GetCurrentBindingSet())
    end

    db.bindings = record
    db.bind_meta = {
        class_index = cidx,
        class_name = data.name,
        entries = #entries,
        ok = ok_n,
        fail = fail_n,
        created = created,
        updated = updated,
        existed = existed,
        macro_failed = ensure_fail or 0,
        moved = moved,
        kept = kept,
        stale_cleared = stale_cleared,
    }
    CoAAssistantLastBind = db.bind_meta
    print(string.format("|cff33ff99[CoAAssistant]|r bind ok=%d fail=%d macro(created=%d updated=%d existed=%d) kept=%d moved=%d stale=%d class=%s entries=%d",
        ok_n, fail_n, created, updated, existed, kept, moved, stale_cleared, tostring(data.cn or data.name), #entries))
    return created, updated, existed, fail_n
end

-- ---- 动作条键位导出（供桌面端键位同步学习拖到动作条上的技能） ----
local COA_ACTIONBAR_BARS = {
    { frame = "ActionButton", cmd = "ACTIONBUTTON", page_base = 0 },
    { frame = "MultiBarBottomLeftButton", cmd = "MULTIACTIONBAR1BUTTON", page_base = 60 },
    { frame = "MultiBarBottomRightButton", cmd = "MULTIACTIONBAR2BUTTON", page_base = 48 },
    { frame = "MultiBarRightButton", cmd = "MULTIACTIONBAR3BUTTON", page_base = 36 },
    { frame = "MultiBarLeftButton", cmd = "MULTIACTIONBAR4BUTTON", page_base = 24 },
}

local function coa_actionbar_record(slot)
    if type(GetActionInfo) ~= "function" then return nil end
    local ok, atype, id, sub, spellId = pcall(GetActionInfo, slot)
    if not ok or type(atype) ~= "string" then return nil end
    if atype == "spell" then
        local nm, sid = nil, spellId or id
        if type(sid) == "number" and type(GetSpellInfo) == "function" then
            local ok2, n = pcall(GetSpellInfo, sid)
            if ok2 and type(n) == "string" and n ~= "" then nm = n end
        elseif type(sid) == "string" and sid ~= "" then
            nm = sid
        end
        if not nm and type(id) == "string" and id ~= "" then nm = id end
        if nm then return "spell", nm end
    elseif atype == "macro" then
        local mname, spname = nil, nil
        if type(GetMacroInfo) == "function" then
            local ok3, n = pcall(GetMacroInfo, id)
            if ok3 and type(n) == "string" and n ~= "" then mname = n end
        end
        if not mname and type(GetActionText) == "function" then
            local ok4, t = pcall(GetActionText, slot)
            if ok4 and type(t) == "string" and t ~= "" then mname = t end
        end
        if type(GetMacroSpell) == "function" then
            local ok5, sn = pcall(GetMacroSpell, id)
            if ok5 and type(sn) == "string" and sn ~= "" then spname = sn end
        end
        if mname or spname then return "macro", mname, spname end
    end
    return nil
end

local function coa_actionbar_add(map, key, kind, name)
    if type(key) ~= "string" or key == "" or type(name) ~= "string" or name == "" then return end
    if string.find(key, "^BUTTON%d+$") then return end
    key = string.upper(key)
    local rec = tostring(kind) .. ":" .. name
    local old = map[key]
    if old == nil then
        map[key] = rec
    elseif not string.find("|" .. old .. "|", "|" .. rec .. "|", 1, true) then
        map[key] = old .. "|" .. rec
    end
end

local function coa_actionbar_scan_slot(map, slot, cmd)
    local kind, name, spname = coa_actionbar_record(slot)
    if not kind then return false end
    if type(GetBindingKey) == "function" then
        local ok, k1, k2 = pcall(GetBindingKey, cmd)
        if ok then
            local keys = {}
            if type(k1) == "string" and k1 ~= "" then keys[#keys + 1] = k1 end
            if type(k2) == "string" and k2 ~= "" then keys[#keys + 1] = k2 end
            for _, k in ipairs(keys) do
                if kind == "spell" then
                    coa_actionbar_add(map, k, "spell", name)
                elseif kind == "macro" then
                    if name then coa_actionbar_add(map, k, "macro", name) end
                    if spname then coa_actionbar_add(map, k, "spell", spname) end
                end
            end
        end
    end
    return true
end

function CoAScanActionBars()
    local db = coa_ensure_db()
    if type(GetActionInfo) ~= "function" or type(GetBindingKey) ~= "function" then return end
    local map, count = {}, 0
    local page = tonumber(CURRENT_ACTIONBAR_PAGE) or 1
    if page < 1 or page > 6 then page = 1 end
    for _, bar in ipairs(COA_ACTIONBAR_BARS) do
        for i = 1, 12 do
            local slot = nil
            local btn = (type(_G) == "table") and _G[bar.frame .. i] or nil
            if btn and type(ActionButton_GetPagedID) == "function" then
                local ok, sid = pcall(ActionButton_GetPagedID, btn)
                if ok and type(sid) == "number" and sid > 0 then slot = sid end
            end
            if not slot then
                if bar.page_base == 0 then
                    slot = (page - 1) * 12 + i
                else
                    slot = bar.page_base + i
                end
            end
            if coa_actionbar_scan_slot(map, slot, bar.cmd .. i) then
                count = count + 1
            end
        end
    end
    db.actionbar_binds = map
    db.actionbar_meta = {
        time = (type(time) == "function") and time() or 0,
        slots = count,
    }
    local bodies = {}
    if type(GetMacroInfo) == "function" then
        for i = 1, 54 do
            local ok, name, icon, body = pcall(GetMacroInfo, i)
            if ok and type(name) == "string" and name ~= "" and type(body) == "string" then
                bodies[name] = body
            end
        end
    end
    db.macro_bodies = bodies
end

if type(CreateFrame) == "function" then
    local barFrame = CreateFrame("Frame")
    barFrame:RegisterEvent("PLAYER_LOGIN")
    barFrame:RegisterEvent("PLAYER_ENTERING_WORLD")
    barFrame:RegisterEvent("ACTIONBAR_SLOT_CHANGED")
    barFrame:RegisterEvent("ACTIONBAR_PAGE_CHANGED")
    barFrame:RegisterEvent("UPDATE_BONUS_ACTIONBAR")
    barFrame:SetScript("OnEvent", function() CoAScanActionBars() end)
end

-- ---- 宏管理控制槽（桌面端「同步宏到游戏」请求） ----
-- [2088]=请求序号  [2089]=请求类型(1=确保当前职业宏存在；2=同时重绑键位)  [2090]=回执序号
-- [2091]=新建 [2092]=更新 [2093]=已存在 [2094]=失败
local COA_CTRL_REQ = 2088
local COA_CTRL_TYPE = 2089
local COA_CTRL_ACK = 2090
local COA_CTRL_CREATED = 2091
local COA_CTRL_UPDATED = 2092
local COA_CTRL_EXISTED = 2093
local COA_CTRL_FAILED = 2094

local function coa_ctrl_init()
    local gp = CoAGameParams
    if type(gp) == "table" then
        gp[COA_CTRL_REQ] = 0
        gp[COA_CTRL_TYPE] = 0
        gp[COA_CTRL_ACK] = 0
        gp[COA_CTRL_CREATED] = 0
        gp[COA_CTRL_UPDATED] = 0
        gp[COA_CTRL_EXISTED] = 0
        gp[COA_CTRL_FAILED] = 0
    end
end
coa_ctrl_init()

function CoAEnsureClassMacros()
    if type(COA_KEYDATA) ~= "table" then return 0, 0, 0, 1 end
    local cidx = coa_class_index()
    local data = COA_KEYDATA[cidx]
    if not data then return 0, 0, 0, 1 end
    local created, updated, existed, failed_c = coa_ensure_macros(data.entries or {})
    if type(SaveBindings) == "function" and type(GetCurrentBindingSet) == "function" then
        pcall(SaveBindings, GetCurrentBindingSet())
    end
    return created, updated, existed, failed_c
end

if type(CreateFrame) == "function" then
    local ctrlFrame = CreateFrame("Frame")
    local lastReq = 0
    local acc = 0
    ctrlFrame:SetScript("OnUpdate", function(_, elapsed)
        acc = acc + (elapsed or 0)
        if acc < 0.15 then return end
        acc = 0
        local gp = CoAGameParams
        if type(gp) ~= "table" then return end
        local req = tonumber(gp[COA_CTRL_REQ]) or 0
        if req <= 0 or req == lastReq then return end
        lastReq = req
        local reqType = tonumber(gp[COA_CTRL_TYPE]) or 1
        local c, u, e, f = 0, 0, 0, 0
        if reqType == 1 then
            local ok, a, b, x, y = pcall(CoAEnsureClassMacros)
            if ok then
                c, u, e, f = a or 0, b or 0, x or 0, y or 0
            else
                f = 1
            end
        elseif reqType == 2 then
            if type(UnitAffectingCombat) == "function" and UnitAffectingCombat("player") then
                f = 1
            else
                local ok, a, b, x, y = pcall(CoASetClassBindings)
                if ok then
                    c, u, e, f = tonumber(a) or 0, tonumber(b) or 0, tonumber(x) or 0, tonumber(y) or 0
                else
                    f = 1
                end
            end
        end
        gp[COA_CTRL_CREATED] = c
        gp[COA_CTRL_UPDATED] = u
        gp[COA_CTRL_EXISTED] = e
        gp[COA_CTRL_FAILED] = f
        gp[COA_CTRL_ACK] = req
    end)
end

-- 战斗中 /reload 或同步宏被延后的重绑：一脱战自动补做
if type(CreateFrame) == "function" then
    local regenFrame = CreateFrame("Frame")
    regenFrame:RegisterEvent("PLAYER_REGEN_ENABLED")
    regenFrame:SetScript("OnEvent", function()
        if type(CoAAssistantDB) == "table" and CoAAssistantDB.pending_rebind and not coa_in_combat() then
            local ok = pcall(CoASetClassBindings)
            print("|cff33ff99[CoAAssistant]|r 脱战后自动补做键位重绑：" .. (ok and "完成" or "失败"))
        end
    end)

    -- 升级/学习新技能后自动重新绑定当前职业
    local learnFrame = CreateFrame("Frame")
    learnFrame:RegisterEvent("PLAYER_LEVEL_UP")
    learnFrame:RegisterEvent("SPELLS_CHANGED")
    local lastAutoBind = 0
    learnFrame:SetScript("OnEvent", function()
        if type(CoAAssistantDB) ~= "table" then return end
        local now = (type(GetTime) == "function") and GetTime() or 0
        if now - lastAutoBind < 3 then return end
        lastAutoBind = now
        if coa_in_combat() then
            CoAAssistantDB.pending_rebind = true
            return
        end
        pcall(CoASetClassBindings)
    end)

    local loginFrame = CreateFrame("Frame")
    loginFrame:RegisterEvent("PLAYER_LOGIN")
    loginFrame:SetScript("OnEvent", function()
        pcall(CoASetClassBindings)
    end)
end
