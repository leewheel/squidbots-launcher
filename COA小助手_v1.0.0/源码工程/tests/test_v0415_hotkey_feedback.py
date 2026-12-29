# -*- coding: utf-8 -*-
"""v0.4.15 热键反馈 / 脱战刚脱战脉冲测试（COA）：
1. 热键被门控（未启用循环 / 未启动单发）时除日志外在界面动作栏显示原因；
2. 刚脱战 0.5 秒脉冲 Param[6022]=0x6363 在启动瞬间不再误停循环，按脱战准备放行开怪；
3. 本次运行中进过战斗后再脱战（6022=0x6363）才自动停止循环。
"""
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

SRC = open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
assert "def _hotkey_hint(self, text):" in SRC
rl_src = SRC[SRC.index("    def _runner_loop(self, gen, interval, hold_ms):"):]
rl_src = rl_src[:rl_src.index("\n    def ")]
assert "CombatTracker" in rl_src and "tracker.update(gp)" in rl_src and "target_gate" in rl_src


class Label:
    def __init__(self):
        self.text = ""

    def setText(self, s):
        self.text = str(s)


class Dummy:
    def __init__(self, running=False):
        self.cfg = {}
        self.token = "RANGER"
        self.running = running
        self.logs = []
        self.action_label = Label()

    def _log(self, s):
        self.logs.append(str(s))

    def _hotkey_hint(self, text):
        return G.MainWindow._hotkey_hint(self, text)


# 1) 未启用循环按连发键（静默路径）：动作栏显示原因，仍不启动
d = Dummy()
assert G.MainWindow._prepare_active_cycle(d, silent=True) is False
assert "未启用循环" in d.action_label.text, d.action_label.text
assert "启用循环" in d.action_label.text, d.action_label.text
assert any("未启用循环" in x for x in d.logs)

# 2) 未启动循环按单发键：动作栏显示原因
d2 = Dummy(running=False)
G.MainWindow.do_single_step(d2)
assert "循环未启动" in d2.action_label.text, d2.action_label.text


# 3) runner：启动瞬间 6022=0x6363 不误停，正常放行脱战开怪；进战后脱战才自动停止
class FakeGP:
    def __init__(self, vals):
        self.pid = 4242
        self.vals = {4826: 0, 833: 0, 865: 0}
        self.vals.update(vals)
        self.cells = {}
        self._auras = {}

    def refresh(self):
        pass

    def param(self, k):
        return self.vals.get(int(k), 0.0)

    def spell_cells(self):
        return self.cells

    def auras(self, start, limit=31):
        return self._auras.get(start, {})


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


tmp = tempfile.mkdtemp(prefix="coa_v0415_")
try:
    ini = os.path.join(tmp, "c.INI")
    open(ini, "w", encoding="gb18030").write(
        "[开怪测试]\n"
        "Condition1=技能A:Param[2011]&Param[0621]\n"
        "Condition2=(宏)攻击:!Param[2031]\n"
    )
    cyc = E.Cycle(ini)
    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-C"},
        "(宏)攻击": {"kind": "macro", "macro_name": "COAM11", "key": "ALT-B"},
    }}}}
    cfg = {"background_mode": True, "stop_out_of_combat": True,
           "hold_ms": 25, "interval_ms": 10}

    # 启动时：有目标、脱战（621=0）且带刚脱战脉冲（6022=0x6363）
    gp = FakeGP({2011: 1, 2021: 0, 2426: 100, 621: 0, 6022: 0x6363, 2031: 0})
    st = Stub(cfg, gp, cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    time.sleep(0.30)
    assert "ALT-B" in st.sends, st.sends
    assert "ALT-C" not in st.sends, st.sends
    assert not any(k == "stop_auto" for k, _ in st.events), st.events
    assert t.is_alive(), "刚脱战脉冲不应把刚启动的循环停掉"

    # 进入战斗：恢复完整循环（技能A；COA 有 0.55s 同 GCD 按键间隔，等足时间）
    gp.vals.update({621: 1, 6022: 0, 2031: 1})
    time.sleep(0.85)
    assert "ALT-C" in st.sends, st.sends

    # 战斗中脱战：出现 6022=0x6363 -> 自动停止
    gp.vals.update({621: 0, 6022: 0x6363, 2031: 0})
    time.sleep(0.30)
    assert any(k == "stop_auto" for k, _ in st.events), st.events
    assert any(k == "log" and "自动停止循环" in str(p) for k, p in st.events), st.events
    t.join(timeout=1.0)
    assert not t.is_alive()
    print("COA v0.4.15 hotkey feedback + ooc pulse guard: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)

print("COA v0.4.15 tests: OK")
