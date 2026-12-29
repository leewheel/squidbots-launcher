# -*- coding: utf-8 -*-
"""v0.4.19 回归：目标/焦点 debuff 任意来源语义 + 组合键单次 SendInput 批量投递。"""
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "engine"))
import coa_engine as E  # noqa

src = open(os.path.join(ROOT, "gui", "coa_qt.py"), encoding="utf-8").read()
assert 'APP_VERSION = "1.0.0"' in src
toc = open(os.path.join(ROOT, "addon", "CoAAssistant", "CoAAssistant.toc"), encoding="utf-8").read()
assert "## Version: 1.0.0" in toc
print("版本断言 OK: v0.4.19")

ROT = os.path.join(ROOT, "data", "rotations_coa")


class FakeGP:
    def __init__(self, player=None, target=None, focus=None):
        self.player = dict(player or {})
        self.target = dict(target or {})
        self.focus = dict(focus or {})

    def param(self, k):
        return 0.0

    def auras(self, start, limit=E.AURA_MAX):
        if start == E.PLAYERAURA_START:
            return dict(self.player)
        if start == E.DESTAURA_START:
            return dict(self.target)
        if start == E.FOCUSAURA_START:
            return dict(self.focus)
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


# ---- 引擎函数直接验证：任意来源 ----
c = cyc("亡灵巫师/亡灵巫师-亡灵复生.INI")
aid = c.idmap["枯萎"][0]
ev = E.Evaluator(FakeGP(target={aid: (10.0, 3, 0)}), c, {})
assert abs(ev.call("debuffleft", [("num", float(aid))]) - 10.0) < 1e-6
assert ev.call("hasdebuff", [("num", float(aid))]) == 1.0
assert ev.call("hasnodebuff", [("num", float(aid))]) == 0.0
assert abs(ev.call("debuffnum", [("num", float(aid))]) - 3.0) < 1e-6
ev_empty = E.Evaluator(FakeGP(target={}), c, {})
assert ev_empty.call("debuffleft", [("num", float(aid))]) == 0.0
assert ev_empty.call("hasnodebuff", [("num", float(aid))]) == 1.0

evf = E.Evaluator(FakeGP(focus={aid: (7.0, 2, 0)}), c, {})
assert abs(evf.call("focusdebuffleft", [("num", float(aid))]) - 7.0) < 1e-6
assert evf.call("focushasdebuff", [("num", float(aid))]) == 1.0
assert evf.call("focushasnodebuff", [("num", float(aid))]) == 0.0
assert abs(evf.call("focusdebuffnum", [("num", float(aid))]) - 2.0) < 1e-6
print("目标/焦点 debuff 任意来源语义 OK")

# ---- 循环条件验证：他人先挂枯萎时不再重复补，缺失时才补 ----
st = step_of(c, "枯萎")
def tf(target):
    return E.truth(E.Evaluator(FakeGP(target=target), c, {}).eval(st["ast"]))
assert tf({}) is True, "missing debuff should trigger"
assert tf({aid: (10.0, 1, 0)}) is False, "other-source debuff should not trigger"
assert tf({aid: (10.0, 1, 1)}) is False, "own debuff should not trigger"
print("亡灵巫师-亡灵复生 枯萎 任意来源判定 OK")

# 再取一个带 HasNoDebuff 的 DoT 条件（仪祭师-原初 地震术）
c2 = cyc("仪祭师/仪祭师-原初.INI")
aid2 = c2.idmap["地震术"][0]
st2 = [s for s in c2.steps if s["skill"] == "地震术" and "Debuff" in s.get("expr", "")][0]
def tf2(target):
    return E.truth(E.Evaluator(FakeGP(target=target), c2, {}).eval(st2["ast"]))
assert tf2({}) is True
assert tf2({aid2: (8.0, 1, 0)}) is False
print("仪祭师-原初 地震术 任意来源判定 OK")

# ---- send_combo 单次 SendInput 批量投递 ----
captured = []


def _cap_items(n, arr):
    if hasattr(arr, "_obj"):
        arr = [arr._obj]
    return [(int(arr[i].u.ki.wVk), int(arr[i].u.ki.dwFlags), int(arr[i].u.ki.wScan))
            for i in range(n)]


class FakeUser32:
    def MapVirtualKeyW(self, vk, mode):
        return vk

    def SendInput(self, n, arr, size):
        captured.append(_cap_items(n, arr))
        return n


real = E._user32
E._user32 = FakeUser32()
try:
    captured.clear()
    assert E.send_combo("ALT-F8") is True
    assert len(captured) == 1
    assert captured[0] == [(0x12, 0, 0x12), (0x77, 0, 0x77), (0x77, 2, 0x77), (0x12, 2, 0x12)]

    captured.clear()
    assert E.send_combo("CTRL-SHIFT-F1") is True
    assert len(captured) == 1
    assert [x[0] for x in captured[0]] == [0x11, 0x10, 0x70, 0x70, 0x10, 0x11]
    assert [x[1] for x in captured[0]] == [0, 0, 0, 2, 2, 2]

    captured.clear()
    assert E.send_combo("ALT-W") is False and captured == []
finally:
    E._user32 = real

eng = open(os.path.join(ROOT, "engine", "coa_engine.py"), encoding="utf-8").read()
seg = eng[eng.index("def send_combo(combo"):eng.index("def has_target(gp)")]
assert "time.sleep" not in seg and "SendInput(len(seq)" in seg
print("COA send_combo 单次 SendInput 批量投递 OK")
print("v0.4.19 COA target-aura / atomic-combo tests: OK")
