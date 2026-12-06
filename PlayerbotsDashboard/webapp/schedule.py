"""Planned restarts: per realm, the days and the hour the world restarts, and how long before the players are warned.

The restart itself is the GM page's own (webapp/countdown.py): at the hour minus the warning, the countdown begins, the
players are told, a GM can still cancel it. Kept in data/schedule.json. A moment missed (the dashboard was stopped, the
world was down) is skipped, never caught up later: a restart in the middle of the evening is worse than none.
"""
import datetime
import json
import os
import re
import threading
import time

from webapp import countdown

TIME = re.compile(r"^([01][0-9]|2[0-3]):([0-5][0-9])$")
LATE = 120                  # seconds after its moment a countdown may still begin


class Schedule:
    def __init__(self, path, clock=time.time):
        self.path, self.clock, self.lock = path, clock, threading.Lock()
        try:
            with open(path, encoding="utf-8") as handle:
                self.plans = json.load(handle)
            if not isinstance(self.plans, dict):
                self.plans = {}
        except (OSError, ValueError):
            self.plans = {}

    def _save(self):
        os.makedirs(os.path.dirname(self.path) or ".", exist_ok=True)
        temporary = self.path + ".tmp"
        with open(temporary, "w", encoding="utf-8") as handle:
            json.dump(self.plans, handle, indent=1)
        os.replace(temporary, self.path)

    def get(self, key):
        plan = self.plans.get(key)
        if not plan:
            return None
        return dict(plan, next=self.next(key))

    def set(self, key, body):
        """From the GM page: {on, time "HH:MM", days [0-6, Monday 0], warn minutes}. ValueError when it does not fit."""
        found = TIME.match(str(body.get("time") or ""))
        if not found:
            raise ValueError("The hour is HH:MM, 00:00 to 23:59.")
        days = body.get("days")
        if not isinstance(days, list) or not days or any(not isinstance(d, int) or isinstance(d, bool) or not 0 <= d <= 6 for d in days):
            raise ValueError("Pick at least one day.")
        warn = body.get("warn")
        if warn not in countdown.DELAYS or isinstance(warn, bool):
            raise ValueError("Pick a warning in the list.")
        with self.lock:
            old = self.plans.get(key) or {}
            self.plans[key] = {"on": body.get("on") is True, "time": found.group(0), "days": sorted(set(days)), "warn": warn,
                               "fired": old.get("fired", 0)}
            self._save()
        return self.get(key)

    def _moments(self, plan, now):
        """The restart moments of the plan around `now` (yesterday to a week ahead), in local time."""
        hour, minute = map(int, plan["time"].split(":"))
        today = datetime.datetime.fromtimestamp(now).replace(hour=hour, minute=minute, second=0, microsecond=0)
        for shift in range(-1, 8):
            moment = today + datetime.timedelta(days=shift)
            if moment.weekday() in plan["days"]:
                yield moment.timestamp()

    def next(self, key, now=None):
        """When the next planned restart happens (the world goes down), or None."""
        plan, now = self.plans.get(key), self.clock() if now is None else now
        if not plan or not plan.get("on"):
            return None
        return next((round(m) for m in self._moments(plan, now) if m - plan["warn"] * 60 > now - LATE and m > plan.get("fired", 0)), None)

    def due(self, key):
        """The planned restart whose countdown begins now, marked as done whatever comes of it; None when there is none."""
        with self.lock:
            plan, now = self.plans.get(key), self.clock()
            if not plan or not plan.get("on"):
                return None
            for moment in self._moments(plan, now):
                begins = moment - plan["warn"] * 60
                if begins <= now < begins + LATE and moment > plan.get("fired", 0):
                    plan["fired"] = moment
                    self._save()
                    return {"moment": round(moment), "warn": plan["warn"]}
            return None
