# -*- coding: utf-8 -*-
"""v0.4.19 COA 循环自身 buff 互斥/自身检查回归测试。"""
import glob
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "engine"))
import coa_engine as E  # noqa

DATA = os.path.join(ROOT, "data")
ROT = os.path.join(DATA, "rotations_coa")
MY = os.path.join(DATA, "my_cycles")

src = open(os.path.join(ROOT, "gui", "coa_qt.py"), encoding="utf-8").read()
assert 'APP_VERSION = "1.0.0"' in src
toc = open(os.path.join(ROOT, "addon", "CoAAssistant", "CoAAssistant.toc"), encoding="utf-8").read()
assert "## Version: 1.0.0" in toc


class FakeGP:
    def __init__(self, player=None):
        self.player = player or {}

    def param(self, k):
        return 0.0

    def auras(self, start, limit=E.AURA_MAX):
        if start == E.PLAYERAURA_START:
            return dict(self.player)
        return {}

    def spell_cells(self):
        class Cells(dict):
            def get(self, sid, default=None):
                return {"raw": 1, "usable": 1, "focus": 1, "cd": 0.0, "casttime": 0, "count": 0}
        return Cells()


def cyc(rel):
    return E.Cycle(os.path.join(ROT, rel))


def step_of(cycle, skill, idx=0):
    hits = [s for s in cycle.steps if s["skill"] == skill]
    assert hits, (cycle.name, skill)
    return hits[idx]


def ev_skill(cycle, skill, player=None, idx=0):
    c = cyc(cycle)
    ev = E.Evaluator(FakeGP(player), c, {})
    return E.truth(ev.eval(step_of(c, skill, idx)["ast"]))


def text_of(rel, skill):
    t = open(os.path.join(ROT, rel), encoding="utf-8").read()
    for ln in t.splitlines():
        if ln.startswith("Condition") and ":%" not in ln and ln.split("=", 1)[1].split(":", 1)[0] == skill:
            return ln
    raise KeyError((rel, skill))


# ---------------- 文件/解析 ----------------
# v1.0.0：70 个已有循环作为内置脚本放在 rotations_coa（共享循环区）；my_cycles 只放玩家自定义循环
files = glob.glob(os.path.join(ROT, "**", "*.INI"), recursive=True)
assert len(files) == 70, (ROT, len(files))
for f in files:
    c = E.Cycle(f)
    assert not c.parse_errors, (f, c.parse_errors)
for f in glob.glob(os.path.join(MY, "**", "*.INI"), recursive=True):
    c = E.Cycle(f)
    assert not c.parse_errors, (f, c.parse_errors)

gen = open(os.path.join(ROOT, "tools", "build_coa_data.py"), encoding="utf-8").read()
for tok in ("BUFF_GUARD_GROUPS", "BUFF_TARGET_CHECK_REPLACE", "def apply_buff_guards", "apply_buff_guards(steps)"):
    assert tok in gen, tok

# 唤星者 4 专精：群星之相 / 守望者之相 同槽互斥
for rel in ["唤星者/唤星者-哨兵.INI", "唤星者/唤星者-守望者.INI",
            "唤星者/唤星者-月之祭司.INI", "唤星者/唤星者-月守卫.INI"]:
    for sk in ("群星之相", "守望者之相"):
        ln = text_of(rel, sk)
        assert "HaveNoBuff[群星之相]" in ln and "HaveNoBuff[守望者之相]" in ln, (rel, ln)
    # 无 buff 时先列表靠前的群星之相；任一相在身时两者都不再施放
    assert ev_skill(rel, "群星之相", {}) is True
    assert ev_skill(rel, "守望者之相", {}) is True
    c = cyc(rel)
    for aura_id in (c.idmap["群星之相"][0], c.idmap["守望者之相"][0]):
        assert ev_skill(rel, "群星之相", {aura_id: (600.0, 1, 1)}) is False
        assert ev_skill(rel, "守望者之相", {aura_id: (600.0, 1, 1)}) is False

# 太阳祭司 4 专精：日蚀誓约 / 光辉誓约 同槽互斥
for rel in ["太阳祭司/太阳祭司-女武神.INI", "太阳祭司/太阳祭司-炽天使.INI",
            "太阳祭司/太阳祭司-祝福.INI", "太阳祭司/太阳祭司-虔诚.INI"]:
    for sk in ("日蚀誓约", "光辉誓约"):
        ln = text_of(rel, sk)
        assert "HaveNoBuff[日蚀誓约]" in ln and "HaveNoBuff[光辉誓约]" in ln, (rel, ln)
        assert "HasNoDebuff[日蚀誓约]" not in ln
    assert ev_skill(rel, "日蚀誓约", {}) is True
    c = cyc(rel)
    for aura_id in (c.idmap["日蚀誓约"][0], c.idmap["光辉誓约"][0]):
        assert ev_skill(rel, "日蚀誓约", {aura_id: (600.0, 1, 1)}) is False
        assert ev_skill(rel, "光辉誓约", {aura_id: (600.0, 1, 1)}) is False

# 教徒 4 专精：尤格萨隆的意志 / 亚煞极的意志 同槽互斥
for rel in ["教徒/教徒-异端.INI", "教徒/教徒-无畏.INI", "教徒/教徒-神刃.INI", "教徒/教徒-腐蚀.INI"]:
    for sk in ("尤格萨隆的意志", "亚煞极的意志"):
        ln = text_of(rel, sk)
        assert "HaveNoBuff[尤格萨隆的意志]" in ln and "HaveNoBuff[亚煞极的意志]" in ln, (rel, ln)
    assert ev_skill(rel, "尤格萨隆的意志", {}) is True
    c = cyc(rel)
    for aura_id in (c.idmap["尤格萨隆的意志"][0], c.idmap["亚煞极的意志"][0]):
        assert ev_skill(rel, "尤格萨隆的意志", {aura_id: (600.0, 1, 1)}) is False
        assert ev_skill(rel, "亚煞极的意志", {aura_id: (600.0, 1, 1)}) is False

# 游侠-远行者：灼热箭袋 / 毒药箭袋 同槽互斥
rel = "游侠/游侠-远行者.INI"
for sk in ("灼热箭袋", "毒药箭袋"):
    ln = text_of(rel, sk)
    assert "HaveNoBuff[灼热箭袋]" in ln and "HaveNoBuff[毒药箭袋]" in ln, ln
c = cyc(rel)
for aura_id in (c.idmap["灼热箭袋"][0], c.idmap["毒药箭袋"][0]):
    assert ev_skill(rel, "灼热箭袋", {aura_id: (600.0, 1, 1)}) is False
    assert ev_skill(rel, "毒药箭袋", {aura_id: (600.0, 1, 1)}) is False
assert ev_skill(rel, "灼热箭袋", {}) is True

# 恶魔猎手 3 专精：献祭光环 自身检查
for rel in ["恶魔猎手/恶魔猎手-地狱火.INI", "恶魔猎手/恶魔猎手-屠戮.INI", "恶魔猎手/恶魔猎手-暴君.INI"]:
    assert "HaveNoBuff[献祭光环]" in text_of(rel, "献祭光环")
    c = cyc(rel)
    aid = c.idmap["献祭光环"][0]
    assert ev_skill(rel, "献祭光环", {}) is True
    assert ev_skill(rel, "献祭光环", {aid: (30.0, 1, 1)}) is False

# 剧毒术士 3 专精：枯萎毒素 改为自身检查
for rel in ["剧毒术士/剧毒术士-潜猎.INI", "剧毒术士/剧毒术士-维齐尔.INI", "剧毒术士/剧毒术士-腐毒.INI"]:
    ln = text_of(rel, "枯萎毒素")
    assert "HaveNoBuff[枯萎毒素]" in ln and "HasNoDebuff[枯萎毒素]" not in ln, (rel, ln)
    c = cyc(rel)
    aid = c.idmap["枯萎毒素"][0]
    assert ev_skill(rel, "枯萎毒素", {}) is True
    assert ev_skill(rel, "枯萎毒素", {aid: (600.0, 1, 1)}) is False

# 克索诺斯骑士 3 专精：战争瘟疫 自身检查
for rel in ["克索诺斯骑士/克索诺斯骑士-地狱烈焰.INI", "克索诺斯骑士/克索诺斯骑士-战争.INI",
            "克索诺斯骑士/克索诺斯骑士-抗争.INI"]:
    assert "HaveNoBuff[战争瘟疫]" in text_of(rel, "战争瘟疫")
    c = cyc(rel)
    aid = c.idmap["战争瘟疫"][0]
    assert ev_skill(rel, "战争瘟疫", {}) is True
    assert ev_skill(rel, "战争瘟疫", {aid: (600.0, 1, 1)}) is False

# 猎魔人 4 专精：快速拔枪 自身检查（含 BuffNum 分支）
for rel in ["猎魔人/猎魔人-异端审判.INI", "猎魔人/猎魔人-疾弩手.INI",
            "猎魔人/猎魔人-驯犬者.INI", "猎魔人/猎魔人-黑骑士.INI"]:
    c = cyc(rel)
    hits = [s for s in c.steps if s["skill"] == "快速拔枪"]
    assert hits
    for i, st in enumerate(hits):
        assert "HaveNoBuff[快速拔枪]" in st["expr"], (rel, st["expr"])
    aid = c.idmap["快速拔枪"][0]
    assert ev_skill(rel, "快速拔枪", {aid: (10.0, 1, 1)}, idx=len(hits) - 1) is False
    if len(hits) > 1:
        combo_id = c.idmap["六连射击"][0]
        assert ev_skill(rel, "快速拔枪", {aid: (10.0, 1, 1), combo_id: (10.0, 5, 1)}, idx=0) is False

print("COA v0.4.19 buff guard tests: OK")
