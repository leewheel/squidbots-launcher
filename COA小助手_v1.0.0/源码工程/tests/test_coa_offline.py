# -*- coding: utf-8 -*-
"""COA 小助手离线校验：Lua 语法、循环/键位一致性、引擎 dry-run 选择逻辑。"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "engine"))
import coa_engine as E  # noqa

DATA = os.path.join(ROOT, "data")
ADDON = os.path.join(ROOT, "addon", "CoAAssistant")


def test_lua_syntax():
    import lupa
    lua = lupa.LuaRuntime()
    bad = []
    files = sorted(f for f in os.listdir(ADDON) if f.endswith(".lua"))
    for fn in files:
        code = open(os.path.join(ADDON, fn), encoding="utf-8").read()
        try:
            lua.compile(code)
        except Exception as e:
            bad.append((fn, str(e)[:200]))
    assert not bad, "lua syntax errors: %r" % (bad,)
    print("lua syntax ok: %d files" % len(files))


def test_keyset_cycles():
    ks = E.load_keyset(os.path.join(DATA, "keyset_coa.json"))
    names = E.load_names_map()
    assert len(ks["classes"]) == 21, len(ks["classes"])
    assert len(ks["cycles"]) == 70, len(ks["cycles"])
    bad = []
    missing = set()
    total_steps = 0
    for c in ks["cycles"]:
        cyc = E.Cycle(os.path.join(DATA, c["path"]))
        total_steps += len(cyc.steps)
        if cyc.parse_errors:
            bad.append((c["name"], "parse", cyc.parse_errors[:2]))
            continue
        steps = ks["classes"][c["class"]]["steps"]
        for st in cyc.steps:
            if st["skill"] not in steps:
                bad.append((c["name"], "missing key", st["skill"]))
            elif not steps[st["skill"]].get("key"):
                bad.append((c["name"], "no key", st["skill"]))
            for fn in ("SpellUsable", "HaveBuff", "HaveNoBuff", "HasNoDebuff",
                       "HasNoDebuffA", "HasDebuffA", "BuffNum"):
                for m in re.finditer(fn + r"\[([^\]]+)\]", st["expr"]):
                    arg = m.group(1)
                    if arg not in cyc.idmap and arg not in names:
                        missing.add((c["name"], fn, arg))
    assert not bad, "keyset/cycle errors: %r" % (bad[:20],)
    assert not missing, "names missing ids: %r" % (list(missing)[:20],)
    print("keyset/cycles ok: 21 classes, 70 cycles, %d steps" % total_steps)


def _make_gp():
    n = E.GP_SIZE + 1
    arr = [0.0] * (n + 1)
    arr[1] = E.MAGIC
    for i in range(2, 11):
        arr[i] = E.MAGIC + (i - 1)
    return arr


class GP:
    def __init__(self, arr):
        self.arr = arr

    def set_param(self, p, value):
        vi = p // 100
        off = (p % 100) // 10
        ln = p % 10
        if ln > 4:
            ln -= 4
        shift = (off - ln) * 8
        packed = int(self.arr[vi + 10])
        mask = ((1 << (8 * ln)) - 1) << shift
        packed = (packed & ~mask) | ((int(round(value * 10)) << shift) & mask)
        self.arr[vi + 10] = float(packed)

    def add_spell(self, idx, sid, usable=1, cd=0.0):
        v = (1 if usable else 0) | ((int(cd * 10) & 0xFFFF) << 16)
        self.arr[E.SPELLINFO_START + 2 * idx + E.ARRAY_SHIFT] = float(sid)
        self.arr[E.SPELLINFO_START + 1 + 2 * idx + E.ARRAY_SHIFT] = float(v)

    def add_aura(self, start, idx, sid, stacks=1, by_player=1, left=10.0):
        v = (by_player & 0xFF) | ((stacks & 0xFF) << 8) | ((int(left * 10) & 0xFFFF) << 16)
        self.arr[start + 2 * idx + E.ARRAY_SHIFT] = float(sid)
        self.arr[start + 1 + 2 * idx + E.ARRAY_SHIFT] = float(v)


def _eval(arr, class_cn, cycle_name, token):
    gp = E.GameParams.__new__(E.GameParams)
    gp.arr = [0.0] + arr[1:]
    gp.pid = None
    gp.proc = None
    gp.base = None
    gp.stride = 16
    ks = E.load_keyset(os.path.join(DATA, "keyset_coa.json"))
    cyc = E.Cycle(os.path.join(DATA, "rotations_coa", class_cn, cycle_name + ".INI"))
    ev = E.Evaluator(gp, cyc, E.load_names_map(), ks)
    return ev.choose(token), ev, cyc


def test_engine_choose():
    names = E.load_names_map()

    # --- 野蛮人-残暴：所有技能可用 -> 选第一条；第一条不可用 -> 选下一条 ---
    arr = _make_gp()
    gp = GP(arr)
    cyc = E.Cycle(os.path.join(DATA, "rotations_coa", "野蛮人", "野蛮人-残暴.INI"))
    for i, st in enumerate(cyc.steps, 1):
        ids = names.get(st["skill"], [])
        if ids:
            gp.add_spell(i, ids[0], usable=1)
    res, _ev, _cyc = _eval(arr, "野蛮人", "野蛮人-残暴", "BARBARIAN")
    assert res is not None, "no choice for 残暴"
    assert res[0] == cyc.steps[0]["skill"], (res[0], cyc.steps[0]["skill"])
    print("残暴 all-usable ->", res[0], res[1])

    first_zh = cyc.steps[0]["skill"]
    arr2 = _make_gp()
    gp2 = GP(arr2)
    for i, st in enumerate(cyc.steps, 1):
        zh = st["skill"]
        if names.get(zh):
            gp2.add_spell(i, names[zh][0], usable=0 if zh == first_zh else 1)
    res2, _ev, _cyc = _eval(arr2, "野蛮人", "野蛮人-残暴", "BARBARIAN")
    assert res2 and res2[0] != first_zh, res2
    print("残暴 first-off ->", res2[0], res2[1])

    # --- 唤星者-月之祭司 Condition1: SpellUsable & Param[4726]<15 ---
    cyc3 = E.Cycle(os.path.join(DATA, "rotations_coa", "唤星者", "唤星者-月之祭司.INI"))
    arr3 = _make_gp()
    gp3 = GP(arr3)
    for i, st in enumerate(cyc3.steps, 1):
        ids = names.get(st["skill"], [])
        if ids:
            gp3.add_spell(i, ids[0], usable=1)
    gp3.set_param(4726, 10.0)
    res3, _ev, _cyc = _eval(arr3, "唤星者", "唤星者-月之祭司", "STARCALLER")
    assert res3[0] == cyc3.steps[0]["skill"], res3
    print("月之祭司 mana=10 ->", res3[0], res3[1])

    arr4 = _make_gp()
    gp4 = GP(arr4)
    for i, st in enumerate(cyc3.steps, 1):
        ids = names.get(st["skill"], [])
        if ids:
            gp4.add_spell(i, ids[0], usable=1)
    gp4.set_param(4726, 50.0)
    res4, _ev, _cyc = _eval(arr4, "唤星者", "唤星者-月之祭司", "STARCALLER")
    assert res4 and res4[0] != cyc3.steps[0]["skill"], res4
    print("月之祭司 mana=50 ->", res4[0], res4[1])

    # --- BuffNum: 焚烧 爆炸: BuffNum[余烬]>=3 ---
    cyc_baozha = E.Cycle(os.path.join(DATA, "rotations_coa", "炎术师", "炎术师-焚烧.INI"))
    zh_baozha = "爆炸"
    idx_target = None
    for i, st in enumerate(cyc_baozha.steps, 1):
        if st["skill"] == zh_baozha:
            idx_target = i
            break
    assert idx_target, "爆炸 not in 焚烧"

    def run_with_stacks(stacks):
        arr5 = _make_gp()
        gp5 = GP(arr5)
        seen = {}
        for i, st in enumerate(cyc_baozha.steps, 1):
            zh = st["skill"]
            ids = names.get(zh, [])
            if not ids or zh in seen:
                continue
            seen[zh] = 1 if i >= idx_target else 0
            gp5.add_spell(len(seen), ids[0], usable=seen[zh])
        for j, aid in enumerate(names.get("余烬", [])[:3], 1):
            gp5.add_aura(E.PLAYERAURA_START, j, aid, stacks=stacks, by_player=1)
        return _eval(arr5, "炎术师", "炎术师-焚烧", "PYROMANCER")[0]

    r_hi = run_with_stacks(3)
    r_lo = run_with_stacks(2)
    assert r_hi and r_hi[0] == zh_baozha, r_hi
    assert r_lo and r_lo[0] != zh_baozha, r_lo
    print("焚烧 余烬=3 ->", r_hi[0], "| 余烬=2 ->", r_lo[0])


if __name__ == "__main__":
    test_lua_syntax()
    test_keyset_cycles()
    test_engine_choose()
    print("ALL OFFLINE TESTS PASSED")
