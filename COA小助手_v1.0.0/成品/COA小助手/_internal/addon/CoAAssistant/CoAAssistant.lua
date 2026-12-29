------------------------------------------------------------
-- CoAAssistant.lua
-- COA小助手客户端采样插件（只读游戏状态 → CoAGameParams）
-- 外部桌面端扫描 CoAGameParams 魔法值并读取参数；本插件不注入 DLL、不修改游戏内存。
------------------------------------------------------------
local L = COA_LOCALE
local rc = LibStub("LibRangeCheck-2.0")

local GameParams = {}
CoAGameParams = GameParams

-- 外部扫描用魔法序列（与桌面端 coa_engine.MAGIC 一致）
for i = 1, 10 do
    GameParams[i] = 353500000000 + i
end
-- 其余槽位初始化为 0，避免未写入的打包参数读出哨兵垃圾值
for i = 11, 2300 do
    GameParams[i] = 0
end

local PLAYERAURA_START = 63
local DESTAURA_START = 191
local FOCUSAURA_START = 319
local SPELLINFO_START = 447
local COA_AURA_SLOTS = 63
local MAXTIME = 65535

local COA_CLASS_IDS = {
    BARBARIAN = 12, WITCHDOCTOR = 13, FELSWORN = 14, DEMONHUNTER = 14, WITCHHUNTER = 15,
    STORMBRINGER = 16, KNIGHTOFXOROTH = 17, FLESHWARDEN = 17, GUARDIAN = 18, TEMPLAR = 19,
    MONK = 19, BLOODMAGE = 20, SONOFARUGAL = 20, RANGER = 21, CHRONOMANCER = 22,
    NECROMANCER = 23, PYROMANCER = 24, CULTIST = 25, STARCALLER = 26, SUNCLERIC = 27,
    TINKER = 28, VENOMANCER = 29, PROPHET = 29, REAPER = 30, PRIMALIST = 31, WILDWALKER = 31,
    RUNEMASTER = 32, SPIRITMAGE = 32,
}

local function GetClassIDFromEngName(engZhiYe)
    local key = string.upper(string.gsub(tostring(engZhiYe or ""), "[%s%p]", ""))
    return COA_CLASS_IDS[key] or 0
end

CoAAssistant = {
    modules = {}, playerSpellList = {}, petSpellList = {}, spellSent = {},
    lastAutoShotTime = 0, autoShotStarted = 0,
    lastMainHandTime = 0, lastOffHandTime = 0,
    lastDodgeTime = 0, lastParryTime = 0, lastResistTime = 0,
    lastSentTime = 0, lastSuccessTime = 0,
    lastSentSpellID = 0, lastSentSpellName = "",
    lastSuccessSpellID = 0, lastSuccessSpellName = "",
    failSpellName = nil, failTypeName = nil, failLastTime = 0,
    isSuccess = 1,
    lastParamTime = 0,
    autoAttacking = false,
    lastStance = nil,
    CoATimerStart = 0,
    castingSpellID = 0,
    meleeProbes = {},
    version = "1.0.0",
}

local COA_CUSTOM_PARAMS = {
    { 1244, "COAPARAM" }, { 1462, "COAPARAM2" }, { 1661, "COAPARAM3" },
    { 1761, "COAPARAM4" }, { 1811, "COAPARAM5" }, { 1821, "COAPARAM6" },
    { 1831, "COAPARAM7" }, { 1911, "COAPARAM8" }, { 1921, "COAPARAM9" },
    { 1931, "COAPARAM10" }, { 1941, "COAPARAM11" }, { 1951, "COAPARAM12" },
    { 1961, "COAPARAM13" }, { 1511, "COAPARAM14" }, { 1521, "COAPARAM15" },
    { 1531, "COAPARAM16" }, { 1541, "COAPARAM17" }, { 2361, "COAPARAM18" },
    { 1741, "COAPARAM19" }, { 2051, "COAPARAM20" }, { 2061, "COAPARAM21" },
}

local TARGET_PARAM_IDS = {
    2011, 2021, 2031, 2041, 2115, 2125, 2135, 2145, 2155, 2165,
    2211, 2221, 2235, 2245, 2262, 2333, 2341, 2351, 1733,
    2426, 2464, 2468, 2544, 2548, 2626, 2664, 2711, 2721, 2746,
    2811, 2821, 2831, 2841, 2851, 2861, 2911, 2936,
    2963, 3044, 3066, 3144, 3166,
    3211, 3231, 4846, 6141, 6151,
}

local function GetNumberValue(Value)
    local t = type(Value)
    if t == "number" then
        if Value ~= Value or Value == math.huge or Value == -math.huge then
            return 0
        end
        return Value
    elseif Value == true then
        return 1
    elseif Value == false then
        return 0
    end
    return 0
end

local function MyToNumber(valueStr)
    local numLen = string.len(valueStr)
    local isHex = false
    local numStr = valueStr
    if string.sub(valueStr, 1, 2) == "0x" then
        isHex = true
        numStr = string.sub(valueStr, 3, numLen)
        numLen = numLen - 2
    end
    local hiValue, lowValue
    if numLen <= 6 then
        hiValue = 0
        if isHex then lowValue = tonumber("0x" .. numStr)
        else lowValue = tonumber(numStr) end
    else
        if isHex then
            hiValue = tonumber("0x" .. string.sub(numStr, 1, numLen - 6)) or 0
            lowValue = tonumber("0x" .. string.sub(numStr, numLen - 5, numLen))
        else
            hiValue = tonumber(string.sub(numStr, 1, numLen - 6)) or 0
            lowValue = tonumber(string.sub(numStr, numLen - 5, numLen))
        end
    end
    lowValue = lowValue or 0
    if isHex then
        return hiValue * 0x1000000 + lowValue
    end
    return hiValue * 1000000 + lowValue
end

local function SetSpellidColor(Index, Value)
    GameParams[Index + 10] = MyToNumber(string.format("%08d", GetNumberValue(Value)))
end

local function SetParamValue(Index, Value)
    Value = GetNumberValue(Value)
    if Value < 0 then Value = 0 end
    local valueIndex = math.floor(Index / 100)
    local valueOffset = math.floor((Index % 100) / 10)
    local valueLen = Index % 100 % 10

    if valueIndex == 0 or valueOffset == 0 or valueLen == 0 then
        GameParams[Index + 10] = MyToNumber(string.format("%08f", Value))
        return
    end

    if valueLen > 4 then
        Value = Value * 10
        valueLen = valueLen - 4
    end
    if valueLen == 1 and Value > 0xff then Value = 0xff end
    if valueLen == 2 and Value > 0xffff then Value = 0xffff end
    if valueLen == 3 and Value > 0xffffff then Value = 0xffffff end
    if valueLen == 4 and Value > 0xffffffff then Value = 0xffffffff end

    local oldValue = GameParams[valueIndex + 10]
    local maxValue = 0xffffff * 0x1000000 + 0xffffff
    if oldValue > maxValue then oldValue = maxValue end

    local hiPart = math.floor(oldValue / 0x1000000)
    local loPart = oldValue % 0x1000000
    local oldValueStr = string.format("0x%06x", hiPart) .. string.format("%06x", loPart)
    local formatStr = "%0" .. (valueLen * 2) .. "x"
    local valueStr = string.sub(oldValueStr, 1, 14 - (valueOffset * 2))
        .. string.format(formatStr, math.floor(Value))
        .. string.sub(oldValueStr, 15 - (valueOffset * 2) + (valueLen * 2), 14)
    GameParams[valueIndex + 10] = MyToNumber(valueStr)
end

local function SetLargeNumColor(Index, Value)
    GameParams[Index + 10] = GetNumberValue(Value)
end

-- TimeLeft/Count/ByPlayer 存入 0x[RRRR][GG][BB]
local function SetOutputColor(Index, TimeLeft, AuraNum, ByPlayer)
    local r = math.floor(GetNumberValue(TimeLeft)) % 65536
    local g = math.floor(GetNumberValue(AuraNum)) % 256
    local b = math.floor(GetNumberValue(ByPlayer)) % 256
    GameParams[Index + 10] = r * 65536 + g * 256 + b
end

local function SetSpellInfoColor(Index, SpellUsable, FocusUsable, SpellCD)
    local r = math.floor(GetNumberValue(SpellCD)) % 65536
    local g = math.floor(GetNumberValue(FocusUsable)) % 256
    local b = math.floor(GetNumberValue(SpellUsable)) % 256
    GameParams[Index + 10] = r * 65536 + g * 256 + b
end

local function SetSpellInfoByte(Index, CastingTime, SpellUsable, FocusUsable, SpellCount, SpellCD)
    local b = math.floor(GetNumberValue(SpellUsable)) % 256
    local g = math.floor(GetNumberValue(FocusUsable)) % 256
    local r = math.floor(GetNumberValue(SpellCD)) % 65536
    local a = math.floor(GetNumberValue(CastingTime)) % 256
    local c = math.floor(GetNumberValue(SpellCount)) % 256
    local HighPart = c * 256 + a
    local LowPart = r * 65536 + g * 256 + b
    GameParams[Index + 10] = HighPart * (2 ^ 32) + LowPart
end

local function GetSpellCDLeft(SpellId)
    local start, duration = GetSpellCooldown(SpellId)
    if start and duration and duration > 0 then
        local timeLeft = duration - GetTime() + start
        if timeLeft > 0 then return timeLeft end
    end
    return 0
end

local function GetItemCDLeft(ItemId)
    local start, duration = GetItemCooldown(ItemId)
    if start and duration and duration > 0 then
        local timeLeft = duration - GetTime() + start
        if timeLeft > 0 then return timeLeft end
    end
    return 0
end

local function GetUnitHealth(theUnit)
    local h = UnitHealth(theUnit) or 0
    local mx = UnitHealthMax(theUnit) or 0
    local pct = 0
    if mx > 0 then pct = h * 100 / mx end
    return h, mx, pct
end

local function GetUnitPower(theUnit)
    local unitPower = UnitPower(theUnit) or 0
    local ptype = UnitPowerType(theUnit) or 0
    local mx = UnitPowerMax(theUnit, ptype) or 0
    local pct = 0
    if mx > 0 then pct = unitPower * 100 / mx end
    return unitPower, mx, ptype, pct
end

local function GetUnitCastingInfo(theUnit)
    local spellName, subText, _, _, startTime, endTime = UnitCastingInfo(theUnit)
    if not spellName then
        spellName, subText, _, _, startTime, endTime = UnitChannelInfo(theUnit)
    end
    if not spellName then return 0, nil, 0, 0 end
    local spellID = COATaSpells[spellName .. (subText or "")] or COATaSpells[spellName] or 0
    local now = GetTime()
    local startSec = (startTime or (now * 1000)) / 1000
    local endSec = (endTime or (now * 1000)) / 1000
    local pastTime = now - startSec
    if pastTime < 0 then pastTime = 0 end
    local leftTime = endSec - now
    if leftTime < 0 then leftTime = 0 end
    return spellID, spellName, pastTime, leftTime
end

local function GetLastSuccessSpell()
    local spellID = CoAAssistant.lastSuccessSpellID or 0
    local spellName = CoAAssistant.lastSuccessSpellName
    if spellName == nil or spellName == "" then
        if spellID and spellID > 0 then
            spellName = select(1, GetSpellInfo(spellID))
        else
            return 0, nil, 0
        end
    end
    if (not spellID) or spellID <= 0 then
        spellID = COATaSpells[spellName] or 0
    end
    local lastTime = CoAAssistant.lastSuccessTime
    local now = GetTime()
    local pastTime = 0
    if lastTime and lastTime > 0 then pastTime = now - lastTime end
    if pastTime < 0 then pastTime = 0 end
    return spellID, spellName, pastTime
end

local function GetLastFailSpell()
    local failSpellName = CoAAssistant.failSpellName
    local failTypeName = CoAAssistant.failTypeName
    local lastTime = CoAAssistant.failLastTime
    local now = GetTime()
    local pastTime = 999
    if lastTime and lastTime > 0 then
        pastTime = now - lastTime
        if pastTime < 0 then pastTime = 0 end
    end
    return failSpellName, failTypeName, pastTime
end

local function GetLastCastSpell()
    local spellID = CoAAssistant.lastSentSpellID or 0
    local spellName = CoAAssistant.lastSentSpellName or ""
    if ((not spellID) or spellID <= 0) and spellName ~= "" then
        spellID = COATaSpells[spellName] or 0
    end
    local now = GetTime()
    local lastTime = CoAAssistant.lastSentTime or 0
    local past = 0
    if lastTime > 0 then
        past = now - lastTime
        if past < 0 then past = 0 end
    end
    return spellID, past, CoAAssistant.isSuccess or 0
end

local targetTrack = { guid = nil, time = {}, blood = {} }
local BattleStartTime = 0
local LastBattleTime = 0
local MyParamTime = GetTime()

local function GetDeadTime()
    local now = GetTime()
    local guid = UnitGUID("target")
    if not guid then
        return 999
    end
    if targetTrack.guid ~= guid then
        for i = 1, 100 do
            targetTrack.time[i] = 0
            targetTrack.blood[i] = 0
        end
        targetTrack.guid = guid
        return 999
    end
    local curBlood = UnitHealth("target") or 0
    local startTime, startBlood = 0, 0
    for i = 1, 100 do
        if targetTrack.time[i] == 0 then
            targetTrack.time[i] = now
            targetTrack.blood[i] = curBlood
            break
        end
        if (now - targetTrack.time[i]) > 0.5 then
            startTime = targetTrack.time[i]
            startBlood = targetTrack.blood[i]
            break
        end
    end
    if startTime == 0 then return 999 end
    if now <= startTime then return 999 end
    local speed = (startBlood - curBlood) / (now - startTime)
    if speed > 0 then
        local left = curBlood / speed
        if left > 999 then left = 999 end
        return left
    end
    return 999
end

local function GetRuneTypeCount(runeType)
    local n = 0
    for i = 1, 6 do
        if select(3, GetRuneCooldown(i)) then
            if GetRuneType(i) == runeType then n = n + 1 end
        end
    end
    return n
end

local function GetUsableRuneNum()
    local n = 0
    for i = 1, 6 do
        if select(3, GetRuneCooldown(i)) then n = n + 1 end
    end
    return n
end

local function GetCreatureType(target)
    local t = UnitCreatureType(target)
    if t == L["Beast"] then return 1
    elseif t == L["Demon"] then return 2
    elseif t == L["Dragonkin"] then return 3
    elseif t == L["Elemental"] then return 4
    elseif t == L["Giant"] then return 5
    elseif t == L["Humanoid"] then return 6
    elseif t == L["Mechanical"] then return 7
    elseif t == L["Undead"] then return 8
    end
    return 0
end

local function GetUnitIDLevel(theUnit)
    local guid = UnitGUID(theUnit) or ""
    local unitID = 0
    if guid:sub(1, 2) == "0x" or guid:sub(1, 2) == "0X" then
        local hex = guid:sub(3)
        if #hex == 16 and (hex:sub(1, 2) == "F1" or hex:sub(1, 2) == "F4") then
            unitID = tonumber(hex:sub(5, 10), 16) or 0
        end
    else
        local m = guid:match("-(%d+)-%x+$")
        if m then
            local id = tonumber(m, 10)
            if id and guid:match("%a+") ~= "Player" then unitID = id end
        end
    end
    local ul = UnitLevel(theUnit)
    if (ul == -1) or (ul == nil) then ul = 999 end
    return unitID, ul
end

local function GetUnitType(theUnit)
    if not UnitExists(theUnit) then return 0 end
    if UnitIsUnit(theUnit, "player") then return 1 end
    if UnitIsPlayer(theUnit) then
        if not UnitCanAttack("player", theUnit) then return 5 end
        return 4
    end
    if not UnitCanAttack("player", theUnit) then return 3 end
    return 2
end

local function GetStringCode(theStr)
    if theStr == nil then return 0 end
    local charCount, charSum = 0, 0
    for i = 1, 96 do
        local theChar = string.sub(theStr, i, i)
        if #theChar <= 0 then break end
        charCount = charCount + 1
        charSum = charSum + (string.byte(theChar) or 0)
    end
    return charCount * 65536 + charSum
end

local function GetPartyIndex(theUnit)
    for i = 1, 4 do
        if UnitIsUnit(theUnit, "Party" .. i) then return i end
    end
    return 0
end

local function GetCoaTimer(now)
    local timerLeft = 0
    if COATIMER ~= nil and COATIMER > 0 then
        if CoAAssistant.CoATimerStart == 0 then
            timerLeft = COATIMER
            CoAAssistant.CoATimerStart = now
        else
            timerLeft = COATIMER - now + CoAAssistant.CoATimerStart
        end
        if timerLeft <= 0 then
            COATIMER = 0
            CoAAssistant.CoATimerStart = 0
            timerLeft = 0
        end
    end
    return timerLeft
end

local function GetPartyRaidHealth(isRaid)
    local _, _, dangerPercent = GetUnitHealth("player")
    local tankPercent = dangerPercent
    local dangerIndex, tankIndex = 0, 0
    local max = 1
    local validCount, count90, count80, count60, count40 = 1, 0, 0, 0, 0

    if dangerPercent < 90 then count90 = count90 + 1 end
    if dangerPercent < 80 then count80 = count80 + 1 end
    if dangerPercent < 60 then count60 = count60 + 1 end
    if dangerPercent < 40 then count40 = count40 + 1 end

    local cycleMax, preName
    if isRaid == "PARTY" then cycleMax, preName = 4, "Party"
    else cycleMax, preName = 25, "Raid" end
    for i = 1, cycleMax do
        local unitName = preName .. i
        if UnitExists(unitName) then
            local mainHealth, mainHealthMax, mainHealthPercent = GetUnitHealth(unitName)
            if mainHealth > 1 then
                local inRange = true
                if rc then
                    local ok, _mn, maxRange = pcall(rc.GetRange, rc, unitName, true)
                    if ok and maxRange ~= nil and maxRange >= 50 then inRange = false end
                end
                if inRange then
                    validCount = validCount + 1
                    if mainHealthPercent < dangerPercent then
                        dangerIndex = i
                        dangerPercent = mainHealthPercent
                    end
                    if mainHealthMax > max then
                        tankIndex = i
                        max = mainHealthMax
                        tankPercent = mainHealthPercent
                    end
                    if mainHealthPercent < 90 then count90 = count90 + 1 end
                    if mainHealthPercent < 80 then count80 = count80 + 1 end
                    if mainHealthPercent < 60 then count60 = count60 + 1 end
                    if mainHealthPercent < 40 then count40 = count40 + 1 end
                end
            end
        end
    end
    if dangerPercent == 100 then dangerIndex = tankIndex end
    if validCount > 0 then
        count90 = count90 * 100 / validCount
        count80 = count80 * 100 / validCount
        count60 = count60 * 100 / validCount
        count40 = count40 * 100 / validCount
    end
    return dangerIndex or 0, dangerPercent or 100, tankIndex or 0, tankPercent or 100,
        validCount, count90, count80, count60, count40
end

local function GetTargetRole(unit)
    if not UnitExists(unit) then return 0 end
    if not UnitIsPlayer(unit) then return 0 end
    if UnitCanAttack("player", unit) then return 0 end
    if type(UnitGroupRolesAssigned) == "function" then
        local ok, role = pcall(UnitGroupRolesAssigned, unit)
        if ok and role == "TANK" then return 1 end
        if ok and role == "HEALER" then return 2 end
        if ok and role == "DAMAGER" then return 3 end
    end
    return 0
end

-- 副能量（COA 多资源职业：取除主能量外上限最大的一种资源）
local function GetSecondPower(theUnit)
    if theUnit ~= "player" and not UnitExists(theUnit) then return 0, 0 end
    local mainType = 0
    if type(UnitPowerType) == "function" then
        local okp, pt = pcall(UnitPowerType, theUnit)
        if okp and type(pt) == "number" then mainType = pt end
    end
    local bestPower, bestMax = 0, 0
    for pt = 0, 18 do
        if pt ~= mainType and type(UnitPowerMax) == "function" then
            local okm, mx = pcall(UnitPowerMax, theUnit, pt)
            if okm and type(mx) == "number" and mx > bestMax then
                local okv, val = pcall(UnitPower, theUnit, pt)
                if okv and type(val) == "number" and val >= 0 then
                    bestMax = mx
                    bestPower = val
                end
            end
        end
    end
    local pct = 0
    if bestMax > 0 then pct = bestPower * 100 / bestMax end
    return bestPower, pct
end

-- 主手/副手武器临时附魔剩余秒（0..999）
local function GetWeaponEnchantLeft()
    local mainLeft, offLeft = 0, 0
    if type(GetWeaponEnchantInfo) == "function" then
        local ok, hasMH, mhExp, _mhCharges, hasOH, ohExp = pcall(GetWeaponEnchantInfo)
        if ok then
            local nowMs = GetTime() * 1000
            local function conv(has, exp)
                if not has or type(exp) ~= "number" or exp <= 0 then return 0 end
                local left
                if exp > nowMs then
                    left = (exp - nowMs) / 1000
                else
                    left = exp / 1000
                end
                if left < 0 then left = 0 end
                if left > 999 then left = 999 end
                return math.floor(left + 0.5)
            end
            mainLeft = conv(hasMH, mhExp)
            offLeft = conv(hasOH, ohExp)
        end
    end
    return mainLeft, offLeft
end

-- 目标在近战范围内（COA 近战技能射程 5 码）：
-- 1) 先用玩家已学的 5 码攻击技能 IsSpellInRange（多个候选：任一 0 即不在，任一 1 即在）
-- 2) 再用 LibRangeCheck 交互距离档辅助：明显超过 8 码直接判 0；8 码内兜底判 1
local function GetMeleeRangeState()
    if not UnitExists("target") or UnitIsDead("target") then return 0 end
    if not UnitCanAttack("player", "target") then return 0 end
    local farEnough = false
    if rc then
        local ok, mn, mx = pcall(rc.GetRange, rc, "target")
        if ok and type(mn) == "number" then
            if not mx or mx > 8 or mn >= 8 then farEnough = true end
        end
    end
    if farEnough then return 0 end
    local probes = CoAAssistant.meleeProbes or {}
    if #probes > 0 and type(IsSpellInRange) == "function" then
        local anyKnown, inRange = false, false
        for i = 1, #probes do
            local ok, r = pcall(IsSpellInRange, probes[i], "target")
            if ok then
                if r == 0 or r == false then anyKnown = true
                elseif r == 1 or r == true then anyKnown = true; inRange = true end
            end
        end
        if anyKnown then return inRange and 1 or 0 end
    end
    if rc then
        local ok, c = pcall(rc.GetSmartMaxChecker, rc, 8)
        if ok and c then
            local ok2, v = pcall(c, "target")
            if ok2 and v == true then return 1 end
            if ok2 and v == false then return 0 end
        end
    end
    if type(CheckInteractDistance) == "function" then
        local ok, r = pcall(CheckInteractDistance, "target", 3)
        if ok and r then return 1 end
    end
    return 0
end

-- 目标在冲锋/拦截射程内（8~28 码近似；COA 近战 5 码、远程 30 码）
local function GetChargeRangeState()
    if not UnitExists("target") or UnitIsDead("target") then return 0 end
    if not UnitCanAttack("player", "target") then return 0 end
    if rc then
        local ok, mn, mx = pcall(rc.GetRange, rc, "target")
        if ok and type(mn) == "number" then
            if (mx or 999) <= 8 then return 0 end
            if mn >= 8 and mn < 28 and mx and mx <= 28 then return 1 end
        end
    end
    return 0
end

-- 目标精英/稀有等级：0 普通 1 精英/稀有 2 稀有精英 3 世界BOSS
local function GetTargetEliteRank(unit)
    if not UnitExists(unit) then return 0 end
    if type(UnitClassification) ~= "function" then return 0 end
    local ok, c = pcall(UnitClassification, unit)
    if not ok then return 0 end
    if c == "worldboss" then return 3 end
    if c == "rareelite" then return 2 end
    if c == "elite" or c == "rare" then return 1 end
    return 0
end

-- 符文数 / 图腾剩余秒（写入 0511..0541）
local function OutputRuneTotemParams()
    local blood, frost, unholy, death = 0, 0, 0, 0
    if type(GetRuneCooldown) == "function" and type(GetRuneType) == "function" then
        local ok = pcall(function()
            blood = GetRuneTypeCount(1)
            frost = GetRuneTypeCount(2)
            unholy = GetRuneTypeCount(3)
            death = GetRuneTypeCount(4)
        end)
        if not ok then blood, frost, unholy, death = 0, 0, 0, 0 end
    end
    if (blood + frost + unholy + death) > 0 or (type(GetUsableRuneNum) == "function" and GetUsableRuneNum() > 0) then
        SetParamValue(0511, blood)
        SetParamValue(0521, frost)
        SetParamValue(0531, unholy)
        SetParamValue(0541, death)
        return
    end
    if type(GetTotemTimeLeft) == "function" then
        local anyTotem = false
        for slot = 1, 4 do
            local ok, left = pcall(GetTotemTimeLeft, slot)
            local v = 0
            if ok and type(left) == "number" and left > 0 then
                v = math.floor(left + 0.5)
                if v > 255 then v = 255 end
                anyTotem = true
            end
            SetParamValue(0511 + (slot - 1) * 10, v)
        end
        if anyTotem then return end
    end
    SetParamValue(0511, 0)
    SetParamValue(0521, 0)
    SetParamValue(0531, 0)
    SetParamValue(0541, 0)
end

-- 属性类参数（暴击/攻强/法强/护甲/最大血量/队伍人数），0.5 秒缓存一次
local lastAttrTime = -10
local attrCache = { meleeCrit = 0, spellCrit = 0, ap = 0, sp = 0, armor = 0, maxHp = 0, members = 1 }
local function RefreshAttrCache(now)
    if now - lastAttrTime < 0.5 then return attrCache end
    lastAttrTime = now
    local meleeCrit, spellCrit, ap, sp, armor, maxHp = 0, 0, 0, 0, 0, 0
    if type(GetCritChance) == "function" then
        local ok, v = pcall(GetCritChance)
        if ok and type(v) == "number" then meleeCrit = v end
    end
    if type(GetRangedCritChance) == "function" then
        local ok, v = pcall(GetRangedCritChance)
        if ok and type(v) == "number" and v > meleeCrit then meleeCrit = v end
    end
    if type(GetSpellCritChance) == "function" then
        for school = 1, 7 do
            local ok, v = pcall(GetSpellCritChance, school)
            if ok and type(v) == "number" and v > spellCrit then spellCrit = v end
        end
    end
    if type(UnitAttackPower) == "function" then
        local ok, base, posBuff, negBuff = pcall(UnitAttackPower, "player")
        if ok then
            ap = (type(base) == "number" and base or 0)
                + (type(posBuff) == "number" and posBuff or 0)
                + (type(negBuff) == "number" and negBuff or 0)
        end
    end
    if type(GetSpellBonusDamage) == "function" then
        for school = 1, 7 do
            local ok, v = pcall(GetSpellBonusDamage, school)
            if ok and type(v) == "number" and v > sp then sp = v end
        end
    end
    if type(UnitArmor) == "function" then
        local ok, base, eff, arm = pcall(UnitArmor, "player")
        if ok then armor = tonumber(eff) or tonumber(arm) or tonumber(base) or 0 end
    end
    if type(UnitHealthMax) == "function" then
        local ok, v = pcall(UnitHealthMax, "player")
        if ok and type(v) == "number" then maxHp = v end
    end
    local members = 1
    if type(GetNumGroupMembers) == "function" then
        local ok, n = pcall(GetNumGroupMembers)
        if ok and type(n) == "number" and n > 0 then members = n end
    elseif type(IsInRaid) == "function" and IsInRaid() and type(GetNumRaidMembers) == "function" then
        local ok, n = pcall(GetNumRaidMembers)
        if ok and type(n) == "number" and n > 0 then members = n end
    elseif type(GetNumPartyMembers) == "function" then
        local ok, n = pcall(GetNumPartyMembers)
        if ok and type(n) == "number" then members = n + 1 end
    end
    attrCache.meleeCrit = meleeCrit
    attrCache.spellCrit = spellCrit
    attrCache.ap = ap
    attrCache.sp = sp
    attrCache.armor = armor
    attrCache.maxHp = maxHp
    attrCache.members = members
    return attrCache
end

local function OutputCoaExtraParams(now)
    local mainType = 0
    if type(UnitPowerType) == "function" then
        local okp, pt = pcall(UnitPowerType, "player")
        if okp and type(pt) == "number" then mainType = pt end
    end
    SetParamValue(3221, mainType)
    local secondPower, secondPct = GetSecondPower("player")
    SetParamValue(6053, secondPower)
    SetParamValue(0366, secondPct)
    local mainEnch, offEnch = GetWeaponEnchantLeft()
    SetParamValue(0551, mainEnch)
    SetParamValue(0561, offEnch)
    OutputRuneTotemParams()
    local a = RefreshAttrCache(now)
    SetParamValue(6111, math.min(255, math.floor((a.meleeCrit or 0) + 0.5)))
    SetParamValue(6121, math.min(255, math.floor((a.spellCrit or 0) + 0.5)))
    SetParamValue(6222, math.min(65535, math.floor((a.ap or 0) + 0.5)))
    SetParamValue(6242, math.min(65535, math.floor((a.sp or 0) + 0.5)))
    SetParamValue(6262, math.min(65535, math.floor((a.armor or 0) + 0.5)))
    SetParamValue(3263, math.min(16777215, math.floor((a.maxHp or 0) + 0.5)))
    SetParamValue(6061, math.min(255, math.floor((a.members or 1) + 0.5)))
    local movePct = 0
    if type(GetUnitSpeed) == "function" then
        local ok, speed = pcall(GetUnitSpeed, "player")
        if ok and type(speed) == "number" and speed > 0 then
            movePct = speed * 100 / 7
        end
    end
    SetParamValue(6131, math.min(255, math.floor(movePct + 0.5)))
end

local function IsPlayerMoving()
    if type(GetUnitSpeed) == "function" then
        local ok, s = pcall(GetUnitSpeed, "player")
        if ok and type(s) == "number" then
            if s > 0.01 then return 1 end
            return 0
        end
    end
    return 0
end

function GetEnemyCount(nearRange, farRange)
    local total = 0
    local w = WorldFrame
    if w and w.GetChildren then
        for i = 1, w:GetNumChildren() do
            local f = select(i, w:GetChildren())
            if f and f:IsVisible() and f:GetNumChildren() == 2 then
                local r1 = f:GetRegions()
                local tex = nil
                if r1 and r1.GetTexture then
                    local ok, t = pcall(r1.GetTexture, r1)
                    if ok then tex = t end
                end
                if tex and string.find(tex, "UI-TargetingFrame-Flash", 1, true) then
                    local sb = select(1, f:GetChildren())
                    local hostile = false
                    if sb and sb.GetStatusBarColor then
                        local ok, r, g, b = pcall(sb.GetStatusBarColor, sb)
                        if ok and r and g and r > 0.5 and r > g + 0.2 and r > (b or 0) + 0.2 then
                            hostile = true
                        end
                    end
                    if hostile then total = total + 1 end
                end
            end
        end
    end
    local tgtHostile = UnitExists("target") and UnitCanAttack("player", "target") and not UnitIsDead("target")
    if total == 0 and tgtHostile then total = 1 end
    if total <= 0 then return 0, 0 end

    local nearCount, farCount = 0, 0
    if tgtHostile then
        local maxR = nil
        if rc then
            local ok, _mn, mr = pcall(rc.GetRange, rc, "target", true)
            if ok and mr then maxR = mr end
        end
        if maxR and maxR <= nearRange then
            nearCount = total
        elseif maxR and maxR <= farRange then
            farCount = total
        elseif not maxR then
            nearCount = total
        end
    else
        farCount = total
    end
    return nearCount, farCount
end

local function GetTalentType()
    if type(GetNumTalentTabs) == "function" and type(GetTalentTabInfo) == "function" then
        local ok, n = pcall(GetNumTalentTabs)
        if ok and n and n > 0 then
            local best, bestPts = 1, -1
            for i = 1, n do
                local ok2, id, name, desc, icon, pts = pcall(GetTalentTabInfo, i)
                if ok2 then
                    -- COA 返回 id, name, description, icon, points；兼容旧签名 name, icon, points
                    if type(pts) ~= "number" then
                        if type(desc) == "number" then pts = desc else pts = 0 end
                    end
                    if pts > bestPts then
                        bestPts = pts
                        best = i
                    end
                end
            end
            if bestPts > 0 then return best end
        end
    end
    return 1
end

local function OutputAuraList(unit, start, filter, Index)
    local i = 1
    local name, _rank, _icon, count, _dispel, duration, expires, caster, _steal, _consol, spellId =
        UnitAura(unit, i, filter)
    local now = GetTime()
    while name and Index <= COA_AURA_SLOTS do
        local left
        if duration and duration > 0 and expires and expires > 0 then
            left = expires - now
        elseif duration and duration > 0 then
            left = duration
        else
            left = MAXTIME / 10
        end
        if left < 0 then left = 0 end
        left = left * 10
        if left > MAXTIME then left = MAXTIME end
        if spellId and spellId > 0 then
            SetSpellidColor(start + (Index * 2), spellId)
            SetOutputColor((start + 1) + (Index * 2), left, count or 0, (caster == "player") and 1 or 0)
        else
            SetOutputColor(start + (Index * 2), 0, 0, 0)
            SetOutputColor((start + 1) + (Index * 2), 0, 0, 0)
        end
        Index = Index + 1
        i = i + 1
        name, _rank, _icon, count, _dispel, duration, expires, caster, _steal, _consol, spellId =
            UnitAura(unit, i, filter)
    end
    return Index
end

local function OutputPlayerAura()
    local Index = 1
    Index = OutputAuraList("player", PLAYERAURA_START, "HELPFUL", Index)
    Index = OutputAuraList("player", PLAYERAURA_START, "HARMFUL", Index)
    if UnitExists("pet") then
        Index = OutputAuraList("pet", PLAYERAURA_START, "HELPFUL", Index)
    end
    SetOutputColor(PLAYERAURA_START + (Index * 2), 0, 0, 0)
    SetOutputColor((PLAYERAURA_START + 1) + (Index * 2), 0, 0, 0)
end

local function OutputUnitAura(unit, start)
    if not UnitExists(unit) then
        SetOutputColor(start + 2, 0, 0, 0)
        SetOutputColor(start + 3, 0, 0, 0)
        return
    end
    local Index = 1
    Index = OutputAuraList(unit, start, "HELPFUL", Index)
    Index = OutputAuraList(unit, start, "HARMFUL", Index)
    SetOutputColor(start + (Index * 2), 0, 0, 0)
    SetOutputColor((start + 1) + (Index * 2), 0, 0, 0)
end

local function inRangeFor(name, unit)
    if type(IsSpellInRange) ~= "function" then return true end
    local ok, r = pcall(IsSpellInRange, name, unit)
    if not ok then return true end
    if r == 0 or r == false then return false end
    return true
end

local function itemInRangeFor(itemId, unit)
    if type(IsItemInRange) ~= "function" then return true end
    local ok, r = pcall(IsItemInRange, itemId, unit)
    if not ok then return true end
    if r == 0 or r == false then return false end
    return true
end

local function itemUsableKind(itemId)
    local helpful, harmful = nil, nil
    if type(IsHelpfulItem) == "function" then
        local ok, r = pcall(IsHelpfulItem, itemId)
        if ok then helpful = r end
    end
    if type(IsHarmfulItem) == "function" then
        local ok, r = pcall(IsHarmfulItem, itemId)
        if ok then harmful = r end
    end
    if helpful == nil and harmful == nil then return true end
    return (helpful == true) or (harmful == true)
end

function CoAAssistant:GetGCD()
    local powerType = UnitPowerType("player") or 0
    if powerType == 3 then return 1.0 end
    return 1.5
end

function CoAAssistant:IsUsableSpell(SpellId, checkCooldown, checkMana, checkRange, isPet, isFocus)
    if SpellId == nil then return nil, 3 end
    local SpellName = select(1, GetSpellInfo(SpellId))
    if SpellName == nil then return nil, 3 end

    if checkCooldown then
        local start, duration = GetSpellCooldown(SpellId)
        if start and duration and duration > self:GetGCD() then
            local timeLeft = duration - GetTime() + start
            if timeLeft > 0 then return nil, 1, timeLeft, start, duration end
        end
    end

    local usable, oom = IsUsableSpell(SpellName)
    if (not usable) or oom then
        if oom and checkMana then return nil, 3 end
        if not usable then return nil, 2 end
        return nil, 3
    end

    if checkRange then
        local unit = "target"
        if isFocus and UnitExists("focus") then unit = "focus" end
        if not inRangeFor(SpellName, unit) then return nil, 4 end
    end
    return true
end

function CoAAssistant:IsUsableItem(ItemId, checkCooldown, checkMana, checkRange, isFocus)
    if not itemUsableKind(ItemId) then return nil, 5 end

    if checkCooldown then
        local start, duration = GetItemCooldown(ItemId)
        if start and duration and duration > 0 then
            local timeLeft = duration - GetTime() + start
            if timeLeft > 0 then return nil, 1, timeLeft, start, duration end
        end
    end

    local usable, oom = IsUsableItem(ItemId)
    if not usable then
        if not oom then return nil, 2 end
        if checkMana then return nil, 3 end
        return nil, 2
    end

    if checkRange then
        local unit = "target"
        if isFocus and UnitExists("focus") then unit = "focus" end
        if not itemInRangeFor(ItemId, unit) then return nil, 4 end
    end
    return true
end

local function SetItemInfoByIndex(SkillIndex, SlotIndex)
    local ItemId = GetInventoryItemID("player", SlotIndex)
    if ItemId == nil then return end
    local ItemUsable = select(1, CoAAssistant:IsUsableItem(ItemId, 1, 1, 1, false))
    local focusUsable = select(1, CoAAssistant:IsUsableItem(ItemId, 1, 1, 1, true))
    local itemCd = GetItemCDLeft(ItemId) * 10
    if itemCd > MAXTIME then itemCd = MAXTIME end
    SetSpellidColor(SPELLINFO_START + (SkillIndex * 2), SlotIndex + 1000)
    SetSpellInfoColor((SPELLINFO_START + 1) + (SkillIndex * 2), ItemUsable, focusUsable, itemCd)
end

local function SetSkillInfoById(SkillIndex, skillId)
    local skillUsable = select(1, CoAAssistant:IsUsableSpell(skillId, 1, 1, 1, false, false))
    local focusUsable = select(1, CoAAssistant:IsUsableSpell(skillId, 1, 1, 1, false, true))
    local spellCd = math.min(GetSpellCDLeft(skillId) * 10, MAXTIME)

    local spellCount = 0
    if type(GetSpellCount) == "function" then
        local ok, cnt = pcall(GetSpellCount, skillId)
        if ok and type(cnt) == "number" and cnt >= 0 then
            spellCount = math.min(math.floor(cnt), 255)
        end
    end

    local castingTime = select(7, GetSpellInfo(skillId))
    if (castingTime == nil) or (castingTime < 0) then castingTime = 0 end
    castingTime = castingTime / 100
    if castingTime > 250 then castingTime = 250 end

    SetSpellidColor(SPELLINFO_START + (SkillIndex * 2), skillId)
    SetSpellInfoByte((SPELLINFO_START + 1) + (SkillIndex * 2),
        castingTime, skillUsable, focusUsable, spellCount, spellCd)
end

local function OutputSpellInfo()
    local _, EngZhiYe, ClassID = UnitClass("player")
    ClassID = tonumber(ClassID) or 0
    if ClassID == 0 then ClassID = GetClassIDFromEngName(EngZhiYe) end
    local spellList = COASpells[ClassID] or {}
    local SkillIndex = 1
    for i = 1, #spellList do
        if SkillIndex > 895 then break end
        SetSkillInfoById(SkillIndex, spellList[i])
        SkillIndex = SkillIndex + 1
    end
    SetItemInfoByIndex(SkillIndex, INVSLOT_HAND or 10)
    SkillIndex = SkillIndex + 1
    SetItemInfoByIndex(SkillIndex, INVSLOT_TRINKET1 or 13)
    SkillIndex = SkillIndex + 1
    SetItemInfoByIndex(SkillIndex, INVSLOT_TRINKET2 or 14)
    SkillIndex = SkillIndex + 1
    SetSpellidColor(SPELLINFO_START + (SkillIndex * 2), 0)
    SetOutputColor((SPELLINFO_START + 1) + (SkillIndex * 2), 0, 0, 0)
end

local function ClearTargetParams()
    for i = 1, #TARGET_PARAM_IDS do
        SetParamValue(TARGET_PARAM_IDS[i], 0)
    end
end

local function OutputParam()
    if UnitHealthMax("player") == 0 then return end

    local TalentType = GetTalentType()
    local now = GetTime()
    if CoAAssistant.lastParamTime == 0 then CoAAssistant.lastParamTime = now end

    local _, EngZhiYe, ClassID = UnitClass("player")
    ClassID = tonumber(ClassID) or 0
    if ClassID == 0 then ClassID = GetClassIDFromEngName(EngZhiYe) end

    local nearCount, farCount = 0, 0
    local okEC, ecNear, ecFar = pcall(GetEnemyCount, 8, 30)
    if okEC then nearCount, farCount = ecNear or 0, ecFar or 0 end
    nearCount = tonumber(nearCount) or 0
    farCount = tonumber(farCount) or 0

    SetParamValue(0111, ClassID - 1)
    SetParamValue(0121, TalentType)
    SetParamValue(0164, now)

    local mainHealth, mainHealthMax, mainHealthPercent = GetUnitHealth("player")
    local mainPower, mainPowerMax, mainPowerType, mainPowerPercent = GetUnitPower("player")
    SetParamValue(0326, mainHealthPercent)
    SetParamValue(0346, mainPowerPercent)
    SetParamValue(0433, mainHealth)
    SetParamValue(0463, mainPower)

    -- COA 扩展监控参数：能量类型/副能量/符文图腾/武器附魔/暴击/攻强/法强/护甲/移速等
    OutputCoaExtraParams(now)

    -- COA 独立资源百分比：法力(type 0)/能量(type 3)/符文能量(type 6)
    -- 没有对应资源条时法力返回 100（Mana<th 不成立），能量/符文能量返回 0。
    local function CoaPowerPct(ptype)
        local mx = UnitPowerMax("player", ptype)
        if not mx or mx <= 0 then return nil end
        return UnitPower("player", ptype) * 100 / mx
    end
    SetParamValue(4726, CoaPowerPct(0) or 100)
    SetParamValue(4746, CoaPowerPct(3) or 0)
    SetParamValue(4766, CoaPowerPct(6) or 0)

    -- 真实公共冷却剩余秒数（Global Cooldown）
    local gcdLeft = 0
    local gcdStart, gcdDur = GetSpellCooldown(61304)
    if gcdStart and gcdDur and gcdDur > 0 then
        local left = gcdDur - GetTime() + gcdStart
        if left > 0 then gcdLeft = left end
    end
    SetParamValue(4826, gcdLeft)

    local stanceNow = GetShapeshiftForm()
    if CoAAssistant.lastStance ~= nil and CoAAssistant.lastStance ~= stanceNow then
        -- 切换姿态/形态会取消自动攻击
        CoAAssistant.autoAttacking = false
        CoAAssistant.lastMainHandTime = 0
        CoAAssistant.lastOffHandTime = 0
    end
    CoAAssistant.lastStance = stanceNow
    SetParamValue(0611, stanceNow)

    local InBattle = UnitAffectingCombat("player")
    SetParamValue(0621, InBattle)
    if InBattle then
        if BattleStartTime == nil or BattleStartTime == 0 then BattleStartTime = GetTime() end
        LastBattleTime = GetTime()
        SetParamValue(6022, 0)
        SetParamValue(0657, GetTime() - BattleStartTime)
    else
        BattleStartTime = 0
        if LastBattleTime == nil or (GetTime() - LastBattleTime) > 0.5 then
            SetParamValue(6022, 0)
        else
            SetParamValue(6022, 0x6363)
        end
        SetParamValue(0657, 0)
    end
    SetParamValue(0661, IsPlayerMoving())

    SetParamValue(0711, IsInGroup())
    SetParamValue(0721, IsInRaid())

    local partyIndex, partyHealth, tankIndex, tankHealth, validCount, count90, count80, count60, count40
    partyIndex, partyHealth, tankIndex, tankHealth, validCount, count90, count80, count60, count40 =
        GetPartyRaidHealth("PARTY")
    SetParamValue(0731, partyIndex)
    SetParamValue(0741, partyHealth)
    SetParamValue(0751, tankIndex)
    SetParamValue(0761, tankHealth)

    local CastingSpellId, CastingSpellName, CastingTime, CastLeftTime = GetUnitCastingInfo("player")
    SetParamValue(0833, CastingSpellId)
    SetParamValue(0856, CastingTime)
    SetParamValue(0865, CastLeftTime)

    local LastCastSpell, LastCastPast, IsSpellSuccess = GetLastCastSpell()
    SetParamValue(0933, LastCastSpell)
    SetParamValue(0941, IsSpellSuccess)
    SetParamValue(0966, LastCastPast)

    local succSpellID, succSpellName, succSpellPast = GetLastSuccessSpell()
    SetParamValue(1033, succSpellID)
    SetParamValue(1056, succSpellPast)

    if UnitExists("pet") then
        local petAlive = not UnitIsDead("pet")
        local petHp, petHpMax = UnitHealth("pet") or 0, UnitHealthMax("pet") or 0
        local petPw, petPwMax = UnitPower("pet") or 0, UnitPowerMax("pet") or 0
        SetParamValue(1111, petAlive)
        SetParamValue(1136, petHpMax > 0 and petHp * 100 / petHpMax or 0)
        SetParamValue(1141, petPwMax > 0 and petPw * 100 / petPwMax or 0)
    else
        SetParamValue(1111, 0)
        SetParamValue(1136, 0)
        SetParamValue(1141, 0)
    end

    if IsInRaid() then
        partyIndex, partyHealth, tankIndex, tankHealth, validCount, count90, count80, count60, count40 =
            GetPartyRaidHealth("RAID")
    end
    SetParamValue(1151, partyIndex)
    SetParamValue(1161, partyHealth)
    SetParamValue(1251, tankIndex)
    SetParamValue(1261, tankHealth)

    for i = 1, #COA_CUSTOM_PARAMS do
        local pid, gname = COA_CUSTOM_PARAMS[i][1], COA_CUSTOM_PARAMS[i][2]
        SetParamValue(pid, _G[gname])
    end

    local failSpellName, failTypeName, failSpellPast = GetLastFailSpell()
    SetParamValue(1333, GetStringCode(failSpellName))
    SetParamValue(1363, GetStringCode(failTypeName))
    SetParamValue(1433, GetStringCode(succSpellName))
    SetParamValue(1065, failSpellPast)

    local isShield = 0
    local offItemId = GetInventoryItemID("player", 17)
    if offItemId ~= nil then
        local itemName, itemLink, itemQuality, itemLevel, itemMinLevel, itemType, itemSubType, maxStack, equipSlot =
            GetItemInfo(offItemId)
        if equipSlot == "INVTYPE_SHIELD" or itemSubType == L["Shield"] or itemSubType == "Shield" then
            isShield = 1
        end
    end
    SetParamValue(1441, isShield)

    SetParamValue(1566, GetCoaTimer(now))
    SetParamValue(1611, validCount)
    SetParamValue(1621, count90)
    SetParamValue(1631, count80)
    SetParamValue(1641, count60)
    SetParamValue(1651, count40)

    -- 敌人数量每帧更新（无目标时也清掉旧值，避免残留）
    SetParamValue(2551, nearCount)
    SetParamValue(2561, farCount)

    if UnitExists("target") then
        SetParamValue(2011, 1)
        SetParamValue(2021, not UnitCanAttack("player", "target"))

        local isAttacking = 0
        if UnitCanAttack("player", "target") and not UnitIsDead("target") then
            if CoAAssistant.autoAttacking then isAttacking = 1 end
            if isAttacking == 0 and type(IsCurrentSpell) == "function" then
                local okA, rA = pcall(IsCurrentSpell, 6603)
                if okA and rA then isAttacking = 1 end
                if isAttacking == 0 then
                    local okN, sn = pcall(GetSpellInfo, 6603)
                    if okN and type(sn) == "string" and sn ~= "" then
                        local okB, rB = pcall(IsCurrentSpell, sn)
                        if okB and rB then isAttacking = 1 end
                    end
                end
            end
            if isAttacking == 0 then
                local swMain = CoAAssistant.lastMainHandTime or 0
                local swOff = CoAAssistant.lastOffHandTime or 0
                local mainSpd, offSpd = 2.0, 0
                if type(UnitAttackSpeed) == "function" then
                    local okS, ms, oms = pcall(UnitAttackSpeed, "player")
                    if okS and ms and ms > 0 then mainSpd = ms end
                    if okS and oms and oms > 0 then offSpd = oms end
                end
                if swMain > 0 and (now - swMain) <= (mainSpd + 0.6) then isAttacking = 1 end
                if swOff > 0 and offSpd > 0 and (now - swOff) <= (offSpd + 0.6) then isAttacking = 1 end
            end
        end
        if isAttacking == 1 then
            local mainPast = (CoAAssistant.lastMainHandTime or 0) == 0 and 255 or (now - CoAAssistant.lastMainHandTime)
            local offPast = (CoAAssistant.lastOffHandTime or 0) == 0 and 255 or (now - CoAAssistant.lastOffHandTime)
            local dodgePast = (CoAAssistant.lastDodgeTime or 0) == 0 and 255 or (now - CoAAssistant.lastDodgeTime)
            local parryPast = (CoAAssistant.lastParryTime or 0) == 0 and 255 or (now - CoAAssistant.lastParryTime)
            local resistPast = (CoAAssistant.lastResistTime or 0) == 0 and 255 or (now - CoAAssistant.lastResistTime)
            SetParamValue(2031, 1)
            local mainSpeed, offSpeed = 0, 0
            if type(UnitAttackSpeed) == "function" then
                local okS, ms, oms = pcall(UnitAttackSpeed, "player")
                if okS then mainSpeed = ms or 0; offSpeed = oms or 0 end
            end
            local mainLeft = mainSpeed - mainPast
            local offLeft = offSpeed - offPast
            if mainLeft < 0 then mainLeft = 0 end
            if offLeft < 0 then offLeft = 0 end
            SetParamValue(2235, mainLeft)
            SetParamValue(2245, offLeft)
            SetParamValue(2125, mainPast)
            SetParamValue(2135, offPast)
            SetParamValue(2145, dodgePast)
            SetParamValue(2155, parryPast)
            SetParamValue(2165, resistPast)
            local base, posBuff, negBuff = UnitAttackPower("player")
            base = base or 0; posBuff = posBuff or 0; negBuff = negBuff or 0
            local powerRatio = 0
            if base > 0 then powerRatio = (base + posBuff + negBuff) * 100 / base end
            SetParamValue(2262, powerRatio)
        else
            SetParamValue(2031, 0)
            SetParamValue(2125, 0)
            SetParamValue(2135, 0)
            SetParamValue(2145, 0)
            SetParamValue(2155, 0)
            SetParamValue(2165, 0)
        end

        SetParamValue(2041, CoAAssistant.autoShotStarted)
        if CoAAssistant.autoShotStarted == 1 then
            SetParamValue(2115, now - (CoAAssistant.lastAutoShotTime or now))
        else
            SetParamValue(2115, 0)
        end

        local _, targetEngClass, targetClassID = UnitClass("target")
        targetClassID = tonumber(targetClassID) or 0
        if targetClassID == 0 and targetEngClass then targetClassID = GetClassIDFromEngName(targetEngClass) end
        SetParamValue(2211, targetClassID)
        SetParamValue(2221, GetCreatureType("target"))

        local unitID, unitLevel = GetUnitIDLevel("target")
        SetParamValue(2333, unitID)
        SetParamValue(2341, unitLevel)
        SetParamValue(2351, GetTargetRole("target"))

        local targetHealth, targetHealthMax, targetHealthPercent = GetUnitHealth("target")
        local targetPower, targetPowerMax, targetPowerType, targetPowerPercent = GetUnitPower("target")
        SetParamValue(2426, targetHealthPercent)
        SetParamValue(2464, targetHealth)
        SetParamValue(2544, targetHealthMax)
        SetParamValue(2626, targetPowerPercent)
        SetParamValue(2664, targetPower)

        SetParamValue(2711, GetComboPoints("player", "target") or 0)
        if (BOSSID ~= nil) and (UnitGUID("target") == BOSSID) then
            SetParamValue(2721, 1)
        else
            SetParamValue(2721, 0)
        end
        if BOSSID == nil then
            MyParamTime = now
        elseif (now - MyParamTime) >= 20 then
            BOSSID = nil
        end
        SetParamValue(2746, GetDeadTime())

        SetParamValue(2811, UnitInParty("target") and (UnitName("target") ~= UnitName("player")))
        SetParamValue(2821, UnitInRaid("target") and (UnitName("target") ~= UnitName("player")))
        SetParamValue(2831, UnitIsPlayer("target"))
        SetParamValue(2841, UnitIsUnit("target", "player"))
        SetParamValue(2851, GetPartyIndex("target"))

        local maxRange = 200
        if rc then
            local okR, minRange, mr = pcall(rc.GetRange, rc, "target", true)
            if okR and mr then maxRange = mr end
        end
        if maxRange == nil or maxRange > 200 then maxRange = 200 end
        SetParamValue(2861, maxRange)

        SetParamValue(2911, GetUnitType("targettarget"))
        local ttHealth, ttHealthMax, ttHealthPercent = GetUnitHealth("targettarget")
        SetParamValue(2936, ttHealthPercent)

        local TargetCastingSpellID, TargetCastingSpellName, TargetCastingTime, TargetLeftTime =
            GetUnitCastingInfo("target")
        SetParamValue(2963, TargetCastingSpellID)
        SetParamValue(3044, GetStringCode(TargetCastingSpellName))
        SetParamValue(3066, TargetCastingTime)
        SetParamValue(4846, TargetLeftTime)
        SetParamValue(6151, (TargetCastingSpellName and TargetCastingSpellName ~= "") and 1 or 0)
        SetParamValue(6141, GetTargetEliteRank("target"))
        SetParamValue(3211, GetMeleeRangeState())
        SetParamValue(3231, GetChargeRangeState())

        local TTCastingSpellID, TTCastingName, TTCastingTime, TTLeftTime =
            GetUnitCastingInfo("targettarget")
        SetParamValue(1733, TTCastingSpellID)
        SetParamValue(3144, GetStringCode(TTCastingName))
        SetParamValue(3166, TTCastingTime)
    else
        ClearTargetParams()
    end

    if UnitExists("focus") then
        SetParamValue(4011, 1)
        SetParamValue(4021, not UnitCanAttack("player", "focus"))

        local _, focusEngClass, focusClassID = UnitClass("focus")
        focusClassID = tonumber(focusClassID) or 0
        if focusClassID == 0 and focusEngClass then focusClassID = GetClassIDFromEngName(focusEngClass) end
        SetParamValue(4031, focusClassID)
        local focusHealth, focusHealthMax, focusHealthPercent = GetUnitHealth("focus")
        local focusPower, focusPowerMax, focusPowerType, focusPowerPercent = GetUnitPower("focus")
        SetParamValue(4126, focusHealthPercent)
        local focusUnitID = GetUnitIDLevel("focus")
        SetParamValue(1863, focusUnitID)
        SetParamValue(4164, focusHealth)
        SetParamValue(4226, focusPowerPercent)
        SetParamValue(4264, focusPower)

        SetParamValue(4311, UnitInParty("focus") and (UnitName("focus") ~= UnitName("player")))
        SetParamValue(4321, UnitInRaid("focus") and (UnitName("focus") ~= UnitName("player")))
        SetParamValue(4331, UnitIsPlayer("focus"))
        SetParamValue(4341, UnitIsUnit("focus", "player"))
        SetParamValue(4351, GetUnitType("focustarget"))

        local focusMaxRange = 200
        if rc then
            local okR, minRange, mr = pcall(rc.GetRange, rc, "focus", true)
            if okR and mr then focusMaxRange = mr end
        end
        if focusMaxRange == nil or focusMaxRange > 200 then focusMaxRange = 200 end
        SetParamValue(4361, focusMaxRange)

        local ftHealth, ftHealthMax, ftHealthPercent = GetUnitHealth("focustarget")
        SetParamValue(4426, ftHealthPercent)

        local FocusCastingSpellID, FocusCastingSpellName, FocusCastingTime, FocusLeftTime =
            GetUnitCastingInfo("focus")
        SetParamValue(4453, FocusCastingSpellID)
        SetParamValue(4544, GetStringCode(FocusCastingSpellName))
        SetParamValue(4555, FocusCastingTime)
        SetParamValue(4565, FocusLeftTime)

        local FTCastingSpellID, FTCastingName, FTCastingTime, FTLeftTime =
            GetUnitCastingInfo("focustarget")
        SetParamValue(4644, GetStringCode(FTCastingName))
        SetParamValue(4666, FTCastingTime)
        SetParamValue(4866, FTLeftTime)
    else
        -- 清空焦点参数组 40..46 与焦点 ID（不触碰自定义参数组 18）；4565/4866 一并清零
        for g = 40, 46 do
            SetLargeNumColor(g, 0)
        end
        SetParamValue(1863, 0)
        SetParamValue(4565, 0)
        SetParamValue(4866, 0)
    end

    CoAAssistant.lastParamTime = now
end

function CoAAssistant:OnSpellRequest()
    OutputParam()
    OutputPlayerAura()
    OutputUnitAura("target", DESTAURA_START)
    OutputUnitAura("focus", FOCUSAURA_START)
    OutputSpellInfo()
end

-- ---- 战斗/施法事件跟踪 ----
local function resolve_spell_event(spell, rank, eventSpellID)
    local sid = 0
    if type(eventSpellID) == "number" and eventSpellID > 0 then
        sid = eventSpellID
    elseif type(spell) == "number" then
        sid = spell
    elseif type(spell) == "string" then
        sid = COATaSpells[spell .. (rank or "")] or COATaSpells[spell] or 0
    end
    local name = ""
    if type(spell) == "string" then
        name = spell
    elseif type(eventSpellID) == "number" and eventSpellID > 0 then
        name = select(1, GetSpellInfo(eventSpellID)) or ""
    elseif type(spell) == "number" then
        name = select(1, GetSpellInfo(spell)) or ""
    end
    return sid or 0, name
end

local core = CreateFrame("Frame", "CoAAssistantEvents", UIParent)
for _, ev in ipairs({
    "PLAYER_TARGET_CHANGED", "PLAYER_REGEN_DISABLED", "PLAYER_REGEN_ENABLED",
    "UNIT_ATTACK", "UNIT_AURA", "UNIT_TARGET", "UNIT_COMBAT",
    "UNIT_SPELLCAST_START", "UNIT_SPELLCAST_SUCCEEDED", "UNIT_SPELLCAST_FAILED",
    "UNIT_SPELLCAST_CHANNEL_START", "UNIT_SPELLCAST_CHANNEL_STOP", "UNIT_SPELLCAST_STOP",
    "COMBAT_LOG_EVENT_UNFILTERED", "START_AUTOREPEAT_SPELL", "STOP_AUTOREPEAT_SPELL",
}) do
    core:RegisterEvent(ev)
end
for _, ev in ipairs({ "PLAYER_ENTER_COMBAT", "PLAYER_LEAVE_COMBAT" }) do
    pcall(core.RegisterEvent, core, ev)
end

core:SetScript("OnEvent", function(_, event, ...)
    local now = GetTime()
    if event == "COMBAT_LOG_EVENT_UNFILTERED" then
        local _, subevent, sourceGUID, _, _, _, _, _ = ...
        local playerGUID = UnitGUID("player")
        if sourceGUID == playerGUID then
            if subevent == "SWING_DAMAGE" then
                local isOffHand = select(18, ...)
                if isOffHand then CoAAssistant.lastOffHandTime = now
                else CoAAssistant.lastMainHandTime = now end
            elseif subevent == "SWING_MISSED" then
                local missType = select(9, ...)
                local isOffHand = select(10, ...)
                if isOffHand then CoAAssistant.lastOffHandTime = now
                else CoAAssistant.lastMainHandTime = now end
                if missType == "DODGE" then CoAAssistant.lastDodgeTime = now
                elseif missType == "PARRY" then CoAAssistant.lastParryTime = now
                elseif missType == "RESIST" then CoAAssistant.lastResistTime = now end
            elseif subevent == "SPELL_MISSED" or subevent == "RANGE_MISSED" then
                local missType = select(12, ...)
                if missType == "DODGE" then CoAAssistant.lastDodgeTime = now
                elseif missType == "PARRY" then CoAAssistant.lastParryTime = now
                elseif missType == "RESIST" then CoAAssistant.lastResistTime = now end
            elseif subevent == "SPELL_CAST_FAILED" then
                local failSpellName = select(10, ...)
                local failTypeName = select(12, ...)
                CoAAssistant.failSpellName = failSpellName
                CoAAssistant.failTypeName = failTypeName
                CoAAssistant.failLastTime = now
                CoAAssistant.isSuccess = 0
            end
        end
        return
    end

    if event == "PLAYER_ENTER_COMBAT" then
        CoAAssistant.autoAttacking = true
    elseif event == "PLAYER_LEAVE_COMBAT" then
        CoAAssistant.autoAttacking = false
    elseif event == "PLAYER_TARGET_CHANGED" then
        CoAAssistant.lastMainHandTime = 0
        CoAAssistant.lastOffHandTime = 0
        CoAAssistant.lastDodgeTime = 0
        CoAAssistant.lastParryTime = 0
        CoAAssistant.lastResistTime = 0
    elseif event == "PLAYER_REGEN_ENABLED" then
        CoAAssistant.autoAttacking = false
    elseif event == "START_AUTOREPEAT_SPELL" then
        CoAAssistant.autoShotStarted = 1
        CoAAssistant.lastAutoShotTime = now
        return
    elseif event == "STOP_AUTOREPEAT_SPELL" then
        CoAAssistant.autoShotStarted = 0
        CoAAssistant.lastAutoShotTime = 0
        return
    end

    local unit, spell, rank, lineID, eventSpellID = ...
    if (event == "UNIT_SPELLCAST_SUCCEEDED") and (unit == "player") then
        local sid, sname = resolve_spell_event(spell, rank, eventSpellID)
        if sid == 75 or sid == 5019 then
            CoAAssistant.lastAutoShotTime = now
        else
            CoAAssistant.isSuccess = 1
            CoAAssistant.spellSent[sid] = now
            CoAAssistant.lastSentSpellID = sid
            CoAAssistant.lastSentSpellName = sname
            CoAAssistant.lastSuccessSpellID = sid
            CoAAssistant.lastSuccessSpellName = sname
            CoAAssistant.lastSentTime = now
            CoAAssistant.lastSuccessTime = now
        end
        if sname ~= "" and sname == CoAAssistant.failSpellName then
            CoAAssistant.failSpellName = nil
            CoAAssistant.failTypeName = nil
        end
    elseif (event == "UNIT_SPELLCAST_FAILED") and (unit == "player") then
        local sid, sname = resolve_spell_event(spell, rank, eventSpellID)
        CoAAssistant.isSuccess = 0
        CoAAssistant.lastSentSpellID = sid
        CoAAssistant.lastSentSpellName = sname
        CoAAssistant.spellSent[sid] = now
        CoAAssistant.failSpellName = sname
        CoAAssistant.failLastTime = now
    elseif ((event == "UNIT_SPELLCAST_CHANNEL_START") or (event == "UNIT_SPELLCAST_START")) and (unit == "player") then
        local sid, sname = resolve_spell_event(spell, rank, eventSpellID)
        CoAAssistant.isSuccess = 0
        CoAAssistant.lastSentSpellID = sid
        CoAAssistant.lastSentSpellName = sname
        CoAAssistant.castingSpellID = sid
        CoAAssistant.lastSentTime = now
    elseif ((event == "UNIT_SPELLCAST_STOP") or (event == "UNIT_SPELLCAST_CHANNEL_STOP")) and (unit == "player") then
        local sid, sname = resolve_spell_event(spell, rank, eventSpellID)
        CoAAssistant.lastSentSpellID = sid
        CoAAssistant.lastSentSpellName = sname
        CoAAssistant.castingSpellID = 0
    end
end)

-- 技能名 -> ID 映射（目标/焦点/玩家施法参数使用；其他职业只收读条技能）
-- 同时扫描当前职业已学的 5 码攻击技能，供 Param[3211] 近战范围判定使用
local function InitSpellNames()
    if type(COASpells) ~= "table" or type(GetSpellInfo) ~= "function" then return end
    local _, _, cid = UnitClass("player")
    cid = tonumber(cid) or 0
    local probes = {}
    for classId, list in pairs(COASpells) do
        if type(list) == "table" then
            for i = 1, #list do
                local sid = list[i]
                local nm, rank, _, _, _, _, castTime, minRange, maxRange = GetSpellInfo(sid)
                if nm ~= nil then
                    if classId == cid or (type(castTime) == "number" and castTime > 0) then
                        local key = nm .. (rank or "")
                        if COATaSpells[key] == nil then COATaSpells[key] = sid end
                        if COATaSpells[nm] == nil then COATaSpells[nm] = sid end
                    end
                    if classId == cid and type(maxRange) == "number" and maxRange > 0 and maxRange <= 6
                        and type(minRange) == "number" and minRange == 0 and (type(castTime) == "number" and castTime == 0) then
                        local okK, known = true, true
                        if type(IsSpellKnown) == "function" then
                            okK, known = pcall(IsSpellKnown, sid, false)
                            if not okK then known = true end
                        end
                        if known and #probes < 24 then
                            local dup = false
                            for j = 1, #probes do
                                if probes[j] == nm then dup = true; break end
                            end
                            if not dup then probes[#probes + 1] = nm end
                        end
                    end
                end
            end
        end
    end
    CoAAssistant.meleeProbes = probes
end

-- BOSSID 辅助宏（供 Param[2721] 使用）
local loginFrame = CreateFrame("Frame")
loginFrame:RegisterEvent("PLAYER_LOGIN")
loginFrame:SetScript("OnEvent", function()
    InitSpellNames()
    local bossMacroName = L["boss"]
    if type(GetMacroIndexByName) == "function" and GetMacroIndexByName(bossMacroName) == 0 then
        pcall(CreateMacro, bossMacroName, 1, "/script BOSSID=UnitGUID(\"target\");", false)
    end
end)

-- 每 0.1 秒采样并写入 GameParams
local driver = CreateFrame("Frame", "CoAAssistantDriver", UIParent)
driver:SetSize(1, 1)
driver:SetPoint("CENTER")
driver:Show()
local lastUpdateTime = 0
driver:SetScript("OnUpdate", function()
    local now = GetTime()
    if now - lastUpdateTime > 0.1 then
        lastUpdateTime = now
        CoAAssistant:OnSpellRequest()
    end
end)
