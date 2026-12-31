using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace COALauncher.Services.Assistant;

/// <summary>
/// COA小助手引擎 C# 复刻（原实现：COA小助手_v1.0.0 源码工程 engine/coa_engine.py，PySide6 版）。
/// 机制与 Python 侧逐一对应：
///   · CoAGameParams 共享内存：magic 353500000001.0，按 stride 16/24/12 扫描 8 连槽验证；
///   · 条件 DSL：且(&amp;/&amp;&amp;) 高于 或(|/||)，词法/语法与 Python 侧 lex/Parser 同构；
///   · 求值：SpellUsable/SpellCD/HaveBuff/HasDebuff/Param[] 等函数语义按 Evaluator.call 复刻；
///   · 发键：前台 SendInput 整组批量投递、后台 PostMessage(WM_KEYDOWN/UP) 到游戏窗口；
///   · 循环线程：refresh → 目标闸门 → 读条/GCD 窗口 → choose → send，间隔与 Python cmd_run 一致。
/// 作者署名：作者：吃吃 QQ：445919061（UI 上固定显示）。
/// </summary>
//By leewheel 20261229
public sealed class AssistantEngine
{
    // ---- 与 Python 侧完全一致的常量 ----
    public const double Magic = 353500000001.0;
    public const int GpSize = 2300;
    public const int AuraMax = 63;
    public const int SpellMax = 900;
    public const int PlayerAuraStart = 63;
    public const int DestAuraStart = 191;
    public const int FocusAuraStart = 319;
    public const int SpellInfoStart = 447;
    public const int ArrayShift = 10;
    public const double GcdDefaultSecs = 1.5;
    private static readonly HashSet<string> NoGcdStepSkills = new(StringComparer.OrdinalIgnoreCase) { "IDLE", "停止按键" };
    private static readonly HashSet<string> UnsafeBaseKeys = new() { "W", "A", "S", "D", "Q", "E" };

    private readonly COALauncher.Services.AppLog _log;

    public AssistantEngine(COALauncher.Services.AppLog log) { _log = log; }

    // ================================================================ Win32
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr h, IntPtr baseAddr, byte[] buf, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr h, IntPtr baseAddr, byte[] buf, int size, out IntPtr written);
    [StructLayout(LayoutKind.Sequential)]
    private struct Mbi
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public ushort Pad;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }
    [DllImport("kernel32.dll")]
    private static extern int VirtualQueryEx(IntPtr h, IntPtr addr, ref Mbi mbi, int size);
    [DllImport("user32.dll")] private static extern ushort MapVirtualKeyW(uint vk, uint map);
    [StructLayout(LayoutKind.Sequential)]
    private struct Ki { public ushort Vk; public ushort Scan; public uint Flags; public uint Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Mi { public int Dx; public int Dy; public uint MouseData; public uint Flags; public uint Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)]
    private struct In { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public Ki Ki; [FieldOffset(8)] public Mi Mi; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint n, In[] inputs, int size);
    [DllImport("user32.dll")] private static extern IntPtr PostMessageW(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr lp);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lp);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private const uint PROCESS_ALL_READ = 0x0400 | 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0008 | 0x0020;

    // ================================================================ 进程读取
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    /// <summary>COA 客户端可能的进程名：32 位 Ascension.exe / 64 位 CoA64.exe（与启动器 ClientBits 设置对应）。</summary>
    private static readonly string[] ClientProcessNames = { "Ascension", "CoA64", "Wow", "World of Warcraft" };

    /// <summary>枚举候选游戏进程（32 位 Ascension.exe 与 64 位 CoA64.exe 都要认，只认一个会漏）。</summary>
    public static List<(int Pid, string Name)> ListGameProcesses(string processName = "")
    {
        var outd = new List<(int, string)>();
        var seen = new HashSet<int>();
        foreach (var baseName in ClientProcessNames)
        {
            Process[] ps;
            try { ps = Process.GetProcessesByName(baseName); }
            catch { continue; }
            foreach (var p in ps)
            {
                try { if (seen.Add(p.Id)) outd.Add((p.Id, p.ProcessName)); }
                catch { }
                finally { p.Dispose(); }
            }
        }
        return outd;
    }

    public sealed class ProcReader : IDisposable
    {
        private readonly IntPtr _h;
        public readonly int Pid;
        public bool CanWrite;
        private bool _disposed;

        public ProcReader(int pid)
        {
            Pid = pid;
            _h = OpenProcess(PROCESS_ALL_READ | PROCESS_VM_WRITE, false, pid);
            CanWrite = _h != IntPtr.Zero;
            if (_h == IntPtr.Zero) _h = OpenProcess(PROCESS_ALL_READ, false, pid);
            if (_h == IntPtr.Zero) throw new InvalidOperationException("OpenProcess 失败（需要管理员权限？）pid=" + pid);
        }

        public byte[] Read(IntPtr addr, int size)
        {
            var buf = new byte[size];
            if (!ReadProcessMemory(_h, addr, buf, size, out var got)) return null;
            var n = (int)got;
            if (n <= 0) return null;
            if (n == size) return buf;
            var cut = new byte[n];
            Array.Copy(buf, cut, n);
            return cut;
        }

        public bool Write(IntPtr addr, byte[] data)
        {
            if (!CanWrite) return false;
            return WriteProcessMemory(_h, addr, data, data.Length, out var w) && (int)w == data.Length;
        }

        /// <summary>枚举可读内存区域（与 Python regions() 同条件：MEM_COMMIT 且保护位可读写、非 NOCACHE）。</summary>
        public IEnumerable<(IntPtr Base, int Size)> Regions()
        {
            var addr = IntPtr.Zero;
            var mbi = new Mbi();
            while (VirtualQueryEx(_h, addr, ref mbi, Marshal.SizeOf<Mbi>()) != 0)
            {
                var b = mbi.BaseAddress;
                long size = mbi.RegionSize.ToInt64();
                if (mbi.State == 0x1000 && size > 0 && size <= 0x40000000)
                {
                    var prot = mbi.Protect & 0xFF;
                    if ((prot is 0x02 or 0x04 or 0x08 or 0x20 or 0x40 or 0x80) && (mbi.Protect & 0x100) == 0)
                        yield return (b, (int)size);
                }
                var next = size > 0 ? b + (int)size : addr + 0x1000;
                if (next == IntPtr.Zero) break;
                addr = next;
            }
        }

        /// <summary>扫描 magic：8 连槽 stride*k 处必须等于 MAGIC+k，stride 依次试 16/24/12（与 Python scan_magic 同序）。</summary>
        public (IntPtr Base, int Stride) ScanMagic()
        {
            var pat = BitConverter.GetBytes(Magic);
            foreach (var (b, size) in Regions())
            {
                if (b.ToInt64() >= 0x80000000) continue;
                var data = Read(b, size);
                if (data == null || data.Length == 0) continue;
                for (int pos = 0; ; )
                {
                    int i = IndexOf(data, pat, pos);
                    if (i < 0) break;
                    pos = i + 8;
                    foreach (var stride in new[] { 16, 24, 12 })
                    {
                        bool ok = true;
                        for (int k = 0; k < 8; k++)
                        {
                            int off = i + stride * k;
                            if (off + 8 > data.Length) { ok = false; break; }
                            if (BitConverter.ToDouble(data, off) != Magic + k) { ok = false; break; }
                        }
                        if (ok) return (new IntPtr(b.ToInt64() + i), stride);
                    }
                }
            }
            return (IntPtr.Zero, 16);
        }

        private static int IndexOf(byte[] data, byte[] pat, int from)
        {
            for (int i = from; i + pat.Length <= data.Length; i++)
            {
                bool m = true;
                for (int j = 0; j < pat.Length; j++) if (data[i + j] != pat[j]) { m = false; break; }
                if (m) return i;
            }
            return -1;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_h != IntPtr.Zero) { CloseHandle(_h); }
        }
    }

    // ================================================================ GameParams
    public sealed class GameParams
    {
        public readonly double[] Arr = new double[GpSize + 1];   // 1-based，与 Python 一致
        public int Pid { get; private set; }
        public ProcReader Proc { get; private set; }
        public IntPtr Base { get; private set; }
        public int Stride = 16;
        public Dictionary<int, double> SuccessHist { get; } = new();   // _coa_success_hist：spellId -> 时间戳
        public Dictionary<int, double> CastHist { get; } = new();      // _coa_cast_hist

        public GameParams(ProcReader proc)
        {
            Proc = proc;
            Pid = proc.Pid;
            var (b, s) = proc.ScanMagic();
            if (b == IntPtr.Zero) throw new InvalidOperationException("没找到 CoAGameParams（游戏没开或插件没加载？）");
            Base = b; Stride = s;
            Refresh();
        }

        public void Refresh()
        {
            int size = Stride * GpSize;
            var raw = Proc.Read(Base, size);
            if (raw == null || raw.Length < size)
            {
                var (b, s) = Proc.ScanMagic();
                if (b == IntPtr.Zero) throw new InvalidOperationException("GameParams 丢了");
                Base = b; Stride = s;
                raw = Proc.Read(Base, size);
            }
            for (int i = 0; i < GpSize; i++) Arr[i + 1] = BitConverter.ToDouble(raw, Stride * i);
            if (Arr[1] != Magic)
            {
                var (b, s) = Proc.ScanMagic();
                if (b == IntPtr.Zero) throw new InvalidOperationException("GameParams magic 丢了");
                Base = b; Stride = s;
                raw = Proc.Read(Base, Stride * GpSize);
                for (int i = 0; i < GpSize; i++) Arr[i + 1] = BitConverter.ToDouble(raw, Stride * i);
            }
        }

        //By leewheel 20261231 CTRL 宏同步通道（对齐原版 coa_engine.py CTRL_MACRO_* 2088-2094）
        public const int CtrlMacroReq = 2088;      // 外部写入请求序号
        public const int CtrlMacroType = 2089;     // 1=确保宏存在/最新 2=同时重新校对宏与键位绑定
        public const int CtrlMacroAck = 2090;      // 插件写入已处理序号
        public const int CtrlMacroCreated = 2091;
        public const int CtrlMacroUpdated = 2092;
        public const int CtrlMacroExisted = 2093;
        public const int CtrlMacroFailed = 2094;

        /// <summary>写单个 GameParams 槽位（double，1-based，与原版 write_slot 一致；index&lt;12 拒绝）。</summary>
        public bool WriteSlot(int index, double value)
        {
            if (Base == IntPtr.Zero || Proc == null || !Proc.CanWrite) return false;
            if (index < 12 || index > GpSize) return false;
            var ok = Proc.Write(Base + new IntPtr(Stride * (index - 1)), BitConverter.GetBytes(value));
            if (ok) Arr[index] = value;
            return ok;
        }

        /// <summary>请求插件校对/同步当前职业宏（对齐原版 request_add_macros；返回 计数与错误）。</summary>
        public (bool Ok, int Created, int Updated, int Existed, int Failed, string Error) RequestAddMacros(
            double timeout = 2.0, bool syncBind = true)
        {
            if (Proc == null) return (false, 0, 0, 0, 0, "未连接游戏进程");
            if (!Proc.CanWrite) return (false, 0, 0, 0, 0, "无法写入游戏进程（请以管理员身份运行，且与游戏权限一致）");
            try
            {
                Refresh();
                double cur = Arr[CtrlMacroReq];
                int seq = (cur >= 0 && cur < 1e9) ? (int)cur : 0;
                seq = (seq % 1000000) + 1;
                if (!WriteSlot(CtrlMacroType, syncBind ? 2.0 : 1.0))
                    return (false, 0, 0, 0, 0, "写入请求类型失败（OpenProcess 无写权限）");
                if (!WriteSlot(CtrlMacroReq, seq))
                    return (false, 0, 0, 0, 0, "写入请求序号失败（OpenProcess 无写权限）");
                var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0.2, timeout));
                while (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(80);
                    try { Refresh(); } catch { /* 读取失败继续等 ACK */ }
                    if ((int)Arr[CtrlMacroAck] == seq)
                        return (true, (int)Arr[CtrlMacroCreated], (int)Arr[CtrlMacroUpdated],
                                (int)Arr[CtrlMacroExisted], (int)Arr[CtrlMacroFailed], "");
                }
                return (false, 0, 0, 0, 0, "插件未响应：请确认已部署新版插件并在游戏内 /reload");
            }
            catch (Exception ex) { return (false, 0, 0, 0, 0, ex.Message); }
        }

        /// <summary>参数解码：vi=p/100, off=(p%100)/10, ln=p%10；ln&gt;4 时 ln-=4、scale=10（与 Python param() 一致）。</summary>
        public double Param(int p)
        {
            p = ParamAlias(p);
            int vi = p / 100, off = (p % 100) / 10, ln = p % 10;
            if (vi == 0 || off == 0 || ln == 0) return Arr[p + 10] / 1_000_000.0;
            double scale = 1.0;
            if (ln > 4) { ln -= 4; scale = 10.0; }
            long packed = (long)Arr[vi + 10];
            int shift = (off - ln) * 8;
            if (shift < 0) return 0.0;
            long mask = (1L << (8 * ln)) - 1;
            return ((packed >> shift) & mask) / scale;
        }

        private static int ParamAlias(int p) => p switch { 533 => 6053, 4566 => 4565, _ => p };

        /// <summary>光环表：start 段 63 槽；(剩余秒, 层数, own)。</summary>
        public Dictionary<int, (double Left, int Stacks, bool Own)> Auras(int start, int limit = AuraMax)
        {
            var outd = new Dictionary<int, (double, int, bool)>();
            for (int i = 1; i <= limit; i++)
            {
                int sid = (int)Arr[start + 2 * i + ArrayShift];
                if (sid <= 0 || sid >= 1000000000) break;
                int p = (int)Arr[start + 1 + 2 * i + ArrayShift];
                outd[sid] = (((p >> 16) & 0xFFFF) / 10.0, (p >> 8) & 0xFF, false);
            }
            return outd;
        }

        /// <summary>技能格表：usable/focus/cd/casttime/count 位段与 Python spell_cells 一致。</summary>
        public Dictionary<int, SpellCell> SpellCells()
        {
            var cells = new Dictionary<int, SpellCell>();
            for (int i = 1; i <= SpellMax; i++)
            {
                int sid = (int)Arr[SpellInfoStart + 2 * i + ArrayShift];
                if (sid <= 0) break;
                if (sid >= 1000000000) continue;
                long p = (long)Arr[SpellInfoStart + 1 + 2 * i + ArrayShift];
                cells[sid] = new SpellCell
                {
                    Usable = (int)(p & 0xFF),
                    Focus = (int)((p >> 8) & 0xFF),
                    Cd = ((p >> 16) & 0xFFFF) / 10.0,
                    CastTime = (int)((p >> 32) & 0xFF),
                    Count = (int)((p >> 40) & 0xFF),
                };
            }
            return cells;
        }

        public sealed class SpellCell
        {
            public int Usable;
            public int Focus;
            public double Cd;
            public int CastTime;
            public int Count;
        }
    }

    // ================================================================ DSL：词法
    public enum TokKind { Num, Str, Var, Group, Op, Lp, Rp, Lb, Rb, Comma, Word, Eof }

    public sealed class Tok
    {
        public TokKind Kind;
        public string S;
        public double N;
        public Tok(TokKind k, string s = null, double n = 0) { Kind = k; S = s; N = n; }
    }

    public static class Dsl
    {
        public static List<Tok> Lex(string expr)
        {
            var toks = new List<Tok>();
            int i = 0, n = expr.Length;
            while (i < n)
            {
                char c = expr[i];
                if (c is ' ' or '\t' or '\r' or '\n') { i++; continue; }
                if (c == '"')
                {
                    int j = expr.IndexOf('"', i + 1);
                    if (j < 0) j = n;
                    toks.Add(new Tok(TokKind.Str, expr[(i + 1)..j]));
                    i = j + 1;
                    continue;
                }
                if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(expr[i + 1])))
                {
                    int j = i; bool dot = false;
                    while (j < n && (char.IsDigit(expr[j]) || (expr[j] == '.' && !dot))) { dot |= expr[j] == '.'; j++; }
                    toks.Add(new Tok(TokKind.Num, null, double.Parse(expr[i..j], CultureInfo.InvariantCulture)));
                    i = j;
                    continue;
                }
                if (c == '$')
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(expr[j]) || expr[j] == '_' || expr[j] > 127)) j++;
                    toks.Add(new Tok(TokKind.Var, expr[(i + 1)..j]));
                    i = j;
                    continue;
                }
                if (c == '{')
                {
                    int j = expr.IndexOf('}', i + 1);
                    if (j < 0) j = n;
                    toks.Add(new Tok(TokKind.Group, expr[(i + 1)..j].Trim()));
                    i = j + 1;
                    continue;
                }
                if (expr.AsSpan(i).StartsWith("&&") || expr.AsSpan(i).StartsWith("||")) { toks.Add(new Tok(TokKind.Op, c.ToString())); i += 2; continue; }
                if (expr.AsSpan(i).StartsWith("!=") || expr.AsSpan(i).StartsWith("<=") || expr.AsSpan(i).StartsWith(">=")) { toks.Add(new Tok(TokKind.Op, expr.Substring(i, 2))); i += 2; continue; }
                if ("&|!=<>+".Contains(c)) { toks.Add(new Tok(TokKind.Op, c.ToString())); i++; continue; }
                if (c == '(') { toks.Add(new Tok(TokKind.Lp)); i++; continue; }
                if (c == ')') { toks.Add(new Tok(TokKind.Rp)); i++; continue; }
                if (c == '[') { toks.Add(new Tok(TokKind.Lb)); i++; continue; }
                if (c == ']') { toks.Add(new Tok(TokKind.Rb)); i++; continue; }
                if (c == ',') { toks.Add(new Tok(TokKind.Comma)); i++; continue; }
                if (c == '*') { i++; continue; }
                // 裸词
                int k = i;
                while (k < n && " \t\r\n()[]{},&|!=<>+\"*".IndexOf(expr[k]) < 0) k++;
                if (k == i) throw new FormatException($"bad char {c} at {i} in {expr}");
                toks.Add(new Tok(TokKind.Word, expr[i..k]));
                i = k;
            }
            toks.Add(new Tok(TokKind.Eof));
            return toks;
        }
    }

    // ================================================================ DSL：语法树
    public sealed class Node
    {
        public string Kind;                 // num/str/var/group/not/and/or/cmp/list/add/call
        public double Num;
        public string Str;
        public Node L, R;
        public List<Node> Items;            // list 元素
        public string CallName;
        public List<Node> Args;
        public static Node N(string kind) => new() { Kind = kind };
    }

    // ================================================================ DSL：解析
    public sealed class Parser
    {
        private readonly List<Tok> _t;
        private readonly string _src;
        private int _i;
        private static readonly HashSet<TokKind> AtomStart = new() { TokKind.Num, TokKind.Str, TokKind.Var, TokKind.Group, TokKind.Lp, TokKind.Word };

        private Parser(List<Tok> t, string src) { _t = t; _src = src; }

        private Tok Peek() => _t[_i];
        private Tok Next() => _t[_i++];

        public static Node Parse(string expr)
        {
            var p = new Parser(Dsl.Lex(expr), expr);
            return p.ParseRoot();
        }

        private Node ParseRoot()
        {
            var node = POr();
            while (true)
            {
                var t = Peek();
                if (t.Kind == TokKind.Eof) break;
                if (t.Kind is TokKind.Rb or TokKind.Rp) { Next(); continue; }
                if (t.Kind == TokKind.Op && t.S is "&" or "|")
                {
                    Next();
                    if (Peek().Kind is TokKind.Eof or TokKind.Rb or TokKind.Rp) continue;
                    var rhs = PAnd();
                    node = t.S == "&" ? new Node { Kind = "and", L = node, R = rhs } : new Node { Kind = "or", L = node, R = rhs };
                    continue;
                }
                if (AtomStart.Contains(t.Kind) || (t.Kind == TokKind.Op && t.S == "!"))
                {
                    node = new Node { Kind = "and", L = node, R = PUnary() };
                    continue;
                }
                break;
            }
            if (Peek().Kind != TokKind.Eof) throw new FormatException($"trailing in {_src}");
            return node;
        }

        private Node POr()
        {
            var node = PAnd();
            while (Peek().Kind == TokKind.Op && Peek().S == "|")
            {
                Next();
                if (Peek().Kind is TokKind.Eof or TokKind.Rb or TokKind.Rp) break;
                node = new Node { Kind = "or", L = node, R = PAnd() };
            }
            return node;
        }

        private Node PAnd()
        {
            var node = PUnary();
            while (true)
            {
                var t = Peek();
                if (t.Kind == TokKind.Op && t.S == "&")
                {
                    Next();
                    if (Peek().Kind is TokKind.Eof or TokKind.Rb or TokKind.Rp) break;
                    node = new Node { Kind = "and", L = node, R = PUnary() };
                }
                else if (AtomStart.Contains(t.Kind) || (t.Kind == TokKind.Op && t.S == "!"))
                    node = new Node { Kind = "and", L = node, R = PUnary() };
                else break;
            }
            return node;
        }

        private Node PUnary()
        {
            var t = Peek();
            if (t.Kind == TokKind.Op && t.S == "!") { Next(); return new Node { Kind = "not", L = PUnary() }; }
            if (t.Kind == TokKind.Op && t.S is "&" or "|") { Next(); return PUnary(); }
            return PCmp();
        }

        private Node PCmp()
        {
            var node = PSum();
            while (true)
            {
                var t = Peek();
                if (t.Kind == TokKind.Op && t.S is "=" or "!=" or "<" or "<=" or ">" or ">=")
                {
                    Next();
                    node = new Node { Kind = "cmp", Str = t.S, L = node, R = PRhsValue() };
                }
                else break;
            }
            return node;
        }

        private Node PSum()
        {
            var node = PAtom();
            while (Peek().Kind == TokKind.Op && Peek().S == "+")
            {
                Next();
                if (Peek().Kind is TokKind.Eof or TokKind.Rb or TokKind.Rp) break;
                node = new Node { Kind = "add", L = node, R = PAtom() };
            }
            return node;
        }

        private Node PRhsValue()
        {
            var t = Peek();
            if (t.Kind == TokKind.Lb) { Next(); return new Node { Kind = "list", Items = PListItems() }; }
            var first = PAtom();
            if (Peek().Kind != TokKind.Comma) return first;
            var items = new List<Node>();
            Node ToItem(Node n) => n.Kind switch
            {
                "num" => new Node { Kind = "num", Num = n.Num },
                "str" => new Node { Kind = "str", Str = n.Str },
                "list" => null,
                _ => new Node { Kind = "str", Str = n.Str },
            };
            var it = ToItem(first);
            if (it != null) items.Add(it);
            while (Peek().Kind == TokKind.Comma)
            {
                Next();
                if (Peek().Kind is TokKind.Eof or TokKind.Rb or TokKind.Rp) break;
                it = ToItem(PAtom());
                if (it != null) items.Add(it);
            }
            return new Node { Kind = "list", Items = items };
        }

        private Node PAtom()
        {
            var t = Next();
            switch (t.Kind)
            {
                case TokKind.Num: return new Node { Kind = "num", Num = t.N };
                case TokKind.Str: return new Node { Kind = "str", Str = t.S };
                case TokKind.Var: return new Node { Kind = "var", Str = t.S };
                case TokKind.Group: return new Node { Kind = "group", Str = t.S };
                case TokKind.Lp:
                    var node = POr();
                    if (Peek().Kind == TokKind.Rp) Next();
                    return node;
                case TokKind.Lb: return new Node { Kind = "list", Items = PListItems() };
                case TokKind.Word:
                    if (Peek().Kind == TokKind.Lb) { Next(); return new Node { Kind = "call", CallName = t.S, Args = PCallArgs() }; }
                    return new Node { Kind = "str", Str = t.S };
            }
            throw new FormatException($"bad token in {_src}");
        }

        private List<Node> PListItems()
        {
            var vals = new List<Node>();
            if (Peek().Kind == TokKind.Rb) { Next(); return vals; }
            while (true)
            {
                var t = Next();
                switch (t.Kind)
                {
                    case TokKind.Num: vals.Add(new Node { Kind = "num", Num = t.N }); break;
                    case TokKind.Str: vals.Add(new Node { Kind = "str", Str = t.S }); break;
                    case TokKind.Word: vals.Add(new Node { Kind = "word", Str = t.S }); break;
                    case TokKind.Comma: continue;
                    case TokKind.Rb: goto done;
                    default: throw new FormatException($"bad list item in {_src}");
                }
                if (Peek().Kind == TokKind.Comma) Next();
                else if (Peek().Kind == TokKind.Rb) { Next(); goto done; }
                else break;
            }
        done:
            return vals;
        }

        private List<Node> PCallArgs()
        {
            var args = new List<Node>();
            if (Peek().Kind == TokKind.Rb) { Next(); return args; }
            while (true)
            {
                var t = Next();
                switch (t.Kind)
                {
                    case TokKind.Num: args.Add(new Node { Kind = "num", Num = t.N }); break;
                    case TokKind.Str: args.Add(new Node { Kind = "str", Str = t.S }); break;
                    case TokKind.Word: args.Add(new Node { Kind = "word", Str = t.S }); break;
                    case TokKind.Comma: continue;
                    case TokKind.Rb: goto done;
                    default: throw new FormatException($"bad arg in {_src}");
                }
                if (Peek().Kind == TokKind.Comma) Next();
                else if (Peek().Kind == TokKind.Rb) { Next(); goto done; }
                else break;
            }
        done:
            return args;
        }
    }

    // ================================================================ 真值/比较
    public static bool Truth(object v) => v switch
    {
        bool b => b,
        double d => d != 0,
        string s => s.Length > 0,
        _ => v != null,
    };

    public static double StringCode(string s)
    {
        var raw = Encoding.UTF8.GetBytes(s);
        if (raw.Length > 96) raw = raw[..96];
        double sum = 0;
        foreach (var b in raw) sum += b;
        return raw.Length * 65536 + sum;
    }

    public static bool Compare(string op, object a, object b)
    {
        if (a is string as_ && b is string bs_)
            return op switch
            {
                "=" => as_ == bs_, "!=" => as_ != bs_, "<" => string.CompareOrdinal(as_, bs_) < 0,
                "<=" => string.CompareOrdinal(as_, bs_) <= 0, ">" => string.CompareOrdinal(as_, bs_) > 0,
                _ => string.CompareOrdinal(as_, bs_) >= 0,
            };
        double av = a is string sa ? StringCode(sa) : Convert.ToDouble(a);
        double bv = b is string sb ? StringCode(sb) : Convert.ToDouble(b);
        const double eps = 1e-9;
        return op switch
        {
            "=" => Math.Abs(av - bv) < eps, "!=" => Math.Abs(av - bv) >= eps,
            "<" => av < bv, "<=" => av <= bv, ">" => av > bv, _ => av >= bv,
        };
    }
}