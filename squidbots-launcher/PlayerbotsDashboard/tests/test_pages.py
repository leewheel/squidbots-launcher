"""What each page carries: View as and this machine's tools never reach the public site or the shared page."""
import ast
import datetime
import glob
import inspect
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import textwrap
import threading
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import squidbots  # noqa: E402
from webapp import access, accounts, minds  # noqa: E402


def page(files):
    text = files["index.html"]
    return text.decode("utf-8") if isinstance(text, bytes) else text


# What a visitor is never told: an option, a log, a file or a path of the server.
NAMED = re.compile(r"AiPlayerbot|Logger\.|pmon|PerfMon|worldserver|playerbots|CoaBots|\w\.(?:log|conf|jsonl?|csv|sql|dbc|exe|py|txt|ini|dist)\b"
                   r"|[A-Za-z]:[\\/]\w|\w[\\/]\w+\.\w+", re.I)


class PagesTest(unittest.TestCase):
    def test_view_as_stays_on_this_machine(self):
        for files in (squidbots.public_files(), squidbots.shared_files()):
            self.assertNotIn("viewas", page(files))
            self.assertNotIn("static/viewas.js", files)

    def test_public_site_has_no_staff_group(self):
        text = page(squidbots.public_files())
        for group in ('data-group="moderator"', 'data-group="gm"', 'data-group="admin"', 'href="#armory"'):
            self.assertNotIn(group, text)

    def test_shared_page_groups_start_hidden(self):
        text = page(squidbots.shared_files())
        for level in ("1", "2", "3"):
            self.assertRegex(text, r'class="nav-group"[^>]*data-level="%s"[^>]*hidden' % level)

    def test_shared_page_builds_from_crlf_files(self):
        """05/12: the package ships the files in CRLF, and the shared page was not built from them."""
        import shutil
        import tempfile
        here = tempfile.mkdtemp()
        source = os.path.dirname(squidbots.__file__)
        shutil.copytree(os.path.join(source, "static"), os.path.join(here, "static"))
        shutil.copy(os.path.join(source, "index.html"), here)
        for name in ["index.html"] + ["static/" + n for n in os.listdir(os.path.join(here, "static")) if n.endswith((".js", ".css"))]:
            path = os.path.join(here, *name.split("/"))
            body = open(path, "rb").read().replace(b"\r\n", b"\n")
            with open(path, "wb") as out:
                out.write(body.replace(b"\n", b"\r\n"))
        old_here, old_shared = squidbots.HERE, dict(squidbots._SHARED)
        try:
            squidbots.HERE = here
            squidbots._SHARED.update(key=None, files=None)
            text = page(squidbots.shared_files())
        finally:
            squidbots.HERE = old_here
            squidbots._SHARED.clear()
            squidbots._SHARED.update(old_shared)
            shutil.rmtree(here, ignore_errors=True)
        self.assertIn('data-group="gm"', text.replace("\r\n", "\n"))

    def test_settings_have_their_french(self):
        import botconfig
        self.assertEqual(set(botconfig.SETTINGS_FR), set(botconfig.BY_KEY))
        self.assertEqual(set(botconfig.GROUPS_FR), {s.group for s in botconfig.SETTINGS})
        self.assertEqual(len(botconfig.OVERRIDES_FR), len(botconfig.OVERRIDES))
        self.assertEqual(set(botconfig.RECIPES_FR), {r["id"] for r in botconfig.RECIPES})

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_visitor_is_told_no_setting(self):
        """No sentence of the public Living world names an option, a log, a file or a path of the server."""
        dump = """
            const flat = (at, v) => typeof v === "object" && v ? Object.entries(v).flatMap(([k, x]) => flat(at + "." + k, x)) : [at + ": " + String(v)];
            for (lang of ["en", "fr"]) for (const line of flat(lang, VW())) console.log(JSON.stringify(line));"""

        def said(public, text):
            code = text[text.index("const VIVANT_WORDS"):text.index("let VIVANT = null")]
            source = 'const PUBLIC = %s; let lang = "en";\n' % public + code + dump
            run = subprocess.run(["node", "-"], input=source.encode("utf-8"), capture_output=True, timeout=30)
            lines = [json.loads(line) for line in run.stdout.decode("utf-8").splitlines()]
            self.assertGreater(len(lines), 400, run.stderr[-300:])
            return lines
        public = said("true", squidbots.public_files()["static/vivant.js"].decode("utf-8"))
        self.assertEqual([line for line in public if NAMED.search(line)], [])
        with open(os.path.join(squidbots.HERE, "static", "vivant.js"), encoding="utf-8") as handle:
            here = said("false", handle.read())         # the pattern does see them on this machine's page
        self.assertLessEqual({"en.missing", "fr.capNone", "en.enchNone", "fr.noLog", "en.lootOff", "fr.files.world"},
                             {line.split(":")[0] for line in here if NAMED.search(line)})
        keys = lambda lines: {line.split(":")[0] for line in lines if ".files" not in line.split(":")[0]}  # noqa: E731
        self.assertEqual(keys(here) - keys(public), set())       # each sentence taken out has its plain one

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_tips_for_an_administrator_only(self):
        """The shared page: a visitor's scripts hold no tip; the server gives them to a signed-in administrator (level 3)."""
        self.assertEqual(squidbots.SharedHandler.GET["/api/tips"], (3, "tips"))
        files, tips = squidbots.shared_files(), squidbots.admin_tips()
        self.assertEqual(set(tips["en"]), set(tips["fr"]))
        self.assertEqual(set(tips["options"]), {"world", "economy", "monde", "events"})
        self.assertNotIn("noLog", tips["en"])
        texts = [t for part in tips.values() for v in part.values() for t in (v.values() if isinstance(v, dict) else [v])]
        self.assertGreater(len(texts), 30)
        everything = "".join(v.decode("utf-8") for k, v in files.items() if k.endswith((".js", ".html")))
        for text in texts:
            if text not in tips["says"].values():
                self.assertRegex(text, NAMED)
            self.assertNotIn(json.dumps(text, ensure_ascii=False), everything)
        code = files["static/vivant.js"].decode("utf-8")
        words = code[code.index("const VIVANT_WORDS"):code.index("let VIVANT = null")]
        said = next(line for line in code[code.index("const missingText"):].split(";\n", 1)) + ";"
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=(
            'const PUBLIC = true; let lang = "fr"; const OPTION_KEYS = {}, VIVANT = { waiting: [] };\n' + words + said
            + 'const out = [missingText(VW(), "monde"), VW().simOff]; TIPS = %s; out.push(missingText(VW(), "monde"), VW().simOff, VW().noLog);'
              "TIPS = null; out.push(VW().simOff); console.log(JSON.stringify(out));" % json.dumps(tips)).encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-400:]]))
        self.assertEqual(out[:2], ["Pas de données ici pour le moment.", "Les donjons simulés sont coupés."])
        self.assertIn("(monde.json) sur ce royaume : active AiPlayerbot.CoaWorld.StateFile.Enable = 1", out[2])
        self.assertIn("DungeonSim.Enable = 1", out[3])
        self.assertEqual(out[4:], ["Rien à montrer ici.", "Les donjons simulés sont coupés."])

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_saving_every_character_asks_first(self):
        """The world may stop while it saves: nothing is sent before a yes, and only this button asks that."""
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            code = handle.read()
        words = code[code.index("const SERVER_WORDS"):code.index("\n};\n", code.index("const SERVER_WORDS")) + 4]
        start = code.index("const GM_SAVES")
        click = code[start:code.index("\n});\n", start) + 5]
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=(words + """
            let lang = "en", GM_PICK = "", GMDATA = {}, GM_CART = [], GM_PLACES = [], GM_SAID = 0, REALM = "coa", yes = false, handler, out = [];
            const SW = () => SERVER_WORDS[lang], field = {}, serverSays = t => t, loadGm = async () => {};
            const gmAsk = async text => { out.push(["asked", text]); return yes; };
            const gmPost = async body => { out.push(["sent", body.action]); return { ok: true }; };
            const document = { addEventListener: (_, f) => { handler = f; }, getElementById: () => field }, setTimeout = () => {};
            const click = action => { const b = { dataset: { gm: action }, closest: () => null };
              return handler({ target: { closest: s => s === "[data-gm]" ? b : null } }); };
            """ + click + """
            (async () => {
              await click("saveall"); lang = "fr"; yes = true; await click("saveall"); await click("announce");
              console.log(JSON.stringify(out)); })();""").encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-600:]]))
        self.assertEqual(out, [
            ["asked", "On a large realm, this save can freeze the world for several tens of seconds. Continue?"],
            ["asked", "Sur un gros royaume, cette sauvegarde peut figer le monde plusieurs dizaines de secondes. Continuer ?"],
            ["sent", "saveall"], ["sent", "announce"]])

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_a_save_without_an_answer_is_not_refused(self):
        """A large realm saves for longer than the page waits: said as sent, the button off for 60 s. A real refusal
        still says "Refused" and may be tried again."""
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            code = handle.read()
        words = code[code.index("const SERVER_WORDS"):code.index("\n};\n", code.index("const SERVER_WORDS")) + 4]
        start = code.index("const GM_SAVES")
        click = code[start:code.index("\n});\n", start) + 5]
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=(words + """
            let lang = "en", GM_PICK = "", GMDATA = {}, GM_CART = [], GM_PLACES = [], GM_SAID = 0, REALM = "coa", handler, reply, now = 1000, out = [];
            const SW = () => SERVER_WORDS[lang], field = {}, serverSays = t => t, loadGm = async () => {}, gmAsk = async () => true, gmPost = async () => reply;
            Date.now = () => now;
            let later; const drawn = {}, setTimeout = f => { later = f; };
            const document = { addEventListener: (_, f) => { handler = f; }, getElementById: () => field, querySelector: () => drawn };
            const again = data => { GMDATA = data; drawn.disabled = true; later(); return drawn.disabled; };
            const click = async (action, answer) => { reply = answer; const b = { dataset: { gm: action }, closest: () => null };
              await handler({ target: { closest: s => s === "[data-gm]" ? b : null } }); out.push([field.textContent, field.className.trim(), b.disabled, gmSaving()]); };
            """ + click + """
            (async () => {
              const late = "The world console did not answer in time.";
              await click("saveall", { ok: false, sent: true, answer: late });
              now += 59000; out.push(gmSaving()); REALM = "other"; out.push(gmSaving()); REALM = "coa"; now += 1001; out.push(gmSaving());
              lang = "fr"; await click("saveall", { ok: false, sent: true, answer: late }); now += 61000;
              await click("saveall", { ok: false, answer: late });
              await click("saveall", { ok: true, answer: "All players saved!" });
              out.push(again({ console: true })); now += 61000; out.push(again({ console: true, consoleReady: false }), again({ console: true, consoleReady: true }));
              await click("announce", { ok: false, answer: late });
              console.log(JSON.stringify(out)); })();""").encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-600:]]))
        self.assertEqual(out, [
            ["Sent, but the world has not answered yet: the save may still be running, do not click again.", "gm-result", True, True],
            True, False, False,
            ["Commande envoyée, le monde n'a pas encore répondu : la sauvegarde peut être en cours, ne recliquez pas.", "gm-result", True, True],
            ["Refusé · The world console did not answer in time.", "gm-result bad", False, False],
            ["Fait · All players saved!", "gm-result ok", True, True], True, True, False,
            ["Refusé · The world console did not answer in time.", "gm-result bad", False, False]])

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_two_questions_open_send_one_save(self):
        """The page drawn again under the question leaves a second button to click: both answered yes, one save goes."""
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            code = handle.read()
        words = code[code.index("const SERVER_WORDS"):code.index("\n};\n", code.index("const SERVER_WORDS")) + 4]
        start = code.index("const GM_SAVES")
        click = code[start:code.index("\n});\n", start) + 5]
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=(words + """
            let GM_PICK = "", GMDATA = {}, GM_CART = [], GM_PLACES = [], GM_SAID = 0, REALM = "coa", handler, sent = [];
            const SW = () => SERVER_WORDS.en, asked = [], serverSays = t => t, loadGm = async () => {}, setTimeout = () => {};
            const gmAsk = () => new Promise(yes => asked.push(yes)), gmPost = async body => { sent.push(body.action); return { ok: true }; };
            const document = { addEventListener: (_, f) => { handler = f; }, getElementById: () => ({}) };
            const click = action => { const b = { dataset: { gm: action }, closest: () => null }; return handler({ target: { closest: s => s === "[data-gm]" ? b : null } }); };
            """ + click + """
            (async () => {
              const both = [click("saveall"), click("saveall")]; asked.forEach(yes => yes(true)); await Promise.all(both);
              await click("announce"); REALM = "other"; const next = click("saveall"); asked[2](true); await next;
              console.log(JSON.stringify([asked.length, sent])); })();""").encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-600:]]))
        self.assertEqual(out, [3, ["saveall", "announce", "saveall"]])

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_gm_page_is_drawn_again_with_its_boxes(self):
        """The planned restart's boxes to tick, left as drawn, are not someone writing: the page is drawn again by itself.
        A box just ticked, a text begun, a list opened or scrolled and a save on its way still hold it."""
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            code = handle.read()
        start = code.index("function gmBusy()")
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=("""
            let GM_SAID = 0, saving = false, fields, lists, opened, out = [];
            const gmSaving = () => saving, host = { querySelector: s => s === "details[open]" ? opened : null,
              querySelectorAll: s => s === "textarea, input" ? fields : s === ".scroll, .gm-journal" ? lists : [] };
            const document = { getElementById: () => host, querySelector: () => null };
            const box = (checked, drawn) => ({ type: "checkbox", value: "on", defaultValue: "", checked: checked, defaultChecked: drawn });
            """ + code[start:code.index("\n}\n", start) + 3] + """
            const state = (f, l, o, s) => { fields = f; lists = l; opened = o; saving = s; out.push(gmBusy()); };
            const drawn = [box(true, true), box(false, false), { type: "time", value: "05:00", defaultValue: "05:00" }], top = [{ scrollTop: 0 }];
            state(drawn, top, null, false);
            state([...drawn, box(true, false)], top, null, false); state([...drawn, box(false, true)], top, null, false);
            state([...drawn, { type: "textarea", value: "Hi", defaultValue: "" }], top, null, false);
            state(drawn, [{ scrollTop: 40 }], null, false); state(drawn, top, {}, false); state(drawn, top, null, true);
            console.log(JSON.stringify(out));""").encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-600:]]))
        self.assertEqual(out, [False, True, True, True, True, True, True])

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_a_text_begun_while_the_gm_page_is_read_stays(self):
        """The refresh the page makes by itself looks again once the answer came; the one after an action always draws."""
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            code = handle.read()
        start = code.index("async function loadGm(")
        timer = next(line for line in code.splitlines() if line.strip().startswith('if (page === "gm") { gmShowView();'))
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=("""
            let GMDATA = "old", busy = false, answer, tick, perfTimer, drawn = [];
            const gmBusy = () => busy, getJson = () => new Promise(done => { answer = done; }), ticketBadge = () => {}, gmShowView = () => {};
            const renderGm = () => drawn.push(GMDATA.n), document = { hidden: false }, setInterval = f => { tick = f; }, page = "gm";
            """ + code[start:code.index("\n}\n", start) + 3] + """
            const later = () => new Promise(done => setImmediate(done)), come = async n => { answer({ n: n }); await later(); };
            (async () => {
              """ + timer + """
              await come("opened"); tick(); await come("quiet");
              tick(); busy = true; await come("writing"); const kept = GMDATA.n;
              loadGm(); await come("after an action");
              console.log(JSON.stringify([drawn, kept])); })();""").encode("utf-8"))
        out = json.loads(run.stdout.decode("utf-8") or json.dumps([run.stderr.decode("utf-8")[-600:]]))
        self.assertEqual(out, [["opened", "quiet", "after an action"], "quiet"])

    def test_public_source_names_no_setting(self):
        """Not shown is not enough: the sentences of the administrators are not in the public scripts either."""
        own = re.compile(r'"(?:stats|pvp|realms|live|vivant|worldmap)\.json"|\banswer\.json\b|\breply\.json\b|\b(?:loot|VIVANT)\.log\b'
                         r"|px/\d[\d.]*|\bfonts/[\w-]+\.(?:woff2|txt)\b|/i\.test\(|https://github\.com/Zyth45/mod-playerbots/tree/coa|await \(await fetch\([^)]*\)\)\.json")
        named = re.compile(NAMED.pattern + r"|\w[\\/]+[\w-]+\.[a-z]\w*|\.MPQ|gmTools|monitorEvery|mysqlExe|dbcDir|gameClient|webIcons|pvpSince", re.I)
        served = {"public": squidbots.public_files(), "shared": squidbots.shared_files()}
        self.assertEqual(sorted(n for n in served["shared"] if n.endswith(".js")),
                         ["static/%s.js" % n for n in ("access", "armory", "dashboard", "server", "vivant")])
        for page, files in served.items():
            for name in files:
                if name.endswith((".js", ".html", ".css")):       # the whole text, comments too
                    source = own.sub("", files[name].decode("utf-8")).replace("static/", "")
                    self.assertEqual([line.strip()[:120] for line in source.split("\n") if named.search(line)], [], page + " " + name)
        # Minds names settings all along: its script is for a signed-in administrator, and no page asks for it before.
        self.assertEqual(squidbots.SharedHandler.GET["/static/minds.js"], (3, "minds_script"))
        self.assertNotIn(b"minds.js", served["shared"]["index.html"])
        self.assertIn(b"function showMindsPage", squidbots.minds_script())

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_visitor_words_of_the_server_pages(self):
        """What the shared page's scripts lost has its plain words, and comes back with the administrator's tips."""
        files, tips = squidbots.shared_files(), squidbots.admin_tips()
        def part(name, start, end):
            code = files["static/%s.js" % name].decode("utf-8")
            return code[code.index(start):code.index(end)]
        code = ('const PUBLIC = true; let lang = "fr", TIPS = null, SERVER_SAYS = null;\n' + part("armory", "const ARMORY_WORDS", "const armoryHow")
                + part("server", "const SERVER_WORDS", "const gb = ") + part("server", "const SAYS_FR", "let PERF = null"))
        off = "The GM tools are turned off in dashboard.json (gmTools)."
        look = "[AW().noNames, AW().noIcons, SW().srvOff, SW().gmOffTools, SERVER_SAYS(%s)]" % json.dumps(off)
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=(
            code + "const before = %s; TIPS = %s; learnSays(TIPS.says); console.log(JSON.stringify([before, %s]));" % (look, json.dumps(tips), look)).encode("utf-8"))
        before, after = json.loads(run.stdout.decode("utf-8") or json.dumps([[], [run.stderr.decode("utf-8")[-400:]]]))
        self.assertEqual(before, ["Certains noms s'affichent ici en nombres.", "Pas d'icônes ici : les objets gardent leur cadre de qualité.",
                                  "La mesure est coupée : seul l'état du moment s'affiche.", "Les outils MJ sont coupés.", off])
        self.assertIn("dbcDir dans dashboard.json", after[0])
        self.assertIn("gameClient dans dashboard.json", after[1])
        self.assertIn("monitorEvery = 0", after[2])
        self.assertEqual(after[3:], ["Les outils MJ sont coupés dans dashboard.json (gmTools)."] * 2)
        # Each word left out of a script has a plain one: nothing shows as "undefined".
        for name, start, end, visitor in (("armory", "const ARMORY_WORDS", "const AW = ", "const ARMORY_VISITOR_WORDS"),
                                          ("server", "const SERVER_WORDS", "const SW = ", "const SERVER_VISITOR_WORDS")):
            plain = part(name, visitor, end)
            for lang in ("en", "fr"):
                for word in set(tips[name][lang]):
                    self.assertEqual(plain.count(word + ": "), 2, word)

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_server_messages_have_their_french(self):
        """Each sentence the dashboard's server may answer has its French in server.js."""
        inside = {"the helpers of server.js were not found for the public vivant.js", "the public dashboard.js is not switched to its public mode",
                  "the shared page cannot be built: %r", "private code left in the public %s: %r", "only int and str go into a query",
                  "%d placeholders for %d values", "%s is not a DBC file", "armory", "market", "gone", "%s: %s", "%s.json: schema %r is not one this dashboard reads (squidbot.%s/%d)"}

        def literals(node):
            if isinstance(node, ast.Constant):
                return [node.value] if isinstance(node.value, str) else []
            if isinstance(node, ast.BinOp):
                more = literals(node.left)
                return [t + "%s" for t in more] if isinstance(node.op, ast.Add) else more
            if isinstance(node, ast.IfExp):
                return literals(node.body) + literals(node.orelse)
            return [t for v in node.values for t in literals(v)] if isinstance(node, ast.BoolOp) else []
        said = set()
        for path in ["squidbots.py", "botconfig.py"] + ["webapp/%s.py" % n for n in
                     ("access", "accounts", "altrp", "armory", "countdown", "gear", "gm", "legends", "market", "minds", "monitor", "ra", "realms", "reports", "schedule", "vivant")]:
            with open(os.path.join(squidbots.HERE, *path.split("/")), encoding="utf-8") as handle:
                tree = ast.parse(handle.read())
            for node in ast.walk(tree):
                if isinstance(node, ast.Raise) and isinstance(node.exc, ast.Call):
                    said.update(t for a in node.exc.args for t in literals(a))
                elif isinstance(node, ast.Dict):
                    said.update(t for k, v in zip(node.keys, node.values) if isinstance(k, ast.Constant) and k.value == "error" for t in literals(v))
                elif isinstance(node, ast.Assign) and ast.unparse(node.targets[0]).startswith("errors["):
                    said.update(literals(node.value))
        for func in (squidbots.mysql_error, squidbots.botconfig.validate, minds.checked, minds.clean_url, accounts.Accounts.create):
            for node in ast.walk(ast.parse(textwrap.dedent(inspect.getsource(func)))):
                if isinstance(node, ast.Return) and node.value:
                    said.update(t for v in (node.value.elts if isinstance(node.value, ast.Tuple) else [node.value]) for t in literals(v)
                                if " " in t and t != "account create")
        said = sorted(said - inside)
        self.assertGreater(len(said), 100)
        with open(os.path.join(squidbots.HERE, "static", "server.js"), encoding="utf-8") as handle:
            text = handle.read()
        code = text[text.index("const SAYS_FR"):text.index("/* ------------------------------------------------------------- server health")]
        samples = [re.sub(r"%[sdr]", "7", t) for t in said]
        run = subprocess.run(["node", "-"], capture_output=True, timeout=30, input=("let SERVER_SAYS = null;\n" + code
                             + "console.log(JSON.stringify(%s.map(t => [t, SERVER_SAYS(t)])));" % json.dumps(samples + ["Write the reason.",
                               "The level is between 1 and 80.", "ValueError: too long", "Player Ana says hello"])).encode("utf-8"))
        answers = dict(json.loads(run.stdout.decode("utf-8")))
        self.assertEqual(answers.pop("Player Ana says hello"), "Player Ana says hello")      # the game's own words stay
        self.assertEqual(answers["Write the reason."], "Il manque la raison.")
        self.assertEqual(answers["The level is between 1 and 80."], "Valeur hors limites pour le niveau : de 1 à 80.")
        self.assertEqual(answers["ValueError: too long"], "trop long")
        self.assertEqual([en for en, fr in answers.items() if en == fr or "%s" in fr or "undefined" in fr], [])

    def test_words_are_hidden_by_no_local_name(self):
        """renderMap had its own W, a width: without the map's outlines, W.mapMissing stopped the page (24/12)."""
        own = re.compile(r"^\s+(?:const|let|var) (?:\w+ = \w+, )*W\b *[=,;].*"                # a local W
                         r"|\bfunction\b[^(\n]*\((?:[^()\n]*[,{\[] *)?W *[,=)}\]].*"           # function f(a, W), ({ W })
                         r"|\((?:[^()\n]*[,{\[] *)?W *(?:[,=}\]][^()\n]*)?\) *=>.*|(?<![\w.])W *=>.*"  # (a, W) => , W =>
                         r"|\b(?:const|let|var) *[{\[][^=\n]*\bW\b[^=\n]*[}\]] *=.*|\b(?:for|catch) *\((?:(?:const|let|var) +)?W\b.*", re.M)
        for bad in ("  const W = 1002, H = 668;", "  const H = 6, W = 1;", "function f(a, W) {", "function f({ W }) {", "x.map((a, W) => a)",
                    "x.map(W => W)", "  const { H, W } = size;", "for (const W of all) {", "catch (W) {", "((W = 3) => 1)"):
            self.assertRegex(bad, own)
        for fine in ("f(W, () => 1)", "card(W.pvp, [W.a])", "  W = WORDS[lang];", "esc(W[key])", "f(a, W.b => 1)"):
            self.assertNotRegex(fine, own)
        for path in glob.glob(os.path.join(squidbots.HERE, "static", "*.js")):
            with open(path, encoding="utf-8") as handle:
                self.assertEqual([m.group() for m in own.finditer(handle.read())], [], os.path.basename(path))

    def test_public_copy_keeps_what_is_waited_for(self):
        out = squidbots.public_vivant({"demo": [], "missing": ["world"], "waiting": ["world"], "world": {}})
        self.assertEqual((out["missing"], out["waiting"]), (["world"], ["world"]))

    def test_curve_gain_of_replaced_bots(self):
        points = [{"ts": t, "quests": q} for t, q in ((1, 100), (2, 150), (3, 20), (4, 30))]
        self.assertEqual(squidbots.curve_gain(points, 1, 4, "quests"), 60)      # not 30 - 100
        self.assertEqual(squidbots.curve_gain(points, 1, 2, "quests"), 50)
        self.assertIsNone(squidbots.curve_gain(points, 4, 9, "quests"))
        for p, gained in zip(points[1:], (500, 540, 560)):       # counted bot by bot from the second point on
            p["questsGained"] = gained
        self.assertEqual(squidbots.curve_gain(points, 1, 4, "quests"), 50 + 60)

    def test_gains_bot_by_bot(self):
        bot = lambda guid, kills, quests: {"guid": guid, "kills": kills, "quests": quests}  # noqa: E731
        gains = lambda s: tuple(s["total"][k] - s["start"][k] for k in ("kills", "quests"))  # noqa: E731
        state = squidbots.count_gains({}, 1, {"kills": 30, "quests": 4}, [bot(1, 100, 10), bot(2, 5000, 900)])
        self.assertEqual(gains(state), (30, 4))                 # what the page already showed goes on
        state = json.loads(json.dumps(state))                   # read back from the disk
        state = squidbots.count_gains(state, 1, {"kills": 0, "quests": 0}, [bot(1, 110, 11), bot(3, 2, 0)])
        self.assertEqual(gains(state), (40, 5))                 # 2 replaced by 3: nothing lost, nothing made up
        state = squidbots.count_gains(state, 1, {"kills": 0, "quests": 0}, [bot(1, 90, 11), bot(3, 7, 1)])
        self.assertEqual(gains(state), (45, 6))                 # a count that falls brings nothing
        state = squidbots.count_gains(state, 1, {"kills": 0, "quests": 0}, [bot(1, 110, 11), bot(3, 7, 1)])
        self.assertEqual(gains(state), (45, 6))                 # nor when it comes back to what it was
        again = squidbots.count_gains(state, 2, {"kills": 0, "quests": 0}, [bot(1, 115, 11)])
        self.assertEqual(gains(again), (0, 0))                  # baseline.json deleted: from nothing
        self.assertEqual(again["total"]["kills"], state["total"]["kills"] + 5)       # the curve goes on

    def test_quests_handed_in_for_a_bot_are_no_gain(self):
        bot = lambda quests, settled=True: [{"guid": 9, "kills": 0, "quests": quests, "settled": settled}]  # noqa: E731
        zero, state, gained = {"kills": 0, "quests": 0}, {}, []
        # Born between two counts of the quests, 120 handed in for it, then played: 121, 124; equipped again: +90; 3 more.
        for minute, bots in ((0, bot(0, False)), (1, bot(0, False)), (5, bot(120, False)), (15, bot(121)), (20, bot(124)),
                             (25, bot(214)), (30, bot(217)), (35, bot(217, False)), (40, bot(217))):
            state = squidbots.count_gains(json.loads(json.dumps(state)), 1, zero, bots, 1000000 + 60 * minute)
            gained.append(state["total"]["quests"])
        self.assertEqual(gained, [0, 0, 0, 0, 3, 3, 6, 6, 6])
        # The dashboard was off for a night: 60 quests in 10 h are a bot's own.
        state = squidbots.count_gains(state, 1, zero, bot(277), 1000000 + 60 * 40 + 36000)
        self.assertEqual(state["total"]["quests"], 66)

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_minds_script_is_asked_for_the_realm_shown(self):
        """Without its realm the server checked the level on the first realm: an administrator of another never had the page."""
        code = squidbots.shared_files()["static/access.js"].decode("utf-8")
        code = code[code.index("let MINDS_ASKED"):code.index("async function loadTips()")]
        run = subprocess.run(["node", "-"], capture_output=True, text=True, timeout=30, input=(
            """let REALM = 'wotlk', left = 0, status = 403;
            const asked = [], showShared = () => 0, wait = () => new Promise(done => setTimeout(done, 5)),
              fetch = async () => { if (!status) throw new Error("network"); return { status }; },
              document = { createElement: () => ({ remove() { left++; } }), head: { append(script) { asked.push(script.src); script.onerror(); } } };
            """ + code + """
            (async () => {
              const twice = async code => { status = code; const before = asked.length; askMindsScript(); await wait(); askMindsScript(); await wait(); return asked.length - before; };
              const out = [await twice(403)];
              REALM = "coa";
              for (const code of [503, 0, 500, 401, 503]) out.push(await twice(code));
              console.log(out.join(" "), left === asked.length, asked[0], asked[1]);
            })();"""))
        # Refused: asked once. A passing failure: asked again each time, until refused for good.
        self.assertEqual(run.stdout.strip(), "1 2 2 2 1 0 true static/minds.js?realm=wotlk static/minds.js?realm=coa", run.stderr[-300:])

    def test_a_guid_taken_again(self):
        """Bots deleted then created again under the same guids, or kills.json lost: the count goes on (review of 25/12)."""
        bot = lambda kills, quests, played: [{"guid": 9, "kills": kills, "quests": quests, "played": played}]  # noqa: E731
        zero, state, gained = {"kills": 0, "quests": 0}, {}, []
        for minute, bots in ((0, bot(5000, 900, 90000)), (1, bot(4750, 57, 3000)), (2, bot(4760, 58, 3060)),      # another bot
                             (3, bot(10, 58, 3120)), (4, bot(4765, 58, 3180)),                                   # fell and came back
                             (5, bot(0, 58, 3240)), (30, bot(40, 59, 4800)), (66, bot(90, 59, 6900)), (67, bot(97, 60, 6960))):   # lost for good
            state = squidbots.count_gains(json.loads(json.dumps(state)), 1, zero, bots, 1000000 + 60 * minute)
            gained.append((state["total"]["kills"], state["total"]["quests"]))
        self.assertEqual(gained, [(0, 0), (0, 0), (10, 1), (10, 1), (15, 1), (15, 1), (15, 2), (15, 2), (22, 3)])
        old = {"since": 1, "start": zero, "total": {"kills": 7, "quests": 2}, "last": {"9": [100, 5]}}          # written by an earlier trial
        self.assertEqual(squidbots.count_gains(old, 1, zero, bot(103, 6, 50), 5)["total"], {"kills": 10, "quests": 3})

    def test_a_data_file_of_the_wrong_shape(self):
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "x.json")
            for text, empty, wanted in (("null", {}, {}), ("[]", {}, {}), ("{}", [], []), ('{"a": 1}', {}, {"a": 1}), ("nul", {}, {}), ("[1]", [], [1])):
                with open(path, "w", encoding="utf-8") as handle:
                    handle.write(text)
                self.assertEqual(squidbots._load(path, empty), wanted, text)

    def test_kills_of_a_name_taken_again(self):
        tally = squidbots.KillTally.__new__(squidbots.KillTally)
        tally.lock, tally.bots = threading.Lock(), {"Old": (10, 5000), "Here": (3, 40)}
        tally.keep({"Here", "New"})
        self.assertEqual(tally.bots, {"Here": (3, 40)})

    @unittest.skipUnless(shutil.which("node"), "node is not here")
    def test_quests_foot(self):
        text = open(os.path.join(squidbots.HERE, "static", "dashboard.js"), encoding="utf-8").read().replace("\r\n", "\n")
        code = text[text.index("function questsFoot("):]
        code = code[:code.index("\n}\n") + 3] + """
            const num = n => String(n), W = { figQuestsFoot: s => "since " + s, figQuestsGain: (n, s) => n + " since " + s };
            console.log([questsFoot(80, { since: "D", quests: 2 }),
              questsFoot(80, { since: "D", quests: 80 }), questsFoot(80, {})].join("|"));"""
        out = subprocess.run(["node", "-e", code], capture_output=True, text=True, timeout=30).stdout.strip()
        self.assertEqual(out, "2 since D|since D|")

    def test_no_name_declared_by_two_scripts(self):
        """A const of dashboard.js that alts.js declares too stops the whole second file (24/12), and node --check says nothing."""
        seen, twice = {}, []
        for path in sorted(glob.glob(os.path.join(squidbots.HERE, "static", "*.js"))):
            with open(path, encoding="utf-8") as handle:
                text = re.sub(r"/\*[^*]*\*/", "", handle.read())
            for line in re.findall(r"^(?:const|let) (.+)", text, re.M):
                name = re.match(r"\w+", line)
                if name and seen.setdefault(name.group(), path) != path:
                    twice.append(name.group())
        self.assertEqual(twice, [])

    def test_shared_scripts_call_nothing_the_shared_page_lacks(self):
        """Minds was empty on the shared page (05/12): it called botLangShown, a private part of dashboard.js."""
        import re
        files = squidbots.shared_files()
        full = open(os.path.join(os.path.dirname(squidbots.__file__), "static", "dashboard.js"), encoding="utf-8").read()
        declared = re.compile(r"^(?:async\s+)?(?:function\s+(\w+)|(?:const|let|var)\s+(\w+))", re.M)
        names = lambda text: {a or b for a, b in declared.findall(text)}  # noqa: E731
        shared = "".join(v.decode("utf-8") for k, v in files.items() if k.endswith(".js"))
        missing = names(full) - names(shared)
        shared = re.sub(r'typeof \w+ === "function"\)( \w+\()?', "", shared)    # a call guarded by its typeof is fine
        self.assertEqual(sorted(n for n in missing if re.search(r"\b%s\b" % n, shared)), [])

    def test_chat_link_only_on_this_machine(self):
        """Most talkative moved to Living world (the user, 05/12): no Chat link where there is no live feed."""
        for files in (squidbots.public_files(), squidbots.shared_files()):
            self.assertNotIn('href="#chat"', page(files))
            self.assertNotIn('id="chat"', page(files))          # Living world draws it now
        self.assertIn('href="#armory"', page(squidbots.shared_files()))
        self.assertIn('id="chat"', squidbots.shared_files()["static/vivant.js"].decode("utf-8"))

    def test_armory_tops_for_a_visitor(self):
        from webapp import access
        bot = {"name": "B", "bot": True, "level": 60, "class": "C", "zone": "Z", "value": 70}
        player = {"name": "P", "bot": False, "level": 60, "class": "C", "online": True, "hours": 9, "value": 80}
        top = {"at": 1, "every": 600, "unit": "points", "itemLevel": {"all": [player, bot], "players": [player], "bots": [bot]},
               "achievements": {"all": [player], "players": [player], "bots": []}}
        seen = access.public_armory(top)
        self.assertEqual([c["name"] for c in seen["achievements"]["all"]], ["P"])   # the user, 05/12: visitors see them
        self.assertEqual([c["name"] for c in seen["itemLevel"]["all"]], ["P", "B"])
        self.assertNotIn("hours", seen["itemLevel"]["all"][0])     # a player's time played stays private
        hidden = access.public_armory(top, players=False)
        self.assertEqual([c["name"] for c in hidden["itemLevel"]["all"]], ["B"])
        self.assertEqual(hidden["itemLevel"]["players"], [])
        self.assertEqual(hidden["achievements"]["all"], [])          # players hidden: their achievements too


# The live chat (moderators) and the server's logs (administrators), the user's wish of 05/12.
CHAT = [
    "2026-12-05 10:00:00 Player Ana says (language 7): hello all",
    "2026-12-05 10:00:01 Player Bob Bot says in guild: Just accepted a quest",
    "2026-12-05 10:00:02 Player Ana whisper Carl: a secret",
    "2026-12-05 10:00:03 Player Bob Bot tells channel General - Elwynn Forest: anyone?",
]


class ZonesTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir, ignore_errors=True)

    def write(self, name, lines):
        with open(os.path.join(self.dir, name), "w", encoding="utf-8", newline="\r\n") as out:
            out.write("\n".join(lines) + "\n")

    def test_players_only_and_whispers(self):
        self.write("Chat.log", CHAT)
        path = os.path.join(self.dir, "Chat.log")
        every = squidbots.chat_feed(path=path, private=True)["lines"]
        self.assertEqual([line["speaker"] for line in every], ["Bob Bot", "Ana", "Bob Bot", "Ana"])
        self.assertEqual(every[2]["kind"], "guild")                       # "says in guild": the bots' own guild lines
        players = squidbots.chat_feed(path=path, hide={"Bob Bot"}, private=True)["lines"]
        self.assertEqual([line["text"] for line in players], ["a secret", "hello all"])
        answer = squidbots.chat_feed(path=path, private=False)
        self.assertNotIn("whisper", [line["kind"] for line in answer["lines"]])
        self.assertFalse(answer["whispers"])

    def test_whispers_level(self):
        self.assertEqual(access.levels({})["whispers"], 1)          # the staff read them, to act on abuse (the user, 05/12)
        self.assertEqual(access.levels({"whispers": 1})["whispers"], 1)
        self.assertEqual(access.levels({"whispers": 0})["whispers"], 1)
        self.assertEqual(access.levels({"whispers": 4})["whispers"], 4)          # 4 closes them to everybody
        self.assertEqual(squidbots.SharedHandler.GET["/api/chat"][0], 1)          # never a visitor nor a level 0 account

    def test_server_logs(self):
        self.write("Server.log", ["start", "ERROR: no map 881", "Loaded 10 items", "WARN: slow"])
        self.write("Errors.log", ["x"])
        with open(os.path.join(self.dir, "notes.txt"), "w") as out:
            out.write("not a log")
        ctx = types.SimpleNamespace(realm=types.SimpleNamespace(logs=self.dir))
        out = squidbots.server_logs(ctx, {})
        self.assertEqual([f["name"] for f in out["files"]], ["Errors.log", "Server.log"])
        self.assertEqual((out["file"], out["lines"]), ("Server.log", ["WARN: slow", "Loaded 10 items", "ERROR: no map 881", "start"]))
        self.assertEqual(squidbots.server_logs(ctx, {"only": ["bad"]})["lines"], ["WARN: slow", "ERROR: no map 881"])
        self.assertEqual(squidbots.server_logs(ctx, {"q": ["items"], "limit": ["5"]})["lines"], ["Loaded 10 items"])
        for name in ("../Server.log", "notes.txt", os.path.join(self.dir, "Server.log"), "C:/Windows/win.ini"):
            self.assertEqual(squidbots.server_logs(ctx, {"file": [name]})["lines"], [], name)    # only the listed names

    def test_logs_leak_nothing(self):
        """No password, connection string, address or e-mail leaves a journal; Chat.log, Auth.log and
        bot-accounts.log are never listed."""
        secrets = ['LoginDatabaseInfo = "127.0.0.1;3306;acore;S3cretPw;acore_auth"', "account set password bob hunter22 hunter22",
                   "mysql.exe -uroot -pTopSecret1 -e x", "Ra.Password = RaPass9", "SOAP.Password=SoapPass8", "player from 10.1.2.3 mail a.b@c.de",
                   "token=abcdefABCDEF0123456789abcdefABCDEF12", "https://u:UrlPass7@host/x", "client fe80::1:2:3 in",
                   "2026-12-05 10:00:00 Command: account create NEWONE CreatePw1 [Player: GM (Account: 5) X: 1 Y: 2 Z: 3]",
                   "> .account create NEWTWO CreatePw2", "Command: .account password OldPw3 NewPw4 NewPw4",
                   "account set password BOB SetPw5 SetPw5", "account set 2fa BOB TwoFaSecret6", "account 2fa setup TwoFaCode7",
                   "account set sec email BOB mail8@x.y mail8@x.y", "account set sec regmail BOB RegMail9",
                   "account set gmlevel BOB 2 -1"]
        self.write("Server.log", secrets)
        for name in ("Chat.log", "Auth.log", "bot-accounts.log"):
            self.write(name, ["whisper S3cretPw"])
        ctx = types.SimpleNamespace(realm=types.SimpleNamespace(logs=self.dir))
        out = squidbots.server_logs(ctx, {"file": ["Server.log"]})
        self.assertEqual([f["name"] for f in out["files"]], ["Server.log"])
        text = "\n".join(out["lines"])
        for secret in ("S3cretPw", "hunter22", "TopSecret1", "RaPass9", "SoapPass8", "10.1.2.3", "a.b@c.de", "0123456789abcdef", "UrlPass7", "fe80",
                       "CreatePw1", "CreatePw2", "OldPw3", "NewPw4", "SetPw5", "TwoFaSecret6", "TwoFaCode7", "mail8", "RegMail9"):
            self.assertNotIn(secret, text)
        self.assertEqual(squidbots.server_logs(ctx, {"file": ["Server.log"], "q": ["S3cret"]})["lines"], [])   # no guessing by search
        self.assertIn("account create NEWONE ***", text)                     # who was made stays readable
        self.assertIn("account set gmlevel BOB 2 -1", text)
        for name in ("Chat.log", "Auth.log", "bot-accounts.log"):
            self.assertEqual(squidbots.server_logs(ctx, {"file": [name]})["lines"], [], name)

    def test_players_chat_is_in_the_journal_setup(self):
        """The user's own lines were missing from Live chat (05/12): only the bots' chat was set up."""
        import botconfig
        keys = dict(botconfig.LOG_LINES)
        self.assertEqual(keys["ChatLog.Enable"], "1")
        for kind in ("say", "yell", "whisper", "party", "guild", "channel"):
            self.assertEqual(keys["Logger.chat." + kind], "4,Chat")
        self.assertNotIn("Logger.chat", keys)                          # it would pour the addons' messages in too

    def test_players_chat_without_the_settings_page(self):
        """A launcher's server (05/12): no settingsPage, so the players' chat is turned on from Live chat alone, in the
        template the launcher starts from and in the running worldserver.conf, and nothing else of the journals."""
        import botconfig, tempfile
        with tempfile.TemporaryDirectory() as root:
            modules = os.path.join(root, "CoA-Bots", "Core", "configs", "modules")
            os.makedirs(modules)
            os.makedirs(os.path.join(root, "Settings"))
            live = os.path.join(root, "CoA-Bots", "Core", "configs", "worldserver.conf")
            template = os.path.join(root, "Settings", "worldserver.conf.template")
            for path in (live, template):
                with open(path, "w", encoding="utf-8") as out:
                    out.write("ChatLog.Enable = 0\nAppender.Chat = 2,4,1,Chat.log,a\n")
            state = botconfig.players_chat(modules)
            self.assertEqual((state["recorded"], state["next"]), (False, False))
            changed, _ = botconfig.enable_logs(modules, os.path.join(root, "backups"), botconfig.PLAYERS_CHAT)
            self.assertIn("ChatLog.Enable", changed)
            self.assertTrue(all(k == "ChatLog.Enable" or k.startswith("Logger.chat.") for k in changed))
            self.assertEqual((botconfig.players_chat(modules)["recorded"], botconfig.players_chat(modules)["next"]), (True, True))
            for path in (live, template):
                text = open(path, encoding="utf-8").read()
                self.assertNotIn("BotLoot", text)                              # the other journals stay as they were
                self.assertNotIn("StoreStatistics", text)
            self.assertEqual(botconfig.enable_logs(modules, os.path.join(root, "backups"), botconfig.PLAYERS_CHAT)[0], [])
        self.assertNotIn("/api/chatlog", squidbots.SharedHandler.POST)          # never from the shared page
        self.assertEqual(access.levels({})["tickets"], 1)
        for action in ("reportclose", "reportopen"):
            self.assertEqual(access.KINDS[action], "tickets")                    # a moderator closes a report

    def test_journals_on_a_server_without_the_launcher(self):
        """A server built by hand (Docker, 09/12): no template, no launcher to write the bots' loggers, so "Turn the
        journals on" writes them all, BotLoot and CoaBots included; on the launcher's server it leaves those to it."""
        import botconfig, tempfile
        with tempfile.TemporaryDirectory() as root:
            modules = os.path.join(root, "env", "etc", "modules")
            os.makedirs(modules)
            live = os.path.join(root, "env", "etc", "worldserver.conf")
            with open(live, "w", encoding="utf-8") as out:
                out.write("ChatLog.Enable = 1\nAppender.Chat = 2,4,1,Chat.log,a\nLogger.chat.say = 4,Chat\n")
            self.assertIn("Logger.playerbots.loot", botconfig.log_setup(modules)["missing"])
            changed, _ = botconfig.enable_logs(modules, os.path.join(root, "backups"))
            for key in ("Appender.BotLoot", "Logger.playerbots.loot", "Appender.CoaBots", "Logger.playerbots.coa"):
                self.assertIn(key, changed)
            self.assertNotIn("Logger.chat.say", changed)                      # a line already there is not written again
            self.assertEqual(botconfig.log_setup(modules)["missing"], [])
            text = open(live, encoding="utf-8").read()
            self.assertEqual(text.count("Logger.playerbots.loot ="), 1)
            self.assertEqual(botconfig.enable_logs(modules, os.path.join(root, "backups"))[0], [])
        for started in (True, False):
            # The CoA Bots layout (a CoA-Bots folder and a template). Started by CoA Bots: its running worldserver.conf has
            # the bots' loggers, the template does not get them. The same layout that nothing wrote them into (built by
            # hand, started by other means): they are missing, and written in both, once.
            with tempfile.TemporaryDirectory() as root:
                modules = os.path.join(root, "CoA-Bots", "Core", "configs", "modules")
                os.makedirs(modules)
                os.makedirs(os.path.join(root, "Settings"))
                live = os.path.join(root, "CoA-Bots", "Core", "configs", "worldserver.conf")
                template = os.path.join(root, "Settings", "worldserver.conf.template")
                with open(template, "w", encoding="utf-8") as out:
                    out.write("ChatLog.Enable = 0\n")
                with open(live, "w", encoding="utf-8") as out:
                    out.write("ChatLog.Enable = 0\n" + ("Appender.BotLoot = 2,4,1,BotLoot.log,a\nLogger.playerbots.loot = 4,BotLoot\n"
                                                        "Appender.CoaBots = 2,4,1,CoaBots.log,a\nLogger.playerbots.coa = 4,CoaBots\n"
                                                        "Logger.playerbots.chat = 4,Chat\n" if started else ""))
                self.assertEqual("Logger.playerbots.loot" in botconfig.log_setup(modules)["missing"], not started)
                changed, _ = botconfig.enable_logs(modules, os.path.join(root, "backups"))
                self.assertIn("ChatLog.Enable", changed)
                self.assertEqual("Appender.BotLoot" in changed, not started)
                self.assertEqual(botconfig.log_setup(modules)["missing"], [])
                self.assertEqual(open(template, encoding="utf-8").read().count("Logger.playerbots.loot ="), 0 if started else 1)
                self.assertEqual(open(live, encoding="utf-8").read().count("Logger.playerbots.loot ="), 1)
                self.assertEqual(open(template, encoding="utf-8").read().count("ChatLog.Enable ="), 1)
        # This PC's page turns them on without settingsPage; the shared page never.
        self.assertNotIn("/api/logs", squidbots.SharedHandler.POST)
        source = open(os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "squidbots.py"), encoding="utf-8").read()
        self.assertIn('if path == "/api/config" and not CONFIG_EDIT:', source)

    def test_server_version_from_its_files(self):
        """Shown on Server control with the world stopped too (05/12): CoA Bots' release.json, else the repack's."""
        import json as _json
        with tempfile.TemporaryDirectory() as root:
            self.assertIsNone(squidbots.server_version(root))
            with open(os.path.join(root, "RELEASE.json"), "w", encoding="utf-8") as out:
                _json.dump({"releaseDate": "2026-12-03", "mainRevision": "3164c0f4953adbb9"}, out)
            self.assertEqual(squidbots.server_version(root), {"repack": "2026-12-03", "core": "3164c0f4"})
            os.makedirs(os.path.join(root, "CoA-Bots"))
            with open(os.path.join(root, "CoA-Bots", "release.json"), "w", encoding="utf-8") as out:
                _json.dump({"version": "3.4.3", "built": "2026-12-05 13:02", "botsCoreRevision": "3164c0f4953adbb9"}, out)
            self.assertEqual(squidbots.server_version(root), {"bots": "3.4.3", "core": "3164c0f4", "built": "2026-12-05 13:02"})
            with open(os.path.join(root, "CoA-Bots", "release.json"), "w", encoding="utf-8") as out:
                out.write("{broken")
            self.assertEqual(squidbots.server_version(root)["repack"], "2026-12-03")

    def test_shared_routes(self):
        self.assertEqual(squidbots.SharedHandler.GET["/api/chat"], (1, "chat"))
        self.assertEqual(squidbots.SharedHandler.GET["/api/serverlogs"], (3, "server_logs"))
        page = squidbots.shared_files()["index.html"].decode("utf-8")
        self.assertIn('href="#livechat"', page)



NOW = datetime.datetime(2026, 12, 20, 12, 0, 0)


def line(days_ago, text):
    return "%s Player Somebot says: %s\r\n" % ((NOW - datetime.timedelta(days=days_ago)).strftime("%Y-%m-%d %H:%M:%S"), text)


class ChatKeepTest(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.folder.name, "Chat.log")

    def tearDown(self):
        self.folder.cleanup()

    def write(self, text):
        with open(self.path, "w", encoding="utf-8", newline="") as out:
            out.write(text)

    def read(self):
        with open(self.path, encoding="utf-8", newline="") as handle:
            return handle.read()

    def test_older_lines_cut(self):
        old = line(9, "old") + "a line with no date\r\n" + line(8, "older")
        self.write(old + line(6, "kept") + line(0, "now"))
        self.assertEqual(squidbots.chat_trim(self.path, 7, NOW), len(old.encode("utf-8")))
        self.assertEqual(self.read(), line(6, "kept") + line(0, "now"))
        with open(self.path, "a", encoding="utf-8", newline="") as out:       # the server's next line
            out.write(line(0, "after"))
        self.assertTrue(self.read().endswith(line(0, "after")))

    def test_recent_file_untouched(self):
        text = line(3, "a") + line(1, "b")
        self.write(text)
        self.assertEqual(squidbots.chat_trim(self.path, 7, NOW), 0)
        self.assertEqual(self.read(), text)

    def test_all_old_or_off(self):
        self.write(line(30, "a") + line(20, "b"))
        self.assertEqual(squidbots.chat_trim(self.path, 0, NOW), 0)                # 0 keeps everything
        self.assertGreater(squidbots.chat_trim(self.path, 7, NOW), 0)
        self.assertEqual(self.read(), "")
        self.assertEqual(squidbots.chat_trim(os.path.join(self.folder.name, "none.log"), 7, NOW), 0)

    def test_large_file_in_chunks(self):
        kept = "".join(line(1, "x" * 200) for _ in range(12000))             # past one chunk
        self.write("".join(line(10, "y" * 200) for _ in range(3000)) + kept)
        squidbots.chat_trim(self.path, 7, NOW)
        self.assertEqual(self.read(), kept)

if __name__ == "__main__":
    unittest.main()
