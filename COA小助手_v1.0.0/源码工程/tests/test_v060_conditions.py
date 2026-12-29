# -*- coding: utf-8 -*-
"""v1.0.0 测试（COA）：
1. 监控参数扩展与位域安全（新增/恢复参数、神马编号别名 0533/4566）；
2. Lua 运行时采样验证：近战/冲锋范围、能量类型、副能量、符文/图腾、附魔、焦点/目标施法剩余、暴击/攻强/法强/护甲/移速/精英/队伍人数等；
3. GUI：下方「共享循环」页（默认显示、只读按钮、步骤页）、编辑器常用条件/参数搜索/技能补全、帮助简明版、下拉白底修复样式。
"""
import io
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

ADDON = os.path.join(BUILD, "addon", "CoAAssistant")
DATA = os.path.join(BUILD, "data")


def read(p):
    return io.open(p, encoding="utf-8").read()


print("=== 1. static audit: params / bitfields / UI markers ===")
assert G.APP_VERSION == "1.0.0", G.APP_VERSION
src = read(os.path.join(BUILD, "gui", "coa_qt.py"))
engine_src = read(os.path.join(BUILD, "engine", "coa_engine.py"))
wow = read(os.path.join(ADDON, "CoAAssistant.lua"))
toc = read(os.path.join(ADDON, "CoAAssistant.toc"))
assert "## Version: 1.0.0" in toc

# 1) 位域无重叠、槽位不侵入光环/法术格区域（游戏槽 Index = P//100 + 10，光环从 Index 63 起）
#    别名编号（0533→6053、4566→4565）按实际解码/写入编号检查位域
slots = {}
seen_p = set()
for pid in E.PARAM_NAMES:
    p = E.PARAM_ALIAS.get(int(pid), int(pid))
    if p in seen_p:
        continue
    seen_p.add(p)
    vi, off, ln = p // 100, (p % 100) // 10, p % 10
    assert off != 0 and ln != 0, "规范外编号 " + pid
    assert vi <= 62, "参数槽越界（会覆盖光环/法术格）: %s vi=%d" % (pid, vi)
    rln = ln - 4 if ln > 4 else ln
    sh = (off - rln) * 8
    assert 0 <= sh and sh + rln * 8 <= 48, "位域越界 %s sh=%d len=%d" % (pid, sh, rln)
    slots.setdefault(vi, []).append((pid, sh, sh + rln * 8))
for vi, lst in slots.items():
    bits = [0] * 48
    for pid, sh, en in lst:
        for b in range(sh, en):
            bits[b] += 1
    over = [b for b, c in enumerate(bits) if c > 1]
    assert not over, "参数位域重叠 slot=%d bits=%s: %s" % (vi, (min(over), max(over)), lst)
assert E.PARAM_ALIAS == {533: 6053, 4566: 4565}
print("bitfield layout / alias: OK")

# 2) 新参数在引擎、GUI 目录、插件写入点
new_pids = ("3211", "3221", "3231", "0366", "0533", "0511", "0521", "0531", "0541",
            "0551", "0561", "4566", "4846", "4866", "6111", "6121", "6131", "6141",
            "6151", "6222", "6242", "6262", "3263", "6061")
cat_block = re.search(r"PARAM_CATALOG = \[(.*?)\n\]", src, re.S).group(1)
cat_ids = set(m.group(2) for m in re.finditer(r'\("([^"]+)",\s*"(\d+)",\s*"([^"]+)"\)', cat_block))
assert cat_ids == set(E.PARAM_NAMES), (cat_ids ^ set(E.PARAM_NAMES))
for pid in new_pids:
    assert pid in cat_ids and pid in E.PARAM_NAMES, pid
for token in ("SetParamValue(3211", "SetParamValue(3221", "SetParamValue(3231", "SetParamValue(0366",
              "SetParamValue(6053", "SetParamValue(0511", "SetParamValue(0551", "SetParamValue(0561",
              "SetParamValue(4565", "SetParamValue(4846", "SetParamValue(4866", "SetParamValue(6111",
              "SetParamValue(6222", "SetParamValue(6242", "SetParamValue(6262", "SetParamValue(3263",
              "SetParamValue(6061", "GetSecondPower", "GetMeleeRangeState", "GetChargeRangeState",
              "GetWeaponEnchantLeft", "OutputRuneTotemParams", "OutputCoaExtraParams"):
    assert token in wow, token
assert "SetParamValue(0533" not in wow and "SetParamValue(4566" not in wow
assert E.describe_expr("Param[3211]=1") == "目标在近战范围内", E.describe_expr("Param[3211]=1")
assert E.describe_expr("Param[3211]=0") == "目标不在近战范围内", E.describe_expr("Param[3211]=0")
assert E.describe_expr("Param[4566]<=1.5") == "焦点施法剩余时间 ≤ 1.5", E.describe_expr("Param[4566]<=1.5")
assert E.describe_expr("Param[0533]>=3") == "副能量值 ≥ 3", E.describe_expr("Param[0533]>=3")
print("new param catalog / addon writers: OK")

# 3) GUI 交互 / 共享循环页 / 帮助 / 下拉样式标记
for token in ("self.tv_shared = QTableWidget(0, 6)",
              "def _on_shared_selection", "def do_refresh_shared_server", "def do_remove_shared_cycle",
              "def do_open_share_dialog", "共享循环",
              "EXPR_QUICK_PRESETS", "self.cb_quick = QComboBox()", "def _filter_params",
              "def _on_quick_activated", "QCompleter", "self.ed_param_filter"):
    assert token in src, token
qss_text = G.QSS
assert isinstance(qss_text, str) and len(qss_text) > 2000
for token in ("QComboBoxPrivateContainer", "QComboBox QAbstractItemView", "padding: 0px; margin: 0px",
              "QTabWidget::pane", "QTabBar::tab:selected"):
    assert token in qss_text, token
assert '(QPalette.Window, "#0d0a07")' in src
# 帮助简明性
html = G._help_html()
assert "三步上手" in html and "键位设置" in html and "自动匹配键位" in html and "双击共享循环" in html
assert "共享循环" in html and "常用条件" in html
assert 300 < len(G.HELP_TEXT) < 2600, len(G.HELP_TEXT)
assert len(html) < 8000, len(html)
for bad in ("VIP", "运营功能", "云端共享", "复刻"):
    assert bad not in html and bad not in G.HELP_TEXT, bad
print("ui markers / help / combobox qss: OK")

# --------------------------------------------------------------------------- #
# 2. Lua 运行时验证：新增监控参数采样
# --------------------------------------------------------------------------- #
print("=== 2. Lua runtime: extended monitor params ===")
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
    targetRange = 5, rangeMin = 0, rangeMax = 5,
    inCombat = false, group = false, raid = false,
    facing = 0, talentPts = {2, 5, 1},
    health = 1000, healthMax = 2000,
    power = 50, powerMax = 100, powerType = 1,
    targetHealth = 3000, targetHealthMax = 4000,
    targetPower = 20, targetPowerMax = 100, targetPowerType = 0,
    usable = true, spellCount = 3, inRange = 1,
    shield = true, pet = false, focusExists = true, focusCasting = false,
    auraTarget = true, autorepeat = 0,
    crit = 21.7, spellCrit = 25.2, ap = 100, apPos = 10, apNeg = 0,
    sp = 300, armor = 2500, groupMembers = 3, speed = 7.0,
    elite = "elite",
    runeReady = {true, true, true, true, true, true},
    runeTypes = {1, 1, 2, 3, 4, 4},
    totem = nil,
    cast = {},
    enchant = {true, 120, true, 60},
}
function _set(k, v) T[k] = v end
function GetTime() return __NOW end
function GetLocale() return "zhCN" end
LibStub = function(name)
    return {
        GetRange = function(self, unit, raw)
            if unit == "target" then return T.rangeMin, T.rangeMax end
            return 0, 20
        end,
        GetSmartMaxChecker = function(self, r)
            return function(unit)
                return T.inRange == 1
            end
        end,
    }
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
function UnitClassification(u) return T.elite end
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
function UnitAttackPower(u) return T.ap, T.apPos, T.apNeg end
function GetCritChance() return T.crit end
function GetRangedCritChance() return T.crit - 2 end
function GetSpellCritChance(school) return T.spellCrit end
function GetSpellBonusDamage(school) return T.sp end
function UnitArmor(u) return 1000, T.armor, T.armor, 0, 0 end
function GetNumGroupMembers() return T.groupMembers end
function GetUnitSpeed(u) return T.speed end
function GetComboPoints(a, b) return 3 end
function GetWeaponEnchantInfo()
    local e = T.enchant
    return e[1], (__NOW + e[2]) * 1000, 1, e[3], (__NOW + e[4]) * 1000, 1
end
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
    local c = T.cast and T.cast[u]
    if c then
        return c.name or "施法", "", "", "", (__NOW - (c.past or 0)) * 1000,
            (__NOW + (c.left or 0)) * 1000, false, 0, false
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
function GetRuneCooldown(i)
    local r = T.runeReady
    return 0, 0, (r and r[i]) and true or false
end
function GetRuneType(i)
    local r = T.runeTypes
    return (r and r[i]) or 1
end
function GetTotemTimeLeft(slot)
    local t = T.totem
    return (t and t[slot]) or 0
end
function InCombatLockdown() return T.inCombat end
''')
for fn in ("CoALocalization.lua", "CoASpellID.lua", "CoAKeyData.lua",
           "CoAAssistant.lua", "CoAKey.lua", "CoADiag.lua"):
    rt.execute(read(os.path.join(ADDON, fn)))
# 把 6603 加入当前职业技能列表，供近战范围探测
rt.execute("COASpells[12] = COASpells[12] or {}; COASpells[12][#COASpells[12] + 1] = 6603")
rt.execute(r'''
for name, f in pairs(__FRAMES) do
    if f.events and f.events["PLAYER_LOGIN"] and f.scripts and f.scripts["OnEvent"] then
        f.scripts["OnEvent"](f, "PLAYER_LOGIN")
    end
end
''')


class GPView:
    def __init__(self, arr):
        self.arr = arr

    def param(self, p):
        return E.GameParams.param(self, p)


def tick():
    rt.execute("CoAAssistant:OnSpellRequest()")
    gp = rt.globals().CoAGameParams
    arr = [0.0] + [float(gp[i]) for i in range(1, E.GP_SIZE + 1)]
    return GPView(arr)


# 设置目标/焦点/焦点目标都处于施法状态
rt.execute("T.cast = { target = {name='火球', past=1.0, left=2.5}, focus = {name='治疗', past=2.0, left=1.0}, focustarget = {name='寒冰箭', past=0.5, left=4.0} }")
gp = tick()
assert gp.param(3211) == 1.0, gp.param(3211)          # 近战范围内（IsSpellInRange=1）
assert gp.param(3231) == 0.0, gp.param(3231)          # 5 码不算 8~28
assert gp.param(3221) == 1.0, gp.param(3221)          # 怒气
assert abs(gp.param(366) - 33.0) < 0.11, gp.param(366)   # 副能量 %
assert abs(gp.param(533) - 33.0) < 0.01 and abs(gp.param(6053) - 33.0) < 0.01, gp.param(533)
assert gp.param(511) == 2.0 and gp.param(521) == 1.0 and gp.param(531) == 1.0 and gp.param(541) == 2.0, (
    gp.param(511), gp.param(521), gp.param(531), gp.param(541))
assert gp.param(551) == 120.0 and gp.param(561) == 60.0, (gp.param(551), gp.param(561))
assert abs(gp.param(4846) - 2.5) < 0.11 and gp.param(6151) == 1.0, (gp.param(4846), gp.param(6151))
assert abs(gp.param(4566) - 1.0) < 0.11 and abs(gp.param(4565) - 1.0) < 0.11, gp.param(4566)
assert abs(gp.param(4866) - 4.0) < 0.11, gp.param(4866)
assert gp.param(6141) == 1.0, gp.param(6141)           # 精英
assert gp.param(6111) == 22.0 and gp.param(6121) == 25.0, (gp.param(6111), gp.param(6121))
assert gp.param(6131) == 100.0, gp.param(6131)         # 7码/秒 = 100%
assert gp.param(6222) == 110.0 and gp.param(6242) == 300.0 and gp.param(6262) == 2500.0, (
    gp.param(6222), gp.param(6242), gp.param(6262))
assert gp.param(3263) == 2000.0 and gp.param(6061) == 3.0, (gp.param(3263), gp.param(6061))
print("new params values: OK")

# 范围/近战分支变化
rt.execute("_set('rangeMin', 8); _set('rangeMax', 28); _set('inRange', 0)")
gp = tick()
assert gp.param(3231) == 1.0, gp.param(3231)          # 8~28 码
assert gp.param(3211) == 0.0, gp.param(3211)          # IsSpellInRange=0
rt.execute("_set('rangeMin', 0); _set('rangeMax', 20); _set('inRange', 1)")
gp = tick()
assert gp.param(3211) == 0.0 and gp.param(3231) == 0.0
rt.execute("_set('rangeMin', 0); _set('rangeMax', 5); _set('inRange', 1)")
gp = tick()
print("range states: OK")

# 图腾分支（无可用符文）
rt.execute("_set('runeReady', {false, false, false, false, false, false}); _set('totem', {10, 20, 30, 40})")
gp = tick()
assert gp.param(511) == 10.0 and gp.param(521) == 20.0 and gp.param(531) == 30.0 and gp.param(541) == 40.0, (
    gp.param(511), gp.param(521), gp.param(531), gp.param(541))
rt.execute("_set('runeReady', {true, true, true, true, true, true}); _set('totem', nil)")
gp = tick()
print("rune/totem branch: OK")

# 无目标：目标扩展参数清零（自定义参数保留），焦点参数单独清理
rt.execute("COAPARAM5 = 4; COAPARAM18 = 7; COAPARAM20 = 5; COAPARAM21 = 6")
rt.execute("_set('targetExists', false)")
gp = tick()
for pid in (3211, 3231, 4846, 6141, 6151):
    assert gp.param(pid) == 0.0, (pid, gp.param(pid))
assert gp.param(1811) == 4.0 and gp.param(2361) == 7.0 and gp.param(2051) == 5.0 and gp.param(2061) == 6.0
assert abs(gp.param(4566) - 1.0) < 0.11 and abs(gp.param(4866) - 4.0) < 0.11
rt.execute("_set('targetExists', true); _set('focusExists', false)")
gp = tick()
assert gp.param(4566) == 0.0 and gp.param(4866) == 0.0, (gp.param(4566), gp.param(4866))
assert abs(gp.param(4846) - 2.5) < 0.11 and gp.param(6151) == 1.0, (gp.param(4846), gp.param(6151))
assert gp.param(1811) == 4.0 and gp.param(2361) == 7.0
print("target/focus clear isolation: OK")

# 属性缓存 0.5s 刷新
rt.execute("_set('crit', 33.0); __NOW = __NOW + 0.2")
gp = tick()
assert gp.param(6111) == 22.0, "0.5s 缓存内不应刷新"
rt.execute("__NOW = __NOW + 0.5")
gp = tick()
assert gp.param(6111) == 33.0, gp.param(6111)
print("attr cache refresh: OK")

# --------------------------------------------------------------------------- #
# 3. GUI：共享循环页 / 编辑器交互 / 下拉弹窗样式
# --------------------------------------------------------------------------- #
print("=== 3. GUI shared tab / editor presets / combo ===")
tmp = tempfile.mkdtemp(prefix="coa_v060_")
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
    txt = E.read_text(os.path.join(DATA, "rotations_coa", cn, "野蛮人-残暴.INI"))
    with open(os.path.join(G.BUILTIN_CYCLES_DIR, cn, "野蛮人-残暴.INI"), "wb") as f:
        f.write(txt.encode("gb18030"))
    custom_txt = txt.replace("[野蛮人-残暴]", "[我的残暴]").replace("Desc=", "Desc=自定义 ", 1)
    with open(os.path.join(G.MY_CYCLES_DIR, cn, "我的残暴.INI"), "wb") as f:
        f.write(custom_txt.encode("gb18030"))
    cycs = G.list_class_cycles(cn)
    assert any(c["source"] == "builtin" for c in cycs)
    assert any(c["source"] == "local" and c["name"] == "我的残暴" for c in cycs)

    win = G.MainWindow()
    try:
        win._timer.stop()
        win.ks = E.load_keyset(G.KEYSET_PATH)
        win.token = "BARBARIAN"
        win._refresh_classes()
        win._refresh_cycles()
        app.processEvents()
        # 底部只有一个共享循环区，不再有“当前循环步骤”页签
        assert not hasattr(win, "detail_tabs")
        assert not hasattr(win, "tv_steps")
        assert win.tv_shared.rowCount() == 1 and win.tv_cycles.rowCount() == 1
        meta0 = win.tv_shared.item(0, 0).data(G.Qt.UserRole)
        assert meta0.get("source") == "builtin" and meta0.get("source_label") == "内置脚本"
        assert win.tv_shared.item(0, 3).text() == "COA小助手"
        # 选中内置脚本：可编辑、可设置键位、不可移除缓存
        win._refreshing = True
        win.tv_shared.selectRow(0)
        win.tv_shared.setCurrentCell(0, 1)
        win._refreshing = False
        win._on_shared_selection()
        assert win._sel_source == "shared"
        assert win.btn_edit.isEnabled() and win.btn_copy.isEnabled() and win.btn_export.isEnabled()
        assert win.btn_enable.isEnabled() and win.btn_shared_keys.isEnabled() and not win.btn_shared_remove.isEnabled()
        # 选中我的循环：可编辑、无共享键位按钮
        win._refreshing = True
        win.tv_cycles.selectRow(0)
        win._refreshing = False
        win._on_my_cycle_selection()
        assert win._sel_source == "my"
        assert win.btn_edit.isEnabled() and not win.btn_shared_keys.isEnabled()
        print("shared panel / builtin editable / no tabs: OK")

        # 表达式选择器：常用条件 / 参数搜索 / 补全
        dlg = G.ExprPickerDialog(win, cycle_ctx=None, skill_choices=["侧翼攻击", "突击"])
        assert dlg.cb_quick.completer() is not None
        assert dlg.cb_target.completer() is not None
        assert dlg.cb_param.count() == len(G._param_catalog_rows())
        idx = next(i for i in range(dlg.cb_quick.count()) if dlg.cb_quick.itemText(i) == "目标在近战范围内")
        dlg._on_quick_activated(idx)
        assert dlg.lb_raw.text().endswith("Param[3211]"), dlg.lb_raw.text()
        assert dlg.lb_desc.text().endswith("目标在近战范围内"), dlg.lb_desc.text()
        # 目标血量 %
        idx = next(i for i in range(dlg.cb_quick.count()) if dlg.cb_quick.itemText(i) == "目标血量 %")
        dlg._on_quick_activated(idx)
        assert "Param[2426]" in dlg.lb_raw.text() and ">=" in dlg.lb_raw.text(), dlg.lb_raw.text()
        # 技能类预设：技能冷却剩余时间
        idx = next(i for i in range(dlg.cb_quick.count()) if dlg.cb_quick.itemText(i) == "技能冷却剩余时间")
        dlg._on_quick_activated(idx)
        assert dlg.cb_type.currentText() == "技能冷却剩余时间", dlg.cb_type.currentText()
        dlg.cb_target.setEditText("侧翼攻击")
        dlg._update_preview()
        assert "SpellCD" in dlg.lb_raw.text() and "侧翼攻击" in dlg.lb_raw.text(), dlg.lb_raw.text()
        assert "冷却剩余" in dlg.lb_desc.text(), dlg.lb_desc.text()
        # 参数搜索过滤
        dlg.ed_param_filter.setText("4846")
        app.processEvents()
        assert dlg.cb_param.count() == 1 and dlg.cb_param.currentData() == "4846"
        dlg.ed_param_filter.setText("近战")
        app.processEvents()
        assert any(dlg.cb_param.itemData(i) == "3211" for i in range(dlg.cb_param.count()))
        dlg.ed_param_filter.setText("")
        app.processEvents()
        assert dlg.cb_param.count() == len(G._param_catalog_rows())
        dlg.close()
        # 步骤编辑对话框：技能下拉带搜索补全
        sd = G.StepEditDialog(win, None, None, ["侧翼攻击", "突击"])
        assert sd.cb_skill.completer() is not None
        sd.close()
        print("expr picker presets / param search / completer: OK")
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
finally:
    for k, v in old.items():
        setattr(G, k, v)
    shutil.rmtree(tmp, ignore_errors=True)

print("\nCOA v1.0.0 conditions/UI tests: OK")
