"""Restart or stop a realm after a countdown announced in the game, which can be cancelled until its end.

The stop command leaves only at the end of the countdown: sent earlier, the core would add its own alerts. One program
starts the world again after a restart: the launcher or a service or, when dashboard.json says so and none of them did
within a minute, this dashboard.
"""
import threading
import time

from . import ra

DELAYS = (0, 1, 2, 5, 10, 20)                                      # minutes offered
MARKS = (1200, 600, 300, 120, 90, 60, 30, 15, 10, 5)               # seconds before the end: an alert
SOONEST = 10                                                       # "now" still leaves this many seconds


def in_words(seconds, french):
    if seconds >= 60 and seconds % 60 == 0:
        count, unit = seconds // 60, "minute"
    else:
        count, unit = seconds, "seconde" if french else "second"
    return "%d %s%s" % (count, unit, "" if count == 1 else "s")


def alert(kind, realm, seconds, french):
    """What every player reads; 0 seconds: it happens now."""
    if french:
        what = "redémarre" if kind == "restart" else "s'arrête"
        return "%s %s %s." % (realm, what, "dans " + in_words(seconds, True) if seconds else "maintenant")
    what = "restarts" if kind == "restart" else "stops"
    return "%s %s %s." % (realm, what, "in " + in_words(seconds, False) if seconds else "now")


def cancelled(kind, realm, french):
    if french:
        return "%s : %s annulé." % (realm, "redémarrage" if kind == "restart" else "arrêt")
    return "%s: the %s is cancelled." % (realm, "restart" if kind == "restart" else "stop")


class Countdown:
    """One realm's. `console(line)` runs a command of the world, `world()` gives its process id (0 when it is gone),
    `start()` starts it again and gives (done, text), None when another program does; `note(done, text)` writes the journal."""

    def __init__(self, realm, console, world, start, note, clock=time.time, patience=60):
        self.realm, self.console, self.world, self.start_world, self.note = realm, console, world, start, note
        self.clock, self.patience = clock, patience
        self.lock, self.stop = threading.Lock(), threading.Event()
        self.kind, self.phase, self.ends, self.french = None, None, 0, False

    def state(self):
        with self.lock:
            if not self.phase:
                return None
            return {"kind": self.kind, "phase": self.phase, "left": max(0, round(self.ends - self.clock()))}

    def say(self, text):
        self.console(".announce " + text)
        self.console(".notify " + text)

    def begin(self, kind, minutes, french):
        if minutes not in DELAYS:
            raise ValueError("Pick one of the delays in the list.")
        with self.lock:
            if self.phase:
                raise ValueError("A restart or a stop is already under way.")
            total = minutes * 60 or SOONEST
            self.kind, self.phase, self.french = kind, "countdown", french
            self.ends = self.clock() + total
            self.stop = threading.Event()
        try:
            self.say(alert(kind, self.realm, total, french))          # an unreachable console is said at once
        except ra.RaError:
            with self.lock:
                self.phase = None
            raise
        threading.Thread(target=self._run, args=(total, self.stop), daemon=True).start()
        return alert(kind, self.realm, total, french)

    def cancel(self):
        with self.lock:
            if self.phase != "countdown":
                raise ValueError("There is no countdown to cancel." if not self.phase else "Too late: the world is already stopping.")
            self.phase, kind, french = None, self.kind, self.french
            self.stop.set()
        text = cancelled(kind, self.realm, french)
        self.say(text)
        return text

    def _run(self, total, stop):
        try:
            for mark in [m for m in MARKS if m < total] + [0]:
                if stop.wait(max(0, self.ends - mark - self.clock())):
                    return
                if mark:
                    try:
                        self.say(alert(self.kind, self.realm, mark, self.french))
                    except ra.RaError:
                        pass                                # one alert lost: the next ones, and the end, still count
            with self.lock:
                if stop.is_set():
                    return
                self.phase = "stopping"
            self._finish()
        except Exception as error:  # noqa: BLE001  the journal says what went wrong
            self.note(False, str(error))
        finally:
            with self.lock:
                if not stop.is_set():
                    self.phase = None

    def _finish(self):
        restart, before = self.kind == "restart", self.world()
        try:
            self.say(alert(self.kind, self.realm, 0, self.french))
        except ra.RaError:
            pass
        self.console("server restart 1s" if restart else "server shutdown 1s 0")
        if not self._until(lambda: self.world() != before, 600):
            self.note(False, "The world is still running 10 minutes after the command.")
            return
        if not restart or not self.start_world:
            self.note(True, "The world is stopped." + (" It is not this dashboard that starts it again." if restart else ""))
            return
        with self.lock:
            self.phase = "starting"
        # The launcher looks every 20 seconds and goes first: this dashboard is only the fallback.
        if self._until(self.world, self.patience):
            self.note(True, "The world is starting again.")
        else:
            self.note(*self.start_world())

    @staticmethod
    def _until(test, seconds):
        until = time.monotonic() + seconds
        while time.monotonic() < until:
            if test():
                return True
            time.sleep(min(2, seconds / 10))
        return bool(test())
