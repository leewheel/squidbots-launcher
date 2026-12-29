# -*- coding: utf-8 -*-
"""v1.0.0 交付版测试（COA）：
1. 监控条件/插件采样审查（静态标记 + Lua 运行验证：参数编码/光环/施法事件/目标清理/队伍布尔等）；
2. 旧品牌与旧插件标识清理检查；
3. 循环导入/导出、服务器共享循环（私有加密/只读/缓存防篡改）、动态键位条目。
"""
import base64
import hashlib
import io
import json
import os
import re
import shutil
import sys
import tempfile

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
os.environ.pop("COA_ASSISTANT_DATA_DIR", None)

import lupa
import coa_engine as E
from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
import coa_qt as G

assert G.APP_VERSION == "1.0.0", G.APP_VERSION
ADDON = os.path.join(BUILD, "addon", "CoAAssistant")
DATA = os.path.join(BUILD, "data")


def read(p):
    return io.open(p, encoding="utf-8").read()


# --------------------------------------------------------------------------- #
# 1. 静态审查：旧品牌清理 / 插件标记 / 参数目录
# --------------------------------------------------------------------------- #
print("=== 1. branding & source audit ===")
assert os.path.isdir(ADDON)
assert not os.path.isdir(os.path.join(BUILD, "addon", "Wow" + "SmtCoA"))
assert sorted(os.listdir(ADDON)) == [
    "CoAAssistant.lua", "CoAAssistant.toc", "CoADiag.lua", "CoAKey.lua",
    "CoAKeyData.lua", "CoALocalization.lua", "CoASpellID.lua",
    "LibRangeCheck-2.0.lua", "LibStub.lua",
]
toc = read(os.path.join(ADDON, "CoAAssistant.toc"))
assert "## Version: 1.0.0" in toc and "SavedVariables: CoAAssistantDB" in toc
assert ("Wow" + "Smt") not in toc

bad_re = re.compile("wow" + "smt|#wow" + "smtflag|smt" + "key|smt" + "imer|wow" + "smtc|" + chr(0x795E) + chr(0x9A6C) + r"|(?<![0-9A-Za-z])" + str(300 + 35) + r"(?![0-9A-Za-z])", re.I)
scan_files = [
    os.path.join(BUILD, "engine", "coa_engine.py"),
    os.path.join(BUILD, "gui", "coa_qt.py"),
    os.path.join(BUILD, "README.md"),
    os.path.join(BUILD, "tools", "build_coa_data.py"),
    os.path.join(BUILD, "tools", "build_exe.py"),
    os.path.join(BUILD, "tools", "deploy_addon.py"),
    os.path.join(BUILD, "tools", "version_info.txt"),
    os.path.join(BUILD, "tools", "build_protected.py"),
    os.path.join(BUILD, "tools", "launcher.py"),
] + [os.path.join(ADDON, f) for f in sorted(os.listdir(ADDON)) if f.endswith((".lua", ".toc"))]
for p in scan_files:
    txt = read(p)
    m = bad_re.search(txt)
    assert not m, "旧品牌残留 %s: %r" % (os.path.basename(p), m.group(0) if m else "")
print("clean branding: OK")

wow = read(os.path.join(ADDON, "CoAAssistant.lua"))
key = read(os.path.join(ADDON, "CoAKey.lua"))
diag = read(os.path.join(ADDON, "CoADiag.lua"))
loc = read(os.path.join(ADDON, "CoALocalization.lua"))
sid = read(os.path.join(ADDON, "CoASpellID.lua"))
kd = read(os.path.join(ADDON, "CoAKeyData.lua"))
for token in ("CoAGameParams", "COASpells", "COATaSpells", "COA_AURA_SLOTS = 63",
              "for i = 11, 2300 do", "UnitAura(unit, i, filter)",
              "GetTalentTabInfo", "GetSpellCount", "IsInGroup()", "IsInRaid()",
              "PLAYER_ENTER_COMBAT", "PLAYER_LEAVE_COMBAT", "INVTYPE_SHIELD",
              "PLAYER_ENTER_COMBAT", "COATIMER", "COAPARAM"):
    assert token in wow, token
assert "UnitDebuff(" not in wow and "UnitBuff(" not in wow
assert "SetParamValue(0711, IsInGroup())" in wow and "SetParamValue(0721, IsInRaid())" in wow
assert "SetParamValue(4566" not in wow and "SetParamValue(0533" not in wow
assert "while name and Index <= COA_AURA_SLOTS do" in wow
assert "coa_ensure_macro_entry" in key and "coa_enter_macro" not in key
assert "#coaassistantflag" in key and "COA_KEYDATA" in key and "CoAGameParams" in key
assert "COA_KEYDATA" in diag and "CoAGameParams" in diag and "CoASetClassBindings" in diag
assert '["Shield"] = "盾牌"' in loc and "COA_LOCALE" in loc
assert "COASpells = {" in sid and "COATaSpells = {}" in sid
assert "COA_KEYDATA = {" in kd

# 参数目录与引擎名称一致，移除 COA 未支持/旧版本遗留参数
src = read(os.path.join(BUILD, "gui", "coa_qt.py"))
cat_block = re.search(r"PARAM_CATALOG = \[(.*?)\n\]", src, re.S).group(1)
cat_ids = set(m.group(2) for m in re.finditer(r'\("([^"]+)",\s*"(\d+)",\s*"([^"]+)"\)', cat_block))
assert cat_ids == set(E.PARAM_NAMES), (cat_ids ^ set(E.PARAM_NAMES))
for pid in ("3211", "3221", "3231", "4566", "0533", "0366", "0511", "0521", "0531", "0541", "0551", "0561"):
    assert pid in cat_ids and pid in E.PARAM_NAMES, pid
for pid in ("4726", "4746", "4766", "4826", "1733", "0731", "0741", "1566"):
    assert pid in cat_ids, pid
assert ("SMT" + "IMER") not in src and ("神" + "马") not in src and ("SM" + "T") not in src
assert E.describe_expr("ItemUsable[1010]") == "手套(1010) 可用", E.describe_expr("ItemUsable[1010]")
assert E.describe_expr("ItemCD[1013]") == "饰品1(1013) 冷却剩余", E.describe_expr("ItemCD[1013]")
for token in ("def do_import_cycle", "def do_export_cycle", "def do_open_share_dialog",
              "def build_publish_payload", "def publish_cycles_to_server",
              "def refresh_shared_from_server", "def remove_shared_cycle",
              "共享循环", "未公开源码", "_add_keydata_entry"):
    assert token in src, token
print("addon / catalog / sharing markers: OK")

# --------------------------------------------------------------------------- #
# 2. Lua 运行时验证：采样/编码/光环/事件/清理
# --------------------------------------------------------------------------- #
print("=== 2. Lua addon runtime audit ===")
rt = lupa.LuaRuntime(unpack_returned_tuples=True)
rt.execute(r'''
_G = _G or {}
SlashCmdList = SlashCmdList or {}
WorldFrame = nil
__FRAMES = {}
__NOW = 100.0
T = {
    eng = "BARBARIAN", cid = 12, cn = "野蛮人",
    targetExists = true, targetHostile = true, targetDead = false,
    targetRange = 5,
    inCombat = false, group = false, raid = false,
    facing = 0, talentPts = {2, 5, 1},
    health = 1000, healthMax = 2000,
    power = 50, powerMax = 100, powerType = 1,
    targetHealth = 3000, targetHealthMax = 4000,
    targetPower = 20, targetPowerMax = 100, targetPowerType = 0,
    usable = true, spellCount = 3, inRange = 1,
    shield = true, pet = false, focusExists = true, focusCasting = false,
    auraTarget = true, autorepeat = 0,
}
function _set(k, v) T[k] = v end
function GetLocale() return "zhCN" end
function GetTime() return __NOW end
LibStub = function(name)
    return { GetRange = function(self, unit, raw)
        if unit == "target" then return 0, T.targetRange end
        return 0, 20
    end }
end
function CreateFrame(kind, name, parent)
    local f = { events = {}, scripts = {}, name = name }
    __NFRAMES = (__NFRAMES or 0) + 1
    __FRAMES[name or ("anon" .. tostring(__NFRAMES))] = f
    function f:RegisterEvent(e) self.events[e] = true end
    function f:SetScript(k, fn) self.scripts[k] = fn end
    function f:Show() end
    function f:Hide() end
    function f:SetSize(w, h) end
    function f:SetPoint() end
    function f:GetParent() return parent end
    return f
end
function UnitClass(u)
    if u == "player" then return T.cn, T.eng, T.cid end
    return u == "focus" and "焦点" or "目标", "TARGET", 13
end
function UnitHealth(u)
    if u == "player" then return T.health end
    if u == "target" then return T.targetHealth end
    if u == "targettarget" then return 100 end
    if u == "focus" then return 500 end
    if u == "pet" then return 100 end
    return 0
end
function UnitHealthMax(u)
    if u == "player" then return T.healthMax end
    if u == "target" then return T.targetHealthMax end
    if u == "targettarget" then return 200 end
    if u == "focus" then return 1000 end
    if u == "pet" then return 200 end
    return 0
end
function UnitPower(u, pt)
    if u == "player" then
        if pt == nil then return T.power end
        if pt == 0 then return 33 end
        if pt == 3 then return 44 end
        if pt == 6 then return 55 end
        return 0
    end
    if u == "target" then return T.targetPower end
    return 0
end
function UnitPowerMax(u, pt)
    if u == "player" then
        if pt == nil or pt == T.powerType then return T.powerMax end
        if pt == 0 or pt == 3 or pt == 6 then return 100 end
        return 0
    end
    if u == "target" then return T.targetPowerMax end
    return 0
end
function UnitPowerType(u)
    if u == "player" then return T.powerType end
    return T.targetPowerType
end
function UnitExists(u)
    if u == "target" then return T.targetExists end
    if u == "focus" then return T.focusExists end
    if u == "pet" then return T.pet end
    if u == "targettarget" then return T.targetExists end
    return false
end
function UnitCanAttack(a, b)
    if b == "target" then return T.targetHostile end
    return false
end
function UnitIsDead(u) return (u == "target") and T.targetDead or false end
function UnitIsPlayer(u) return u == "target" end
function UnitIsUnit(a, b) return a == b end
function UnitName(u) return (u == "player") and "玩家" or "目标" end
function UnitGUID(u)
    if u == "player" then return "0xF130000000000001" end
    if u == "target" then return "0xF1300000000000AB" end
    return nil
end
function UnitLevel(u) return 60 end
function UnitCreatureType(u) return "人型生物" end
function UnitAffectingCombat(u) return T.inCombat end
function UnitInParty(u) return false end
function UnitInRaid(u) return false end
function GetShapeshiftForm() return T.facing end
function GetSpellInfo(id)
    if id == 78 then return "测试法术", "", "icon", 0, false, 0, 2500, 0, 40 end
    if id == 6603 then return "攻击", "", "icon", 0, false, 0, 0, 0, 5 end
    return "技能" .. tostring(id), "", "icon", 0, false, 0, 1500, 0, 30
end
function GetSpellCooldown(id) return 0, 0, 0 end
function GetSpellCount(id) return T.spellCount end
function IsUsableSpell(name) return T.usable, false end
function IsSpellInRange(name, unit) return T.inRange end
function IsCurrentSpell(id) return false end
function UnitAttackSpeed(u) return 2.0, 0 end
function UnitAttackPower(u) return 100, 10, 0 end
function GetComboPoints(a, b) return 3 end
function GetInventoryItemID(u, slot)
    if slot == 17 then return 71775 end
    if slot == 10 then return 71776 end
    if slot == 13 then return 71777 end
    if slot == 14 then return 71778 end
    return nil
end
function GetItemInfo(id)
    if id == 71775 and T.shield then
        return "盾", "link", 4, 60, 1, "护甲", "盾牌", 1, "INVTYPE_SHIELD"
    end
    return "物品", "link", 4, 60, 1, "护甲", "饰品", 1, "INVTYPE_TRINKET"
end
function GetItemCooldown(id) return 0, 0 end
function IsUsableItem(id) return true, false end
function IsHelpfulItem(id) return true end
function IsHarmfulItem(id) return false end
function IsItemInRange(id, unit) return 1 end
function GetNumTalentTabs() return 3 end
function GetTalentTabInfo(i)
    return i, "天赋" .. i, "desc", "icon", T.talentPts[i] or 0, "bg", 0, true
end
function IsInGroup() return T.group end
function IsInRaid() return T.raid end
function GetNumPartyMembers() return T.group and 2 or 0 end
function GetNumRaidMembers() return T.raid and 5 or 0 end
function UnitGroupRolesAssigned(u) return "DAMAGER" end
function UnitCastingInfo(u)
    if u == "focus" and T.focusCasting then
        return "焦点施法", "", "", "", (__NOW - 2) * 1000, (__NOW + 1) * 1000, false, 0, false
    end
    return nil
end
function UnitChannelInfo(u) return nil end
function UnitAura(unit, i, filter)
    if unit == "player" and filter == "HELPFUL" and i == 1 then
        return "测试增益", "", "", 3, "", 10, __NOW + 5, "player", false, false, 12345
    end
    if unit == "target" and filter == "HARMFUL" and T.auraTarget and i == 1 then
        return "测试诅咒", "", "", 2, "", 8, __NOW + 3, "player", false, false, 55555
    end
    return nil
end
function GetNumMacros() return 1, 1 end
function GetMacroIndexByName(n) return 0 end
function GetMacroInfo(i) return "", "", "" end
function CreateMacro(n, icon, body, localFlag) return 1 end
function EditMacro(i, n, icon, body) return i end
function GetBindingAction(k) return "" end
function GetBindingKey(a) return "", "" end
function SetBinding(k, a) end
function SetBindingSpell(k, n) end
function SetBindingMacro(k, n) end
function SaveBindings() end
function GetCurrentBindingSet() return 1 end
function GetNumBindings() return 0 end
function GetBinding(i) return "", "", "", "" end
function GetActionInfo(slot) return nil end
function IsSpellKnown(id) return true end
function GetRuneCooldown(i) return 0, 0, false end
function GetRuneType(i) return 1 end
function InCombatLockdown() return T.inCombat end
''')
for fn in ("CoALocalization.lua", "CoASpellID.lua", "CoAKeyData.lua",
           "CoAAssistant.lua", "CoAKey.lua", "CoADiag.lua"):
    rt.execute(read(os.path.join(ADDON, fn)))
# 触发 PLAYER_LOGIN（插件登录初始化：技能名→ID 映射 + 首次键位绑定）
rt.execute(r'''
for name, f in pairs(__FRAMES) do
    if f.events and f.events["PLAYER_LOGIN"] and f.scripts and f.scripts["OnEvent"] then
        f.scripts["OnEvent"](f, "PLAYER_LOGIN")
    end
end
''')
ta_count = rt.eval("(function() local n=0 for k,v in pairs(COATaSpells) do n=n+1 end return n end)()")
assert ta_count > 100, ta_count


class GPView:
    def __init__(self, arr):
        self.arr = arr

    def param(self, p):
        return E.GameParams.param(self, p)

    def auras(self, start, limit=E.AURA_MAX):
        return E.GameParams.auras(self, start, limit)

    def spell_cells(self):
        return E.GameParams.spell_cells(self)


def gp_snapshot():
    gp = rt.globals().CoAGameParams
    arr = [0.0] + [float(gp[i]) for i in range(1, E.GP_SIZE + 1)]
    return GPView(arr)


def tick():
    rt.execute("CoAAssistant:OnSpellRequest()")
    return gp_snapshot()


gp = tick()
assert [gp.arr[i] for i in range(1, 9)] == [E.MAGIC + i - 1 for i in range(1, 9)]
assert gp.param(111) == 11 and gp.param(121) == 2, (gp.param(111), gp.param(121))
assert abs(gp.param(326) - 50.0) < 0.11 and abs(gp.param(346) - 50.0) < 0.11
assert abs(gp.param(463) - 50.0) < 0.01 and abs(gp.param(433) - 1000) < 0.01
assert abs(gp.param(4726) - 33.0) < 0.11 and abs(gp.param(4746) - 44.0) < 0.11
assert abs(gp.param(4766) - 55.0) < 0.11
assert gp.param(1441) == 1.0
assert abs(gp.param(2426) - 75.0) < 0.11 and abs(gp.param(2464) - 3000) < 0.01
assert gp.param(2551) == 1.0 and gp.param(2561) == 0.0
print("main params / talent / power / shield / enemy count: OK")

# 队伍布尔（不是人数）
rt.execute("_set('group', true); _set('raid', false)")
gp = tick()
assert gp.param(711) == 1.0 and gp.param(721) == 0.0, (gp.param(711), gp.param(721))
rt.execute("_set('group', true); _set('raid', true)")
gp = tick()
assert gp.param(721) == 1.0
print("IsInGroup/IsInRaid boolean: OK")

# 远距离敌人计数
rt.execute("_set('targetRange', 20)")
gp = tick()
assert gp.param(2551) == 0.0 and gp.param(2561) == 1.0, (gp.param(2551), gp.param(2561))
rt.execute("_set('targetRange', 5)")
gp = tick()

# 自动攻击状态（事件驱动 + 切形态清状态）
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "PLAYER_ENTER_COMBAT")')
gp = tick()
assert gp.param(2031) == 1.0, gp.param(2031)
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "PLAYER_LEAVE_COMBAT")')
gp = tick()
assert gp.param(2031) == 0.0
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "PLAYER_ENTER_COMBAT")')
rt.execute("_set('facing', 2)")
gp = tick()
assert gp.param(2031) == 0.0, "切姿态后应清除自动攻击状态"
print("auto-attack state: OK")

# 光环布局（玩家 buff / 目标 debuff 均按 AuraData 解码）
gp = tick()
pa = gp.auras(E.PLAYERAURA_START)
assert 12345 in pa, pa
t, cnt, own = pa[12345]
assert abs(t - 5.0) < 0.11 and cnt == 3 and own == 1, pa[12345]
ta = gp.auras(E.DESTAURA_START)
assert 55555 in ta and abs(ta[55555][0] - 3.0) < 0.11, ta
print("aura layout player/target: OK")

# 法术格
cells = gp.spell_cells()
blocks = re.findall(r"^\s*\{([0-9,]+)\},", sid, re.M)
first_ids = [int(x) for x in blocks[0].split(",") if x.strip()]
assert first_ids and first_ids[0] in cells, (first_ids[:1], list(cells)[:3])
cell = cells[first_ids[0]]
assert cell["usable"] == 1 and cell["focus"] == 1 and cell["count"] == 3, cell
assert cell["casttime"] in (15, 25), cell
print("spell cells: OK")

# 施法事件：SUCCEEDED/FAILED 用事件 spellID 记录（SpellPast/CastPast）
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "UNIT_SPELLCAST_SUCCEEDED", "player", "测试法术", "", 0, 78)')
rt.execute("__NOW = 105.0")
gp = tick()
assert gp.param(1033) == 78.0 and abs(gp.param(1056) - 5.0) < 0.02, (gp.param(1033), gp.param(1056))
assert gp.param(933) == 78.0 and abs(gp.param(966) - 5.0) < 0.02, (gp.param(933), gp.param(966))
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "START_AUTOREPEAT_SPELL")')
gp = tick()
assert gp.param(2041) == 1.0
rt.execute('local f = __FRAMES["CoAAssistantEvents"]; f.scripts["OnEvent"](f, "STOP_AUTOREPEAT_SPELL")')
gp = tick()
assert gp.param(2041) == 0.0
print("cast events / spell id / auto-shot: OK")

# 焦点施法 4555 不被清零；焦点消失时清理焦点参数但保留自定义参数
rt.execute("COAPARAM5 = 4; COAPARAM18 = 7; COAPARAM14 = 9; COAPARAM20 = 5; COAPARAM21 = 6")
rt.execute("_set('focusCasting', true); _set('focusExists', true)")
gp = tick()
assert abs(gp.param(4555) - 2.0) < 0.15, gp.param(4555)
assert gp.param(4011) == 1.0
rt.execute("_set('focusCasting', false); _set('focusExists', false)")
gp = tick()
assert gp.param(4011) == 0.0 and gp.param(4555) == 0.0
assert gp.param(1811) == 4.0 and gp.param(2361) == 7.0, (gp.param(1811), gp.param(2361))
# 无目标清理目标参数，但不能误清自定义参数组 20/23
rt.execute("_set('targetExists', false)")
gp = tick()
assert gp.param(2011) == 0.0 and gp.param(2426) == 0.0 and gp.param(2333) == 0.0
assert gp.param(1733) == 0.0 and gp.param(2551) == 0.0 and gp.param(2561) == 0.0
assert gp.param(1511) == 9.0 and gp.param(2051) == 5.0 and gp.param(2061) == 6.0
print("focus params / target clear / custom params preserved: OK")

# 未写入参数槽初始化为 0（无 1e12 垃圾）
assert gp.param(541) == 0.0 and gp.param(551) == 0.0
print("Lua runtime audit: OK")

# --------------------------------------------------------------------------- #
# 3. 循环共享（服务器模式）/ 私有循环只读 / 动态键位
# --------------------------------------------------------------------------- #
print("=== 3. rotation sharing (server model) / readonly / dynamic keydata ===")
tmp = tempfile.mkdtemp(prefix="coa_v050_")
old = {name: getattr(G, name) for name in (
    "DATA_DIR", "MY_CYCLES_DIR", "BUILTIN_CYCLES_DIR", "SHARED_CYCLES_DIR",
    "SHARED_META_PATH", "SHARED_ADDED_PATH", "KEYSET_PATH", "CONFIG_PATH", "ADDON_SRC")}
try:
    G.DATA_DIR = tmp
    G.MY_CYCLES_DIR = os.path.join(tmp, "my_cycles")
    G.BUILTIN_CYCLES_DIR = os.path.join(tmp, "rotations_coa")
    G.SHARED_CYCLES_DIR = os.path.join(tmp, "shared_cycles")
    G.SHARED_META_PATH = os.path.join(tmp, "shared_cycles_meta.json")
    G.SHARED_ADDED_PATH = os.path.join(tmp, "shared_added.json")
    G.KEYSET_PATH = os.path.join(tmp, "keyset_coa.json")
    G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
    shutil.copyfile(os.path.join(DATA, "keyset_coa.json"), G.KEYSET_PATH)
    G.ADDON_SRC = os.path.join(tmp, "addon", "CoAAssistant")
    shutil.copytree(ADDON, G.ADDON_SRC)
    cn = "野蛮人"
    os.makedirs(os.path.join(G.BUILTIN_CYCLES_DIR, cn), exist_ok=True)
    os.makedirs(os.path.join(G.MY_CYCLES_DIR, cn), exist_ok=True)
    src_cyc = os.path.join(DATA, "rotations_coa", cn, "野蛮人-残暴.INI")
    txt = E.read_text(src_cyc)
    with open(os.path.join(G.BUILTIN_CYCLES_DIR, cn, "野蛮人-残暴.INI"), "wb") as f:
        f.write(txt.encode("gb18030"))
    custom_txt = txt.replace("[野蛮人-残暴]", "[我的残暴]").replace("Desc=", "Desc=自定义 ", 1)
    with open(os.path.join(G.MY_CYCLES_DIR, cn, "我的残暴.INI"), "wb") as f:
        f.write(custom_txt.encode("gb18030"))
    cycs = G.list_class_cycles(cn)
    assert any(c["source"] == "builtin" and not c["readonly"] for c in cycs)
    assert any(c["source"] == "local" and c["name"] == "我的残暴" for c in cycs)
    locals_ = [c for c in cycs if c["source"] == "local"]
    assert [c["name"] for c in locals_] == ["我的残暴"], locals_

    metas = [c for c in cycs if c["name"] == "我的残暴"]
    pub = G.build_publish_payload(metas[0], "BARBARIAN", cn, "作者甲", True)
    priv = G.build_publish_payload(metas[0], "BARBARIAN", cn, "作者甲", False)
    assert pub["source_public"] and "content" in pub and "sealed" not in pub
    assert not priv["source_public"] and "sealed" in priv and "content" not in priv
    assert "Condition1" not in json.dumps(priv, ensure_ascii=False)
    raw_sealed = base64.b64decode(priv["sealed"])
    assert raw_sealed.startswith(b"COAS1")
    assert E.open_sealed_text(priv["sealed"]).startswith("[我的残暴]")

    # 模拟服务器私有循环本地缓存
    priv_inner = priv["sealed"]
    fname = "我的残暴-作者甲.coacyc"
    raw = base64.b64decode(priv_inner)
    G._write_shared_bytes(cn, fname, raw)
    entry = {
        "name": "我的残暴-作者甲", "original_name": "我的残暴", "desc": "共享私有",
        "class_token": "BARBARIAN", "class_cn": cn, "author": "作者甲",
        "server_id": "cid1", "share_id": "cid1", "source_public": False,
        "private": True, "visibility": "private",
        "imported_at": "2026-12-29 18:00:00", "updated_at": "2026-12-29 18:00:00",
        "file": fname, "sha256": hashlib.sha256(raw).hexdigest(), "sealed": priv_inner,
    }
    meta = G._load_shared_meta()
    meta["cycles"]["BARBARIAN/我的残暴-作者甲"] = entry
    G._save_shared_meta(meta)
    cycs2 = G.list_class_cycles(cn)
    shared = [c for c in cycs2 if c["source"] == "shared"]
    assert len(shared) == 1 and shared[0]["readonly"] and shared[0]["author"] == "作者甲"
    assert shared[0]["source_label"] == "共享·私有"
    sp = shared[0]["path"]
    assert open(sp, "rb").read().startswith(b"COAS1")
    assert E.read_text(sp).startswith("[我的残暴]")
    with open(sp, "wb") as f:
        f.write(b"tampered")
    cycs3 = G.list_class_cycles(cn)
    shared3 = [c for c in cycs3 if c["path"] == sp]
    assert shared3 and shared3[0]["name"] == shared[0]["name"], shared3
    assert open(sp, "rb").read().startswith(b"COAS1")
    meta_txt = read(G.SHARED_META_PATH)
    assert "Condition1" not in meta_txt and '"content"' not in meta_txt
    print("private seal / readonly / cache tamper-restore: OK")

    # GUI 只读守卫 + 动态键位条目
    win = G.MainWindow()
    try:
        win._timer.stop()
        win.ks = E.load_keyset(G.KEYSET_PATH)
        win._refresh_classes()
        cn = "野蛮人"
        win.token = "BARBARIAN"
        win._refresh_cycles()
        sh_row = None
        for r in range(win.tv_shared.rowCount()):
            m = win.tv_shared.item(r, 0).data(G.Qt.UserRole)
            if m and m.get("source") == "shared":
                sh_row = r
                break
        assert sh_row is not None, "共享循环应显示在下方共享循环表"
        win._refreshing = True
        win.tv_shared.selectRow(sh_row)
        win.tv_shared.setCurrentCell(sh_row, 1)
        win._refreshing = False
        win._on_shared_selection()
        assert win._sel_source == "shared"
        assert not win.btn_edit.isEnabled() and not win.btn_copy.isEnabled() and not win.btn_export.isEnabled()
        assert not win.btn_del.isEnabled() and win.btn_enable.isEnabled()
        assert win.btn_shared_keys.isEnabled() and win.btn_shared_remove.isEnabled()
        captured = []
        orig_msg = G.msg_info
        G.msg_info = lambda *a, **k: captured.append(a)
        try:
            win.do_edit_cycle()
            win.do_copy_cycle()
            win.do_export_cycle()
        finally:
            G.msg_info = orig_msg
        assert len(captured) == 3, captured
        ok, msg, entry = win._add_keydata_entry(12, "spell", "自定义测试技能", "ALT-Z",
                                                ids=[999999], skill="自定义测试技能")
        assert ok and entry.get("key") == "ALT-Z", (ok, msg, entry)
        kd_tmp = read(os.path.join(G.ADDON_SRC, "CoAKeyData.lua"))
        assert 'name = "自定义测试技能"' in kd_tmp and 'key = "ALT-Z"' in kd_tmp
        ks_tmp = E.load_keyset(G.KEYSET_PATH)
        assert ks_tmp["classes"]["BARBARIAN"]["steps"]["自定义测试技能"]["key"] == "ALT-Z"
        print("readonly buttons/guards + dynamic keydata: OK")
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
    assert G.remove_shared_cycle("BARBARIAN", "我的残暴-作者甲")
    assert not os.path.isfile(sp)
finally:
    for k, v in old.items():
        setattr(G, k, v)
    shutil.rmtree(tmp, ignore_errors=True)

print("\nCOA v1.0.0 delivery tests: OK")
