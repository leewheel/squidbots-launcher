"""What players send from the game, for the GM page, read only:

- the CoA bug-report window: the worldserver writes each report as BugReport/reports/<key>.report ("COABUG1", the title,
  the text), and the repack's relay (BugReport/relay.py) sends it on and writes <key>.status ("created|<issue>",
  "queued", "failed"...) beside it, its deliveries in relay.sqlite3. The spool folder is the one coa_bugreport.conf names;
- the game's own "Report a bug / a suggestion" window: the characters database's bugreport table;
- the survey a player fills in when a GM closes a ticket: gm_survey and gm_subsurvey.

Nothing here writes anything, sends anything or follows a link: the page shows the issue's number, the relay sent it.
"""
import glob
import os
import re
import sqlite3
import time

KEY = re.compile(r"[1-9][0-9]{0,9}-[0-9a-f]{16,48}")
MOST = 50


def _hex(value):
    return bytes.fromhex(value or "").decode("utf-8", "replace").strip()


class Reports:
    def __init__(self, root, query, keep=30):
        self.root, self.query, self.keep, self.kept = root, query, keep, {}

    # ---- the CoA bug-report window
    def spool(self):
        """The folder coa_bugreport.conf names, else the repack's BugReport/reports."""
        conf = os.path.join(self.root or "", "Core", "configs", "modules", "coa_bugreport.conf")
        try:
            with open(conf, encoding="utf-8", errors="replace") as handle:
                for line in handle:
                    found = re.match(r'\s*CoABugReport\.SpoolDirectory\s*=\s*"?([^"\r\n]+)"?', line)
                    if found:
                        return os.path.normpath(found.group(1).strip())
        except OSError:
            pass
        return os.path.join(self.root or "", "BugReport", "reports")

    def issues_url(self):
        """The relay's own address for an issue (its WEB line), or "": the page then shows the number alone."""
        try:
            with open(os.path.join(self.root or "", "BugReport", "relay.py"), encoding="utf-8", errors="replace") as handle:
                text = handle.read(8192)
        except OSError:
            return ""
        repository = re.search(r'^REPOSITORY\s*=\s*"([\w.-]+/[\w.-]+)"', text, re.M)
        return "https://github.com/%s/issues/" % repository.group(1) if repository else ""

    def game(self):
        """The bug-report window's reports, newest first: their title and text while the file is there, their state."""
        folder, found = self.spool(), {}
        for path in glob.glob(os.path.join(glob.escape(folder), "*.report")):
            key = os.path.splitext(os.path.basename(path))[0]
            if not KEY.fullmatch(key):
                continue
            try:
                with open(path, "rb") as handle:
                    text = handle.read(16000).decode("utf-8", "replace").replace("\r\n", "\n")
                at = os.path.getmtime(path)
            except OSError:
                continue
            title, _, body = text[8:].partition("\n") if text.startswith("COABUG1\n") else ("", "", text)
            found[key] = {"key": key, "title": title.strip()[:200], "text": body.strip()[:2000], "at": round(at), "state": "queued", "issue": None}
        try:
            base = sqlite3.connect("file:%s?mode=ro" % os.path.join(folder, "relay.sqlite3").replace("\\", "/"), uri=True, timeout=2)
            try:
                rows = base.execute("SELECT key, state, number, attempted FROM deliveries ORDER BY attempted DESC LIMIT 200").fetchall()
            finally:
                base.close()
        except sqlite3.Error:
            rows = []
        for key, state, number, attempted in rows:
            row = found.setdefault(key, {"key": key, "title": "", "text": "", "at": round(attempted or 0), "state": state, "issue": None})
            row["state"], row["issue"] = state, number
        for key, row in found.items():
            try:
                with open(os.path.join(folder, key + ".status"), encoding="ascii", errors="replace") as handle:
                    said = handle.read(64).strip()
            except OSError:
                continue
            state, _, number = said.partition("|")
            row["state"] = state or row["state"]
            if number.isdigit():
                row["issue"] = int(number)
        return sorted(found.values(), key=lambda r: -r["at"])[:MOST]

    # ---- the game's own windows, in the characters database
    def _has(self, db, table):
        return bool(self.query("SELECT 1 FROM information_schema.tables WHERE table_schema = '%s' AND table_name = '%s'" % (db, table)))

    def bugs(self, ctx):
        """The "Report a bug / a suggestion" window: newest first."""
        db = ctx.db["characters"]
        if not self._has(db, "bugreport"):
            return []
        return [{"id": int(i), "kind": _hex(kind), "text": _hex(text)[:2000], "open": state != "0", "comment": _hex(comment)[:500]}
                for i, kind, text, state, comment in self.query(
                    "SELECT id, HEX(type), HEX(content), State, HEX(IFNULL(Comment, '')) FROM %s.bugreport ORDER BY id DESC LIMIT %d" % (db, MOST))]

    def surveys(self, ctx):
        """What players said of a closed ticket: newest first, with the character's name and each answer."""
        db = ctx.db["characters"]
        if not self._has(db, "gm_survey"):
            return []
        rows = self.query(
            "SELECT s.surveyId, IFNULL(HEX(c.name), ''), s.mainSurvey, HEX(s.comment), s.createTime FROM {c}.gm_survey s "
            "LEFT JOIN {c}.characters c ON c.guid = s.guid ORDER BY s.surveyId DESC LIMIT {n}".format(c=db, n=MOST))
        answers = {}
        if rows:
            for survey, question, answer, comment in self.query(
                    "SELECT surveyId, questionId, answer, HEX(answerComment) FROM %s.gm_subsurvey WHERE surveyId IN (%s) "
                    "ORDER BY surveyId, questionId" % (db, ",".join(str(int(r[0])) for r in rows))):
                answers.setdefault(survey, []).append({"question": int(question), "answer": int(answer), "comment": _hex(comment)[:500]})
        return [{"id": int(i), "name": _hex(name), "survey": int(main), "comment": _hex(comment)[:2000], "at": int(at or 0),
                 "answers": answers.get(i, [])} for i, name, main, comment, at in rows]

    def overview(self, ctx, spool=True):
        """The three, each on its own: one that cannot be read leaves the others. The spool is the repack's CoA realm's."""
        key = (ctx.realm.key, spool)
        if key in self.kept and time.time() - self.kept[key]["at"] < self.keep:     # the GM page asks every 10 s
            return self.kept[key]
        out = {"issues": self.issues_url() if spool else "", "at": round(time.time())}
        for name, read in (("game", self.game if spool else list), ("bugs", lambda: self.bugs(ctx)), ("surveys", lambda: self.surveys(ctx))):
            try:
                out[name] = read()
            except Exception as error:  # noqa: BLE001  shown on the page, the rest still is
                out[name], out.setdefault("errors", {})[name] = [], (str(error).splitlines() or [""])[0][:200]
        self.kept[key] = out
        return out
