#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""生成 COA 版魔兽小助手所需数据。

数据来源：
  tools/source/spells_data.json.gz —— CoAC-Hourglass/Masterwork 导出的 COA 服务端表
      * server.rotationRules：COA 自带 `.rotation` 输出助手的 70 专精优先级（1571 条）
      * server.classSpells / taughtAbilities / ranks 等：职业技能与法术基础信息
  tools/source/classes.json        —— 21 职业 / 70 专精 ID 与英文名
  COA 安装目录 coa-data/classes/*/config.js —— 职业/专精中文名
  COA 安装目录 Server/ClientData/dbc/Spell.dbc —— 英文技能名 -> zhCN 技能名 + 全部 rank ID

输出：
  data/classes_coa.json
  data/keyset_coa.json
  data/spell_names_coa.json
  data/rotations_coa/<职业>/<职业>-<专精>.INI
  data/report_coa.txt
  addon/CoAAssistant/CoAKeyData.lua
  addon/CoAAssistant/CoASpellID.lua

运行：python -I tools/build_coa_data.py
"""
import collections
import gzip
import io
import json
import os
import re
import struct
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)                              # .../coa_assistant
SOURCE = os.path.join(HERE, "source")
DATA_DIR = os.path.join(ROOT, "data")
ADDON_DIR = os.path.join(ROOT, "addon", "CoAAssistant")
ROT_OUT = os.path.join(DATA_DIR, "rotations_coa")

COA_ROOT = os.environ.get(
    "COA_ROOT", r"E:\COA\COA-20261120\COA-PUBLISH-REPACK")
DBC_PATH = os.path.join(COA_ROOT, "Server", "ClientData", "dbc", "Spell.dbc")
COA_DATA_CLASSES = os.path.join(COA_ROOT, "coa-data", "classes")

# 单修饰键位池（每档 42 键 × 3 档，共 126 个）：不用 W/A/S/D/Q/E 作基础键，
# 否则发送 ALT-A/CTRL-D 等组合键时按下/抬起基础键会打断玩家按住移动/平移键。
KEY_POOL_BASE = [c for c in "BCFGHIJKLMNOPRTUVXYZ"] +                 [str(d) for d in range(10)] +                 ["F%d" % i for i in range(1, 13)]
KEY_TIERS = ["ALT-", "CTRL-", "SHIFT-"]
SKILLLINE_DBC_PATH = os.path.join(COA_ROOT, "Server", "ClientData", "dbc", "SkillLineAbility.dbc")
WORLDSERVER_CONF = os.path.join(COA_ROOT, "Server", "configs", "worldserver.conf")


def detect_max_player_level(default=60):
    """从服务器 worldserver.conf 读 MaxPlayerLevel；读不到用 60（COA 当前上限）。"""
    try:
        for line in io.open(WORLDSERVER_CONF, encoding="utf-8", errors="replace"):
            m = re.match(r"^\s*MaxPlayerLevel\s*=\s*(\d+)", line)
            if m:
                return int(m.group(1))
    except Exception:
        pass
    return int(default)


MAX_PLAYER_LEVEL = detect_max_player_level()
# 内部/触发 rank 关键字：同名技能里被动、触发伤害、堆叠层、debuff 等变体不是玩家可施放的主动技能
RANK_INTERNAL_WORDS = (
    "passive", "damage", "proc", "trigger", "stack", "debuff", "heal", "aura",
    "energize", "main hand", "mainhand", "off hand", "offhand", "off-hand",
)

# 同槽互斥/自我维持 buff：原 .rotation 规则只给 SpellUsable（或误用目标 debuff），
# 缺少自身 HaveNoBuff 判断时会每 GCD 重放/互相顶掉；生成后统一补自身检查与同组互斥。
BUFF_GUARD_GROUPS = {
    "群星之相": ["群星之相", "守望者之相"],
    "守望者之相": ["群星之相", "守望者之相"],
    "日蚀誓约": ["日蚀誓约", "光辉誓约"],
    "光辉誓约": ["日蚀誓约", "光辉誓约"],
    "尤格萨隆的意志": ["尤格萨隆的意志", "亚煞极的意志"],
    "亚煞极的意志": ["尤格萨隆的意志", "亚煞极的意志"],
    "灼热箭袋": ["灼热箭袋", "毒药箭袋"],
    "毒药箭袋": ["灼热箭袋", "毒药箭袋"],
    "献祭光环": ["献祭光环"],
    "枯萎毒素": ["枯萎毒素"],
    "战争瘟疫": ["战争瘟疫"],
    "快速拔枪": ["快速拔枪"],
}
BUFF_TARGET_CHECK_REPLACE = {"日蚀誓约", "亚煞极的意志", "毒药箭袋", "枯萎毒素"}


def apply_buff_guards(steps):
    out = []
    for zh, expr in steps:
        if zh in BUFF_TARGET_CHECK_REPLACE:
            expr = re.sub(r"&HasNoDebuff\[%s\]" % re.escape(zh), "", expr)
        for other in BUFF_GUARD_GROUPS.get(zh, []):
            token = "HaveNoBuff[%s]" % other
            if token not in expr:
                expr += "&" + token
        out.append((zh, expr))
    return out

CLASS_TOKENS = {
    12: "BARBARIAN", 13: "WITCHDOCTOR", 14: "FELSWORN", 15: "WITCHHUNTER",
    16: "STORMBRINGER", 17: "KNIGHTOFXOROTH", 18: "GUARDIAN", 19: "TEMPLAR",
    20: "BLOODMAGE", 21: "RANGER", 22: "CHRONOMANCER", 23: "NECROMANCER",
    24: "PYROMANCER", 25: "CULTIST", 26: "STARCALLER", 27: "SUNCLERIC",
    28: "TINKER", 29: "VENOMANCER", 30: "REAPER", 31: "PRIMALIST",
    32: "RUNEMASTER",
}

# ---- COA 服务端 .rotation（CoARotationAssist.cpp Allowed）过滤用枚举 ----
# 枚举取自 COA 上游 src/server/shared/SharedDefines.h、SpellAuraDefines.h 与 SpellInfo.cpp _data 表：
#   服务端 Allowed() 攻击目标时只选 DealsDamage && !IsPositive 的伤害技能（沿 effectTriggerSpell 递归），
#   并跳过 IsPassive / HasManualEffect / IsAutoRepeatRangedSpell（fallback 另跳 CD>15s 与 IsAffectingArea）。
# 本地生成器按「该职业真正可学的主动 rank（active_ids_for：MaxPlayerLevel 等级上限 +
#   非被动 + 非内部 rank 变体 + 服务端可学表/SkillLineAbility 职业技能线）+ 有伤害 + 非自动重复 +
#   无手动效果」过滤规则：
#   增益/治疗/召唤/位移/陷阱/嘲讽/附魔等无伤害或手动技能在服务端 .rotation 中不会被选中，
#   本地助手照搬会反复施放（如游侠 樵夫适应 800266、巫医 瓶中精魂、守护者 尖刺强化）。
#   不检查目标类型，保留正面锥形/地面 AOE 等伤害技能（如 碾压 Crush 500915/501003 系）。
# 例外：SCRIPTED_DAMAGE_NAMES 是静态 effect 表看不出伤害、实际由核心脚本/光环造成伤害的主动技能，
#   保留（官方 Allowed 静态扫描会漏掉它们，但本地按键可正常施放并造成伤害）。
SCRIPTED_DAMAGE_NAMES = {"eldritch shock", "pyroclasm", "hurricane", "houndmaster's call"}
DAMAGE_EFFECTS = {2, 9, 17, 31, 58, 62, 121}   # SCHOOL_DAMAGE, HEALTH_LEECH, WEAPON_DAMAGE_NOSCHOOL, WEAPON_PERCENT_DAMAGE,
                                              # WEAPON_DAMAGE, POWER_BURN, NORMALIZED_WEAPON_DMG
DAMAGE_AURAS = {3, 53, 89}                    # PERIODIC_DAMAGE, PERIODIC_LEECH, PERIODIC_DAMAGE_PERCENT
PERIODIC_AURAS = {3, 8, 53, 89}               # + PERIODIC_HEAL（周期技能去重 HasNoDebuff 用）
HEAL_EFFECTS = {10, 67, 136}                  # HEAL, HEAL_MAX_HEALTH, HEAL_PCT
HEAL_AURAS = {8}                              # PERIODIC_HEAL
MANUAL_EFFECTS = {5, 18, 24, 28, 29, 33, 36, 41, 42, 43, 56, 94, 96, 113, 114, 138, 149, 157}
MANUAL_AURAS = {2, 6, 11, 36, 241}            # MOD_POSSESS, MOD_CHARM, MOD_TAUNT, MOD_SHAPESHIFT, FORCE_MOVE_FORWARD
# 目标枚举（COA SharedDefines.h Targets）：解析自 SpellInfo.cpp SpellImplicitTargetInfo::_data
#   AREA_TARGETS：SelectionCategory 为 AREA/CONE → 官方 fallback 的 IsAffectingArea() 会跳过
AREA_TARGETS = {7, 8, 15, 16, 20, 24, 30, 31, 33, 34, 37, 51, 52, 54, 56, 59, 60, 61, 93, 104, 108}


def norm_key(s):
    return re.sub(r"\s+", "", str(s or "").strip().lower())


def log(*a):
    print("[coa-data]", *a, flush=True)


def read_text(path):
    raw = open(path, "rb").read()
    for enc in ("utf-8-sig", "utf-8", "gbk", "gb18030"):
        try:
            return raw.decode(enc)
        except Exception:
            pass
    return raw.decode("utf-8", "ignore")


def lua_str(s):
    s = str(s)
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + '"'


def fmt_num(v):
    if isinstance(v, bool):
        return "1" if v else "0"
    if isinstance(v, float) and v.is_integer():
        return str(int(v))
    return str(v)


# --------------------------------------------------------------------------- #
# 载入源数据
# --------------------------------------------------------------------------- #
def load_sources():
    with gzip.open(os.path.join(SOURCE, "spells_data.json.gz"), "rt", encoding="utf-8") as f:
        sd = json.load(f)
    with open(os.path.join(SOURCE, "classes.json"), encoding="utf-8") as f:
        cj = json.load(f)

    # coa-data 中文名
    zh_cls = {}
    zh_spec = {}
    if os.path.isdir(COA_DATA_CLASSES):
        for slug in os.listdir(COA_DATA_CLASSES):
            p = os.path.join(COA_DATA_CLASSES, slug, "config.js")
            if not os.path.isfile(p):
                continue
            t = read_text(p).strip()
            t = re.sub(r"^\s*window\.COA_CLASS\s*=\s*", "", t)
            t = t.rstrip(";").strip()
            try:
                cfg = json.loads(t)
            except Exception:
                continue
            en = norm_key(cfg.get("en") or "")
            zh_cls[en] = cfg.get("zh") or cfg.get("en") or slug
            for sp in cfg.get("specs") or []:
                se = norm_key(sp.get("en") or "")
                if se:
                    zh_spec[se] = sp.get("name") or sp.get("zh") or sp.get("en") or se
    return sd, cj, zh_cls, zh_spec


def parse_spell_dbc(needed_en):
    """扫描 COA Spell.dbc，返回 {en_lower: [{'id','en','zh'}]}（只保留 needed_en 中的名字）。"""
    need = {n.encode("utf-8") for n in needed_en}
    out = collections.defaultdict(list)
    if not os.path.isfile(DBC_PATH):
        log("WARN Spell.dbc not found:", DBC_PATH)
        return out
    with open(DBC_PATH, "rb") as f:
        d = f.read()
    if d[:4] != b"WDBC":
        raise RuntimeError("not a WDBC file: " + DBC_PATH)
    nrec, nfields, rsize, sstr = struct.unpack_from("<IIII", d, 4)
    sbase = 20 + nrec * rsize

    def cstr(off):
        if not off or off >= sstr:
            return ""
        e = d.find(b"\0", sbase + off)
        if e < 0:
            e = sbase + sstr
        return d[sbase + off:e].decode("utf-8", "replace")

    for i in range(nrec):
        base = 20 + i * rsize
        en_off = struct.unpack_from("<I", d, base + 136 * 4)[0]
        if not en_off or en_off >= sstr:
            continue
        e = d.find(b"\0", sbase + en_off)
        if e < 0:
            continue
        raw = d[sbase + en_off:e]
        if raw.lower() not in need:
            continue
        sid = struct.unpack_from("<I", d, base)[0]
        en = raw.decode("utf-8", "replace")
        zh_off = struct.unpack_from("<I", d, base + 140 * 4)[0]
        zh = cstr(zh_off) if zh_off else ""
        out[en.strip().lower()].append({"id": sid, "en": en, "zh": zh})
    for k in out:
        out[k].sort(key=lambda x: x["id"])
    return out


def parse_skillline_ability():
    """读取 COA SkillLineAbility.dbc：{spellId: {skillLineId,...}}；文件缺失返回空表。"""
    out = collections.defaultdict(set)
    if not os.path.isfile(SKILLLINE_DBC_PATH):
        log("WARN SkillLineAbility.dbc not found:", SKILLLINE_DBC_PATH)
        return out
    try:
        with open(SKILLLINE_DBC_PATH, "rb") as f:
            d = f.read()
        if d[:4] != b"WDBC":
            return out
        nrec, nfields, rsize, _sstr = struct.unpack_from("<IIII", d, 4)
        if nfields < 3:
            return out
        for i in range(nrec):
            base = 20 + i * rsize
            vals = struct.unpack_from("<3I", d, base)
            sl, sid = int(vals[1]), int(vals[2])
            if sl and sid:
                out[sid].add(sl)
    except Exception as e:
        log("WARN parse SkillLineAbility.dbc failed:", e)
    return out


# --------------------------------------------------------------------------- #
# 主流程
# --------------------------------------------------------------------------- #
def main():
    t0 = time.time()
    os.makedirs(DATA_DIR, exist_ok=True)
    os.makedirs(ADDON_DIR, exist_ok=True)
    if os.path.isdir(ROT_OUT):
        import shutil
        shutil.rmtree(ROT_OUT)
    os.makedirs(ROT_OUT, exist_ok=True)

    sd, cj, zh_cls, zh_spec = load_sources()
    spells = sd["spells"]
    srv = sd["server"]
    rules = srv.get("rotationRules") or []
    log("rotationRules:", len(rules), "spells:", len(spells), "MaxPlayerLevel:", MAX_PLAYER_LEVEL)

    # 职业/专精索引
    classes = []
    cls_by_en = {}
    spec_by_id = {}
    for c in cj["classes"]:
        cid = int(c["id"])
        en = c["name"]
        zh = zh_cls.get(norm_key(en)) or en
        specs = []
        for sp in c.get("specs") or []:
            sid = int(sp["id"])
            sen = sp["name"]
            szh = zh_spec.get(norm_key(sen)) or sen
            rec = {"id": sid, "name_en": sen, "name_zh": szh}
            specs.append(rec)
            spec_by_id[sid] = {"class_id": cid, "class_en": en, "class_zh": zh,
                               "spec_en": sen, "spec_zh": szh}
        classes.append({"id": cid, "name_en": en, "name_zh": zh,
                        "token": CLASS_TOKENS.get(cid, en.upper().replace(" ", "")),
                        "color": c.get("color", "#cccccc"), "specs": specs})
        cls_by_en[en.lower()] = classes[-1]
    log("classes:", len(classes), "specs:", len(spec_by_id))

    # 每职业 classSpells / taughtAbilities
    class_spells = collections.defaultdict(dict)  # cid -> {spellId: requiredLevel}
    for r in srv.get("classSpells") or []:
        cid = int(r.get("classId") or 0)
        sid = int(r.get("spellId") or 0)
        if cid and sid:
            class_spells[cid][sid] = min(class_spells[cid].get(sid, 99), int(r.get("requiredLevel") or 0))
    taught = collections.defaultdict(set)  # (cid, specId) -> {spellId}
    for r in srv.get("taughtAbilities") or []:
        key = (int(r.get("classId") or 0), int(r.get("specId") or 0))
        if int(r.get("spellId") or 0):
            taught[key].add(int(r["spellId"]))

    # 第一步：收集规则中用到的英文名，查 DBC 的 zhCN 名与全部 rank ID
    needed_en = set()
    for r in rules:
        sp = (r.get("spell") or "").strip()
        if sp:
            needed_en.add(sp.lower())
        arg = (r.get("argument") or "").strip()
        if arg and r.get("when") in ("MissingDebuff", "TargetAura", "HasAura", "MissingAura", "AuraStacks"):
            needed_en.add(arg.lower())
    # classSpells / taught 的名字也给 fallback 用
    id_to_sd_name = {}
    for sid, s in spells.items():
        nm = (s.get("spellName") or "").strip()
        if nm:
            id_to_sd_name[int(sid)] = nm
    for cid, m in class_spells.items():
        for sid in m:
            nm = id_to_sd_name.get(sid)
            if nm:
                needed_en.add(nm.lower())
    for key, ids in taught.items():
        for sid in ids:
            nm = id_to_sd_name.get(sid)
            if nm:
                needed_en.add(nm.lower())
    for r in srv.get("progression") or []:
        nm = id_to_sd_name.get(int(r.get("spellId") or 0))
        if nm:
            needed_en.add(nm.lower())
    for r in srv.get("talentReplacements") or []:
        ids = [r.get("originalSpellId"), r.get("parentSpellId")]
        for rk in r.get("ranks") or []:
            ids.append(rk.get("spellId"))
        for sid in ids:
            nm = id_to_sd_name.get(int(sid or 0))
            if nm:
                needed_en.add(nm.lower())

    log("needed English names:", len(needed_en))
    dbc = parse_spell_dbc(needed_en)
    log("DBC resolved names:", len(dbc))

    # spells_data 自身就是 sim 用的法术库（约 1.9 万条，已滤掉绝大多数 NPC/废弃变体），
    # 优先用它作 ID 集合；DBC 只负责英文名 -> zhCN 名。
    sd_ids_by_en = collections.defaultdict(list)
    for sid, s in spells.items():
        nm = (s.get("spellName") or "").strip().lower()
        if nm:
            sd_ids_by_en[nm].append((int(s.get("spellLevel") or 0), int(sid)))
    for k in sd_ids_by_en:
        sd_ids_by_en[k] = [sid for lvl, sid in sorted(sd_ids_by_en[k])]
    # en_lower -> (zh_name, [ids])。同名技能在不同 rank 可能有不同中文名
    # （如 Crush: 碾压/粉碎/碾碎/重压），按 spells_data 的 rank 链取玩家可学链，
    # 再用链上最高阶 rank 的中文名作为规范名；运行时插件按 IsSpellKnown 取实际已学 rank 的名字。
    rank_re = re.compile(r"^\s*rank\s*\d+\s*$", re.I)

    def primary_ids(en):
        sids = sd_ids_by_en.get(en, [])
        prim = []
        for sid in sids:
            s = spells.get(str(sid)) or spells.get(sid) or {}
            lvl = int(s.get("spellLevel") or 0)
            if lvl > MAX_PLAYER_LEVEL:
                continue
            rk = (s.get("rank") or "").strip()
            if not rk or rank_re.match(rk):
                prim.append(sid)
        return prim or list(sids)

    dbc_zh_by_id = {}
    all_ids_by_en = {}
    for en, rows in dbc.items():
        all_ids_by_en[en] = sorted({r["id"] for r in rows})
        for r in rows:
            if r.get("zh"):
                dbc_zh_by_id[r["id"]] = r["zh"].strip()

    en_zh = {}
    en_ids = {}
    en_bind_ids = {}
    en_names = {}
    missing_zh = []
    for en in needed_en:
        all_sids = list(sd_ids_by_en.get(en, [])) or list(all_ids_by_en.get(en, []))
        prim = primary_ids(en)
        # primary 用于绑定（取已学最高 rank 的真实名字）；all 用于光环/条件/名字表
        en_ids[en] = all_sids
        en_bind_ids[en] = prim
        zh = ""
        # 取链上最高阶 rank（最后一个有中文名的）的中文名
        for sid in reversed(prim or all_sids):
            if dbc_zh_by_id.get(sid):
                zh = dbc_zh_by_id[sid]
                break
        if not zh:
            rows = dbc.get(en) or []
            for r in rows:
                if r.get("zh"):
                    zh = r["zh"].strip()
                    break
        if not zh:
            missing_zh.append(en)
            zh = en
        en_zh[en] = zh
        nm_set = []
        for sid in all_sids:
            z = dbc_zh_by_id.get(sid)
            if z and z not in nm_set:
                nm_set.append(z)
        if zh not in nm_set:
            nm_set.insert(0, zh)
        en_names[en] = nm_set
    log("names with zh:", len(needed_en) - len([x for x in missing_zh if x in needed_en]), "/", len(needed_en))
    if missing_zh:
        log("WARN missing zhCN/no DBC rows (%d): %s" % (len(missing_zh), ", ".join(sorted(set(missing_zh))[:20])))

    def zh_of(en):
        return en_zh.get((en or "").strip().lower(), en or "")

    def ids_of(en):
        return en_ids.get((en or "").strip().lower(), [])

    # ---- 玩家真正可施放的主动 rank（排除同名被动/触发/堆叠/debuff 等内部变体） ----
    # 同名技能在 spells_data 里往往混有被动天赋、触发伤害、堆叠 aura 等 ID：
    # 若把这些 ID 也写进 MySpells/SpellUsable，客户端的 IsUsableSpell(名字) 可能命中
    # 已学主动 rank 而让条件恒真（无视真实冷却）。按以下三条判定：
    #   1) 非被动（SPELL_ATTR0_PASSIVE=0x40）；
    #   2) rank 不是内部变体（Damage/Proc/Stack/Debuff/Heal/Aura/Off-hand 等）；
    #   3) 属于该职业：服务端 classSpells/taughtAbilities/progression/talentReplacements 可学表，
    #      或 SkillLineAbility.dbc 落在该职业技能线集合内。
    sla_by_spell = parse_skillline_ability()
    class_learn_ids = collections.defaultdict(set)
    class_skilllines = collections.defaultdict(set)

    def _learn_add(cid, sid, req_level=None):
        cid = int(cid or 0)
        sid = int(sid or 0)
        if req_level is not None and int(req_level or 0) > MAX_PLAYER_LEVEL:
            return
        if cid and sid:
            class_learn_ids[cid].add(sid)
            class_skilllines[cid].update(sla_by_spell.get(sid, ()))

    for r in srv.get("classSpells") or []:
        _learn_add(r.get("classId"), r.get("spellId"), r.get("requiredLevel"))
    for r in srv.get("taughtAbilities") or []:
        _learn_add(r.get("classId"), r.get("spellId"), r.get("requiredLevel"))
    for r in srv.get("progression") or []:
        _learn_add(r.get("classId"), r.get("spellId"), r.get("requiredLevel"))
        _learn_add(r.get("classId"), r.get("firstSpellId"))
    for r in srv.get("talentReplacements") or []:
        cid = int(r.get("classId") or 0)
        _learn_add(cid, r.get("originalSpellId"))
        _learn_add(cid, r.get("parentSpellId"))
        for rk in r.get("ranks") or []:
            _learn_add(cid, rk.get("spellId"), rk.get("requiredLevel"))

    def _is_active_spell(sid):
        s = spells.get(str(int(sid))) or spells.get(int(sid))
        if not s:
            return False
        if int(s.get("spellLevel") or 0) > MAX_PLAYER_LEVEL:
            return False
        if int(s.get("attributes") or 0) & 0x40:      # SPELL_ATTR0_PASSIVE
            return False
        rk = (s.get("rank") or "").strip()
        if rk and not rank_re.match(rk):
            low = rk.lower()
            if any(w in low for w in RANK_INTERNAL_WORDS):
                return False
        return True

    def active_ids_for(cid, en):
        """该职业真正可学/可施放的主动 rank ID（<=MaxPlayerLevel，非被动/内部变体）；用于绑定与 SpellUsable 采样。"""
        cid = int(cid or 0)
        enl = (en or "").strip().lower()
        out = []
        for sid in ids_of(enl):
            if not _is_active_spell(sid):
                continue
            if sid in class_learn_ids.get(cid, ()) or \
                    (sla_by_spell.get(sid, set()) & class_skilllines.get(cid, set())):
                if sid not in out:
                    out.append(int(sid))
        return out

    # 周期法术判定（spells_data 的 effectApplyAuraName）
    def is_periodic(en):
        for sid in ids_of(en):
            s = spells.get(str(sid)) or spells.get(sid)
            if s:
                auras = s.get("effectApplyAuraName") or []
                if any(a in PERIODIC_AURAS for a in auras):
                    return True
        return False

    # ---- CoARotationAssist.cpp Allowed() 过滤（spells_data 近似）----
    _skill_flag_cache = {}

    def _t3(v):
        if not isinstance(v, (list, tuple)):
            v = [v] if v else []
        return (list(v) + [0, 0, 0])[:3]

    def _skill_flags(sid, depth=0, stack=None):
        """(deals_damage, heals, manual_effect)；spells_data 无此 ID 返回 None。
        与服务端一致：DealsDamage/Heals/HasManualEffect 都会沿 effectTriggerSpell 递归（depth<=3）；
        官方 HasManualEffect 对 depth>3 的触发链直接返回 true，这里同样处理。"""
        key = int(sid)
        if depth == 0 and key in _skill_flag_cache:
            return _skill_flag_cache[key]
        s = spells.get(str(key)) or spells.get(key)
        if not s:
            return None
        if stack is None:
            stack = set()
        if key in stack:
            return (False, False, False)
        if depth > 3:
            return (False, False, True)
        stack = stack | {key}
        eff = _t3(s.get("effect"))
        aura = _t3(s.get("effectApplyAuraName"))
        trig = _t3(s.get("effectTriggerSpell"))
        dmg = heal = man = False
        for i in range(3):
            if eff[i] in DAMAGE_EFFECTS or aura[i] in DAMAGE_AURAS:
                dmg = True
            if eff[i] in HEAL_EFFECTS or aura[i] in HEAL_AURAS:
                heal = True
            if eff[i] in MANUAL_EFFECTS or aura[i] in MANUAL_AURAS:
                man = True
            if trig[i]:
                sub = _skill_flags(int(trig[i]), depth + 1, stack)
                if sub:
                    dmg = dmg or sub[0]
                    heal = heal or sub[1]
                    man = man or sub[2]
        res = (dmg, heal, man)
        if depth == 0:
            _skill_flag_cache[key] = res
        return res

    def _allowed_attack_sid(sid):
        """服务端 .rotation 攻击模式能否选中该技能；None = spells_data 无此 ID（未知）。
        判据：非被动（SPELL_ATTR0_PASSIVE）+ 非自动重复（SPELL_ATTR2_AUTO_REPEAT）+ 无手动效果（HasManualEffect）
        + 有伤害效果（DealsDamage，沿 effectTriggerSpell 递归）。
        不额外检查目标类型，保留正面锥形/地面 AOE 等伤害技能（如 碾压 Crush 500915/501003 系）。"""
        s = spells.get(str(sid)) or spells.get(sid)
        if not s:
            return None
        flags = _skill_flags(sid)
        if flags is None:
            return None
        dmg, _heal, man = flags
        if int(s.get("attributes") or 0) & 0x40:          # SPELL_ATTR0_PASSIVE
            return False
        if int(s.get("attributesEx2") or 0) & 0x20:      # SPELL_ATTR2_AUTO_REPEAT（魔杖/自动射击等）
            return False
        if man:                                           # 冲锋/跳跃/召唤/复活/嘲讽/变形等手动效果
            return False
        if not dmg:
            return False
        return True

    def _allowed_attack_any(ids, en=""):
        """同名全部可学 rank 中任一可被服务端选中即保留；全部未知（缺数据）时保守保留。
        en 命中 SCRIPTED_DAMAGE_NAMES 时直接保留（脚本/光环造成伤害的主动技能）。"""
        if (en or "").strip().lower() in SCRIPTED_DAMAGE_NAMES:
            return True
        seen_known = False
        for sid in ids:
            r = _allowed_attack_sid(sid)
            if r is None:
                continue
            seen_known = True
            if r:
                return True
        return not seen_known

    # 第二步：按专精生成循环
    rules_by_spec = collections.OrderedDict()
    for r in rules:
        sid = int(r.get("specialization") or 0)
        rules_by_spec.setdefault(sid, []).append(r)

    known_spec_ids = set(spec_by_id.keys())
    orphan = [s for s in rules_by_spec if s not in known_spec_ids]
    if orphan:
        log("WARN rules for unknown specs:", orphan)

    keyset = {"classes": {}, "cycles": [], "generated": time.strftime("%Y-%m-%d %H:%M:%S")}
    key_lua = ["-- generated by tools/build_coa_data.py (from COA Spell.dbc + CoAC-Hourglass server tables) -- do not edit",
               "COA_KEYDATA = {"]
    spell_lua_ids = {}
    names_map = {}
    report = []
    unresolved = []
    collisions = []
    filtered_rules = []

    class_steps = collections.defaultdict(dict)  # cid -> {zh_name: {"spell": zh_name}}
    class_spell_ids = collections.defaultdict(set)

    for c in classes:
        cid = int(c["id"])
        zh_c = c["name_zh"]
        # 同一职业内不同英文技能可能翻译成同一中文名（如 Shock 与 Electrocute 高 rank 都叫“电击”），
        # 不能共用一个步骤/键位/IDMAP 键；发生重名时给标签追加英文名区分（绑定仍按已学 rank 真实名字）。
        rule_names = []
        _seen_en = set()
        for _sp in c["specs"]:
            for _r in rules_by_spec.get(int(_sp["id"]), []):
                _en = (_r.get("spell") or "").strip().lower()
                if _en and _en not in _seen_en:
                    _seen_en.add(_en)
                    rule_names.append(_en)
        zh_groups = collections.defaultdict(set)
        for _en in rule_names:
            zh_groups[zh_of(_en)].add(_en)
        label_map = {}
        for _en in rule_names:
            _zh = zh_of(_en)
            label_map[_en] = _zh if len(zh_groups[_zh]) == 1 else "%s(%s)" % (_zh, _en)

        def label_of(en):
            enl = (en or "").strip().lower()
            if enl in label_map:
                return label_map[enl]
            _zh = zh_of(en)
            if _zh in zh_groups and zh_groups[_zh] != {enl}:
                lab = "%s(%s)" % (_zh, enl)
            else:
                lab = _zh
            zh_groups.setdefault(_zh, set()).add(enl)
            label_map[enl] = lab
            return lab

        for sp in c["specs"]:
            spid = int(sp["id"])
            zh_s = sp["name_zh"]
            cycle_name = "%s-%s" % (zh_c, zh_s)
            sp_rules = rules_by_spec.get(spid, [])
            if not sp_rules:
                report.append("SKIP %s (no rules for spec %d)" % (cycle_name, spid))
                continue

            steps = []  # (text zh spell, expr)
            used_zh = set()
            idmap = collections.OrderedDict()
            en_by_zh = {}

            def add_idmap(en):
                enl = (en or "").strip().lower()
                ids = ids_of(enl)
                if not ids:
                    return
                idmap[label_of(enl)] = ids
                idmap[en] = ids

            for r in sp_rules:
                en = (r.get("spell") or "").strip()
                w = (r.get("when") or "").strip()
                arg = (r.get("argument") or "").strip()
                th = r.get("threshold", 0)
                if not en:
                    continue
                zh = label_of(en)
                ids = ids_of(en)
                if not ids:
                    unresolved.append("%s: spell %r has no ID (skipped)" % (cycle_name, en))
                    continue
                # 按服务端 .rotation 的 Allowed() 过滤：SelfOnly 规则只在目标是自己时才会被选（攻击循环不选）；
                # 无伤害/自动重复/手动效果技能在攻击目标时永远选不中；按该职业真正可学的主动 rank
                # （active_ids_for，排除同名被动/内部触发/跨职业变体）判定，与服务器 learned 表一致。
                if r.get("selfOnly"):
                    filtered_rules.append("%s: rule %r [%s] selfOnly" % (cycle_name, en, w))
                    continue
                enl = en.lower()
                prev_en = en_by_zh.get(zh)
                if prev_en and prev_en != enl:
                    collisions.append("%s: skill name collision %r: %s vs %s" % (cycle_name, zh, prev_en, enl))
                else:
                    en_by_zh[zh] = enl
                bind_ids = active_ids_for(cid, enl)
                if not bind_ids:
                    filtered_rules.append("%s: rule %r [%s] no active learnable rank (passive/internal only)" % (cycle_name, en, w))
                    continue
                if not _allowed_attack_any(bind_ids, enl):
                    filtered_rules.append("%s: rule %r [%s] not attack-Allowed (no damage/auto-repeat/manual)" % (cycle_name, en, w))
                    continue
                add_idmap(en)
                class_spell_ids[cid].update(bind_ids)
                parts = ["SpellUsable[%s]" % zh]
                if w in ("Ready", ""):
                    pass
                elif w == "MissingDebuff":
                    parts.append("HasNoDebuffA[%s]" % label_of(arg))
                    add_idmap(arg)
                elif w == "TargetAura":
                    parts.append("HasDebuffA[%s]" % label_of(arg))
                    add_idmap(arg)
                elif w == "HasAura":
                    parts.append("HaveBuff[%s]" % label_of(arg))
                    add_idmap(arg)
                elif w == "MissingAura":
                    parts.append("HaveNoBuff[%s]" % label_of(arg))
                    add_idmap(arg)
                elif w == "AuraStacks":
                    parts.append("BuffNum[%s]>=%s" % (label_of(arg), fmt_num(th)))
                    add_idmap(arg)
                elif w == "TargetHealth":
                    parts.append("Param[2426]<%s" % fmt_num(th))
                elif w == "SelfHealth":
                    parts.append("Param[0326]<%s" % fmt_num(th))
                elif w == "Mana":
                    parts.append("Param[4726]<%s" % fmt_num(th))
                elif w == "Resource":
                    if arg.strip().lower() == "energy":
                        parts.append("Param[4746]>=%s" % fmt_num(th))
                    else:
                        parts.append("Param[4766]>=%s" % fmt_num(th))
                else:
                    unresolved.append("%s: unknown condition %r" % (cycle_name, w))
                    continue
                if is_periodic(en):
                    parts.append("HasNoDebuff[%s]" % zh)
                expr = "&".join(parts)
                if zh in used_zh:
                    # 同一技能多条件：技能名相同，keyset 中共用同一键，没问题
                    pass
                used_zh.add(zh)
                class_steps[cid].setdefault("__ids__", {})
                class_steps[cid]["__ids__"].setdefault(zh, ids_of(en))
                class_steps[cid].setdefault("__bind_ids__", {})
                class_steps[cid]["__bind_ids__"].setdefault(zh, list(bind_ids))
                class_steps[cid].setdefault("__names__", {})
                class_steps[cid]["__names__"].setdefault(zh, en_names.get((en or "").strip().lower(), [zh]))
                steps.append((zh, expr))

            # 回退：AssistFallback 近似（已学、伤害、CD<=15s、非 AoE、按等级倒序）
            fb_candidates = {}
            for sid, req in class_spells.get(cid, {}).items():
                fb_candidates[sid] = req
            for sid in taught.get((cid, spid), set()):
                fb_candidates.setdefault(sid, 0)
            for sid in srv.get("talentReplacements") or []:
                if int(sid.get("classId") or 0) == cid and int(sid.get("specId") or 0) in (0, spid):
                    for rk in sid.get("ranks") or []:
                        if int(rk.get("spellId") or 0):
                            fb_candidates.setdefault(int(rk["spellId"]), 0)
            for pr in srv.get("progression") or []:
                if int(pr.get("classId") or 0) == cid and int(pr.get("requiredLevel") or 0) <= 60:
                    if int(pr.get("spellId") or 0):
                        fb_candidates.setdefault(int(pr["spellId"]), 0)
            fb = []
            for sid in fb_candidates:
                s = spells.get(str(sid)) or spells.get(sid)
                if not s:
                    continue
                en = (s.get("spellName") or "").strip()
                if not en:
                    continue
                zh = label_of(en)
                if not zh or zh in used_zh:
                    continue
                attr = int(s.get("attributes") or 0)
                if attr & 0x40:  # passive
                    continue
                if int(s.get("attributesEx2") or 0) & 0x20:  # auto repeat（服务端 Allowed 同样跳过）
                    continue
                if max(int(s.get("recoveryTime") or 0), int(s.get("categoryRecoveryTime") or 0)) > 15000:
                    continue
                # 与官方 fallback 的 usable(info, true) 一致：只允许 Allowed() 攻击分支技能
                if not _allowed_attack_sid(sid):
                    continue
                # 官方 IsAffectingArea() 跳过（AREA/CONE 目标）
                tgts = [t for t in _t3(s.get("effectImplicitTargetA")) + _t3(s.get("effectImplicitTargetB")) if t]
                if any(t in AREA_TARGETS for t in tgts):
                    continue
                lvl = int(s.get("spellLevel") or 0)
                fb.append((lvl, -sid, sid, zh, en))
            fb.sort(reverse=True)
            added = 0
            for lvl, _neg, sid, zh, en in fb:
                if zh in used_zh or added >= 10:
                    continue
                enl = (en or "").strip().lower()
                bind_ids = active_ids_for(cid, enl)
                if not bind_ids:
                    continue
                prev_en = en_by_zh.get(zh)
                if prev_en and prev_en != enl:
                    collisions.append("%s: fallback skill name collision %r: %s vs %s" % (cycle_name, zh, prev_en, enl))
                    continue
                en_by_zh[zh] = enl
                parts = ["SpellUsable[%s]" % zh]
                if is_periodic(en):
                    parts.append("HasNoDebuff[%s]" % zh)
                steps.append((zh, "&".join(parts)))
                used_zh.add(zh)
                class_steps[cid].setdefault("__ids__", {})
                class_steps[cid]["__ids__"].setdefault(zh, ids_of(en))
                class_steps[cid].setdefault("__bind_ids__", {})
                class_steps[cid]["__bind_ids__"].setdefault(zh, list(bind_ids))
                class_steps[cid].setdefault("__names__", {})
                class_steps[cid]["__names__"].setdefault(zh, en_names.get(enl, [zh]))
                class_spell_ids[cid].update(bind_ids)
                add_idmap(en)
                added += 1

            # 写 INI
            steps = apply_buff_guards(steps)
            d = os.path.join(ROT_OUT, zh_c)
            os.makedirs(d, exist_ok=True)
            fname = cycle_name + ".INI"
            lines = ["[%s]" % cycle_name,
                     "Desc=COA 自带 .rotation 优先级（%s / %s）" % (sp["name_en"], zh_s)]
            for i, (zh, expr) in enumerate(steps, 1):
                lines.append("Condition%d=%s:%s" % (i, zh, expr))
            lines.append("")
            lines.append("[IDMAP-USER]")
            for k, ids in idmap.items():
                lines.append("%s=%s:" % (k, ",".join(str(x) for x in ids)))
            with open(os.path.join(d, fname), "w", encoding="utf-8", newline="\n") as f:
                f.write("\n".join(lines) + "\n")

            for zh, expr in steps:
                if not zh.startswith("__"):
                    class_steps[cid][zh] = zh

            keyset["cycles"].append({
                "file": fname,
                "path": os.path.join("rotations_coa", zh_c, fname),
                "name": cycle_name,
                "cn": zh_c,
                "class": c["token"],
                "class_index": cid,
                "spec_id": spid,
                "spec_en": sp["name_en"],
                "steps": len(steps),
            })
            n_skipped = sum(1 for x in filtered_rules if x.startswith(cycle_name + ": "))
            report.append("%-24s spec=%-3d rules=%-2d steps=%-3d fallback=%d skipped=%d" % (
                cycle_name, spid, len(sp_rules), len(steps), added, n_skipped))

    # 第三步：写 keyset_coa.json 与 CoAKeyData.lua
    for c in classes:
        cid = int(c["id"])
        token = c["token"]
        pool = [tier + k for tier in KEY_TIERS for k in KEY_POOL_BASE]
        steps_json = {}
        entries = []
        ids_map = class_steps.get(cid, {}).get("__ids__", {})
        bind_map = class_steps.get(cid, {}).get("__bind_ids__", {})
        names_map_c = class_steps.get(cid, {}).get("__names__", {})
        for zh in sorted(k for k in class_steps.get(cid, {}).keys() if not k.startswith("__")):
            if not pool:
                raise SystemExit("key pool exhausted for %s" % token)
            key = pool.pop(0)
            sids = list(ids_map.get(zh) or [])
            bsids = list(bind_map.get(zh) or sids)
            alt_names = list(names_map_c.get(zh) or [zh])
            steps_json[zh] = {"key": key, "kind": "spell", "spell": zh, "ids": sids, "names": alt_names}
            entries.append({"kind": "spell", "key": key, "name": zh, "ids": bsids})
        keyset["classes"][token] = {"index": cid, "cn": c["name_zh"], "en": c["name_en"], "steps": steps_json}
        key_lua.append("  [%d] = { name = %s, cn = %s, entries = {" % (
            cid, lua_str(token), lua_str(c["name_zh"])))
        for e in entries:
            id_list = ",".join(str(x) for x in (e.get("ids") or []))
            key_lua.append('    { kind = "spell", key = %s, name = %s, ids = {%s} },' % (
                lua_str(e["key"]), lua_str(e["name"]), id_list))
        key_lua.append("  }},")
        log("class %2d %-12s %-6s cycles=%d steps=%d" % (
            cid, token, c["name_zh"], len([x for x in keyset["cycles"] if x["class"] == token]), len(entries)))
    key_lua.append("}")

    with open(os.path.join(DATA_DIR, "keyset_coa.json"), "w", encoding="utf-8") as f:
        json.dump(keyset, f, ensure_ascii=False, indent=1)
    with open(os.path.join(ADDON_DIR, "CoAKeyData.lua"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(key_lua) + "\n")

    # 第四步：COASpells（每职业需要采样的主动技能 ID：规则/回退技能主动 rank + 本职业可学主动技能）
    # 只写主动 rank：被动/内部触发变体不进 spell_cells，避免 SpellUsable 被同名变体污染。
    for c in classes:
        cid = int(c["id"])
        ids = set(class_spell_ids.get(cid, set()))
        ids.update(sid for sid in class_learn_ids.get(cid, set()) if _is_active_spell(sid))
        # 限制 900（GameParams SPELL_MAX）
        ids = sorted(ids)
        if len(ids) > 900:
            log("WARN class %d spell ids %d > 900, truncated" % (cid, len(ids)))
            ids = ids[:900]
        spell_lua_ids[cid] = ids
    lua = ["-- generated by tools/build_coa_data.py (from COA Spell.dbc + server tables) -- do not edit",
           "COASpells = {"]
    for i in range(1, 33):
        ids = spell_lua_ids.get(i, [])
        lua.append("  {" + ",".join(str(x) for x in ids) + "},")
    lua.append("}")
    lua.append("COATaSpells = {}")
    with open(os.path.join(ADDON_DIR, "CoASpellID.lua"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lua) + "\n")

    # 第五步：spell_names_coa.json（zh/en 名 -> 全部 ID）
    for en in needed_en:
        ids = ids_of(en)
        if ids:
            names_map[en_zh.get(en, en)] = ids
            names_map[en] = ids
    # 也加入每职业 COASpells 里所有技能的 zh/en 名字，便于 SpellUsable 用中文名
    for sid, s in spells.items():
        nm = (s.get("spellName") or "").strip().lower()
        if nm and any(int(sid) in v for v in spell_lua_ids.values()):
            ids = ids_of(nm)
            if ids:
                names_map.setdefault(en_zh.get(nm, nm), ids)
                names_map.setdefault(nm, ids)
    with open(os.path.join(DATA_DIR, "spell_names_coa.json"), "w", encoding="utf-8") as f:
        json.dump(names_map, f, ensure_ascii=False)
    log("spell_names_coa.json names:", len(names_map))

    # 第六步：classes_coa.json（GUI 用）
    out_classes = []
    for c in classes:
        cc = dict(c)
        cc["cycles"] = [x for x in keyset["cycles"] if x["class"] == c["token"]]
        out_classes.append(cc)
    with open(os.path.join(DATA_DIR, "classes_coa.json"), "w", encoding="utf-8") as f:
        json.dump({"classes": out_classes, "generated": keyset["generated"]}, f, ensure_ascii=False, indent=1)

    # 报告
    rep = ["COA 循环数据生成报告", "生成时间: " + keyset["generated"], ""]
    rep.append("职业: %d  专精: %d  规则: %d  循环: %d" % (len(classes), len(spec_by_id), len(rules), len(keyset["cycles"])))
    rep.append("")
    rep.extend(report)
    if unresolved:
        rep.append("")
        rep.append("未解析/未知规则 (%d):" % len(unresolved))
        rep.extend("  " + x for x in unresolved[:100])
    if filtered_rules:
        rep.append("")
        rep.append("按服务端 .rotation Allowed() 过滤掉的规则 (%d):" % len(filtered_rules))
        rep.extend("  " + x for x in filtered_rules[:400])
    if collisions:
        rep.append("")
        rep.append("技能名冲突 (%d):" % len(collisions))
        rep.extend("  " + x for x in collisions[:50])
    with open(os.path.join(DATA_DIR, "report_coa.txt"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(rep) + "\n")
    log("cycles:", len(keyset["cycles"]), "unresolved:", len(unresolved),
        "filtered:", len(filtered_rules), "collisions:", len(collisions))
    log("done in %.1fs" % (time.time() - t0))


if __name__ == "__main__":
    main()
