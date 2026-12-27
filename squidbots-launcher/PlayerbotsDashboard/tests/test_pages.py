"""What each page carries: View as and this machine's tools never reach the public site or the shared page."""
import datetime
import os
import shutil
import sys
import tempfile
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import squidbots  # noqa: E402
from webapp import access  # noqa: E402


def page(files):
    text = files["index.html"]
    return text.decode("utf-8") if isinstance(text, bytes) else text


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
