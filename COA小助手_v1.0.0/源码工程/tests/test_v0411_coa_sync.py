# -*- coding: utf-8 -*-
"""v0.4.9~v0.4.11 同步测试（COA）：宏管理/控制槽/宏体识别、循环触发键清理、脱战开怪步骤。"""
import io
import json
import os
import shutil
import sys
import tempfile
import threading
import time

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import coa_engine as E
from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
import coa_qt as G

assert G.APP_VERSION == "1.0.0", G.APP_VERSION


class FakeGP:
    def __init__(self, vals=None):
        self.pid = 4242
        self.vals = {621: 0, 6022: 0, 2011: 1, 2021: 0, 2426: 100, 2861: 20}
        if vals:
            self.vals.update(vals)

    def refresh(self):
        pass

    def param(self, k):
        return self.vals.get(int(k), 0.0)

    def spell_cells(self):
        return {}

    def auras(self, start, limit=31):
        return {}


class Stub:
    def __init__(self, cfg, gp, cyc, ks):
        self.cfg = cfg
        self.gp = gp
        self.running = True
        self.paused = False
        self._pause_until = 0.0
        self._run_gen = 1
        self._closing = False
        self.cycle = cyc
        self.names = {}
        self._run_keyset = ks
        self._active_disabled = set()
        self.token = "TEST"
        self.events = []
        self.sends = []

    def _post(self, kind, payload):
        self.events.append((kind, payload))

    def _send_action_key(self, key, hold_ms, gp=None):
        self.sends.append(key)
        return True


# 1) 条件对 Param[0621] 的要求分析
cases = [
    ("!Param[0621]", True),
    ("!Param[0621]&Param[2861]>=17", True),
    ("Param[0621]=0", True),
    ("Param[0621]!=1", True),
    ("HaveBuff[潜行]&!Param[0621]", True),
    ("Param[0621]", False),
    ("Param[0621]=1", False),
    ("Param[0621]|!Param[0621]", False),
    ("!Param[0621]|Param[2011]", False),
    ("Param[2861]>=17", False),
    ("Param[2011]", False),
]
for expr, want in cases:
    ast, _ = E.parse_expr(expr)
    got = E.expr_requires_ooc(ast)
    assert got == want, (expr, got, want)
print("expr_requires_ooc: OK (%d cases)" % len(cases))

tmp = tempfile.mkdtemp(prefix="coa_v0411_")
try:
    # 2) Evaluator ooc_only 与 runner 脱战开怪
    ini = os.path.join(tmp, "c.INI")
    io.open(ini, "w", encoding="gb18030").write(
        "[开怪测试]\n"
        "Condition1=(宏)冲锋:!Param[0621]&Param[2861]>=17\n"
        "Condition2=技能A:Param[2011]&Param[0621]\n"
        "Condition3=技能B:!Param[0621]|Param[2011]\n"
    )
    cyc = E.Cycle(ini)
    ks = {"classes": {"TEST": {"steps": {
        "(宏)冲锋": {"kind": "macro", "macro_name": "COAM02", "key": "ALT-B",
                     "body": "#coaassistantflag\n/cast 冲锋"},
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-C"},
        "技能B": {"kind": "spell", "spell": "技能B", "key": "ALT-F"},
    }}}}
    cfg = {"background_mode": True, "stop_out_of_combat": True,
           "hold_ms": 25, "interval_ms": 10}
    gp = FakeGP({621: 0, 2861: 20, 2011: 1})
    ev = E.Evaluator(gp, cyc, {}, ks, ooc_only=True)
    assert ev.choose("TEST") == ("(宏)冲锋", "ALT-B", "macro"), ev.choose("TEST")
    gp2 = FakeGP({621: 0, 2861: 5, 2011: 1})
    ev2 = E.Evaluator(gp2, cyc, {}, ks, ooc_only=True)
    assert ev2.choose("TEST") is None, ev2.choose("TEST")
    gp.vals[621] = 1
    ev = E.Evaluator(gp, cyc, {}, ks, ooc_only=True)
    assert ev.choose("TEST") is None, ev.choose("TEST")
    ev = E.Evaluator(gp, cyc, {}, ks, ooc_only=False)
    assert ev.choose("TEST") == ("技能A", "ALT-C", "spell"), ev.choose("TEST")
    print("Evaluator ooc_only: OK")

    gp = FakeGP({621: 0, 2861: 20, 2011: 1})
    st = Stub(cfg, gp, cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(0.16)
    assert st.sends and set(st.sends) == {"ALT-B"}, st.sends
    assert "ALT-C" not in st.sends and "ALT-F" not in st.sends, st.sends
    assert any(k == "log" and "脱战" in str(p) for k, p in st.events), st.events
    gp.vals[621] = 1
    time.sleep(0.70)
    assert "ALT-C" in st.sends, st.sends
    assert any(k == "log" and "继续循环输出" in str(p) for k, p in st.events), st.events
    st.running = False
    st._closing = True
    t.join(timeout=1.0)
    assert not t.is_alive()
    print("runner loop OOC opener -> combat: OK")

    gp = FakeGP({621: 0, 2861: 5, 2011: 1})
    st = Stub(cfg, gp, cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(0.14)
    assert st.sends and set(st.sends) == {"ALT-F"}, st.sends
    assert "ALT-C" not in st.sends and "ALT-B" not in st.sends, st.sends
    st.running = False
    st._closing = True
    t.join(timeout=1.0)
    print("runner loop OOC fallback non-combat step: OK")

    # 没有目标：等待目标、不刷键
    gp = FakeGP({621: 0, 2861: 20, 2011: 0})
    st = Stub(cfg, gp, cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(0.14)
    assert st.sends == [], st.sends
    assert any(k == "action" and "等待目标" in str(p) for k, p in st.events), st.events
    st.running = False
    st._closing = True
    t.join(timeout=1.0)
    print("runner loop no-target wait: OK")

    # 3) 当前循环宏收集 + 干净宏体
    cyc2 = E.Cycle(os.path.join(tmp, "c.INI"))
    ms = E.collect_cycle_macros(cyc2, ks["classes"]["TEST"]["steps"])
    assert len(ms) == 1 and ms[0]["macro_name"] == "COAM02" and ms[0]["key"] == "ALT-B", ms
    assert E.clean_macro_body("#coaassistantflag\n/cast 冲锋\n") == "/cast 冲锋"
    print("collect_cycle_macros / clean_macro_body: OK")

    # 4) GameParams 控制槽写入请求（request_add_macros）
    class FakeProc:
        can_write = True

    g = E.GameParams.__new__(E.GameParams)
    g.proc = FakeProc()
    g.arr = [0.0] * (E.GP_SIZE + 1)
    g.base = 0x1000
    g.stride = 16
    g.refresh = lambda: None

    def _write_slot(index, value):
        g.arr[int(index)] = float(value)
        if int(index) == E.CTRL_MACRO_REQ:
            g.arr[E.CTRL_MACRO_ACK] = g.arr[E.CTRL_MACRO_REQ]
            g.arr[E.CTRL_MACRO_CREATED] = 2
            g.arr[E.CTRL_MACRO_UPDATED] = 1
            g.arr[E.CTRL_MACRO_EXISTED] = 3
            g.arr[E.CTRL_MACRO_FAILED] = 0
        return True

    g.write_slot = _write_slot
    r = g.request_add_macros(timeout=0.3)
    assert r["ok"] and r["created"] == 2 and r["updated"] == 1 and r["existed"] == 3 and r["failed"] == 0, r
    print("GameParams.request_add_macros: OK")

    # 5) 键位同步按宏体识别手动复制并改名的宏
    kd = os.path.join(tmp, "CoAKeyData.lua")
    ksp = os.path.join(tmp, "keyset_coa.json")
    io.open(kd, "w", encoding="utf-8").write(
        'COA_KEYDATA = {\n'
        '  [12] = { name = "BARBARIAN", cn = "野蛮人", entries = {\n'
        '    { kind = "macro", key = "ALT-A", name = "COAM01", body = "#coaassistantflag\\n/cast 技能A" },\n'
        '    { kind = "spell", key = "ALT-B", name = "碾压", ids = {1} },\n'
        '  }},\n'
        '}\n')
    json.dump({"classes": {"BARBARIAN": {
        "index": 12, "cn": "野蛮人", "steps": {
            "(宏)技能A": {"kind": "macro", "macro_name": "COAM01", "key": "ALT-A",
                       "body": "#coaassistantflag\n/cast 技能A"},
            "碾压": {"kind": "spell", "spell": "碾压", "key": "ALT-B"},
        }}}, "cycles": []}, io.open(ksp, "w", encoding="utf-8"), ensure_ascii=False)
    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "tester")
    svdir = os.path.join(acc, "SavedVariables")
    os.makedirs(svdir)
    os.makedirs(os.path.join(client, "Interface", "AddOns", "CoAAssistant"))
    sv = os.path.join(svdir, "CoAAssistant.lua")
    io.open(sv, "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n'
        '\t["actionbar_binds"] = {\n'
        '\t\t["SHIFT-F5"] = "macro:我的宏",\n'
        '\t},\n'
        '\t["macro_bodies"] = {\n'
        '\t\t["我的宏"] = "#showtooltip\\n/cast 技能A",\n'
        '\t},\n'
        '\t["actionbar_meta"] = { ["slots"] = 1 },\n'
        '}\n')
    time.sleep(0.02)
    r = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client,
                          os.path.join(tmp, "key_sync_state.json"),
                          os.path.join(tmp, "backups"), {"F9"}, "CoAAssistant", True)
    assert r["ok"], r.get("error")
    assert r["mapping"].get("macro:COAM01") == "SHIFT-F5", r["mapping"]
    assert 'kind = "macro", key = "SHIFT-F5", name = "COAM01"' in io.open(kd, encoding="utf-8").read()
    print("key sync recognizes renamed macro by body: OK")

    # 6) 循环触发键清理（残留循环/全局键冲突/重复）
    mydir = os.path.join(tmp, "my_cycles")
    os.makedirs(os.path.join(mydir, "测试职业"))
    for nm in ("循环A", "循环B"):
        io.open(os.path.join(mydir, "测试职业", nm + ".INI"), "w", encoding="gb18030").write(
            "[%s]\nCondition1=技能A:Param[2011]\n" % nm)
    old_my = G.MY_CYCLES_DIR
    G.MY_CYCLES_DIR = mydir
    try:
        ks2 = {"classes": {"TEST": {"cn": "测试职业"}}}
        cfg2 = {"toggle_key": "Q", "single_key": "F9", "cycle_keys": {
            "TEST/循环A": {"single": "F8", "burst": "Q"},
            "TEST/循环B": {"single": "F8", "burst": "F7"},
            "TEST/已删除": {"single": "F6", "burst": ""},
            "HUNTER/80兽王": {"burst": "F5"},
        }}
        ch = G.prune_stale_cycle_keys(cfg2, ks2)
        assert cfg2["cycle_keys"] == {
            "TEST/循环A": {"single": "F8", "burst": ""},
            "TEST/循环B": {"single": "", "burst": "F7"},
        }, cfg2["cycle_keys"]
        assert any("TEST/已删除" in x for x in ch) and any("HUNTER/80兽王" in x for x in ch), ch
        assert G.prune_stale_cycle_keys(cfg2, ks2) == []
        print("prune_stale_cycle_keys: OK")

        # MainWindow._prune_cycle_keys / _activate_cycle_ck stub checks
        old_save = G.save_config
        saved = []
        G.save_config = lambda c: saved.append(dict(c))
        try:
            mw = G.MainWindow.__new__(G.MainWindow)
            mw.cfg = dict(cfg2)
            mw.cfg["cycle_keys"] = {"TEST/已删除": {"single": "F6", "burst": ""}}
            mw.ks = ks2
            logs = []
            mw._log = lambda s: logs.append(s)
            ch2 = mw._prune_cycle_keys()
            assert ch2 and "TEST/已删除" not in mw.cfg["cycle_keys"] and saved, (ch2, saved)
            assert any("已清理" in x for x in logs), logs

            class DummyList:
                def blockSignals(self, *a): pass
                def setCurrentRow(self, *a): pass

            mw.token = "TEST"
            mw.cfg = {"active_class": "TEST", "active_cycle": "循环A", "cycle_keys": {}}
            mw._classes = ["TEST"]
            mw.class_list = DummyList()
            mw._refresh_cycles = lambda: None
            mw._update_bottom = lambda: None
            assert mw._activate_cycle_ck("TEST/不存在") is False
            assert mw.token == "TEST" and mw.cfg["active_cycle"] == "循环A", mw.cfg
            assert any("忽略失效" in x for x in logs), logs
            assert mw._activate_cycle_ck("TEST/循环B") is True
            assert mw.cfg["active_class"] == "TEST" and mw.cfg["active_cycle"] == "循环B", mw.cfg
        finally:
            G.save_config = old_save
    finally:
        G.MY_CYCLES_DIR = old_my

    src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
    assert "def save_trigger_keys" in src and "与全局热键重复" in src and "循环触发键不能与全局热键" in src
    assert "globals_ = _hotkey_combos_global(self.cfg)" in src
    assert 'make_btn("同步宏到游戏", None, "primary")' in src
    assert "复制当前宏" in src and "复制全部宏" in src
    print("COA trigger-key UI conflict guards: OK")

    # 7) 插件静态检查
    addon_src = io.open(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKey.lua"), encoding="utf-8").read()
    assert "COA_CTRL_REQ = 2088" in addon_src and "function CoAEnsureClassMacros()" in addon_src
    assert "macro_bodies" in addon_src and "EditMacro" in addon_src and "CreateMacro" in addon_src
    diag = io.open(os.path.join(BUILD, "addon", "CoAAssistant", "CoADiag.lua"), encoding="utf-8").read()
    assert 'arg == "macros"' in diag
    print("COA addon control channel/macro_bodies: OK")

    print("\nCOA v0.4.11 sync tests: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)
