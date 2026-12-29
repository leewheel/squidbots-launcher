-- CoADiag.lua (CoAAssistant)
-- /coa            诊断信息（版本 / API 返回值 / 绑定 / 宏 / 参数采样）
-- /coa rebind     重新执行 CoASetClassBindings
-- /coa macros     重新校对当前职业宏并绑定
-- /coa param <ID> 解码一个 Param（如 0326）
-- /coa binds      查看键位绑定前 15 条

local function coa_diag_version()
    if type(GetAddonMetadata) == "function" then
        local ok, v = pcall(GetAddonMetadata, "CoAAssistant", "Version")
        if ok and type(v) == "string" and v ~= "" then return v end
    end
    return (CoAAssistant and CoAAssistant.version) or "0.5.0"
end

local function coa_decode_param(p)
    local gp = CoAGameParams
    if not gp then return nil end
    local vi = math.floor(p / 100)
    local off = math.floor((p % 100) / 10)
    local ln = p % 10
    if vi == 0 or off == 0 or ln == 0 then
        return (gp[p + 10] or 0) / 1000000
    end
    local scale = 1
    if ln > 4 then ln = ln - 4; scale = 10 end
    local packed = gp[vi + 10] or 0
    local shift = (off - ln) * 8
    if shift < 0 then return 0 end
    local mask = 2 ^ (8 * ln) - 1
    local val = math.floor(packed / (2 ^ shift)) % (mask + 1)
    return val / scale
end

local function coa_diag(expand)
    local gp = CoAGameParams
    local _, eng, cidx = UnitClass("player")
    print("|cff33ff99[CoAAssistant]|r diag:")
    print("  version=" .. tostring(coa_diag_version()) .. "  UnitClass returns:",
        select("#", UnitClass("player")), tostring(eng), tostring(cidx))
    print("  GetSpellInfo(78) returns:", select("#", GetSpellInfo(78)))
    print("  UnitAura(player,1,HELPFUL) returns:", select("#", UnitAura("player", 1, "HELPFUL")))
    print("  UnitAura(player,1,HARMFUL) returns:", select("#", UnitAura("player", 1, "HARMFUL")))
    local mv = type(GetUnitSpeed) == "function" and select(1, GetUnitSpeed("player")) or "nil"
    print("  GetUnitSpeed(player):", tostring(mv))
    local nGlobal, nChar = 0, 0
    if type(GetNumMacros) == "function" then nGlobal, nChar = GetNumMacros() end
    print("  macros global/char:", tostring(nGlobal), tostring(nChar))
    local i = tonumber(cidx) or 0
    local d = type(COA_KEYDATA) == "table" and COA_KEYDATA[i] or nil
    print("  COA_KEYDATA class:", tostring(i), "entries:", tostring(d and #d.entries or 0))
    if d and d.entries then
        local sample = d.entries[1]
        local sample2 = nil
        for _, e in ipairs(d.entries) do if e.kind == "macro" then sample2 = e break end end
        if sample then print("  first bind:", sample.kind, sample.key, tostring(sample.name),
            type(GetBindingAction) == "function" and tostring(GetBindingAction(sample.key)) or "") end
        if sample2 then print("  first macro:", sample2.key, tostring(sample2.name),
            type(GetBindingAction) == "function" and tostring(GetBindingAction(sample2.key)) or "") end
    end
    if type(COASpells) == "table" then
        print("  COASpells[class]:", tostring(#(COASpells[i] or {})))
    end
    if gp then
        print("  CoAGameParams magic:", tostring(gp[1]), tostring(gp[2]), " size2300 slot:", tostring(gp[2300]))
    else
        print("  CoAGameParams: nil")
    end
    if expand then
        print("  target exists:", tostring(UnitExists("target")), " combat:", tostring(UnitAffectingCombat("player")))
        print("  p111=" .. tostring(coa_decode_param(111))
            .. " p326=" .. tostring(coa_decode_param(326))
            .. " p621=" .. tostring(coa_decode_param(621))
            .. " p2011=" .. tostring(coa_decode_param(2011))
            .. " p2426=" .. tostring(coa_decode_param(2426))
            .. " p2551=" .. tostring(coa_decode_param(2551))
            .. " p2561=" .. tostring(coa_decode_param(2561))
            .. " p4726=" .. tostring(coa_decode_param(4726))
            .. " p4746=" .. tostring(coa_decode_param(4746))
            .. " p4766=" .. tostring(coa_decode_param(4766))
            .. " p4826=" .. tostring(coa_decode_param(4826)))
    end
end

SLASH_COAASSISTANT1 = "/coa"
SLASH_COAASSISTANT2 = "/coaa"
SlashCmdList["COAASSISTANT"] = function(arg)
    arg = string.lower(arg or "")
    if arg == "rebind" then
        CoASetClassBindings()
    elseif arg == "macros" then
        if type(CoAEnsureClassMacros) == "function" then
            local c, u, e, f = CoAEnsureClassMacros()
            print(string.format("|cff33ff99[CoAAssistant]|r macros created=%d updated=%d existed=%d failed=%d",
                c or 0, u or 0, e or 0, f or 0))
        end
    elseif string.sub(arg, 1, 5) == "param" then
        local id = tonumber(string.match(arg, "(%d+)"))
        if id then
            print(string.format("|cff33ff99[CoAAssistant]|r Param[%d] = %s", id, tostring(coa_decode_param(id))))
        end
    elseif arg == "full" then
        coa_diag(true)
    elseif arg == "binds" then
        local ok, err = pcall(function()
            local _, _, cid = UnitClass("player")
            local idx = tonumber(cid) or 0
            local d = type(COA_KEYDATA) == "table" and COA_KEYDATA[idx] or nil
            print("|cff33ff99[CoAAssistant]|r class=" .. tostring(idx) .. " entries=" .. tostring(d and #d.entries or 0))
            if d and d.entries then
                for i, e in ipairs(d.entries) do
                    if i <= 15 then
                        print(string.format("  [%d] %s %s action=%s", i, tostring(e.key), tostring(e.name),
                            tostring(GetBindingAction and GetBindingAction(e.key))))
                    end
                end
            end
        end)
        if not ok then print("binds err " .. tostring(err)) end
    elseif arg == "scan" then
        if type(CoAScanActionBars) == "function" then
            CoAScanActionBars()
            print("|cff33ff99[CoAAssistant]|r actionbar scan done")
        end
    elseif arg == "reload" then
        if ReloadUI then ReloadUI() end
    else
        coa_diag(false)
    end
end

-- ---- 自动诊断：登录后 2 秒把结果写进 SavedVariables（供离线读取） ----
local diagFrame = CreateFrame("Frame")
local diagElapsed, diagDone = 0, false
diagFrame:SetScript("OnUpdate", function(_, dt)
    if diagDone then return end
    diagElapsed = diagElapsed + dt
    if diagElapsed < 2.0 then return end
    diagDone = true
    local lines = {}
    local function rec(s) lines[#lines + 1] = tostring(s) end
    local ok, err = pcall(function()
        rec("time=" .. tostring(GetTime()))
        rec("version=" .. tostring(coa_diag_version()))
        rec("UnitClass_return_count=" .. tostring(select("#", UnitClass("player"))))
        local cn, eng, cid = UnitClass("player")
        rec("UnitClass=" .. tostring(cn) .. "/" .. tostring(eng) .. "/" .. tostring(cid))
        rec("GetSpellInfo78_return_count=" .. tostring(select("#", GetSpellInfo(78))))
        rec("UnitAura_return_count=" .. tostring(select("#", UnitAura("player", 1, "HELPFUL"))))
        rec("GetUnitSpeed=" .. tostring(type(GetUnitSpeed) == "function" and select(1, GetUnitSpeed("player")) or "nil"))
        local ng, nc = GetNumMacros()
        rec("macros=" .. tostring(ng) .. "/" .. tostring(nc))
        rec("COA_macro_count=" .. tostring((function()
            local n = 0
            for i = 1, 54 do
                local nm, _, bd = GetMacroInfo(i)
                if bd and string.find(bd, "#coaassistantflag", 1, true) then n = n + 1 end
            end
            return n
        end)()))
        local idx = tonumber(cid) or 0
        rec("class_index=" .. tostring(idx))
        local d = type(COA_KEYDATA) == "table" and COA_KEYDATA[idx] or nil
        rec("entries=" .. tostring(d and #d.entries or 0))
        local nb, nf = 0, 0
        if d and d.entries then
            for _, e in ipairs(d.entries) do
                local act = GetBindingAction and GetBindingAction(e.key) or ""
                if act and act ~= "" then nb = nb + 1 else nf = nf + 1 end
            end
        end
        rec("bound=" .. tostring(nb) .. " unbound=" .. tostring(nf))
        if d and d.entries then
            for i, e in ipairs(d.entries) do
                if i <= 4 then
                    rec("bind_sample[" .. i .. "]=" .. tostring(e.kind) .. "|" .. tostring(e.key) .. "|" .. tostring(e.name) .. "|" .. tostring(GetBindingAction and GetBindingAction(e.key) or ""))
                end
            end
        end
        rec("COASpells_count=" .. tostring(type(COASpells) == "table" and #(COASpells[idx] or {}) or -1))
        local gp = CoAGameParams
        rec("gp_magic=" .. tostring(gp and gp[1]) .. "," .. tostring(gp and gp[2]))
        rec("p111=" .. tostring(coa_decode_param(111))
            .. " p326=" .. tostring(coa_decode_param(326))
            .. " p621=" .. tostring(coa_decode_param(621))
            .. " p2011=" .. tostring(coa_decode_param(2011))
            .. " p2426=" .. tostring(coa_decode_param(2426))
            .. " p2551=" .. tostring(coa_decode_param(2551))
            .. " p2561=" .. tostring(coa_decode_param(2561))
            .. " p661=" .. tostring(coa_decode_param(661))
            .. " p2861=" .. tostring(coa_decode_param(2861)))
        rec("target_exists=" .. tostring(UnitExists("target")) .. " focus=" .. tostring(UnitExists("focus"))
            .. " combat=" .. tostring(UnitAffectingCombat("player")))
        rec("player_hp=" .. tostring(UnitHealth("player")) .. "/" .. tostring(UnitHealthMax("player")))
        local lastid = 0
        for i = 1, 900 do
            local sid = gp and gp[447 + 2 * i + 10]
            if not sid or sid <= 0 then break end
            lastid = i
        end
        rec("spell_cell_last_index=" .. tostring(lastid) .. " last_spell_id=" .. tostring(gp and gp[447 + 2 * lastid + 10]))
    end)
    if not ok then lines[#lines + 1] = "ERR " .. tostring(err) end
    if type(CoAAssistantDB) ~= "table" then CoAAssistantDB = {} end
    CoAAssistantDB.diag = lines
    CoAAssistantDB.diag_done = true
    print("|cff33ff99[CoAAssistant]|r auto diag saved (" .. #lines .. " lines; /coa 查看诊断)")
end)
