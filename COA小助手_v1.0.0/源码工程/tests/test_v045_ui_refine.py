# -*- coding: utf-8 -*-
"""v0.4.5 UI 精致化测试（COA）：职业图标、双击循环打开键位设置、单一键位入口、文档清理。"""
import io
import os
import sys
import tempfile

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import coa_engine as E
from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
import coa_qt as G

tmp = tempfile.mkdtemp(prefix="coa_v045_")
old_cfg_path = G.CONFIG_PATH
G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
try:
    src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
    assert "CLASS_ICON_SVGS" in src and "CLASS_ICON_DIR" in src and "def class_icon(token, size=24):" in src
    assert "self.class_list.setIconSize(QSize(24, 24))" in src
    assert "item = QListWidgetItem(class_icon(token, 24), cn)" in src
    assert "circle_icon(color, 11)" not in src
    assert "name_item = QTableWidgetItem(class_icon(self.token, 18), c[\"name\"])" in src
    assert "self.cycle_class_icon.setPixmap" in src
    print("CoA class icon source wiring: OK")

    assert "self.tv_cycles.cellDoubleClicked.connect(lambda *_: self.do_show_keys())" in src
    assert "self.tv_cycles.cellDoubleClicked.connect(lambda *_: self.do_edit_cycle())" not in src
    assert 'make_btn("设置按键"' not in src
    assert "self.btn_keys" not in src
    print("CoA double click -> key settings wiring: OK")

    assert 'make_btn("自动匹配键位", "key"' in src
    assert 'make_btn("键位同步"' not in src
    assert "self.btn_sync" not in src
    assert "_bind_auto_key_button" not in src
    i = src.find("def do_show_keys(self):")
    j = src.find("def _auto_assign_keydata", i)
    dlg = src[i:j]
    assert 'make_btn("自动匹配键位"' not in dlg
    assert 'make_btn("键位同步"' not in dlg
    assert "键位设置" in dlg and "双击任意行可修改期望键位" in dlg
    print("CoA single key match entry: OK")

    ks = E.load_keyset(G.KEYSET_PATH)
    tokens = [tok for tok, _ in sorted(ks["classes"].items(), key=lambda kv: kv[1].get("index", 99))]
    assert len(tokens) == 21, len(tokens)
    assert "CLASS_ICON_DIR" in src and os.path.isdir(G.CLASS_ICON_DIR), G.CLASS_ICON_DIR
    missing = [t for t in tokens if not os.path.isfile(os.path.join(G.CLASS_ICON_DIR, t + ".png"))]
    assert not missing, "missing official class icons: %r" % missing
    for tok in tokens:
        assert tok in G.CLASS_ICON_SVGS, "missing icon svg: " + tok
        ic = G.class_icon(tok, 24)
        assert not ic.isNull()
        pm = ic.pixmap(24, 24)
        assert pm.width() >= 24 and pm.height() >= 24 and not pm.isNull()
        img = pm.toImage()
        n = 0
        for y in range(img.height()):
            for x in range(img.width()):
                if img.pixelColor(x, y).alpha() > 0:
                    n += 1
        assert n > 100, (tok, n)
    print("CoA class icons render: OK (%d classes)" % len(tokens))

    win = G.MainWindow()
    try:
        win._timer.stop()
        win.ks = ks
        win._refresh_classes()
        assert win.class_list.count() == len(tokens)
        for i in range(win.class_list.count()):
            assert not win.class_list.item(i).icon().isNull()
        assert win.class_list.iconSize().width() == 24
        assert not hasattr(win, "btn_keys")
        assert hasattr(win, "btn_auto_match")
        assert win.btn_auto_match.text() == "自动匹配键位"
        called = []
        win.do_show_keys = lambda: called.append(1)
        win.tv_cycles.cellDoubleClicked.emit(0, 0)
        assert called == [1], called
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
    print("CoA main window runtime: OK")

    html = G._help_html()
    for bad in ["不含 VIP", "云端共享", "运营功能", "工作目录：", "原版兼容", "设置按键", "键位同步"]:
        assert bad not in html, "help still has: " + bad
    assert "键位设置" in html and "自动匹配键位" in html and "双击共享循环" in html
    assert "VIP" not in G.HELP_TEXT and "运营功能" not in G.HELP_TEXT and "复刻" not in G.HELP_TEXT
    readme = io.open(os.path.join(BUILD, "README.md"), encoding="utf-8").read()
    for bad in ["不含 VIP", "云端共享", "运营功能", "工作目录"]:
        assert bad not in readme, "README still has: " + bad
    bt = io.open(os.path.join(BUILD, "tools", "build_exe.py"), encoding="utf-8").read()
    for bad in ["不含 VIP", "云端共享", "运营功能", "工作目录"]:
        assert bad not in bt, "build_exe still has: " + bad
    print("CoA docs cleaned: OK")
    print("CoA v0.4.5 UI refine tests: OK")
finally:
    G.CONFIG_PATH = old_cfg_path
    import shutil
    shutil.rmtree(tmp, ignore_errors=True)
