import os
import tempfile
import time
import unittest

from webapp import runs

NOON = time.mktime((2026, 12, 23, 12, 0, 0, 0, 0, -1))


class RunsTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.dir.name, "runs.json")

    def tearDown(self):
        self.dir.cleanup()

    def test_a_restart_keeps_the_day(self):
        r = runs.Runs(self.path)
        midnight, restart = NOON - 12 * 3600, NOON + 3600
        sim = {"at": NOON - 60, "dungeon": 289, "dungeonName": "Scholomance", "level": 60, "bots": 5, "durationS": 900}
        r.note(NOON, sim={"today": {"since": midnight, "runs": 40, "bossKills": 200}, "last": [sim]})
        r.note(NOON + 15, sim={"today": {"since": midnight, "runs": 41, "bossKills": 205}, "last": [sim]})
        r = runs.Runs(self.path)                   # the dashboard restarts too
        r.note(NOON + 4000, sim={"today": {"since": restart, "runs": 2, "bossKills": 9}, "last": []})
        day = r.today(NOON + 4000)
        self.assertEqual((day["sim"]["runs"], day["sim"]["bossKills"]), (43, 214))
        self.assertEqual(day["byDungeon"][0]["sim"], 1)     # seen twice, kept once
        self.assertEqual(day["byBand"], [{"band": 6, "runs": 0, "cleared": 0, "judged": 0, "wipes": 0, "sim": 1}])
        self.assertEqual(r.today(NOON + 86400)["sim"], {})

    def test_more_than_the_last_eight(self):
        r = runs.Runs(self.path)
        for i in range(20):
            r.note(NOON + i, bg={"today": {"since": NOON - 100, "matches": i + 1}, "last": [
                {"at": NOON + i, "bg": 30 if i % 4 == 0 else 489, "bgName": "Alterac Valley" if i % 4 == 0 else "Warsong Gulch",
                 "levelMin": 60, "bots": 20, "winner": "horde"}]})
        self.assertEqual([(b["bgName"], b["matches"], b["horde"]) for b in r.today(NOON + 30)["byBg"]], [("Warsong Gulch", 15, 15), ("Alterac Valley", 5, 5)])

    def test_somebody_seen_once_is_no_run_and_no_name_is_kept(self):
        r = runs.Runs(self.path)
        real = lambda i, start, end, **k: dict({"instance": i, "map": 230, "dungeonName": "Blackrock Depths", "level": 55, "startedAt": start, "endedAt": end,
                                                "leader": "Somebody", "result": "left", "bossesKilled": 0, "wipes": 0}, **k)
        r.note(NOON, real={"today": {"since": NOON - 5000, "runs": 2}, "last": [real(1, NOON - 900, NOON - 900), real(2, NOON - 900, NOON - 10, result="clear", bossesKilled=3)]})
        day = r.today(NOON)
        self.assertEqual(day["real"]["runs"], 1)
        self.assertEqual((day["byDungeon"][0]["runs"], day["byDungeon"][0]["cleared"], day["byDungeon"][0]["medianS"]), (1, 1, 890))
        with open(self.path, encoding="utf-8") as handle:
            self.assertNotIn("Somebody", handle.read())

    def test_a_run_over_midnight_counts_and_an_unknown_end_is_not_a_zero(self):
        r = runs.Runs(self.path)
        midnight = NOON - 12 * 3600
        real = lambda i, start, **k: dict({"instance": i, "map": 230, "dungeonName": "Blackrock Depths", "level": 60, "startedAt": start,
                                           "endedAt": midnight + 3600 + i, "result": "left", "bossesKilled": 8, "bossesTotal": 0, "wipes": 0}, **k)
        r.note(NOON, real={"today": {"since": midnight, "runs": 1, "cleared": 0}, "last": [real(1, midnight - 1800), real(2, midnight + 60)]})
        day = r.today(NOON)
        self.assertEqual((day["real"]["runs"], day["byDungeon"][0]["runs"], day["byBand"][0]["runs"]), (2, 2, 2))
        self.assertEqual((day["real"]["judged"], day["byDungeon"][0]["judged"], day["byBand"][0]["judged"]), (0, 0, 0))
        r.note(NOON, real={"today": {"since": midnight, "runs": 2, "cleared": 1}, "last": [real(3, midnight + 90, bossesTotal=23, result="clear")]})
        self.assertEqual((r.today(NOON)["real"]["runs"], r.today(NOON)["real"]["cleared"], r.today(NOON)["real"]["judged"]), (3, 1, 1))

    def test_a_wing_cleared_and_one_that_cannot_be_told(self):
        r = runs.Runs(self.path)
        real = lambda i, **k: dict({"instance": i, "map": 349, "dungeonName": "Maraudon", "level": 50, "startedAt": NOON - 900, "endedAt": NOON - i,
                                    "result": "left", "bossesKilled": 2, "bossesTotal": 8, "wipes": 0}, **k)
        r.note(NOON, real={"today": {"since": NOON - 5000, "runs": 3, "cleared": 1},
                           "last": [real(1, result="clear", bossesKilled=4), real(2), real(3, bossesTotal=0)]})
        day = r.today(NOON)
        for row in (day["real"], day["byDungeon"][0], day["byBand"][0]):
            self.assertEqual((row["runs"], row["cleared"], row["judged"]), (3, 1, 2))

    def test_the_database_gives_a_least_number(self):
        r = runs.Runs(self.path)
        day = r.today(NOON, 1351)
        self.assertEqual((day["sim"]["runs"], day["sim"]["atLeast"]), (271, True))
        r.note(NOON, sim={"today": {"since": NOON - 60, "runs": 300}})
        self.assertNotIn("atLeast", r.today(NOON, 1351)["sim"])

    def test_the_worlds_own_table_wins_once_it_knows_as_many(self):
        r = runs.Runs(self.path)
        r.note(NOON, bg={"today": {"since": NOON - 60, "matches": 2, "honor": 10, "purchases": 4}, "last": []})
        row = lambda i, winner: {"at": NOON - i, "bg": 30, "bgName": "Alterac Valley", "winner": winner, "honor": 100}
        few = r.today(NOON, 0, {"sim": [], "bg": [row(1, "horde")]})
        self.assertEqual((few["bg"]["matches"], few["byBg"]), (2, []))
        day = r.today(NOON, 0, {"sim": [], "bg": [row(i, "horde" if i else "alliance") for i in range(3)]})
        self.assertEqual({k: day["bg"][k] for k in ("matches", "allianceWins", "hordeWins", "honor", "purchases")},
                         {"matches": 3, "allianceWins": 1, "hordeWins": 2, "honor": 300, "purchases": 4})
        self.assertEqual(day["byBg"][0]["matches"], 3)


if __name__ == "__main__":
    unittest.main()
