# -*- coding: utf-8 -*-
"""v0.4.12 修复测试（COA）：
1. 键位覆盖按运行中客户端目录 + 当前职业账号读取，禁止跨职业套用 插件键位；
2. 自动循环必须先有目标才动作，脱战有目标时执行可用开怪/铺垫步骤；
3. 运行中客户端目录解析。
"""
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
        self.vals = {621: 0, 6022: 0, 2011: 1, 2021: 0, 2426: 100, 2861: 20,
                     833: 0, 865: 0, 933: 0, 966: 999}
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


tmp = tempfile.mkdtemp(prefix="coa_v0412_")
try:
    # ---------- 1. 多账号/跨职业 overlay ----------
    client = os.path.join(tmp, "client")
    acc_r = os.path.join(client, "WTF", "Account", "ranger_acc")
    acc_b = os.path.join(client, "WTF", "Account", "barb_acc")
    for d in (os.path.join(acc_r, "SavedVariables"),
              os.path.join(acc_b, "SavedVariables")):
        os.makedirs(d)
    io.open(os.path.join(acc_r, "bindings-cache.wtf"), "w", encoding="utf-8").write(
        "bind ALT-B MACRO COAM01\n"
        "bind ALT-F SPELL 奥术射击\n"
        "bind ALT-C MACRO COAM02\n"
    )
    io.open(os.path.join(acc_r, "SavedVariables", "CoAAssistant.lua"), "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n'
        '\t["bind_meta"] = { ["class_name"] = "RANGER" },\n'
        '\t["actionbar_binds"] = { ["SHIFT-F5"] = "spell:奥术射击" },\n'
        '}\n'
    )
    # 野蛮人账号更新；旧的“按最新 mtime 选账号”会误选它
    io.open(os.path.join(acc_b, "bindings-cache.wtf"), "w", encoding="utf-8").write(
        "bind ALT-Z MACRO COAM01\n"
        "bind ALT-Y SPELL 碾压\n"
        "bind ALT-X MACRO COAM02\n"
    )
    io.open(os.path.join(acc_b, "SavedVariables", "CoAAssistant.lua"), "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n'
        '\t["bind_meta"] = { ["class_name"] = "BARBARIAN" },\n'
        '\t["actionbar_binds"] = { ["SHIFT-F6"] = "spell:碾压" },\n'
        '}\n'
    )
    old_t = time.time() - 200
    os.utime(os.path.join(acc_r, "bindings-cache.wtf"), (old_t, old_t))
    os.utime(os.path.join(acc_r, "SavedVariables", "CoAAssistant.lua"), (old_t, old_t))

    ov_r = E.load_binding_overlay(client, class_token="RANGER")
    assert ov_r["account"] == "ranger_acc" and ov_r["class_match"] is True, ov_r
    assert ov_r["macro"].get("COAM01") == "ALT-B" and ov_r["macro"].get("COAM02") == "ALT-C", ov_r["macro"]
    mini_ks = {"classes": {"RANGER": {"steps": {
        "(宏)奥术射击": {"kind": "macro", "macro_name": "COAM01", "key": "ALT-K"},
        "奥术射击": {"kind": "spell", "spell": "奥术射击", "names": ["奥术射击"], "key": "ALT-L"},
    }}}}
    hit, miss = E.apply_bind_overlay(mini_ks, "RANGER", ov_r)
    st = mini_ks["classes"]["RANGER"]["steps"]
    assert hit == 2 and miss == 0, (hit, miss, st)
    assert st["(宏)奥术射击"]["key"] == "ALT-B", st
    assert st["奥术射击"]["key"] == "SHIFT-F5", st  # 动作条优先

    ov_b = E.load_binding_overlay(client, class_token="BARBARIAN")
    assert ov_b["account"] == "barb_acc" and ov_b["class_match"] is True, ov_b
    ov_m = E.load_binding_overlay(client, class_token="MAGE")
    assert ov_m["class_match"] is False, ov_m
    ks_m = {"classes": {"MAGE": {"steps": {
        "寒冰箭": {"kind": "spell", "spell": "寒冰箭", "key": "ALT-M"},
    }}}}
    assert E.apply_bind_overlay(ks_m, "MAGE", ov_m) == (0, 0)
    assert ks_m["classes"]["MAGE"]["steps"]["寒冰箭"]["key"] == "ALT-M"
    print("COA class-aware account overlay: OK")

    # 运行中客户端目录解析（模拟）
    old_detect = G.E.detect_running_client_dir
    old_load = G.E.load_binding_overlay
    captured = {}

    def _fake_detect(prefer=None, image="Ascension.exe"):
        return r"X:\COA_Live\Client"

    def _fake_load(cdir=None, pid=None, class_token=None, var_file="CoAAssistant.lua"):
        captured["dir"] = cdir
        captured["token"] = class_token
        return {"macro": {}, "spell": {}, "class_match": None}

    G.E.detect_running_client_dir = _fake_detect
    G.E.load_binding_overlay = _fake_load
    try:
        class FakeWin:
            cfg = {"client_dir": r"X:\COA_Old\Client"}
            ks = {"classes": {"RANGER": {"steps": {}}}}
            token = "RANGER"

        G.MainWindow._effective_keyset(FakeWin(), "RANGER")
        assert captured.get("dir") == r"X:\COA_Live\Client", captured
        assert captured.get("token") == "RANGER", captured
    finally:
        G.E.detect_running_client_dir = old_detect
        G.E.load_binding_overlay = old_load
    print("COA running client dir resolution: OK")

    # ---------- 2. 目标闸门与脱战开怪 ----------
    ini = os.path.join(tmp, "c.INI")
    io.open(ini, "w", encoding="gb18030").write(
        "[开怪测试]\n"
        "Condition1=技能A:Param[2011]&Param[0621]\n"
        "Condition2=(宏)冲锋:!Param[0621]&Param[2861]>=17\n"
        "Condition3=技能B:Param[2011]\n"
    )
    cyc = E.Cycle(ini)
    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-C"},
        "技能B": {"kind": "spell", "spell": "技能B", "key": "ALT-B"},
        "(宏)冲锋": {"kind": "macro", "macro_name": "COAM02", "key": "ALT-F",
                     "body": "#coaassistantflag\n/cast 冲锋"},
    }}}}
    cfg = {"background_mode": True, "stop_out_of_combat": True,
           "hold_ms": 25, "interval_ms": 10}

    # 脱战 + 有目标：放行不要求战斗的步骤（技能B）与 !0621 开怪步骤
    gp = FakeGP({621: 0, 2011: 1, 2861: 5})
    ev = E.Evaluator(gp, cyc, {}, ks, ooc_start=True)
    assert ev.choose("TEST") == ("技能B", "ALT-B", "spell"), ev.choose("TEST")
    gp2 = FakeGP({621: 0, 2011: 1, 2861: 20})
    ev2 = E.Evaluator(gp2, cyc, {}, ks, ooc_start=True)
    assert ev2.choose("TEST") == ("(宏)冲锋", "ALT-F", "macro"), ev2.choose("TEST")
    # 战斗中恢复完整顺序：技能A 第一
    gp2.vals[621] = 1
    ev3 = E.Evaluator(gp2, cyc, {}, ks, ooc_start=False)
    assert ev3.choose("TEST") == ("技能A", "ALT-C", "spell"), ev3.choose("TEST")
    print("COA Evaluator ooc_start: OK")

    # 无目标：等待目标、不刷键（无论脱战开关）
    gp = FakeGP({2011: 0, 621: 0})
    st = Stub(cfg, gp, cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(0.18)
    assert st.sends == [], st.sends
    assert any(k == "action" and "等待目标" in str(p) for k, p in st.events), st.events
    assert any(k == "log" and "未选择目标" in str(p) for k, p in st.events), st.events
    st.cfg["stop_out_of_combat"] = False
    time.sleep(0.12)
    assert st.sends == [], st.sends
    st.cfg["stop_out_of_combat"] = True

    # 选到目标 + 脱战 + 勾选脱战停止：自动执行可用开怪步骤
    gp.vals.update({2011: 1, 621: 0, 2861: 5})
    time.sleep(0.35)
    assert "ALT-B" in st.sends, st.sends
    assert "ALT-C" not in st.sends, st.sends
    # 进战后恢复完整循环
    gp.vals[621] = 1
    time.sleep(0.75)
    assert "ALT-C" in st.sends, st.sends
    assert any(k == "log" and "继续循环输出" in str(p) for k, p in st.events), st.events
    st.running = False
    st._closing = True
    t.join(timeout=1.0)
    assert not t.is_alive()
    print("COA runner target wait -> OOC opener -> combat: OK")

    # 关闭脱战停止：无目标也等待；有目标自动开怪
    gp2 = FakeGP({2011: 0, 621: 0})
    st2 = Stub(dict(cfg, stop_out_of_combat=False), gp2, cyc, ks)
    t2 = threading.Thread(target=G.MainWindow._runner_loop, args=(st2, 1, 0.01, 25), daemon=True)
    t2.start()
    time.sleep(0.15)
    assert st2.sends == [], st2.sends
    gp2.vals[2011] = 1
    time.sleep(0.35)
    assert "ALT-F" in st2.sends, st2.sends
    assert "ALT-C" not in st2.sends, st2.sends
    st2.running = False
    st2._closing = True
    t2.join(timeout=1.0)
    print("COA runner stop_out_of_combat=False target gate: OK")

    # ---------- 3. 文案与插件回收旧绑定 ----------
    src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
    assert "等待目标" in src and "当前脱战且有目标" in src and "E.target_gate" in src and "E.CombatTracker" in src
    eng = io.open(os.path.join(BUILD, "engine", "coa_engine.py"), encoding="utf-8").read()
    assert "expr_ooc_allowed" in eng and "has_target" in eng and "target_gate" in eng and "CombatTracker" in eng and "find_account_for_class" in eng
    addon = io.open(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKey.lua"), encoding="utf-8").read()
    assert "CoAAssistantDB.bindings" in addon and "回收本插件上次记录的绑定键位" in addon
    print("COA UI/engine/plugin guards: OK")

    print("\nCOA v0.4.12 fix tests: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)
