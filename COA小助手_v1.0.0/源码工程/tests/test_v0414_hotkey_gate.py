# -*- coding: utf-8 -*-
"""v0.4.15 热键门控测试（COA）：
1. 未点「启用循环」时不再自动套用列表选中项，连发/单发热键静默忽略；
2. 未启动循环时单发键无效；
3. 热键事件走 from_hotkey=True，按钮点击仍给出提示。
"""
import os
import re
import sys

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
import coa_qt as G

assert G.APP_VERSION == "1.0.0", G.APP_VERSION

SRC_PATH = os.path.join(BUILD, "gui", "coa_qt.py")
src = open(SRC_PATH, encoding="utf-8").read()


def _block(src, header):
    i = src.index(header)
    m = re.search(r"\n    def ", src[i + 1:])
    return src[i:i + 1 + m.start()] if m else src[i:]


prep = _block(src, "    def _prepare_active_cycle(self, silent=False):")
assert "silent=False" in prep
assert "_selected_cycle_meta" not in prep, "未启用循环时不应自动套用列表选中项"
assert "未启用循环：请在" in prep
assert "if not cname:" in prep

single = _block(src, "    def do_single_step(self):")
assert "if not self.running:" in single
assert "循环未启动，单发键已忽略" in single
assert "_prepare_active_cycle(silent=True)" in single

toggle = _block(src, "    def do_toggle_start(self, from_hotkey=False):")
assert "_prepare_active_cycle(silent=from_hotkey)" in toggle

tick = _block(src, "    def _ui_tick(self):")
assert 'elif kind == "toggle":' in tick
assert "self.do_toggle_start(from_hotkey=True)" in tick
assert 'elif kind == "single":' in tick
assert "循环触发键：未启用循环，已忽略" in tick
assert "循环触发键：循环未启动，已忽略单发" in tick
assert 'clicked.connect(lambda: self.do_toggle_start())' in src
assert 'clicked.connect(self.do_toggle_start)' not in src


class Dummy:
    def __init__(self, cfg=None, running=False):
        self.cfg = {} if cfg is None else cfg
        self.token = "RANGER"
        self.running = running
        self.cycle = None
        self.logs = []
        self.selected_called = 0

    def _log(self, s):
        self.logs.append(str(s))

    def _hotkey_hint(self, text):
        return G.MainWindow._hotkey_hint(self, text)

    def _selected_cycle_meta(self):
        self.selected_called += 1
        return {"name": "列表选中项"}

    def _prepare_active_cycle(self, silent=False):
        return G.MainWindow._prepare_active_cycle(self, silent=silent)


# 1) active_cycle 为空：silent 模式下不自动启用、不连接、不弹窗
d = Dummy()
d.do_probe = lambda: (_ for _ in ()).throw(AssertionError("未启用循环时不应尝试连接游戏"))
assert G.MainWindow._prepare_active_cycle(d, silent=True) is False
assert d.selected_called == 0
assert not d.cfg.get("active_cycle")
assert any("未启用循环" in x for x in d.logs)

# 2) 按钮路径（silent=False）：给出提示，不自动启用
warns = []
old_info = G.msg_info
G.msg_info = lambda *a, **k: warns.append((a, k))
try:
    d2 = Dummy()
    assert G.MainWindow._prepare_active_cycle(d2, silent=False) is False
    assert d2.selected_called == 0
    assert warns and "启用循环" in str(warns[-1])
finally:
    G.msg_info = old_info

# 3) 未启动循环时按单发键：无效且不会调用 _prepare_active_cycle
class SingleDummy:
    def __init__(self):
        self.running = False
        self.cfg = {}
        self.logs = []
        self.prepare_calls = 0

    def _log(self, s):
        self.logs.append(str(s))

    def _hotkey_hint(self, text):
        return G.MainWindow._hotkey_hint(self, text)

    def _prepare_active_cycle(self, silent=False):
        self.prepare_calls += 1
        return True


sd = SingleDummy()
G.MainWindow.do_single_step(sd)
assert sd.prepare_calls == 0
assert any("循环未启动" in x for x in sd.logs)

# 4) 连发热键在未启用循环时：running 保持 False，只记录忽略
td = Dummy(running=False)
G.MainWindow.do_toggle_start(td, from_hotkey=True)
assert td.running is False
assert any("未启用循环" in x for x in td.logs)

# 5) 按钮点击（from_hotkey=False）同样不会启动，并给提示
warns2 = []
G.msg_info = lambda *a, **k: warns2.append((a, k))
try:
    td2 = Dummy(running=False)
    G.MainWindow.do_toggle_start(td2)
    assert td2.running is False
    assert warns2 and "启用循环" in str(warns2[-1])
finally:
    G.msg_info = old_info

print("\nCOA v0.4.15 hotkey gate tests: OK")
