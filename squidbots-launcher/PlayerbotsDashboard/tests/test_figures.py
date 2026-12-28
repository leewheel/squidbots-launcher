"""Figures of 3.7.0: the stuck bots, the journals read on, the public copy's names, the pages' answers."""
import gzip
import json
import os
import sys
import tempfile
import threading
import time
import types
import unittest
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "tools"))
import pvp_build  # noqa: E402
import squidbots  # noqa: E402
from webapp import gm  # noqa: E402


def bot(name, xp, online=True, level=30):
    return {"name": name, "totalXp": xp, "online": online, "level": level}


class StuckTest(unittest.TestCase):
    def test_online_at_every_reading_without_experience(self):
        still = {}
        for step in range(13):                          # every 10 minutes for two hours
            now = 1000 + step * 600
            still = squidbots.still_bots(still, [bot("Still", 5), bot("Plays", step), bot("Comes", 7, online=step != 6),
                                                 bot("Capped", 9, level=60)], now)
        self.assertEqual(still["since"], 1000)
        self.assertEqual({n: now - v[1] for n, v in still["bots"].items()}, {"Still": 7200, "Plays": 0, "Comes": 3000})

    def test_a_gap_starts_again(self):
        still = squidbots.still_bots({}, [bot("Still", 5)], 1000)
        still = squidbots.still_bots(still, [bot("Still", 5)], 1000 + squidbots.STUCK_GAP + 1)
        self.assertEqual((still["since"], still["bots"]["Still"][1]), (2501, 2501))


class FilesTest(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.folder.name, "x")

    def tearDown(self):
        squidbots.USAGE_READ.pop(self.path, None)
        self.folder.cleanup()

    def test_json_swapped_and_half_a_file_read_as_nothing(self):
        squidbots.save_json(self.path, {"a": 1})
        self.assertEqual((squidbots._load(self.path, None), os.listdir(self.folder.name)), ({"a": 1}, ["x"]))
        with open(self.path, "w") as out:
            out.write('{"a": ')
        self.assertIsNone(squidbots._load(self.path, None))

    def test_the_log_is_read_on(self):
        stamp = lambda ago: time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(time.time() - ago))  # noqa: E731
        line = lambda ago, kind, text: ("%s coa %s spells: %s\n" % (stamp(ago), kind, text)).encode()  # noqa: E731
        with open(self.path, "wb") as out:
            out.write(b"noise\n" + line(300, "interrupt", "Kick (1766) x3") + line(200, "interrupt", "Kick (1766) x5")[:-9])
        self.assertEqual([r[1:] for r in squidbots.usage_reports(self.path)], [("interrupt", {"Kick": 3})])      # the cut line waits
        with open(self.path, "ab") as out:
            out.write(line(200, "interrupt", "Kick (1766) x5")[-9:] + line(100, "dispel", "Purge (370) x2"))
        self.assertEqual([r[1:] for r in squidbots.usage_reports(self.path)],
                         [("interrupt", {"Kick": 3}), ("interrupt", {"Kick": 5}), ("dispel", {"Purge": 2})])
        with open(self.path, "wb") as out:                          # a new file
            out.write(line(50, "dispel", "Purge (370) x1"))
        self.assertEqual([r[1:] for r in squidbots.usage_reports(self.path)], [("dispel", {"Purge": 1})])

    def test_first_line_of_a_short_log_counts(self):
        when = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(time.time() - 60))
        with open(self.path, "w", encoding="utf-8") as out:
            out.write("%s Somebot (class 1 level 60) looted Sword (1) quality 4 ilvl 60 x1\n" % when)
        self.assertEqual(squidbots.loot_feed(path=self.path)["total"], 1)


class NamesTest(unittest.TestCase):
    def test_no_player_in_a_dungeon_clear_group(self):
        run = {"comp": [{"name": "Bota"}, {"name": "Human"}], "players": ["human"]}
        old = {"comp": [{"name": "Bota"}, {"name": "Human"}]}
        payload = {"demo": [], "groups": {"dc": [run, old]}}
        public = squidbots.public_vivant(payload)
        self.assertEqual(public["groups"]["dc"], [{"comp": [{"name": "Bota"}]}, {"comp": []}])
        self.assertEqual(len(payload["groups"]["dc"][0]["comp"]), 2)         # the private page keeps its own

    def test_account_hidden_from_game_masters(self):
        for action, command, answer, shown in (
                ("ban", ".ban account JOE 7d spam JOEY", "Account JOE is banned", ".ban account *** 7d spam JOEY"),
                ("unban", ".unban account JOE", "joe unbanned", ".unban account ***"),
                ("gmlevel", ".account set gmlevel JOE 2 -1", "", ".account set gmlevel *** 2 -1"),
                ("newaccount", "account create JOE (player)", "Account JOE created: player.", "account create *** (player)")):
            entry = {"action": action, "command": command, "answer": answer}
            seen = gm.hide_account(entry)
            self.assertEqual(seen["command"], shown)
            self.assertNotRegex(seen["answer"].upper(), r"\bJOE\b")
            self.assertEqual(entry["command"], command)
        data = {"players": [], "journal": [{"action": "ban", "command": ".ban account JOE 7d x", "answer": ""}]}
        self.assertIn("JOE", squidbots.gm_for(json.loads(json.dumps(data)), 3)["journal"][0]["command"])
        self.assertNotIn("JOE", squidbots.gm_for(data, 2)["journal"][0]["command"])


class SilentDatabaseTest(unittest.TestCase):
    def test_last_figures_kept_with_the_worlds_own_state(self):
        stats = squidbots.Stats.__new__(squidbots.Stats)
        stats.ctx, stats.lock, stats.cached_at, stats.data = None, threading.Lock(), 0, {"totals": {"bots": 3}, "generatedAt": "10:00:00"}

        def fail():
            raise RuntimeError("timeout")
        stats.collect = fail
        real, squidbots.server_state = squidbots.server_state, lambda ctx: {"running": True}
        try:
            got = stats.get()
        finally:
            squidbots.server_state = real
        self.assertEqual((got["totals"], got["server"], got["error"], got["generatedAt"]), ({"bots": 3}, {"running": True}, "timeout", "10:00:00"))


class UnattendedTest(unittest.TestCase):
    def test_a_point_without_a_visitor(self):
        asked, tallied = [], []

        def realm(key, history, disabled=False):
            return types.SimpleNamespace(realm=types.SimpleNamespace(key=key, disabled=disabled),
                                         vivant=types.SimpleNamespace(tally=lambda: tallied.append(key)),
                                         stats=types.SimpleNamespace(history=history, get=lambda: asked.append(key)))
        rounds = [False, True]
        old = squidbots.CONTEXTS, squidbots.MONITOR, squidbots.SURVEY_STOP
        squidbots.CONTEXTS = [realm("due", [{"ts": time.time() - 700}]), realm("new", []), realm("fresh", [{"ts": time.time() - 60}]),
                              realm("stopped", []), realm("off", [], True)]
        squidbots.MONITOR = types.SimpleNamespace(state=lambda key: {"running": key != "stopped"})
        squidbots.SURVEY_STOP = types.SimpleNamespace(wait=lambda s: rounds.pop(0), is_set=lambda: False)
        try:
            squidbots.stats_loop()
        finally:
            squidbots.CONTEXTS, squidbots.MONITOR, squidbots.SURVEY_STOP = old
        self.assertEqual(asked, ["due", "new"])
        self.assertEqual(tallied, ["due", "new", "fresh"])      # the day's runs, on every realm whose world runs


class DaysTest(unittest.TestCase):
    def test_the_games_after_the_last_survey_count(self):
        from webapp import gear
        g = gear.Gear.__new__(gear.Gear)
        now = time.time()
        today = time.strftime("%Y-%m-%d", time.localtime(now))
        g.last = {"days": [{"day": "2026-01-01", "bg": 40}, {"day": "2026-01-02", "bg": 60}, {"day": "2026-01-03", "bg": 5}]}
        g.extra = None
        kept = g._keep({"at": now, "bands": [], "bgToday": 3, "bgDays": {"2026-01-01": 12, "2026-01-02": 64, today: 3}})
        # raised when games came later, never lowered (the base drops its oldest day), a day without a line kept
        self.assertEqual([d["bg"] for d in kept["days"]], [40, 64, 5, 3])
        self.assertNotIn("bgDays", kept)

    def test_past_midnight_yesterdays_games_are_not_todays(self):
        from webapp import gear
        g = gear.Gear.__new__(gear.Gear)
        g.lock, g.running, g.error, g.every, g.query = threading.Lock(), False, None, 3600, None
        midnight = time.mktime((2026, 12, 26, 0, 0, 0, 0, 0, -1))
        g.last = {"at": midnight - 1800, "bands": [], "bgToday": 89}
        self.assertEqual(g.get(midnight - 60)["bgToday"], 89)
        self.assertIsNone(g.get(midnight + 600)["bgToday"])


class AnswersTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = squidbots.http.server.ThreadingHTTPServer(("127.0.0.1", 0), squidbots.Handler)
        cls.port, cls.old = cls.server.server_address[1], squidbots.PORT
        squidbots.PORT = cls.port
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()
        squidbots.PORT = cls.old

    def ask(self, path, **headers):
        request = urllib.request.Request("http://127.0.0.1:%d%s" % (self.port, path), headers=headers)
        try:
            with urllib.request.urlopen(request) as answer:
                return answer.status, answer.headers, answer.read()
        except urllib.error.HTTPError as error:
            with error:
                return error.code, error.headers, error.read()

    def test_unknown_realm(self):
        status, _, body = self.ask("/api/art?realm=nowhere")
        self.assertEqual((status, json.loads(body)), (404, {"error": "Unknown realm."}))
        self.assertEqual(self.ask("/api/art?realm=coa")[0], 200)
        self.assertEqual(self.ask("/?realm=nowhere")[0], 200)          # the page itself still opens

    def test_compressed_when_asked(self):
        _, headers, plain = self.ask("/")
        self.assertIsNone(headers.get("Content-Encoding"))
        _, headers, body = self.ask("/", **{"Accept-Encoding": "gzip, deflate"})
        self.assertEqual((headers["Content-Encoding"], int(headers["Content-Length"])), ("gzip", len(body)))
        self.assertEqual(gzip.decompress(body), plain)
        self.assertIsNone(self.ask("/", **{"Accept-Encoding": "gzip;q=0"})[1].get("Content-Encoding"))


class GroupedPvpTest(unittest.TestCase):
    def test_games_counted_by_the_database(self):
        answers = [[["2", "1", "3"], ["2", "0", "1"]],
                   [["2", "1", "1", "1", "1", "1", "30", "60", "15", "9", "3", "0", "0", "0"],
                    ["2", "1", "0", "0", "2", "NULL", "30", "20", "45", "0", "6", "0", "0", "0"]]]
        asked = []
        db = types.SimpleNamespace(lignes=lambda sql: asked.append(sql) or answers.pop(0))
        parties, joueurs = pvp_build.parties_groupees(db, "`c`", None, "2026-12-23 12:00:00", [])
        self.assertTrue(all("GROUP BY" in sql for sql in asked))
        b = pvp_build.bilan_bg(parties, joueurs, "warsong")
        self.assertEqual((b["parties"], b["victoires"], b["joueurs"]), (4, {"alliance": 3, "horde": 1, "autre": 0}, 60))
        self.assertEqual((b["coups_fatals"], b["morts"]), ({"alliance": 60, "horde": 20}, {"alliance": 15, "horde": 45}))
        self.assertEqual({c["classe"]: (c["n"], c["v"]) for c in b["classes"]}, {"Warrior": (30, 30), "Paladin": (30, 0)})
        self.assertEqual([j["groupe"] for j in joueurs[(2, 1)]], ["high_risk", "autres"])


if __name__ == "__main__":
    unittest.main()
