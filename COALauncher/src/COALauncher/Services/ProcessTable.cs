using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class ProcRow
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public long MemoryBytes { get; init; }
    public string File { get; set; } = "";
}

//By leewheel 20261214 进程表：一次 tasklist 取全表并缓存 3 秒，路径按 PID 缓存 60 秒
// 原版教训（2026-11-15）：状态轮询每 5 秒各开一个 PowerShell 会把玩家的电脑拖死，这里全部改成原生调用
public static class ProcessTable
{
    private static readonly object Gate = new();
    private static DateTime _tableAt = DateTime.MinValue;
    private static List<ProcRow> _rows = new();
    //By leewheel 20261226 单飞任务：并发轮询/切页刷新共用同一次进程表拉取，绝不同时拉起多个 tasklist 子进程
    private static Task<List<ProcRow>> _inflight;
    private static readonly Dictionary<int, (string path, DateTime at)> _paths = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr handle, uint flags, StringBuilder buffer, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    //By leewheel 20261228 原生读取进程命令行（PEB -> RTL_USER_PROCESS_PARAMETERS -> CommandLine，x64），
    // 不开 PowerShell / wmic 子进程；用于识别端口上的 python.exe 跑的是哪个 squidbots.py。
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass,
        ref PROCESS_BASIC_INFORMATION processInformation, int processInformationLength, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out int lpNumberOfBytesRead);

    private static readonly Dictionary<int, (string cmd, DateTime at)> _cmds = new();

    private static IntPtr ReadPtr(IntPtr hProcess, IntPtr addr)
    {
        var buf = new byte[IntPtr.Size];
        return ReadProcessMemory(hProcess, addr, buf, buf.Length, out var got) && got == buf.Length
            ? new IntPtr(BitConverter.ToInt64(buf, 0)) : IntPtr.Zero;
    }

    public static string CommandLineOf(int pid, bool fresh = false)
    {
        if (pid <= 0) return "";
        lock (Gate)
        {
            if (!fresh && _cmds.TryGetValue(pid, out var cached) && DateTime.UtcNow - cached.at < TimeSpan.FromMinutes(1))
                return cached.cmd;
        }
        string cmd = "";
        var handle = OpenProcess(0x0400 | 0x0010, false, pid); // PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
        if (handle == IntPtr.Zero) handle = OpenProcess(0x1000 | 0x0010, false, pid);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var pbi = new PROCESS_BASIC_INFORMATION();
                if (NtQueryInformationProcess(handle, 0, ref pbi, Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(), out _) == 0
                    && pbi.PebBaseAddress != IntPtr.Zero)
                {
                    // x64: PEB->ProcessParameters 偏移 0x20；RTL_USER_PROCESS_PARAMETERS->CommandLine 偏移 0x70
                    var procParams = ReadPtr(handle, pbi.PebBaseAddress + 0x20);
                    if (procParams != IntPtr.Zero)
                    {
                        var header = new byte[16];
                        if (ReadProcessMemory(handle, procParams + 0x70, header, 16, out var got) && got == 16)
                        {
                            int len = BitConverter.ToUInt16(header, 0);
                            var bufPtr = new IntPtr(BitConverter.ToInt64(header, 8));
                            if (len > 0 && len < 32768 && bufPtr != IntPtr.Zero)
                            {
                                var raw = new byte[len];
                                if (ReadProcessMemory(handle, bufPtr, raw, len, out var got2) && got2 == len)
                                    cmd = Encoding.Unicode.GetString(raw).TrimEnd('\0');
                            }
                        }
                    }
                }
            }
            catch { }
            finally { CloseHandle(handle); }
        }
        lock (Gate)
        {
            if (_cmds.Count > 2000) _cmds.Clear();
            _cmds[pid] = (cmd, DateTime.UtcNow);
        }
        return cmd;
    }

    [DllImport("psapi.dll")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out PROCESS_MEMORY_COUNTERS counters, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }

    //By leewheel 20261226 进程表拉取重构：
    // ① 去掉 /SVC：解析只用前 5 列（名称/PID/会话/内存），/SVC 让 tasklist 额外遍历 SCM 服务列表慢数倍；
    // ② 单飞合并：并发请求共用 _inflight，不再每 3 秒叠起多个 tasklist.exe；
    // ③ 8 秒超时强杀并回退上一次有效快照（旧版超时/失败把空表写进缓存，导致运行中的服务被误判停止/外来占用）；
    // ④ 进程路径缓存防无限膨胀。
    public static async Task<List<ProcRow>> RowsAsync(bool fresh = false)
    {
        Task<List<ProcRow>> job;
        lock (Gate)
        {
            if (!fresh && DateTime.UtcNow - _tableAt < TimeSpan.FromSeconds(3)) return _rows;
            job = _inflight;
            if (job == null)
            {
                job = Task.Run(FetchRowsAsync);
                _inflight = job;
            }
        }
        var result = await job.ConfigureAwait(false);
        lock (Gate) { if (ReferenceEquals(_inflight, job)) _inflight = null; }
        return result;
    }

    //By leewheel 20261228 原生 Toolhelp32 快照替代 tasklist.exe 子进程：
    // 实测老大机器（装火绒/EDR）每次拉 tasklist.exe 要 5~8 秒甚至触发超时，导致状态扫描慢、界面状态长期滞后；
    // Toolhelp32 是内核级快照 API，零子进程、全表枚举耗时 <5 毫秒，且不再被防护软件挂起子进程。
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    private static Task<List<ProcRow>> FetchRowsAsync()
    {
        var rows = new List<ProcRow>();
        var ok = false;
        try
        {
            var snap = CreateToolhelp32Snapshot(0x00000002, 0); // TH32CS_SNAPPROCESS
            if (snap != IntPtr.Zero && snap.ToInt64() != -1)
            {
                try
                {
                    var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                    if (Process32FirstW(snap, ref pe))
                    {
                        do
                        {
                            rows.Add(new ProcRow { Pid = (int)pe.th32ProcessID, Name = pe.szExeFile ?? "", MemoryBytes = 0 });
                            pe.dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>();
                        } while (Process32NextW(snap, ref pe));
                        ok = true;
                    }
                }
                finally { CloseHandle(snap); }
            }
        }
        catch { ok = false; }

        lock (Gate)
        {
            if (ok)
            {
                _rows = rows;
                _tableAt = DateTime.UtcNow;
                if (_paths.Count > 2000) _paths.Clear();
                return Task.FromResult(rows);
            }
            // 拉取失败：绝不用空表覆盖已有缓存，只记 1 秒退避后可重试，并返回上一次有效快照
            _tableAt = DateTime.UtcNow - TimeSpan.FromSeconds(2);
            return Task.FromResult(_rows);
        }
    }
    //End By leewheel

    public static string PathOf(int pid, bool fresh = false)
    {
        lock (Gate)
        {
            if (!fresh && _paths.TryGetValue(pid, out var cached) && DateTime.UtcNow - cached.at < TimeSpan.FromMinutes(1))
                return cached.path;
        }
        string path = "";
        var handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                var size = sb.Capacity;
                if (QueryFullProcessImageNameW(handle, 0, sb, ref size)) path = sb.ToString(0, size);
            }
            finally { CloseHandle(handle); }
        }
        lock (Gate) _paths[pid] = (path, DateTime.UtcNow);
        return path;
    }

    public static long WorkingSetOf(int pid)
    {
        var handle = OpenProcess(0x0400 | 0x1000, false, pid);
        if (handle == IntPtr.Zero) return 0;
        try
        {
            if (GetProcessMemoryInfo(handle, out var counters, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>()))
                return (long)counters.WorkingSetSize.ToUInt64();
            return 0;
        }
        finally { CloseHandle(handle); }
    }

    public static async Task<bool> KillTreeAsync(int pid, bool force)
    {
        try
        {
            if (pid <= 0) return false;
            var args = $"/PID {pid} /T" + (force ? " /F" : "");
            var psi = new ProcessStartInfo("taskkill.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return false;
            //By leewheel 20261228 taskkill 自身最多等 15 秒：防止个别驱动钩子导致 taskkill 挂死、把整个停止流程永久吊在 stopping
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!p.HasExited) p.Kill(true); } catch { }
                return false;
            }
            //End By leewheel
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    public static bool Alive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    public static void InvalidatePaths() { lock (Gate) { _paths.Clear(); _cmds.Clear(); } }
}