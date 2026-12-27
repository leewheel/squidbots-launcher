"""The restart's log keeps its history, one port has one dashboard, a world whose console does not answer yet says so."""
import os
import socket
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


class RelanceTest(unittest.TestCase):
    def test_restart_log_keeps_every_start(self):
        import squidbots
        with tempfile.TemporaryDirectory() as folder:
            log = os.path.join(folder, "restart.log")
            old_root, squidbots.ROOT = squidbots.ROOT, folder
            try:
                for said in ("first", "second"):
                    ok, _ = squidbots.start_again([sys.executable, "-c", "print(%r)" % said], log)
                    self.assertTrue(ok)
            finally:
                squidbots.ROOT = old_root
            with open(log, encoding="utf-8") as handle:
                text = handle.read()
        self.assertIn("first", text)
        self.assertIn("second", text)
        self.assertEqual(text.count("start-world, attempt 1"), 2)

    @unittest.skipUnless(os.name == "nt", "Windows only lets a second program share a port")
    def test_a_second_dashboard_cannot_take_the_port(self):
        import http.server
        import squidbots
        first = squidbots.Server(("127.0.0.1", 0), http.server.BaseHTTPRequestHandler)
        try:
            with self.assertRaises(OSError):
                squidbots.Server(("127.0.0.1", first.server_address[1]), http.server.BaseHTTPRequestHandler)
        finally:
            first.server_close()

    def test_console_not_ready_after_a_start(self):
        import squidbots
        realm = type("R", (), {"key": "coa", "id": 1, "name": "CoA", "ra_port": 3443, "public": lambda self: {}})()
        ctx = type("C", (), {"realm": realm})()
        olds = squidbots.GM.overview, squidbots.MONITOR.state, squidbots._armory_names, squidbots.MONITOR.world_pid
        squidbots.MONITOR.world_pid = lambda realm: 1234
        old_command, squidbots.ra.command = squidbots.ra.command, lambda *a, **k: 'Connected players: 0'
        squidbots.GM.overview = lambda ctx, port, running: {"console": running, "players": [], "tickets": []}
        squidbots._armory_names = lambda: ({}, {}, {})
        try:
            for state, ready in (({"running": True, "ra": False, "at": 5}, False), ({"running": True, "ra": True}, True),
                                 ({"running": True}, True), ({"running": False}, False)):     # not asked yet: asked now
                squidbots.MONITOR.state = lambda key, state=state: state
                data = squidbots.gm_overview(ctx)
                self.assertEqual(data["consoleReady"], ready, state)
                self.assertEqual(data["consoleSince"], 5 if state.get("ra") is False else None)
        finally:
            squidbots.GM.overview, squidbots.MONITOR.state, squidbots._armory_names, squidbots.MONITOR.world_pid = olds
            squidbots.ra.command = old_command


if __name__ == "__main__":
    unittest.main()
