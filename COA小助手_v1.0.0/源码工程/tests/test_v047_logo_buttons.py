# -*- coding: utf-8 -*-
"""v0.4.7 官方 Logo 与主按钮配色测试（COA）：官方 COA 徽记、铜金主按钮、无刺眼红色。"""
import io
import os
import shutil
import sys
import tempfile

from PIL import Image

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import coa_qt as G
from PySide6.QtWidgets import QApplication, QLabel

app = QApplication.instance() or QApplication([])
app.setStyleSheet(G.QSS)
G.load_theme_font(app)
assert G.APP_VERSION == "1.0.0", G.APP_VERSION

assert os.path.basename(G.LOGO_PATH) == "logo_coa.png", G.LOGO_PATH
for n in ("logo_wow.png", "logo_coa.png"):
    p = os.path.join(G.THEME_DIR, n)
    assert os.path.isfile(p) and os.path.getsize(p) > 1000, n
pm = G.logo_pixmap(44)
assert not pm.isNull() and pm.width() == 44 and pm.height() == 44, (pm.width(), pm.height())
img = pm.toImage()
assert any(img.pixelColor(x, y).alpha() > 0 for x in range(0, 44, 4) for y in range(0, 44, 4))
print("official logo: OK")

for state in ("up", "hover", "down", "disabled"):
    p = os.path.join(G.THEME_DIR, "btn_primary_%s.png" % state)
    assert os.path.isfile(p), p
assert not [f for f in os.listdir(G.THEME_DIR) if f.startswith("btn_red_")], "old red button assets remain"
assert "btn_red_" not in G.QSS and "btn_primary_up.png" in G.QSS
a = Image.open(os.path.join(G.THEME_DIR, "btn_primary_up.png")).convert("RGBA")
px = [(r, g, b) for r, g, b, al in a.getdata() if al > 100]
mean = [sum(c[i] for c in px) / len(px) for i in range(3)]
assert 45 <= mean[0] <= 110, mean
assert mean[1] >= mean[0] * 0.55, mean
assert mean[2] < mean[1], mean
print("copper primary buttons: OK mean=", [round(v, 1) for v in mean])

src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
assert "def logo_pixmap(" in src and "LOGO_PATH" in src
assert "logo.setPixmap(logo_pixmap(44))" in src and "logo.setPixmap(logo_pixmap(64))" in src

tmp = tempfile.mkdtemp(prefix="coa_v047_")
old_cfg = G.CONFIG_PATH
G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
try:
    win = G.MainWindow()
    try:
        win._timer.stop()
        logos = [lb for lb in win.findChildren(QLabel)
                 if lb.pixmap() is not None and not lb.pixmap().isNull() and lb.width() == 46]
        assert logos, "topbar official logo label not found"
        assert win.btn_header_start.property("variant") in ("success", "danger")
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
    print("official logo runtime: OK")
finally:
    G.CONFIG_PATH = old_cfg
    shutil.rmtree(tmp, ignore_errors=True)

print("COA v0.4.7 logo/button tests: OK")
