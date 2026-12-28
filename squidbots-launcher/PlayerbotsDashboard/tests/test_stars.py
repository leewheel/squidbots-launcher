"""The PvP stars of 3.7.0: most battlegrounds won, best arena ratings, title and PvP pieces worn."""
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from webapp import access, armory  # noqa: E402


class Titles:
    rows = {42: (42, 0, "Gladiator %s", 29)}

    def text(self, key, field):
        return self.rows[key][field]


class Dbc:
    def __getitem__(self, name):
        return Titles()

    def get(self, name, key, field, default=0):
        return {(1, 1): 100, (2, 2): 50}.get((key, field), default)


def sheet(answers):
    one = armory.Armory.__new__(armory.Armory)
    one.chars, one.world, one.dbc, one.titles = "c", "w", Dbc(), None

    def query(sql):
        for word, rows in answers:
            if word in sql:
                if isinstance(rows, Exception):
                    raise rows
                return rows
        raise AssertionError(sql)
    one.query = query
    return one


class StarsTest(unittest.TestCase):
    def test_battlegrounds_and_arena(self):
        one = sheet([("pvpstats_players", [("7", "9", "6", "31")]),
                     ("arena_team_member", [("7", "5", "1800", "20", "12"), ("8", "2", "1700", "9", "5"), ("8", "9", "1", "1", "1")])])
        self.assertEqual(one._fighters(), {"bg": [{"guid": 7, "value": 6, "games": 9, "kills": 31}],
                                           "1v1": [{"guid": 7, "value": 1800, "games": 20, "wins": 12}],
                                           "2v2": [{"guid": 8, "value": 1700, "games": 9, "wins": 5}]})

    def test_a_table_missing_leaves_its_list_out(self):
        one = sheet([("pvpstats_players", RuntimeError("no table")), ("arena_team_member", [])])
        self.assertEqual(one._fighters(), {})

    def test_title_and_pieces(self):
        one = sheet([("chosenTitle", [("7", "Ann Bot", "29"), ("8", "Bob Bot", "0")]),
                     ("item_instance", [("7", "10"), ("7", "11"), ("8", "11"), ("8", "12")]),
                     ("npc_vendor", [("10", "1", "0"), ("11", "2", "0"), ("12", "3", "0")])])
        self.assertEqual(one._marks([7, 8]), {7: {"title": "Gladiator Ann Bot", "honorPieces": 1, "conquestPieces": 1},
                                              8: {"honorPieces": 0, "conquestPieces": 1}})
        self.assertEqual(one._marks([]), {})

    def test_visitors(self):
        rows = [{"name": "A", "bot": False, "value": 5, "title": "Gladiator A", "money": 3}, {"name": "B", "bot": True, "value": 4, "games": 6}]
        top = {"at": 1, "every": 300, "unit": "points", "itemLevel": {}, "achievements": {},
               "pvp": {"bg": {"all": rows, "players": rows[:1], "bots": rows[1:]}}}
        shown = access.public_armory(top)["pvp"]["bg"]
        self.assertEqual(shown["all"][0], {"name": "A", "bot": False, "value": 5, "title": "Gladiator A"})
        hidden = access.public_armory(top, players=False)["pvp"]["bg"]
        self.assertEqual(([c["name"] for c in hidden["all"]], hidden["players"]), (["B"], []))


if __name__ == "__main__":
    unittest.main()
