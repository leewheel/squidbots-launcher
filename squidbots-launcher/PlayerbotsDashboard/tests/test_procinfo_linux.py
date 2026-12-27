"""The Linux side of webapp/procinfo.py, read from a /proc made in a temporary folder. Run: python -m unittest discover -s tests"""
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from webapp import procinfo  # noqa: E402


class LinuxProcTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = self.tmp.name
        self.links = {}
        for pid, exe, socket_inode in ((4242, "/srv/coa/bin/worldserver", "991"), (77, "/usr/sbin/mysqld", "992")):
            os.makedirs(os.path.join(root, str(pid), "fd"))
            open(os.path.join(root, str(pid), "fd", "7"), "w").close()
            self.links[os.path.join(root, str(pid), "exe")] = exe
            self.links[os.path.join(root, str(pid), "fd", "7")] = "socket:[%s]" % socket_inode
            with open(os.path.join(root, str(pid), "stat"), "w") as handle:
                handle.write("%d (world server) S 1 1 1 0 -1 0 0 0 0 0 300 200 0 0 20 0 1 0 5000 0 0\n" % pid)
            with open(os.path.join(root, str(pid), "status"), "w") as handle:
                handle.write("Name:\tworldserver\nVmRSS:\t  2097152 kB\n")
        os.makedirs(os.path.join(root, "net"))
        with open(os.path.join(root, "net", "tcp"), "w") as handle:
            handle.write("  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n"
                         "   0: 00000000:1F95 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 991\n"
                         "   1: 0100007F:0CEA 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 992\n"
                         "   2: 0100007F:D431 0100007F:0CEA 01 00000000:00000000 00:00000000 00000000  1000        0 993\n")
        self.saved = procinfo._PROC, procinfo._readlink
        procinfo._PROC = root

        def readlink(path):
            if path in self.links:
                return self.links[path]
            raise OSError(path)
        procinfo._readlink = readlink

    def tearDown(self):
        procinfo._PROC, procinfo._readlink = self.saved
        self.tmp.cleanup()

    def test_pids_paths_and_listeners(self):
        self.assertEqual(sorted(procinfo._linux_pids()), [77, 4242])
        self.assertEqual(procinfo._linux_path_of(4242), "/srv/coa/bin/worldserver")
        self.assertEqual(procinfo._linux_path_of(5), "")
        self.assertTrue(procinfo.is_world(procinfo._linux_path_of(4242)))
        self.assertFalse(procinfo.is_world(procinfo._linux_path_of(77)))
        self.assertTrue(procinfo.is_world("D:/x/Core/worldserver.exe"))
        self.assertEqual(procinfo._linux_listeners(), {8085: 4242, 3306: 77})   # the connection (01) is not a listener

    def test_cpu_meter(self):
        meter = procinfo._LinuxCpuMeter()
        meter.ticks = 100
        first = meter.sample(4242)
        self.assertEqual(first, {"ramMo": 2048, "cpu": None})
        when, busy, started = meter.last[4242]
        self.assertEqual((busy, started), (5.0, 5000))
        meter.last[4242] = (when - 10, busy - 2.5, started)        # 2.5 s of processor in 10 s: a quarter of a core
        self.assertAlmostEqual(meter.sample(4242)["cpu"], 25.0, delta=0.5)
        meter.last[4242] = (when - 10, busy - 2.5, started + 1)    # another process took the pid: no figure yet
        self.assertIsNone(meter.sample(4242)["cpu"])
        self.assertIsNone(meter.sample(9999))


if __name__ == "__main__":
    unittest.main()
