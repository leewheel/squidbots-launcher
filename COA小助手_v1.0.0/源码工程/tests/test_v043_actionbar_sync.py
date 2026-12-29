# -*- coding: utf-8 -*-
"""CoA 动作条键位同步测试：SavedVariables.actionbar_binds（保留嵌套 ids）+ 再次拖动学习。"""
import io
import json
import os
import shutil
import sys
import tempfile
import time

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
import coa_engine as E  # noqa

tmp = tempfile.mkdtemp(prefix="coa_ab_")
try:
    kd = os.path.join(tmp, "CoAKeyData.lua")
    ksp = os.path.join(tmp, "keyset_coa.json")
    shutil.copyfile(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKeyData.lua"), kd)
    shutil.copyfile(os.path.join(BUILD, "data", "keyset_coa.json"), ksp)
    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "tester")
    os.makedirs(acc)
    svdir = os.path.join(acc, "SavedVariables")
    os.makedirs(svdir)
    plug = os.path.join(client, "Interface", "AddOns", "CoAAssistant")
    os.makedirs(plug)
    state = os.path.join(tmp, "key_sync_state.json")
    backups = os.path.join(tmp, "backups")
    sv = os.path.join(svdir, "CoAAssistant.lua")
    src = io.open(kd, encoding="utf-8").read()

    io.open(sv, "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n'
        '\t["actionbar_binds"] = {\n'
        '\t\t["SHIFT-F9"] = "spell:碾压",\n'
        '\t},\n'
        '\t["actionbar_meta"] = { ["slots"] = 1 },\n'
        '}\n')
    time.sleep(0.02)
    os.utime(sv, None)
    ov = E.load_binding_overlay(client)
    assert ov["actionbar_count"] == 1 and ov["spell"].get("碾压") == "SHIFT-F9", ov
    r = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                          {"F9", "F8"}, "CoAAssistant", True)
    assert r["ok"], r.get("error")
    assert r["actionbar_count"] == 1 and r["actionbar_slots"] == 1
    assert any(eid == "spell:碾压" and new == "SHIFT-F9"
               for eid, old, new in r["changes"]), r["changes"]
    kstxt = io.open(kd, encoding="utf-8").read()
    assert 'key = "SHIFT-F9", name = "碾压", ids = {' in kstxt
    assert kstxt.count("ids = {") == src.count("ids = {")
    assert r["deployed"] and io.open(os.path.join(plug, "CoAKeyData.lua"), encoding="utf-8").read() == kstxt
    ks = json.load(open(ksp, encoding="utf-8"))
    assert ks["classes"]["BARBARIAN"]["steps"]["碾压"]["key"] == "SHIFT-F9"

    r2 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"F9", "F8"}, "CoAAssistant", True)
    assert r2["ok"] and r2["changed_entries"] == 0 and r2["changed_keyset"] == 0 and not r2["deployed"]

    io.open(sv, "w", encoding="utf-8").write(
        'CoAAssistantDB = {\n'
        '\t["actionbar_binds"] = {\n'
        '\t\t["CTRL-F10"] = "spell:碾压",\n'
        '\t},\n'
        '\t["actionbar_meta"] = { ["slots"] = 1 },\n'
        '}\n')
    time.sleep(0.02)
    os.utime(sv, None)
    r3 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"F9", "F8"}, "CoAAssistant", True)
    assert r3["ok"] and any(eid == "spell:碾压" and new == "CTRL-F10"
                            for eid, old, new in r3["changes"]), r3["changes"]
    assert 'key = "CTRL-F10", name = "碾压", ids = {' in io.open(kd, encoding="utf-8").read()
    print("CoA actionbar key sync tests: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)
