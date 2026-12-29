# -*- coding: utf-8 -*-
"""v0.4.8 源码保护测试（COA）：Cython 原生 .pyd、无源码/路径/docstring 泄露、入口极薄。"""
import io
import os
import subprocess
import sys

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROTECTED = os.path.join(BUILD, "_protected")
ENGINE = "coa_engine"
GUI = "coa_qt"

src_gui = io.open(os.path.join(BUILD, "gui", GUI + ".py"), encoding="utf-8").read()
assert 'APP_VERSION = "1.0.0"' in src_gui

bp = os.path.join(BUILD, "tools", "build_protected.py")
lp = os.path.join(BUILD, "tools", "launcher.py")
be = os.path.join(BUILD, "tools", "build_exe.py")
for p in (bp, lp, be):
    assert os.path.isfile(p), p
src_be = io.open(be, encoding="utf-8").read()
for token in ("build_protected.py", "PROTECTED_DIR", "launcher.py", "--hidden-import",
              GUI, ENGINE, "PROTECTED PYDS"):
    assert token in src_be, token
src_lp = io.open(lp, encoding="utf-8").read()
assert ("import " + GUI) in src_lp and ("import " + ENGINE) in src_lp
assert "from PySide6 import" in src_lp

# 重新编译，验证构建脚本可复现且中间文件不落地
r = subprocess.call([sys.executable, "-I", bp], cwd=BUILD)
assert r == 0, r
pyds = {}
for f in os.listdir(PROTECTED):
    if f.endswith(".pyd"):
        pyds[f.split(".")[0]] = os.path.join(PROTECTED, f)
assert ENGINE in pyds and GUI in pyds, list(pyds)
assert not [f for f in os.listdir(PROTECTED)
            if f.endswith((".c", ".obj", ".lib", ".exp", ".pdb", ".py"))], os.listdir(PROTECTED)
for mod in (ENGINE, GUI):
    b = open(pyds[mod], "rb").read()
    assert len(b) > 200000, (mod, len(b))
    for bad in ("SMProbe", "coa_assistant"):
        assert bad.encode() not in b, (mod, bad)
    for doc in ("coa_qt.py —— COA小助手桌面端", "与 旧 Tk 版（旧 Tk 版）功能对等", "数据流："):
        assert doc.encode("utf-8") not in b, (mod, doc)
print("protected build: OK", {k: os.path.getsize(v) for k, v in pyds.items()})

# 运行已编译的 pyd GUI（子进程，离屏）
snippet = r'''
import os, sys, tempfile, time, shutil
sys.path.insert(0, r"%s")
import coa_engine as E
import coa_qt as G
assert E.__file__.lower().endswith(".pyd"), E.__file__
assert G.__file__.lower().endswith(".pyd"), G.__file__
assert G.APP_VERSION == "1.0.0"
assert "btn_primary_up.png" in G.QSS
assert hasattr(E, "combat_gate")
from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
app.setStyleSheet(G.QSS)
G.load_theme_font(app)
tmp = tempfile.mkdtemp(prefix="v048_")
old_cfg = G.CONFIG_PATH
G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
win = G.MainWindow()
try:
    t0 = time.time()
    while not getattr(win, "_data_loaded", False) and time.time() - t0 < 10:
        app.processEvents(); time.sleep(0.05)
    assert getattr(win, "_data_loaded", False), "data not loaded"
    for key in ("settings", "monitor", "help", "cycles"):
        win.nav_btns[key].click(); app.processEvents()
    win.btn_reload_cycles.click(); app.processEvents()
finally:
    win._closing = True
    win._timer.stop(); win.close()
    G.CONFIG_PATH = old_cfg
    shutil.rmtree(tmp, ignore_errors=True)
print("PYD_GUI_OK")
''' % (PROTECTED,)
env = dict(os.environ)
env.setdefault("QT_QPA_PLATFORM", "offscreen")
p = subprocess.run([sys.executable, "-I", "-c", snippet], capture_output=True, text=True, env=env)
assert p.returncode == 0, (p.returncode, p.stdout[-2000:], p.stderr[-2000:])
assert "PYD_GUI_OK" in p.stdout, p.stdout[-2000:]
print("compiled GUI runtime: OK")

print("COA v0.4.8 protection tests: OK")
