"""Memory and processor time of the worldservers, read from Windows directly (psapi, kernel32): no PowerShell and no
tasklist started every minute. On Linux the same answers come from /proc (end of this file). Elsewhere, or when the
system refuses, every answer is empty and the page says nothing.
"""
import ctypes
import os
import time

_OK = os.name == "nt"
if _OK:
    from ctypes import wintypes
    try:
        _k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        _psapi = ctypes.WinDLL("psapi", use_last_error=True)
    except OSError:
        _OK = False
if _OK:
    # A handle is 64 bits wide: the default int result would cut it.
    _k32.OpenProcess.restype = wintypes.HANDLE
    _k32.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    _k32.CloseHandle.argtypes = (wintypes.HANDLE,)
    _k32.QueryFullProcessImageNameW.argtypes = (wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR,
                                                ctypes.POINTER(wintypes.DWORD))
    _k32.GetProcessTimes.argtypes = (wintypes.HANDLE,) + (ctypes.POINTER(wintypes.FILETIME),) * 4
    _psapi.GetProcessMemoryInfo.argtypes = (wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD)
    _psapi.EnumProcesses.argtypes = (ctypes.POINTER(wintypes.DWORD), wintypes.DWORD, ctypes.POINTER(wintypes.DWORD))

QUERY = 0x1000      # PROCESS_QUERY_LIMITED_INFORMATION: enough for the path, the times and the memory


if _OK:
    class _Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
                    ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                    ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
                    ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                    ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t),
                    ("PrivateUsage", ctypes.c_size_t)]


def _open(pid):
    return _k32.OpenProcess(QUERY, False, int(pid)) if _OK and pid else None


def pids():
    """Every process id of this machine."""
    if not _OK:
        return []
    size = 4096
    while True:
        array = (wintypes.DWORD * size)()
        needed = wintypes.DWORD()
        if not _psapi.EnumProcesses(array, ctypes.sizeof(array), ctypes.byref(needed)):
            return []
        count = needed.value // ctypes.sizeof(wintypes.DWORD)
        if count < size:
            return list(array[:count])
        size *= 2


def path_of(pid):
    handle = _open(pid)
    if not handle:
        return ""
    try:
        buffer = ctypes.create_unicode_buffer(1024)
        length = wintypes.DWORD(len(buffer))
        if _k32.QueryFullProcessImageNameW(handle, 0, buffer, ctypes.byref(length)):
            return buffer.value
        return ""
    finally:
        _k32.CloseHandle(handle)


def listeners():
    """{port: pid} of the TCP ports (IPv4) a process listens on, from Windows' own table (iphlpapi). {} elsewhere."""
    if not _OK:
        return {}
    try:
        iphlp = ctypes.WinDLL("iphlpapi")
        size = wintypes.DWORD(0)
        iphlp.GetExtendedTcpTable(None, ctypes.byref(size), False, 2, 3, 0)    # AF_INET, TCP_TABLE_OWNER_PID_LISTENER
        for _ in range(3):
            buffer = ctypes.create_string_buffer(size.value + 4096)
            size = wintypes.DWORD(len(buffer))
            if iphlp.GetExtendedTcpTable(buffer, ctypes.byref(size), False, 2, 3, 0) == 0:
                break
        else:
            return {}
        count = wintypes.DWORD.from_buffer(buffer).value
        rows = (wintypes.DWORD * (6 * count)).from_buffer(buffer, 4)    # state, addr, port, raddr, rport, pid
        found = {}
        for i in range(count):
            raw = rows[6 * i + 2]
            found[((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)] = int(rows[6 * i + 5])
        return found
    except (OSError, ValueError, AttributeError):
        return {}


def find(exe_name):
    """{pid: full path} of the running processes named `exe_name` (worldserver.exe, say)."""
    wanted = exe_name.lower()
    found = {}
    for pid in pids():
        path = path_of(pid)
        if path and os.path.basename(path).lower() == wanted:
            found[pid] = path
    return found


def alive(pid):
    return bool(path_of(pid))


class CpuMeter:
    """Processor use of one process between two readings, in % of one core (100 = one core busy)."""

    def __init__(self):
        self.last = {}

    def sample(self, pid):
        """{"ramMo", "cpu"} of `pid`, or None if it is not running. cpu is None on the first reading."""
        handle = _open(pid)
        if not handle:
            return None
        try:
            counters = _Counters()
            counters.cb = ctypes.sizeof(_Counters)
            if not _psapi.GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
                return None
            times = [wintypes.FILETIME() for _ in range(4)]
            if not _k32.GetProcessTimes(handle, *[ctypes.byref(t) for t in times]):
                return None
            busy = sum((t.dwHighDateTime << 32 | t.dwLowDateTime) for t in times[2:]) / 1e7   # kernel + user, seconds
        finally:
            _k32.CloseHandle(handle)
        now = time.time()
        cpu = None
        before = self.last.get(pid)
        if before and now > before[0]:
            cpu = round(max(0.0, (busy - before[1]) / (now - before[0]) * 100), 1)
        self.last[pid] = (now, busy)
        return {"ramMo": int(counters.WorkingSetSize // (1024 * 1024)), "cpu": cpu}


def cores():
    return os.cpu_count() or 1


# ---- Linux: the same answers read from /proc (a server built by hand or run in Docker). The reading of /proc/<pid>/stat
# and /proc/<pid>/exe follows the Linux support worldofd2 and N3rdmade wrote for this dashboard (MIT).
_PROC = "/proc"
_LINUX = not _OK and os.name == "posix" and os.path.isdir(_PROC)
_readlink = os.readlink


def is_world(path):
    """True when `path` is a worldserver: worldserver.exe on Windows, worldserver on Linux."""
    return os.path.basename(str(path or "")).lower() in ("worldserver.exe", "worldserver")


WORLD = "worldserver.exe" if os.name == "nt" else "worldserver"


def _linux_pids():
    try:
        return [int(name) for name in os.listdir(_PROC) if name.isdigit()]
    except OSError:
        return []


def _linux_path_of(pid):
    try:
        path = _readlink(os.path.join(_PROC, str(int(pid)), "exe")) if pid else ""
    except (OSError, ValueError):
        return ""
    return path[:-len(" (deleted)")] if path.endswith(" (deleted)") else path


def _linux_listeners():
    """{port: pid} of the TCP ports a process listens on: the sockets of /proc/net/tcp(6) in state LISTEN, then the
    process that holds each one (only the processes this account may read: the dashboard's own user's)."""
    inodes = {}
    for table in ("tcp", "tcp6"):
        try:
            with open(os.path.join(_PROC, "net", table), encoding="ascii", errors="replace") as handle:
                next(handle, None)
                for line in handle:
                    fields = line.split()
                    if len(fields) > 9 and fields[3] == "0A":
                        inodes[fields[9]] = int(fields[1].rsplit(":", 1)[1], 16)
        except (OSError, ValueError, IndexError):
            continue
    found = {}
    if not inodes:
        return found
    for pid in _linux_pids():
        folder = os.path.join(_PROC, str(pid), "fd")
        try:
            names = os.listdir(folder)
        except OSError:
            continue
        for name in names:
            try:
                target = _readlink(os.path.join(folder, name))
            except OSError:
                continue
            if target.startswith("socket:[") and target[8:-1] in inodes:
                found.setdefault(inodes[target[8:-1]], pid)
    return found


class _LinuxCpuMeter:
    """CpuMeter from /proc/<pid>/stat (utime + stime) and /proc/<pid>/status (VmRSS)."""

    def __init__(self):
        self.last = {}
        try:
            self.ticks = os.sysconf("SC_CLK_TCK") or 100
        except (AttributeError, ValueError, OSError):
            self.ticks = 100

    def sample(self, pid):
        try:
            with open(os.path.join(_PROC, str(int(pid)), "stat"), encoding="utf-8", errors="replace") as handle:
                data = handle.read()
            fields = data[data.rfind(")") + 2:].split()   # the name, in brackets, may hold spaces
            if not fields or fields[0] in ("Z", "X"):
                raise ValueError("gone")
            busy = (int(fields[11]) + int(fields[12])) / self.ticks
            started = int(fields[19])
            ram = None
            with open(os.path.join(_PROC, str(int(pid)), "status"), encoding="utf-8", errors="replace") as handle:
                for line in handle:
                    if line.startswith("VmRSS:"):
                        ram = int(line.split()[1]) // 1024
                        break
        except (OSError, ValueError, IndexError, TypeError):
            self.last.pop(pid, None)
            return None
        now = time.time()
        cpu = None
        before = self.last.get(pid)
        if before and before[2] == started and now > before[0]:     # same process, not a new one with the same pid
            cpu = round(max(0.0, (busy - before[1]) / (now - before[0]) * 100), 1)
        self.last[pid] = (now, busy, started)
        return {"ramMo": ram, "cpu": cpu}


if _LINUX:
    pids, path_of, listeners, CpuMeter = _linux_pids, _linux_path_of, _linux_listeners, _LinuxCpuMeter
