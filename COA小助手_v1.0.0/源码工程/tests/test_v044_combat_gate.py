# -*- coding: utf-8 -*-
"""v0.4.19 输出循环门控测试（COA）：
1. 目标闸门：无目标/目标死亡/友方目标等待，不发送按键；条件正向要求友方的循环放行友方；
2. 选中敌对目标后脱战也按完整循环输出开怪（但仍有 GCD/读条/0.55s 按键节流，不刷键）；
3. 脱战停止：本次连发真正进过战斗再脱战才停止；启动时残留战斗标记/刚脱战脉冲不误停；
4. 关闭脱战停止：有目标输出、脱战不停止。
"""
import io
import os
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


class FakeGP:
    def __init__(self):
        self.pid = 4243
        self.vals = {621: 0, 6022: 0, 2011: 1, 2021: 0, 2426: 100,
                     4826: 0, 833: 0, 865: 0, 2333: 31146, 2341: 60,
                     2544: 100000, 2211: 0}
        self.fail = False

    def refresh(self):
        pass

    def param(self, k):
        if self.fail:
            raise RuntimeError("read fail")
        return self.vals.get(int(k), 0.0)

    def spell_cells(self):
        return {}

    def auras(self, start, limit=63):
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


def _run(stub, secs):
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(stub, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(secs)
    return t


def _stop(t, stub):
    stub.running = False
    stub._closing = True
    t.join(timeout=1.0)
    assert not t.is_alive()


tmp = tempfile.mkdtemp(prefix="coa_v044_")
try:
    # 1) combat_gate 保留兼容
    gp = FakeGP()
    assert E.combat_gate(gp, False)[0] == "disabled"
    assert E.combat_gate(gp, True)[0] == "wait"
    gp.vals[621] = 1
    assert E.combat_gate(gp, True)[0] == "go"
    gp.vals[621] = 0
    gp.vals[6022] = 0x6363
    assert E.combat_gate(gp, True)[0] == "stop"
    gp.fail = True
    assert E.combat_gate(gp, True)[0] == "go"
    gp.fail = False
    gp.vals[6022] = 0
    print("CoA combat_gate unit: OK")

    # 2) target_gate 单元
    gp = FakeGP()
    ini = os.path.join(tmp, "c.INI")
    io.open(ini, "w", encoding="utf-8").write(
        "[战斗测试]\nCondition1=技能A:Param[2011]\n")
    cyc = E.Cycle(ini)
    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-B"},
    }}}}
    assert E.target_gate(gp, cyc) == "ok"
    gp.vals[2011] = 0
    assert E.target_gate(gp, cyc) == "none"
    gp.vals.update({2011: 1, 2021: 1})
    assert E.target_gate(gp, cyc) == "friendly"
    ini_heal = os.path.join(tmp, "heal.INI")
    io.open(ini_heal, "w", encoding="utf-8").write(
        "[治疗测试]\nCondition1=技能B:Param[2021]\n")
    cyc_heal = E.Cycle(ini_heal)
    assert cyc_heal.allows_friendly is True
    assert E.target_gate(gp, cyc_heal) == "ok"
    gp.vals.update({2021: 0, 2426: 0})
    assert E.target_gate(gp, cyc) == "dead"
    gp.vals[2426] = 100
    assert E.target_gate(gp, cyc) == "ok"
    print("CoA target_gate unit: OK")

    # 3) 脱战 + 有敌对目标：按完整循环输出开怪，但受 0.55s 按键节流不刷键
    cfg = {"background_mode": True, "stop_out_of_combat": True,
           "hold_ms": 25, "interval_ms": 10}
    gp = FakeGP()
    st = Stub(cfg, gp, cyc, ks)
    t = _run(st, 0.16)
    assert st.sends == ["ALT-B"], "脱战有目标应按循环发 1 次键（受节流）: %r" % (st.sends,)
    assert any(k == "log" and "当前脱战且有目标" in str(p) for k, p in st.events), st.events
    assert not any(k == "stop_auto" for k, _ in st.events), st.events
    _stop(t, st)
    print("CoA runner OOC target -> full rotation throttled: OK")

    # 4) 无目标 / 目标死亡 / 友方目标：不发送按键，提示等待
    for vals, key_txt in (({2011: 0}, "未选择目标"),
                          ({2011: 1, 2426: 0}, "目标已死亡"),
                          ({2011: 1, 2426: 100, 2021: 1}, "友方")):
        gp = FakeGP()
        gp.vals.update(vals)
        st = Stub(cfg, gp, cyc, ks)
        t = _run(st, 0.12)
        assert st.sends == [], (vals, st.sends)
        assert any(k == "log" and key_txt in str(p) for k, p in st.events), (vals, st.events)
        _stop(t, st)
    print("CoA runner target gate (none/dead/friendly): OK")

    # 5) 脱战停止：本次进过战斗后再脱战才停止；启动时 6022 脉冲不误停
    gp = FakeGP()
    gp.vals[6022] = 0x6363
    st = Stub(cfg, gp, cyc, ks)
    t = _run(st, 0.15)
    assert t.is_alive(), "启动时刚脱战脉冲不应停止循环"
    assert "ALT-B" in st.sends, st.sends
    gp.vals.update({621: 1, 6022: 0})
    time.sleep(0.15)
    gp.vals[621] = 0
    t.join(timeout=1.0)
    assert not t.is_alive(), "战斗后脱战应停止循环"
    assert any(k == "stop_auto" for k, _ in st.events), st.events
    assert any(k == "log" and "自动停止循环" in str(p) for k, p in st.events), st.events
    print("CoA runner stop after real combat: OK")

    # 6) 关闭脱战停止：脱战输出不停止，无目标仍等待
    gp = FakeGP()
    gp.vals[2011] = 0
    st = Stub(dict(cfg, stop_out_of_combat=False), gp, cyc, ks)
    t = _run(st, 0.10)
    assert st.sends == [], st.sends
    gp.vals[2011] = 1
    time.sleep(0.15)
    assert "ALT-B" in st.sends, st.sends
    gp.vals.update({621: 1})
    time.sleep(0.10)
    gp.vals.update({621: 0})
    time.sleep(0.12)
    assert t.is_alive(), "关闭脱战停止时脱战不应停止循环"
    assert not any(k == "stop_auto" for k, _ in st.events), st.events
    _stop(t, st)
    print("CoA runner stop_out_of_combat=False: OK")

    print("CoA v0.4.19 combat gate tests: OK")
finally:
    import shutil
    shutil.rmtree(tmp, ignore_errors=True)
