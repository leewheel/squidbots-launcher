"""Game master tools for whoever runs the server from this PC: the dashboard's own page (127.0.0.1), never the
public copy nor the local network page.

Every action is one command of the realm's remote console (webapp/ra.py), the same command a GM would type in the
game, under the repack's console account. Nothing here writes the database: the server does, the way it always does.
Names, numbers and texts are checked before they reach the console (a line break there would be a second command),
and every action is written to data/gm-actions.jsonl with its answer.
"""
import json
import os
import re
import threading
import time

from . import ra

ACCOUNT = re.compile(r"^[A-Za-z0-9_]{1,32}$")
DURATION = re.compile(r"^(?:-1|\d{1,4}[smhdw]?(?:\d{1,4}[smhdw])*)$")
UNSTUCK = ("inn", "graveyard", "startzone")
PLACE = re.compile(r"^[A-Za-z0-9_'-]{1,64}$")     # a game_tele name: one word for the console
MAIL_ITEMS = 12                                   # the attachments of one mail, as the game allows


class GmError(Exception):
    pass


def _text(value, limit, what):
    text = ra.clean(value)
    if not text:
        raise GmError("Write the %s." % what)
    if len(text) > limit:
        raise GmError("The %s is %d characters at most." % (what, limit))
    return text


def _quoted(value, limit, what):
    # Quoted for the console's own parser: an inner double quote would end the text early.
    return '"%s"' % _text(value, limit, what).replace('"', "'")


def _guid(value):
    """The character by its number: CoA names may hold a space ("Roah Test"), which the console would split, and
    every command that takes a character also takes its number."""
    try:
        guid = int(str(value).strip())
    except (TypeError, ValueError):
        raise GmError("Pick a character in the list.")
    if not 0 < guid < 2 ** 32:
        raise GmError("Pick a character in the list.")
    return str(guid)


def _account(body):
    account = str(body.get("account") or "").strip().upper()
    if not ACCOUNT.match(account):
        raise GmError("An account name is letters, digits and _ only.")
    return account


def _int(value, low, high, what):
    try:
        number = int(str(value).strip())
    except (TypeError, ValueError):
        raise GmError("The %s is a whole number." % what)
    if not low <= number <= high:
        raise GmError("The %s is between %d and %d." % (what, low, high))
    return number


def _ticket(body):
    return _int(body.get("ticket"), 1, 2 ** 32 - 1, "ticket number")


def _attachments(body):
    """[(item, count)] of one mail: 1 to 12 (the game's own limit), from "items" ([{"item", "count"}]) or, as before,
    one "item" and its "count". The same item twice is one attachment of both counts (200 at most)."""
    entries = body.get("items")
    if entries is None:
        entries = [{"item": body.get("item"), "count": body.get("count")}]
    if not isinstance(entries, list) or not 1 <= len(entries) <= MAIL_ITEMS:
        raise GmError("A mail holds 1 to %d items." % MAIL_ITEMS)
    found = {}
    for entry in entries:
        if not isinstance(entry, dict):
            raise GmError("Each item is a number and a count.")
        item = _int(entry.get("item"), 1, 9999999, "item number")
        found[item] = min(200, found.get(item, 0) + _int(entry.get("count") or 1, 1, 200, "count"))
    return list(found.items())


def _place(value):
    """A place of the world's game_tele (the console's .tele list), one word: the console splits on spaces."""
    place = str(value or "").strip()
    if not PLACE.match(place):
        raise GmError("Pick a place in the list.")
    return place


# What the console gets, `body` being the request.
def _command(action, body):
    target = lambda: _guid(body.get("guid"))  # noqa: E731
    if action == "announce":
        return ".announce " + _text(body.get("text"), 200, "message")
    if action == "notify":
        return ".notify " + _text(body.get("text"), 200, "message")
    if action == "saveall":
        return ".saveall"
    if action == "kick":
        reason = ra.clean(body.get("reason"))[:100]
        return ".kick %s%s" % (target(), " " + reason if reason else "")
    if action == "revive":
        return ".revive " + target()
    if action == "unstuck":
        where = str(body.get("where") or "inn")
        if where not in UNSTUCK:
            raise GmError("Unstuck to the inn, the graveyard or the start zone.")
        return ".unstuck %s %s" % (target(), where)
    if action == "mute":
        return ".mute %s %d %s" % (target(), _int(body.get("minutes"), 1, 10080, "duration in minutes"),
                                   _text(body.get("reason"), 100, "reason"))
    if action == "unmute":
        return ".unmute " + target()
    if action == "level":
        return ".character level %s %d" % (target(), _int(body.get("level"), 1, 80, "level"))
    if action == "money":
        copper = _int(body.get("gold"), 1, 100000, "amount of gold") * 10000
        return ".send money %s %s %s %d" % (target(), _quoted(body.get("subject") or "Gift", 60, "subject"),
                                            _quoted(body.get("text") or "From the game masters.", 200, "text"), copper)
    if action == "items":
        return ".send items %s %s %s %s" % (target(), _quoted(body.get("subject") or "Gift", 60, "subject"),
                                            _quoted(body.get("text") or "From the game masters.", 200, "text"),
                                            " ".join("%d:%d" % pair for pair in _attachments(body)))
    if action == "teleport":
        return ".tele name %s %s" % (target(), _place(body.get("place")))
    if action == "ban":
        duration = str(body.get("duration") or "").strip().lower()
        if not DURATION.match(duration) or duration in ("0",):
            raise GmError("A duration like 30m, 12h, 7d, 2w, or -1 for ever.")
        return ".ban account %s %s %s" % (_account(body), duration, _text(body.get("reason"), 100, "reason"))
    if action == "unban":
        return ".unban account " + _account(body)
    if action == "gmlevel":
        return ".account set gmlevel %s %d -1" % (_account(body), _int(body.get("level"), 0, 3, "GM level"))
    if action == "ahbot":
        what = str(body.get("what") or "")
        if what not in ("update", "reload", "empty"):
            raise GmError("The auction house bot can update, reload or empty.")
        return ".ahbot " + what
    if action == "ticketanswer":
        return "support reply %d %s" % (_ticket(body), _text(body.get("text"), 1000, "answer"))      # one line: the console's
    if action == "ticketnote":
        return "support note %d %s" % (_ticket(body), _text(body.get("text"), 255, "note"))
    if action == "ticketclose":
        return "support close %d" % _ticket(body)
    raise GmError("Unknown action.")


ACTIONS = ("announce", "notify", "saveall", "kick", "revive", "unstuck", "teleport", "mute", "unmute", "level", "money", "items",
           "ban", "unban", "gmlevel", "ahbot", "ticketanswer", "ticketnote", "ticketclose")
REFUSED = re.compile(r"(not found|no such|^no open|incorrect|wrong|syntax|unknown|does not exist|doesn't exist|can't|cannot)", re.I)


ACCOUNT_OF = re.compile(r"\baccount (?:set gmlevel |create )?(?!(?:create|set)\b)([A-Za-z0-9_]+)")


def hide_account(entry):
    """A journal line for a GM who does not see the players' account names (below level 3): the name out of the command
    and of the server's answer."""
    if entry.get("action") not in ("ban", "unban", "gmlevel", "newaccount"):
        return entry
    entry, names = dict(entry), set()
    for found in ACCOUNT_OF.finditer(str(entry.get("command") or "")):
        names.add(found.group(1))
    for key in ("command", "answer"):
        for name in names:
            entry[key] = re.sub(r"(?<![A-Za-z0-9_])%s(?![A-Za-z0-9_])" % re.escape(name), "***", str(entry.get(key) or ""), flags=re.I)
    return entry


# What the dashboard says of the console itself (ra.py), "did not answer in time" aside: it names files and programs of the
# server, and may hold the system's own words. Matched by its start, for the lines an older journal already holds.
CONSOLE_FAULT = re.compile(r"^(?:The world console (?!did not answer in time\.$)|This realm's console port )")
CONSOLE_PLAIN = "The world's console did not take it. Tell an administrator of the server."


def plain_answer(entry):
    """A result or a journal line for a GM who is not an administrator: what is wrong with the console is said without
    the server's files and settings."""
    if entry.get("ok") or not CONSOLE_FAULT.match(str(entry.get("answer") or "")):
        return entry
    return dict(entry, answer=CONSOLE_PLAIN)


class Gm:
    def __init__(self, root, query, journal):
        self.root, self.query, self.journal = root, query, journal
        self.kept_places = {}
        self.lock = threading.Lock()

    def overview(self, ctx, ra_port, running):
        """The realm's players (not bots, not the auction house bot), online first, with their account."""
        db = ctx.db
        rows = self.query(
            "SELECT c.guid, c.name, c.level, c.class, c.race, c.online, c.zone, a.username, "
            "IFNULL((SELECT MAX(gmlevel) FROM {a}.account_access x WHERE x.id = a.id AND x.RealmID IN (-1, {rid})), 0), "
            "EXISTS(SELECT 1 FROM {a}.account_banned b WHERE b.id = a.id AND b.active = 1), "
            "c.logout_time, IFNULL(a.mutetime, 0) "
            "FROM {c}.characters c JOIN {a}.account a ON a.id = c.account "
            "WHERE a.username NOT LIKE '{bots}' AND a.username NOT LIKE 'AHBOT%' "
            "ORDER BY c.online DESC, c.logout_time DESC LIMIT 200".format(c=db["characters"], a=db["auth"],
                                                                            bots=ctx.bot_like, rid=ctx.realm.id))
        now = time.time()
        players = [{"guid": int(guid), "name": n, "level": int(l), "cls": int(c), "race": int(r), "online": o == "1", "zone": int(z),
                    "account": acc, "gm": int(g), "banned": b == "1", "lastSeen": int(seen or 0),
                    "muted": int(mute or 0) > now}
                   for guid, n, l, c, r, o, z, acc, g, b, seen, mute in rows]
        return {"realm": ctx.realm.public(), "console": running, "raPort": ra_port, "players": players,
                "tickets": self.tickets(ctx), "journal": self.recent(ctx.realm.key)}

    def find_items(self, ctx, term):
        """Up to 30 items of the world whose name holds `term` (or whose number it is), best first, for a GM's mail.
        The term reaches the database as hexadecimal: nothing a GM writes can end the query."""
        term = str(term or "").strip()
        if not 2 <= len(term) <= 60 and not term.isdigit():
            raise GmError("Write 2 to 60 letters of the item's name, or its number.")
        like = term.replace("\\", "\\\\").replace("%", "\\%").replace("_", "\\_").encode("utf-8").hex()
        # One collation on both sides, whatever the table's and the connection's are.
        name = "CONVERT(name USING utf8mb4) COLLATE utf8mb4_unicode_ci"
        wanted = "CONVERT(X'%s' USING utf8mb4) COLLATE utf8mb4_unicode_ci" % like
        where = "entry = %d" % int(term) if term.isdigit() and len(term) <= 9 else \
            "%s LIKE CONCAT('%%', %s, '%%')" % (name, wanted)
        # The names that start with the term first, the old items the game no longer uses last.
        order = "%s LIKE CONCAT(%s, '%%') DESC, %s LIKE '%%deprecated%%', Quality DESC, ItemLevel DESC, entry" % (name, wanted, name)
        rows = self.query("SELECT entry, HEX(name), Quality, ItemLevel FROM {w}.item_template WHERE {where} "
                          "ORDER BY {order} LIMIT 30".format(w=ctx.db["world"], where=where, order=order))
        return [{"id": int(entry), "name": bytes.fromhex(name).decode("utf-8", "replace"), "quality": int(quality),
                 "level": int(level)} for entry, name, quality, level in rows]

    def places(self, ctx):
        """The names of the world's game_tele, the places .tele knows, read once an hour."""
        key = ctx.db["world"]
        kept = self.kept_places.get(key)
        if kept and kept[0] > time.time() - 3600:
            return kept[1]
        names = sorted({row[0] for row in self.query("SELECT name FROM %s.game_tele LIMIT 5000" % key) if PLACE.match(row[0])},
                       key=str.lower)
        self.kept_places[key] = (time.time(), names)
        return names

    def tickets(self, ctx):
        """The players' open tickets (the CoA client's help window), oldest first, with their messages. Texts come as
        hexadecimal: they may hold tabs and line breaks. No table: a core without that window has no ticket."""
        text = lambda value: bytes.fromhex(value).decode("utf-8", "replace").strip()  # noqa: E731
        db = ctx.db["characters"]
        if not self.query("SELECT 1 FROM information_schema.tables WHERE table_schema = '%s' AND table_name = 'ascension_player_ticket'" % db):
            return []
        rows = self.query(
            "SELECT t.id, HEX(t.creator), HEX(t.title), t.status, t.created, IFNULL(c.online, 0), IFNULL(c.zone, 0) "
            "FROM {c}.ascension_player_ticket t LEFT JOIN {c}.characters c ON c.guid = t.creator_guid "
            "WHERE t.status <> 2 ORDER BY t.status = 3, t.created LIMIT 50".format(c=db))
        if not rows:
            return []
        said = {}
        for ticket, gm, private, sender, message, at in self.query(
                "SELECT ticket, from_gm, gm_only, HEX(sender), HEX(message), created FROM %s.ascension_player_ticket_message "
                "WHERE ticket IN (%s) ORDER BY ticket, id" % (db, ",".join(str(int(r[0])) for r in rows))):
            said.setdefault(ticket, []).append({"gm": gm == "1", "note": private == "1", "who": text(sender), "text": text(message), "at": int(at)})
        return [{"id": int(i), "name": text(name), "title": text(title), "answered": status == "3", "at": int(at), "online": online == "1",
                 "zone": int(zone), "said": said.get(i, [])} for i, name, title, status, at, online, zone in rows]

    def run(self, ctx, ra_port, body, by=None):
        action = str(body.get("action") or "")
        command = _command(action, body)
        sent = False
        try:
            answer, ok = ra.command(self.root, ra_port, command, timeout=12), True
        except ra.RaError as error:
            answer, ok, sent = str(error), False, error.sent
        # A refused command answers with the core's own message; the console has no exit code to read. The ticket
        # commands may repeat the ticket, whose words are not the core's: only their first line counts.
        if ok and REFUSED.search((answer.strip().splitlines() or [""])[0] if action.startswith("ticket") else answer):
            ok = False
        # The core answers a command it could not run with its help text: kick, for one, needs the player online.
        if answer.startswith("Syntax:"):
            answer = "The server did not run it (is the player online?). " + answer.splitlines()[0]
        self.write(ctx.realm.key, action, command, ok, answer, by)
        result = {"ok": ok, "command": command, "answer": answer[:2000]}
        if action == "saveall" and sent:
            result["sent"] = True         # a large realm saves for longer than the wait above: this is no refusal
        return result

    def write(self, realm, action, command, ok, answer, by=None):
        entry = {"ts": round(time.time()), "realm": realm, "action": action, "command": command, "ok": ok, "answer": answer[:500]}
        if by:
            entry["by"] = by
        line = json.dumps(entry, ensure_ascii=False)
        with self.lock:
            os.makedirs(os.path.dirname(self.journal), exist_ok=True)
            with open(self.journal, "a", encoding="utf-8") as handle:
                handle.write(line + "\n")

    def recent(self, realm, limit=25):
        try:
            with open(self.journal, "rb") as handle:
                handle.seek(0, os.SEEK_END)
                handle.seek(max(0, handle.tell() - 256 * 1024))
                lines = handle.read().decode("utf-8", "replace").splitlines()
        except OSError:
            return []
        out = []
        for line in reversed(lines):
            try:
                entry = json.loads(line)
            except ValueError:
                continue
            if entry.get("realm") == realm:
                out.append(entry)
                if len(out) >= limit:
                    break
        return out
