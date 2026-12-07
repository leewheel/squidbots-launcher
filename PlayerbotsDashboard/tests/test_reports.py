"""Reports from the game: the bug-report window's spool, the bugreport table, the ticket surveys."""
import os
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from webapp import reports  # noqa: E402

KEY = "12-0123456789abcdef0123"


def hexed(text):
    return text.encode("utf-8").hex().upper()


class Ctx:
    realm = type("R", (), {"key": "coa"})()
    db = {"characters": "acore_characters"}


class ReportsTest(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.root = self.folder.name
        self.spool = os.path.join(self.root, "BugReport", "reports")
        os.makedirs(self.spool)

    def tearDown(self):
        self.folder.cleanup()

    def write(self, name, data, mode="w"):
        with open(os.path.join(self.spool, name), mode, encoding=None if "b" in mode else "utf-8") as handle:
            handle.write(data)

    def test_spool_reports_with_their_state(self):
        self.write(KEY + ".report", b"COABUG1\r\nQuest stuck\r\nThe NPC does not answer.\r\n", "wb")
        self.write(KEY + ".status", "created|42\n")
        self.write("not-a-key.report", "COABUG1\nx\ny")
        base = sqlite3.connect(os.path.join(self.spool, "relay.sqlite3"))
        base.execute("CREATE TABLE deliveries (key TEXT PRIMARY KEY, digest TEXT, marker TEXT, state TEXT, number INTEGER, attempted REAL, next_try REAL)")
        base.execute("INSERT INTO deliveries VALUES ('7-fedcba9876543210fedc', 'd', 'm', 'failed', NULL, 100, 0)")
        base.commit()
        base.close()
        found = reports.Reports(self.root, lambda q: []).game()
        self.assertEqual([r["key"] for r in found], [KEY, "7-fedcba9876543210fedc"])
        self.assertEqual((found[0]["title"], found[0]["text"], found[0]["state"], found[0]["issue"]),
                         ("Quest stuck", "The NPC does not answer.", "created", 42))
        self.assertEqual((found[1]["title"], found[1]["state"]), ("", "failed"))

    def test_spool_from_the_module_config(self):
        other = os.path.join(self.root, "elsewhere")
        os.makedirs(other)
        os.makedirs(os.path.join(self.root, "Core", "configs", "modules"))
        with open(os.path.join(self.root, "Core", "configs", "modules", "coa_bugreport.conf"), "w") as handle:
            handle.write('# comment\nCoABugReport.SpoolDirectory = "%s"\n' % other.replace("\\", "/"))
        self.assertEqual(os.path.normcase(reports.Reports(self.root, None).spool()), os.path.normcase(other))

    def test_no_spool_no_report(self):
        self.assertEqual(reports.Reports(os.path.join(self.root, "none"), None).game(), [])

    def test_database_windows(self):
        def query(sql):
            if "information_schema" in sql:
                return [["1"]]
            if "FROM acore_characters.bugreport" in sql:
                return [["3", hexed("Suggestion"), hexed("More mounts\nplease"), "1", ""]]
            if "gm_subsurvey" in sql:
                return [["9", "1", "4", hexed("")]]
            if "gm_survey" in sql:
                return [["9", hexed("Aléa"), "2", hexed("Quick answer, thanks"), "1700000000"]]
            raise AssertionError(sql)
        got = reports.Reports(self.root, query).overview(Ctx())
        self.assertEqual(got["bugs"], [{"id": 3, "kind": "Suggestion", "text": "More mounts\nplease", "open": True, "comment": "", "closed": None}])
        self.assertEqual(got["surveys"][0]["name"], "Aléa")
        self.assertEqual(got["surveys"][0]["answers"], [{"question": 1, "answer": 4, "comment": ""}])
        self.assertNotIn("errors", got)

    def test_staff_close_and_reopen(self):
        """A report the staff closed (05/12): a mark of the dashboard's own, per realm, kept across reads."""
        def query(sql):
            if "information_schema" in sql:
                return [["1"]]
            if "bugreport" in sql:
                return [["3", hexed("Bug"), hexed("Stuck"), "1", ""]]
            return []
        path = os.path.join(self.root, "data", "reports-closed.json")
        rep = reports.Reports(self.root, query, closed=path)
        self.assertEqual(rep.mark("coa", "bugs", "3", "MODO"), "3")
        closed = rep.overview(Ctx())["bugs"][0]["closed"]
        self.assertEqual(closed["by"], "MODO")
        self.assertIsNone(reports.Reports(self.root, query, closed=path).overview(
            type("C", (), {"realm": type("R", (), {"key": "other"})(), "db": Ctx.db})())["bugs"][0]["closed"])
        rep.mark("coa", "bugs", 3, "MODO", close=False)
        self.assertIsNone(rep.overview(Ctx())["bugs"][0]["closed"])           # the cache keeps the rows, not the marks
        rep.mark("coa", "game", KEY, "MODO")
        for kind, bad in (("game", "../x"), ("bugs", "-1"), ("bugs", "1; DROP"), ("tickets", "1"), ("surveys", "")):
            with self.assertRaises(ValueError):
                rep.mark("coa", kind, bad, "MODO")

    def test_one_source_failing_leaves_the_others(self):
        def query(sql):
            if "bugreport" in sql:
                raise RuntimeError("Table 'bugreport' is broken\nmore")
            return []
        got = reports.Reports(self.root, query).overview(Ctx())
        self.assertEqual(got["errors"], {"bugs": "Table 'bugreport' is broken"})
        self.assertEqual(got["surveys"], [])

    def test_issue_address_from_the_relay(self):
        with open(os.path.join(self.root, "BugReport", "relay.py"), "w") as handle:
            handle.write('REPOSITORY = "someone/some-core"\nAPI_KEY = "never read"\n')
        self.assertEqual(reports.Reports(self.root, None).issues_url(), "https://github.com/someone/some-core/issues/")


if __name__ == "__main__":
    unittest.main()
