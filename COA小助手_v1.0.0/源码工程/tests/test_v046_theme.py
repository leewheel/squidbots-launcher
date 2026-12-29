# -*- coding: utf-8 -*-
"""v0.4.6 官方 UI 主题测试（COA）：官方贴图/字体资源、主题样式、无通用图标按钮、打包配置。"""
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

import coa_qt as G
from PySide6.QtGui import QFontDatabase
from PySide6.QtWidgets import QApplication, QLabel, QSizePolicy

app = QApplication.instance() or QApplication([])
app.setStyleSheet(G.QSS)
fam = G.load_theme_font(app)
assert G.APP_VERSION == "1.0.0", G.APP_VERSION
assert fam == "ZYHei_FRIZQT" and "ZYHei_FRIZQT" in QFontDatabase.families()

REQ = [
    "frame_gold.png", "header_gold.png", "tooltip_frame.png",
    "btn_primary_up.png", "btn_primary_hover.png", "btn_primary_down.png", "btn_primary_disabled.png",
    "btn_dark_up.png", "btn_dark_hover.png", "btn_dark_down.png", "btn_dark_disabled.png",
    "tab_active.png", "tab_inactive.png", "check_off.png", "check_on.png",
    "scroll_knob.png", "scroll_up.png", "scroll_down.png", "combo_arrow.png",
    "ZYHei.ttf",
]
for name in REQ:
    p = os.path.join(G.THEME_DIR, name)
    assert os.path.isfile(p) and os.path.getsize(p) > 200, "missing theme asset: " + name
print("theme assets: OK (%d files)" % len(REQ))

for key in ["frame_gold.png", "header_gold.png", "btn_primary_up.png", "btn_dark_up.png",
            "tab_active.png", "tab_inactive.png", "check_off.png", "check_on.png",
            "combo_arrow.png", "ZYHei_FRIZQT"]:
    assert key in G.QSS, "QSS missing: " + key
urls = re.findall(r'url\("([^"]+)"\)', G.QSS)
assert len(urls) >= 20, len(urls)
for u in urls:
    assert os.path.isfile(u), "QSS url missing: " + u
print("theme QSS: OK (%d urls)" % len(urls))

gui_src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
assert "def load_theme_font(" in gui_src and "def _build_qss(" in gui_src
assert "⏎" not in gui_src and '" ； "' in gui_src
assert "self._nav_icons" not in gui_src
assert "if icon_name and not text:" in gui_src
assert 'setObjectName("iconBtn")' in gui_src
build_src = io.open(os.path.join(BUILD, "tools", "build_exe.py"), encoding="utf-8").read()
assert 'os.path.join(BUILD_DIR, "gui", "theme") + ";gui/theme"' in build_src
assert 'README_TXT = """COA小助手 v1.0.0' in build_src
print("theme wiring: OK")

b1 = G.make_btn("文字按钮", "edit")
b2 = G.make_btn("", "refresh")
assert b1.icon().isNull(), "text button should not carry generic icon"
assert not b2.icon().isNull(), "icon-only button should keep icon"

tmp = tempfile.mkdtemp(prefix="coa_v046_")
old_cfg = G.CONFIG_PATH
G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
try:
    win = G.MainWindow()
    try:
        win._timer.stop()
        assert win.layout().contentsMargins().left() == 12, win.layout().contentsMargins()
        assert win.btn_add.icon().isNull()
        assert win.btn_enable.icon().isNull()
        assert win.btn_reload_cycles.objectName() == "iconBtn"
        assert not win.btn_reload_cycles.icon().isNull()
        assert all(b.icon().isNull() for b in win.nav_btns.values())
        assert win.btn_auto_match.text() == "自动匹配键位"
        titles = [lb for lb in win.findChildren(QLabel) if lb.objectName() == "pageTitle"]
        assert titles, "no pageTitle labels"
        for lb in titles:
            assert lb.sizePolicy().horizontalPolicy() == QSizePolicy.Maximum, lb.text()
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
    print("theme main window runtime: OK")
finally:
    G.CONFIG_PATH = old_cfg
    shutil.rmtree(tmp, ignore_errors=True)

print("COA v0.4.6 theme tests: OK")
