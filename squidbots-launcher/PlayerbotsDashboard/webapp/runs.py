"""The day's dungeons and battlegrounds of a realm, kept across the restarts of its world.

world.json "groups" (real groups) and monde.json "dungeon_sim" and "bg_sim" (simulated ones) count from the start of the
world and list the last 8 only: a restart in the evening showed a day of 0. Each count is kept here by the "since" it
belongs to, and a day is the sum of its own; each run of the "last" lists is kept once, for two days. Only what was
written while the dashboard ran is known. No name is kept (a real group's leader is dropped)."""
import json
import os
import time

from webapp.gear import band_of

KEEP_RUNS = 48 * 3600
KEEP_DAYS = 30
MAX_RUNS = 3000
KINDS = ("real", "sim", "bg")
# What tells one finished run from another, in each list.
SAME = {"real": ("instance", "startedAt"), "sim": ("at", "dungeon", "level", "bots", "durationS"),
        "bg": ("at", "bg", "levelMin", "bots", "winner")}


def day_of(at):
    return time.strftime("%Y-%m-%d", time.localtime(at))


def passing(run):
    """A real "run" that was only somebody seen once inside (a bot left there by a restart): no time, no boss, no wipe."""
    return (run.get("endedAt") or 0) <= (run.get("startedAt") or 0) and not run.get("bossesKilled") and not run.get("wipes")


def judged(run):
    """Whether the world could tell a clear: bossesTotal is 0 when it cannot (before CoA Bots knew
    each dungeon's last boss, for most old dungeons)."""
    return bool(run.get("bossesTotal")) or run.get("result") == "clear"


class Runs:
    def __init__(self, path):
        self.path = path
        try:
            with open(path, encoding="utf-8") as handle:
                kept = json.load(handle)
        except (OSError, ValueError):
            kept = {}
        kept = kept if isinstance(kept, dict) else {}
        self.start = kept.get("start")
        self.days = kept.get("days") if isinstance(kept.get("days"), dict) else {}
        runs = kept.get("runs") if isinstance(kept.get("runs"), dict) else {}
        self.runs = {kind: [r for r in runs.get(kind) or [] if isinstance(r, dict)] for kind in KINDS}

    def note(self, now, **parts):
        """Take in the parts just read, {"today": {"since", counts...}, "last": [...]} or None."""
        changed = False
        for kind in KINDS:
            part = parts.get(kind)
            if not isinstance(part, dict):
                continue
            today = part.get("today") or {}
            since = today.get("since")
            if since:
                kept = self.days.setdefault(day_of(since), {}).setdefault(kind, {}).setdefault(str(int(since)), {})
                for key, value in today.items():
                    if key != "since" and isinstance(value, (int, float)) and value > kept.get(key, -1):
                        kept[key] = value
                        changed = True
            known = {tuple(r.get(k) for k in SAME[kind]) for r in self.runs[kind]}
            for run in part.get("last") or []:
                mark = tuple(run.get(k) for k in SAME[kind])
                if mark in known or self._at(kind, run) < now - KEEP_RUNS:
                    continue
                known.add(mark)
                self.runs[kind].append({k: v for k, v in run.items() if k != "leader"})
                changed = True
        if changed:
            self.start = self.start or int(now)
            for kind in KINDS:
                self.runs[kind] = sorted((r for r in self.runs[kind] if self._at(kind, r) >= now - KEEP_RUNS),
                                         key=lambda r: self._at(kind, r))[-MAX_RUNS:]
            for day in sorted(self.days)[:-KEEP_DAYS]:
                del self.days[day]
            self._save()

    @staticmethod
    def _at(kind, run):
        return run.get("endedAt" if kind == "real" else "at") or 0

    def _save(self):
        try:
            tmp = self.path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as handle:
                json.dump({"start": self.start, "days": self.days, "runs": self.runs}, handle, separators=(",", ":"))
            os.replace(tmp, self.path)
        except OSError:
            pass

    def of_today(self, kind, now):
        """The runs of `kind` that ended today, oldest first, those of passing() aside."""
        day = day_of(now)
        return [r for r in self.runs[kind] if day_of(self._at(kind, r)) == day and not (kind == "real" and passing(r))]

    def today(self, now, sim_joined=0, written=None):
        """The day's figures for the page. sim_joined: how many times a bot finished a simulated dungeon today, from the
        database; five a group at most, so it gives the least number of runs when the dashboard missed some.
        written: {"sim": [runs], "bg": [runs]} of today from CoA World's own table (coa_world_run), which misses none; it
        wins as soon as it knows as many (it may have started in the middle of the day)."""
        ended = {kind: self.of_today(kind, now) for kind in KINDS}
        day = self.days.get(day_of(now)) or {}
        out = {"tallied": self.start}
        for kind in KINDS:
            total = {}
            for counts in (day.get(kind) or {}).values():
                for key, value in counts.items():
                    total[key] = total.get(key, 0) + value
            out[kind] = total
        for kind, count, sums in (("sim", "runs", {"bossKills": "bossesKilled", "items": "items"}), ("bg", "matches", {"honor": "honor"})):
            rows = (written or {}).get(kind) or []
            if rows and len(rows) >= max(out[kind].get(count, 0), len(ended[kind])):
                ended[kind] = rows
                out[kind].update({key: sum(r.get(field) or 0 for r in rows) for key, field in sums.items()}, **{count: len(rows)})
                if kind == "bg":
                    out[kind].update(allianceWins=sum(r["winner"] == "alliance" for r in rows), hordeWins=sum(r["winner"] == "horde" for r in rows))
        real = out["real"]
        starts = [int(s) for s in day.get("real") or {}]
        if real:
            aside = sum(1 for r in self.runs["real"] if passing(r) and starts and (r.get("startedAt") or 0) >= min(starts)
                        and day_of(r["startedAt"]) == day_of(now))
            # The world leaves out of its day a run begun before midnight; it counts here, on the day it ended.
            real["runs"] = max(0, real.get("runs", 0) - aside, len(ended["real"]))
            real["cleared"] = max(real.get("cleared", 0), sum(r.get("result") == "clear" for r in ended["real"]))
            real["judged"] = max(real["cleared"], sum(map(judged, ended["real"])))
        least = -(-int(sim_joined or 0) // 5)
        if least > out["sim"].get("runs", 0):
            out["sim"].update(runs=least, atLeast=True)
        out["byDungeon"] = self._by_dungeon(ended)
        out["byBand"] = self._by_band(ended)
        kinds = {}
        for run in ended["bg"]:
            row = kinds.setdefault(run.get("bg"), {"bg": run.get("bg"), "bgName": run.get("bgName"), "matches": 0, "alliance": 0, "horde": 0})
            row["matches"] += 1
            if run.get("winner") in ("alliance", "horde"):
                row[run["winner"]] += 1
        out["byBg"] = sorted(kinds.values(), key=lambda r: (-r["matches"], str(r["bgName"])))
        return out

    @staticmethod
    def _by_dungeon(ended):
        rows = {}
        for kind in ("real", "sim"):
            for run in ended[kind]:
                key = run.get("map") if kind == "real" else run.get("dungeon")
                row = rows.setdefault(key, {"map": key, "dungeonName": run.get("dungeonName"), "runs": 0, "cleared": 0, "judged": 0, "wipes": 0, "sim": 0, "times": []})
                if kind == "sim":
                    row["sim"] += 1
                    continue
                row["runs"] += 1
                row["judged"] += judged(run)
                row["wipes"] += run.get("wipes") or 0
                if run.get("result") == "clear":
                    row["cleared"] += 1
                    row["times"].append(run["endedAt"] - run["startedAt"])
        for row in rows.values():
            times = sorted(row.pop("times"))
            row["medianS"], row["bestS"] = (times[len(times) // 2], times[0]) if times else (None, None)
        return sorted(rows.values(), key=lambda r: (-r["runs"], -r["sim"], str(r["dungeonName"])))

    @staticmethod
    def _by_band(ended):
        rows = {}
        for kind in ("real", "sim"):
            for run in ended[kind]:
                if not (run.get("level") or 0) > 0:
                    continue
                band = band_of(run["level"])
                row = rows.setdefault(band, {"band": band, "runs": 0, "cleared": 0, "judged": 0, "wipes": 0, "sim": 0})
                if kind == "sim":
                    row["sim"] += 1
                else:
                    row["runs"] += 1
                    row["cleared"] += run.get("result") == "clear"
                    row["judged"] += judged(run)
                    row["wipes"] += run.get("wipes") or 0
        return [rows[k] for k in sorted(rows)]
