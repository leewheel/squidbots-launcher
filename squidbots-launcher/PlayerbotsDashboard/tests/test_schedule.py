"""Planned restarts: what may be saved, when the countdown begins, a missed moment is skipped."""
import datetime
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from webapp import schedule  # noqa: E402


def at(day, hour, minute=0, second=0):
    """A Monday 2026-12-07 based local time: day 0 is that Monday."""
    return (datetime.datetime(2026, 12, 7, hour, minute, second) + datetime.timedelta(days=day)).timestamp()


class ScheduleTest(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.folder.name, "data", "schedule.json")
        self.now = at(0, 3)
        self.plan = schedule.Schedule(self.path, clock=lambda: self.now)

    def tearDown(self):
        self.folder.cleanup()

    def test_refused_plans(self):
        for body in ({"time": "25:00", "days": [0], "warn": 5}, {"time": "5:00", "days": [0], "warn": 5},
                     {"time": "05:00", "days": [], "warn": 5}, {"time": "05:00", "days": [7], "warn": 5},
                     {"time": "05:00", "days": [True], "warn": 5}, {"time": "05:00", "days": [0], "warn": 3}):
            with self.assertRaises(ValueError, msg=body):
                self.plan.set("coa", body)
        self.assertIsNone(self.plan.get("coa"))

    def test_countdown_begins_at_the_hour_minus_the_warning(self):
        self.plan.set("coa", {"on": True, "time": "05:00", "days": [0, 1, 2, 3, 4, 5, 6], "warn": 10})
        self.assertEqual(self.plan.next("coa"), round(at(0, 5)))
        self.now = at(0, 4, 49, 50)
        self.assertIsNone(self.plan.due("coa"))
        self.now = at(0, 4, 50, 5)
        self.assertEqual(self.plan.due("coa"), {"moment": round(at(0, 5)), "warn": 10})
        self.assertIsNone(self.plan.due("coa"))                          # once only
        self.assertEqual(self.plan.next("coa"), round(at(1, 5)))
        again = schedule.Schedule(self.path, clock=lambda: self.now)      # kept across a dashboard restart
        self.assertIsNone(again.due("coa"))

    def test_missed_moment_is_skipped(self):
        self.plan.set("coa", {"on": True, "time": "05:00", "days": [0], "warn": 5})
        self.now = at(0, 4, 58)                                           # the dashboard was down at 04:55
        self.assertIsNone(self.plan.due("coa"))
        self.assertEqual(self.plan.next("coa"), round(at(7, 5)))

    def test_only_the_days_asked(self):
        self.plan.set("coa", {"on": True, "time": "05:00", "days": [6], "warn": 0})   # Sundays
        self.assertEqual(self.plan.next("coa"), round(at(6, 5)))
        self.now = at(6, 5, 0, 1)
        self.assertEqual(self.plan.due("coa")["warn"], 0)

    def test_off_never_fires(self):
        self.plan.set("coa", {"on": False, "time": "03:00", "days": [0], "warn": 0})
        self.assertIsNone(self.plan.due("coa"))
        self.assertIsNone(self.plan.next("coa"))
        self.assertFalse(self.plan.get("coa")["on"])


if __name__ == "__main__":
    unittest.main()
