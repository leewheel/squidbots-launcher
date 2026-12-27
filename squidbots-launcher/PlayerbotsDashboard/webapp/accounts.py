"""A new game account, made from the GM page.

The password never reaches the dashboard: the page sends the salt and the verifier the game keeps for it. The server makes
the account itself (its console, with a password nobody knows), then the salt and the verifier replace that password's.
"""
import hmac
import re
import secrets
import threading
import time

from . import access, ra

NAME = re.compile(r"^[A-Z0-9]{3,16}$")                 # the repack's own rule, and 3 characters at least
MOST, MOST_FOR = 10, 3600                              # accounts an hour
LEVELS = ("Player", "Moderator", "Game master", "Administrator")
TAKEN = "That name cannot be used."


class Accounts:
    """`query(sql)` runs on the database; `taken()` gives the names kept for the server and the bots ("AHBOT%": every name that begins so)."""

    def __init__(self, query, taken, clock=time.time, patience=20):
        self.query, self.taken, self.clock, self.patience = query, taken, clock, patience
        self.lock, self.made = threading.Lock(), []

    def _ask(self, console, line, query):
        """Run `line`, then the rows of `query`. A busy world may answer late and still do it: its database says so."""
        late = ""
        try:
            answer = console(line)
        except ra.RaError as error:
            if "in time" not in str(error):              # nothing was sent: the world is not there
                raise
            answer = late = str(error)
        rows = self.query(query)
        for _ in range(self.patience if late else 0):
            if rows:
                break
            time.sleep(1)
            rows = self.query(query)
        return answer, rows

    def create(self, auth, console, body):
        """(done, what the journal writes, answer). `console(line)` runs a command of the world."""
        name = str(body.get("name") or "").strip().upper()
        salt, v = str(body.get("salt") or ""), str(body.get("verifier") or "")
        level = body.get("level")
        if not NAME.match(name):
            return False, "account create", "An account name is 3 to 16 letters or digits."
        what = "account create " + name
        if level not in (0, 1, 2, 3) or isinstance(level, bool):
            return False, what, "Pick a level in the list."
        what += " (%s)" % LEVELS[level]
        kept = [str(n).upper().replace("\\", "") for n in self.taken()]
        if any(name.startswith(n.split("%")[0]) if "%" in n else name == n for n in kept if n.strip("%")):
            return False, what, TAKEN
        if not access.HEX64.match(salt) or not access.HEX64.match(v) or not 1 < int(v, 16) < access.N:
            return False, what, "The password did not arrive. Try again."
        raw, secret = bytes.fromhex(salt), int(v, 16)
        for weak in ("", name):
            if hmac.compare_digest(access.number(access.verifier(name, weak, raw)), access.number(secret)):
                return False, what, "The password cannot be the account's name, nor empty."
        with self.lock:
            now = self.clock()
            self.made = [t for t in self.made if now - t < MOST_FOR]
            if len(self.made) >= MOST:
                return False, what, "Too many new accounts. Try again in an hour."
            if self.query("SELECT id FROM %s.account WHERE username = '%s'" % (auth, name)):
                return False, what, "This account already exists."
            self.made.append(now)
            answer, rows = self._ask(console, "account create %s %s" % (name, secrets.token_hex(8)),
                                     "SELECT id FROM %s.account WHERE username = '%s'" % (auth, name))
            if not rows:
                return False, what, "The server did not create it: " + answer[:200]
            account = int(rows[0][0])
            stored = secret.to_bytes(32, "little").hex()
            self.query("UPDATE %s.account SET salt = 0x%s, verifier = 0x%s WHERE id = %d" % (auth, salt, stored, account))
            kept = self.query("SELECT HEX(salt), HEX(verifier) FROM %s.account WHERE id = %d" % (auth, account))
        if not kept or [part.lower() for part in kept[0]] != [salt, stored]:
            return False, what, "The account exists but its password was not set: set it from the server's PC."
        if level:
            answer, got = self._ask(console, "account set gmlevel %s %d -1" % (name, level),
                                    "SELECT gmlevel FROM %s.account_access WHERE id = %d AND gmlevel = %d" % (auth, account, level))
            if not got:
                return False, what, "The account exists, as a player: the server refused its level. " + answer[:200]
        if level == 3:
            return True, what, "ADMINISTRATOR account %s created: it has every right on this server." % name
        return True, what, "Account %s created: %s." % (name, LEVELS[level])
