# -*- coding: utf-8 -*-
"""v1.0.0 输出循环严格审查回归测试（COA）：
1. 光环布局 63 槽（63/191/319/447，GP 2300）插件与引擎一致，64 个光环不串到目标段；
2. 数据闭环：全部循环条件可解析、IDMAP 完整；每步绑定 ID 为主动 rank（非被动/内部变体）、
   存在于 COASpells 且与 CoAKeyData 一致；无 WASDQE 不安全基础键；
3. 绑定失败屏蔽 / 旧不安全绑定拒绝；
4. 生成器/插件包含主动 ID 过滤、SkillLineAbility、清理旧绑定与升级重绑。
"""
import gzip
import io
import json
import os
import re
import sys
import tempfile

BUILD = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(BUILD, "engine"))
import coa_engine as E  # noqa

DATA = os.path.join(BUILD, "data")
ADDON = os.path.join(BUILD, "addon", "CoAAssistant")
TOOLS = os.path.join(BUILD, "tools")


def read(p):
    return io.open(p, encoding="utf-8").read()


def test_layout():
    assert E.PLAYERAURA_START == 63 and E.DESTAURA_START == 191
    assert E.FOCUSAURA_START == 319 and E.SPELLINFO_START == 447
    assert E.AURA_MAX == 63 and E.GP_SIZE == 2300
    wow = read(os.path.join(ADDON, "CoAAssistant.lua"))
    for token in ("local PLAYERAURA_START = 63", "local DESTAURA_START = 191",
                  "local FOCUSAURA_START = 319", "local SPELLINFO_START = 447",
                  "local COA_AURA_SLOTS = 63", "for i = 11, 2300 do"):
        assert token in wow, token
    assert wow.count("while name and Index <= COA_AURA_SLOTS do") == 1
    diag = read(os.path.join(ADDON, "CoADiag.lua"))
    assert "gp[255 +" not in diag and "size2100" not in diag and "447" in diag and "2300" in diag

    # 引擎按新布局读取 63 个光环，不串到目标段
    n = E.GP_SIZE + 1
    arr = [0.0] * (n + 1)
    arr[1] = E.MAGIC
    for i in range(2, 11):
        arr[i] = E.MAGIC + (i - 1)
    for i in range(1, 64):
        arr[E.PLAYERAURA_START + 2 * i + E.ARRAY_SHIFT] = float(900000 + i)
        v = 1 | (2 << 8) | ((int(100) & 0xFFFF) << 16)
        arr[E.PLAYERAURA_START + 1 + 2 * i + E.ARRAY_SHIFT] = float(v)
    arr[E.DESTAURA_START + 2 * 1 + E.ARRAY_SHIFT] = float(12345)
    arr[E.DESTAURA_START + 1 + 2 * 1 + E.ARRAY_SHIFT] = float(1 | (1 << 8) | (100 << 16))
    gp = E.GameParams.__new__(E.GameParams)
    gp.arr = arr
    assert len(gp.auras(E.PLAYERAURA_START)) == 63
    assert len(gp.auras(E.DESTAURA_START)) == 1
    assert E.DESTAURA_START + 2 * 64 == E.FOCUSAURA_START
    assert E.FOCUSAURA_START + 2 * 64 == E.SPELLINFO_START
    print("layout 63 slots + no cross-segment: OK")


def test_data_closed_loop():
    sd = json.load(gzip.open(os.path.join(TOOLS, "source", "spells_data.json.gz"),
                             "rt", encoding="utf-8"))
    spells = sd["spells"]
    ks = json.load(open(os.path.join(DATA, "keyset_coa.json"), encoding="utf-8"))
    assert len(ks["classes"]) == 21 and len(ks["cycles"]) == 70

    # COASpells 只包含主动 rank（无 passive/内部变体）
    sid_lua = read(os.path.join(ADDON, "CoASpellID.lua"))
    m = re.search(r"COASpells\s*=\s*\{(.*?)\n\}", sid_lua, re.S)
    assert m
    cells = []
    for line in m.group(1).splitlines():
        line = line.strip()
        if line.startswith("{") and line.endswith("},"):
            inner = line[1:-2].strip()
            cells.append([int(x) for x in inner.split(",") if x.strip()] if inner else [])
    assert len(cells) == 32
    internal_words = ("passive", "damage", "proc", "trigger", "stack", "debuff", "heal",
                      "aura", "energize", "main hand", "mainhand", "off hand", "offhand", "off-hand")
    for cid, ids in enumerate(cells, 1):
        if not ids:
            continue
        for sid in ids:
            sp = spells.get(str(sid)) or {}
            assert not (int(sp.get("attributes") or 0) & 0x40), ("passive in COASpells", cid, sid)
            rk = (sp.get("rank") or "").strip()
            if rk and not re.match(r"^rank\s*\d+$", rk, re.I):
                low = rk.lower()
                assert not any(w in low for w in internal_words), ("internal rank in COASpells", cid, sid, rk)

    # CoAKeyData 与 keyset 对应，全部为主动 ID 且包含在 COASpells
    kd = read(os.path.join(ADDON, "CoAKeyData.lua"))
    blocks = re.findall(r'\[(\d+)\]\s*=\s*\{\s*name\s*=\s*"([^"]+)",\s*cn\s*=\s*"([^"]+)",\s*entries\s*=\s*\{(.*?)\n\s*\}\},', kd, re.S)
    bind = {}
    for cid, tok, cn, body in blocks:
        d = {}
        for mm in re.finditer(r'kind\s*=\s*"spell",\s*key\s*=\s*"([^"]*)",\s*name\s*=\s*"([^"]+)",\s*ids\s*=\s*\{([^}]*)\}',
                              body):
            key, name, ids = mm.groups()
            d[name] = (key, [int(x) for x in ids.split(",") if x.strip()])
        bind[int(cid)] = d
    assert sum(len(v) for v in bind.values()) == sum(len(v["steps"]) for v in ks["classes"].values())

    names = json.load(open(os.path.join(DATA, "spell_names_coa.json"), encoding="utf-8"))
    total_cond = 0
    for tok, info in ks["classes"].items():
        cid = info["index"]
        cell = set(cells[cid - 1])
        keys = [st["key"] for st in info["steps"].values()]
        assert len(keys) == len(set(keys)), ("duplicate key", tok)
        for sk, st in info["steps"].items():
            assert not E.is_unsafe_combo(st["key"]), ("unsafe key", tok, sk, st["key"])
            assert sk in bind.get(cid, {}), ("no CoAKeyData", tok, sk)
            bkey, bids = bind[cid][sk]
            assert bkey == st["key"], (tok, sk, bkey, st["key"])
            assert bids, (tok, sk)
            assert set(bids) <= cell, ("bind ids not in COASpells", tok, sk)
            assert set(bids) <= set(st["ids"]), ("bind ids not in keyset ids", tok, sk)
            assert set(bids) == (set(st["ids"]) & cell), ("cells/bind mismatch", tok, sk)

    for c in ks["cycles"]:
        t = read(os.path.join(DATA, c["path"]))
        idmap = {}
        for line in t.split("[IDMAP-USER]", 1)[1].splitlines():
            if "=" in line:
                k, v = line.split("=", 1)
                idmap[k.strip()] = [int(x) for x in v.rstrip(":").split(",") if x.strip()]
        for line in t.splitlines():
            if not line.startswith("Condition"):
                continue
            total_cond += 1
            _n, rest = line.split("=", 1)
            sk, expr = rest.split(":", 1)
            assert sk in ks["classes"][c["class"]]["steps"], (c["name"], sk)
            for fn, arg in re.findall(r"([A-Za-z]+)\[([^\]]*)\]", expr):
                if fn == "Param":
                    assert arg.isdigit(), (c["name"], line)
                    continue
                assert arg in idmap, ("IDMAP missing", c["name"], line)
    assert total_cond >= 900, total_cond

    # 关键修复样本：同中文名不同技能已拆分；被动/内部变体不进绑定；跨职业技能不混入
    st = ks["classes"]["STORMBRINGER"]["steps"]
    assert "电刑" in st and "电击" in st
    assert bind[16]["电刑"][1] == [801844, 501421, 501422, 501423, 501424, 501425,
                                 501426, 501427, 501428]
    assert bind[16]["电击"][1] == [804020, 503326, 503327, 503328, 503329, 503330,
                                 503331, 503332, 504634]
    wh = ks["classes"]["WITCHHUNTER"]["steps"]["诅咒"]
    assert bind[15]["诅咒"][1] == [520062, 520214, 520215, 520216, 520217]
    assert 806149 not in wh["ids"] or 806149 not in bind[15]["诅咒"][1]
    rm = bind[32]["符文湮灭"][1]
    assert rm == [805794], rm
    assert bind[16]["乱舞"][1] == [707543]
    # 已按主动 ID + Allowed 剔除死规则/跨职业同名技能
    assert "黎明" not in ks["classes"]["SUNCLERIC"]["steps"]
    assert "屠戮" not in ks["classes"]["WITCHHUNTER"]["steps"]
    assert "尸体爆炸" not in ks["classes"]["NECROMANCER"]["steps"]
    print("data closed loop: %d cycles / %d steps / %d conditions: OK" % (
        len(ks["cycles"]), sum(len(v["steps"]) for v in ks["classes"].values()), total_cond))


def test_overlay_fail_and_unsafe():
    ks = {"classes": {"TEST": {"steps": {
        "技能A": {"kind": "spell", "spell": "技能A", "names": ["技能A"], "key": "ALT-B"},
        "技能B": {"kind": "spell", "spell": "技能B", "names": ["技能B"], "key": "ALT-C"},
        "技能C": {"kind": "spell", "spell": "技能C", "names": ["技能C"], "key": "ALT-F"},
    }}}}
    ov = {"macro": {}, "spell": {"技能B": "ALT-D", "技能C": "SHIFT-F5"},
          "failed_macro": set(), "failed_spell": {"技能A"},
          "bind_record_present": True, "unsafe_skipped": []}
    hit, miss = E.apply_bind_overlay(ks, "TEST", ov)
    steps = ks["classes"]["TEST"]["steps"]
    assert steps["技能A"].get("unbound") and steps["技能A"]["key"] == ""
    assert steps["技能B"]["key"] == "ALT-C" and not steps["技能B"].get("bound_key")  # ALT-D 不安全被拒绝
    assert steps["技能C"]["key"] == "SHIFT-F5"
    assert ov["unsafe_skipped"] and ov["unsafe_skipped"][0][0] == "技能B"

    tmp = tempfile.mkdtemp(prefix="coa_audit_")
    try:
        ini = os.path.join(tmp, "c.INI")
        io.open(ini, "w", encoding="utf-8").write(
            "[t]\nCondition1=技能A:Param[2011]\nCondition2=技能B:Param[2011]\n")
        cyc = E.Cycle(ini)
        class GP:
            def __init__(self):
                self.a = {2011: 1}
            def param(self, k):
                return self.a.get(int(k), 0.0)
            def spell_cells(self):
                return {}
            def auras(self, start, limit=63):
                return {}
        ev = E.Evaluator(GP(), cyc, {}, ks)
        assert ev.choose("TEST") == ("技能B", "ALT-C", "spell"), ev.choose("TEST")
    finally:
        import shutil
        shutil.rmtree(tmp, ignore_errors=True)
    assert not E._sync_valid_key("ALT-A") and not E._sync_valid_key("CTRL-W")
    assert E._sync_valid_key("ALT-B") and E._sync_valid_key("SHIFT-F5")
    print("bind failure skip + unsafe combo reject: OK")


def test_source_markers():
    gen = read(os.path.join(TOOLS, "build_coa_data.py"))
    for token in ("parse_skillline_ability", "active_ids_for", "_is_active_spell",
                  "RANK_INTERNAL_WORDS", "label_of", "只写主动 rank"):
        assert token in gen, token
    assert 'B", "C", "F"' in gen or '"BCFGHIJKLMNOPRTUVXYZ"' in gen
    assert 'chr(c) for c in range(ord("A")' not in gen
    key_src = read(os.path.join(ADDON, "CoAKey.lua"))
    for token in ("COA_UNSAFE_BASE", "coa_cleanup_stale_bindings", "pending_rebind",
                  "PLAYER_LEVEL_UP", "SPELLS_CHANGED", "coa_in_combat",
                  '"B", "C", "F", "G"'):
        assert token in key_src, token
    wow = read(os.path.join(ADDON, "CoAAssistant.lua"))
    assert "if (not usable) or oom then" in wow
    eng = read(os.path.join(BUILD, "engine", "coa_engine.py"))
    for token in ("def target_gate", "class CombatTracker", "def is_unsafe_combo",
                  "def combo_edge", "failed_spell", "def _observe_history"):
        assert token in eng, token
    print("source markers: OK")


test_layout()
test_data_closed_loop()
test_overlay_fail_and_unsafe()
test_source_markers()
print("\nCOA v1.0.0 rotation audit tests: OK")
