# -*- coding: utf-8 -*-
"""v1.0.0 交付测试（COA）：
1. 标题/版本 1.0.0、无“COA 适配版”残留；
2. 且/或优先级、C&(A|B) 括号语义；
3. 步骤编辑弹窗深色标题栏与优先级提示；
4. 底部仅共享循环区、内置脚本可编辑另存、旧内置副本清理；
5. 服务器模式共享循环：mock HTTP 发布公开/私有、拉取、更新/下架、私有加密与只读权限；
6. 打包保护默认值与交接文档服务端约定检查。
"""
import base64
import hashlib
import io
import json
import os
import shutil
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import parse_qs, urlparse

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
os.environ.pop("COA_ASSISTANT_DATA_DIR", None)

import coa_engine as E
from PySide6.QtCore import QTimer
from PySide6.QtWidgets import QApplication, QPushButton
app = QApplication.instance() or QApplication([])
import coa_qt as G

ADDON = os.path.join(BUILD, "addon", "CoAAssistant")
DATA = os.path.join(BUILD, "data")


def read(p):
    return io.open(p, encoding="utf-8").read()


print("=== 1. static audit: branding / precedence / UI / protection / delivery doc ===")
assert G.APP_VERSION == "1.0.0", G.APP_VERSION
src = read(os.path.join(BUILD, "gui", "coa_qt.py"))
engine_src = read(os.path.join(BUILD, "engine", "coa_engine.py"))
build_exe_src = read(os.path.join(BUILD, "tools", "build_exe.py"))
protect_src = read(os.path.join(BUILD, "tools", "build_protected.py"))
toc = read(os.path.join(ADDON, "CoAAssistant.toc"))
lua = read(os.path.join(ADDON, "CoAAssistant.lua"))
vi = read(os.path.join(BUILD, "tools", "version_info.txt"))
assert '## Version: 1.0.0' in toc
assert 'version = "1.0.0"' in lua
assert '"## Version: 0.6.0"' not in toc
assert "0.6.0" not in vi and "1.0.0.0" in vi
assert 'APP_VERSION = "1.0.0"' in src
assert 'self.setWindowTitle("COA小助手 v%s" % APP_VERSION)' in src
assert "COA 适配版" not in src and "COA适配" not in src
assert "COA 适配版" not in toc and "COA 适配版" not in lua
assert 't = QLabel("COA小助手")' in src
assert 'app.setApplicationName("COA小助手")' in src

# 底部无页签、无旧共享包导入概念
assert "detail_tabs" not in src and "tv_steps" not in src
assert "当前循环步骤" not in src
assert "导入共享包" not in src and ".coashare" not in src
for token in ("def do_refresh_shared_server", "def do_remove_shared_cycle",
              "def do_open_share_dialog", "def build_publish_payload",
              "def publish_cycles_to_server", "def refresh_shared_from_server",
              "self.tv_shared = QTableWidget(0, 6)", "self.btn_shared_publish",
              "共享·公开", "共享·私有", "内置脚本",
              "def do_open_shared_cycle_info", "def add_shared_cycle_to_mine",
              "def _register_added_shared", "SHARED_ADDED_PATH", "self.btn_shared_add",
              "是否添加该循环到「我的循环」？", "● 已添加"):
    assert token in src, token

# 步骤弹窗深色标题栏 + 优先级提示
i_expr = src.index("class ExprPickerDialog")
i_step = src.index("class StepEditDialog")
assert "apply_dark_title(self)" in src[i_expr:i_step]
i_step_end = src.index("class ", i_step + 10)
assert "apply_dark_title(self)" in src[i_step:i_step_end]
assert "优先级：且(&) 高于 或(|)" in src and "C&(A|B)" in src
help_html = G._help_html()
assert "且(&) 高于 或(|)" in help_html and "C&amp;(A|B)" in help_html
assert "内置脚本" in help_html and "共享服务器" in help_html
assert 300 < len(G.HELP_TEXT) < 2600, len(G.HELP_TEXT)
assert len(help_html) < 8000, len(help_html)
for bad in ("VIP", "运营功能", "云端共享", "复刻", "导入共享包"):
    assert bad not in help_html and bad not in G.HELP_TEXT, bad
print("branding / UI markers / help: OK")

# 表达式优先级：且(&) > 或(|)，括号覆盖
ast_or = E.parse_expr("A|B&C")[0]
assert ast_or == ("or", ("str", "A"), ("and", ("str", "B"), ("str", "C"))), ast_or
ast_and = E.parse_expr("C&(A|B)")[0]
assert ast_and == ("and", ("str", "C"), ("or", ("str", "A"), ("str", "B"))), ast_and
ast_and2 = E.parse_expr("C&&(A||B)")[0]
assert ast_and2 == ast_and
desc = E.describe_expr("C&(A|B)")
assert "C 且" in desc and "或" in desc and "（" in desc and "）" in desc, desc


class FakeGP:
    def __init__(self, vals):
        self.vals = vals

    def param(self, p):
        return float(self.vals.get(int(p), 0))

    def spell_cells(self):
        return {}

    def auras(self, *a, **k):
        return {}


class DummyCycle:
    idmap = {}
    vars = {}
    groups = {}


# 求值验证：A|B&C 在 B=True,C=False 时整体为 False（若按 (A|B)&C 则不同）
expr = "Param[0621]=1|Param[0326]>=50&Param[0661]=1"
assert expr in help_html or "C&amp;(A|B)" in help_html
ast_c = E.parse_expr("Param[0326]>=50&(Param[0621]=1|Param[0661]=1)")
ev = E.Evaluator(FakeGP({621: 0, 326: 100, 661: 0}), DummyCycle(), {})
assert ev.eval(ast_c[0]) is False, "C&(A|B): C=True, A=False, B=False -> False"
ev2 = E.Evaluator(FakeGP({621: 1, 326: 100, 661: 0}), DummyCycle(), {})
assert ev2.eval(ast_c[0]) is True, "C&(A|B): C=True, A=True -> True"
ast_d = E.parse_expr(expr)
ev3 = E.Evaluator(FakeGP({621: 0, 326: 100, 661: 0}), DummyCycle(), {})
assert ev3.eval(ast_d[0]) is False
print("expression precedence: OK")

# 保护与交付文档
assert 'protect = "--no-protect" not in sys.argv' in build_exe_src
assert "--protect" not in build_exe_src or "no-protect" in build_exe_src
assert "/GL" in protect_src and "/LTCG" in protect_src and '"binding": False' in protect_src
assert "Cython" in build_exe_src
delivery = read(os.path.join(BUILD, "DELIVERY.md"))
for token in ("1.0.0", "内置脚本", "公开源码", "不公开源码", "服务端",
              "GET /api/v1/health", "GET /api/v1/cycles", "POST /api/v1/cycles",
              "sealed", "HMAC-SHA256", "Cython", "C&(A|B)", "服务端职责",
              "需要 COA 作者实现/部署的服务端内容", "防护与混淆"):
    assert token in delivery, token
print("protection / delivery doc: OK")

# --------------------------------------------------------------------------- #
# 2. GUI：内置脚本共享区 / 可编辑另存 / 去重
# --------------------------------------------------------------------------- #
print("=== 2. GUI builtin scripts in shared area / editable copy / dedup ===")
tmp = tempfile.mkdtemp(prefix="coa_v100_gui_")
old = {name: getattr(G, name) for name in (
    "DATA_DIR", "MY_CYCLES_DIR", "BUILTIN_CYCLES_DIR", "SHARED_CYCLES_DIR",
    "SHARED_META_PATH", "SHARED_ADDED_PATH", "KEYSET_PATH", "CONFIG_PATH", "ADDON_SRC")}
try:
    G.DATA_DIR = tmp
    G.MY_CYCLES_DIR = os.path.join(tmp, "my_cycles")
    G.BUILTIN_CYCLES_DIR = os.path.join(tmp, "rotations_coa")
    G.SHARED_CYCLES_DIR = os.path.join(tmp, "shared_cycles")
    G.SHARED_META_PATH = os.path.join(tmp, "shared_cycles_meta.json")
    G.SHARED_ADDED_PATH = os.path.join(tmp, "shared_added.json")
    G.KEYSET_PATH = os.path.join(tmp, "keyset_coa.json")
    G.CONFIG_PATH = os.path.join(tmp, "gui_config.json")
    shutil.copyfile(os.path.join(DATA, "keyset_coa.json"), G.KEYSET_PATH)
    G.ADDON_SRC = os.path.join(tmp, "addon", "CoAAssistant")
    shutil.copytree(ADDON, G.ADDON_SRC)
    cn = "野蛮人"
    os.makedirs(os.path.join(G.BUILTIN_CYCLES_DIR, cn), exist_ok=True)
    os.makedirs(os.path.join(G.MY_CYCLES_DIR, cn), exist_ok=True)
    txt = E.read_text(os.path.join(DATA, "rotations_coa", cn, "野蛮人-残暴.INI"))
    bpath = os.path.join(G.BUILTIN_CYCLES_DIR, cn, "野蛮人-残暴.INI")
    with open(bpath, "wb") as f:
        f.write(txt.encode("gb18030"))
    # 旧版遗留的完全一致副本：ensure_my_cycles 应清理
    legacy = os.path.join(G.MY_CYCLES_DIR, cn, "野蛮人-残暴.INI")
    with open(legacy, "wb") as f:
        f.write(txt.encode("gb18030"))
    custom_txt = txt.replace("[野蛮人-残暴]", "[我的残暴]").replace("Desc=", "Desc=自定义 ", 1)
    with open(os.path.join(G.MY_CYCLES_DIR, cn, "我的残暴.INI"), "wb") as f:
        f.write(custom_txt.encode("gb18030"))
    G.ensure_my_cycles()
    assert not os.path.isfile(legacy) and os.path.isfile(bpath)
    cycs = G.list_class_cycles(cn)
    locals_ = [c for c in cycs if c["source"] == "local"]
    builtins = [c for c in cycs if c["source"] == "builtin"]
    assert [c["name"] for c in locals_] == ["我的残暴"], locals_
    assert len(builtins) == 1 and builtins[0]["source_label"] == "内置脚本"
    assert builtins[0]["readonly"] is False and builtins[0]["editable"] is True

    win = G.MainWindow()
    try:
        win._timer.stop()
        win.ks = E.load_keyset(G.KEYSET_PATH)
        win.token = "BARBARIAN"
        win._refresh_classes()
        win._refresh_cycles()
        app.processEvents()
        assert win.windowTitle() == "COA小助手 v1.0.0", win.windowTitle()
        assert not hasattr(win, "detail_tabs") and not hasattr(win, "tv_steps")
        assert win.tv_cycles.rowCount() == 1 and win.tv_shared.rowCount() == 1
        m = win.tv_shared.item(0, 0).data(G.Qt.UserRole)
        assert m["source"] == "builtin" and m["source_label"] == "内置脚本"
        # 选中内置脚本
        win._refreshing = True
        win.tv_shared.selectRow(0)
        win.tv_shared.setCurrentCell(0, 1)
        win._refreshing = False
        win._on_shared_selection()
        assert win._sel_source == "shared"
        assert win.btn_edit.isEnabled() and win.btn_copy.isEnabled() and win.btn_export.isEnabled()
        assert win.btn_enable.isEnabled() and win.btn_shared_keys.isEnabled()
        assert not win.btn_shared_remove.isEnabled() and not win.btn_del.isEnabled()
        assert hasattr(win, "var_share_url") and hasattr(win, "var_share_token")
        # 共享循环表：6 列含“状态”；双击弹窗显示循环简介并提示是否添加
        assert win.tv_shared.columnCount() == 6
        hdr = [win.tv_shared.horizontalHeaderItem(i).text() for i in range(6)]
        assert hdr == ["来源", "循环名称", "循环说明", "作者", "更新时间", "状态"], hdr
        assert win.tv_shared.item(0, 5).text() == "未添加"
        assert win.btn_shared_add.isEnabled()
        local_copy = os.path.join(G.MY_CYCLES_DIR, cn, "野蛮人-残暴-我的.INI")
        seen = {}

        def inspect_intro(dlg):
            seen["title"] = dlg.windowTitle()
            seen["labels"] = "\n".join(lb.text() for lb in dlg.findChildren(G.QLabel))
            seen["memo"] = "\n".join(me.toPlainText() for me in dlg.findChildren(G.QPlainTextEdit))
            seen["buttons"] = [(b.text(), b.isEnabled()) for b in dlg.findChildren(QPushButton)]
            for b in dlg.findChildren(QPushButton):
                if b.text() == "确定":
                    b.click()
                    return 0
            raise AssertionError("循环简介弹窗缺少确定按钮")

        orig_exec = G.QDialog.exec
        G.QDialog.exec = inspect_intro
        try:
            win.do_open_shared_cycle_info(0, 1)
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        assert seen["title"] == "循环简介", seen["title"]
        assert "是否添加该循环到「我的循环」？" in seen["labels"], seen["labels"]
        assert "循环说明" in seen["labels"] and "内置脚本" in seen["labels"]
        assert "包含步骤" in seen["memo"] and "涉及技能" in seen["memo"], seen["memo"]
        assert ("确定", True) in seen["buttons"] and ("取消", True) in seen["buttons"], seen["buttons"]
        assert os.path.isfile(local_copy), "双击确定应把内置脚本添加到我的循环"
        assert open(local_copy, "rb").read().decode("gb18030").startswith("[野蛮人-残暴-我的]")
        assert open(bpath, "rb").read() == txt.encode("gb18030"), "内置脚本不应被改动"
        assert [c["name"] for c in G.list_class_cycles(cn) if c["source"] == "local"] == ["我的残暴", "野蛮人-残暴-我的"]
        assert win.tv_shared.item(0, 5).text() == "● 已添加"
        assert G.added_info_for_shared(cn, win.tv_shared.item(0, 0).data(G.Qt.UserRole))

        # 已添加后再双击：显示已添加且不能重复添加
        seen2 = {}

        def inspect_added(dlg):
            seen2["labels"] = "\n".join(lb.text() for lb in dlg.findChildren(G.QLabel))
            seen2["buttons"] = [(b.text(), b.isEnabled()) for b in dlg.findChildren(QPushButton)]
            for b in dlg.findChildren(QPushButton):
                if b.text() == "关闭":
                    b.click()
                    return 0
            raise AssertionError("已添加弹窗缺少关闭按钮")

        G.QDialog.exec = inspect_added
        try:
            win.do_open_shared_cycle_info(0, 1)
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        assert ("已添加", False) in seen2["buttons"] and ("关闭", True) in seen2["buttons"], seen2["buttons"]
        assert "已添加到「我的循环」" in seen2["labels"], seen2["labels"]
        assert len([c for c in G.list_class_cycles(cn) if c["source"] == "local"]) == 2

        # 删除“我的循环”里的副本后，共享列表标识恢复“未添加”
        for i, c in enumerate(win._my_cycles):
            if c["name"] == "野蛮人-残暴-我的":
                win._refreshing = True
                win.tv_cycles.selectRow(i)
                win.tv_cycles.setCurrentCell(i, 0)
                win._refreshing = False
                win._on_my_cycle_selection()
                break
        orig_ask = G.ask_yes_no
        G.ask_yes_no = lambda *a, **k: True
        try:
            win.do_del_cycle()
        finally:
            G.ask_yes_no = orig_ask
        app.processEvents()
        assert not os.path.exists(local_copy)
        assert win.tv_shared.item(0, 5).text() == "未添加"
        assert G.added_info_for_shared(cn, win.tv_shared.item(0, 0).data(G.Qt.UserRole)) is None
        # 重新选中内置脚本，继续编辑另存测试
        win._refreshing = True
        win.tv_shared.selectRow(0)
        win.tv_shared.setCurrentCell(0, 1)
        win._refreshing = False
        win._on_shared_selection()

        # 编辑内置脚本 -> 自动点击“保存” -> 另存为我的循环
        orig_exec = G.QDialog.exec

        def auto_save_exec(self_dlg):
            def click_save():
                for b in self_dlg.findChildren(QPushButton):
                    if b.text() == "保存":
                        b.click()
                        return
            QTimer.singleShot(80, click_save)
            return orig_exec(self_dlg)

        G.QDialog.exec = auto_save_exec
        try:
            win.do_edit_cycle()
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        local_copy = os.path.join(G.MY_CYCLES_DIR, cn, "野蛮人-残暴-我的.INI")
        assert os.path.isfile(local_copy), "编辑内置脚本应另存到 my_cycles（自动加 -我的 避免与内置同名）"
        assert open(bpath, "rb").read() == txt.encode("gb18030"), "内置脚本不应被改动"
        cycs2 = G.list_class_cycles(cn)
        assert any(c["source"] == "local" and c["name"] == "野蛮人-残暴-我的" for c in cycs2), \
            [(c["name"], c["source"]) for c in cycs2]
        assert win.tv_shared.item(0, 5).text() == "● 已添加", "编辑另存后共享列表应显示已添加"
        print("builtin in shared area / editable copy / dedup: OK")
    finally:
        win._closing = True
        win._timer.stop()
        win.close()
finally:
    for k, v in old.items():
        setattr(G, k, v)
    shutil.rmtree(tmp, ignore_errors=True)

# --------------------------------------------------------------------------- #
# 3. 服务器模式：mock HTTP 发布/拉取/权限/加密/更新与下架
# --------------------------------------------------------------------------- #
print("=== 3. server sharing: publish / fetch / visibility / cache ===")
STORE = {}


class MockShareHandler(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, obj, code=200):
        raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self):
        u = urlparse(self.path)
        qs = parse_qs(u.query)
        if u.path == "/api/v1/health":
            return self._send({"ok": True, "name": "mock-coa-share", "version": 1})
        if u.path == "/api/v1/cycles":
            items = []
            for cid, it in STORE.items():
                if qs.get("class_token") and it["class_token"] != qs["class_token"][0]:
                    continue
                items.append({k: it[k] for k in (
                    "id", "name", "desc", "class_token", "class_cn", "author",
                    "source_public", "updated_at", "sha256", "size")})
            return self._send({"ok": True, "cycles": items})
        if u.path.startswith("/api/v1/cycles/"):
            cid = u.path.split("/")[-1]
            it = STORE.get(cid)
            if not it:
                return self._send({"ok": False, "error": "not found"}, 404)
            out = {"ok": True, "id": cid, "source_public": it["source_public"],
                   "sha256": it["sha256"]}
            if it["source_public"]:
                out["content"] = it["content"]
            else:
                out["sealed"] = it["sealed"]
            return self._send(out)
        return self._send({"ok": False, "error": "bad path"}, 404)

    def do_POST(self):
        n = int(self.headers.get("Content-Length") or 0)
        p = json.loads(self.rfile.read(n).decode("utf-8"))
        cid = "cid%d" % (len(STORE) + 1)
        p["id"] = cid
        p["updated_at"] = "2026-12-29 18:00:00"
        p["size"] = len(p.get("content") or p.get("sealed") or "")
        STORE[cid] = p
        return self._send({"ok": True, "id": cid, "name": p["name"],
                           "updated_at": p["updated_at"]})

    def do_DELETE(self):
        cid = self.path.split("/")[-1]
        STORE.pop(cid, None)
        return self._send({"ok": True})


srv = HTTPServer(("127.0.0.1", 0), MockShareHandler)
port = srv.server_port
threading.Thread(target=srv.serve_forever, daemon=True).start()
base = "http://127.0.0.1:%d" % port
assert E.share_health(base)["name"] == "mock-coa-share"

tmp2 = tempfile.mkdtemp(prefix="coa_v100_srv_")
old2 = {name: getattr(G, name) for name in (
    "DATA_DIR", "MY_CYCLES_DIR", "BUILTIN_CYCLES_DIR", "SHARED_CYCLES_DIR",
    "SHARED_META_PATH", "SHARED_ADDED_PATH", "KEYSET_PATH", "CONFIG_PATH", "ADDON_SRC")}
try:
    G.DATA_DIR = tmp2
    G.MY_CYCLES_DIR = os.path.join(tmp2, "my_cycles")
    G.BUILTIN_CYCLES_DIR = os.path.join(tmp2, "rotations_coa")
    G.SHARED_CYCLES_DIR = os.path.join(tmp2, "shared_cycles")
    G.SHARED_META_PATH = os.path.join(tmp2, "shared_cycles_meta.json")
    G.SHARED_ADDED_PATH = os.path.join(tmp2, "shared_added.json")
    G.KEYSET_PATH = os.path.join(tmp2, "keyset_coa.json")
    G.CONFIG_PATH = os.path.join(tmp2, "gui_config.json")
    shutil.copyfile(os.path.join(DATA, "keyset_coa.json"), G.KEYSET_PATH)
    G.ADDON_SRC = os.path.join(tmp2, "addon", "CoAAssistant")
    shutil.copytree(ADDON, G.ADDON_SRC)
    cn = "野蛮人"
    os.makedirs(os.path.join(G.MY_CYCLES_DIR, cn), exist_ok=True)
    txt = E.read_text(os.path.join(DATA, "rotations_coa", cn, "野蛮人-残暴.INI"))
    custom_txt = txt.replace("[野蛮人-残暴]", "[我的残暴]").replace("Desc=", "Desc=服务器测试 ", 1)
    custom = G.save_my_cycle_text(cn, "我的残暴", custom_txt)
    ks = E.load_keyset(G.KEYSET_PATH)
    metas = [c for c in G.list_class_cycles(cn) if c["name"] == "我的残暴"]
    cfg = {"share_server_url": base, "share_server_token": "test-token"}
    r_priv = G.publish_cycles_to_server(metas, "BARBARIAN", cn, "作者甲", False, cfg)
    r_pub = G.publish_cycles_to_server(metas, "BARBARIAN", cn, "作者乙", True, cfg)
    assert r_priv["ok"] and r_pub["ok"], (r_priv, r_pub)
    assert len(STORE) == 2
    priv_item = next(v for v in STORE.values() if not v["source_public"])
    pub_item = next(v for v in STORE.values() if v["source_public"])
    assert "content" not in priv_item and "sealed" in priv_item
    assert "Condition1" not in json.dumps(priv_item, ensure_ascii=False)
    assert base64.b64decode(priv_item["sealed"]).startswith(b"COAS1")
    assert "content" in pub_item and "sealed" not in pub_item and "[我的残暴]" in pub_item["content"]
    assert "key" not in json.dumps(priv_item, ensure_ascii=False)

    res = G.refresh_shared_from_server(ks, "BARBARIAN", cn, cfg)
    assert res["ok"] and res["total"] == 2 and res["added"] == 2, res
    cycs = G.list_class_cycles(cn)
    shared = [c for c in cycs if c["source"] == "shared"]
    assert len(shared) == 2
    pub_m = next(c for c in shared if c["source_public"])
    priv_m = next(c for c in shared if not c["source_public"])
    assert pub_m["readonly"] is False and pub_m["editable"] is True and pub_m["source_label"] == "共享·公开"
    assert priv_m["readonly"] is True and priv_m["editable"] is False and priv_m["source_label"] == "共享·私有"
    # 私有缓存加密落盘，元数据无明文
    assert open(priv_m["path"], "rb").read().startswith(b"COAS1")
    assert E.read_text(priv_m["path"]).startswith("[" + priv_m["name"])
    assert E.read_text(pub_m["path"]).startswith("[" + pub_m["name"])
    meta_obj = json.loads(read(G.SHARED_META_PATH))
    for ent in meta_obj["cycles"].values():
        if ent.get("source_public"):
            assert ent.get("content") and not ent.get("private")
        else:
            assert "content" not in ent and ent.get("sealed")
            assert "Condition1" not in json.dumps(ent, ensure_ascii=False)
    # 篡改密文校验失败
    raw_priv = base64.b64decode(priv_item["sealed"])
    bad = bytearray(raw_priv)
    bad[-1] ^= 0x55
    try:
        E.open_sealed_bytes(bytes(bad))
        raise AssertionError("tampered private payload must fail")
    except ValueError:
        pass

    # 幂等刷新：未变化不重复下载
    res2 = G.refresh_shared_from_server(ks, "BARBARIAN", cn, cfg)
    assert res2["ok"] and res2["unchanged"] == 2 and res2["added"] == 0, res2

    # 服务器更新公开循环内容 -> 仅更新该条
    pub_item["content"] = pub_item["content"].replace("Desc=服务器测试", "Desc=服务器测试已更新")
    pub_item["desc"] = "服务器测试已更新"
    pub_item["sha256"] = hashlib.sha256(pub_item["content"].encode("utf-8")).hexdigest()
    pub_item["updated_at"] = "2026-12-29 18:05:00"
    res3 = G.refresh_shared_from_server(ks, "BARBARIAN", cn, cfg)
    assert res3["ok"] and res3["updated"] == 1 and res3["unchanged"] == 1, res3
    cycs3 = G.list_class_cycles(cn)
    pub3 = next(c for c in cycs3 if c["source"] == "shared" and c["source_public"])
    assert "已更新" in E.read_text(pub3["path"])

    # GUI 权限：公开可编辑、私有只读
    win = G.MainWindow()
    try:
        win._timer.stop()
        win.ks = E.load_keyset(G.KEYSET_PATH)
        win.token = "BARBARIAN"
        win._refresh_classes()
        win._refresh_cycles()
        app.processEvents()
        rows = {}
        for r in range(win.tv_shared.rowCount()):
            m = win.tv_shared.item(r, 0).data(G.Qt.UserRole)
            if m and m.get("source") == "shared":
                rows["pub" if m.get("source_public") else "priv"] = r
        assert set(rows) == {"pub", "priv"}, rows
        for key, r in rows.items():
            win._refreshing = True
            win.tv_shared.selectRow(r)
            win.tv_shared.setCurrentCell(r, 1)
            win._refreshing = False
            win._on_shared_selection()
            if key == "pub":
                assert win.btn_edit.isEnabled() and win.btn_copy.isEnabled() and win.btn_export.isEnabled()
            else:
                assert not win.btn_edit.isEnabled() and not win.btn_copy.isEnabled() and not win.btn_export.isEnabled()
            assert win.btn_enable.isEnabled() and win.btn_shared_keys.isEnabled() and win.btn_shared_remove.isEnabled()
        print("GUI public editable / private readonly: OK")

        # 双击共享循环 -> 循环简介 + 是否添加；添加后共享列表显示 ● 已添加
        pub_row, priv_row = rows["pub"], rows["priv"]
        pub_meta = win.tv_shared.item(pub_row, 0).data(G.Qt.UserRole)
        priv_meta = win.tv_shared.item(priv_row, 0).data(G.Qt.UserRole)
        assert win.tv_shared.item(pub_row, 5).text() == "未添加"
        assert win.tv_shared.item(priv_row, 5).text() == "未添加"
        orig_exec = G.QDialog.exec
        orig_ask = G.ask_yes_no

        def drive(click_text, rec):
            def fake(dlg):
                rec["title"] = dlg.windowTitle()
                rec["labels"] = "\n".join(lb.text() for lb in dlg.findChildren(G.QLabel))
                rec["memo"] = "\n".join(me.toPlainText() for me in dlg.findChildren(G.QPlainTextEdit))
                rec["buttons"] = [(b.text(), b.isEnabled()) for b in dlg.findChildren(QPushButton)]
                for b in dlg.findChildren(QPushButton):
                    if b.text() == click_text:
                        if b.isEnabled():
                            b.click()
                        return 0
                raise AssertionError("未见按钮 " + click_text)
            return fake

        # 公开源码：添加为明文可编辑副本
        rec_pub = {}
        G.QDialog.exec = drive("确定", rec_pub)
        try:
            win.do_open_shared_cycle_info(pub_row, 1)
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        assert rec_pub["title"] == "循环简介"
        assert "共享循环 · 公开源码（可编辑）" in rec_pub["labels"], rec_pub["labels"]
        assert "是否添加该循环到「我的循环」？" in rec_pub["labels"]
        assert "服务器测试已更新" in rec_pub["memo"], rec_pub["memo"]
        assert win.tv_shared.item(pub_row, 5).text() == "● 已添加"
        cycs_added = G.list_class_cycles(cn)
        pub_local = [c for c in cycs_added if c["source"] == "local"
                     and c["name"] == pub_meta["name"] + "-我的"]
        assert len(pub_local) == 1, [(c["name"], c["source"]) for c in cycs_added]
        assert not pub_local[0]["readonly"] and pub_local[0]["editable"]
        assert pub_local[0]["path"].lower().endswith(".ini")
        assert "已更新" in E.read_text(pub_local[0]["path"])
        assert open(pub_local[0]["path"], "rb").read().decode("gb18030").startswith(
            "[%s]" % pub_local[0]["name"])

        # 私有源码：添加为 COAS1 加密只读副本，不泄露明文、不可编辑/复制/导出
        rec_priv = {}
        G.QDialog.exec = drive("确定", rec_priv)
        try:
            win.do_open_shared_cycle_info(priv_row, 1)
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        assert "共享循环 · 未公开源码（只读）" in rec_priv["labels"], rec_priv["labels"]
        assert "是否添加该循环到「我的循环」？" in rec_priv["labels"]
        assert win.tv_shared.item(priv_row, 5).text() == "● 已添加"
        cycs_added2 = G.list_class_cycles(cn)
        priv_locals = [c for c in cycs_added2 if c["source"] == "local"
                       and c["name"] == priv_meta["name"] + "-我的"]
        assert len(priv_locals) == 1, [(c["name"], c["source"]) for c in cycs_added2]
        pl = priv_locals[0]
        assert pl["readonly"] and not pl["editable"] and pl["encrypted"]
        assert pl["source_label"] == "共享·私有" and pl["path"].lower().endswith(".coacyc")
        raw_pl = open(pl["path"], "rb").read()
        assert raw_pl.startswith(b"COAS1")
        assert b"Condition1" not in raw_pl and "服务器测试".encode("gb18030") not in raw_pl
        assert E.read_text(pl["path"]).startswith("[%s]" % pl["name"])
        try:
            G.build_publish_payload(pl, "BARBARIAN", cn, "x", False)
            raise AssertionError("readonly private copy must not publish")
        except ValueError:
            pass
        # 在我的循环中选中该只读副本：编辑/复制/导出禁用，启用/删除/键位可用
        pl_row = None
        for i, c in enumerate(win._my_cycles):
            if c["name"] == pl["name"]:
                pl_row = i
                win._refreshing = True
                win.tv_cycles.selectRow(i)
                win.tv_cycles.setCurrentCell(i, 0)
                win._refreshing = False
                win._on_my_cycle_selection()
                break
        assert pl_row is not None
        assert win._selected_cycle_meta()["name"] == pl["name"]
        assert not win.btn_edit.isEnabled() and not win.btn_copy.isEnabled() and not win.btn_export.isEnabled()
        assert win.btn_enable.isEnabled() and win.btn_del.isEnabled()
        assert win.tv_cycles.item(pl_row, 4).text() == "共享·私有"
        # 已添加的私有循环再次双击：显示已添加且不可重复添加
        rec_priv2 = {}
        G.QDialog.exec = drive("关闭", rec_priv2)
        try:
            win.do_open_shared_cycle_info(priv_row, 1)
        finally:
            G.QDialog.exec = orig_exec
        app.processEvents()
        assert ("已添加", False) in rec_priv2["buttons"] and ("关闭", True) in rec_priv2["buttons"]
        assert "已添加到「我的循环」" in rec_priv2["labels"]
        # 删除只读副本：共享列表标识恢复“未添加”，只读副本文件移除
        for i2, c in enumerate(win._my_cycles):
            if c["name"] == pl["name"]:
                win._refreshing = True
                win.tv_cycles.selectRow(i2)
                win.tv_cycles.setCurrentCell(i2, 0)
                win._refreshing = False
                win._on_my_cycle_selection()
                break
        G.ask_yes_no = lambda *a, **k: True
        try:
            win.do_del_cycle()
        finally:
            G.ask_yes_no = orig_ask
        app.processEvents()
        assert not os.path.exists(pl["path"])
        assert win.tv_shared.item(priv_row, 5).text() == "未添加"
        print("GUI shared double-click intro / add public+private / added marker: OK")
    finally:
        win._closing = True
        win._timer.stop()
        win.close()

    # 服务器下架一个 -> 本地缓存移除
    del STORE[priv_item["id"]]
    res4 = G.refresh_shared_from_server(ks, "BARBARIAN", cn, cfg)
    assert res4["ok"] and res4["removed"] == 1 and res4["total"] == 1, res4
    cycs4 = G.list_class_cycles(cn)
    assert not any(c.get("server_id") == priv_item["id"] for c in cycs4), \
        [(c["name"], c.get("server_id")) for c in cycs4]
    print("server publish/fetch/visibility/update/prune: OK")
finally:
    srv.shutdown()
    for k, v in old2.items():
        setattr(G, k, v)
    shutil.rmtree(tmp2, ignore_errors=True)

print("\nCOA v1.0.0 delivery tests: OK")
