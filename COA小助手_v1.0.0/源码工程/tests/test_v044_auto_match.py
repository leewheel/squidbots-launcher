# -*- coding: utf-8 -*-
"""v0.4.4 自动匹配键位测试（COA）：工具栏「自动匹配键位」走键位同步（优先已有绑定/动作条），保留嵌套 ids。"""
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

tmp = tempfile.mkdtemp(prefix="coa_v044am_")
try:
    src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
    assert 'make_btn("自动匹配键位", "key"' in src
    assert 'self.btn_auto_match.clicked.connect(lambda: self.do_auto_match_keys(parent=self))' in src
    assert "def do_auto_match_keys(self, parent=None):" in src
    assert 'return self.do_sync_keys(parent=parent, dialog_title="自动匹配键位")' in src
    assert "_bind_auto_key_button" not in src
    assert 'make_btn("一键自动分配键位"' not in src
    print("CoA auto match button wiring: OK")

    class Dummy:
        token = "TEST"
        ks = {"classes": {"TEST": {"index": 12, "cn": "测试职业"},
                          "OTHER": {"index": 13, "cn": "其它职业"}}}
        overlay = None

        def __init__(self):
            self.cfg = {"client_dir": os.path.join(tmp, "no_such_client")}
            self.calls = []

        def do_sync_keys(self, **kw):
            self.calls.append(kw)
            return {"ok": True}

    d = Dummy()
    res = G.MainWindow.do_auto_match_keys(d)
    assert res == {"ok": True}, res
    assert len(d.calls) == 1, d.calls
    kw = d.calls[0]
    assert kw.get("dialog_title") == "自动匹配键位", kw
    print("CoA auto match call -> sync: OK")

    old_sv = G.E._sync_game_class_from_savedvars
    old_warn = G.msg_warn
    warned = []
    try:
        G.E._sync_game_class_from_savedvars = lambda *a, **k: "OTHER"
        G.msg_warn = lambda parent, title, text: warned.append((title, text))
        d2 = Dummy()
        assert G.MainWindow.do_auto_match_keys(d2) is None
        assert not d2.calls and warned and warned[0][0] == "职业不一致", (d2.calls, warned)
    finally:
        G.E._sync_game_class_from_savedvars = old_sv
        G.msg_warn = old_warn
    print("CoA auto match class mismatch guard: OK")

    import json
    import shutil
    kd = os.path.join(tmp, "CoAKeyData.lua")
    ksp = os.path.join(tmp, "keyset_coa.json")
    shutil.copyfile(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKeyData.lua"), kd)
    shutil.copyfile(os.path.join(BUILD, "data", "keyset_coa.json"), ksp)
    src_kd = io.open(kd, encoding="utf-8").read()
    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "tester")
    os.makedirs(acc)
    plug = os.path.join(client, "Interface", "AddOns", "CoAAssistant")
    os.makedirs(plug)
    bp = os.path.join(acc, "bindings-cache.wtf")
    io.open(bp, "w", encoding="utf-8").write("bind SHIFT-F6 SPELL 碾压\n")
    svdir = os.path.join(acc, "SavedVariables")
    os.makedirs(svdir)
    io.open(os.path.join(svdir, "CoAAssistant.lua"), "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n\t["actionbar_binds"] = { ["SHIFT-F7"] = "spell:猛击" },\n}\n')
    st_path = os.path.join(tmp, "key_sync_state.json")
    backups = os.path.join(tmp, "backups")
    r = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, st_path, backups,
                          {"F9", "F8"}, "CoAAssistant", True)
    assert r["ok"], r.get("error")
    assert r["mapping"].get("spell:碾压") == "SHIFT-F6", r["mapping"].get("spell:碾压")
    assert r["mapping"].get("spell:猛击") == "SHIFT-F7", r["mapping"].get("spell:猛击")
    kstxt = io.open(kd, encoding="utf-8").read()
    assert 'key = "SHIFT-F6", name = "碾压", ids = {' in kstxt
    assert 'key = "SHIFT-F7", name = "猛击", ids = {' in kstxt
    assert kstxt.count("ids = {") == src_kd.count("ids = {")
    assert r["deployed"] and io.open(os.path.join(plug, "CoAKeyData.lua"), encoding="utf-8").read() == kstxt
    ks = json.load(open(ksp, encoding="utf-8"))
    assert ks["classes"]["BARBARIAN"]["steps"]["碾压"]["key"] == "SHIFT-F6"
    print("CoA auto match uses existing bindings: OK")
    print("CoA v0.4.4 auto match tests: OK")
finally:
    import shutil
    shutil.rmtree(tmp, ignore_errors=True)
