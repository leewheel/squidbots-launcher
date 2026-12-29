#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""coa_engine.py —— COA 外部引擎

数据流：
  CoAAssistant 插件（COA 3.3.5 客户端 Lua）→ CoAGameParams（Lua 表，magic 353500000001）
  → 本程序 ReadProcessMemory + 魔数扫描（32 位 Lua 5.1：TValue stride=16）
  → 条件 DSL 求值（30+ 函数、$var、{}组、*、列表成员、字符串码）
  → SendInput 发送按键（ALT-CTRL-SHIFT-…，对应插件已绑好的宏/技能）

用法：
  python -I coa_engine.py --list-cycles
  python -I coa_engine.py --class BARBARIAN --cycle "野蛮人-残暴"            # 实机运行
  python -I coa_engine.py --class BARBARIAN --cycle "野蛮人-残暴" --dry --gp ../tests/out/gp_scenario1.json
  python -I coa_engine.py --parse-test <dir-or-ini>                     # 只用 DSL 解析/求值测试
"""
import argparse
import base64
import ctypes
import ctypes.wintypes as wt
import hashlib
import hmac
import json
import os
import re
import secrets
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD_DIR = os.path.dirname(HERE)


def _resolve_data_dir():
    env = os.environ.get("COA_ASSISTANT_DATA_DIR")
    if env and os.path.isdir(env):
        return env
    return os.path.join(BUILD_DIR, "data")


DATA_DIR = _resolve_data_dir()

# --------------------------------------------------------------------------- #
# GameParams 布局（"index 空间"，实际 Lua 数组下标 = index + 10）
# --------------------------------------------------------------------------- #
PLAYERAURA_START = 63
DESTAURA_START = 191             # 每段 63 个光环槽（玩家/目标/焦点/法术格 63/191/319/447）
FOCUSAURA_START = 319
SPELLINFO_START = 447
ARRAY_SHIFT = 10
GP_SIZE = 2300
MAGIC = 353500000001.0
AURA_MAX = 63
SPELL_MAX = 900
UNSAFE_BASE_KEYS = ("W", "A", "S", "D", "Q", "E")
CTRL_MACRO_REQ = 2088      # 外部写入请求序号
CTRL_MACRO_TYPE = 2089     # 1 = 确保当前职业宏存在/最新；2 = 同时重新校对当前职业宏与键位绑定
CTRL_MACRO_ACK = 2090      # 插件写入已处理序号
CTRL_MACRO_CREATED = 2091
CTRL_MACRO_UPDATED = 2092
CTRL_MACRO_EXISTED = 2093
CTRL_MACRO_FAILED = 2094

VK = {"ALT": 0x12, "CTRL": 0x11, "CONTROL": 0x11, "SHIFT": 0x10}
KEY_VK = {"TAB": 0x09, "SPACE": 0x20, "ENTER": 0x0D, "ESC": 0x1B, "BACKSPACE": 0x08}
for _c in "ABCDEFGHIJKLMNOPQRSTUVWXYZ":
    KEY_VK[_c] = ord(_c)
for _d in "0123456789":
    KEY_VK[_d] = ord(_d)
for _i in range(1, 13):
    KEY_VK["F%d" % _i] = 0x70 + _i - 1


def log(*a):
    print("[coa]", *a, flush=True)


# --------------------------------------------------------------------------- #
# 进程枚举 / 运行状态（轻量 Toolhelp32，不依赖 tasklist）
# --------------------------------------------------------------------------- #
class _PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wt.DWORD), ("cntUsage", wt.DWORD), ("th32ProcessID", wt.DWORD),
        ("th32DefaultHeapID", ctypes.c_void_p), ("th32ModuleID", wt.DWORD),
        ("cntThreads", wt.DWORD), ("th32ParentProcessID", wt.DWORD),
        ("pcPriClassBase", ctypes.c_long), ("dwFlags", wt.DWORD),
        ("szExeFile", wt.WCHAR * 260),
    ]


def list_process_pids(image="Ascension.exe"):
    """按镜像名（不区分大小写）返回全部进程 PID。"""
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateToolhelp32Snapshot.restype = wt.HANDLE
    k32.CreateToolhelp32Snapshot.argtypes = [wt.DWORD, wt.DWORD]
    k32.Process32FirstW.argtypes = [wt.HANDLE, ctypes.c_void_p]
    k32.Process32NextW.argtypes = [wt.HANDLE, ctypes.c_void_p]
    k32.CloseHandle.argtypes = [wt.HANDLE]
    snap = k32.CreateToolhelp32Snapshot(0x00000002, 0)  # TH32CS_SNAPPROCESS
    invalid = ctypes.c_void_p(-1).value
    if not snap or snap == invalid:
        return []
    out = []
    target = str(image).lower()
    try:
        pe = _PROCESSENTRY32W()
        pe.dwSize = ctypes.sizeof(pe)
        ok = k32.Process32FirstW(snap, ctypes.byref(pe))
        while ok:
            if pe.szExeFile.lower() == target:
                out.append(int(pe.th32ProcessID))
            ok = k32.Process32NextW(snap, ctypes.byref(pe))
    finally:
        k32.CloseHandle(snap)
    return out


def game_running(image="Ascension.exe"):
    """Ascension.exe 进程是否仍在运行（不打开进程，不需要权限）。"""
    try:
        return bool(list_process_pids(image))
    except Exception:
        return False


def _process_exe_path(pid):
    """返回进程完整可执行文件路径（权限不足/失败时返回空串）。"""
    try:
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.OpenProcess.restype = wt.HANDLE
        k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
        k32.QueryFullProcessImageNameW.restype = wt.BOOL
        k32.QueryFullProcessImageNameW.argtypes = [wt.HANDLE, wt.DWORD, wt.LPWSTR, ctypes.POINTER(wt.DWORD)]
        k32.CloseHandle.argtypes = [wt.HANDLE]
        h = k32.OpenProcess(0x1000, False, int(pid))  # PROCESS_QUERY_LIMITED_INFORMATION
        if not h:
            return ""
        try:
            buf = ctypes.create_unicode_buffer(1024)
            size = wt.DWORD(len(buf))
            if k32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
                return buf.value or ""
        finally:
            k32.CloseHandle(h)
    except Exception:
        pass
    return ""


def detect_running_client_dir(prefer=None, image="Ascension.exe"):
    """从运行中的 Ascension.exe 路径识别实际客户端目录。"""
    try:
        pids = list_process_pids(image)
    except Exception:
        pids = []
    dirs = []
    for pid in pids:
        exe = _process_exe_path(pid)
        if not exe:
            continue
        d = os.path.dirname(exe)
        if os.path.isdir(d) and d not in dirs:
            dirs.append(d)
    if not dirs:
        return ""
    if prefer:
        pn = os.path.normcase(os.path.normpath(prefer))
        for d in dirs:
            if os.path.normcase(os.path.normpath(d)) == pn:
                return d
    return dirs[0]


def resolve_client_dir(client_dir=None):
    """优先使用运行中的 Ascension.exe 所在目录，否则使用配置/默认目录。"""
    return detect_running_client_dir(prefer=client_dir) or (client_dir or DEFAULT_CLIENT_DIR)


# --------------------------------------------------------------------------- #
# GameParams 读取/解码
# --------------------------------------------------------------------------- #
class GameParams:
    def __init__(self, pid=None, dump_path=None, process="Ascension.exe"):
        self.arr = [0.0] * (GP_SIZE + 1)  # 1-based; arr[k] = GameParams[k]
        self.pid = None
        self.proc = None
        self.base = None
        self.stride = 16
        if dump_path:
            data = json.load(open(dump_path))
            for i in range(1, min(GP_SIZE, len(data) - 1) + 1):
                self.arr[i] = float(data[i])
            if self.arr[1] != MAGIC:
                raise RuntimeError("dump magic mismatch: %r" % self.arr[1])
            return
        self.pid = pid or self.find_pid(process)
        self.proc = ProcessReader(self.pid)
        self.base, self.stride = self.proc.scan_magic(self.arr_index_bytes())
        self.refresh()
        base_info = None
        if not self.base or self.base % self.stride != 0 and False:
            raise RuntimeError("GameParams magic not found")

    @staticmethod
    def arr_index_bytes():
        return (AURA_MAX + 1) * 16

    def write_slot(self, index, value):
        """写入 GameParams 槽位的数值 TValue（仅实时游戏进程有效）。"""
        if self.base is None or self.proc is None or not getattr(self.proc, "can_write", False):
            return False
        index = int(index)
        if index < 12 or index > GP_SIZE:
            return False
        addr = self.base + self.stride * (index - 1)
        ok = self.proc.write(addr, struct.pack("<d", float(value)))
        if ok:
            self.arr[index] = float(value)
        return ok

    def request_add_macros(self, timeout=2.0, sync_bind=False):
        """请求插件校对/同步当前职业宏（sync_bind=True 时同时重新绑定键位）。

        返回 {ok, created, updated, existed, failed, error?}
        """
        res = {"ok": False, "created": 0, "updated": 0, "existed": 0, "failed": 0, "error": ""}
        if self.proc is None:
            res["error"] = "未连接游戏进程"
            return res
        if not getattr(self.proc, "can_write", False):
            res["error"] = "无法写入游戏进程（请以管理员身份运行，且与游戏权限一致）"
            return res
        try:
            self.refresh()
            cur = int(self.arr[CTRL_MACRO_REQ]) if 0 <= self.arr[CTRL_MACRO_REQ] < 1e9 else 0
            seq = (cur % 1000000) + 1
            if not self.write_slot(CTRL_MACRO_TYPE, 2.0 if sync_bind else 1.0):
                res["error"] = "写入请求类型失败（OpenProcess 无写权限）"
                return res
            if not self.write_slot(CTRL_MACRO_REQ, float(seq)):
                res["error"] = "写入请求序号失败（OpenProcess 无写权限）"
                return res
            deadline = time.time() + max(0.2, float(timeout))
            while time.time() < deadline:
                time.sleep(0.08)
                self.refresh()
                if int(self.arr[CTRL_MACRO_ACK]) == seq:
                    res["ok"] = True
                    res["created"] = int(self.arr[CTRL_MACRO_CREATED])
                    res["updated"] = int(self.arr[CTRL_MACRO_UPDATED])
                    res["existed"] = int(self.arr[CTRL_MACRO_EXISTED])
                    res["failed"] = int(self.arr[CTRL_MACRO_FAILED])
                    return res
            res["error"] = "插件未响应：请确认已部署新版插件并在游戏内 /reload"
            return res
        except Exception as e:
            res["error"] = repr(e)
            return res

    def find_pid(self, image="Ascension.exe"):
        pids = list_process_pids(image)
        if not pids:
            raise RuntimeError("%s not running" % image)
        return pids[0]

    def refresh(self):
        if self.proc is None:
            return
        size = self.stride * GP_SIZE
        raw = self.proc.read(self.base, size)
        if raw is None or len(raw) < size:
            self.base, self.stride = self.proc.scan_magic(self.arr_index_bytes())
            if not self.base:
                raise RuntimeError("GameParams lost")
            raw = self.proc.read(self.base, size)
        vals = [0.0] * (GP_SIZE + 1)
        for i in range(GP_SIZE):
            vals[i + 1] = struct.unpack_from("<d", raw, self.stride * i)[0]
        if vals[1] != MAGIC:
            # Lua 表被重建/移动
            self.base, self.stride = self.proc.scan_magic(self.arr_index_bytes())
            if not self.base:
                raise RuntimeError("GameParams magic lost")
            raw = self.proc.read(self.base, self.stride * GP_SIZE)
            for i in range(GP_SIZE):
                vals[i + 1] = struct.unpack_from("<d", raw, self.stride * i)[0]
        self.arr = vals

    # ---- 参数解码 ----
    def param(self, p):
        try:
            p = int(p)
        except Exception:
            pass
        p = PARAM_ALIAS.get(p, p)
        vi = p // 100
        off = (p % 100) // 10
        ln = p % 10
        if vi == 0 or off == 0 or ln == 0:
            return self.arr[p + 10] / 1000000.0
        scale = 1.0
        if ln > 4:
            ln -= 4
            scale = 10.0
        packed = int(self.arr[vi + 10])
        shift = (off - ln) * 8
        mask = (1 << (8 * ln)) - 1
        if shift < 0:
            return 0.0
        return ((packed >> shift) & mask) / scale

    # ---- 光环/法术格 ----
    def auras(self, start, limit=AURA_MAX):
        out = {}
        for i in range(1, limit + 1):
            sid = int(self.arr[start + 2 * i + ARRAY_SHIFT])
            if sid <= 0 or sid >= 1000000000:
                break
            p = int(self.arr[start + 1 + 2 * i + ARRAY_SHIFT])
            out[sid] = (((p >> 16) & 0xFFFF) / 10.0, (p >> 8) & 0xFF, p & 0xFF)
        return out

    def spell_cells(self):
        cells = {}
        for i in range(1, SPELL_MAX + 1):
            sid = int(self.arr[SPELLINFO_START + 2 * i + ARRAY_SHIFT])
            if sid <= 0:
                break
            if sid >= 1000000000:
                continue  # 未写入的物品格（GetInventoryItemID 返回 nil 时留下填充值）
            p = int(self.arr[SPELLINFO_START + 1 + 2 * i + ARRAY_SHIFT])
            cells[sid] = {
                "raw": p,
                "usable": p & 0xFF,
                "focus": (p >> 8) & 0xFF,
                "cd": ((p >> 16) & 0xFFFF) / 10.0,
                "casttime": (p >> 32) & 0xFF,
                "count": (p >> 40) & 0xFF,
            }
        return cells


# --------------------------------------------------------------------------- #
# 进程读取（Win32）
# --------------------------------------------------------------------------- #
class MEMORY_BASIC_INFORMATION(ctypes.Structure):
    if ctypes.sizeof(ctypes.c_void_p) == 8:
        _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                    ("AllocationProtect", wt.DWORD), ("PartitionId", wt.WORD), ("__pad", wt.WORD),
                    ("RegionSize", ctypes.c_size_t), ("State", wt.DWORD), ("Protect", wt.DWORD),
                    ("Type", wt.DWORD)]
    else:
        _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p),
                    ("AllocationProtect", wt.DWORD), ("RegionSize", ctypes.c_size_t),
                    ("State", wt.DWORD), ("Protect", wt.DWORD), ("Type", wt.DWORD)]


class ProcessReader:
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.OpenProcess.restype = wt.HANDLE
    k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    k32.ReadProcessMemory.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                      ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
    k32.WriteProcessMemory.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p,
                                       ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]
    k32.VirtualQueryEx.restype = ctypes.c_size_t
    k32.VirtualQueryEx.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t]

    def __init__(self, pid):
        self.pid = pid
        # 优先申请读写权限（宏管理「添加到游戏」需要写控制槽）；不足时退回只读
        self.h = self.k32.OpenProcess(0x0400 | 0x0010 | 0x0020 | 0x0008, False, pid)
        self.can_write = bool(self.h)
        if not self.h:
            self.h = self.k32.OpenProcess(0x0400 | 0x0010, False, pid)
        if not self.h:
            raise OSError(ctypes.get_last_error(), "OpenProcess failed (需要管理员权限?)")

    def read(self, addr, size):
        buf = ctypes.create_string_buffer(size)
        got = ctypes.c_size_t(0)
        if not self.k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, size, ctypes.byref(got)):
            return None
        return buf.raw[:got.value]

    def write(self, addr, data):
        if not getattr(self, "can_write", False):
            return False
        buf = ctypes.create_string_buffer(bytes(data), len(data))
        wrote = ctypes.c_size_t(0)
        if not self.k32.WriteProcessMemory(self.h, ctypes.c_void_p(addr), buf, len(data), ctypes.byref(wrote)):
            return False
        return wrote.value == len(data)

    def regions(self):
        addr = 0
        mbi = MEMORY_BASIC_INFORMATION()
        while self.k32.VirtualQueryEx(self.h, ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi)):
            base = mbi.BaseAddress or 0
            size = mbi.RegionSize
            if mbi.State == 0x1000 and size and size <= 0x40000000:
                if (mbi.Protect & 0xFF) in (0x02, 0x04, 0x08, 0x20, 0x40, 0x80) and not (mbi.Protect & 0x100):
                    yield base, size
            addr = base + size if size else addr + 0x1000
            if addr == 0:
                break

    def scan_magic(self, want_bytes=0):
        pat = struct.pack("<d", MAGIC)
        for base, size in self.regions():
            if base >= 0x80000000:  # 32 位进程地址空间
                continue
            data = self.read(base, size)
            if not data:
                continue
            pos = 0
            while True:
                i = data.find(pat, pos)
                if i < 0:
                    break
                pos = i + 8
                for stride in (16, 24, 12):
                    ok = True
                    for k in range(8):
                        off = i + stride * k
                        if off + 8 > len(data):
                            ok = False
                            break
                        if struct.unpack_from("<d", data, off)[0] != MAGIC + k:
                            ok = False
                            break
                    if ok:
                        return base + i, stride
        return None, 16


# --------------------------------------------------------------------------- #
# DSL：lexer / parser
# --------------------------------------------------------------------------- #
class LexError(Exception):
    pass


def lex(expr):
    toks = []
    i = 0
    n = len(expr)
    while i < n:
        c = expr[i]
        if c in " \t\r\n":
            i += 1
            continue
        if c == '"':
            j = expr.find('"', i + 1)
            if j < 0:
                j = n
            toks.append(("str", expr[i + 1:j]))
            i = j + 1
            continue
        if c.isdigit() or (c == "." and i + 1 < n and expr[i + 1].isdigit()):
            j = i
            dot = False
            while j < n and (expr[j].isdigit() or (expr[j] == "." and not dot)):
                dot = dot or expr[j] == "."
                j += 1
            toks.append(("num", float(expr[i:j])))
            i = j
            continue
        if c == "$":
            j = i + 1
            while j < n and (expr[j].isalnum() or expr[j] == "_" or ord(expr[j]) > 127):
                j += 1
            toks.append(("var", expr[i + 1:j]))
            i = j
            continue
        if c == "{":
            j = expr.find("}", i + 1)
            if j < 0:
                j = n
            toks.append(("group", expr[i + 1:j].strip()))
            i = j + 1
            continue
        if expr.startswith("&&", i) or expr.startswith("||", i):
            toks.append(("op", c))
            i += 2
            continue
        if expr.startswith("!=", i) or expr.startswith("<=", i) or expr.startswith(">=", i):
            toks.append(("op", expr[i:i + 2]))
            i += 2
            continue
        if c in "&|!=<>+":
            toks.append(("op", c))
            i += 1
            continue
        if c == "(":
            toks.append(("lp", c)); i += 1; continue
        if c == ")":
            toks.append(("rp", c)); i += 1; continue
        if c == "[":
            toks.append(("lb", c)); i += 1; continue
        if c == "]":
            toks.append(("rb", c)); i += 1; continue
        if c == ",":
            toks.append(("comma", c)); i += 1; continue
        if c == "*":
            i += 1; continue
        # 裸词（函数名 / 法术名 / 中文）
        j = i
        while j < n and expr[j] not in ' \t\r\n()[]{},&|!=<>+"*':
            j += 1
        if j == i:
            raise LexError("bad char %r at %d in %r" % (c, i, expr))
        toks.append(("word", expr[i:j]))
        i = j
    toks.append(("eof", None))
    return toks


class Parser:
    def __init__(self, toks, src):
        self.t = toks
        self.i = 0
        self.src = src

    def peek(self):
        return self.t[self.i]

    def next(self):
        tok = self.t[self.i]
        self.i += 1
        return tok

    def parse(self):
        node = self.p_or()
        while True:
            t = self.peek()
            if t[0] == "eof":
                break
            if t[0] in ("rb", "rp"):
                self.next()  # 多余的右括号，忽略
                continue
            if t[0] == "op" and t[1] in ("&", "|"):
                self.next()
                if self.peek()[0] in ("eof", "rb", "rp"):
                    continue
                rhs = self.p_and()
                node = ("and", node, rhs) if t[1] == "&" else ("or", node, rhs)
                continue
            if t[0] in ATOM_START or (t[0] == "op" and t[1] == "!"):
                node = ("and", node, self.p_unary())  # 作者漏写 & 的隐式与
                continue
            break
        if self.peek()[0] != "eof":
            raise LexError("trailing %r in %r" % (self.t[self.i:], self.src))
        return node

    def p_or(self):
        node = self.p_and()
        while self.peek()[0] == "op" and self.peek()[1] == "|":
            self.next()
            if self.peek()[0] in ("eof", "rb", "rp"):
                break
            node = ("or", node, self.p_and())
        return node

    def p_and(self):
        node = self.p_unary()
        while True:
            t = self.peek()
            if t[0] == "op" and t[1] == "&":
                self.next()
                if self.peek()[0] in ("eof", "rb", "rp"):
                    break
                node = ("and", node, self.p_unary())
            elif t[0] in ATOM_START or (t[0] == "op" and t[1] == "!"):
                node = ("and", node, self.p_unary())  # 隐式与（漏写 & 的作者笔误）
            else:
                break
        return node

    def p_unary(self):
        k = self.peek()[0]
        if k == "op" and self.peek()[1] == "!":
            self.next()
            return ("not", self.p_unary())
        if k == "op" and self.peek()[1] in ("&", "|"):
            self.next()
            return self.p_unary()
        return self.p_cmp()

    def p_cmp(self):
        node = self.p_sum()
        while True:
            t = self.peek()
            if t[0] == "op" and t[1] in ("=", "!=", "<", "<=", ">", ">="):
                self.next()
                node = ("cmp", t[1], node, self.p_rhs_value())
            else:
                break
        return node

    def p_sum(self):
        node = self.p_atom()
        while self.peek() == ("op", "+"):
            self.next()
            if self.peek()[0] in ("eof", "rb", "rp"):
                break
            node = ("add", node, self.p_atom())
        return node

    def p_rhs_value(self):
        t = self.peek()
        if t[0] == "lb":
            self.next()
            return ("list", self.p_list_items())
        first = self.p_atom()
        if self.peek()[0] != "comma":
            return first
        items = []

        def to_item(n):
            if n[0] == "num":
                return ("num", n[1])
            if n[0] == "str":
                return ("str", n[1])
            if n[0] == "list":
                return None
            return ("str", str(n[1]))

        it = to_item(first)
        if it:
            items.append(it)
        while self.peek()[0] == "comma":
            self.next()
            if self.peek()[0] in ("eof", "rb", "rp"):
                break
            it = to_item(self.p_atom())
            if it:
                items.append(it)
        return ("list", items)

    def p_atom(self):
        t = self.next()
        k = t[0]
        if k == "num":
            return ("num", t[1])
        if k == "str":
            return ("str", t[1])
        if k == "var":
            return ("var", t[1])
        if k == "group":
            return ("group", t[1])
        if k == "lp":
            node = self.p_or()
            if self.peek()[0] == "rp":
                self.next()
            return node
        if k == "lb":
            return ("list", self.p_list_items())
        if k == "word":
            if self.peek()[0] == "lb":
                self.next()
                args = self.p_call_args()
                return ("call", t[1], args)
            return ("str", t[1])
        raise LexError("bad token %r in %r" % (t, self.src))

    def p_list_items(self):
        vals = []
        if self.peek()[0] == "rb":
            self.next()
            return vals
        while True:
            t = self.next()
            if t[0] == "num":
                vals.append(("num", t[1]))
            elif t[0] == "str":
                vals.append(("str", t[1]))
            elif t[0] == "word":
                vals.append(("word", t[1]))
            elif t[0] == "comma":
                continue
            elif t[0] == "rb":
                break
            else:
                raise LexError("bad list item %r in %r" % (t, self.src))
            if self.peek()[0] == "comma":
                self.next()
            elif self.peek()[0] == "rb":
                self.next()
                break
            else:
                break
        return vals

    def p_call_args(self):
        args = []
        if self.peek()[0] == "rb":
            self.next()
            return args
        while True:
            t = self.next()
            if t[0] == "num":
                args.append(("num", t[1]))
            elif t[0] == "str":
                args.append(("str", t[1]))
            elif t[0] == "word":
                args.append(("word", t[1]))
            elif t[0] == "comma":
                continue
            elif t[0] == "rb":
                break
            elif t[0] == "star":
                continue
            else:
                raise LexError("bad arg %r in %r" % (t, self.src))
            if self.peek()[0] == "comma":
                self.next()
            elif self.peek()[0] == "rb":
                self.next()
                break
            else:
                break
        return args


ATOM_START = ("num", "str", "var", "group", "lp", "word")


def parse_expr(expr):
    e = expr.strip()
    force = False
    while e.startswith("*"):
        force = True
        e = e[1:].strip()
    while e and e[0] in "&|,":
        e = e[1:].strip()
    while e and e[-1] in "&|,":
        e = e[:-1].strip()
    if not e:
        return ("num", 1.0), force
    return Parser(lex(e), e).parse(), force


# --------------------------------------------------------------------------- #
# 表达式中文说明 / 编辑器表达式库
# --------------------------------------------------------------------------- #
PARAM_NAMES = {
    "0111": "职业ID", "0121": "天赋", "0164": "插件运行时间", "0326": "自身血量%",
    "0433": "自身血量", "0346": "自身主能量%", "0463": "自身主能量值",
    "0611": "姿态/形态", "0621": "在战斗中", "0657": "战斗已持续秒",
    "0661": "在移动中", "0711": "在队伍中", "0721": "在团队中", "0833": "正在施放的法术ID",
    "0856": "当前施法已耗时", "0865": "当前施法剩余时间", "0933": "刚刚施放的法术ID",
    "0941": "刚刚施法是否成功", "0966": "刚刚施法已过秒", "1033": "最近成功法术ID",
    "1056": "最近成功法术已过秒", "1065": "最近失败法术已过秒", "1333": "最近失败法术名称码",
    "1363": "最近失败原因名称码", "1433": "最近成功法术名称码", "1441": "副手是盾牌",
    "1566": "COA定时器", "1611": "治疗范围人数", "1621": "低于90%人数", "1631": "低于80%人数",
    "1641": "低于60%人数", "1651": "低于40%人数", "1111": "宠物存在", "1136": "宠物血量%",
    "1141": "宠物能量%",
    "0731": "最低血量队友序号", "0741": "最低血量队友血量", "0751": "坦克队友序号",
    "0761": "坦克队友血量", "1151": "最低血量团员序号", "1161": "最低血量团员血量",
    "1251": "坦克团员序号", "1261": "坦克团员血量", "6022": "刚脱战标记",
    "2011": "目标存在", "2021": "目标是友方", "2031": "正在攻击目标", "2041": "自动射击中",
    "2115": "自动射击已过秒", "2125": "主手攻击已过秒", "2135": "副手攻击已过秒",
    "2145": "闪避已过秒", "2155": "招架已过秒", "2165": "格挡已过秒", "2235": "主手攻击剩余秒",
    "2245": "副手攻击剩余秒", "2262": "近战攻击强度比", "2211": "目标职业ID", "2221": "目标类型",
    "2333": "目标ID", "2341": "目标等级", "2351": "目标职责", "2426": "目标血量%",
    "2464": "目标当前血量", "2544": "目标最大血量", "2551": "近战敌人数", "2561": "远程敌人数",
    "2626": "目标能量%", "2664": "目标能量值", "2711": "对目标连击点", "2721": "目标是BOSS",
    "2746": "目标预计死亡秒", "2811": "目标在队伍", "2821": "目标在团队", "2831": "目标是玩家",
    "2841": "目标是自己", "2851": "目标小队序号", "2861": "目标距离",
    "2911": "目标的目标类型", "2936": "目标的目标血量%", "2963": "目标施法ID",
    "3044": "目标施法名称码", "3066": "目标施法已耗时", "3144": "目标的目标施法名称码",
    "3166": "目标的目标施法已耗时", "1733": "目标的目标施法ID",
    "4011": "焦点存在", "4021": "焦点是友方", "4031": "焦点职业ID", "4126": "焦点血量%",
    "4164": "焦点当前血量", "4226": "焦点能量%", "4264": "焦点能量值", "4311": "焦点在队伍",
    "4321": "焦点在团队", "4331": "焦点是玩家", "4341": "焦点是自己", "4351": "焦点的目标类型",
    "4361": "焦点距离", "4426": "焦点的目标血量%", "4453": "焦点施法ID",
    "4544": "焦点施法名称码", "4555": "焦点施法已耗时", "4644": "焦点的目标施法名称码",
    "4666": "焦点的目标施法已耗时", "1863": "焦点ID",
    "1244": "自定义参数1", "1462": "自定义参数2", "1661": "自定义参数3", "1761": "自定义参数4",
    "1811": "自定义参数5", "1821": "自定义参数6", "1831": "自定义参数7", "1911": "自定义参数8",
    "1921": "自定义参数9", "1931": "自定义参数10", "1941": "自定义参数11", "1951": "自定义参数12",
    "1961": "自定义参数13", "1511": "自定义参数14", "1521": "自定义参数15", "1531": "自定义参数16",
    "1541": "自定义参数17", "2361": "自定义参数18", "1741": "自定义参数19", "2051": "自定义参数20",
    "2061": "自定义参数21",
}

# COA 专属参数（插件 OutputParam 写入）：法力%/能量%/符文能量%/真实公共 GCD 剩余
PARAM_NAMES.update({
    "4726": "法力%",
    "4746": "能量%",
    "4766": "符文能量%",
    "4826": "公共GCD剩余秒",
})

# 旧版编号兼容别名：0533 副能量值实际写入 6053；4566 焦点施法剩余实际写入 4565
# （原 4566 与 4555 在槽 45 位域重叠，0533 与 0511-0541 在槽 5 位域重叠，故挪到空闲槽）
PARAM_ALIAS = {533: 6053, 4566: 4565}

PARAM_NAMES.update({
    "0366": "副能量 %",
    "0533": "副能量值",
    "0511": "符文/资源 1（鲜血）",
    "0521": "符文/资源 2（冰霜）",
    "0531": "符文/资源 3（邪恶）",
    "0541": "符文/资源 4（死亡）",
    "0551": "主手附魔剩余秒",
    "0561": "副手附魔剩余秒",
    "3211": "目标在近战范围内 1/0",
    "3221": "能量类型 0法力/1怒气/2集中/3能量/6符文",
    "3231": "目标在冲锋/拦截范围内 1/0",
    "3263": "自身最大血量",
    "4566": "焦点施法剩余时间",
    "4846": "目标施法剩余时间",
    "4866": "焦点目标施法剩余时间",
    "6061": "队伍/团队人数",
    "6111": "自身近战暴击 %",
    "6121": "自身法术暴击 %",
    "6131": "自身移动速度 %",
    "6141": "目标精英/稀有等级 0普通/1精英/2稀有精英/3首领",
    "6151": "目标正在施法 1/0",
    "6222": "自身攻击强度",
    "6242": "自身法术强度",
    "6262": "自身护甲",
})

# 布尔参数在说明里的正/反中文（Param[id]=1 / =0）
PARAM_BOOL_TEXT = {
    "0621": ("在战斗中", "不在战斗中"),
    "2011": ("目标存在", "没有目标"),
    "2021": ("目标是友方", "目标不是友方"),
    "2031": ("正在自动攻击", "未在自动攻击"),
    "2041": ("自动射击中", "未在自动射击"),
    "0661": ("正在移动", "站定不动"),
    "1111": ("宠物存在", "宠物不存在"),
    "4011": ("焦点存在", "焦点不存在"),
    "4021": ("焦点是友方", "焦点不是友方"),
    "1441": ("副手是盾牌", "副手不是盾牌"),
    "2721": ("目标是BOSS", "目标不是BOSS"),
    "2831": ("目标是玩家", "目标不是玩家"),
    "2841": ("目标是自己", "目标不是自己"),
    "0711": ("在队伍中", "不在队伍中"),
    "0721": ("在团队中", "不在团队中"),
    "3211": ("目标在近战范围内", "目标不在近战范围内"),
    "3231": ("目标在冲锋/拦截范围内", "目标不在冲锋/拦截范围内"),
    "6151": ("目标正在施法", "目标未在施法"),
}

FUNC_DESC = {
    "spellusable": "{0} 可用",
    "spellnotusable": "{0} 不可用",
    "spellcd": "{0} 冷却剩余",
    "spellpast": "{0} 最近施放已过时间",
    "castpast": "{0} 上次施法已过时间",
    "castingtime": "{0} 施法时间",
    "spellcount": "{0} 层数",
    "havebuff": "自身有 {0}",
    "havenobuff": "自身没有 {0}",
    "buffleft": "自身 {0} 剩余时间",
    "buffnum": "自身 {0} 层数",
    "hasdebuff": "目标有 {0}（任意来源）",
    "hasnodebuff": "目标没有 {0}（任意来源）",
    "debuffleft": "目标 {0} 剩余时间（任意来源）",
    "debuffnum": "目标 {0} 层数（任意来源）",
    "hasdebuffa": "目标有 {0}（任意来源，兼容）",
    "hasnodebuffa": "目标没有 {0}（任意来源，兼容）",
    "debufflefta": "目标 {0} 剩余时间（任意来源，兼容）",
    "debuffnuma": "目标 {0} 层数（任意来源，兼容）",
    "focusspellusable": "焦点 {0} 可用",
    "focushasdebuff": "焦点有 {0}（任意来源）",
    "focushasnodebuff": "焦点没有 {0}（任意来源）",
    "focusdebuffleft": "焦点 {0} 剩余时间（任意来源）",
    "focusdebuffnum": "焦点 {0} 层数（任意来源）",
    "focushasdebuffa": "焦点有 {0}（任意来源，兼容）",
    "focushasnodebuffa": "焦点没有 {0}（任意来源，兼容）",
    "focusdebufflefta": "焦点 {0} 剩余时间（任意来源，兼容）",
    "focusdebuffnuma": "焦点 {0} 层数（任意来源，兼容）",
    "itemusable": "{0} 可用",
    "itemcd": "{0} 冷却剩余",
}

CMP_SYMBOLS = {"=": "=", "!=": "≠", ">": ">", ">=": "≥", "<": "<", "<=": "≤"}
ITEM_SLOT_NAMES = {"1010": "手套(1010)", "1013": "饰品1(1013)", "1014": "饰品2(1014)"}
_ID2NAME_CACHE = {}


def _reverse_names(names_map=None):
    nm = names_map if names_map is not None else load_names_map()
    key = id(nm)
    cache = _ID2NAME_CACHE.get(key)
    if cache is not None and cache[0] is nm:
        return cache[1]
    rev = {}
    for name, ids in (nm or {}).items():
        for sid in ids:
            try:
                rev.setdefault(int(sid), name)
            except Exception:
                pass
    _ID2NAME_CACHE[key] = (nm, rev)
    return rev


def _fmt_arg_token(kind, val, cycle=None, rev=None):
    s = str(val).strip()
    if kind == "num":
        iv = int(val)
        if rev and iv in rev:
            return rev[iv]
        return str(iv)
    if s.isdigit():
        iv = int(s)
        if rev and iv in rev:
            return rev[iv]
        return s
    return s


def _fmt_args(args, cycle=None, names_map=None):
    rev = _reverse_names(names_map)
    # 循环自己的 IDMAP-USER 名称优先（如 12294..30330 -> 致死打击）
    idmap_names = {}
    if cycle is not None:
        for nm, ids in (getattr(cycle, "idmap", None) or {}).items():
            for sid in ids:
                idmap_names.setdefault(int(sid), []).append(nm)
    parts = []
    for kind, val in (args or []):
        s = str(val).strip()
        if kind == "num" or s.isdigit():
            iv = int(float(val))
            nm = None
            cands = idmap_names.get(iv) or []
            if cands:
                # 选一个覆盖参数里最多 ID 的名字（等级组都是同一个技能名）
                best, best_n = None, 0
                for c in cands:
                    ids = set((cycle.idmap or {}).get(c) or [])
                    n = 0
                    for k2, v2 in (args or []):
                        sv = str(v2).strip()
                        if k2 == "num" or sv.isdigit():
                            try:
                                if int(float(v2)) in ids:
                                    n += 1
                            except Exception:
                                pass
                    if n > best_n:
                        best, best_n = c, n
                nm = best
            if nm is None and rev and iv in rev:
                nm = rev[iv]
            parts.append(nm or str(iv))
        else:
            parts.append(s)
    if not parts:
        return "?"
    uniq = []
    for p in parts:
        if p not in uniq:
            uniq.append(p)
    if len(uniq) == 1:
        return uniq[0]
    return "、".join(uniq[:4]) + ("等" if len(uniq) > 4 else "")


def _operand_text(node, cycle, names_map):
    k = node[0]
    if k == "call":
        fn = node[1].strip().lower()
        if fn == "param":
            args = node[2]
            pid = str(int(args[0][1])) if args and args[0][0] == "num" else ""
            return PARAM_NAMES.get(pid.zfill(4), "参数[%s]" % pid)
        tpl = FUNC_DESC.get(fn)
        if fn in ("itemusable", "itemcd"):
            vals = []
            for kind, val in (node[2] or []):
                sv = str(val).strip()
                if kind == "num" or sv.isdigit():
                    try:
                        sv = str(int(float(val)))
                    except Exception:
                        pass
                vals.append(ITEM_SLOT_NAMES.get(sv, sv))
            argtxt = "、".join(vals) if vals else "?"
        else:
            argtxt = _fmt_args(node[2], cycle, names_map)
        if tpl:
            return tpl.format(argtxt)
        return "%s[%s]" % (node[1], argtxt)
    if k == "str":
        return str(node[1])
    if k == "num":
        v = node[1]
        return str(int(v)) if abs(v - int(v)) < 1e-9 else ("%g" % v)
    if k == "var":
        return "变量[%s]" % node[1]
    if k == "group":
        return "分组[%s]" % node[1]
    return "?"


def _render_node(node, parent_prec, cycle, names_map):
    k = node[0]
    if k == "or" or k == "and":
        prec = 1 if k == "or" else 2
        a = _render_node(node[1], prec, cycle, names_map)
        b = _render_node(node[2], prec, cycle, names_map)
        if k == "or":
            if node[1][0] == "and":
                a = "（" + a + "）"
            if node[2][0] == "and":
                b = "（" + b + "）"
        joiner = " 或 " if k == "or" else " 且 "
        txt = a + joiner + b
        if prec < parent_prec:
            return "（" + txt + "）"
        return txt
    if k == "not":
        inner = _render_node(node[1], 0, cycle, names_map)
        if node[1][0] in ("and", "or"):
            inner = "（" + inner + "）"
        txt = "非（%s）" % inner
        return txt
    if k == "cmp":
        op = node[1]
        lhs = node[2]
        rhs = node[3]
        # Param[0621]=1 / Param[3211]=1 这类布尔参数直接翻成中文
        if lhs[0] == "call" and lhs[1].strip().lower() == "param" and lhs[2] and lhs[2][0][0] == "num":
            pid = "%04d" % int(lhs[2][0][1])
            if rhs[0] != "list" and op in ("=", "!="):
                try:
                    rv = float(rhs[1]) if rhs[0] == "num" else float(str(rhs[1]))
                except Exception:
                    rv = None
                if pid in PARAM_BOOL_TEXT and rv in (0.0, 1.0):
                    yes, no = PARAM_BOOL_TEXT[pid]
                    want_yes = (rv == 1.0) if op == "=" else (rv == 0.0)
                    return yes if want_yes else no
        ltxt = _operand_text(lhs, cycle, names_map)
        if rhs[0] == "list":
            vals = []
            rev = _reverse_names(names_map)
            idmap_names = {}
            if cycle is not None:
                for nm, ids in (getattr(cycle, "idmap", None) or {}).items():
                    for sid in ids:
                        idmap_names.setdefault(int(sid), nm)
            for kind, val in rhs[1]:
                s = str(val).strip()
                if kind == "num" or s.isdigit():
                    iv = int(float(val))
                    vals.append(idmap_names.get(iv) or rev.get(iv) or str(iv))
                else:
                    vals.append(s)
            uniq = []
            for v in vals:
                if v not in uniq:
                    uniq.append(v)
            vs = "、".join(uniq[:4]) + ("等" if len(uniq) > 4 else "")
            if op == "=":
                return "%s 属于 [%s]" % (ltxt, vs)
            if op == "!=":
                return "%s 不属于 [%s]" % (ltxt, vs)
            return "%s %s [%s]" % (ltxt, CMP_SYMBOLS.get(op, op), vs)
        rtxt = _operand_text(rhs, cycle, names_map)
        return "%s %s %s" % (ltxt, CMP_SYMBOLS.get(op, op), rtxt)
    if k == "add":
        return "%s + %s" % (_render_node(node[1], 4, cycle, names_map),
                           _render_node(node[2], 4, cycle, names_map))
    if k == "call":
        fn = node[1].strip().lower()
        if fn == "param":
            args = node[2]
            pid = "%04d" % int(args[0][1]) if args and args[0][0] == "num" else ""
            if pid in PARAM_BOOL_TEXT:
                return PARAM_BOOL_TEXT[pid][0]
            return PARAM_NAMES.get(pid, "参数[%s]" % pid)
        return _operand_text(node, cycle, names_map)
    if k == "str":
        return str(node[1])
    if k == "num":
        v = node[1]
        return "真" if v else "假"
    if k == "var":
        return "变量[%s]" % node[1]
    if k == "group":
        return "分组[%s]" % node[1]
    return str(node)


def describe_expr(expr_or_ast, cycle=None, names_map=None):
    """把条件表达式渲染成中文说明（供循环详情/编辑器展示）。
    支持字符串（自动去掉 '*' 前缀）或已解析的 AST；解析失败时返回原表达式并标注有误。"""
    ast = expr_or_ast
    raw = ""
    if isinstance(expr_or_ast, str):
        raw = expr_or_ast.strip()
        e = raw
        while e.startswith("*"):
            e = e[1:].strip()
        if not e:
            return "总是成立"
        try:
            ast, _f = parse_expr(e)
        except Exception:
            return "表达式有误：%s" % raw
    try:
        return _render_node(ast, 0, cycle, names_map)
    except Exception:
        return raw or str(expr_or_ast)


def make_atom_dsl(func=None, param=None, args=None, op="", value="", negate=False):
    """构造一个原子表达式（编辑器「新增表达式」用）。
    func='Param' 时用 param；否则 func 为函数名，args 为字符串/字符串列表。"""
    if func == "Param":
        base = "Param[%s]" % str(param).strip()
    else:
        if isinstance(args, (list, tuple)):
            a = ",".join(str(x).strip() for x in args if str(x).strip())
        else:
            a = str(args or "").strip()
        base = "%s[%s]" % (str(func).strip(), a)
    if negate:
        base = "!" + base
    if op in ("=", "!=", ">", ">=", "<", "<="):
        v = str(value).strip()
        if v != "":
            base += op + v
    return base


def _strip_outer_parens(s):
    s = s.strip()
    while len(s) >= 2 and s[0] == "(" and s[-1] == ")":
        depth = 0
        ok = True
        for i, ch in enumerate(s):
            if ch == "(":
                depth += 1
            elif ch == ")":
                depth -= 1
                if depth == 0 and i != len(s) - 1:
                    ok = False
                    break
        if not ok or depth != 0:
            break
        s = s[1:-1].strip()
    return s


def _split_top_logic(s):
    """按顶层 & / | 拆分子表达式，返回 [(op, part), ...]（op 为第一个之前的 ''）。"""
    parts = []
    depth = 0
    inq = False
    start = 0
    last_op = ""
    i = 0
    n = len(s)
    while i < n:
        c = s[i]
        if c == '"':
            inq = not inq
            i += 1
            continue
        if inq:
            i += 1
            continue
        if c in "([{":
            depth += 1
            i += 1
            continue
        if c in ")]}":
            depth = max(0, depth - 1)
            i += 1
            continue
        if depth == 0 and c in "&|":
            if i + 1 < n and s[i + 1] == c:
                i += 1
            parts.append((last_op, s[start:i].strip()))
            last_op = c
            i += 1
            start = i
            continue
        i += 1
    parts.append((last_op, s[start:].strip()))
    return parts


def split_condition_clauses(expr):
    """把条件（可带 '*' 前缀）拆成 (no_gcd, [(连接词, 子表达式), ...])。
    顶层是同类 & 或 | 时逐项拆开；混合/单条则整体作为一条。解析失败保底整条返回。"""
    e = str(expr or "").strip()
    no_gcd = False
    while e.startswith("*"):
        no_gcd = True
        e = e[1:].strip()
    while e and e[0] in "&|,":
        e = e[1:].strip()
    while e and e[-1] in "&|,":
        e = e[:-1].strip()
    if not e:
        return no_gcd, []
    inner = _strip_outer_parens(e)
    parts = _split_top_logic(inner)
    ops = set(op for op, p in parts if op)
    if len(parts) > 1 and len(ops) == 1 and all(p for _, p in parts):
        word = "或" if next(iter(ops)) == "|" else "且"
        out = []
        for idx, (_op, part) in enumerate(parts):
            out.append(("" if idx == 0 else word, part.strip()))
        return no_gcd, out
    return no_gcd, [("", e)]


def _has_top_level_logic(s):
    return any(op for op, _p in _split_top_logic(s) if op)


def compose_condition(no_gcd, clauses):
    """clauses=[(连接词, 子表达式)] -> 合并后的表达式文本（no_gcd 时加 '*' 前缀）。"""
    segs = []
    for idx, item in enumerate(clauses or []):
        try:
            join, raw = item
        except Exception:
            join, raw = "", str(item)
        raw = str(raw or "").strip()
        if not raw:
            continue
        if segs:
            op = "|" if str(join).strip() in ("或", "|", "OR", "or") else "&"
            if _has_top_level_logic(raw):
                raw = "(" + raw + ")"
            segs.append(op)
            segs.append(raw)
        else:
            if _has_top_level_logic(raw) and len(clauses) > 1:
                raw = "(" + raw + ")"
            segs.append(raw)
    body = "".join(segs)
    if body and no_gcd:
        body = "*" + body
    return body


# --------------------------------------------------------------------------- #
# 公共 GCD（'*' 前缀 = 此技能不需公共冷却时间）
# --------------------------------------------------------------------------- #
NO_GCD_STEP_SKILLS = ("IDLE", "idle", "停止按键")
GCD_DEFAULT_SECS = 1.5


def is_no_gcd_step(step):
    """该步骤是否“不需公共冷却时间（GCD）”（INI 表达式前缀 '*' / no_gcd 字段）。"""
    if not step:
        return False
    if step.get("force") or step.get("no_gcd"):
        return True
    return str(step.get("skill", "")).strip() in NO_GCD_STEP_SKILLS


def gcd_seconds(gp=None):
    """本次施放触发的公共 GCD 秒数（COA 技能表 GCD 为 1.5s 档；保留接口便于后续扩展）。"""
    return GCD_DEFAULT_SECS


# --------------------------------------------------------------------------- #
# 私有循环保护（混淆 + 认证加密；不公开源码的共享循环与本地缓存均使用）
# --------------------------------------------------------------------------- #
_SEAL_MAGIC = b"COAS1"
_SEAL_CONTEXT = b"coa-assistant/cycle/v1"
_SEAL_MASK = bytes.fromhex("b9cd5d54e9f48adfcb8c26e2eee0ea541950ce095f2128b527f887f5f44b1292")
_SEAL_CORE = bytes.fromhex("e7b935f8f06453a4215171bb5781c376b5722787f312382ebbac1592f69169de")


def _seal_secret():
    return bytes(a ^ b for a, b in zip(_SEAL_CORE, _SEAL_MASK))


def _seal_keys(salt, context=_SEAL_CONTEXT):
    master = hashlib.sha512(b"coa-seal-v1|" + context + b"|" + _seal_secret()).digest()
    enc = hmac.new(master, b"enc|" + salt, hashlib.sha256).digest()
    mac = hmac.new(master, b"mac|" + salt, hashlib.sha256).digest()
    return enc, mac


def seal_bytes(data, context=_SEAL_CONTEXT):
    """压缩 + SHAKE 流加密 + HMAC-SHA256 认证，返回带魔数的二进制。"""
    raw = bytes(data or b"")
    comp = zlib.compress(raw, 9)
    salt = secrets.token_bytes(16)
    nonce = secrets.token_bytes(16)
    enc_key, mac_key = _seal_keys(salt, context)
    stream = hashlib.shake_256(enc_key + nonce + context).digest(len(comp))
    ct = bytes(a ^ b for a, b in zip(comp, stream))
    tag = hmac.new(mac_key, _SEAL_MAGIC + context + salt + nonce + ct, hashlib.sha256).digest()
    return _SEAL_MAGIC + salt + nonce + tag + ct


def open_sealed_bytes(blob, context=_SEAL_CONTEXT):
    """校验并还原 seal_bytes 的输出；损坏/被改动时抛 ValueError。"""
    b = bytes(blob or b"")
    if len(b) < 5 + 16 + 16 + 32 or b[:5] != _SEAL_MAGIC:
        raise ValueError("私有循环数据格式无效")
    salt, nonce, tag, ct = b[5:21], b[21:37], b[37:69], b[69:]
    enc_key, mac_key = _seal_keys(salt, context)
    want = hmac.new(mac_key, _SEAL_MAGIC + context + salt + nonce + ct, hashlib.sha256).digest()
    if not hmac.compare_digest(tag, want):
        raise ValueError("私有循环校验失败（内容被改动或损坏）")
    stream = hashlib.shake_256(enc_key + nonce + context).digest(len(ct))
    comp = bytes(a ^ b for a, b in zip(ct, stream))
    try:
        return zlib.decompress(comp)
    except Exception as e:
        raise ValueError("私有循环解压失败：%r" % (e,))


def seal_text(text, context=_SEAL_CONTEXT):
    return base64.b64encode(seal_bytes(str(text).encode("utf-8"), context)).decode("ascii")


def open_sealed_text(b64_text, context=_SEAL_CONTEXT):
    try:
        blob = base64.b64decode(str(b64_text or "").encode("ascii"), validate=True)
    except Exception:
        raise ValueError("私有循环 Base64 无效")
    return open_sealed_bytes(blob, context).decode("utf-8")


def is_sealed_bytes(raw):
    return bytes(raw or b"")[:5] == _SEAL_MAGIC


# --------------------------------------------------------------------------- #
# 共享循环服务器 HTTP 客户端（服务端接口由 COA 作者实现，协议见 DELIVERY.md）
# --------------------------------------------------------------------------- #
def share_http_json(base_url, path, method="GET", payload=None, token="", timeout=12):
    base = str(base_url or "").strip().rstrip("/")
    if not base:
        raise ValueError("未配置共享服务器地址（请到「选项设置 → 共享服务器」填写）")
    if not re.match(r"^https?://", base, re.I):
        base = "https://" + base
    url = base + "/" + str(path or "").lstrip("/")
    data = None
    if payload is not None:
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    headers = {"Accept": "application/json", "User-Agent": "COAHelper/1.0"}
    if data is not None:
        headers["Content-Type"] = "application/json; charset=utf-8"
    if str(token or "").strip():
        headers["Authorization"] = "Bearer " + str(token).strip()
    req = urllib.request.Request(url, data=data, headers=headers, method=str(method or "GET").upper())
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
    except urllib.error.HTTPError as e:
        detail = ""
        try:
            raw_err = e.read().decode("utf-8", "replace")
            err_obj = json.loads(raw_err)
            detail = str(err_obj.get("error") or err_obj.get("message") or "") if isinstance(err_obj, dict) else ""
        except Exception:
            detail = ""
        raise RuntimeError("共享服务器返回 HTTP %s%s" % (e.code, ("：" + detail) if detail else ""))
    except urllib.error.URLError as e:
        raise RuntimeError("无法连接共享服务器：%s" % (getattr(e, "reason", e),))
    except Exception as e:
        raise RuntimeError("共享服务器请求失败：%r" % (e,))
    if not raw:
        return {}
    try:
        obj = json.loads(raw.decode("utf-8"))
    except Exception:
        raise RuntimeError("共享服务器返回格式异常（非 JSON）")
    if not isinstance(obj, dict):
        raise RuntimeError("共享服务器返回格式异常")
    if obj.get("ok") is False:
        raise RuntimeError(str(obj.get("error") or obj.get("message") or "共享服务器拒绝请求"))
    return obj


def share_health(base_url, token="", timeout=8):
    return share_http_json(base_url, "/api/v1/health", token=token, timeout=timeout)


def share_list_cycles(base_url, token="", class_token="", timeout=12):
    path = "/api/v1/cycles"
    if class_token:
        path += "?class_token=" + urllib.parse.quote(str(class_token), safe="")
    obj = share_http_json(base_url, path, token=token, timeout=timeout)
    cycles = obj.get("cycles")
    if cycles is None:
        cycles = []
    if not isinstance(cycles, list):
        raise RuntimeError("共享服务器 cycles 字段格式异常")
    return obj


def share_get_cycle(base_url, token="", cycle_id="", timeout=12):
    cid = urllib.parse.quote(str(cycle_id or ""), safe="")
    if not cid:
        raise ValueError("缺少共享循环 ID")
    return share_http_json(base_url, "/api/v1/cycles/" + cid, token=token, timeout=timeout)


def share_publish_cycle(base_url, token="", payload=None, timeout=20):
    return share_http_json(base_url, "/api/v1/cycles", method="POST",
                           payload=payload or {}, token=token, timeout=timeout)


def share_delete_cycle(base_url, token="", cycle_id="", timeout=12):
    cid = urllib.parse.quote(str(cycle_id or ""), safe="")
    if not cid:
        raise ValueError("缺少共享循环 ID")
    return share_http_json(base_url, "/api/v1/cycles/" + cid, method="DELETE",
                           token=token, timeout=timeout)


# --------------------------------------------------------------------------- #
# 循环 INI 加载
# --------------------------------------------------------------------------- #
def read_text(path):
    raw = open(path, "rb").read()
    if is_sealed_bytes(raw):
        return open_sealed_bytes(raw).decode("utf-8")
    for enc in ("gbk", "utf-8", "gb18030"):
        try:
            return raw.decode(enc)
        except Exception:
            pass
    return raw.decode("gbk", "ignore")


def parse_ini_sections(text):
    out = {}
    cur = None
    for line in text.splitlines():
        s = line.strip()
        if not s:
            continue
        if s.startswith("[") and s.endswith("]"):
            cur = s[1:-1]
            out.setdefault(cur, [])
            continue
        if cur is None:
            continue
        if "=" in line:
            k, v = line.split("=", 1)
            out[cur].append((k.strip(), v))
    return out


class Cycle:
    def __init__(self, path, name=None):
        self.path = path
        self.file = os.path.basename(path)
        text = read_text(path)
        ini = parse_ini_sections(text)
        special = ("MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2")
        names = [s for s in ini if s not in special]
        if not names:
            raise ValueError("no cycle section in " + path)
        self.name = name or names[0]
        if self.name not in ini:
            # 允许按文件名/子串匹配
            cands = [s for s in names if self.name in s or s in self.name]
            if not cands:
                raise KeyError("cycle %r not found in %s (%s)" % (self.name, path, names))
            self.name = cands[0]
        self.idmap = {}
        for k, v in ini.get("IDMAP-USER", []):
            ids = []
            body = v.split(":", 1)[0]
            for x in body.split(","):
                x = x.strip()
                if x.isdigit():
                    ids.append(int(x))
            if ids:
                self.idmap[k.strip()] = ids
        self.macros = {}
        for k, v in ini.get("MACROS", []):
            self.macros[k] = v.replace("/r/n", "\n").strip()
        self.groups = {}
        self.vars = {}
        self.steps = []
        self.parse_errors = []
        conds = []
        for k, v in ini[self.name]:
            m = re.match(r"Condition(\d+)$", k, re.I)
            if not m:
                continue
            body = v.strip()
            if ":" not in body:
                continue
            skill, expr = body.split(":", 1)
            conds.append((int(m.group(1)), skill.strip(), expr.strip()))
        conds.sort(key=lambda x: x[0])
        # 条件里正向要求「目标是友方」Param[2021]（且不是 !Param[2021]）的循环
        # （治疗/辅助循环）才允许以友方目标输出；只出现在 IDLE/TAB 清理行里不算。
        self.allows_friendly = False
        for _num, _skill, _expr in conds:
            if _skill in ("IDLE", "idle", "停止按键", "TAB", "tab", "(宏)TAB"):
                continue
            for _m in re.finditer(r"Param\[0?2021\]", _expr, re.I):
                if not _expr[:_m.start()].rstrip().endswith("!"):
                    self.allows_friendly = True
                    break
            if self.allows_friendly:
                break
        for num, skill, expr in conds:
            try:
                ast, force = parse_expr(expr)
            except Exception as e:
                self.parse_errors.append((num, skill, expr, str(e)))
                continue
            if skill.startswith("{") and skill.endswith("}") and skill.count("{") == 1:
                self.groups[skill[1:-1].strip()] = ast
                continue
            if skill.startswith("$"):
                self.vars[skill[1:].strip()] = ast
                continue
            self.steps.append({"num": num, "skill": skill, "expr": expr, "ast": ast, "force": force})

    def raw_conditions(self):
        return self.steps


def load_keyset(path=None):
    path = path or os.path.join(DATA_DIR, "keyset_coa.json")
    return json.load(open(path, encoding="utf-8"))


# --------------------------------------------------------------------------- #
# 每循环技能勾选（禁用步骤）持久化：data/cycle_disabled.json
# --------------------------------------------------------------------------- #
CYCLE_DISABLED_FILE = "cycle_disabled.json"


def cycle_control_key(class_token, cycle_name):
    return "%s/%s" % (class_token, cycle_name)


def cycle_disabled_path():
    return os.path.join(DATA_DIR, CYCLE_DISABLED_FILE)


def load_cycle_disabled(path=None):
    """返回 {'CLASS/循环名': [步骤号, ...]}；坏文件/不存在返回 {}。"""
    p = path or cycle_disabled_path()
    try:
        with open(p, encoding="utf-8") as f:
            data = json.load(f)
    except Exception:
        return {}
    cycles = data.get("cycles") if isinstance(data, dict) else None
    if not isinstance(cycles, dict):
        return {}
    out = {}
    for k, v in cycles.items():
        nums = []
        if isinstance(v, list):
            for x in v:
                try:
                    nums.append(int(x))
                except Exception:
                    pass
        if nums:
            out[str(k)] = sorted(set(nums))
    return out


def save_cycle_disabled(mapping, path=None):
    p = path or cycle_disabled_path()
    try:
        os.makedirs(os.path.dirname(p) or ".", exist_ok=True)
        tmp = p + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump({"version": 1, "cycles": mapping}, f, ensure_ascii=False, indent=2)
        os.replace(tmp, p)
        return True
    except Exception:
        return False


def get_disabled_steps(class_token, cycle_name, path=None):
    key = cycle_control_key(class_token, cycle_name)
    vals = load_cycle_disabled(path).get(key, [])
    return set(int(x) for x in vals)


def set_disabled_steps(class_token, cycle_name, nums, path=None):
    mapping = load_cycle_disabled(path)
    key = cycle_control_key(class_token, cycle_name)
    vals = sorted(set(int(x) for x in nums))
    if vals:
        mapping[key] = vals
    else:
        mapping.pop(key, None)
    return save_cycle_disabled(mapping, path)


# --------------------------------------------------------------------------- #
# 键位同步（对齐 SMProbe 同步职业按键：学习用户改动 / 同步全部循环 / 备份 / 幂等）
# --------------------------------------------------------------------------- #
_SYNC_ENTRY_RE = re.compile(r'kind\s*=\s*"(macro|spell)",\s*key\s*=\s*"([^"]*)",\s*name\s*=\s*"([^"]+)"')
_SYNC_KEY_RE = re.compile(r"^(ALT|CTRL|SHIFT)-(?:[A-Z0-9]|F(?:[1-9]|1[0-2]))$")
_SYNC_TIERS = ("ALT-", "CTRL-", "SHIFT-")
_SYNC_BASES = [c for c in "BCFGHIJKLMNOPRTUVXYZ"] + list("0123456789") + ["F%d" % i for i in range(1, 13)]


def _sync_valid_key(k):
    k = str(k or "").strip().upper()
    return bool(_SYNC_KEY_RE.match(k)) and k != "ALT-F4" and not is_unsafe_combo(k)


def _sync_entries_span(src, cidx):
    """按括号配平返回 CoAKeyData.lua 职业块 entries = { ... } 的内容区间。"""
    m = re.search(r"\[%d\]\s*=\s*\{" % int(cidx), src)
    if not m:
        return None
    e = src.find("entries", m.end(), m.end() + 500)
    if e < 0:
        return None
    brace = src.find("{", e, e + 60)
    if brace < 0:
        return None
    depth = 0
    in_str = False
    esc = False
    i = brace
    n = len(src)
    while i < n:
        ch = src[i]
        if in_str:
            if esc:
                esc = False
            elif ch == "\\":
                esc = True
            elif ch == '"':
                in_str = False
        else:
            if ch == '"':
                in_str = True
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    return brace + 1, i
        i += 1
    return None


def _sync_load_state(path):
    try:
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
        if isinstance(data, dict):
            data.setdefault("version", 1)
            if not isinstance(data.get("classes"), dict):
                data["classes"] = {}
            return data
    except Exception:
        pass
    return {"version": 1, "classes": {}}


def _sync_write_json(path, data):
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    os.replace(tmp, path)


def _sync_decode_text(path):
    """按 UTF-8 优先解码（SavedVariables 为 UTF-8；短文件不能被 gbk 误解码）。"""
    raw = open(path, "rb").read()
    for enc in ("utf-8-sig", "gbk", "gb18030"):
        try:
            return raw.decode(enc)
        except Exception:
            pass
    return raw.decode("utf-8", "ignore")


def _sync_lua_unescape(s):
    def _rep(m):
        ch = m.group(1)
        return {"n": "\n", "r": "\r", "t": "\t", "\\": "\\", '"': '"', "'": "'"}.get(ch, ch)
    return re.sub(r"\\(.)", _rep, s)


def _sync_lua_table_span(text, key):
    """在 WoW SavedVariables 文本中定位 key 对应表的 {...} 内容区间。"""
    pat = re.compile(r'(?:\[\s*["\']%s["\']\s*\]|(?<![\w])%s)\s*=\s*\{' % (
        re.escape(key), re.escape(key)))
    m = pat.search(text)
    if not m:
        return None
    brace = text.find("{", m.start())
    if brace < 0:
        return None
    depth, quote, esc, i, n = 0, "", False, brace, len(text)
    while i < n:
        ch = text[i]
        if quote:
            if esc:
                esc = False
            elif ch == "\\":
                esc = True
            elif ch == quote:
                quote = ""
        else:
            if ch == '"' or ch == "'":
                quote = ch
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    return brace + 1, i
        i += 1
    return None


def _savedvars_class_from_text(text):
    """从 CoAAssistant.lua 提取当前角色职业 token（bind_meta.class_name 或 diag UnitClass）。"""
    if not text:
        return ""
    m = re.search(r'\[\s*["\']class_name["\']\s*\]\s*=\s*["\']([A-Z]+)["\']', text)
    if m:
        return m.group(1).strip().upper()
    m = re.search(r'UnitClass=[^"/\n]+/([A-Z]+)/', text)
    return m.group(1).strip().upper() if m else ""


def _account_bundles(client_dir, var_file):
    """枚举 WTF/Account 下每个账号的 SavedVariables 与 bindings-cache。"""
    wtf = os.path.join(client_dir or DEFAULT_CLIENT_DIR, "WTF", "Account")
    out = []
    if not os.path.isdir(wtf):
        return out
    try:
        names = os.listdir(wtf)
    except Exception:
        return out
    for acc in names:
        ad = os.path.join(wtf, acc)
        if not os.path.isdir(ad):
            continue
        sv = os.path.join(ad, "SavedVariables", var_file)
        bc = os.path.join(ad, "bindings-cache.wtf")
        sv_m = bc_m = 0
        cls = ""
        if os.path.isfile(sv):
            try:
                sv_m = os.path.getmtime(sv)
            except Exception:
                sv_m = 0
            try:
                cls = _savedvars_class_from_text(_sync_decode_text(sv))
            except Exception:
                cls = ""
        if os.path.isfile(bc):
            try:
                bc_m = os.path.getmtime(bc)
            except Exception:
                bc_m = 0
        if sv_m or bc_m:
            out.append({
                "account": acc, "dir": ad,
                "savedvars": sv if sv_m else None,
                "savedvars_mtime": sv_m,
                "bindings": bc if bc_m else None,
                "bindings_mtime": bc_m,
                "class_name": cls,
            })
    return out


def _class_binding_score(text, class_token):
    """按当前职业 keyset 中的技能/宏名统计 bindings-cache 重叠数（用于无 class_name 时识别账号）。"""
    if not text:
        return 0
    try:
        ks = load_keyset(os.path.join(DATA_DIR, "keyset_coa.json"))
        steps = ks.get("classes", {}).get(class_token, {}).get("steps", {})
    except Exception:
        return 0
    exp_spell, exp_macro = set(), set()
    for skill, info in steps.items():
        for it in [info] + list(info.get("variants") or []):
            if it.get("kind") == "spell":
                exp_spell.add(it.get("spell") or skill)
                exp_spell.add(skill)
                for nm in (it.get("names") or []):
                    if nm:
                        exp_spell.add(nm)
            elif it.get("kind") == "macro":
                mn = it.get("macro_name")
                if mn:
                    exp_macro.add(mn)
    if not exp_spell and not exp_macro:
        return 0
    score = 0
    for line in text.splitlines():
        parts = line.strip().split(None, 2)
        if len(parts) < 3 or parts[0].lower() != "bind":
            continue
        act = parts[2].strip()
        if act.startswith("SPELL ") and act[6:].strip() in exp_spell:
            score += 1
        elif act.startswith("MACRO ") and act[6:].strip() in exp_macro:
            score += 1
    return score


def _read_text_safe(path):
    try:
        return _sync_decode_text(path) if path else ""
    except Exception:
        return ""


def find_account_for_class(client_dir, var_file="CoAAssistant.lua", class_token=None):
    """按当前职业挑选账号存档，避免多账号/多角色时读到其它职业的键位与宏表。"""
    bundles = _account_bundles(client_dir, var_file)
    if not bundles:
        return None
    token = str(class_token or "").strip().upper()
    if token:
        matched = [b for b in bundles if b["class_name"] == token]
        if matched:
            best = dict(max(matched, key=lambda b: (b["savedvars_mtime"], b["bindings_mtime"])))
            best["class_match"] = True
            return best
        unknowns = [b for b in bundles if not b["class_name"]]
        scored = []
        for b in unknowns:
            sc = _class_binding_score(_read_text_safe(b["bindings"]), token)
            if sc > 0:
                scored.append((sc, max(b["savedvars_mtime"], b["bindings_mtime"]), b))
        if scored:
            scored.sort(key=lambda x: (x[0], x[1]), reverse=True)
            best = dict(scored[0][2])
            best["class_match"] = True
            best["matched_by"] = "bindings"
            return best
        known_bad = [b for b in bundles if b["class_name"]]
        if known_bad:
            latest = dict(max(known_bad, key=lambda b: max(b["savedvars_mtime"], b["bindings_mtime"])))
            latest["class_match"] = False
            return latest
        latest = dict(max(bundles, key=lambda b: max(b["savedvars_mtime"], b["bindings_mtime"])))
        latest["class_match"] = None
        return latest
    best = dict(max(bundles, key=lambda b: max(b["savedvars_mtime"], b["bindings_mtime"])))
    best["class_match"] = None
    return best


def _parse_savedvars_bindings(text):
    """从 SavedVariables 的 bindings 记录表提取 status=ok 实际键位及失败动作（兜底）。"""
    out = {"macro": {}, "spell": {}, "failed_macro": set(), "failed_spell": set(),
           "present": False}
    if not text:
        return out
    span = _sync_lua_table_span(text, "bindings")
    if not span:
        return out
    block = text[span[0]:span[1]]
    for m in re.finditer(r"\{(.*?)\}", block, re.S):
        rec = m.group(1)

        def _f(key):
            mm = re.search(r'\[\s*"%s"\s*\]\s*=\s*"((?:\\.|[^"\\])*)"' % re.escape(key), rec)
            return _sync_lua_unescape(mm.group(1)).strip() if mm else ""

        kind, status, name, key = _f("kind"), _f("status"), _f("name"), _f("key")
        if kind in ("macro", "spell") and name:
            out["present"] = True
            if status == "ok" and key:
                out[kind].setdefault(name, key.upper())
            elif status in ("bind_failed", "macro_failed", "no_free_key"):
                out["failed_" + kind].add(name)
    # 同动作只要有一次 ok 就以 ok 为准（旧失败记录不屏蔽已成功绑定的动作）
    for kind in ("macro", "spell"):
        out["failed_" + kind] -= set(out[kind].keys())
    return out


def _sync_find_savedvars(client_dir, var_file, bind_path=None, class_token=None):
    """定位客户端 WTF 下的插件 SavedVariables 文件（按账号缓存或当前职业匹配）。"""
    wtf = os.path.join(client_dir or DEFAULT_CLIENT_DIR, "WTF", "Account")
    cands = []
    if bind_path:
        try:
            rel = os.path.relpath(bind_path, wtf)
            parts = rel.split(os.sep)
            if len(parts) >= 2 and parts[0] not in (".", ".."):
                p = os.path.join(wtf, parts[0], "SavedVariables", var_file)
                if os.path.isfile(p):
                    return p, os.path.getmtime(p)
        except Exception:
            pass
    if class_token:
        b = find_account_for_class(client_dir, var_file, class_token)
        if b and b.get("savedvars"):
            try:
                return b["savedvars"], os.path.getmtime(b["savedvars"])
            except Exception:
                return b["savedvars"], 0
    if os.path.isdir(wtf):
        try:
            for acc in os.listdir(wtf):
                p = os.path.join(wtf, acc, "SavedVariables", var_file)
                if os.path.isfile(p) and p not in cands:
                    cands.append(p)
        except Exception:
            pass
    if not cands:
        return None, 0
    best = max(cands, key=lambda x: os.path.getmtime(x))
    try:
        return best, os.path.getmtime(best)
    except Exception:
        return best, 0


def _sync_load_actionbar_overlay(client_dir, var_file, bind_path=None, savedvars_path=None,
                                 class_token=None):
    """读取插件导出的动作条映射 actionbar_binds = { ["ALT-Q"] = "spell:技能名" }。

    返回 {'spell': {名称: [键...]}, 'macro': {名称: [键...]}, 'path', 'mtime', 'slots'}。
    """
    out = {"spell": {}, "macro": {}, "path": None, "mtime": 0, "slots": 0,
           "macro_bodies": {}}
    if savedvars_path and os.path.isfile(savedvars_path):
        path = savedvars_path
        try:
            mtime = os.path.getmtime(path)
        except Exception:
            mtime = 0
    else:
        path, mtime = _sync_find_savedvars(client_dir, var_file, bind_path, class_token=class_token)
    if not path:
        return out
    out["path"], out["mtime"] = path, mtime
    try:
        text = _sync_decode_text(path)
    except Exception:
        return out
    mb_span = _sync_lua_table_span(text, "macro_bodies")
    if mb_span:
        mb_block = text[mb_span[0]:mb_span[1]]
        mb_pat = re.compile(r'\[\s*"((?:\\.|[^"\\])*)"\s*\]\s*=\s*"((?:\\.|[^"\\])*)"')
        for m in mb_pat.finditer(mb_block):
            nm = _sync_lua_unescape(m.group(1))
            bd = _sync_lua_unescape(m.group(2))
            if nm:
                out["macro_bodies"][nm] = bd
    span = _sync_lua_table_span(text, "actionbar_binds")
    if not span:
        return out
    block = text[span[0]:span[1]]
    pat = re.compile(r'\[\s*"((?:\\.|[^"\\])*)"\s*\]\s*=\s*"((?:\\.|[^"\\])*)"')
    for m in pat.finditer(block):
        key = _sync_lua_unescape(m.group(1)).strip().upper()
        val = _sync_lua_unescape(m.group(2))
        if not key or not val:
            continue
        for part in val.split("|"):
            kind, sep, name = part.partition(":")
            kind, name = kind.strip().lower(), name.strip()
            if sep and name and kind in ("spell", "macro"):
                lst = out[kind].setdefault(name, [])
                if key not in lst:
                    lst.append(key)
    meta = _sync_lua_table_span(text, "actionbar_meta")
    if meta:
        mm = re.search(r'\[\s*"slots"\s*\]\s*=\s*(\d+)', text[meta[0]:meta[1]])
        if mm:
            out["slots"] = int(mm.group(1))
    return out


def _sync_game_class_from_savedvars(client_dir, var_file, bind_path=None):
    """从插件 SavedVariables 读取游戏当前角色职业 token（bind_meta.class_name 或 diag UnitClass）。"""
    path, _m = _sync_find_savedvars(client_dir, var_file, bind_path)
    if not path:
        return ""
    try:
        text = _sync_decode_text(path)
    except Exception:
        return ""
    m = re.search(r'\[\s*"class_name"\s*\]\s*=\s*"([A-Z]+)"', text)
    if m:
        return m.group(1)
    m = re.search(r"UnitClass=[^\"/\]+/([A-Z]+)/", text)
    return m.group(1) if m else ""


def sync_class_keys(class_token, cidx, keydata_path, keyset_path, client_dir=None,
                    state_path=None, backup_root=None, control_keys=None,
                    plugin_dir_name="CoAAssistant", write=False, savedvars_file=None):
    """同步当前职业键位：

    1. 读取 CoAKeyData.lua 期望键位 + bindings-cache.wtf 实际键位；
    2. 对比上次同步快照：用户手改（期望或实际有变化）优先，否则沿用上次映射；
    3. 冲突（重复键 / 单发连发等触发键占用）跳过并报告，空键用空闲组合键补齐；
    4. 把最终映射写回 CoAKeyData.lua、keyset 静态键位、客户端插件副本（/reload 生效），
       自动备份到 data/backups/<时间>_key_sync，并写 key_sync_state.json 保证幂等。
    """
    res = {"ok": False, "error": "", "class": class_token, "entries": 0,
           "changed_entries": 0, "changed_keyset": 0, "changes": [], "keyset_changes": [],
           "blocked": [], "fill": [], "mapping": {}, "backup": "", "deployed": False,
           "state_written": False, "dry_changes": False,
           "actionbar_path": "", "actionbar_count": 0, "actionbar_slots": 0,
           "overlay_account": "", "overlay_class": "", "overlay_class_match": None}
    try:
        keydata_path = os.path.abspath(keydata_path)
        keyset_path = os.path.abspath(keyset_path)
        if not client_dir:
            client_dir = DEFAULT_CLIENT_DIR
        if state_path is None:
            state_path = os.path.join(DATA_DIR, "key_sync_state.json")
        if backup_root is None:
            backup_root = os.path.join(DATA_DIR, "backups")
        try:
            src = read_text(keydata_path)
        except Exception as e:
            res["error"] = "读取 CoAKeyData.lua 失败: %r" % (e,)
            return res
        span = _sync_entries_span(src, int(cidx))
        if not span:
            res["error"] = "CoAKeyData.lua 中找不到职业块 %d" % int(cidx)
            return res
        bstart, bend = span
        block = src[bstart:bend]
        order, seen, desired = [], set(), {}
        for mm in _SYNC_ENTRY_RE.finditer(block):
            kind, key, name = mm.groups()
            eid = "%s:%s" % (kind, name)
            if eid in seen:
                continue
            seen.add(eid)
            order.append(eid)
            desired[eid] = key.strip().upper()
        if not order:
            res["error"] = "当前职业没有可同步的技能条目"
            return res
        res["entries"] = len(order)
        req_macro_bodies = {}
        for mm in re.finditer(
                r'\{\s*kind\s*=\s*"macro".*?name\s*=\s*"([^"]+)".*?body\s*=\s*"((?:[^"\\]|\\.)*)"\s*\}',
                block, re.S):
            req_macro_bodies[mm.group(1)] = _sync_lua_unescape(mm.group(2))

        ks = load_keyset(keyset_path)
        cls = (ks.get("classes") or {}).get(class_token) or {}
        aliases = {}
        for skill, info in (cls.get("steps") or {}).items():
            for it in [info] + list(info.get("variants") or []):
                if it.get("kind") == "spell":
                    base = it.get("spell") or skill
                    names = set(it.get("names") or [])
                    names.add(base)
                    names.add(skill)
                    aliases.setdefault(base, set()).update(names)
                    aliases.setdefault(skill, set()).update(names)

        ov = load_binding_overlay(client_dir, class_token=class_token)
        stale = bool(ov.get("stale")) or (ov.get("class_match") is False)
        bpath = ov.get("path")
        # bindings-cache.wtf 是 UTF-8（老客户端偶有本地编码），直接按 UTF-8 优先解析，
        # 避免 read_text 的 gbk 优先顺序在短文件上误判中文技能名。
        macro_map, spell_map, all_used = {}, {}, set()
        if bpath and not stale:
            try:
                raw_b = open(bpath, "rb").read()
                try:
                    bind_txt = raw_b.decode("utf-8-sig")
                except Exception:
                    try:
                        bind_txt = raw_b.decode("gbk")
                    except Exception:
                        bind_txt = raw_b.decode("gb18030", "ignore")
                for line in bind_txt.splitlines():
                    parts = line.strip().split(None, 2)
                    if len(parts) >= 3 and parts[0].lower() == "bind":
                        bk = parts[1].strip().upper()
                        act = parts[2].strip()
                        if not bk or bk.startswith("BUTTON"):
                            continue
                        all_used.add(bk)
                        if act.startswith("MACRO "):
                            macro_map.setdefault(act[6:].strip(), bk)
                        elif act.startswith("SPELL "):
                            spell_map.setdefault(act[6:].strip(), bk)
            except Exception:
                pass
        if not savedvars_file:
            savedvars_file = "CoAAssistant.lua"
        if stale:
            ab = {"spell": {}, "macro": {}, "path": None, "mtime": 0, "slots": 0,
                  "macro_bodies": {}}
        else:
            ab = _sync_load_actionbar_overlay(
                client_dir, savedvars_file, bpath,
                savedvars_path=ov.get("savedvars_path"), class_token=class_token)
        ab_spell = ab.get("spell") or {}
        ab_macro = ab.get("macro") or {}
        ab_macro_bodies = ab.get("macro_bodies") or {}
        res["actionbar_path"] = ab.get("path") or ""
        res["actionbar_count"] = len(ab_spell) + len(ab_macro)
        res["actionbar_slots"] = int(ab.get("slots") or 0)

        def _match_macro_key_by_body(eid, mapping_items, check_valid=False):
            """按宏体匹配手动复制并改名后的宏（返回该宏绑定的键）。"""
            req = req_macro_bodies.get(eid.split(":", 1)[1]) if eid.startswith("macro:") else None
            if not req:
                return ""
            want = normalize_macro_body(req)
            for mn, val in mapping_items:
                bd = ab_macro_bodies.get(mn)
                if bd is None:
                    continue
                if normalize_macro_body(bd) != want:
                    continue
                if check_valid:
                    k = str(val or "").strip().upper()
                    if _sync_valid_key(k):
                        return k
                else:
                    for k in (val or []):
                        k = str(k or "").strip().upper()
                        if _sync_valid_key(k):
                            return k
            return ""

        state = _sync_load_state(state_path)
        prev = (state.get("classes") or {}).get(class_token)
        prev_map = (prev or {}).get("mapping") or {}
        prev_des = (prev or {}).get("snapshot_desired") or {}
        prev_act = (prev or {}).get("snapshot_actual") or {}
        prev_ab = (prev or {}).get("snapshot_actionbar") or {}

        actual, actual_direct, actual_ab = {}, {}, {}
        for eid in order:
            kind, name = eid.split(":", 1)
            nm_list = [name] + sorted(aliases.get(name, set()))
            dkey = ""
            if kind == "macro":
                dkey = macro_map.get(name, "")
                if not dkey and not stale:
                    dkey = _match_macro_key_by_body(eid, macro_map.items(), check_valid=True)
            elif not stale:
                for nm in nm_list:
                    if nm in spell_map:
                        dkey = spell_map[nm]
                        break
            if dkey and _sync_valid_key(dkey):
                dkey = dkey.strip().upper()
                actual_direct[eid] = dkey
                all_used.add(dkey)
            akey = ""
            ab_src = ab_macro if kind == "macro" else ab_spell
            if kind == "macro":
                akey = _match_macro_key_by_body(eid, ab_macro.items())
            for nm in nm_list:
                if akey:
                    break
                for k in ab_src.get(nm, []):
                    k = str(k).strip().upper()
                    if _sync_valid_key(k):
                        akey = k
                        break
                if akey:
                    break
            if akey:
                # 同一技能出现在多个动作条键位时，优先上次同步选中的键，避免来回漂移
                pk = str(prev_ab.get(eid, "") or "").strip().upper()
                if pk and pk != akey and pk in [
                        str(x).strip().upper() for nm in nm_list for x in ab_src.get(nm, [])]:
                    akey = pk
                actual_ab[eid] = akey
                all_used.add(akey)
            if akey:
                actual[eid] = akey          # 动作条（用户拖拽）优先于直接 SPELL/MACRO 绑定
            elif eid in actual_direct:
                actual[eid] = actual_direct[eid]

        ks_diff_class = False
        for skill, info in (cls.get("steps") or {}).items():
            for it in [info] + list(it.get("variants") or []):
                kind = it.get("kind")
                eid = None
                if kind == "macro":
                    eid = "macro:%s" % it.get("macro_name", "")
                elif kind == "spell":
                    eid = "spell:%s" % (it.get("spell") or skill)
                    if eid not in desired and ("spell:%s" % skill) in desired:
                        eid = "spell:%s" % skill
                if eid and eid in desired and desired.get(eid, "") != str(it.get("key", "") or "").strip().upper():
                    ks_diff_class = True
                    break
            if ks_diff_class:
                break
        try:
            kd_m = os.path.getmtime(keydata_path)
            bd_m = os.path.getmtime(bpath) if bpath else 0
            ab_m = float(ab.get("mtime") or 0)
        except Exception:
            kd_m = bd_m = ab_m = 0
        prefer_actual = (bool(bpath) and bd_m > kd_m) or (bool(ab.get("path")) and ab_m > kd_m)
        if actual and not ks_diff_class:
            # 当前职业 CoAKeyData 仍与 keyset 静态键位一致：游戏实际绑定（插件避让后的键位/动作条）优先
            prefer_actual = True

        control = set(str(k).strip().upper() for k in (control_keys or []) if str(k).strip())
        final, used_key = {}, {}
        blocked, fill = [], []
        for eid in order:
            dk = desired.get(eid, "")
            ak = actual.get(eid, "")
            if prev is None:
                cand = (ak or dk) if prefer_actual else (dk or ak)
            else:
                dchg = dk != str(prev_des.get(eid, "") or "").strip().upper()
                achg = bool(ak) and ak != str(prev_act.get(eid, "") or "").strip().upper()
                if dchg:
                    cand = dk
                elif achg:
                    cand = ak
                else:
                    cand = str(prev_map.get(eid, dk or ak) or "").strip().upper()
            cand = (cand or "").strip().upper()
            if not _sync_valid_key(cand):
                cand = dk if _sync_valid_key(dk) else ""
            if cand and cand in control:
                blocked.append("%s 想用 %s，与单发/连发/触发热键冲突，跳过" % (eid, cand))
                fb = dk if (_sync_valid_key(dk) and dk not in control and dk not in used_key) else ""
                if not fb:
                    continue
                cand = fb
            if cand and cand in used_key:
                other = used_key[cand]
                blocked.append("%s 想用 %s，已被 %s 占用，跳过" % (eid, cand, other))
                fb = dk if (_sync_valid_key(dk) and dk not in control and dk not in used_key) else ""
                if not fb:
                    continue
                cand = fb
                if cand in used_key:
                    continue
            if cand:
                final[eid] = cand
                used_key[cand] = eid

        pool = [t + b for t in _SYNC_TIERS for b in _SYNC_BASES
                if (t + b) != "ALT-F4" and (t + b) not in control
                and (t + b) not in used_key and (t + b) not in all_used]
        pi = 0
        for eid in order:
            if eid in final or _sync_valid_key(desired.get(eid, "")):
                continue
            while pi < len(pool) and pool[pi] in used_key:
                pi += 1
            if pi >= len(pool):
                break
            nk = pool[pi]
            pi += 1
            final[eid] = nk
            used_key[nk] = eid
            fill.append((eid, nk))

        changes = [(eid, desired.get(eid, ""), final[eid]) for eid in order
                   if eid in final and final[eid] != desired.get(eid, "")]
        new_keydata_src, rewrite_n = src, 0
        if changes:
            pat = re.compile(r'(kind\s*=\s*"(macro|spell)",\s*key\s*=\s*")([^"]*)(",\s*name\s*=\s*"([^"]+)")')
            cnt = [0]

            def repl(mo):
                prefix, kind, oldk, tail, name = mo.groups()
                nk = final.get("%s:%s" % (kind, name))
                if nk and nk != oldk:
                    cnt[0] += 1
                    return prefix + nk + tail
                return mo.group(0)

            newblock = pat.sub(repl, block)
            new_keydata_src = src[:bstart] + newblock + src[bend:]
            rewrite_n = cnt[0]

        ks_changes = []
        for skill, info in (cls.get("steps") or {}).items():
            for it in [info] + list(info.get("variants") or []):
                kind = it.get("kind")
                eid = None
                if kind == "macro":
                    eid = "macro:%s" % it.get("macro_name", "")
                elif kind == "spell":
                    sp = it.get("spell") or skill
                    eid = "spell:%s" % sp
                    if eid not in final and ("spell:%s" % skill) in final:
                        eid = "spell:%s" % skill
                if eid and eid in final:
                    nk = final[eid]
                    if it.get("key") != nk:
                        ks_changes.append((skill, eid, it.get("key", ""), nk))
                        it["key"] = nk

        new_desired = dict(desired)
        new_desired.update(final)
        mapping = {eid: final.get(eid, new_desired.get(eid, "")) for eid in order}
        mapping = {k: v for k, v in mapping.items() if v}
        res.update({
            "ok": True, "changed_entries": len(changes), "changed_keyset": len(ks_changes),
            "changes": changes, "keyset_changes": ks_changes, "blocked": blocked,
            "fill": fill, "mapping": mapping,
            "dry_changes": bool(changes or ks_changes),
            "overlay_account": ov.get("account") or "",
            "overlay_class": ov.get("class_name") or "",
            "overlay_class_match": ov.get("class_match"),
        })
        changed_any = bool(changes or ks_changes)
        if not write:
            return res

        backup_dir = ""
        if changed_any:
            try:
                import shutil
                ts = time.strftime("%Y%m%d_%H%M%S")
                bdir = os.path.join(backup_root, ts + "_key_sync")
                suf = 1
                while os.path.exists(bdir):
                    bdir = os.path.join(backup_root, ts + "_key_sync_%d" % suf)
                    suf += 1
                os.makedirs(bdir, exist_ok=True)
                shutil.copy2(keydata_path, os.path.join(bdir, "CoAKeyData.lua"))
                try:
                    shutil.copy2(keyset_path, os.path.join(bdir, os.path.basename(keyset_path)))
                except Exception:
                    pass
                if os.path.isfile(state_path):
                    shutil.copy2(state_path, os.path.join(bdir, "key_sync_state.json"))
                with open(os.path.join(bdir, "report.txt"), "w", encoding="utf-8") as rf:
                    rf.write("class=%s entries=%d changed_entries=%d changed_keyset=%d\n" % (
                        class_token, len(order), len(changes), len(ks_changes)))
                    for eid, oldk, newk in changes:
                        rf.write("change %s %s -> %s\n" % (eid, oldk or "-", newk))
                    for bl in blocked:
                        rf.write("blocked %s\n" % bl)
                backup_dir = bdir
            except Exception as e:
                res["backup_error"] = repr(e)

        if changes and rewrite_n:
            tmp = keydata_path + ".tmp"
            with open(tmp, "w", encoding="utf-8", newline="\n") as f:
                f.write(new_keydata_src)
            os.replace(tmp, keydata_path)
        if ks_changes:
            _sync_write_json(keyset_path, ks)
        dst = os.path.join(client_dir, "Interface", "AddOns", plugin_dir_name, "CoAKeyData.lua")
        if os.path.isdir(os.path.dirname(dst)):
            try:
                import shutil
                cur_src = open(keydata_path, "rb").read()
                cur_dst = open(dst, "rb").read() if os.path.isfile(dst) else None
                if cur_src != cur_dst:
                    shutil.copyfile(keydata_path, dst)
                    res["deployed"] = True
            except Exception as e:
                res["deploy_error"] = repr(e)

        if not isinstance(state.get("classes"), dict):
            state["classes"] = {}
        state["version"] = 1
        state["classes"][class_token] = {
            "mapping": mapping,
            "snapshot_desired": new_desired,
            "snapshot_actual": actual,
            "snapshot_direct": actual_direct,
            "snapshot_actionbar": actual_ab,
            "updated": time.strftime("%Y-%m-%d %H:%M:%S"),
        }
        _sync_write_json(state_path, state)
        res["state_written"] = True
        res["backup"] = backup_dir
        return res
    except Exception as e:
        res["error"] = repr(e)
        return res


DEFAULT_CLIENT_DIR = r"E:\COA\COA-20261120\COA-PUBLISH-REPACK\Client"


def find_process_pid(image="Ascension.exe"):
    try:
        pids = list_process_pids(image)
        return pids[0] if pids else None
    except Exception:
        return None


def process_start_time(pid):
    """Process start time (Unix seconds), or None. Used to detect stale bindings-cache.wtf."""
    if not pid:
        return None
    try:
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.OpenProcess.restype = wt.HANDLE
        k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
        k32.CloseHandle.argtypes = [wt.HANDLE]
        k32.GetProcessTimes.argtypes = [wt.HANDLE, ctypes.POINTER(wt.FILETIME), ctypes.POINTER(wt.FILETIME),
                                        ctypes.POINTER(wt.FILETIME), ctypes.POINTER(wt.FILETIME)]
        h = k32.OpenProcess(0x1000, False, int(pid))
        if not h:
            return None
        ct, et, kt, ut = wt.FILETIME(), wt.FILETIME(), wt.FILETIME(), wt.FILETIME()
        ok = k32.GetProcessTimes(h, ctypes.byref(ct), ctypes.byref(et), ctypes.byref(kt), ctypes.byref(ut))
        k32.CloseHandle(h)
        if not ok:
            return None
        ticks = (ct.dwHighDateTime << 32) | ct.dwLowDateTime
        return (ticks - 116444736000000000) / 1e7
    except Exception:
        return None


def find_bindings_cache(client_dir=None, class_token=None, var_file="CoAAssistant.lua"):
    """找到客户端 WTF 下的 bindings-cache.wtf；指定职业时优先匹配该职业所在账号。"""
    client_dir = client_dir or DEFAULT_CLIENT_DIR
    if class_token:
        b = find_account_for_class(client_dir, var_file, class_token)
        if b and b.get("bindings"):
            return b["bindings"]
        if b is not None and b.get("class_match") is False:
            return None
    wtf = os.path.join(client_dir, "WTF", "Account")
    best, best_m = None, 0
    if os.path.isdir(wtf):
        for root, dirs, files in os.walk(wtf):
            if "bindings-cache.wtf" in files:
                p = os.path.join(root, "bindings-cache.wtf")
                try:
                    m = os.path.getmtime(p)
                except Exception:
                    continue
                if m > best_m:
                    best, best_m = p, m
    return best


def load_binding_overlay(client_dir=None, pid=None, class_token=None, var_file="CoAAssistant.lua"):
    """解析 bindings-cache.wtf + 插件 SavedVariables.actionbar_binds 实际键位。

    - 指定 class_token 时只读取该职业对应账号的存档/绑定缓存，禁止跨职业套用宏/键引用；
    - 直接 SPELL / MACRO 绑定来自 bindings-cache.wtf（插件 SaveBindings 立即落盘）；
    - 动作条拖拽技能来自插件导出的 actionbar_binds（/reload 或退出角色时落盘）；
    - 同一技能同时存在两者时动作条优先，因为那是玩家在动作条上实际摆放的键位。
    - 若缓存文件修改时间早于当前游戏进程启动时间，视为旧会话文件，忽略直接绑定。
    """
    out = {"macro": {}, "spell": {}, "path": None, "stale": False,
           "actionbar_path": None, "actionbar_count": 0,
           "savedvars_path": None, "account": "", "class_name": "",
           "class_match": None, "failed_macro": set(), "failed_spell": set(),
           "bind_record_present": False, "unsafe_skipped": []}
    client_dir = client_dir or DEFAULT_CLIENT_DIR
    bundle = find_account_for_class(client_dir, var_file, class_token)
    if bundle:
        out["account"] = bundle.get("account") or ""
        out["class_name"] = bundle.get("class_name") or ""
        out["class_match"] = bundle.get("class_match")
        out["savedvars_path"] = bundle.get("savedvars")
        path = bundle.get("bindings")
        if not path:
            path = find_bindings_cache(client_dir, class_token, var_file)
    else:
        path = find_bindings_cache(client_dir, class_token, var_file)
    out["path"] = path
    stale = False
    if path:
        try:
            if pid is None:
                pid = find_process_pid()
            st = process_start_time(pid)
            if st and os.path.getmtime(path) + 5 < st:
                stale = True
        except Exception:
            pass
    # 明确属于其它职业的账号存档：直接绑定与动作条都不可套用
    class_bad = (out.get("class_match") is False)
    out["stale"] = stale or class_bad
    if path and not stale and not class_bad:
        try:
            text = _sync_decode_text(path)
        except Exception:
            text = ""
        for line in text.splitlines():
            line = line.strip()
            if not line.startswith("bind "):
                continue
            parts = line.split(None, 2)
            if len(parts) < 3:
                continue
            _, key, action = parts
            if action.startswith("MACRO "):
                name = action[6:].strip()
                out["macro"].setdefault(name, key)
            elif action.startswith("SPELL "):
                name = action[6:].strip()
                out["spell"].setdefault(name, key)
    if bundle and not class_bad:
        try:
            sv_text = _read_text_safe(bundle.get("savedvars"))
            rec = _parse_savedvars_bindings(sv_text)
            if rec.get("present"):
                out["bind_record_present"] = True
                out["failed_macro"] |= set(rec.get("failed_macro") or ())
                out["failed_spell"] |= set(rec.get("failed_spell") or ())
            for kind in ("macro", "spell"):
                for name, key in (rec.get(kind) or {}).items():
                    out[kind].setdefault(name, key)
            ab = _sync_load_actionbar_overlay(client_dir, var_file, path,
                                              savedvars_path=bundle.get("savedvars"),
                                              class_token=class_token)
            for kind in ("macro", "spell"):
                for name, keys in (ab.get(kind) or {}).items():
                    vk = [str(k).strip().upper() for k in keys if _sync_valid_key(k)]
                    if not vk:
                        continue
                    cur = out[kind].get(name)
                    out[kind][name] = cur if (cur and cur in vk) else vk[0]
            out["actionbar_path"] = ab.get("path")
            out["actionbar_count"] = len(ab.get("spell") or {}) + len(ab.get("macro") or {})
        except Exception:
            pass
    # 插件升级后在游戏里自动重绑成功的动作已经写入 bindings-cache（SaveBindings 立即落盘），
    # 旧 SavedVariables 里的失败记录不能继续屏蔽它。
    out["failed_spell"] = set(out.get("failed_spell") or ()) - set((out.get("spell") or {}).keys())
    out["failed_macro"] = set(out.get("failed_macro") or ()) - set((out.get("macro") or {}).keys())
    return out


def apply_bind_overlay(ks, class_token, overlay):
    """用实际绑定覆盖 keyset 中该职业步骤的 key；返回 (覆盖数, 未命中数)。
    插件记录明确的绑定失败（技能未学/键位冲突）时清空 key，让选步骤跳过；
    以 W/A/S/D/Q/E 为基础键的旧绑定不采用，保留 keyset 安全键位并记入 unsafe_skipped。"""
    steps = ks.get("classes", {}).get(class_token, {}).get("steps", {})
    hit = miss = 0
    if not overlay:
        return hit, miss
    if overlay.get("class_match") is False:
        return 0, 0
    failed_macro = set(overlay.get("failed_macro") or ())
    failed_spell = set(overlay.get("failed_spell") or ())
    has_rec = bool(overlay.get("bind_record_present"))
    unsafe = list(overlay.get("unsafe_skipped") or [])

    def _apply_entry(skill_name, info):
        nonlocal hit, miss
        kind = info.get("kind")
        if has_rec:
            if kind == "macro" and info.get("macro_name") in failed_macro:
                info["key"] = ""
                info["unbound"] = True
                miss += 1
                return
            if kind == "spell":
                cands = [skill_name, info.get("spell") or skill_name] + list(info.get("names") or [])
                if any(c in failed_spell for c in cands):
                    info["key"] = ""
                    info["unbound"] = True
                    miss += 1
                    return
        if kind == "macro":
            mn = info.get("macro_name")
            if mn and mn in overlay.get("macro", {}):
                k = str(overlay["macro"][mn]).strip().upper()
                if is_unsafe_combo(k):
                    unsafe.append((skill_name, k))
                    miss += 1
                else:
                    info["key"] = k
                    info["bound_key"] = True
                    hit += 1
            else:
                miss += 1
        elif kind == "spell":
            cands = [info.get("spell") or skill_name]
            for nm in (info.get("names") or []):
                if nm not in cands:
                    cands.append(nm)
            found = None
            for sp in cands:
                if sp in overlay.get("spell", {}):
                    found = overlay["spell"][sp]
                    break
            if found is not None:
                k = str(found).strip().upper()
                if is_unsafe_combo(k):
                    unsafe.append((skill_name, k))
                    miss += 1
                else:
                    info["key"] = k
                    info["bound_key"] = True
                    hit += 1
            else:
                miss += 1

    for skill, info in steps.items():
        _apply_entry(skill, info)
        for v in info.get("variants") or []:
            _apply_entry(skill, v)
    overlay["unsafe_skipped"] = unsafe
    return hit, miss


# --------------------------------------------------------------------------- #
# 求值器
# --------------------------------------------------------------------------- #
def normalize_macro_body(body):
    """与 build_coa_data 一致地规范化宏体（忽略 #showtooltip 与空行）。"""
    b = str(body or "")
    b = b.replace("/r/n", "\n").replace("\\r\\n", "\n").replace("\\n", "\n")
    lines = []
    for ln in b.splitlines():
        t = ln.strip()
        if not t or t.lower().startswith("#showtooltip"):
            continue
        lines.append(t)
    b = "\n".join(lines)
    if not b.startswith("#coaassistantflag"):
        b = "#coaassistantflag\n" + b
    return b


def resolve_step_info(cycle, info, skill):
    """按循环自身 [MACROS] 选择同名步骤的宏变体；找不到则回退主条目。"""
    if not info or info.get("kind") != "macro":
        return info
    variants = info.get("variants") or []
    if not variants or cycle is None:
        return info
    base = skill[3:] if skill.startswith("(宏)") else skill
    raw = cycle.macros.get(base)
    if raw is None:
        raw = cycle.macros.get(skill)
    if not raw or not str(raw).strip():
        return info
    want = normalize_macro_body(raw)
    for v in variants:
        if normalize_macro_body(v.get("body", "")) == want:
            out = dict(info)
            out.update(v)
            return out
    return info


def step_info_for_cycle(cycle, steps_map, skill):
    """供 GUI/详情页使用：返回步骤在当前循环下的实际 key/macro 信息。"""
    info = steps_map.get(skill)
    if not info:
        return {}
    return resolve_step_info(cycle, info, skill)


def clean_macro_body(body):
    """去掉内部标记 #coaassistantflag，保留可复制到游戏宏管理的完整宏内容。"""
    b = str(body or "")
    b = b.replace("/r/n", "\n").replace("\\r\\n", "\n").replace("\\n", "\n")
    lines = []
    for ln in b.splitlines():
        if ln.strip() == "#coaassistantflag":
            continue
        lines.append(ln.rstrip())
    while lines and not lines[0].strip():
        lines.pop(0)
    while lines and not lines[-1].strip():
        lines.pop()
    return "\n".join(lines)


def collect_cycle_macros(cycle, steps_map):
    """返回当前循环步骤所需的宏（按首次出现顺序、按宏名+宏体去重）。

    每项：{num, skill, macro_name, key, body, steps}
    同一宏被多个步骤共用时合并到 steps；同名不同宏体按当前循环 [MACROS] 解析为对应变体。
    """
    out = []
    seen = {}
    if cycle is None:
        return out
    for st in getattr(cycle, "steps", []) or []:
        skill = st.get("skill", "")
        info = step_info_for_cycle(cycle, steps_map or {}, skill)
        if not info or info.get("kind") != "macro":
            continue
        name = info.get("macro_name") or ""
        body = info.get("body") or ""
        if not name and not body:
            continue
        key = (name, body)
        if key in seen:
            if skill not in seen[key]["steps"]:
                seen[key]["steps"].append(skill)
            continue
        rec = {
            "num": st.get("num"),
            "skill": skill,
            "macro_name": name,
            "key": info.get("key") or "",
            "body": body,
            "steps": [skill],
        }
        seen[key] = rec
        out.append(rec)
    return out


def string_code(s):
    raw = s.encode("utf-8")
    if len(raw) > 96:
        raw = raw[:96]
    return len(raw) * 65536 + sum(raw)


def truth(v):
    if isinstance(v, bool):
        return v
    if isinstance(v, (int, float)):
        return v != 0
    if isinstance(v, str):
        return len(v) > 0
    return bool(v)


def compare(op, a, b):
    if isinstance(a, str) and isinstance(b, str):
        return {"=": a == b, "!=": a != b, "<": a < b, "<=": a <= b, ">": a > b, ">=": a >= b}[op]
    if isinstance(a, str):
        a = string_code(a)
    if isinstance(b, str):
        b = string_code(b)
    if isinstance(a, bool):
        a = 1.0 if a else 0.0
    if isinstance(b, bool):
        b = 1.0 if b else 0.0
    eps = 1e-9
    return {
        "=": abs(a - b) < eps,
        "!=": abs(a - b) >= eps,
        "<": a < b, "<=": a <= b, ">": a > b, ">=": a >= b,
    }[op]


def _is_param621(node):
    if not isinstance(node, tuple) or node[0] != "call":
        return False
    if str(node[1]).strip().lower() != "param":
        return False
    args = node[2] or []
    if not args or args[0][0] != "num":
        return False
    try:
        return int(float(args[0][1])) == 621
    except Exception:
        return False


def _param621_req(node):
    """条件对 Param[0621]（是否战斗中）的要求。

    返回：'ooc'（仅脱战 Param[0621]==0 时成立）、'combat'（仅战斗中成立）、
    'none'（不限制）、'impossible'（恒假）。
    """
    if not isinstance(node, tuple):
        return "none"
    if _is_param621(node):
        return "combat"
    k = node[0]
    if k == "not":
        r = _param621_req(node[1])
        return {"ooc": "combat", "combat": "ooc"}.get(r, r)
    if k == "and":
        a = _param621_req(node[1])
        b = _param621_req(node[2])
        if a == "impossible" or b == "impossible":
            return "impossible"
        if a == "ooc":
            return "impossible" if b == "combat" else "ooc"
        if b == "ooc":
            return "impossible" if a == "combat" else "ooc"
        if a == "combat" or b == "combat":
            return "combat"
        return "none"
    if k == "or":
        a = _param621_req(node[1])
        b = _param621_req(node[2])
        if a == "impossible":
            return b
        if b == "impossible":
            return a
        if a == b:
            return a
        return "none"
    if k == "cmp":
        op, lhs, rhs = node[1], node[2], node[3]
        param_left = False
        if _is_param621(lhs):
            param_left = True
            other = rhs
        elif _is_param621(rhs):
            other = lhs
        else:
            return "none"
        if not isinstance(other, tuple) or other[0] != "num":
            return "none"
        try:
            def _at(pv):
                a, b = (pv, other[1]) if param_left else (other[1], pv)
                return truth(compare(op, a, b))
            t0, t1 = _at(0.0), _at(1.0)
        except Exception:
            return "none"
        if t0 and not t1:
            return "ooc"
        if t1 and not t0:
            return "combat"
        if t0 and t1:
            return "none"
        return "impossible"
    return "none"


def expr_requires_ooc(ast):
    """条件为真是否要求当前不在战斗中（Param[0621]==0）。"""
    return _param621_req(ast) == "ooc"


def expr_ooc_allowed(ast):
    """条件在脱战时是否仍可能成立（不要求必须在战斗中）。"""
    return _param621_req(ast) in ("none", "ooc")


class Evaluator:
    def __init__(self, gp, cycle, names_map=None, keyset=None, disabled_steps=None,
                 ooc_only=False, ooc_start=False, gcd_ready=True):
        self.gp = gp
        self.cycle = cycle
        self.names = names_map or {}
        self.keyset = keyset
        self.ooc_only = bool(ooc_only)
        self.ooc_start = bool(ooc_start)
        self.gcd_ready = bool(gcd_ready)
        self.last_step = None
        try:
            self.disabled_steps = set(int(x) for x in (disabled_steps or []))
        except Exception:
            self.disabled_steps = set()
        self.unknown_funcs = set()
        self.update()

    def update(self):
        self.cells = self.gp.spell_cells()
        self.player = self.gp.auras(PLAYERAURA_START)
        self.target = self.gp.auras(DESTAURA_START)
        self.focus = self.gp.auras(FOCUSAURA_START)
        self._var_cache = {}
        self._observe_history()

    def _observe_history(self):
        """按 GameParams 的最近成功(1033/1056)/刚刚施放(933/966)维护逐法术时间戳，
        使 SpellPast[]/CastPast[] 不被中间施放的其它法术冲掉。"""
        now = time.time()
        for pid, epid, attr in ((1033, 1056, "_coa_success_hist"), (933, 966, "_coa_cast_hist")):
            hist = getattr(self.gp, attr, None)
            if hist is None:
                hist = {}
                try:
                    setattr(self.gp, attr, hist)
                except Exception:
                    pass
            try:
                sid = int(self.gp.param(pid))
                el = float(self.gp.param(epid))
            except Exception:
                continue
            if sid > 0 and 0.0 <= el < 900.0:
                ts = now - el
                old = hist.get(sid)
                if old is None or ts > old + 0.02:
                    hist[sid] = ts

    def _elapsed_for(self, ids, attr):
        hist = getattr(self.gp, attr, None) or {}
        now = time.time()
        best = None
        for sid in ids:
            ts = hist.get(sid)
            if ts is None:
                continue
            e = now - ts
            if e < 0:
                e = 0.0
            if best is None or e < best:
                best = e
        return 999.0 if best is None else best

    # ---- 参数解析 ----
    def ids_of(self, args):
        ids = []
        for kind, val in args:
            if kind == "num":
                ids.append(int(val))
            elif kind in ("str", "word"):
                s = val.strip()
                if s.isdigit():
                    ids.append(int(s))
                    continue
                if s in self.cycle.idmap:
                    ids.extend(self.cycle.idmap[s])
                    continue
                if s in self.names:
                    ids.extend(self.names[s])
                    continue
        return ids

    # ---- 光环查询 ----
    @staticmethod
    def _has(tbl, ids, own_only):
        for sid in ids:
            a = tbl.get(sid)
            if a and (not own_only or a[2]):
                return True
        return False

    @staticmethod
    def _left(tbl, ids, own_only):
        best = 0.0
        for sid in ids:
            a = tbl.get(sid)
            if a and (not own_only or a[2]):
                best = max(best, a[0])
        return best

    @staticmethod
    def _num(tbl, ids, own_only):
        best = 0
        for sid in ids:
            a = tbl.get(sid)
            if a and (not own_only or a[2]):
                best = max(best, a[1])
        return float(best)

    # ---- 求值 ----
    def eval(self, node):
        k = node[0]
        if k == "num":
            return node[1]
        if k == "str":
            return node[1]
        if k == "var":
            name = node[1]
            if name in self.cycle.vars:
                if name not in self._var_cache:
                    self._var_cache[name] = None
                    v = self.eval(self.cycle.vars[name])
                    self._var_cache[name] = v
                v = self._var_cache[name]
                return 1.0 if truth(v) else 0.0
            return 0.0
        if k == "group":
            name = node[1]
            if name in self.cycle.groups:
                if name not in self._var_cache:
                    self._var_cache[name] = None
                    v = self.eval(self.cycle.groups[name])
                    self._var_cache[name] = v
                v = self._var_cache[name]
                return 1.0 if truth(v) else 0.0
            return 0.0
        if k == "not":
            return not truth(self.eval(node[1]))
        if k == "and":
            return truth(self.eval(node[1])) and truth(self.eval(node[2]))
        if k == "or":
            return truth(self.eval(node[1])) or truth(self.eval(node[2]))
        if k == "cmp":
            op = node[1]
            a = self.eval(node[2])
            rhs = node[3]
            if rhs[0] == "list":
                lhs_num = string_code(a) if isinstance(a, str) else (1.0 if a is True else (0.0 if a is False else a))
                vals = []
                for kind, val in rhs[1]:
                    if kind == "num":
                        vals.append(val)
                    else:
                        vals.append(string_code(str(val)))
                hit = any(abs(lhs_num - v) < 1e-9 for v in vals)
                return hit if op == "=" else (not hit if op == "!=" else False)
            b = self.eval(rhs)
            return compare(op, a, b)
        if k == "list":
            return 0.0
        if k == "add":
            a = self.eval(node[1])
            b = self.eval(node[2])
            a = a if isinstance(a, (int, float)) else 0.0
            b = b if isinstance(b, (int, float)) else 0.0
            return a + b
        if k == "call":
            return self.call(node[1], node[2])
        raise ValueError("bad node %r" % (node,))

    def usable(self, ids, field="usable"):
        for sid in ids:
            c = self.cells.get(sid)
            if c and c[field]:
                return 1.0
        return 0.0

    def call(self, name, args):
        n = name.strip().lower()
        if n == "param":
            if not args:
                return 0.0
            return self.gp.param(int(args[0][1]) if args[0][0] == "num" else int(float(args[0][1])))
        ids = self.ids_of(args)
        if n == "spellusable":
            return self.usable(ids)
        if n == "spellnotusable":
            return 0.0 if self.usable(ids) else 1.0
        if n == "spellcd":
            cds = []
            for s in ids:
                c = self.cells.get(s)
                if not c:
                    continue
                cdv = c["cd"]
                if cdv > 0:
                    cds.append(cdv)
                elif c["usable"]:
                    cds.append(0.0)
            return min(cds) if cds else 0.0
        if n == "spellpast":
            return self._elapsed_for(ids, "_coa_success_hist")
        if n == "havebuff":
            return 1.0 if self._has(self.player, ids, False) else 0.0
        if n == "havenobuff":
            return 0.0 if self._has(self.player, ids, False) else 1.0
        if n == "buffleft":
            return self._left(self.player, ids, False)
        if n == "buffnum":
            return self._num(self.player, ids, False)
        # 目标 Debuff 判定不区分施法者（含队友/机器人/宠物）；
        # A 后缀函数保留兼容。之前 own_only=True 会在他人先挂 debuff 时读到 0 → 重复补。
        if n == "hasdebuff":
            return 1.0 if self._has(self.target, ids, False) else 0.0
        if n == "hasnodebuff":
            return 0.0 if self._has(self.target, ids, False) else 1.0
        if n == "debuffleft":
            return self._left(self.target, ids, False)
        if n == "debuffnum":
            return self._num(self.target, ids, False)
        if n == "hasdebuffa":
            return 1.0 if self._has(self.target, ids, False) else 0.0
        if n == "hasnodebuffa":
            return 0.0 if self._has(self.target, ids, False) else 1.0
        if n == "debufflefta":
            return self._left(self.target, ids, False)
        if n == "debuffnuma":
            return self._num(self.target, ids, False)
        if n in ("focusspellusable", "focusspellususable"):
            return self.usable(ids, "focus")
        if n == "focushasdebuff":
            return 1.0 if self._has(self.focus, ids, False) else 0.0
        if n == "focushasnodebuff":
            return 0.0 if self._has(self.focus, ids, False) else 1.0
        if n == "focusdebuffleft":
            return self._left(self.focus, ids, False)
        if n == "focusdebuffnum":
            return self._num(self.focus, ids, False)
        if n == "focushasdebuffa":
            return 1.0 if self._has(self.focus, ids, False) else 0.0
        if n == "focushasnodebuffa":
            return 0.0 if self._has(self.focus, ids, False) else 1.0
        if n == "focusdebufflefta":
            return self._left(self.focus, ids, False)
        if n == "itemusable":
            for sid in ids:
                c = self.cells.get(sid)
                if c and c["usable"]:
                    return 1.0
            return 0.0
        if n == "itemcd":
            cds = [self.cells[s]["cd"] for s in ids if s in self.cells]
            return min(cds) if cds else 0.0
        if n == "castpast":
            return self._elapsed_for(ids, "_coa_cast_hist")
        if n == "castingtime":
            # 插件 SpellInfo 格高字节存该法术自身施法时间(0.1s 单位)，不是当前读条剩余
            best = 0.0
            for sid in ids:
                c = self.cells.get(sid)
                if c and c.get("casttime"):
                    best = max(best, c["casttime"] / 10.0)
            return best
        if n == "spellcount":
            best = 0
            for sid in ids:
                c = self.cells.get(sid)
                if c:
                    best = max(best, c["count"])
            return float(best)
        if n == "chargenum":
            return 0.0
        if n == "chargetime":
            return 999.0
        if n not in self.unknown_funcs:
            self.unknown_funcs.add(n)
            log("WARN unknown condition function:", name)
        return 0.0

    # ---- 选步骤 ----
    def choose(self, class_token=None, gcd_ready=None):
        """返回 (skill, key, kind) 或 None（停止/无动作）。
        规则：按 Condition 顺序取第一条成立的动作步骤；
              公共 GCD 窗口内（gcd_ready=False）跳过没有 '*' 标记（有 GCD）的步骤，
              仍可执行带 '*'（不需公共 GCD）的步骤；
              若该步骤没有可发送的键（未映射/作者自定义宏缺失/绑定失败）则继续看下一条；
              IDLE/停止按键 立即停手。"""
        if gcd_ready is None:
            gcd_ready = self.gcd_ready
        self.last_step = None
        steps_map = {}
        if class_token and self.keyset:
            steps_map = self.keyset.get("classes", {}).get(class_token, {}).get("steps", {})
        for st in self.cycle.steps:
            if st["num"] in self.disabled_steps:
                continue
            if self.ooc_only and not expr_requires_ooc(st["ast"]):
                continue
            if self.ooc_start and not expr_ooc_allowed(st["ast"]):
                continue
            if not gcd_ready and not is_no_gcd_step(st):
                continue
            try:
                ok = truth(self.eval(st["ast"]))
            except Exception as e:
                # 单条求值异常不应打断整个循环
                continue
            if not ok:
                continue
            skill = st["skill"]
            if skill in ("IDLE", "idle", "停止按键"):
                return None
            info = steps_map.get(skill)
            if not info:
                continue
            info = resolve_step_info(self.cycle, info, skill)
            if not info.get("key") or info.get("kind") == "none":
                continue
            self.last_step = st
            return skill, info["key"], info.get("kind", "")
        return None


# --------------------------------------------------------------------------- #
# 发键（SendInput）
# --------------------------------------------------------------------------- #
class KEYBDINPUT(ctypes.Structure):
    _fields_ = [("wVk", wt.WORD), ("wScan", wt.WORD), ("dwFlags", wt.DWORD),
                ("time", wt.DWORD), ("dwExtraInfo", ctypes.POINTER(ctypes.c_ulong))]


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [("dx", wt.LONG), ("dy", wt.LONG), ("mouseData", wt.DWORD),
                ("dwFlags", wt.DWORD), ("time", wt.DWORD), ("dwExtraInfo", ctypes.POINTER(ctypes.c_ulong))]


class INPUT_UNION(ctypes.Union):
    _fields_ = [("ki", KEYBDINPUT), ("mi", MOUSEINPUT)]


class INPUT(ctypes.Structure):
    _fields_ = [("type", wt.DWORD), ("u", INPUT_UNION)]


_user32 = ctypes.WinDLL("user32", use_last_error=True)
_user32.SendInput.argtypes = [wt.UINT, ctypes.POINTER(INPUT), ctypes.c_int]
_user32.MapVirtualKeyW.argtypes = [wt.UINT, wt.UINT]
_user32.PostMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
_user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
_user32.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
_user32.IsWindowVisible.argtypes = [wt.HWND]
_user32.FindWindowW.argtypes = [wt.LPCWSTR, wt.LPCWSTR]
_user32.FindWindowW.restype = wt.HWND


def parse_combo(combo):
    """'ALT-CTRL-SHIFT-F1' / 'CTRL-TAB' / 'TAB' -> ([mod_vks], vk)"""
    parts = [p.strip().upper() for p in str(combo).split("-") if p.strip()]
    mods, vk = [], 0
    for p in parts:
        if p in VK:
            mods.append(VK[p])
        elif p in KEY_VK:
            vk = KEY_VK[p]
        elif len(p) == 1:
            vk = ord(p)
    return mods, vk


def combo_base_key(combo):
    """'CTRL-W' -> 'W'; 'ALT-F1' -> 'F1'（组合键基础键）。"""
    parts = [p.strip().upper() for p in str(combo).split("-") if p.strip()]
    return parts[-1] if parts else ""


def is_unsafe_combo(combo):
    """是否以 W/A/S/D/Q/E 为基础键（发组合键会连带影响移动/平移普通键）。"""
    return combo_base_key(combo) in UNSAFE_BASE_KEYS


def _fill_key_input(inp, vk, up=False):
    inp.type = 1  # INPUT_KEYBOARD
    inp.u.ki.wVk = vk
    inp.u.ki.wScan = _user32.MapVirtualKeyW(vk, 0)
    inp.u.ki.dwFlags = 0x0002 if up else 0


def _send(vk, up=False):
    inp = INPUT()
    _fill_key_input(inp, vk, up)
    _user32.SendInput(1, ctypes.byref(inp), ctypes.sizeof(INPUT))


def send_combo(combo, hold_ms=25):
    """真实键盘输入发送组合键（整组一次 SendInput 批量投递）。

    修饰键按下 + 基础键按下/抬起 + 修饰键抬起 放进同一次 SendInput，事件连续入队，
    修饰键不会在系统键盘状态里单独保持 20~40ms，用户按 TAB 不会触发 ALT+TAB。
    拒绝以 W/A/S/D/Q/E 为基础键的组合键。"""
    if is_unsafe_combo(combo):
        log("refuse unsafe combo (base key W/A/S/D/Q/E):", combo)
        return False
    mods, vk = parse_combo(combo)
    if not vk:
        return False
    seq = [(m, False) for m in mods]
    seq.append((vk, False))
    seq.append((vk, True))
    seq.extend((m, True) for m in reversed(mods))
    arr = (INPUT * len(seq))()
    for i, (key, up) in enumerate(seq):
        _fill_key_input(arr[i], key, up)
    sent = _user32.SendInput(len(seq), arr, ctypes.sizeof(INPUT))
    if sent != len(seq):
        for m in reversed(mods):
            _send(m, True)
        return False
    return True


def has_target(gp):
    """当前是否有目标（Param[2011] 目标存在）；读取失败按有目标放行。"""
    try:
        return int(gp.param(2011)) != 0
    except Exception:
        return True


TARGET_GATE_TEXT = {
    # 状态: (日志, 动作栏提示)
    "none": ("未选择目标，循环等待目标", "当前动作：等待目标（先选中敌对目标，选中后自动开始输出）"),
    "dead": ("目标已死亡，循环等待目标", "当前动作：等待目标（目标已死亡，换一个敌对目标）"),
    "friendly": ("目标是友方/不可攻击，循环等待敌对目标", "当前动作：等待敌对目标（当前目标不可攻击，不发按键）"),
}


def target_gate(gp, cycle=None):
    """循环发键前的目标闸门：只看有没有可以打的目标，不看是否在战斗中。
    返回 'ok' / 'none' / 'dead' / 'friendly'；友方目标只对条件正向要求
    Param[2021] 的循环（治疗/辅助）放行。读内存瞬时失败按放行。
    """
    try:
        if int(gp.param(2011)) == 0:
            return "none"
    except Exception:
        return "ok"
    try:
        if int(gp.param(2021)) != 0 and not (cycle is not None and getattr(cycle, "allows_friendly", False)):
            return "friendly"
    except Exception:
        pass
    try:
        if float(gp.param(2426)) <= 0:
            return "dead"
    except Exception:
        pass
    return "ok"


def target_key(gp):
    """目标身份（NPC ID / 等级 / 最大血量 / 职业），用来判断「换过目标」。读不到返回 None。"""
    try:
        return (int(gp.param(2333)), int(gp.param(2341)),
                float(gp.param(2544)), int(gp.param(2211)))
    except Exception:
        return None


COMBAT_LEFTOVER_SECS = 10.0


class CombatTracker:
    """「脱战停止输出」的战斗跟踪（GUI runner 与 CLI cmd_run 共用）。

    语义：本次连发期间确认打过一场战斗（armed），之后离开战斗（Param[0621] 1->0）
    就返回 'stop'。判定「真进过战斗」（满足任一）：
      1. 连发期间见过 Param[0621]=0 后变成 1（脱战->进战过渡）；
      2. 启动时已在战斗中且当前敌对目标血量 < 99%；
      3. 战斗期间当前目标血量比刚开始战斗时低；
      4. 从启动就在战斗中且一直没脱战超过 COMBAT_LEFTOVER_SECS 秒。
    启动时带上一只怪的战斗标记、还没打当前目标时标记清掉 -> 'leftover'（不停，继续输出）。
    目标清空/死亡不会重置已 armed 的状态（打完怪目标没了，标记一清照样停）。
    """

    def __init__(self, stop_out_of_combat=True):
        self.enabled = bool(stop_out_of_combat)
        self.reset()

    def reset(self):
        self.armed = False
        self.prev_in = None
        self.enter_since = None
        self.hp_ref = None

    def _read(self, gp):
        in_combat = int(gp.param(621)) != 0
        hp = None
        try:
            if int(gp.param(2011)) != 0 and int(gp.param(2021)) == 0:
                if float(gp.param(2426)) > 0:
                    hp = float(gp.param(2426))
        except Exception:
            hp = None
        return in_combat, hp

    def update(self, gp, now=None):
        if not self.enabled:
            return None
        if now is None:
            now = time.time()
        try:
            in_combat, hp = self._read(gp)
        except Exception:
            return None
        event = None
        if in_combat:
            if self.prev_in is False:
                self.armed = True
                self.enter_since = now
                self.hp_ref = hp
                event = "enter"
            else:
                if self.prev_in is None:
                    self.enter_since = now
                    self.hp_ref = hp
                    if hp is not None and hp < 99.0:
                        self.armed = True
                else:
                    if self.hp_ref is None and hp is not None:
                        self.hp_ref = hp
                    if hp is not None and self.hp_ref is not None and hp < self.hp_ref - 0.5:
                        self.armed = True
                    if not self.armed and self.enter_since is not None \
                            and now - self.enter_since >= COMBAT_LEFTOVER_SECS:
                        self.armed = True
        else:
            if self.prev_in is True:
                event = "stop" if self.armed else "leftover"
            self.prev_in = False
            return event
        self.prev_in = in_combat
        return event


def combat_gate(gp, stop_out_of_combat):
    """循环发键前的战斗状态闸门。

    返回 (state, param_id):
      'disabled' 未开启脱战停止 -> 不做战斗限制
      'stop'     刚脱战脉冲 Param[6022]=0x6363 -> 停止循环
      'wait'     Param[0621]=0（不在战斗中）-> 脱战停手，等待进入战斗
      'go'       Param[0621]!=0（在战斗中）-> 正常输出
    读内存瞬时失败按 'go' 放行，避免把连接抖动误判成脱战。
    """
    if not stop_out_of_combat:
        return ("disabled", None)
    try:
        if int(gp.param(6022)) == 0x6363:
            return ("stop", 6022)
    except Exception:
        pass
    try:
        if int(gp.param(621)) == 0:
            return ("wait", 621)
    except Exception:
        pass
    return ("go", None)


def foreground_pid():
    hwnd = _user32.GetForegroundWindow()
    pid = wt.DWORD()
    _user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    return pid.value


def get_async_key(vk):
    return (_user32.GetAsyncKeyState(vk) & 0x8000) != 0


MOD_VKS = (0x11, 0x12, 0x10, 0x5B, 0x5C)  # CTRL / ALT / SHIFT / LWIN / RWIN


def _mods_exact(mods):
    if any(not get_async_key(m) for m in mods):
        return False
    return not any(get_async_key(m) for m in MOD_VKS if m not in mods)


def combo_down(combo):
    """组合键（含修饰键）当前是否按下：组合键里的键和修饰键都按着，且其它修饰键都没按。
    严格匹配，ALT-F10 不算按下 F10，CTRL-Q 不算按下 Q。"""
    mods, vk = parse_combo(combo)
    if not vk:
        return False
    if not get_async_key(vk):
        return False
    return _mods_exact(mods)


def combo_edge(combo, prev_base=False):
    """全局热键触发判断：返回 (触发, 主键是否按着)。
    触发 = 主键刚按下（上一轮没按、这一轮按下）且此刻修饰键与组合键完全一致。
    """
    mods, vk = parse_combo(combo)
    if not vk:
        return False, False
    base = get_async_key(vk)
    if not (base and not prev_base):
        return False, base
    return _mods_exact(mods), base


def find_wow_hwnd(pid=None):
    """按进程 pid 找到可见的魔兽窗口句柄（后台 PostMessage 用）。"""
    if not pid:
        return 0
    found = []
    EnumProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)

    def _cb(hwnd, lp):
        p = wt.DWORD()
        _user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and _user32.IsWindowVisible(hwnd):
            r = wt.RECT()
            _user32.GetWindowRect(hwnd, ctypes.byref(r))
            found.append((hwnd, max(0, r.right - r.left) * max(0, r.bottom - r.top)))
        return True

    _user32.EnumWindows(EnumProc(_cb), 0)
    found.sort(key=lambda x: -x[1])
    return found[0][0] if found else 0


def send_combo_background(combo, hold_ms=25, pid=None, hwnd=None):
    """后台按键：PostMessage(WM_KEYDOWN/UP) 直接发给游戏窗口（COA 3.3.5 客户端）。"""
    if is_unsafe_combo(combo):
        return False
    mods, vk = parse_combo(combo)
    if not vk:
        return False
    hwnd = hwnd or find_wow_hwnd(pid)
    if not hwnd:
        return False
    for m in mods:
        _user32.PostMessageW(hwnd, 0x0100, m, 0x00000001)
    time.sleep(0.005)
    _user32.PostMessageW(hwnd, 0x0100, vk, 0x00000001)
    time.sleep(hold_ms / 1000.0)
    _user32.PostMessageW(hwnd, 0x0101, vk, 0xC0000001)
    for m in reversed(mods):
        _user32.PostMessageW(hwnd, 0x0101, m, 0xC0000001)
    return True


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def cmd_list_cycles(args):
    ks = load_keyset(args.keyset)
    by = {}
    for c in ks.get("cycles", []):
        by.setdefault(c["class"], []).append(c)
    for token in sorted(by, key=lambda t: ks["classes"].get(t, {}).get("index", 99)):
        cn = ks["classes"].get(token, {}).get("cn", token)
        print("== %s (%s)  %d 条" % (token, cn, len(by[token])))
        for c in by[token]:
            print("   %-48s steps=%-3d  %s" % (c["name"], c["steps"], c["file"]))
    return 0


def find_cycle(args):
    ks = load_keyset(args.keyset)
    cls = None
    if args.cls:
        for token, info in ks["classes"].items():
            if args.cls.upper() == token or args.cls == info.get("cn") or args.cls == str(info.get("index")):
                cls = token
                break
        if not cls:
            log("class not found:", args.cls)
            return None, None
    cands = []
    for c in ks.get("cycles", []):
        if cls and c["class"] != cls:
            continue
        if args.cycle and args.cycle not in c["name"] and args.cycle not in c["file"]:
            continue
        cands.append(c)
    if not cands:
        log("cycle not found; try --list-cycles")
        return None, None
    # 完全匹配优先
    pick = cands[0]
    for c in cands:
        if args.cycle and (c["name"] == args.cycle or c["file"] == args.cycle):
            pick = c
            break
    path = os.path.join(DATA_DIR, pick["path"])
    if not os.path.exists(path):
        path = os.path.join(DATA_DIR, "rotations_coa", pick["cn"], pick["file"])
    return pick, path


def load_names_map():
    p = os.path.join(DATA_DIR, "spell_names_coa.json")
    if os.path.exists(p):
        return json.load(open(p, encoding="utf-8"))
    return {}


def evaluate_once(gp, cycle, keyset, class_token, disabled_steps=None):
    ev = Evaluator(gp, cycle, load_names_map(), keyset, disabled_steps=disabled_steps)
    res = ev.choose(class_token)
    return res, ev


def cmd_dry(args):
    pick, path = find_cycle(args)
    if not pick:
        return 2
    cycle = Cycle(path)
    gp = GameParams(dump_path=args.gp)
    ks = load_keyset(args.keyset)
    if not getattr(args, "no_bind_overlay", False):
        apply_bind_overlay(ks, pick["class"], load_binding_overlay(getattr(args, "client_dir", None), class_token=pick["class"]))
    disabled = get_disabled_steps(pick["class"], cycle.name)
    res, ev = evaluate_once(gp, cycle, ks, pick["class"], disabled_steps=disabled)
    print("cycle:", pick["name"], "| class:", pick["class"], "| steps:", len(cycle.steps),
          "| disabled:", sorted(disabled), "| parse_errors:", len(cycle.parse_errors))
    if cycle.parse_errors:
        for pe in cycle.parse_errors[:5]:
            print("   parse_error:", pe)
    if res:
        skill, key, kind = res
        print("ACTION: %s   KEY: %s   kind=%s" % (skill, key, kind))
    else:
        print("ACTION: <none/stop>")
    return 0


def cmd_parse_test(args):
    target = args.parse_test
    files = []
    if os.path.isdir(target):
        for root, dirs, fs in os.walk(target):
            for f in fs:
                if f.upper().endswith(".INI"):
                    files.append(os.path.join(root, f))
    else:
        files = [target]
    files.sort()
    ok = bad = 0
    all_err = []
    total_steps = 0
    for f in files:
        try:
            c = Cycle(f)
            ok += 1
            total_steps += len(c.steps)
            if c.parse_errors:
                bad += 1
                all_err.append((os.path.basename(f), c.parse_errors[:3]))
        except Exception as e:
            bad += 1
            all_err.append((os.path.basename(f), [("EXC", str(e))]))
    print("parsed files: ok=%d bad=%d steps=%d" % (ok, bad, total_steps))
    for name, errs in all_err[:30]:
        print("  BAD", name, errs)
    return 0 if bad == 0 else 1


def casting_left(gp):
    try:
        if gp.param(833) > 0.5:
            return gp.param(865)
    except Exception:
        pass
    return 0.0


def gcd_left(gp):
    try:
        return gp.param(4826)
    except Exception:
        return 0.0


def cmd_run(args):
    pick, path = find_cycle(args)
    if not pick:
        return 2
    cycle = Cycle(path)
    ks = load_keyset(args.keyset)
    names = load_names_map()
    gp = GameParams(pid=args.pid, process=args.process)
    log("attached pid=%d base=0x%X stride=%d" % (gp.pid, gp.base or 0, gp.stride))
    ov = None if args.no_bind_overlay else load_binding_overlay(args.client_dir, gp.pid, class_token=pick["class"])
    hit, miss = apply_bind_overlay(ks, pick["class"], ov)
    log("cycle=%s class=%s steps=%d parse_errors=%d bind_overlay=%d/%d%s src=%s" % (
        pick["name"], pick["class"], len(cycle.steps), len(cycle.parse_errors),
        hit, hit + miss, " (STALE ignored)" if (ov or {}).get("stale") else "",
        (ov or {}).get("path") or "-"))
    toggle_vk = parse_combo(args.toggle)[1] if args.toggle else 0
    disabled = get_disabled_steps(pick["class"], cycle.name)
    if disabled:
        log("disabled steps:", sorted(disabled))
    running = bool(args.start_on) or toggle_vk == 0
    prev_toggle_base = False
    interval = max(0.02, args.interval)
    last_action = None
    last_tkey = None
    ooc_wait = False
    last_press_at = 0.0
    tracker = CombatTracker(bool(args.stop_out_of_combat))
    bg = bool(getattr(args, "background", False))
    hwnd = find_wow_hwnd(gp.pid) if bg else 0
    if bg:
        log("background PostMessage mode hwnd=%s" % hwnd)
    while True:
        if toggle_vk:
            fire, prev_toggle_base = combo_edge(args.toggle, prev_toggle_base)
            if fire:
                running = not running
                log("toggle ->", "ON" if running else "OFF")
                tracker.reset()
                ooc_wait = False
                last_action = None
                last_press_at = 0.0
        gp.refresh()
        if running:
            if not bg and not args.no_focus_check and foreground_pid() != gp.pid:
                time.sleep(interval)
                continue
            # 换目标：重置步骤显示锁存
            try:
                tk = target_key(gp)
            except Exception:
                tk = None
            if tk != last_tkey:
                last_tkey = tk
                last_action = None
            # 脱战停止：先看战斗状态（目标死了/没目标时也要能停），不看是否选了目标
            evc = tracker.update(gp)
            if evc == "enter":
                ooc_wait = False
                log("in combat (621=1) -> continue rotation")
            elif evc == "leftover":
                log("leftover combat flag cleared -> continue rotation")
            elif evc == "stop":
                log("out of combat (621=0) -> stop")
                running = False
                last_action = None
                time.sleep(interval)
                continue
            if args.stop_out_of_combat and tracker.prev_in is False and not ooc_wait:
                ooc_wait = True
                log("out of combat (621=0) with target -> full rotation (opens combat)")
            # 目标闸门：只看有没有可打的目标，不看是否在战斗中（选中目标即开始输出）
            gate = target_gate(gp, cycle)
            if gate != "ok":
                if not (isinstance(last_action, tuple) and last_action[0] == "__no_target__"):
                    log("no valid target (%s) -> wait" % gate)
                last_action = ("__no_target__", gate)
                time.sleep(interval)
                continue
            if isinstance(last_action, tuple) and last_action[0] == "__no_target__":
                last_action = None
                log("target acquired (%s) -> start" % cycle.name)
            # 读条中不按新键；GCD 快结束（进入队列窗口）才按下一个；同一 GCD 内不重复按键
            if casting_left(gp) > 0.05:
                time.sleep(min(interval, 0.05))
                continue
            _now = time.time()
            _gcd_ready = ((args.no_gcd_wait or gcd_left(gp) <= args.gcd_queue)
                          and (_now - last_press_at >= 0.55))
            ev = Evaluator(gp, cycle, names, ks, disabled_steps=disabled, gcd_ready=_gcd_ready)
            res = ev.choose(pick["class"])
            if res:
                skill, key, kind = res
                if is_unsafe_combo(key):
                    if key.upper() not in getattr(args, "_unsafe_warned", set()):
                        args._unsafe_warned = getattr(args, "_unsafe_warned", set()) | {key.upper()}
                        log("WARN 拒绝发送不安全组合键 %s（基础键 W/A/S/D/Q/E；请脱战 /reload 重绑）" % key)
                    time.sleep(interval)
                    continue
                if args.verbose and (skill, key) != last_action:
                    log("press", key, "->", skill)
                last_action = (skill, key)
                if bg:
                    send_combo_background(key, args.hold_ms, hwnd=hwnd or find_wow_hwnd(gp.pid))
                else:
                    send_combo(key, args.hold_ms)
                if ev.last_step is not None and not is_no_gcd_step(ev.last_step):
                    last_press_at = time.time()
                time.sleep(max(0.08, args.hold_ms / 1000.0 + 0.04))
                continue
            else:
                last_action = None
        time.sleep(interval)


def cmd_probe(args):
    """只读探测：连到运行中的 Ascension.exe，找 GameParams，打印关键参数并按循环求值一次（不发键）。"""
    gp = GameParams(pid=args.pid, process=args.process)
    print("pid=%d base=0x%X stride=%d  magic=%r" % (gp.pid, gp.base or 0, gp.stride, gp.arr[1]))
    def p(x):
        return gp.param(x)
    print("combat=%s target=%s focus=%s hp%%=%.1f tp%%=%.1f rage/power=%.1f moving=%s enemies=%s dist=%.0f stance=%s" % (
        p(621), p(2011), p(4011), p(326), p(2426), p(463), p(661), p(2551), p(2861), p(611)))
    cells = gp.spell_cells()
    print("cells=%d auras(player/target/focus)=%d/%d/%d" % (
        len(cells), len(gp.auras(PLAYERAURA_START)), len(gp.auras(DESTAURA_START)), len(gp.auras(FOCUSAURA_START))))
    pick, path = find_cycle(args)
    if pick:
        cyc = Cycle(path)
        ks = load_keyset(args.keyset)
        if not args.no_bind_overlay:
            apply_bind_overlay(ks, pick["class"], load_binding_overlay(args.client_dir, gp.pid, class_token=pick["class"]))
        disabled = get_disabled_steps(pick["class"], cyc.name)
        ev = Evaluator(gp, cyc, load_names_map(), ks, disabled_steps=disabled)
        res = ev.choose(pick["class"])
        print("cycle=%s steps=%d => %s" % (pick["name"], len(cyc.steps), res))
    if args.dump_gp:
        json.dump([0.0] + gp.arr[1:], open(args.dump_gp, "w"))
        print("saved GameParams ->", args.dump_gp)
    return 0

def cmd_sync_keys(args):
    ks = load_keyset(args.keyset)
    name = args.sync_keys
    token = None
    for tok, info in (ks.get("classes") or {}).items():
        if name == tok or name == info.get("cn") or name == str(info.get("index")):
            token = tok
            break
    if not token:
        print("class not found:", name)
        return 2
    cidx = ks["classes"][token].get("index", 0)
    kd = args.keydata or os.path.join(BUILD_DIR, "addon", "CoAAssistant", "CoAKeyData.lua")
    keyset_path = args.keyset or os.path.join(DATA_DIR, "keyset_coa.json")
    res = sync_class_keys(token, cidx, kd, keyset_path, args.client_dir, write=bool(args.write))
    if not res.get("ok"):
        print("sync failed:", res.get("error"))
        return 1
    print("key sync class=%s entries=%d changed_entries=%d changed_keyset=%d%s" % (
        token, res["entries"], res["changed_entries"], res["changed_keyset"],
        "" if args.write else " (dry-run; add --write)"))
    for eid, oldk, newk in res["changes"]:
        print("  %s: %s -> %s" % (eid, oldk or "-", newk))
    for bl in res["blocked"]:
        print("  ! " + bl)
    if res.get("backup"):
        print("backup:", res["backup"])
    if res.get("deployed"):
        print("deployed plugin CoAKeyData.lua copied")
    return 0


def main():
    ap = argparse.ArgumentParser(description="coa_engine — COA 外部引擎")
    ap.add_argument("--list-cycles", action="store_true")
    ap.add_argument("--parse-test", metavar="DIR_OR_INI")
    ap.add_argument("--dry", action="store_true", help="用 --gp 的 GameParams dump 离线求值一次")
    ap.add_argument("--probe", action="store_true", help="只读探测运行中的 Ascension.exe（找 GameParams + 求值一次，不发键）")
    ap.add_argument("--dump-gp", help="--probe 时把 GameParams 存成 json 便于离线复现")
    ap.add_argument("--gp", help="GameParams dump json（--dry 用）")
    ap.add_argument("--class", dest="cls")
    ap.add_argument("--cycle")
    ap.add_argument("--pid", type=int)
    ap.add_argument("--process", default="Ascension.exe")
    ap.add_argument("--interval", type=float, default=0.1)
    ap.add_argument("--hold-ms", type=float, default=60)
    ap.add_argument("--gcd-queue", type=float, default=0.30,
                    help="当客户端 GCD 剩余 <= 该值（秒）时允许按下一个键（利用 3.3.5 法术队列）")
    ap.add_argument("--no-gcd-wait", action="store_true", help="不等待 GCD，按 interval 直接连发")
    ap.add_argument("--toggle", default="F9", help="启停热键（默认 F9；none 关闭）")
    ap.add_argument("--start-on", action="store_true")
    ap.add_argument("--stop-out-of-combat", action="store_true")
    ap.add_argument("--no-focus-check", action="store_true")
    ap.add_argument("--background", action="store_true", help="后台 PostMessage 发键（失焦也可用）")
    ap.add_argument("--verbose", action="store_true")
    ap.add_argument("--keyset", default=None)
    ap.add_argument("--client-dir", default=DEFAULT_CLIENT_DIR)
    ap.add_argument("--no-bind-overlay", action="store_true")
    ap.add_argument("--sync-keys", metavar="CLASS", help="同步当前职业键位（CoAKeyData/keyset/游戏实际绑定）")
    ap.add_argument("--keydata", default=None, help="--sync-keys 指定 CoAKeyData.lua 路径")
    ap.add_argument("--write", action="store_true", help="--sync-keys 时落盘（自动备份）")
    args = ap.parse_args()

    if args.toggle and args.toggle.lower() == "none":
        args.toggle = None
    if getattr(args, "sync_keys", None):
        return cmd_sync_keys(args)
    if args.list_cycles:
        return cmd_list_cycles(args)
    if args.parse_test:
        return cmd_parse_test(args)
    if args.probe:
        return cmd_probe(args)
    if args.dry:
        return cmd_dry(args)
    return cmd_run(args)


if __name__ == "__main__":
    sys.exit(main() or 0)
