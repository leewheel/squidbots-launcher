using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 端口工具：连通性探测 + netstat 全表（3 秒缓存，避免每秒重开进程）
public static class PortUtil
{
    private static readonly object Gate = new();
    private static DateTime _at = DateTime.MinValue;
    private static Dictionary<int, int> _owners = new();
    private static Task<Dictionary<int, int>> _job;
    private static Task<Dictionary<int, int>> _runningJob;

    //By leewheel 20261214 改成带取消令牌的 ConnectAsync：以前用 Task.WhenAny 丢下超时的连接任务，
// 连接被丢弃后 SocketException(995/10061) 变成未观察异常刷屏，这里一次连接一次取消，异常就地收掉
    public static async Task<bool> IsOpenAsync(int port, int timeoutMs = 800)
    {
        if (port <= 0) return false;
        using var cts = new CancellationTokenSource(Math.Max(1, timeoutMs));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    //By leewheel 20261226 端口监听表改走原生 Win32 GetExtendedTcpTable，彻底消灭每 3 秒拉 netstat.exe 子进程的开销；
    // 同时补全单飞合并：并发调用或 fresh=true 都复用同一个在途任务，失败时返回上一次有效快照而不是空字典。
    [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, uint ulAf, int tableClass, uint reserved);

    // TCP_TABLE_OWNER_PID_LISTENER = 3（只返回 LISTENING 行，比 netstat 全量连接表小得多）；AF_INET = 2
    private static Dictionary<int, int> ReadTcpTableNative()
    {
        var map = new Dictionary<int, int>();
        int size = 0;
        var rc = GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        if (rc != 122 && rc != 0) return null; // 122 = ERROR_INSUFFICIENT_BUFFER
        if (size <= 0) size = 65536;
        IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
        try
        {
            rc = GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0);
            if (rc != 0) return null;
            int count = System.Runtime.InteropServices.Marshal.ReadInt32(buffer, 0);
            // MIB_TCPROW_OWNER_PID：6 个 uint（State, LocalAddr, LocalPort, RemoteAddr, RemotePort, OwningPid）= 24 字节
            const int rowSize = 24;
            for (int i = 0; i < count; i++)
            {
                var rowPtr = buffer + 4 + i * rowSize;
                var state = System.Runtime.InteropServices.Marshal.ReadInt32(rowPtr, 0);
                if (state != 2) continue; // MIB_TCP_STATE_LISTEN = 2
                uint localPortRaw = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(rowPtr, 8);
                int owningPid = System.Runtime.InteropServices.Marshal.ReadInt32(rowPtr, 20);
                int port = (int)(((localPortRaw & 0xFF) << 8) | ((localPortRaw >> 8) & 0xFF));
                if (port > 0) map[port] = owningPid;
            }
            return map;
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }
    //End By leewheel

    //By leewheel 20261214 端口 → 监听进程 PID；fresh=true 绕过 3 秒缓存（启动瞬间必须拿最新快照）
    public static async Task<Dictionary<int, int>> ListeningMapAsync(bool fresh = false)
    {
        Task<Dictionary<int, int>> job;
        lock (Gate)
        {
            // fresh 请求若发现已有在途拉取（< 1 秒内刚起）也直接复用，避免循环里连续 fresh 叠出一串子进程
            if (_job != null && (!fresh && DateTime.UtcNow - _at < TimeSpan.FromSeconds(3)
                || fresh && DateTime.UtcNow - _at < TimeSpan.FromSeconds(0.8)))
                job = _job;
            else if (_runningJob != null)
                job = _runningJob;
            else
            {
                _at = DateTime.UtcNow;
                job = Task.Run(() =>
                {
                    var map = ReadTcpTableNative();
                    if (map != null) return map;
                    // 原生 API 失败才退回 netstat，并加 8 秒超时
                    var fallback = new Dictionary<int, int>();
                    try
                    {
                        var psi = new ProcessStartInfo("netstat.exe", "-ano -p TCP")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                        };
                        using var p = Process.Start(psi);
                        if (p != null)
                        {
                            var readTask = p.StandardOutput.ReadToEndAsync();
                            if (Task.WhenAny(readTask, Task.Delay(8000)).GetAwaiter().GetResult() == readTask)
                            {
                                var text = readTask.GetAwaiter().GetResult();
                                foreach (var line in text.Split('\n'))
                                {
                                    var parts = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                                    if (parts.Length < 5) continue;
                                    if (!parts[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase)) continue;
                                    var local = parts[1];
                                    var colon = local.LastIndexOf(':');
                                    if (colon < 0) continue;
                                    if (!int.TryParse(local.AsSpan(colon + 1), out var port)) continue;
                                    if (!int.TryParse(parts[4], out var pid)) continue;
                                    fallback[port] = pid;
                                }
                                return fallback;
                            }
                            try { p.Kill(true); } catch { }
                        }
                    }
                    catch { }
                    lock (Gate) { return _owners; }
                });
                _runningJob = job;
                _job = job;
            }
        }
        var result = await job;
        lock (Gate)
        {
            if (ReferenceEquals(_runningJob, job)) _runningJob = null;
            if (result != null && result.Count > 0) _owners = result;
            else if (_owners.Count > 0) result = _owners;
        }
        return result;
    }

    public static async Task<int> OwnerPidAsync(int port, bool fresh = false)
    {
        var map = await ListeningMapAsync(fresh);
        return map.TryGetValue(port, out var pid) ? pid : 0;
    }
}