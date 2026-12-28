"""The armory: find a character, bot or player, and open its sheet: gear, stats, professions, achievements.

Where each part comes from:

  search        characters.characters, by the start of the name. Bots are the characters of the RNDBOT<n>
                accounts (mod-playerbots); a bot shows its zone, a player never does.
  gear          characters.character_inventory: bag 0, slots 0 to 18 are what the character wears.
                Each row points to characters.item_instance (the copy of the item this character owns:
                its enchantments and random suffix), which points to world.item_template (the item
                itself: name, quality, item level, stats, armour, damage).
  enchantments  item_instance.enchantments is 36 numbers, 3 per enchantment slot (id, duration,
                charges). Slot 0 is the permanent enchantment, slots 2 to 4 the gems in the sockets.
                Their text is in SpellItemEnchantment.dbc.
  suffix        item_instance.randomPropertyId: positive, a row of ItemRandomProperties.dbc
                ("of the Bear"); negative, a row of ItemRandomSuffix.dbc.
  stats         characters.character_stats, which the server fills only when worldserver.conf asks it
                to (PlayerSave.Stats.MinLevel above 0). Without it, the sheet adds up the gear.
  professions   characters.character_skills, named and sorted by SkillLine.dbc (category 11 are the
                professions, 9 the secondary skills such as Cooking or Riding).
  achievements  characters.character_achievement, named from Achievement.dbc.

The database is read with the dashboard's own mysql client (squidbots.py's mysql()). What a visitor
types never goes into the SQL text as such: a name must be letters (one space at most), and it is sent as a hex
literal (X'...'), which no input can break out of. Numbers are formatted as integers.

Without the server's DBC files the sheet still opens: names fall back to numbers ("Achievement #6"),
the main professions keep their names from the table below, and the page says names are missing.
Icons (icons.py): the name from world.itemdisplayinfo_dbc or ItemDisplayInfo.dbc, the picture from a local
client, else from wow.zamimg.com in the browser ("webIcons": false turns that off), else the quality frame.
"""
import threading
import time
import re
import json
import os

from . import enchanters
from .dbc import Tables
from .icons import Icons

#By leewheel 20261202 机器人面板汉化：装备/成就/随机后缀的中文对照表随面板一起发布。
#  服务端 DBC 或数据库缺中文时保留英文回退，不让页面开天窗。
_DASHBOARD_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _load_zh(file_name):
    try:
        with open(os.path.join(_DASHBOARD_DIR, file_name), encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return {}


ACHIEVEMENT_ZH = {**_load_zh("achievement-zh.json"), **_load_zh("achievement-extra-zh.json")}
SUFFIX_ZH = _load_zh("random-suffix-zh.json")
#End By leewheel

RACES = {1: "人类", 2: "兽人", 3: "矮人", 4: "暗夜精灵", 5: "亡灵", 6: "牛头人", 7: "侏儒",
         8: "巨魔", 10: "血精灵", 11: "德莱尼"}
ALLIANCE = {1, 3, 4, 7, 11}
BOT_ACCOUNTS = "RNDBOT%"          # mod-playerbots' random bots all live on RNDBOT<n> accounts
# Letters, and one space between two words: CoA Bots gives its bots a surname ("Gangarna Bot", CoaBotSurname).
NAME_RE = re.compile(r"^[^\W\d_]{2,20}(?: [^\W\d_]{1,20})?$")

#By leewheel 20261206 保留上游新增的榜单常量，装备槽位维持中文（后端返回数据本身中文化）
SLOTS = ["头部", "颈部", "肩部", "衬衣", "胸部", "腰部", "腿部", "脚部", "手腕", "手部",
         "手指", "手指", "饰品", "饰品", "背部", "主手", "副手", "远程", "战袍"]
TOP_EVERY = 600                   # 首页榜单最多每 10 分钟重读一次
TOP_SIZE, TOP_WORN = 10, 10       # 10 行；穿满 10 件才计入平均装等
#End By leewheel
NOT_IN_AVERAGE = {3, 18}          # the shirt and the tabard do not count in the average item level

# ItemModType: what the stat_type columns of item_template mean.
#By leewheel 20261202 属性名改成中文：截图里 HIT RATING / CRITICAL STRIKE RATING 等全大写英文就来自这张表
STAT_NAMES = {
    0: "法力值", 1: "生命值", 3: "敏捷", 4: "力量", 5: "智力", 6: "精神", 7: "耐力",
    12: "防御等级", 13: "躲闪等级", 14: "招架等级", 15: "格挡等级",
    16: "近战命中等级", 17: "远程命中等级", 18: "法术命中等级",
    19: "近战暴击等级", 20: "远程暴击等级", 21: "法术暴击等级",
    28: "近战急速等级", 29: "远程急速等级", 30: "法术急速等级",
    31: "命中等级", 32: "暴击等级", 35: "韧性等级", 36: "急速等级",
    37: "精准等级", 38: "攻击强度", 39: "远程攻击强度", 41: "治疗强度", 42: "法术伤害",
    43: "每 5 秒法力值", 44: "护甲穿透等级", 45: "法术强度", 46: "每 5 秒生命值",
    47: "法术穿透", 48: "格挡值",
}
#End By leewheel
PRIMARY = (7, 4, 3, 5, 6)          # shown first, in the game's own order

# The professions (True) and secondary skills (False) of 3.3.5, for a server without SkillLine.dbc.
#By leewheel 20261202 专业/副业中文（缺 SkillLine.dbc 时的回退）
SKILLS = {171: ("炼金术", True), 164: ("锻造", True), 333: ("附魔", True),
          202: ("工程学", True), 182: ("草药学", True), 773: ("铭文", True),
          755: ("珠宝加工", True), 165: ("制皮", True), 186: ("采矿", True),
          393: ("剥皮", True), 197: ("裁缝", True), 185: ("烹饪", False),
          129: ("急救", False), 356: ("钓鱼", False), 762: ("骑术", False)}
#End By leewheel

#By leewheel 20261202 SkillLine.dbc 里的英文专业名 → 中文（服务器有 DBC 时走这张表）
SKILL_ZH = {"Alchemy": "炼金术", "Blacksmithing": "锻造", "Enchanting": "附魔", "Engineering": "工程学",
            "Herbalism": "草药学", "Inscription": "铭文", "Jewelcrafting": "珠宝加工", "Leatherworking": "制皮",
            "Mining": "采矿", "Skinning": "剥皮", "Tailoring": "裁缝", "Cooking": "烹饪",
            "First Aid": "急救", "Fishing": "钓鱼", "Riding": "骑术"}
#End By leewheel

#By leewheel 20261202 末尾追加 zhCN 装备名（第 30 列）：item_template.name 是英文，
#  中文在 item_template_locale（56 万条 zhCN），读不到才回落英文。前面字段顺序不动，避免打乱 displayid 的 29 号下标。
ITEM_COLUMNS = ("it.name, it.Quality, it.ItemLevel, it.RequiredLevel, it.InventoryType, it.armor, "
                "it.dmg_min1, it.dmg_max1, it.delay, "
                + ", ".join("it.stat_type%d, it.stat_value%d" % (i, i) for i in range(1, 11))
                + ", it.displayid, COALESCE(NULLIF(l.Name, ''), it.name)")
#End By leewheel
CHARACTER_COLUMNS = ("c.name, c.race, c.class, c.gender, c.level, c.zone, "
                     "TRIM(IFNULL(s.data, '0')), g.name, c.online, c.totaltime, a.username LIKE ")


def game_case(text):
    """A name written the way the game stores it, "Gangarna Bot": characters.name compares case and all."""
    return " ".join(word[:1].upper() + word[1:].lower() for word in (text or "").split(" ") if word)


class NotFound(Exception):
    pass


class BadRequest(Exception):
    pass


def sql_value(value):
    """A value as SQL text: an integer as is, a string as a hex literal (nothing in it can end the literal)."""
    if isinstance(value, bool) or not isinstance(value, (int, str)):
        raise TypeError("only int and str go into a query")
    if isinstance(value, int):
        return str(int(value))
    # An introducer, not CONVERT(): the literal then takes the column's collation instead of clashing with it.
    return "_utf8mb4 X'%s'" % value.encode("utf-8").hex() if value else "''"


def build(sql, args=()):
    """`sql` with each %s replaced by its value from `args`, through sql_value()."""
    parts = sql.split("%s")
    if len(parts) != len(args) + 1:
        raise ValueError("%d placeholders for %d values" % (len(parts) - 1, len(args)))
    out = [parts[0]]
    for value, part in zip(args, parts[1:]):
        out += [sql_value(value), part]
    return "".join(out)


def _null(value):
    """mysql -B writes NULL for a missing value."""
    return None if value in (None, "NULL") else value


def _int(value):
    try:
        return int(float(_null(value) or 0))
    except ValueError:
        return 0


def _enchant_ids(text):
    numbers = [int(n) for n in (_null(text) or "").split() if n.lstrip("-").isdigit()]
    numbers += [0] * (36 - len(numbers))
    return numbers[0::3]          # one id per enchantment slot


# The battlegrounds' reputations, whose quartermasters sell their rewards for gold (Faction.dbc ids).
ARENA_BRACKETS = {5: "1v1", 2: "2v2", 3: "3v3"}      # arena_team.type: the core keeps 1v1 in the 5v5 place
BATTLEGROUND_FACTIONS = {509, 510, 729, 730, 889, 890}


class Armory:
    def __init__(self, query, databases, names, dbc_dir, icons_dir, client_dir, web_icons=True, search_client=True,
                 bot_accounts=BOT_ACCOUNTS, gold=None):
        """`query(sql)` returns rows of strings (squidbots.py's mysql()). `names()` returns
        (classes, specs, zones): the dashboard's own lookup tables."""
        self.query, self.names = query, names
        self.bot_accounts = bot_accounts       # the realm's own bot accounts (RNDWC% on the Wildcard realm, say)
        self.chars, self.auth, self.world = databases["characters"], databases["auth"], databases["world"]
        self.dbc = Tables(dbc_dir)
        self.icons = Icons(icons_dir, client_dir, self.dbc, web=web_icons, search=search_client)
        self.tables = {}                    # {table: (checked at, whether it exists)}: CoA Bots' own tables, checked every 10 min
        self.gold = gold                    # gold(guid) -> [[day, copper], ...]: the daily survey's values (Gear.gold_of)
        self.top, self.top_lock = None, threading.Lock()
        self.titles = None            # {title number: "Gladiator %s"}, read once
        self.formulas = enchanters.Formulas(query, self.world, self.dbc)    # the rare enchanting formulas, read once

    def rows(self, sql, args=()):
        return self.query(build(sql, args))

    def _pvp_origins(self, gear, events):
        """PvP vendors' pieces, alike before and after CoA Bots 3.6.1 (which notes an honor purchase "honor" and a gold
        one at a battleground's reputation "vendor"): a piece or an equip event of source "vendor" whose item only PvP
        vendors sell becomes "pvpvendor" ("conquest" when it asks for arena points only, and never as a guess: no such vendor stands in the world); one with no origin (green or better) "pvplikely", a guess the page says is
        one (the simulated battlegrounds put such pieces on with no note before 3.6.1). "honor" stays as it is, but for a
        piece that asks for arena points only: CoA Bots 3.7.0 notes the bots' arena purchases "honor" too."""
        def wanted(origin, quality, entry):
            return entry and (origin in ("vendor", "honor") or (origin in ("unknown", "") and quality >= 2))
        pieces = [(p, "origin") for p in gear if wanted(p.get("origin"), p.get("quality", 0), p.get("entry"))]
        pieces += [(e, "source") for e in events
                   if e.get("kind") == "equip" and wanted(e.get("source"), e.get("quality", 0), e.get("entry"))]
        if not pieces:
            return
        pvp = self._pvp_sold({thing["entry"] for thing, _ in pieces})
        for thing, key in pieces:
            if thing["entry"] in pvp:
                if thing[key] == "honor" and pvp[thing["entry"]] != "conquest":
                    continue
                noted = thing[key] in ("vendor", "honor")
                thing[key] = ("conquest" if noted else thing[key]) if pvp[thing["entry"]] == "conquest" else "pvpvendor" if noted else "pvplikely"

    def _pvp_sold(self, entries):
        """{entry: "honor" or "conquest"}, the entries among `entries` that a vendor sells for PvP: for honor or arena points (npc_vendor.ExtendedCost,
        its ItemExtendedCost.dbc row asking honor (field 1) or arena points (field 2); marks of honor may come with
        them), or for gold at a battleground's reputation (item_template.RequiredReputationFaction: League of Arathor,
        Defilers, Frostwolf, Stormpike, Warsong Outriders, Silverwing Sentinels). Without ItemExtendedCost.dbc only
        the reputation counts. "conquest": at every vendor for arena points only (CoA's name for them, item 43307). {} on any error."""
        wanted = sorted(e for e in entries if e)
        if not wanted:
            return {}
        try:
            rows = self.rows("SELECT DISTINCT v.item, v.ExtendedCost, IFNULL(it.RequiredReputationFaction, 0) "
                             "FROM {w}.npc_vendor v LEFT JOIN {w}.item_template it ON it.entry = v.item "
                             "WHERE v.item IN ({ids})".format(w=self.world, ids=", ".join("%d" % e for e in wanted)))
        except Exception:  # noqa: BLE001  no vendor table: no guess
            return {}
        found = {}
        for item, cost, faction in rows:
            item, cost, faction = _int(item), _int(cost), _int(faction)
            honor, arena = (self.dbc.get("ItemExtendedCost", cost, field) for field in (1, 2)) if cost else (0, 0)
            if faction in BATTLEGROUND_FACTIONS or honor:
                found[item] = "honor"
            elif arena:
                found.setdefault(item, "conquest")
        return found

    def _has(self, table):
        """Whether characters.<table> exists, asked of information_schema at most every 10 minutes."""
        now = time.time()
        at, found = self.tables.get(table, (0.0, False))
        if now - at > 600:
            try:
                rows = self.rows("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = %s "
                                 "AND table_name = %s", (self.chars, table))
                found = bool(rows and _int(rows[0][0]))
            except Exception:  # noqa: BLE001
                found = False
            self.tables[table] = (now, found)
        return found

    def _origins(self, guid):
        """{slot: (source, detail)} from characters.coa_item_origin (CoA Bots 3.3: item = item_instance.guid,
        source = loot|dungeon|raid|quest|vendor|auction|start|dungeonsim (3.3.1: loot = the open world; also craft|selfcraft|
        mail|trade|guildbank|invasion), detail = the creature, vendor or map), {} without it."""
        if not self._has("coa_item_origin"):
            return {}
        try:
            rows = self.rows("SELECT ci.slot, o.source, o.detail FROM {c}.character_inventory ci "
                             "JOIN {c}.coa_item_origin o ON o.item = ci.item "
                             "WHERE ci.guid = %s AND ci.bag = 0 AND ci.slot < 19".format(c=self.chars), (guid,))
        except Exception:  # noqa: BLE001  a table of another shape: the sheet shows what it knew before
            return {}
        return {_int(r[0]): (_null(r[1]) or "", _int(r[2])) for r in rows}

    def _events(self, guid, keep=10):
        """The character's last `keep` equipment events, newest first, or None on a server that keeps none.
        CoA Bots 3.3.1: characters.coa_item_event, one row per piece put on or enchantment changed (kind equip|enchant;
        an equip's source as coa_item_origin's, craft and selfcraft included; an enchant's detail = the enchantment;
        kind regear, source autogear: one auto-gear pass of a bot, detail = how many pieces it changed). CoA Bots 3.3 has only
        coa_item_origin: when each piece still owned was first put on ("from": "origin"), a shorter story."""
        if self._has("coa_item_event"):
            # D:/CoA-Commun/tmp/coa_item_event-schema.md (Monde, 25/11): newest by id; an equip with source '' takes the
            # piece's coa_item_origin source.
            origin = self._has("coa_item_origin")
            sql, kind = ("SELECT e.at, e.kind, e.entry, " + ("IF(e.source = '', IFNULL(o.source, ''), e.source)" if origin else "e.source")
                         + ", e.detail, COALESCE(NULLIF(l.Name, ''), it.name, ''), IFNULL(it.Quality, 0) "  #By leewheel 20261202 事件里的装备名也用中文
                         "FROM {c}.coa_item_event e LEFT JOIN {w}.item_template it ON it.entry = e.entry "
                         "LEFT JOIN {w}.item_template_locale l ON l.ID = e.entry AND l.locale = 'zhCN' "
                         + ("LEFT JOIN {c}.coa_item_origin o ON o.item = e.item " if origin else "")
                         + "WHERE e.owner = %s ORDER BY e.id DESC LIMIT %s"), "event"
        elif self._has("coa_item_origin"):
            sql, kind = ("SELECT o.at, 'equip', o.entry, o.source, o.detail, "
                         "COALESCE(NULLIF(l.Name, ''), it.name, ''), IFNULL(it.Quality, 0) "  #By leewheel 20261202 同上
                         "FROM {c}.coa_item_origin o LEFT JOIN {w}.item_template it ON it.entry = o.entry "
                         "LEFT JOIN {w}.item_template_locale l ON l.ID = o.entry AND l.locale = 'zhCN' "
                         "WHERE o.owner = %s ORDER BY o.at DESC LIMIT %s"), "origin"
        else:
            return None
        try:
            rows = self.rows(sql.format(c=self.chars, w=self.world), (guid, keep))
        except Exception:  # noqa: BLE001  a table of another shape: no block rather than a broken sheet
            return None
        out = []
        for at, what, entry, source, detail, name, quality in rows:
            event = {"at": _int(at), "kind": _null(what) or "", "entry": _int(entry), "name": _null(name) or "物品 %d" % _int(entry),
                     "quality": _int(quality), "source": _null(source) or ""}
            if event["kind"] == "regear":          # one auto-gear pass of a bot: item 0, entry 0, detail = pieces changed
                event.update(name="", count=_int(detail))
            elif event["kind"] == "enchant" and _int(detail):
                event["enchantId"] = _int(detail)
                #By leewheel 20261202 附魔中文优先
                event["enchant"] = (self.dbc.text("SpellItemEnchantment", _int(detail), 18)
                                    or self.dbc.text("SpellItemEnchantment", _int(detail), 14)
                                    or "附魔 #%d" % _int(detail))
                #End By leewheel
            elif event["source"] == "gift" and _int(detail):
                event["giverGuid"] = _int(detail)
            out.append(event)
        return {"from": kind, "rows": out}

    def _enchanted_by(self, guid, gear, events, orders_there):
        """Enchanted by <name>: a piece's enchantment, and an "enchant" line of the latest changes, put on by an enchanter
        bot's order (CoA Economy's coa_enchant_order: the customer, the item's entry, the enchantment). The ids used to
        match are dropped either way."""
        orders = []
        if orders_there:
            try:
                orders = [(_int(e), _int(n), _int(a), _null(name)) for e, n, a, name in self.rows(
                    "SELECT o.entry, o.enchant, o.at, c.name FROM {c}.coa_enchant_order o "
                    "LEFT JOIN {c}.characters c ON c.guid = o.enchanter "
                    "WHERE o.customer = %s ORDER BY o.at DESC LIMIT 60".format(c=self.chars), (guid,))]
            except Exception:  # noqa: BLE001  another shape: no name, the enchantment alone
                orders = []
        for piece in gear:
            wanted = (piece.get("entry"), piece.pop("enchantId", 0))
            name = next((n for e, x, _, n in orders if (e, x) == wanted and n), None) if wanted[1] else None
            if name:
                piece["enchantedBy"] = name
        for event in events:
            wanted = (event.get("entry"), event.pop("enchantId", 0))
            if event.get("source") == "artisan" and wanted[1]:
                name = next((n for e, x, a, n in orders if (e, x) == wanted and abs(a - event["at"]) <= 300 and n), None)
                if name:
                    event["enchantedBy"] = name

    def _name_givers(self, things):
        """A gift (CoA SquidBot's CoaAltGive: a piece given by another character of the same player, detail = the giver's
        guid): its giver's name as "giver", none when the character is gone (the page then reads a gift alone)."""
        wanted = {t.get("giverGuid") or t.get("originDetail") for t in things if (t.get("origin") or t.get("source")) == "gift"} - {None, 0}
        if not wanted:
            return
        try:
            names = {_int(g): _null(n) for g, n in self.rows("SELECT guid, name FROM {c}.characters WHERE guid IN ({ids})".format(
                c=self.chars, ids=",".join(str(_int(g)) for g in sorted(wanted))))}
        except Exception:  # noqa: BLE001  a name is a comfort: the gift alone
            return
        for t in things:
            name = names.get(t.pop("giverGuid", None) or (t.get("originDetail") if t.get("origin") == "gift" else None))
            if name:
                t["giver"] = name

    def status(self):
        """What the page can show besides the database: names from the DBC files, where icons come from."""
        return {"names": self.dbc.has("SkillLine") and self.dbc.has("Achievement"),
                "icons": self._icon_sources()}

    def _icon_sources(self):
        return {"local": self.icons.local, "web": self.icons.web}

    def _icon_names(self, display_ids):
        """{display id: icon name}: world.itemdisplayinfo_dbc first (CoA's custom looks are there), then
        ItemDisplayInfo.dbc for the rest. A server without the table just uses the file."""
        names = {}
        ids = sorted({i for i in display_ids if i > 0})
        if ids:
            try:
                for display, icon in self.query("SELECT ID, InventoryIcon_1 FROM {w}.itemdisplayinfo_dbc WHERE ID IN ({ids})"
                                                .format(w=self.world, ids=", ".join(str(int(i)) for i in ids))):
                    icon = (_null(icon) or "").strip().lower()
                    if icon:
                        names[_int(display)] = icon
            except Exception:  # noqa: BLE001  no such table on this server
                pass
        self.icons.remember(names.values())
        for display in ids:
            if display not in names:
                icon = self.icons.name_for(display)
                if icon:
                    names[display] = icon
        return names

    def _joins(self):
        return ("FROM {c}.characters c JOIN {a}.account a ON a.id = c.account "
                "LEFT JOIN {c}.character_settings s ON s.guid = c.guid AND s.source = 'core.ascension_active_spec' "
                "LEFT JOIN {c}.guild_member gm ON gm.guid = c.guid "
                "LEFT JOIN {c}.guild g ON g.guildid = gm.guildid ").format(c=self.chars, a=self.auth)

    def _character(self, row):
        classes, specs, zones = self.names()
        name, race, cls, _gender, level, zone, spec, guild, online, played, is_bot = row[:11]
        race, cls, spec, is_bot = _int(race), _int(cls), _int(spec), _int(is_bot) == 1
        out = {"name": name, "race": RACES.get(race, "种族 %s" % race), "class": classes.get(cls, str(cls)),
               "spec": specs.get("%d:%d" % (cls, spec), "") if spec else "", "level": _int(level),
               "faction": "alliance" if race in ALLIANCE else "horde", "guild": _null(guild) or "",
               "online": _int(online) == 1, "hours": round(_int(played) / 3600.0, 1), "bot": is_bot}
        if is_bot:
            out["zone"] = (zones or {}).get(_int(zone), "")
        return out

    def search(self, text):
        """Characters whose name starts with `text`, the exact name first."""
        text = game_case(text)
        if not NAME_RE.match(text):
            raise BadRequest("Type at least two letters of a character name.")
        rows = self.rows("SELECT " + CHARACTER_COLUMNS + "%s " + self._joins()
                         + "WHERE c.name LIKE %s ORDER BY c.name = %s DESC, c.level DESC LIMIT 25",
                         (self.bot_accounts, text + "%", text))
        return {"characters": [self._character(row) for row in rows]}

    def tops(self, now=None):
        """The armory's front page: the 10 best by average item level and by achievement points, for all, players and
        bots. Read again at most every TOP_EVERY seconds: the visits never start these questions themselves."""
        now = now or time.time()
        with self.top_lock:
            if self.top and now - self.top["at"] < TOP_EVERY:
                return self.top
            bots = {_int(g): _int(b) == 1 for g, b in self.rows(
                "SELECT c.guid, a.username LIKE %s FROM {c}.characters c JOIN {a}.account a ON a.id = c.account"
                .format(c=self.chars, a=self.auth), (self.bot_accounts,))}
            # The same average as a sheet's (what is worn, the shirt and the tabard aside), with most of a set worn.
            levels = [(_int(g), _int(v)) for g, v in self.rows(
                "SELECT ci.guid, ROUND(AVG(it.ItemLevel)) FROM {c}.character_inventory ci "
                "JOIN {c}.item_instance ii ON ii.guid = ci.item JOIN {w}.item_template it ON it.entry = ii.itemEntry "
                "WHERE ci.bag = 0 AND ci.slot < 19 AND ci.slot NOT IN (3, 18) AND it.ItemLevel > 0 "
                "GROUP BY ci.guid HAVING COUNT(*) >= %s".format(c=self.chars, w=self.world), (TOP_WORN,))]
            fighters = self._fighters()
            points = self.dbc.has("Achievement")
            earned = {}
            # Added up by the database: a line per character, not one per achievement (hundreds of thousands).
            worth, table = {}, "{c}.character_achievement".format(c=self.chars)
            for (a,) in self.rows("SELECT DISTINCT achievement FROM " + table) if points else ():
                worth.setdefault(self.dbc.get("Achievement", _int(a), 39), []).append(_int(a))
            value = "CASE %s ELSE 0 END" % " ".join("WHEN achievement IN (%s) THEN %d" % (",".join(map(str, ids)), p)
                                                    for p, ids in sorted(worth.items()) if p) if any(worth) else "0" if points else "1"
            for g, total in self.rows("SELECT guid, SUM(" + value + ") FROM " + table + " GROUP BY guid"):
                earned[_int(g)] = _int(total)
            ranked = {"itemLevel": sorted(levels, key=lambda p: -p[1]), "achievements": sorted(earned.items(), key=lambda p: -p[1])}
            wanted = {}
            for key, rows in ranked.items():
                wanted[key] = {kind: [p for p in rows if p[1] > 0 and (kind == "all" or bots.get(p[0]) == (kind == "bots"))][:TOP_SIZE]
                               for kind in ("all", "players", "bots")}
            stars = {key: {kind: [f for f in rows if kind == "all" or bots.get(f["guid"]) == (kind == "bots")][:TOP_SIZE] for kind in ("all", "players", "bots")}
                     for key, rows in fighters.items()}
            guids = sorted({f["guid"] for lists in stars.values() for rows in lists.values() for f in rows} | {g for lists in wanted.values() for rows in lists.values() for g, _ in rows})
            people = {}
            if guids:
                for row in self.rows("SELECT c.guid, " + CHARACTER_COLUMNS + "%s " + self._joins()
                                     + "WHERE c.guid IN (" + ", ".join("%d" % g for g in guids) + ")", (self.bot_accounts,)):
                    people[_int(row[0])] = self._character(row[1:])
            marks = self._marks(sorted({f["guid"] for lists in stars.values() for rows in lists.values() for f in rows}))
            self.top = {"at": round(now), "every": TOP_EVERY, "unit": "points" if points else "count",
                        "pvp": {key: {kind: [dict(people[f["guid"]], **{k: v for k, v in f.items() if k != "guid"}, **marks.get(f["guid"], {}))
                                             for f in rows if f["guid"] in people] for kind, rows in lists.items()} for key, lists in stars.items()},
                        **{key: {kind: [dict(people[g], value=v) for g, v in rows if g in people] for kind, rows in lists.items()}
                           for key, lists in wanted.items()}}
            return self.top

    def _fighters(self):
        """{"bg": rows, "1v1"/"2v2"/"3v3": rows}, best first: who won the most battlegrounds the base keeps, and the rated arena
        players by their own rating (a team that played). An unreadable table leaves its list out."""
        out = {}
        try:
            out["bg"] = [{"guid": _int(g), "value": _int(w), "games": _int(n), "kills": _int(k)} for g, n, w, k in self.rows(
                "SELECT character_guid, COUNT(*), SUM(winner + 0), SUM(score_killing_blows) FROM {c}.pvpstats_players "
                "GROUP BY 1 HAVING SUM(winner + 0) > 0 ORDER BY 3 DESC, 4 DESC, 1".format(c=self.chars))]
        except Exception:  # noqa: BLE001
            pass
        try:
            for g, kind, rating, games, wins in self.rows(
                    "SELECT m.guid, t.type, m.personalRating, m.seasonGames, m.seasonWins FROM {c}.arena_team_member m JOIN {c}.arena_team t "
                    "ON t.arenaTeamId = m.arenaTeamId WHERE m.seasonGames > 0 ORDER BY 3 DESC, 5 DESC, 1".format(c=self.chars)):
                bracket = ARENA_BRACKETS.get(_int(kind))
                if bracket:
                    out.setdefault(bracket, []).append({"guid": _int(g), "value": _int(rating), "games": _int(games), "wins": _int(wins)})
        except Exception:  # noqa: BLE001
            pass
        return out

    def _marks(self, guids):
        """{guid: {"title", "honorPieces", "conquestPieces"}}: the title worn and how many worn pieces PvP vendors sell."""
        out = {}
        if not guids:
            return out
        ids = ", ".join("%d" % g for g in guids)
        try:
            for g, name, bit in self.rows("SELECT guid, name, chosenTitle FROM {c}.characters WHERE guid IN ({ids})".format(c=self.chars, ids=ids)):
                text = self._title(_int(bit))
                out[_int(g)] = {"title": text.replace("%s", name).strip()} if text else {}
            worn = [(_int(g), _int(e)) for g, e in self.rows(
                "SELECT ci.guid, ii.itemEntry FROM {c}.character_inventory ci JOIN {c}.item_instance ii ON ii.guid = ci.item "
                "WHERE ci.bag = 0 AND ci.slot < 19 AND ci.guid IN ({ids})".format(c=self.chars, ids=ids))]
            sold = self._pvp_sold({e for _, e in worn})
            for g, e in worn:
                row = out.setdefault(g, {})
                for kind in ("honor", "conquest"):
                    row[kind + "Pieces"] = row.get(kind + "Pieces", 0) + (sold.get(e) == kind)
        except Exception:  # noqa: BLE001  the ranking stands without them
            pass
        return out

    def _title(self, bit):
        """The title whose number is characters.chosenTitle, "Gladiator %s" (CharTitles.dbc: field 2 its name, the last its number)."""
        if not bit:
            return ""
        if self.titles is None:
            table = self.dbc["CharTitles"]
            self.titles = {row[-1]: table.text(key, 2) for key, row in table.rows.items()} if table else {}
        return self.titles.get(bit, "")

    def sheet(self, name):
        name = game_case(name)
        if not NAME_RE.match(name):
            raise BadRequest("A character name is letters, with one space at most.")
        found = self.rows("SELECT c.guid, c.money, " + CHARACTER_COLUMNS + "%s " + self._joins() + "WHERE c.name = %s",
                          (self.bot_accounts, name))
        if not found:
            raise NotFound("No character by that name.")
        guid = _int(found[0][0])
        sheet = self._character(found[0][2:])
        # The title worn and the rating of each arena team that played this season (nothing without either).
        try:
            sheet["title"] = self._title(_int(self.rows("SELECT chosenTitle FROM {c}.characters WHERE guid = %s".format(c=self.chars), (guid,))[0][0]))
            ratings = self.rows("SELECT t.type, m.personalRating, m.seasonWins, m.seasonGames FROM {c}.arena_team_member m JOIN {c}.arena_team t "
                                "ON t.arenaTeamId = m.arenaTeamId WHERE m.guid = %s AND m.seasonGames > 0".format(c=self.chars), (guid,))
            sheet["arena"] = {ARENA_BRACKETS[_int(k)]: {"rating": _int(r), "wins": _int(w), "games": _int(n)} for k, r, w, n in ratings if _int(k) in ARENA_BRACKETS}
        except Exception:  # noqa: BLE001  a sheet without them
            pass
        # Gold: as of the character's last save (a few minutes behind for one online), and one value a day since the
        # dashboard has been surveying (the Gear survey, 90 days).
        sheet["money"] = _int(found[0][1])
        try:
            sheet["moneyDays"] = self.gold(guid) if self.gold else []
        except Exception:  # noqa: BLE001
            sheet["moneyDays"] = []
        dbc = self.dbc
        inventory = self.rows(
            "SELECT ci.slot, ii.itemEntry, ii.enchantments, ii.randomPropertyId, " + ITEM_COLUMNS + ", "
            "ii.creatorGuid, IFNULL(maker.name, '') "
            "FROM {c}.character_inventory ci JOIN {c}.item_instance ii ON ii.guid = ci.item "
            "LEFT JOIN {w}.item_template it ON it.entry = ii.itemEntry "
            "LEFT JOIN {w}.item_template_locale l ON l.ID = ii.itemEntry AND l.locale = 'zhCN' "  #By leewheel 20261202 装备中文名
            "LEFT JOIN {c}.characters maker ON maker.guid = ii.creatorGuid AND ii.creatorGuid <> 0 "
            "WHERE ci.guid = %s AND ci.bag = 0 AND ci.slot < 19 ORDER BY ci.slot"
            .format(c=self.chars, w=self.world), (guid,))
        icon_names = self._icon_names(_int(row[4 + 29]) for row in inventory)
        origins = self._origins(guid)

        # ---- gear
        gear, levels, totals, armour = [], [], {}, 0
        for row in inventory:
            slot, entry, enchantments, random_id = _int(row[0]), _int(row[1]), row[2], _int(row[3])
            item = row[4:]
            #By leewheel 20261202 优先用 item_template_locale 的 zhCN 名，没有中文才回退 item_template.name
            item_name = _null(item[30]) or _null(item[0])
            #End By leewheel
            quality, item_level, required, item_armour = (_int(v) for v in (item[1], item[2], item[3], item[5]))
            dmg_min, dmg_max, delay = _int(item[6]), _int(item[7]), _int(item[8])
            stats = []
            for i in range(10):
                kind, value = _int(item[9 + 2 * i]), _int(item[10 + 2 * i])
                if value:
                    stats.append({"name": STAT_NAMES.get(kind, "属性 %d" % kind), "value": value})
                    totals[kind] = totals.get(kind, 0) + value
            armour += item_armour
            #By leewheel 20261202 随机后缀走中文对照表（DBC 里是 "of Stamina" 这种英文）
            suffix = (dbc.text("ItemRandomProperties", random_id, 7) if random_id > 0
                      else dbc.text("ItemRandomSuffix", -random_id, 1) if random_id < 0 else "")
            if suffix:
                suffix = SUFFIX_ZH.get(suffix, suffix)
            #End By leewheel
            enchant_ids = _enchant_ids(enchantments)
            piece = {
                "slot": slot, "slotName": SLOTS[slot] if slot < len(SLOTS) else str(slot), "entry": entry,
                "name": (item_name or "物品 %d" % entry) + (" " + suffix if suffix else ""),
                "quality": quality, "itemLevel": item_level, "requiredLevel": required,
                "armor": item_armour, "stats": stats,
                #By leewheel 20261202 附魔/宝石先读 DBC 的 zhCN 槽（field 18），没有再回退英文 field 14
                "enchant": (dbc.text("SpellItemEnchantment", enchant_ids[0], 18)
                            or dbc.text("SpellItemEnchantment", enchant_ids[0], 14)
                            or "附魔 #%d" % enchant_ids[0]) if enchant_ids[0] else "",
                "enchantId": enchant_ids[0],       # matched with an enchanter's order (_enchanted_by), then dropped
                "gems": [(dbc.text("SpellItemEnchantment", g, 18)
                          or dbc.text("SpellItemEnchantment", g, 14) or "宝石") for g in enchant_ids[2:5] if g],
                #End By leewheel
                # The icon's file name for the item's look; the page asks icons/<name>.png, then the web.
                "icon": icon_names.get(_int(item[29]), ""),
            }
            # Where the piece came from. Only a crafted one says it today: its creator (CoA Bots' artisans sign what
            # they make). Loot, quests, the auction house, a trade or equipment given at creation: not kept anywhere yet.
            creator = _int(row[-2])
            piece["origin"] = "self" if creator and creator == guid else "crafted" if creator else "unknown"
            if creator and creator != guid:
                piece["crafter"] = _null(row[-1]) or None
            if piece["origin"] == "unknown" and slot in origins and origins[slot][0]:
                piece["origin"], detail = origins[slot]
                if detail:
                    piece["originDetail"] = detail
            if dmg_max:
                piece["damage"] = [dmg_min, dmg_max]
                piece["speed"] = round(delay / 1000.0, 2)
            gear.append(piece)
            if slot not in NOT_IN_AVERAGE and item_level:
                levels.append(item_level)
        sheet["gear"] = gear
        sheet["itemLevel"] = round(sum(levels) / len(levels)) if levels else 0

        # ---- stats: saved by the server if it is told to, otherwise added up from the gear
        saved = self.rows("SELECT maxhealth, strength, agility, stamina, intellect, spirit, armor, attackPower, "
                          "spellPower, critPct, dodgePct, parryPct, blockPct, resilience "
                          "FROM {c}.character_stats WHERE guid = %s".format(c=self.chars), (guid,))
        if saved:
            #By leewheel 20261202 服务器存档属性名汉化（前端直接显示这些字符串）
            keys = ("生命值", "力量", "敏捷", "耐力", "智力", "精神", "护甲", "攻击强度",
                    "法术强度", "暴击 %", "躲闪 %", "招架 %", "格挡 %", "韧性")
            #End By leewheel
            values = []
            for key, value in zip(keys, saved[0]):
                number = float(_null(value) or 0)
                if number:
                    values.append({"name": key, "value": round(number, 2) if "%" in key else int(number)})
            sheet["stats"] = {"source": "saved", "values": values}
        else:
            order = list(PRIMARY) + sorted(k for k in totals if k not in PRIMARY)
            values = [{"name": "护甲", "value": armour}] if armour else []  #By leewheel 20261202 面板属性中文
            values += [{"name": STAT_NAMES.get(k, "属性 %d" % k), "value": totals[k]} for k in order if totals.get(k)]
            sheet["stats"] = {"source": "gear", "values": values}

        # ---- professions and secondary skills
        skills, with_skill_names = [], dbc.has("SkillLine")
        for skill, value, maximum in self.rows("SELECT skill, value, max FROM {c}.character_skills WHERE guid = %s"
                                               .format(c=self.chars), (guid,)):
            skill = _int(skill)
            if with_skill_names:
                category, skill_name = dbc.get("SkillLine", skill, 1), dbc.text("SkillLine", skill, 3)
                if category not in (9, 11) or "Racial" in skill_name:
                    continue
                #By leewheel 20261202 SkillLine.dbc 的英文名翻成中文
                skill_name = SKILL_ZH.get(skill_name, skill_name)
                #End By leewheel
                profession = category == 11
            elif skill in SKILLS:
                skill_name, profession = SKILLS[skill]
            else:
                continue
            skills.append({"name": skill_name or "技能 %d" % skill, "value": _int(value), "max": _int(maximum),
                           "profession": profession})
        skills.sort(key=lambda s: (not s["profession"], s["name"]))
        sheet["skills"] = skills

        # ---- achievements
        earned = self.rows("SELECT achievement, date FROM {c}.character_achievement WHERE guid = %s "
                           "ORDER BY date DESC".format(c=self.chars), (guid,))
        with_achievements = dbc.has("Achievement")
        sheet["achievements"] = {
            "count": len(earned),
            # Points live in Achievement.dbc only: without it they are unknown, not zero.
            "points": sum(dbc.get("Achievement", _int(a), 39) for a, _ in earned) if with_achievements else None,
            #By leewheel 20261206 保留本地中文成就名对照，采用上游 5 条上限
            "latest": [{"id": _int(a),
                        "name": ACHIEVEMENT_ZH.get(str(_int(a)))
                                or dbc.text("Achievement", _int(a), 4) or "成就 #%d" % _int(a),
                        "at": _int(d)} for a, d in earned[:5]],
            #End By leewheel
        }
        events = self._events(guid)
        if events is not None:
            sheet["events"] = events
        self._pvp_origins(gear, (events or {}).get("rows", []))
        self._name_givers(gear + (events or {}).get("rows", []))
        # An enchanter (CoA Bots 3.3.1): its skill, the formulas no trainer teaches that it knows, the last orders it served.
        orders_there = self._has(enchanters.ORDER_TABLE)
        enchanting = enchanters.sheet_part(self.query, {"characters": self.chars, "world": self.world}, guid, self.formulas,
                                           orders_there, self.dbc)
        if enchanting:
            sheet["enchanting"] = enchanting
        self._enchanted_by(guid, gear, (events or {}).get("rows", []), orders_there)
        sheet["names"] = with_skill_names and with_achievements
        sheet["icons"] = self._icon_sources()
        return sheet
