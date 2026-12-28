"""Signing in to the dashboard from another machine with a game master's account (trial, off unless dashboard.json has
"access": {"port": ...}).

The password never reaches the dashboard: the page proves it knows it (SRP, the game's own salt and verifier from the
auth database), so it is neither sent, nor written, nor logged. A session is a random token in an HttpOnly cookie; only
its hash is kept, in memory. What a session may do is checked here, on the server, at every request.
"""
import hashlib
import hmac
import ipaddress
import re
import secrets
import threading
import time

N = 0x894B645E89E1535BBDAD5B8B290650530801B18EBFBF5E8FAB3C82872A3E9BB7
G, K = 7, 3
NAME = re.compile(r"^[A-Z0-9_]{1,32}$")
HEX64 = re.compile(r"^[0-9a-f]{64}$")
HEX40 = re.compile(r"^[0-9a-f]{40}$")

IDLE = 30 * 60              # a session ends after this long without an action
LONGEST = 12 * 3600         # and after this long in any case
TRIES, TRIES_FOR = 5, 15 * 60
NAME_TRIES = 20             # on one account from every address together: more, or anybody could lock a GM out with 5 tries
CHALLENGE_FOR = 60
MOST_CHALLENGES, MOST_SESSIONS = 200, 100
LEVEL_FOR = 10              # the account's level is read again this often: a demoted or banned GM is out at once

# What each action of webapp/gm.py asks for. An action missing here is refused: the GM level of an account, the auction
# house bot and whatever comes later stay on the server's own PC.
KINDS = {"announce": "moderate", "notify": "moderate", "kick": "moderate", "revive": "moderate", "unstuck": "moderate", "teleport": "moderate",
         "mute": "moderate", "unmute": "moderate", "saveall": "power", "ban": "bans", "unban": "bans", "level": "gifts",
         "money": "gifts", "items": "gifts", "ticketanswer": "tickets", "ticketnote": "tickets", "ticketclose": "tickets", "reportclose": "tickets", "reportopen": "tickets",
         "restart": "world", "stop": "world", "cancelstop": "world", "schedule": "world", "newaccount": "accounts"}
LEVELS = {"tickets": 1, "moderate": 2, "power": 3, "gifts": 3, "world": 3, "accounts": 2, "whispers": 1, "bans": 2}   # whispers in the live chat: the staff, to act on abuse (the user, 05/12)
LOWEST = 1                  # a moderator (1) signs in: the tickets and the reports from the game are theirs
CREATES = {2: 0, 3: 3}                  # the highest level of a new account, by the GM's own (an administrator may make one: a server without a desktop has no other way)
ON_A_PLAYER = ("kick", "revive", "unstuck", "teleport", "mute", "unmute", "level", "money", "items")
ON_AN_ACCOUNT = ("ban", "unban")
HARMLESS = ("revive", "unstuck")        # a GM may use these on the characters of an account of their own level too


class Refused(Exception):
    def __init__(self, text, status=403):
        super().__init__(text)
        self.status = status


def sha1(*parts):
    digest = hashlib.sha1()
    for part in parts:
        digest.update(part if isinstance(part, bytes) else part.encode("utf-8"))
    return digest


def number(value):
    return "%064x" % value


def verifier(name, password, salt):
    """The game's own: what the auth server keeps for this password."""
    inner = sha1(name, ":", password).digest()
    return pow(G, int.from_bytes(sha1(salt, inner).digest(), "little"), N)


def levels(settings):
    """The level each kind of action asks for: 2 or 3 (the tickets: 1 to 3; the whispers: 1 to 3, or 4 for nobody),
    whatever dashboard.json says."""
    out = dict(LEVELS)
    for kind in out:
        allowed = (1, 2, 3, 4) if kind == "whispers" else (1, 2, 3) if kind == "tickets" else (2, 3)
        if kind != "world" and settings.get(kind) in allowed:   # the world: administrators only
            out[kind] = settings[kind]
    return out


def at_home(address, headers):
    """A machine of the local network or of a VPN. Behind a proxy every visitor looks local: then nobody signs in."""
    if headers.get("X-Forwarded-For") or headers.get("Forwarded") or headers.get("X-Real-IP"):
        return False
    try:
        ip = ipaddress.ip_address(address.split("%")[0])
    except ValueError:
        return False
    return not (getattr(ip, "ipv4_mapped", None) or ip).is_global


class Access:
    def __init__(self, query, refused_names, settings=None, clock=time.time):
        """`query(sql)` gives rows of strings; `refused_names()` the console, service and bot accounts ("AHBOT%": every
        name that begins so), which never sign in here and are never banned from here."""
        self.query, self.refused_names, self.clock = query, refused_names, clock
        self.levels = levels(settings or {})
        self.lock = threading.Lock()
        self.challenges, self.sessions, self.failures = {}, {}, {}
        self.secret = secrets.token_bytes(32)

    # ---- the account
    def _account(self, auth, name):
        rows = self.query("SELECT id, HEX(salt), HEX(verifier) FROM %s.account WHERE username = '%s'" % (auth, name))
        if not rows or len(rows[0][1]) != 64 or len(rows[0][2]) != 64:
            return None
        return int(rows[0][0]), bytes.fromhex(rows[0][1]), int.from_bytes(bytes.fromhex(rows[0][2]), "little")

    def _level(self, auth, account, realm):
        rows = self.query(
            "SELECT IFNULL(MAX(x.gmlevel), 0), EXISTS(SELECT 1 FROM {a}.account_banned b WHERE b.id = {i} AND b.active = 1) "
            "FROM {a}.account_access x WHERE x.id = {i} AND x.RealmID IN (-1, {r})".format(a=auth, i=int(account), r=int(realm)))
        return 0 if not rows or rows[0][1] == "1" else min(3, int(rows[0][0]))

    # ---- failed tries, by address and by account
    def _blocked(self, keys, now):
        for key in list(self.failures):
            self.failures[key] = [t for t in self.failures[key] if now - t < TRIES_FOR]
            if not self.failures[key]:
                del self.failures[key]
        return any(len(self.failures.get(key, ())) >= (NAME_TRIES if key.startswith("name ") else TRIES) for key in keys)

    # ---- signing in
    def challenge(self, auth, name, address):
        name, now = str(name or "").strip().upper(), self.clock()
        if not NAME.match(name):
            raise Refused("An account name is letters, digits and _ only.", 400)
        keys = ("ip " + address, "name " + name)
        with self.lock:
            self.challenges = {k: c for k, c in self.challenges.items() if now - c["at"] < CHALLENGE_FOR}
            if self._blocked(keys, now):
                raise Refused("Too many failed tries. Wait 15 minutes.", 429)
            if len(self.challenges) >= MOST_CHALLENGES or sum(c["address"] == address for c in self.challenges.values()) >= 10:
                raise Refused("Too many sign-ins at once. Try again in a minute.", 429)
        found = self._account(auth, name)
        if found:
            account, salt, v = found
        else:                       # an unknown name answers like a known one, always with the same salt
            salt = hmac.new(self.secret, name.encode(), hashlib.sha256).digest()
            account, v = 0, pow(G, int.from_bytes(hmac.new(self.secret, salt, hashlib.sha256).digest(), "little"), N)
        b = int.from_bytes(secrets.token_bytes(32), "little")
        public, token = (K * v + pow(G, b, N)) % N, secrets.token_urlsafe(24)
        with self.lock:
            self.challenges[token] = {"at": now, "address": address, "name": name, "auth": auth, "account": account,
                                      "salt": salt, "v": v, "b": b, "B": public}
        return {"id": token, "salt": salt.hex(), "B": number(public)}

    def sign_in(self, token, public, proof, address, realm):
        """(session token, name, level) when the proof is right; a challenge serves once."""
        now = self.clock()
        with self.lock:
            c = self.challenges.pop(str(token or ""), None)
            if not c or now - c["at"] >= CHALLENGE_FOR or c["address"] != address:
                raise Refused("This sign-in took too long. Try again.", 400)
            keys = ("ip " + address, "name " + c["name"])
            if self._blocked(keys, now):
                raise Refused("Too many failed tries. Wait 15 minutes.", 429)
            # Counted before the check, so that tries sent at the same moment all count; a right one takes it back.
            for key in keys:
                self.failures.setdefault(key, []).append(now)
        public, proof = str(public or ""), str(proof or "")
        good = False
        if HEX64.match(public) and HEX40.match(proof) and int(public, 16) % N:
            u = int(sha1(public, number(c["B"])).hexdigest(), 16)
            shared = pow(int(public, 16) * pow(c["v"], u, N), c["b"], N)
            expected = sha1(c["name"], ":", public, ":", number(c["B"]), ":", number(shared)).hexdigest()
            good = hmac.compare_digest(expected, proof)
        if not good or not c["account"]:
            raise Refused("Wrong account name or password.", 401)
        if self.refused(c["name"]):
            raise Refused("The server's console account cannot sign in here.")
        if hmac.compare_digest(number(verifier(c["name"], c["name"], c["salt"])), number(c["v"])):
            raise Refused("This account's password is its own name. Change it in the game first.")
        level = self._level(c["auth"], c["account"], realm)
        with self.lock:
            for key in keys:
                if now in self.failures.get(key, ()):
                    self.failures[key].remove(now)
            if level < LOWEST:
                raise Refused("This account is not a game master's.")
            self._purge(now)
            if len(self.sessions) >= MOST_SESSIONS:
                raise Refused("Too many open sessions.", 429)
            session = secrets.token_urlsafe(32)
            self.sessions[self._key(session)] = {"name": c["name"], "account": c["account"], "auth": c["auth"], "since": now,
                                                 "used": now, "levels": {int(realm): (now, level)}}
        return session, c["name"], level

    # ---- sessions
    @staticmethod
    def _key(token):
        return hashlib.sha256(str(token or "").encode("utf-8")).hexdigest()

    def _purge(self, now):
        self.sessions = {k: s for k, s in self.sessions.items() if now - s["used"] < IDLE and now - s["since"] < LONGEST}

    def who(self, token, auth, realm, use=False):
        """(name, level, account id) of a session on this realm, or None. `use`: an action, which keeps it open."""
        if not token:
            return None
        now = self.clock()
        with self.lock:
            self._purge(now)
            session = self.sessions.get(self._key(token))
            if not session or session["auth"] != auth:
                return None
            at, level = session["levels"].get(int(realm), (0, 0))
        if now - at >= LEVEL_FOR:
            level = self._level(auth, session["account"], realm)
            session["levels"][int(realm)] = (now, level)
        if level < LOWEST:
            return None
        if use:
            session["used"] = now
        return session["name"], level, session["account"]

    def sign_out(self, token):
        with self.lock:
            self.sessions.pop(self._key(token), None)

    # ---- what a game master may do
    def refused(self, name):
        """A console, service or bot account: an exact name, or a "PREFIX%" pattern."""
        name = str(name or "").strip().upper()
        for kept in self.refused_names():
            kept = str(kept or "").strip().upper()
            if kept and (name.startswith(kept[:-1]) if kept.endswith("%") else name == kept):
                return True
        return False

    def may(self, level, action):
        return action in KINDS and level >= self.levels[KINDS[action]]

    def check(self, who, db, realm, body):
        """Refuse an action above the GM's level, or on an account of a higher level; of the same level, only help."""
        _name, level, account = who
        action = str(body.get("action") or "")
        if not self.may(level, action):
            raise Refused("Your GM level does not allow this.")
        if action == "newaccount":
            asked = body.get("level")
            if not isinstance(asked, int) or isinstance(asked, bool) or not 0 <= asked <= CREATES.get(level, 0):
                raise Refused("Your GM level does not allow creating an account of this level.")
        if action in ON_A_PLAYER:
            guid = str(body.get("guid") or "")
            if not re.match(r"^[0-9]{1,10}$", guid):
                raise Refused("Pick a character in the list.", 400)
            rows = self.query("SELECT account FROM %s.characters WHERE guid = %d" % (db["characters"], int(guid)))
        elif action in ON_AN_ACCOUNT:
            if not body.get("account") and re.match(r"^[0-9]{1,10}$", str(body.get("guid") or "")):
                # A game master (2) does not see the players' account names: the ban names the character, the
                # account comes from it here.
                found = self.query("SELECT a.username FROM {a}.account a JOIN {c}.characters c ON c.account = a.id WHERE c.guid = {g}".format(
                    a=db["auth"], c=db["characters"], g=int(body["guid"])))
                if not found:
                    raise Refused("Unknown player.", 404)
                body["account"] = found[0][0]
            name = str(body.get("account") or "").strip().upper()
            if not NAME.match(name):
                raise Refused("An account name is letters, digits and _ only.", 400)
            if self.refused(name):
                raise Refused("The server's console, service and bot accounts cannot be changed here.")
            rows = self.query("SELECT id FROM %s.account WHERE username = '%s'" % (db["auth"], name))
        else:
            return
        if not rows:
            raise Refused("Unknown player.", 404)
        target = int(rows[0][0])
        # The level itself, banned or not: a banned administrator is still not a moderator's to unban.
        access = self.query("SELECT IFNULL(MAX(gmlevel), 0) FROM %s.account_access WHERE id = %d AND RealmID IN (-1, %d)"
                            % (db["auth"], target, int(realm)))
        theirs = int(access[0][0] if access else 0)
        if theirs > level or (action not in HARMLESS and (target == account or theirs == level)):
            raise Refused("You cannot do this to an account of your own level or higher.")


# ---- what a visitor's armory shows: chosen key by key, so that a new one stays private until it is listed
ANYONE = ("name", "race", "class", "spec", "level", "faction", "guild", "bot")
# Achievements: shown to visitors too (the user, 05/12: « oui vue des hauts fait pour les visiteurs je valide »).
SHEET = ANYONE + ("gear", "itemLevel", "stats", "names", "icons", "achievements", "title", "arena")
STAR = ("value", "games", "wins", "kills", "title", "honorPieces", "conquestPieces")     # the PvP tops
BOT_ONLY = ("online", "zone", "hours", "skills")
PIECE_DROP = ("giver", "crafter", "enchantedBy", "originDetail")     # these may name someone


def public_character(character, keys=ANYONE):
    out = {key: character[key] for key in keys + (BOT_ONLY if character.get("bot") else ()) if key in character}
    if "gear" in out:
        out["gear"] = [{k: v for k, v in piece.items() if k not in PIECE_DROP} for piece in out["gear"]]
    return out


def public_armory(payload, players=True):
    """/api/armory or /api/armory/character for a visitor; None when the character is not shown."""
    if "every" in payload and "unit" in payload:               # the front page's tops (a sheet has itemLevel and achievements too)
        keep = lambda rows: [dict(public_character(c), value=c["value"]) for c in rows if players or c.get("bot")]  # noqa: E731
        star = lambda c: dict(public_character(c), **{k: c[k] for k in STAR if k in c})     # noqa: E731
        pvp = {key: {kind: [star(c) for c in rows if players or c.get("bot")] if players or kind != "players" else [] for kind, rows in lists.items()}
               for key, lists in (payload.get("pvp") or {}).items()}
        return dict({key: {kind: keep(rows) if players or kind != "players" else [] for kind, rows in payload[key].items()}
                     for key in ("itemLevel", "achievements")}, pvp=pvp, at=payload["at"], every=payload["every"], unit=payload["unit"])
    if "characters" in payload:
        return {"characters": [public_character(c) for c in payload["characters"] if players or c.get("bot")]}
    if not players and not payload.get("bot"):
        return None
    return public_character(payload, SHEET)
