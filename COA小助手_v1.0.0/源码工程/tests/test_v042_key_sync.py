# -*- coding: utf-8 -*-
"""CoA 键位同步离线测试：嵌套 ids 保留、手改键/实际绑定学习、keyset/插件同步、备份、冲突、幂等。"""
import io
import json
import os
import re
import shutil
import sys
import tempfile
import time

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
import coa_engine as E  # noqa

tmp = tempfile.mkdtemp(prefix="coa_keysync_")
try:
    kd = os.path.join(tmp, "CoAKeyData.lua")
    ksp = os.path.join(tmp, "keyset_coa.json")
    shutil.copyfile(os.path.join(BUILD, "addon", "CoAAssistant", "CoAKeyData.lua"), kd)
    shutil.copyfile(os.path.join(BUILD, "data", "keyset_coa.json"), ksp)
    client = os.path.join(tmp, "client")
    acc = os.path.join(client, "WTF", "Account", "tester")
    os.makedirs(acc)
    bp = os.path.join(acc, "bindings-cache.wtf")
    plug = os.path.join(client, "Interface", "AddOns", "CoAAssistant")
    os.makedirs(plug)
    state = os.path.join(tmp, "key_sync_state.json")
    backups = os.path.join(tmp, "backups")

    src = io.open(kd, encoding="utf-8").read()
    _steps = json.load(open(ksp, encoding="utf-8"))["classes"]["BARBARIAN"]["steps"]
    key_niang = _steps["碾压"]["key"]
    # 样本技能（避免与新生成数据中已删/改名的技能耦合）
    test_skill = "斩首" if "斩首" in _steps else next(k for k in _steps if k not in ("碾压", "猛击"))
    key_test = _steps[test_skill]["key"]
    src2 = src.replace('kind = "spell", key = "%s", name = "碾压"' % key_niang,
                       'kind = "spell", key = "SHIFT-F10", name = "碾压"')
    assert src2 != src
    io.open(kd, "w", encoding="utf-8", newline="\n").write(src2)
    io.open(bp, "w", encoding="utf-8").write('bind ALT-X SPELL 用户占用\n')
    os.utime(bp, (time.time() - 100, time.time() - 100))
    r = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                          {"F9", "F8"}, "CoAAssistant", True)
    assert r["ok"] and r["entries"] == len(_steps)
    assert any(eid == "spell:碾压" and new == "SHIFT-F10"
               for _sk, eid, old, new in r["keyset_changes"])
    kstxt = io.open(kd, encoding="utf-8").read()
    assert 'key = "SHIFT-F10", name = "碾压", ids = {' in kstxt
    assert kstxt.count("ids = {") == src.count("ids = {")
    assert r["deployed"] and io.open(os.path.join(plug, "CoAKeyData.lua"), encoding="utf-8").read() == kstxt
    assert r["backup"] and os.path.isdir(r["backup"])
    ks = json.load(open(ksp, encoding="utf-8"))
    assert ks["classes"]["BARBARIAN"]["steps"]["碾压"]["key"] == "SHIFT-F10"

    r2 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"F9", "F8"}, "CoAAssistant", True)
    assert r2["ok"] and r2["changed_entries"] == 0 and r2["changed_keyset"] == 0 and not r2["deployed"]

    # 游戏实际绑定变化（猛击 -> SHIFT-F11）
    io.open(bp, "w", encoding="utf-8").write(
        'bind ALT-X SPELL 用户占用\nbind SHIFT-F11 SPELL 猛击\n')
    time.sleep(0.02)
    os.utime(bp, None)
    r3 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"F9", "F8"}, "CoAAssistant", True)
    assert r3["ok"] and any(eid == "spell:猛击" and new == "SHIFT-F11" for eid, old, new in r3["changes"])
    kstxt = io.open(kd, encoding="utf-8").read()
    assert 'key = "SHIFT-F11", name = "猛击", ids = {' in kstxt

    # 手改期望键位（自由键）并保留 ids
    allkeys = set(re.findall(r'key = "([^"]+)"', kstxt))
    freek = next(k for k in ("SHIFT-F9", "SHIFT-F8", "CTRL-F2") if k not in allkeys)
    txt = kstxt.replace('kind = "spell", key = "%s", name = "%s"' % (key_test, test_skill),
                        'kind = "spell", key = "%s", name = "%s"' % (freek, test_skill))
    assert ('key = "%s", name = "%s"' % (freek, test_skill)) in txt
    io.open(kd, "w", encoding="utf-8", newline="\n").write(txt)
    time.sleep(0.02)
    os.utime(kd, None)
    r4 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"F9", "F8"}, "CoAAssistant", True)
    assert r4["ok"] and r4["mapping"].get("spell:" + test_skill) == freek
    assert any(eid == "spell:" + test_skill and new == freek for _sk, eid, old, new in r4["keyset_changes"])

    # 冲突跳过（与触发热键冲突）
    txt = io.open(kd, encoding="utf-8").read().replace(
        'key = "%s", name = "%s"' % (freek, test_skill), 'key = "SHIFT-F2", name = "%s"' % test_skill)
    io.open(kd, "w", encoding="utf-8", newline="\n").write(txt)
    r5 = E.sync_class_keys("BARBARIAN", 12, kd, ksp, client, state, backups,
                           {"SHIFT-F2"}, "CoAAssistant", False)
    assert r5["ok"] and any(test_skill in b for b in r5["blocked"]), r5["blocked"]
    print("CoA key sync tests: OK")
finally:
    shutil.rmtree(tmp, ignore_errors=True)
