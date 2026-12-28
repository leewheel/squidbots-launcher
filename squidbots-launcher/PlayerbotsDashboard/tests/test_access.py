"""The GM sign-in of the shared page (webapp/access.py): the proof, the limits, and who may do what."""
import hashlib
import json
import os
import secrets
import sys
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from webapp import access  # noqa: E402

DB = {"auth": "acore_auth", "characters": "acore_characters"}
NAMES = {"MODO": (1, "Sable7", 2), "CHEF": (2, "Phare9", 3), "JOUEUR": (3, "Vague1", 0), "CONSOLE": (4, "Secret5", 3), "FACILE": (5, "FACILE", 3)}


class Fake:
    """The auth database, and a clock that moves when told."""
    def __init__(self):
        self.now, self.banned, self.levels = 1000.0, set(), {i: lv for i, _p, lv in NAMES.values()}
        self.salts = {n: secrets.token_bytes(32) for n in NAMES}

    def query(self, sql):
        if "HEX(salt)" in sql:
            name = sql.split("username = '")[1][:-1]
            if name not in NAMES:
                return []
            v = access.verifier(name, NAMES[name][1].upper(), self.salts[name])
            return [[str(NAMES[name][0]), self.salts[name].hex().upper(), v.to_bytes(32, "little").hex().upper()]]
        if "account_banned" in sql:
            account = int(sql.split("x.id = ")[1].split(" ")[0])
            return [[str(self.levels[account]), "1" if account in self.banned else "0"]]
        if "MAX(gmlevel)" in sql:
            return [[str(self.levels[int(sql.split("id = ")[1].split(" ")[0])])]]
        if ".characters WHERE guid" in sql:
            return [[sql.split("guid = ")[1]]] if int(sql.split("guid = ")[1]) < 10 else []
        if "SELECT a.username" in sql:
            guid = int(sql.split("c.guid = ")[1])
            return [[name] for name, (i, _p, _l) in NAMES.items() if i == guid]
        if "SELECT id FROM" in sql:
            name = sql.split("username = '")[1][:-1]
            return [[str(NAMES[name][0])]] if name in NAMES else []
        raise AssertionError(sql)


def prove(name, password, salt, B):
    """What static/access.js computes."""
    h = lambda *p: access.sha1(*p)  # noqa: E731
    x = int.from_bytes(h(bytes.fromhex(salt), h(name, ":", password.upper()).digest()).digest(), "little")
    a = secrets.randbits(256)
    A = access.number(pow(7, a, access.N))
    u = int(h(A, B).hexdigest(), 16)
    S = pow((int(B, 16) - 3 * pow(7, x, access.N)) % access.N, a + u * x, access.N)
    return A, h(name, ":", A, ":", B, ":", access.number(S)).hexdigest()


class AccessTest(unittest.TestCase):
    def setUp(self):
        self.fake = Fake()
        self.access = access.Access(self.fake.query, lambda: ("console",), clock=lambda: self.fake.now)

    def login(self, name, password, address="192.0.2.1"):
        c = self.access.challenge("acore_auth", name, address)
        A, proof = prove(name, password, c["salt"], c["B"])
        return self.access.sign_in(c["id"], A, proof, address, 1)

    def who(self, token, use=False):
        return self.access.who(token, "acore_auth", 1, use)

    def refused(self, work, status):
        with self.assertRaises(access.Refused) as caught:
            work()
        self.assertEqual(caught.exception.status, status)

    def test_right_and_wrong_password(self):
        token, name, level = self.login("MODO", "sable7")
        self.assertEqual((name, level), ("MODO", 2))
        self.assertEqual(self.who(token), ("MODO", 2, 1))
        self.refused(lambda: self.login("MODO", "autre"), 401)
        self.assertIsNone(self.who("rien"))
        self.assertIsNone(self.access.who(token, "autre_auth", 1))

    def test_unknown_account_answers_like_a_known_one(self):
        one, two = (self.access.challenge("acore_auth", "PERSONNE", "a") for _ in range(2))
        self.assertEqual(one["salt"], two["salt"])
        self.refused(lambda: self.login("PERSONNE", "x"), 401)

    def test_accounts_refused(self):
        self.refused(lambda: self.login("JOUEUR", "Vague1"), 403)
        self.refused(lambda: self.login("CONSOLE", "Secret5"), 403)
        self.refused(lambda: self.login("FACILE", "facile"), 403)
        self.refused(lambda: self.access.challenge("acore_auth", "A' OR 1=1", "a"), 400)

    def test_a_challenge_serves_once_and_from_one_address(self):
        c = self.access.challenge("acore_auth", "MODO", "a")
        A, proof = prove("MODO", "Sable7", c["salt"], c["B"])
        self.access.sign_in(c["id"], A, proof, "a", 1)
        self.refused(lambda: self.access.sign_in(c["id"], A, proof, "a", 1), 400)
        c = self.access.challenge("acore_auth", "MODO", "a")
        self.refused(lambda: self.access.sign_in(c["id"], A, proof, "b", 1), 400)

    def test_zero_key_is_refused(self):
        for value in (0, access.N):
            c = self.access.challenge("acore_auth", "MODO", "a")
            A = access.number(value)
            proof = hashlib.sha1(("MODO:%s:%s:%s" % (A, c["B"], access.number(0))).encode()).hexdigest()
            self.refused(lambda: self.access.sign_in(c["id"], A, proof, "a", 1), 401)

    def test_five_tries_then_a_wait(self):
        for i in range(5):
            self.refused(lambda: self.login("MODO", "faux", "voisin"), 401)
        self.refused(lambda: self.login("MODO", "Sable7", "voisin"), 429)
        self.login("MODO", "Sable7", "autre")            # five tries from one address do not lock the GM out elsewhere
        for i in range(15):
            self.refused(lambda: self.login("MODO", "faux", "ip%d" % i), 401)
        self.refused(lambda: self.login("MODO", "Sable7", "encore"), 429)       # twenty on one account, from anywhere
        self.fake.now += 15 * 60 + 1
        self.login("MODO", "Sable7")

    def test_session_ends(self):
        token = self.login("CHEF", "Phare9")[0]
        self.fake.now += 29 * 60
        self.assertTrue(self.who(token, use=True))
        self.fake.now += 29 * 60
        self.assertTrue(self.who(token))            # looking does not keep it open
        self.fake.now += 2 * 60
        self.assertIsNone(self.who(token))
        token = self.login("CHEF", "Phare9")[0]
        self.access.sign_out(token)
        self.assertIsNone(self.who(token))

    def test_demoted_or_banned_is_out(self):
        token = self.login("CHEF", "Phare9")[0]
        self.fake.levels[2] = 0
        self.fake.now += 11
        self.assertIsNone(self.who(token))
        self.fake.levels[2] = 3
        self.fake.banned.add(2)
        self.fake.now += 11
        self.assertIsNone(self.who(token))

    def test_who_may_do_what(self):
        modo, chef = ("MODO", 2, 1), ("CHEF", 3, 2)
        check = lambda who, **body: self.access.check(who, DB, 1, body)  # noqa: E731
        check(modo, action="kick", guid=3)
        check(modo, action="revive", guid=1)                               # their own character
        check(chef, action="ban", account="joueur")
        check(modo, action="ban", account="JOUEUR")                         # a game master bans (the user, 05/12)
        body = {"action": "unban", "guid": 3, "account": ""}                 # their list has no account names
        self.access.check(modo, DB, 1, body)
        self.assertEqual(body["account"], "JOUEUR")
        self.refused(lambda: check(modo, action="ban", account="CHEF"), 403)  # a higher level
        self.refused(lambda: check(modo, action="ban", guid=99, account=""), 404)
        self.assertEqual(access.levels({"bans": 3})["bans"], 3)
        self.assertEqual(access.levels({"bans": 1})["bans"], 2)               # never a moderator
        self.refused(lambda: check(modo, action="money", guid=3), 403)
        self.refused(lambda: check(modo, action="kick", guid=2), 403)      # a higher level
        check(chef, action="unstuck", guid=4)                              # the same level: help only
        self.refused(lambda: check(modo, action="revive", guid=2), 403)    # a higher level, even to help
        self.refused(lambda: check(chef, action="kick", guid=4), 403)      # the same level
        self.refused(lambda: check(chef, action="money", guid=2), 403)     # gold for oneself
        self.refused(lambda: check(chef, action="ban", account="CONSOLE"), 403)
        bots = access.Access(self.fake.query, lambda: ["CONSOLE", "LOCAL", "AHBOT%", "RNDBOT%", "rndfp%"])
        for name in ("RNDBOT12", "ahbot2", "LOCAL", "RNDFP7", "console"):              # bots and service: never from here
            self.refused(lambda: bots.check(chef, DB, 1, {"action": "ban", "account": name}), 403)
            self.refused(lambda: bots.check(chef, DB, 1, {"action": "unban", "account": name}), 403)
        self.assertFalse(bots.refused("JOUEUR") or bots.refused("LOCALE"))
        self.refused(lambda: check(chef, action="gmlevel", account="JOUEUR"), 403)
        self.refused(lambda: check(chef, action="ahbot"), 403)
        self.refused(lambda: check(chef, action="kick", guid="3 OR 1"), 400)
        self.refused(lambda: check(chef, action="kick", guid=99), 404)

    def test_levels_in_settings(self):
        self.assertEqual(access.levels({"moderate": 3, "power": 0, "gifts": "2"}), {"tickets": 1, "moderate": 3, "power": 3, "gifts": 3, "world": 3, "accounts": 2, "whispers": 1, "bans": 2})
        self.assertEqual(access.levels({"whispers": 1})["whispers"], 1)
        self.assertEqual(access.levels({"tickets": 2, "moderate": 1})["tickets"], 2)
        self.assertEqual(access.levels({"moderate": 1})["moderate"], 2)          # only the tickets go down to a moderator

    def test_home(self):
        for address, home in (("127.0.0.1", True), ("10.0.0.4", True), ("100.64.1.2", True), ("::ffff:10.0.0.4", True),
                              ("8.8.8.8", False), ("::ffff:8.8.8.8", False), ("x", False)):
            self.assertEqual(access.at_home(address, {}), home, address)
        self.assertFalse(access.at_home("127.0.0.1", {"X-Forwarded-For": "8.8.8.8"}))

    def test_armory_for_visitors(self):
        player = {"name": "A", "level": 5, "bot": False, "online": True, "hours": 3, "money": 9, "events": {}, "achievements": {},
                  "gear": [{"slot": 1, "giver": "B"}], "nouveau": 1}
        self.assertEqual(access.public_armory(player), {"name": "A", "level": 5, "bot": False, "gear": [{"slot": 1}], "achievements": {}})
        self.assertIsNone(access.public_armory(player, players=False))
        sheet = dict(player, itemLevel=70, achievements={"count": 1, "points": 10, "latest": []})   # not taken for the tops
        self.assertEqual(access.public_armory(sheet)["achievements"]["count"], 1)
        both = {"characters": [player, {"name": "R", "bot": True, "zone": "Z"}]}
        self.assertEqual(access.public_armory(both, players=False), {"characters": [{"name": "R", "bot": True, "zone": "Z"}]})

    def test_game_masters_pages(self):
        import squidbots
        asked = {path: level for path, (level, _work) in squidbots.SharedHandler.GET.items()}
        self.assertEqual({path: asked[path] for path in ("/api/gm", "/api/perf", "/api/vivant")}, {"/api/gm": 1, "/api/perf": 3, "/api/vivant": 0})
        self.assertEqual(squidbots.SharedHandler.POST["/api/gm"][0], 1)
        # Minds: administrators only, and testing an address (the server calls it) stays on the server's own page.
        self.assertEqual(asked["/api/minds"], 3)
        minds = {path: level for path, (level, _work) in squidbots.SharedHandler.POST.items() if path.startswith("/api/minds")}
        self.assertEqual(minds, {"/api/minds/settings": 3, "/api/minds/reload": 3, "/api/minds/forget": 3})

    def test_what_each_level_reads_of_the_gm_page(self):
        import squidbots
        def data():
            return {"world": {"countdown": None}, "tickets": [1], "reports": {}, "journal": [{"action": "ticketanswer"}, {"action": "kick"}, {"action": "restart"}],
                    "players": [{"name": "A", "online": True, "account": "ACC", "gm": 2, "banned": False, "muted": True},
                                {"name": "B", "online": False, "account": "ACC2", "gm": 0, "banned": True, "muted": False}]}
        one = squidbots.gm_for(data(), 1)
        self.assertNotIn("world", one)
        self.assertEqual([(p["name"], p["account"], p["gm"], p["muted"]) for p in one["players"]], [("A", "", 0, False)])
        self.assertEqual([j["action"] for j in one["journal"]], ["ticketanswer"])
        two = squidbots.gm_for(data(), 2)
        self.assertNotIn("world", two)
        self.assertEqual([(p["name"], p["account"]) for p in two["players"]], [("A", ""), ("B", "")])
        self.assertEqual([j["action"] for j in two["journal"]], ["ticketanswer", "kick"])
        three = squidbots.gm_for(data(), 3)
        self.assertIn("world", three)
        self.assertEqual(three["players"][1]["account"], "ACC2")
        self.assertEqual(len(three["journal"]), 3)
        page = squidbots.shared_files()["index.html"].decode("utf-8")
        for group, level in (("moderator", 1), ("gm", 2), ("admin", 3)):
            self.assertIn('data-group="%s" data-level="%d" hidden' % (group, level), page)
        self.assertRegex(page, r'data-level="3" hidden>.*href="#minds"')
        self.assertNotIn('href="#settings"', page)

    def test_errors_told_to_staff_name_no_file(self):
        """Below an administrator: no console or database text (it may name a file, a setting), from an action or the journal."""
        import contextlib
        import inspect
        import io
        import squidbots
        from webapp import ra
        faults = ["The world console refused the repack account (Settings\\repack.json).", "The world console refused the account given by COA_RA_USERNAME.",
                  "The world console is not reachable: is this realm's worldserver running?", "The world console closed the connection ([WinError 10054] x).",
                  "This realm's console port is unknown: start it once from the launcher."]
        source = inspect.getsource(ra.command)
        for text in faults:                                 # the sentences ra.py really says
            self.assertIn(text.split("(")[0].split("COA_RA")[0].strip(), source.replace("\\\\", "\\"))
        console, silent = "The world's console did not take it. Tell an administrator of the server.", "The server did not answer."
        kept = [{"ok": False, "answer": "The world console did not answer in time."}, {"ok": False, "answer": "Player not found!"},
                {"ok": True, "answer": "The world console refused it, says a player."}]
        def data():
            return {"world": {}, "tickets": [], "raPort": 3443, "players": [], "reports": {"game": [], "errors": {"bugs": "ERROR 1146: Table 'a.b' doesn't exist"}},
                    "journal": [dict(j, action="ticketanswer") for j in [{"ok": False, "answer": t} for t in faults] + kept]}
        class Page(squidbots.SharedHandler):
            path = "/api/gm/find?places=1"
            ctx = types.SimpleNamespace(db=DB, realm=types.SimpleNamespace(id=1, key="coa"))

            def __init__(self):
                pass
        def fails(*_args, **_kwargs):
            raise RuntimeError("ERROR 1045: Access denied, see C:\\x\\my.ini")
        run, find, check, on = squidbots.gm_run, squidbots.gm_find, squidbots.ACCESS.check, squidbots.GM_ENABLED
        try:
            squidbots.GM_ENABLED, squidbots.ACCESS.check = True, lambda *a, **k: None
            for level in (1, 2, 3):
                who, plain = ("A", level, 1), level < 3
                page = squidbots.gm_for(data(), level)
                self.assertEqual([j["answer"] for j in page["journal"]],
                                 [console if plain else t for t in faults] + [k["answer"] for k in kept])
                self.assertEqual("raPort" in page, not plain)
                self.assertEqual(page["reports"]["errors"]["bugs"] == silent, plain)
                for text in faults:
                    squidbots.gm_run = lambda *_a, text=text: {"ok": False, "command": "x", "answer": text}
                    self.assertEqual(Page()._gm_action(Page.ctx, who, {"action": "kick"})[1]["answer"], console if plain else text)
                squidbots.gm_run = squidbots.gm_find = fails
                log = io.StringIO()
                with contextlib.redirect_stdout(log):
                    said = [Page()._gm_action(Page.ctx, who, {"action": "kick"})]
                    if level > 1:
                        said.append(Page()._gm_find(Page.ctx, who, None))
                for status, payload, _headers in said:
                    self.assertEqual(status, 503)
                    self.assertEqual(payload["error"] == silent, plain, payload)
                self.assertEqual(log.getvalue().count("ERROR 1045"), len(said) if plain else 0)       # the detail: in the dashboard's log
        finally:
            squidbots.gm_run, squidbots.gm_find, squidbots.ACCESS.check, squidbots.GM_ENABLED = run, find, check, on

    def test_live_chat_names_no_key_to_staff(self):
        import squidbots
        state = {"recorded": False, "next": False, "missing": ["Appender.Chat", "ChatLog.Enable", "Logger.chat.say"]}
        ctx = types.SimpleNamespace(chat_log=os.devnull)
        class Page(squidbots.SharedHandler):
            path = "/api/chat"

            def __init__(self):
                pass
        kept = squidbots.players_chat_state
        squidbots.players_chat_state = lambda: state
        try:
            for level in (1, 2, 3):
                status, answer, _headers = Page()._chat(ctx, ("A", level, 1), None)
                self.assertEqual((status, answer["playersChat"]["recorded"], answer["playersChat"]["next"]), (200, False, False))
                self.assertEqual(answer["playersChat"].get("missing"), state["missing"] if level == 3 else None)
            self.assertEqual(len(state["missing"]), 3)                  # the state kept for everyone is not touched
        finally:
            squidbots.players_chat_state = kept

    def test_the_answer_to_a_ban_hides_the_account(self):
        """A game master bans a character: the account behind it is no more in the answer than in the journal."""
        import squidbots
        from webapp import gm
        class Page(squidbots.SharedHandler):
            def __init__(self):
                pass
        ctx = types.SimpleNamespace(db=DB, realm=types.SimpleNamespace(id=1, key="coa"))
        run, check, on = squidbots.gm_run, squidbots.ACCESS.check, squidbots.GM_ENABLED
        try:
            squidbots.GM_ENABLED = True
            squidbots.ACCESS.check = lambda who, db, realm, body: body.update(account="JOUEUR")        # found from the character
            for level in (2, 3):
                for body in ({"action": "ban", "guid": 3, "duration": "7d", "reason": "spam"}, {"action": "unban", "guid": 3},
                             {"action": "gmlevel", "guid": 3, "level": 1}):
                    def answer(_ctx, asked, _by):
                        return {"ok": True, "command": gm._command(asked["action"], asked), "answer": "Account joueur: done."}
                    squidbots.gm_run = answer
                    status, payload, _headers = Page()._gm_action(ctx, ("A", level, 1), dict(body))
                    self.assertEqual((status, set(payload)), (200, {"ok", "command", "answer"}))
                    self.assertEqual("JOUEUR" in json.dumps(payload).upper(), level == 3, payload)
            squidbots.gm_run = lambda *_a: {"ok": True, "command": "account create NEUF (player)", "answer": "Account NEUF created: player."}
            self.assertIn("NEUF", Page()._gm_action(ctx, ("A", 2, 1), {"action": "newaccount", "name": "NEUF"})[1]["answer"])
            # Every action whose command holds an account is one hide_account knows.
            body = {"guid": 3, "account": "JOUEUR", "duration": "7d", "reason": "r", "text": "t", "minutes": 5, "level": 1, "gold": 1, "item": 1,
                    "place": "Stormwind", "what": "update", "ticket": 1}
            for action in gm.ACTIONS:
                command = gm._command(action, body)
                self.assertNotIn("JOUEUR", gm.hide_account({"action": action, "command": command, "answer": ""})["command"], action)
        finally:
            squidbots.gm_run, squidbots.ACCESS.check, squidbots.GM_ENABLED = run, check, on

    def test_a_moderator_answers_tickets_only(self):
        gate = access.Access(lambda sql: [], lambda: ())
        self.assertTrue(all(gate.may(1, a) for a in ("ticketanswer", "ticketnote", "ticketclose")))
        self.assertFalse(any(gate.may(1, a) for a in ("announce", "kick", "revive", "newaccount", "restart", "schedule")))
        self.assertFalse(gate.may(0, "ticketanswer"))

    def test_the_world_is_for_administrators_only(self):
        self.assertEqual(access.levels({"world": 2})["world"], 3)
        gate = access.Access(lambda sql: [], lambda: (), {"power": 2})
        self.assertFalse(any(gate.may(2, action) for action in ("restart", "stop", "cancelstop")))
        self.assertTrue(gate.may(3, "restart") and gate.may(2, "ticketanswer"))


class CountdownTest(unittest.TestCase):
    def countdown(self, start=lambda: (True, "started")):
        from webapp import countdown
        sent, notes, alive = [], [], [42]

        def console(line):
            sent.append(line)
            if line.startswith("server "):
                alive[0] = 0
        one = countdown.Countdown("Realm", console, lambda: alive[0], start, lambda *what: notes.append(what), patience=0)
        return countdown, one, sent, notes

    def wait(self, one):
        import time
        for _ in range(200):
            if one.state() is None:
                return
            time.sleep(0.02)
        self.fail("still under way")

    def test_restart_warns_then_starts_again(self):
        countdown, one, sent, notes = self.countdown()
        old, countdown.SOONEST, countdown.MARKS = (countdown.SOONEST, countdown.MARKS), 0.3, (0.1,)
        try:
            with self.assertRaises(ValueError):
                one.begin("restart", 3, False)
            one.begin("restart", 0, False)
            with self.assertRaises(ValueError):
                one.begin("stop", 0, False)
            self.wait(one)
        finally:
            countdown.SOONEST, countdown.MARKS = old
        self.assertEqual(sent[-1], "server restart 1s")
        self.assertIn(".announce Realm restarts now.", sent)
        self.assertEqual(notes, [(True, "started")])

    def test_the_launcher_goes_first(self):
        started = []
        countdown, one, sent, notes = self.countdown(lambda: started.append(1) or (True, "started"))
        one.patience, seen = 0.5, []
        one.world = lambda: seen.append(1) or (42 if len(seen) == 1 else 0 if len(seen) < 4 else 43)     # running, gone, back
        old, countdown.SOONEST = countdown.SOONEST, 0.1
        try:
            one.begin("restart", 0, False)
            self.wait(one)
        finally:
            countdown.SOONEST = old
        self.assertEqual((started, notes), ([], [(True, "The world is starting again.")]))

    def test_cancel_is_announced_and_nothing_stops(self):
        import time
        countdown, one, sent, notes = self.countdown()
        old, countdown.SOONEST = countdown.SOONEST, 0.3
        try:
            one.begin("stop", 0, True)
            one.cancel()
            time.sleep(0.5)
            with self.assertRaises(ValueError):
                one.cancel()
        finally:
            countdown.SOONEST = old
        self.assertEqual(sent[-1], ".notify Realm : arrêt annulé.")
        self.assertFalse([line for line in sent if line.startswith("server ")])
        self.assertIsNone(one.state())

    def test_alerts(self):
        from webapp import countdown
        self.assertEqual(countdown.alert("restart", "Realm", 60, False), "Realm restarts in 1 minute.")
        self.assertEqual(countdown.alert("stop", "Realm", 90, True), "Realm s'arrête dans 90 secondes.")


class TicketTest(unittest.TestCase):
    def test_one_line_for_the_console(self):
        from webapp import gm
        self.assertEqual(gm._command("ticketanswer", {"ticket": 7, "text": "Hello\nserver shutdown 1"}), "support reply 7 Hello server shutdown 1")
        for body in ({"ticket": "7; x", "text": "a"}, {"ticket": 7, "text": " "}, {"ticket": 7, "text": "x" * 1001}):
            with self.assertRaises(gm.GmError):
                gm._command("ticketanswer", body)
        self.assertTrue(gm.REFUSED.search("No open player ticket matches 7."))


if __name__ == "__main__":
    unittest.main()
