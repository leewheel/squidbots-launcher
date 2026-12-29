# -*- coding: utf-8 -*-
"""v0.4.13 宏同步改造测试（COA）：
1. 插件登录/重载只原地创建/更新 插件宏，绝不删除重建，宏索引保持不变；
2. 控制槽 type=2 校对宏并重新绑定键位，战斗中返回失败；
3. 自动匹配键位可直接从 bindings-cache.wtf 读取插件自动绑定的 插件宏键位；
4. 界面按钮/提示改为“同步宏到游戏”，自动连接游戏无需启动循环。
"""
import io
import os
import shutil
import sys
import tempfile

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import lupa
import coa_engine as E

ADDON = os.path.join(BUILD, "addon", "CoAAssistant")

print("=== 1. COA plugin in-place macro ensure/update (no delete) ===")
rt = lupa.LuaRuntime(unpack_returned_tuples=True)
rt.execute(r'''
__MACROS = {}
__BINDS = {}
__FRAMES = {}
__DEL = 0
__COMBAT = false
COA_KEYDATA = {
    [12] = {
        name = "TEST", cn = "测试",
        entries = {
            { kind = "macro", key = "ALT-A", name = "COAM01", body = "#coaassistantflag\n/cast 技能A" },
            { kind = "spell", key = "ALT-B", name = "技能B" },
        },
    },
}
CoAGameParams = {}
function UnitClass(u) return "测试", "TEST", 12 end
function UnitAffectingCombat(u) return __COMBAT and 1 or nil end
function GetNumMacros()
    local ng, nc = 0, 0
    for _, m in ipairs(__MACROS) do if m.isLocal then nc = nc + 1 else ng = ng + 1 end end
    return ng, nc
end
function GetMacroIndexByName(name)
    for i, m in ipairs(__MACROS) do if m.name == name then return i end end
    return 0
end
function CreateMacro(name, icon, body, isLocal)
    __MACROS[#__MACROS + 1] = { name = name, icon = icon, body = body, isLocal = isLocal and true or false }
    return #__MACROS
end
function EditMacro(idx, name, icon, body)
    local m = __MACROS[idx]
    if m then m.name = name or m.name; m.body = body or m.body; return idx end
    return nil
end
function DeleteMacro(idx)
    __DEL = __DEL + 1
    if __MACROS[idx] then table.remove(__MACROS, idx) end
end
function GetMacroInfo(idx)
    local m = __MACROS[idx]
    if not m then return nil end
    return m.name, m.icon or 1, m.body or "", m.isLocal
end
function SetBindingMacro(key, name)
    if type(key) ~= "string" then return false end
    __BINDS[key] = "MACRO " .. tostring(name)
    return true
end
function SetBindingSpell(key, name)
    if type(key) ~= "string" then return false end
    __BINDS[key] = "SPELL " .. tostring(name)
    return true
end
function SetBinding(key, action) __BINDS[key] = action or ""; return true end
function GetBindingAction(key) return __BINDS[key] or "" end
function GetBindingKey(action)
    local keys = {}
    for k, v in pairs(__BINDS) do
        if v == action then keys[#keys + 1] = k end
    end
    table.sort(keys)
    return keys[1], keys[2]
end
function SaveBindings(x) return true end
function GetCurrentBindingSet() return 1 end
function CreateFrame()
    local f = { _events = {} }
    function f:RegisterEvent(ev) self._events[ev] = true end
    function f:SetScript(name, fn) self[name] = fn end
    __FRAMES[#__FRAMES + 1] = f
    return f
end
function __tick(dt)
    for _, f in ipairs(__FRAMES) do
        if f.OnUpdate then pcall(f.OnUpdate, f, dt) end
    end
end
''')
code = io.open(os.path.join(ADDON, "CoAKey.lua"), encoding="utf-8").read()
rt.execute(code)
created, updated, existed, failed = rt.globals()["CoASetClassBindings"]()
assert int(created) == 1 and int(failed) == 0, (created, updated, existed, failed)
idx0 = int(rt.eval("GetMacroIndexByName('COAM01')"))
assert idx0 == 1, idx0
meta = rt.eval("CoAAssistantDB.bind_meta")
assert int(meta["ok"]) == 2 and int(meta["fail"]) == 0, dict(meta)

# 改旧宏体 + 重复绑定同一个宏，再重绑：不删除宏、索引不变、内容原地修复、重复键清理
rt.execute("local n,ic,b=GetMacroInfo(1); EditMacro(1, n, ic, '#coaassistantflag\\n/cast 旧内容')")
rt.execute("__BINDS['SHIFT-X'] = 'MACRO COAM01'")
created2, updated2, existed2, failed2 = rt.globals()["CoASetClassBindings"]()
assert int(created2) == 0 and int(updated2) == 1 and int(failed2) == 0, (
    created2, updated2, existed2, failed2)
assert int(rt.eval("__DEL")) == 0, "plugin must not delete macros"
assert int(rt.eval("GetMacroIndexByName('COAM01')")) == idx0
body = str(rt.eval("select(3, GetMacroInfo(1))"))
assert "旧内容" not in body and "#coaassistantflag" in body, body
assert str(rt.eval("__BINDS['SHIFT-X'] or ''")) == "", rt.eval("__BINDS['SHIFT-X']")
coam01_keys = [k for k, v in dict(rt.eval("__BINDS")).items() if v == "MACRO COAM01"]
assert len(coam01_keys) == 1, coam01_keys
created3, updated3, existed3, failed3 = rt.globals()["CoASetClassBindings"]()
assert int(created3) == 0 and int(updated3) == 0 and int(existed3) == 1 and int(failed3) == 0
assert int(rt.eval("__DEL")) == 0
print("in-place ensure/update + duplicate bind cleanup: OK (idx stable)")

print("\n=== 2. COA control slot type=2 (ensure macros + rebind) ===")
rt.execute("__COMBAT=false")
rt.execute("CoAGameParams[2088]=41; CoAGameParams[2089]=2")
rt.globals()["__tick"](0.3)
assert int(rt.eval("CoAGameParams[2090]")) == 41
assert int(rt.eval("CoAGameParams[2094]")) == 0
assert int(rt.eval("CoAGameParams[2091]")) == 0
assert int(rt.eval("CoAGameParams[2093]")) == 1
assert int(rt.eval("__DEL")) == 0
rt.execute("__COMBAT=true")
rt.execute("CoAGameParams[2088]=42; CoAGameParams[2089]=2")
rt.globals()["__tick"](0.3)
assert int(rt.eval("CoAGameParams[2090]")) == 42
assert int(rt.eval("CoAGameParams[2094]")) == 1
print("control channel type=2 + combat guard: OK")

print("\n=== 3. request_add_macros(sync_bind=True) writes control type 2 ===")
class FakeProc:
    can_write = True

g = E.GameParams.__new__(E.GameParams)
g.proc = FakeProc()
g.arr = [0.0] * (E.GP_SIZE + 1)
g.base = 0x1000
g.stride = 16
g.refresh = lambda: None
seen = {}
def _write_slot(index, value):
    index = int(index)
    g.arr[index] = float(value)
    if index == E.CTRL_MACRO_TYPE:
        seen["type"] = float(value)
    if index == E.CTRL_MACRO_REQ:
        g.arr[E.CTRL_MACRO_ACK] = g.arr[E.CTRL_MACRO_REQ]
        g.arr[E.CTRL_MACRO_CREATED] = 0
        g.arr[E.CTRL_MACRO_UPDATED] = 2
        g.arr[E.CTRL_MACRO_EXISTED] = 4
        g.arr[E.CTRL_MACRO_FAILED] = 0
    return True
g.write_slot = _write_slot
r = g.request_add_macros(timeout=0.3, sync_bind=True)
assert r["ok"] and r["updated"] == 2 and r["existed"] == 4, r
assert seen.get("type") == 2.0, seen
r1 = g.request_add_macros(timeout=0.3)
assert r1["ok"] and seen.get("type") == 1.0, seen
print("GameParams.request_add_macros sync_bind: OK")

print("\n=== 4. auto-match reads plugin macro binds from bindings-cache.wtf live ===")
tmp = tempfile.mkdtemp(prefix="coa_v0413_")
try:
    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "ranger_acc")
    svdir = os.path.join(acc, "SavedVariables")
    os.makedirs(svdir)
    io.open(os.path.join(acc, "bindings-cache.wtf"), "w", encoding="utf-8").write(
        "bind ALT-A MACRO COAM01\n"
        "bind ALT-B SPELL 技能B\n")
    io.open(os.path.join(svdir, "CoAAssistant.lua"), "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n\t["bind_meta"] = { ["class_name"] = "RANGER" },\n}\n')
    ov = E.load_binding_overlay(client, class_token="RANGER")
    assert ov["class_match"] is not False, ov
    assert ov["macro"].get("COAM01") == "ALT-A", ov["macro"]
    assert ov["spell"].get("技能B") == "ALT-B", ov["spell"]
    assert not ov.get("actionbar_count"), ov.get("actionbar_count")
    print("live macro overlay without actionbar drag: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)

print("\n=== 5. plugin/gui static checks ===")
addon_src = io.open(os.path.join(ADDON, "CoAKey.lua"), encoding="utf-8").read()
assert "DeleteMacro" not in addon_src
assert "coa_ensure_macro_entry" in addon_src and "coa_ensure_macros" in addon_src
assert "EditMacro" in addon_src and "CreateMacro" in addon_src
assert "reqType == 2" in addon_src
gui_src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
assert 'make_btn("同步宏到游戏", None, "primary")' in gui_src
assert "request_add_macros(timeout=2.0, sync_bind=True)" in gui_src
assert 'make_btn("添加到游戏宏"' not in gui_src
assert "把宏拖到动作条或绑定按键后 /reload" not in gui_src
assert "无需手动添加到游戏宏" in gui_src and "也无需把宏拖到动作条" in gui_src
assert "宏管理直接连接游戏，不需要先启动循环" in gui_src
print("plugin/gui macro flow static checks: OK")

print("\nCOA v0.4.13 macro sync tests: OK")
