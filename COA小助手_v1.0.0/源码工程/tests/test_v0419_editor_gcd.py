# -*- coding: utf-8 -*-
"""v1.0.0 测试（COA）：可视化表达式编辑/中文条件、公共GCD 调度、循环文档往返。"""
import glob
import io
import os
import sys
import tempfile
import threading
import time

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
sys.path.insert(0, os.path.join(BUILD, "gui"))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import coa_engine as E
from PySide6.QtWidgets import QApplication
app = QApplication.instance() or QApplication([])
import coa_qt as G

assert G.APP_VERSION == "1.0.0", G.APP_VERSION


class FakeGP:
    def __init__(self, vals=None):
        self.pid = 4242
        self.vals = {2011: 1, 2021: 0, 2426: 100, 621: 1, 6022: 0,
                     4826: 0, 833: 0, 865: 0, 2333: 31146, 2341: 60,
                     2544: 100000, 2211: 0}
        if vals:
            self.vals.update(vals)

    def refresh(self):
        pass

    def param(self, k):
        return self.vals.get(int(k), 0.0)

    def spell_cells(self):
        return {}

    def auras(self, start, limit=63):
        return {}


tmp = tempfile.mkdtemp(prefix="coa_v0419_")
try:
    # ---------- 1. '*' 前缀 / 无 GCD 判定 / GCD 秒数 ----------
    assert E.is_no_gcd_step({"skill": "攻击", "force": True})
    assert E.is_no_gcd_step({"skill": "技能", "no_gcd": True})
    assert not E.is_no_gcd_step({"skill": "致死打击"})
    assert E.is_no_gcd_step({"skill": "IDLE"})
    assert E.is_no_gcd_step({"skill": "停止按键"})
    assert E.gcd_seconds(FakeGP()) >= 1.0

    ini = os.path.join(tmp, "gcd.INI")
    io.open(ini, "w", encoding="gb18030").write(
        "[GCD测试]\n"
        "Desc=公共GCD测试\n"
        "Condition1=技能A:Param[2011]\n"
        "Condition2=技能B:*Param[2011]\n"
        "Condition3=技能C:Param[2011]&Param[0621]\n"
    )
    cyc = E.Cycle(ini)
    assert [st.get("force") for st in cyc.steps] == [False, True, False], cyc.steps
    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "key": "ALT-B"},
        "技能B": {"kind": "spell", "spell": "技能B", "key": "ALT-C"},
        "技能C": {"kind": "spell", "spell": "技能C", "key": "ALT-F"},
    }}}}
    gp = FakeGP()
    ev = E.Evaluator(gp, cyc, {}, ks)
    r = ev.choose("TEST", gcd_ready=True)
    assert r and r[0] == "技能A" and ev.last_step["skill"] == "技能A", r
    r = ev.choose("TEST", gcd_ready=False)
    assert r and r[0] == "技能B", r
    assert E.is_no_gcd_step(ev.last_step)
    ini2 = os.path.join(tmp, "gcd2.INI")
    io.open(ini2, "w", encoding="gb18030").write("[GCD2]\nCondition1=技能A:Param[2011]\n")
    ev2 = E.Evaluator(gp, E.Cycle(ini2), {}, ks)
    assert ev2.choose("TEST", gcd_ready=False) is None
    assert ev2.last_step is None
    assert ev2.choose("TEST", gcd_ready=True)[0] == "技能A"
    print("engine GCD flag / choose scheduling: OK")

    # ---------- 2. runner 公共 GCD 窗口：GCD 中只放行 '*' 技能 ----------
    class Stub:
        def __init__(self, cfg, gp, cyc, ks):
            self.cfg = cfg
            self.gp = gp
            self.running = True
            self.paused = False
            self._pause_until = 0.0
            self._run_gen = 1
            self._closing = False
            self.cycle = cyc
            self.names = {}
            self._run_keyset = ks
            self._active_disabled = set()
            self.token = "TEST"
            self.events = []
            self.sends = []

        def _post(self, kind, payload):
            self.events.append((kind, payload))

        def _send_action_key(self, key, hold_ms, gp=None):
            self.sends.append((time.time(), key))
            return True

    cfg = {"background_mode": True, "stop_out_of_combat": False, "interval_ms": 10}
    st = Stub(cfg, FakeGP(), cyc, ks)
    t = threading.Thread(target=G.MainWindow._runner_loop, args=(st, 1, 0.01, 25), daemon=True)
    t.start()
    try:
        time.sleep(0.12)
        keys = [k for _ts, k in st.sends]
        assert keys and keys[0] == "ALT-B", keys[:10]
        assert "ALT-C" in keys, keys
        assert keys.count("ALT-B") == 1, "GCD 窗口内不应重复按有GCD技能: %r" % keys
        time.sleep(0.62)
        keys = [k for _ts, k in st.sends]
        assert keys.count("ALT-B") >= 2, "0.55s/GCD 结束后应重新按有GCD技能: %r" % keys
    finally:
        st.running = False
        st._closing = True
        t.join(timeout=1.0)
    print("runner public GCD window: OK")

    # ---------- 3. 表达式中文说明 / 原子构造 / 子句拆分合并 ----------
    assert E.describe_expr("Param[2011]") == "目标存在"
    assert E.describe_expr("!Param[2021]") == "非（目标是友方）"
    assert E.describe_expr("Param[2011]&!Param[2031]") == "目标存在 且 非（正在自动攻击）"
    assert E.describe_expr("Param[2011]|Param[2021]") == "目标存在 或 目标是友方"
    assert E.describe_expr("SpellUsable[顺劈斩]") == "顺劈斩 可用"
    assert E.describe_expr("!SpellUsable[英勇打击]") == "非（英勇打击 可用）"
    assert E.describe_expr("Param[0463]>70") == "自身主能量值 > 70"
    assert E.describe_expr("Param[0621]=1") == "在战斗中"
    assert E.describe_expr("Param[4726]<40") == "法力% < 40"
    assert E.describe_expr("Param[4826]>0.5") == "公共GCD剩余秒 > 0.5"
    assert "表达式有误" in E.describe_expr("Param[2011]&(")
    ctx = G.make_cycle_ctx("[X]\n[IDMAP-USER]\n致死打击=12294:1,2\n")
    assert ctx.idmap == {"致死打击": [12294]}
    d = E.describe_expr("SpellCD[12294,12295]>2", cycle=ctx)
    assert "致死打击" in d and "冷却剩余" in d, d
    assert E.make_atom_dsl("Param", param="0463", op=">", value="70") == "Param[0463]>70"
    assert E.make_atom_dsl("SpellUsable", args="顺劈斩", negate=True) == "!SpellUsable[顺劈斩]"
    assert E.make_atom_dsl("Param", param="2011", op="=", value="1") == "Param[2011]=1"

    no_gcd, clauses = E.split_condition_clauses("*Param[2011]&!Param[2031]&SpellUsable[顺劈斩]")
    assert no_gcd is True and [c[1] for c in clauses] == [
        "Param[2011]", "!Param[2031]", "SpellUsable[顺劈斩]"], clauses
    assert [c[0] for c in clauses] == ["", "且", "且"], clauses
    no_gcd, or_clauses = E.split_condition_clauses("Param[2011]|Param[2021]")
    assert no_gcd is False and [c[0] for c in or_clauses] == ["", "或"], or_clauses
    assert E.compose_condition(True, [("", "Param[2011]"), ("且", "!Param[2031]")]) == \
        "*Param[2011]&!Param[2031]"
    assert E.compose_condition(False, [("", "Param[2011]|Param[2021]"), ("且", "!Param[2031]")]) == \
        "(Param[2011]|Param[2021])&!Param[2031]"
    print("Chinese expression description / atom / clauses: OK")

    # ---------- 4. 循环文档解析/渲染（保留宏/IDMAP/分组，* 同步 GCD 勾选） ----------
    doc_txt = (
        "[测试循环]\n"
        "Desc=测试说明\n"
        "TalentLink=\n"
        "Condition1=技能A:Param[2011]&Param[0621]\n"
        "Condition2=技能B:*Param[2011]\n"
        "Condition3={冲锋}:SpellCD[100]<=0&!Param[0621]\n"
        "Condition4=$变量:Param[2011]\n"
        "\n"
        "[MACROS]\n"
        "停止=/stopcasting\n"
        "\n"
        "[IDMAP-USER]\n"
        "致死打击=12294:1,2\n"
    )
    doc = G.parse_cycle_doc(doc_txt)
    assert doc["name"] == "测试循环" and doc["desc"] == "测试说明"
    assert doc["steps"] == [
        {"skill": "技能A", "expr": "Param[2011]&Param[0621]", "no_gcd": False},
        {"skill": "技能B", "expr": "Param[2011]", "no_gcd": True},
    ], doc["steps"]
    assert len(doc["extras"]) == 2 and doc["extras"][0].startswith("{冲锋}:"), doc["extras"]
    out = G.render_cycle_doc(doc)
    assert "Condition2=技能B:*Param[2011]" in out
    assert "[MACROS]\n停止=/stopcasting" in out
    assert "[IDMAP-USER]\n致死打击=12294:1,2" in out
    doc2 = G.parse_cycle_doc(out)
    assert doc2["steps"] == doc["steps"] and len(doc2["extras"]) == 2
    doc2["steps"][0]["no_gcd"] = True
    doc2["steps"][1]["no_gcd"] = False
    doc2["steps"][1]["expr"] = "Param[2011]|Param[2021]"
    out2 = G.render_cycle_doc(doc2)
    assert "Condition1=技能A:*Param[2011]&Param[0621]" in out2
    assert "Condition2=技能B:Param[2011]|Param[2021]" in out2
    print("cycle doc parse/render roundtrip: OK")

    # ---------- 5. 步骤编辑对话框 / 表达式选择器 ----------
    step = {"skill": "英勇打击", "expr": "SpellUsable[顺劈斩]&Param[0463]>70", "no_gcd": True}
    dlg = G.StepEditDialog(None, step, ctx, ["英勇打击", "顺劈斩", "攻击"])
    assert dlg.cb_gcd.isChecked() is False
    assert len(dlg.clauses) == 2, dlg.clauses
    assert dlg.tbl.rowCount() == 2
    assert "顺劈斩 可用" in dlg.tbl.item(0, 1).text(), dlg.tbl.item(0, 1).text()
    assert "自身主能量值 > 70" in dlg.tbl.item(1, 1).text()
    assert "顺劈斩 可用 且 自身主能量值 > 70" in dlg.lb_desc.text(), dlg.lb_desc.text()
    assert dlg.ed_raw.text().startswith("*")
    dlg.cb_gcd.setChecked(True)
    assert not dlg.ed_raw.text().startswith("*")
    dlg.cb_gcd.setChecked(False)
    assert dlg.ed_raw.text().startswith("*")
    dlg.ed_raw.setText("*SpellUsable[英勇打击]|Param[2011]")
    dlg._on_raw_edited()
    assert dlg.cb_gcd.isChecked() is False
    assert len(dlg.clauses) == 2 and dlg.clauses[1][0] == "或", dlg.clauses
    assert "英勇打击 可用 或 目标存在" in dlg.lb_desc.text(), dlg.lb_desc.text()
    dlg._on_ok()
    assert dlg.result_step == {
        "skill": "英勇打击",
        "expr": "SpellUsable[英勇打击]|Param[2011]",
        "no_gcd": True,
    }, dlg.result_step
    dlg.close()

    dp = G.StepEditDialog(None, None, ctx, ["攻击"])
    dp.cb_skill.setEditText("攻击")
    dp.cb_gcd.setChecked(False)
    dp.clauses = [["", "!Param[2031]"], ["且", "Param[2011]"]]
    dp._refresh_table()
    dp._on_ok()
    assert dp.result_step["skill"] == "攻击" and dp.result_step["no_gcd"] is True
    assert dp.result_step["expr"] == "!Param[2031]&Param[2011]", dp.result_step
    dp.close()

    pk = G.ExprPickerDialog(None, ctx, initial={"func": "SpellUsable", "args": "顺劈斩"},
                            skill_choices=["英勇打击", "顺劈斩"])
    pk._update_preview()
    assert pk.lb_raw.text() == "判断条件表达式：SpellUsable[顺劈斩]"
    assert pk.lb_desc.text() == "表达式解释：顺劈斩 可用", pk.lb_desc.text()
    pk._on_ok()
    assert pk.result_dsl == "SpellUsable[顺劈斩]"
    pk.close()
    pk2 = G.ExprPickerDialog(None, ctx, initial={"func": "Param", "param": "0463", "op": ">", "value": "70"})
    pk2._update_preview()
    assert pk2.lb_raw.text() == "判断条件表达式：Param[0463]>70", pk2.lb_raw.text()
    assert pk2.lb_desc.text() == "表达式解释：自身主能量值 > 70", pk2.lb_desc.text()
    pk2._on_ok()
    assert pk2.result_dsl == "Param[0463]>70"
    pk2.close()
    print("StepEditDialog / ExprPickerDialog: OK")

    # ---------- 6. 全部内置 COA 循环都能渲染中文条件 ----------
    n_cycles = n_steps = 0
    for ini_path in sorted(glob.glob(os.path.join(BUILD, "data", "rotations_coa", "*", "*.INI"))):
        cyc2 = E.Cycle(ini_path)
        n_cycles += 1
        for st2 in cyc2.steps:
            n_steps += 1
            desc = E.describe_expr(st2["expr"], cycle=cyc2)
            assert desc and "表达式有误" not in desc, (ini_path, st2, desc)
            assert "SpellUsable[" not in desc and "Param[" not in desc, (ini_path, st2, desc)
    assert n_cycles == 70 and n_steps >= 300, (n_cycles, n_steps)
    print("all built-in cycles Chinese description: %d cycles / %d steps OK" % (n_cycles, n_steps))

    # ---------- 7. GUI 表格列/编辑器静态检查 ----------
    src = io.open(os.path.join(BUILD, "gui", "coa_qt.py"), encoding="utf-8").read()
    for token in ("公共GCD", "条件说明（中文）", "class ExprPickerDialog", "class StepEditDialog",
                  "def parse_cycle_doc", "def render_cycle_doc", "高级源码"):
        assert token in src, token
    print("GUI static markers: OK")
finally:
    import shutil
    shutil.rmtree(tmp, ignore_errors=True)

print("\nCOA v1.0.0 editor/GCD tests: OK")
