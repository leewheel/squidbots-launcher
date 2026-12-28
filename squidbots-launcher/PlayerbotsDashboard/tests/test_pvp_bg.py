"""Battlegrounds of the PvP page: every type the core writes in pvpstats_battlegrounds has its line and its objectives."""
import os
import re
import sys
import unittest

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(HERE, "tools"))
import pvp_build  # noqa: E402


def joueur(gagne, race, kb, attr):
    return {"gagne": gagne, "race": race, "classe": "Warrior", "kb": kb, "morts": 1, "attr": attr, "guid": 1}


class BattlegroundTypes(unittest.TestCase):
    def test_akhen_is_a_capture_the_flag_like_warsong(self):
        self.assertEqual(pvp_build.BG_TYPES[836], "akhen")
        self.assertEqual(pvp_build.BG_OBJECTIFS["akhen"], pvp_build.BG_OBJECTIFS["warsong"])

    def test_eye_of_the_storm(self):
        self.assertEqual(pvp_build.BG_TYPES[7], "oeil")
        self.assertEqual(pvp_build.BG_OBJECTIFS["oeil"], [("captures", 1)])

    def test_winter_versions_count_in_the_line_they_copy(self):
        # the core writes GetBgTypeID(true): 34 / 35 for a winter game, never 3 / 2
        self.assertEqual(pvp_build.BG_TYPES[34], "arathi")
        self.assertEqual(pvp_build.BG_TYPES[35], "warsong")
        self.assertEqual(pvp_build.BG_CLES, ["warsong", "arathi", "alterac", "akhen", "oeil"])

    def test_keys_are_vocabulary(self):
        for cle in pvp_build.BG_TYPES.values():
            self.assertRegex(cle, r"^[a-z0-9_]+$")
            self.assertIn(cle, pvp_build.BG_OBJECTIFS)

    def test_akhen_game_counts_flags_per_side(self):
        # one Akhen game won by the Alliance (winner_faction 1): attr_1 flags captured, attr_2 flags returned
        parties = [(10, 1, 836, "2026-12-19 22:00:00")]
        joueurs = {10: [joueur(True, 1, 4, [2, 1, 0, 0, 0]), joueur(True, 3, 1, [1, 0, 0, 0, 0]),
                        joueur(False, 2, 3, [0, 2, 0, 0, 0])]}
        b = pvp_build.bilan_bg(parties, joueurs, "akhen")
        self.assertEqual(b["parties"], 1)
        self.assertEqual(b["coups_fatals"], {"alliance": 5, "horde": 3})
        obj = {o["cle"]: o for o in b["objectifs"]}
        self.assertEqual((obj["captures"]["alliance"], obj["captures"]["horde"]), (3, 0))
        self.assertEqual((obj["drapeaux_rendus"]["alliance"], obj["drapeaux_rendus"]["horde"]), (1, 2))

    def test_winter_game_lands_in_its_line(self):
        parties = [(1, 1, 2, "2026-12-20 10:00:00"), (2, 0, 35, "2026-12-20 11:00:00"), (3, 1, 34, "2026-12-20 12:00:00"),
                   (4, 0, 836, "2026-12-20 13:00:00")]
        joueurs = {i: [joueur(True, 1, 1, [1, 0, 0, 0, 0])] for i in range(1, 5)}
        b = pvp_build.bilan_par_type(parties, joueurs)
        self.assertEqual(sorted(b), sorted(pvp_build.BG_CLES))
        self.assertEqual({k: v["parties"] for k, v in b.items()},
                         {"warsong": 2, "arathi": 1, "alterac": 0, "akhen": 1, "oeil": 0})
        self.assertEqual({k: v["hiver"] for k, v in b.items()},
                         {"warsong": 1, "arathi": 1, "alterac": 0, "akhen": 0, "oeil": 0})

    def test_a_type_without_a_name_here_has_its_line(self):
        b = pvp_build.bilan_par_type([(1, 1, 30, 4), (2, 0, 2, 1)], {1: [joueur(True, 1, 1, [0] * 5)]})
        self.assertEqual((b["type_30"]["parties"], b["type_30"]["type"], b["warsong"]["parties"]), (4, 30, 1))
        self.assertEqual(b["type_30"]["objectifs"], [])

    def test_zero_game_line(self):
        b = pvp_build.bilan_bg([], {}, "akhen")
        self.assertEqual(b["parties"], 0)
        self.assertEqual([o["total"] for o in b["objectifs"]], [0, 0])

    def test_page_has_a_line_and_both_labels_for_each_type(self):
        with open(os.path.join(HERE, "static", "dashboard.js"), encoding="utf-8") as f:
            js = f.read()
        lignes = re.search(r"const bgKeys = \[([^\]]*)\]", js).group(1)
        for cle in pvp_build.BG_CLES:
            self.assertIn('"%s"' % cle, lignes)
            self.assertGreaterEqual(len(re.findall(r"\b%s: \"" % cle, js)), 2, cle)  # 本服另有中文词表   # English and French


if __name__ == "__main__":
    unittest.main()
