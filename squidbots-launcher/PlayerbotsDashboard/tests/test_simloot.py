"""The Loot tab's simulated finds: dungeon runs ("dungeonsim") and, from CoA Bots 3.6.0, the evening raids ("raidsim")."""
import os
import sys
import unittest

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, HERE)
from webapp import vivant  # noqa: E402


class Ctx:
    db = {"characters": "c", "world": "w", "auth": "a"}
    bot_like = "RNDBOT%"


class SimulatedLoot(unittest.TestCase):
    def make(self, rows):
        v = vivant.Vivant.__new__(vivant.Vivant)
        v.ctx, v.dbc, v.simloot, v.asked = Ctx(), None, (0, []), []
        v.query = lambda sql: v.asked.append(sql) or rows
        return v

    def test_raid_and_dungeon_finds(self):
        v = self.make([(1000, "Bot1", 1, 60, "Sword", 17076, 4, 70, 409, "raidsim"),
                       (900, "Bot2", 2, 60, "Ring", 1234, 3, 60, 33, "dungeonsim")])
        rows = v._simulated_loot(10_000)
        self.assertIn("o.source IN ('dungeonsim', 'raidsim')", v.asked[0])
        by = {r["bot"]: r for r in rows}
        self.assertEqual((by["Bot1"]["where"], by["Bot1"]["kind"], by["Bot1"]["map"]), ("raid", "raid", 409))
        self.assertEqual((by["Bot2"]["where"], by["Bot2"]["kind"]), ("dungeon", "dungeon"))
        self.assertTrue(all(r["sim"] for r in rows))

    def test_no_table(self):
        v = self.make([])
        v.query = lambda sql: (_ for _ in ()).throw(RuntimeError("no table"))
        self.assertEqual(v._simulated_loot(10_000), [])


class FirstSurvey(unittest.TestCase):
    """The modules write their files only once a page asks: a missing one is waited for before its option is said to be off."""
    def setUp(self):
        self.v = vivant.Vivant.__new__(vivant.Vivant)
        self.v.resumed, self.v.surveyed, self.v.absent = 1000, None, set()

    def ask(self, now, **at):
        out = {t: ({"at": at[t]} if t in at else {}) for t in vivant.TOPICS}
        out["missing"] = [t for t in vivant.TOPICS if t not in at]
        return self.v._waiting(out, now)

    def test_waited_for(self):
        self.assertEqual(self.ask(1000), ["world", "economy", "monde"])
        self.assertEqual(self.ask(1015, world=1010), ["economy", "monde"])
        self.assertEqual(self.ask(1060, world=1055, monde=1040), ["economy"])
        self.assertEqual(self.ask(1075, world=1070, monde=1070, economy=1070), [])

    def test_off_after_a_survey_of_the_world(self):
        self.assertEqual(self.ask(1015, world=1010), ["economy", "monde"])
        self.assertEqual(self.ask(1080, world=1075), ["economy"])       # monde had its minute
        self.assertEqual(self.ask(1140, world=1135), [])
        self.v.resumed, self.v.surveyed = 5000, None                    # the page opened again: still known to be off
        self.assertEqual(self.ask(5000, world=1135), [])
        self.assertEqual(self.ask(5015, world=5010, monde=5012), [])
        self.assertEqual(self.ask(5020, world=5010), ["monde"])         # it wrote since: off no more

    def test_nothing_written_at_all(self):
        self.assertEqual(len(self.ask(1000 + vivant.FRESH_MAX - 1)), 3)
        self.assertEqual(self.ask(1000 + vivant.FRESH_MAX), [])

    def test_an_old_file_is_no_survey(self):
        self.assertEqual(self.ask(1100, world=500), ["economy", "monde"])


class RaidWeek(unittest.TestCase):
    def make(self, answers):
        v = vivant.Vivant.__new__(vivant.Vivant)
        v.ctx, v.dbc, v.raidsim, v.asked = Ctx(), None, (0, None), []

        def query(sql):
            v.asked.append(sql)
            for key, rows in answers.items():
                if key in sql:
                    return rows
            return []
        v.query = query
        return v

    def test_days_follow_the_module(self):
        # Monday 14/12/2026 and Sunday 20/12 share a raid week; Monday 21/12 starts the next one
        import time
        week = lambda y, m, d: vivant.sim_days(time.mktime((y, m, d, 12, 0, 0, 0, 0, -1)))[1]
        self.assertEqual(week(2026, 12, 14), week(2026, 12, 20))
        self.assertEqual(week(2026, 12, 21), week(2026, 12, 20) + 1)
        day = vivant.sim_days(time.mktime((2026, 12, 20, 21, 0, 0, 0, 0, -1)))[0]
        self.assertEqual(vivant.day_date(day), "2026-12-20")

    def test_counts_only(self):
        now = 1_800_000_000
        today = vivant.sim_days(now)[0]
        v = self.make({"guid > 0": [(409, 0, 12, today), (409, 1, 10, today), (309, 0, 10, today - 3), (229, 0, 4, today)],
                       "guid = 0": [(409, today), (309, today - 3)],
                       "coa_world_sim_daily": [(1, 40, 1), (2, 25, 1), (3, 9, 1), (4, 1, 1), (2, 30, 0)]})
        out = v._raid_week(now)
        self.assertTrue(all("COUNT(*)" in q or "guid = 0" in q or "kind = 3" in q for q in v.asked))
        mc = [r for r in out["raids"] if r["map"] == 409][0]
        self.assertEqual((mc["alliance"], mc["horde"], mc["tonight"], mc["name"]), (12, 10, True, "Molten Core"))
        zg = [r for r in out["raids"] if r["map"] == 309][0]
        self.assertEqual((zg["alliance"], zg["horde"], zg["tonight"]), (10, 0, False))
        self.assertEqual(out["runs60"], {"1": 40, "2": 25, "3": 10})
        self.assertEqual(out["simJoined"], 40 + 50 + 27 + 4 + 60)      # the runs below 60 too
        going = [r for r in out["raids"] if r["map"] == 229][0]   # still going: no raid row yet, its raiders say tonight
        self.assertEqual((going["alliance"], going["tonight"], going["last"]), (4, True, vivant.day_date(today)))
        self.assertNotIn("name", {k for r in out["raids"] for k in r} - {"name"})
        self.assertIs(v._raid_week(now + 10), out)   # read again after 5 min only

    def test_groups_of_a_side(self):
        now = 1_800_000_000
        today = vivant.sim_days(now)[0]
        v = self.make({"kind = 3": [(409, now - 86400, 20, 0), (409, now, 20, 0), (409, now + 60, 18, 0), (409, now, 0, 20)],
                       "guid > 0": [(409, 0, 58, today), (409, 1, 20, today)]})
        raid = v._raid_week(now)["raids"][0]
        self.assertEqual((raid["groups"], len(raid["nights"])), ({"alliance": 2, "horde": 1}, 2))
        alone = self.make({"kind = 3": [(469, now, 20, 0)]})._raid_week(now)["raids"][0]      # written before its raiders' rows are read
        self.assertEqual((alone["map"], alone["tonight"], alone["last"]), (469, True, vivant.day_date(today)))
        old = self.make({"kind = 3": None, "guid > 0": [(409, 0, 40, today)]})                # no table yet: None fails as the error does
        raid = old._raid_week(now)["raids"][0]
        self.assertEqual((raid["alliance"], "groups" in raid), (40, False))

    def test_planned_evenings(self):
        v = self.make({})
        plan = {"hour": 21, "raids": [{"map": 409, "bots": 10, "days": [2, 0], "open": True}, {"map": 309, "bots": 10, "days": [0, 1, 2, 3, 4, 5, 6], "open": True},
                                      {"map": 249, "bots": 0, "days": [1], "open": True}, {"map": 469, "bots": 20, "days": [1], "open": False}]}
        week = {"raids": [{"map": 409, "alliance": 10, "horde": 9, "last": None, "tonight": True, "name": "Molten Core"}], "runs60": {}, "simJoined": 0}
        out = v._raid_plan(week, plan)
        self.assertEqual([(r["map"], r["alliance"], r["days"], r["name"]) for r in out["raids"]],
                         [(409, 10, [0, 2], "Molten Core"), (309, 0, [0, 1, 2, 3, 4, 5, 6], "Zul'Gurub")])
        self.assertEqual((out["hour"], "days" in week["raids"][0]), (21, False))
        self.assertIs(v._raid_plan(week, None), week)
        self.assertEqual(len(v._raid_plan(None, plan)["raids"]), 2)

    def test_recycled(self):
        lines = {"SELECT at, level_min": [(5000, 1, 10, 4, 30), (5000, 60, 90, 8, 30)], "MAX(made)": [(20,)]}
        v = self.make(dict(lines, **{"MAX(recycled)": [("7",)], "retired >= ": [("2",)], "retired > 0": [("9",)], "tied = 1": [("4",)]}))
        v.people = (0, None)
        out = v._people(1_800_000_000)
        self.assertEqual((out["made"], out["madeDay"], out["recycled"], out["recycledDay"], out["protected"]), (30, 10, 9, 2, 4))      # two gone since the hourly line
        v = self.make(lines)                                                                    # a table without the column
        v.people = (0, None)
        out = v._people(1_800_000_000)
        self.assertEqual((out["made"], "recycled" in out), (30, False))

    def test_arena_goal(self):
        import os
        import tempfile
        with tempfile.TemporaryDirectory() as folder:
            def goal(text):
                with open(os.path.join(folder, "playerbots.conf"), "w", encoding="utf-8") as f:
                    f.write(text)
                v = self.make({})
                v.ctx = type("Ctx", (), {"config_dir": folder})()
                v.arena_goal = (0, None)
                return v._arena_goal(1_800_000_000)
            self.assertIsNone(goal("AiPlayerbot.Enabled = 1\n"))
            self.assertEqual(goal("AiPlayerbot.RandomBotArenaPct = 4\nAiPlayerbot.RandomBotArenaMaxPctOfLevel60 = 15\n"), {"pct": 4, "max60": 15})
            self.assertEqual(goal("AiPlayerbot.RandomBotArenaPct = 0\n"), {"pct": 0})
            both = "AiPlayerbot.RandomBotArenaPct = 0\nAiPlayerbot.RandomBotArenaTeam2v2Count = %s\nAiPlayerbot.RandomBotArenaTeam3v3Count = %s\n"
            self.assertEqual(goal(both % (-1, -1)), {"pct": 0})
            for teams in ((10, -1), (-1, 0), (0, 0), ("x", -1)):      # a number of teams set by hand: the share says nothing
                self.assertIsNone(goal(both % teams))
            for bad in ("nan", "inf", "-inf", "1e999"):      # a float for Python, but the page could not read the JSON
                self.assertIsNone(goal("AiPlayerbot.RandomBotArenaPct = %s\nAiPlayerbot.RandomBotArenaMaxPctOfLevel60 = 15\n" % bad))
                self.assertEqual(goal("AiPlayerbot.RandomBotArenaPct = 4\nAiPlayerbot.RandomBotArenaMaxPctOfLevel60 = %s\n" % bad), {"pct": 4})

    def test_skipped_bosses(self):
        import json
        import tempfile
        line = lambda **more: json.dumps(dict({"instance": 4, "bossesKilled": 2, "bossesTotal": 5, "result": "clear"}, **more))
        with tempfile.TemporaryDirectory() as folder:
            v = self.make({})
            v.dir = folder
            with open(folder + "/runs.jsonl", "w", encoding="utf-8") as f:
                a, b = {"entry": 3886, "name": "Razorclaw", "why": "unreachable"}, {"entry": 4279, "name": "Odo", "why": "player"}
                f.write("\n".join([line(instance=3), line(bossesSkipped=2, skipped=[a, b]),
                                   line(bossesSkipped=1, skipped=[a], bossTimeline=[{"t": 5, "entry": 4279}])]) + "\n")
            new, old = v._last_runs()
        self.assertEqual((new["bossesKilled"], new["skipped"]), (4, [{"name": "Razorclaw", "why": "unreachable"}]))   # Odo died later
        self.assertNotIn("skipped", old)

    def test_written_runs(self):
        now = 1_800_000_000
        v = self.make({"coa_world_run": [(1, now - 50, 289, 60, 60, 2, 5, 0, 0, 900, 4, 7, 0), (2, now - 20, 30, 51, 60, 0, 40, 38, 2, 1200, 0, 0, 5000)]})
        v.written = (0, None)
        out = v._written_runs(now)
        self.assertEqual((out["sim"][0]["bots"], out["sim"][0]["bossesKilled"], out["bg"][0]["winner"], out["bg"][0]["bots"]), (5, 4, "horde", 78))
        self.assertIn("at >= %d" % vivant.local_midnight(now), v.asked[-1])
        v.written, v.query = (0, None), lambda sql: (_ for _ in ()).throw(RuntimeError("no table"))
        self.assertIsNone(v._written_runs(now))

    def test_before_360(self):
        v = self.make({})
        v.query = lambda sql: (_ for _ in ()).throw(RuntimeError("no table"))
        self.assertIsNone(v._raid_week(1_800_000_000))


if __name__ == "__main__":
    unittest.main()
