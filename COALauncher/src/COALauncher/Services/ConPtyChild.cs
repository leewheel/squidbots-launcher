//By leewheel 20261225 Windows 伪控制台（ConPTY）托管器：专供 authserver 使用
// 为什么需要它：
//   1) authserver 的启动日志总量只有 ~3.3KB，stdout 接到管道时 MSVC CRT 是全缓冲（4KB），不满不吐 → 启动器读不到任何内容；
//   2) 它自己的文件日志 Auth.log 虽然每条 LOG_INFO 都写，但 AppenderFile 只对 WARN 及以上或「距上次刷盘 ≥250ms」的消息才 fflush，
//      authserver 启动那几百毫秒的日志全憋在 FILE* 缓冲里，进程闲着时永远看不到；
//   3) 把 authserver 放进伪控制台后，它认为 stdout 是控制台 → 逐行实时刷出，ConPTY 经管道把输出交给我们。
// 本类只负责拉起进程并给出输出流（UTF-8，带 VT 控制序列，由调用方清理后落盘），进程退出后调用 CloseConsole 释放。
//End By leewheel
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace COALauncher.Services;

//By leewheel 20261225
public sealed class ConPtyChild : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct COORD { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, IntPtr lpPipeAttributes, int nSize);

    //By leewheel 20261225 加 ExactSpelling，避免默认 CharSet 探测 A/W 后缀入口；失败时把 HRESULT 十六进制带进异常，便于日志定位
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int CreatePseudoConsole(COORD size, IntPtr hInput, IntPtr hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = (IntPtr)0x00020016;

    private IntPtr _hPC;
    private IntPtr _hInWrite;
    private SafeFileHandle _outHandle;

    public Process Process { get; private set; }
    public Stream Output { get; private set; }
    public int Pid => Process?.Id ?? 0;

    /// <summary>起一个挂在伪控制台里的子进程（输出为 UTF-8 + VT 控制序列）。</summary>
    public static ConPtyChild Start(string exe, string cwd, short cols = 500, short rows = 60)
    {
        //By leewheel 20261225 与微软官方 ConPTY 示例相同的句柄流转：ConPTY 自己持有 in 读端、out 写端
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "创建伪控制台输入管道失败");
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
        {
            CloseHandle(inRead); CloseHandle(inWrite);
            throw new Win32Exception(Marshal.GetLastWin32Error(), "创建伪控制台输出管道失败");
        }
        var hr = CreatePseudoConsole(new COORD { X = cols, Y = rows }, inRead, outWrite, 0, out var hPC);
        CloseHandle(inRead);
        CloseHandle(outWrite);
        if (hr != 0)
        {
            CloseHandle(inWrite); CloseHandle(outRead);
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"创建伪控制台失败（HRESULT=0x{hr:X8}）");
        }

        IntPtr attrList = IntPtr.Zero;
        PROCESS_INFORMATION pi = default;
        try
        {
            IntPtr attrSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
            attrList = Marshal.AllocHGlobal(attrSize);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref attrSize))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "初始化伪控制台属性列表失败");
            if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "绑定伪控制台到进程失败");

            var siEx = new STARTUPINFOEX();
            siEx.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            siEx.lpAttributeList = attrList;
            var cmd = new StringBuilder("\"" + exe + "\"");
            if (!CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT, IntPtr.Zero, cwd, ref siEx, out pi))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "在伪控制台里创建进程失败");
        }
        catch
        {
            if (attrList != IntPtr.Zero) { try { DeleteProcThreadAttributeList(attrList); } catch { } Marshal.FreeHGlobal(attrList); }
            ClosePseudoConsole(hPC);
            CloseHandle(inWrite);
            CloseHandle(outRead);
            throw;
        }
        finally
        {
            if (attrList != IntPtr.Zero)
            {
                try { DeleteProcThreadAttributeList(attrList); } catch { }
                Marshal.FreeHGlobal(attrList);
            }
        }

        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        var child = new ConPtyChild
        {
            _hPC = hPC,
            _hInWrite = inWrite,   // 必须保持打开：关掉它伪控制台会认为输入结束
            _outHandle = new SafeFileHandle(outRead, ownsHandle: true),
        };
        child.Output = new FileStream(child._outHandle, FileAccess.Read, 8192, isAsync: false);
        try { child.Process = Process.GetProcessById(pi.dwProcessId); }
        catch { child.Process = null; }
        return child;
    }

    /// <summary>子进程退出后调用：关掉伪控制台（输出管道随即 EOF，读取循环自然结束）。可重复调用。</summary>
    public void CloseConsole()
    {
        if (_hPC != IntPtr.Zero)
        {
            var pc = _hPC;
            _hPC = IntPtr.Zero;
            try { ClosePseudoConsole(pc); } catch { }
        }
        if (_hInWrite != IntPtr.Zero)
        {
            var h = _hInWrite;
            _hInWrite = IntPtr.Zero;
            try { CloseHandle(h); } catch { }
        }
    }

    public void Dispose()
    {
        CloseConsole();
        try { Output?.Dispose(); } catch { }
        Output = null;
    }

    //By leewheel 20261225 清理 ConPTY 输出里的 VT 控制序列，得到干净文本；不完整的序列留到下一块再拼
    public static string CleanPty(string s, out string tail)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\x1b')
            {
                if (i + 1 >= s.Length) break;
                char n = s[i + 1];
                if (n == '[')
                {
                    int j = i + 2;
                    while (j < s.Length && !(s[j] >= '@' && s[j] <= '~')) j++;
                    if (j >= s.Length) break;
                    i = j + 1;
                    continue;
                }
                if (n == ']')
                {
                    int j = i + 2;
                    while (j < s.Length && s[j] != '\x07' && !(s[j] == '\x1b' && j + 1 < s.Length && s[j + 1] == '\\')) j++;
                    if (j >= s.Length) break;
                    i = s[j] == '\x07' ? j + 1 : j + 2;
                    continue;
                }
                i += 2;
                continue;
            }
            if (c == '\r') { i++; continue; }
            if (c == '\b') { if (sb.Length > 0) sb.Length--; i++; continue; }
            if (c == '\0') { i++; continue; }
            sb.Append(c);
            i++;
        }
        tail = s.Substring(i);
        return sb.ToString();
    }
}
//End By leewheel