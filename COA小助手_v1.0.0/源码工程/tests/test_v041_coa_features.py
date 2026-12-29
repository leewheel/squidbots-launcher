# -*- coding: utf-8 -*-
"""COA 小助手 v0.4.1 特性离线测试：技能勾选/求值跳过、HotkeyEdit 捕获、一键自动分配与嵌套 ids 写入。"""
import io
import json
import os
import re
import shutil
import sys
import tempfile

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import coa_engine as E

_KS = json.load(open(os.path.join(BUILD, "data", "keyset_coa.json"), encoding="utf-8"))
BARB_ENTRIES = len(_KS["classes"]["BARBARIAN"]["steps"])

tmp = tempfile.mkdtemp(prefix="coa_v041_")
try:
    # ---- 1. disabled storage ----
    p = os.path.join(tmp, "cycle_disabled.json")
    assert E.get_disabled_steps("BARBARIAN", "cyc", p) == set()
    assert E.set_disabled_steps("BARBARIAN", "cyc", [5, 2, 5], p)
    assert E.get_disabled_steps("BARBARIAN", "cyc", p) == {2, 5}
    assert E.get_disabled_steps("WITCHDOCTOR", "cyc", p) == set()
    assert E.set_disabled_steps("BARBARIAN", "cyc", [], p)
    assert E.get_disabled_steps("BARBARIAN", "cyc", p) == set()
    print("disabled storage: OK")

    # ---- 2. Evaluator skips disabled steps ----
    ini = os.path.join(tmp, "t.INI")
    with io.open(ini, "w", encoding="gb18030") as f:
        f.write("[测试循环]\nCondition1=技能A:Param[2011]\nCondition2=技能B:Param[2011]\nCondition3=IDLE:Param[2011]\n")
    cyc = E.Cycle(ini)

    class FakeGP:
        def param(self, x):
            return 1.0 if int(x) == 2011 else 0.0
        def spell_cells(self):
            return {}
        def auras(self, start, limit=31):
            return {}

    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-A"},
        "技能B": {"kind": "spell", "spell": "技能B", "key": "ALT-B"},
    }}}}
    ev = E.Evaluator(FakeGP(), cyc, {}, ks)
    assert ev.choose("TEST") == ("技能A", "ALT-A", "spell")
    ev = E.Evaluator(FakeGP(), cyc, {}, ks, disabled_steps={1})
    assert ev.choose("TEST") == ("技能B", "ALT-B", "spell")
    ev = E.Evaluator(FakeGP(), cyc, {}, ks, disabled_steps={1, 2})
    assert ev.choose("TEST") is None
    print("evaluator disabled skip: OK")

    # ---- 3. HotkeyEdit capture ----
    from PySide6.QtCore import Qt, QEvent
    from PySide6.QtGui import QKeyEvent
    from PySide6.QtWidgets import QApplication
    import coa_qt as G
    app = QApplication.instance() or QApplication([])

    def press(w, key, mods=Qt.NoModifier):
        w.keyPressEvent(QKeyEvent(QEvent.KeyPress, key, mods))

    ed = G.HotkeyEdit("", allow_single=True)
    press(ed, Qt.Key_Control)
    assert ed.text() == ""
    press(ed, Qt.Key_F1, Qt.ControlModifier)
    assert ed.text() == "CTRL-F1", ed.text()
    press(ed, Qt.Key_1, Qt.AltModifier)
    assert ed.text() == "ALT-1", ed.text()
    press(ed, Qt.Key_3, Qt.ShiftModifier)
    assert ed.text() == "SHIFT-3", ed.text()
    press(ed, Qt.Key_F9)
    assert ed.text() == "F9", ed.text()
    press(ed, Qt.Key_Backspace)
    assert ed.text() == "", ed.text()
    ed2 = G.HotkeyEdit("", allow_single=False)
    press(ed2, Qt.Key_F9)
    assert ed2.text() == "", ed2.text()
    press(ed2, Qt.Key_H, Qt.ControlModifier)
    assert ed2.text() == "CTRL-H", ed2.text()
    press(ed2, Qt.Key_X, Qt.ControlModifier | Qt.AltModifier)
    assert ed2.text() == "CTRL-H", ed2.text()
    ed3 = G.HotkeyEdit("", multi=True)
    for k, m in ((Qt.Key_F10, Qt.NoModifier), (Qt.Key_P, Qt.AltModifier), (Qt.Key_1, Qt.ControlModifier)):
        press(ed3, k, m)
    assert ed3.text() == "F10;ALT-P;CTRL-1", ed3.text()
    press(ed3, Qt.Key_Backspace)
    assert ed3.text() == "F10;ALT-P", ed3.text()
    press(ed3, Qt.Key_Delete)
    assert ed3.text() == "", ed3.text()
    assert G.valid_hotkey("CTRL-F1", True) and G.valid_hotkey("Q", True)
    assert not G.valid_hotkey("Q", False) and not G.valid_hotkey("ALT-F4", True)
    assert not G.valid_hotkey("CTRL-ALT-K", True)
    print("HotkeyEdit capture: OK")

    # ---- 4. keydata 嵌套 ids 解析 / 自动分配 / 单条写入（临时副本）----
    src_addon = os.path.join(tmp, "addon")
    os.makedirs(src_addon)
    shutil.copyfile(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKeyData.lua"),
                    os.path.join(src_addon, "CoAKeyData.lua"))
    orig_src = io.open(os.path.join(src_addon, "CoAKeyData.lua"), encoding="utf-8").read()
    span = G.keydata_entries_span(orig_src, 12)
    assert span is not None
    block = orig_src[span[0]:span[1]]
    assert block.count('kind = "spell"') == BARB_ENTRIES, block.count('kind = "spell"')
    print("keydata brace-aware span: OK entries=%d" % BARB_ENTRIES)

    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "tester")
    os.makedirs(acc)
    with io.open(os.path.join(acc, "bindings-cache.wtf"), "w", encoding="utf-8") as f:
        f.write('bind ALT-A SPELL 我的占用键\nbind CTRL-B MACRO COAM01\n')
    old_addon_src = G.ADDON_SRC
    G.ADDON_SRC = src_addon
    try:
        class Dummy:
            cfg = {"client_dir": client}

        ok, msg, n, mapping = G.MainWindow._auto_assign_keydata(Dummy(), 12)  # BARBARIAN
        assert ok, msg
        assert n == BARB_ENTRIES, n
        assert len(set(mapping.values())) == n, "duplicate keys assigned"
        assert "ALT-A" not in mapping.values(), "user occupied key reused"
        newtext = io.open(os.path.join(src_addon, "CoAKeyData.lua"), encoding="utf-8").read()
        sp2 = G.keydata_entries_span(newtext, 12)
        blk2 = newtext[sp2[0]:sp2[1]]
        keys = re.findall(r'key\s*=\s*"([^"]+)"', blk2)
        assert len(keys) == BARB_ENTRIES and len(set(keys)) == BARB_ENTRIES, (len(keys), len(set(keys)))
        assert "ids = {" in blk2 and blk2.count("ids = {") == BARB_ENTRIES
        # 单条改键：不能动到别的条目，且保留 ids
        newk = next(k for k in ("SHIFT-F12", "SHIFT-F11", "CTRL-F12", "CTRL-F11")
                    if k not in mapping.values())
        ok, msg = G.MainWindow._write_keydata_desired(Dummy(), 12, "spell", "碾压", newk)
        assert ok, msg
        txt3 = io.open(os.path.join(src_addon, "CoAKeyData.lua"), encoding="utf-8").read()
        lines = [l.strip() for l in txt3.splitlines() if 'kind = "spell"' in l]
        hit = [l for l in lines if 'name = "碾压"' in l]
        assert len(hit) == 1 and ('key = "%s"' % newk) in hit[0] and "ids = {" in hit[0], hit
        others = [l for l in lines if 'name = "碾压"' not in l]
        assert all(('key = "%s"' % newk) not in l for l in others)
        print("auto assign / single key write: OK n=%d" % BARB_ENTRIES)
    finally:
        G.ADDON_SRC = old_addon_src
finally:
    shutil.rmtree(tmp, ignore_errors=True)
print("ALL COA v0.4.1 FEATURE TESTS PASSED")
