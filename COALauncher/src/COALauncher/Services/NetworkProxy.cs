//By leewheel 20261230 网络代理自适应：启动器此前在所有 GitHub 请求上硬编码 UseProxy=false，
//  目的是绕开「系统里留着未启动的 127.0.0.1:7897 代理导致检查更新报目标计算机积极拒绝」；
//  但玩家真正开了全局代理（梯子）后也被一并绕过，GitHub 下载全程 0 B/s。
//  现在改为：默认 auto 模式，探测 WinINET 系统代理端口是否连通——通了就走系统代理，
//  没通就自动回落直连；launcher.config.json 可用 proxyMode（auto/system/direct）与 proxyUrl 手动指定。
using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;

namespace COALauncher.Services;

internal static class NetworkProxy
{
    public enum Mode { Auto, System, Direct }

    private static readonly object Gate = new();
    private static readonly TimeSpan ProbeTtl = TimeSpan.FromSeconds(5);
    private static readonly Uri ProbeTarget = new("https://github.com/");

    private static Mode _mode = Mode.Auto;
    private static Uri _forcedProxy;
    private static DateTime _lastProbe = DateTime.MinValue;
    private static bool _useProxy;
    private static Uri _activeProxy;
    private static string _description = "直连（未探测）";

    /// <summary>读取 launcher.config.json 的 proxyMode / proxyUrl 并重置探测缓存。</summary>
    public static void Configure(string modeText, string proxyUrl)
    {
        var mode = Mode.Auto;
        if (string.Equals(modeText, "system", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "proxy", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "代理", StringComparison.Ordinal))
            mode = Mode.System;
        else if (string.Equals(modeText, "direct", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "直连", StringComparison.Ordinal))
            mode = Mode.Direct;

        Uri forced = null;
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            var s = proxyUrl.Trim();
            if (!s.Contains("://")) s = "http://" + s;
            Uri.TryCreate(s, UriKind.Absolute, out forced);
        }
        lock (Gate)
        {
            _mode = mode;
            _forcedProxy = forced;
            _lastProbe = DateTime.MinValue;
        }
    }

    /// <summary>当前生效的代理状态；5 秒内复用缓存，避免每次请求都做 TCP 探测。</summary>
    public static (bool UseProxy, Uri Proxy, string Description) Resolve(bool forceRefresh = false)
    {
        lock (Gate)
        {
            if (!forceRefresh && DateTime.UtcNow - _lastProbe < ProbeTtl)
                return (_useProxy, _activeProxy, _description);

            var (use, proxy, desc) = Detect();
            _useProxy = use;
            _activeProxy = proxy;
            _description = desc;
            _lastProbe = DateTime.UtcNow;
            return (use, proxy, desc);
        }
    }

    private static (bool UseProxy, Uri Proxy, string Description) Detect()
    {
        if (_mode == Mode.Direct)
            return (false, null, "直连（配置指定 proxyMode=direct）");

        Uri candidate = null;
        string source = "";
        if (_forcedProxy != null)
        {
            candidate = _forcedProxy;
            source = "配置指定代理";
        }
        else if (_mode == Mode.System || _mode == Mode.Auto)
        {
            try
            {
                var sys = HttpClient.DefaultProxy;
                var got = sys?.GetProxy(ProbeTarget);
                // .NET 的 DefaultProxy 对「无需代理」的目标会返回目标地址本身
                if (got != null && !(got.Host.Equals(ProbeTarget.Host, StringComparison.OrdinalIgnoreCase) && got.Port == ProbeTarget.Port))
                {
                    candidate = got;
                    source = "系统代理";
                }
            }
            catch { }
        }

        if (candidate == null)
        {
            if (_mode == Mode.System)
                return (false, null, "直连（系统未配置代理，proxyMode=system）");
            return (false, null, "直连（系统未配置代理）");
        }
        if (candidate.Scheme != Uri.UriSchemeHttp && candidate.Scheme != Uri.UriSchemeHttps)
            return (false, null, $"直连（{source} {candidate.Authority} 的协议 {candidate.Scheme} 不受支持）");
        if (!IsReachable(candidate))
        {
            // 还原旧行为：系统里挂着未启动的本地代理时自动直连，绝不报「目标计算机积极拒绝」
            return (false, null, $"直连（{source} {candidate.Authority} 未启动或不可达）");
        }
        return (true, candidate, $"{source} {candidate.Authority}（已连通）");
    }

    /// <summary>快速探测代理监听端口是否可达（本地代理毫秒级，远程最多等 1.5 秒）。</summary>
    private static bool IsReachable(Uri proxy)
    {
        try
        {
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            var connect = socket.ConnectAsync(proxy.Host, proxy.Port);
            if (!connect.Wait(1500)) return false;
            return socket.Connected;
        }
        catch { return false; }
    }

    public static bool IsActive => Resolve().UseProxy;
    public static string Describe() => Resolve().Description;

    /// <summary>状态变化键：代理连通/断开时让长生命周期 HttpClient 自动重建。</summary>
    public static string CurrentKey() => Resolve().UseProxy ? "P:" + Resolve().Proxy : "D";

    /// <summary>统一创建 HTTP 处理器。走代理时忽略 pinnedIp（锁目标 IP 会绕过代理）。</summary>
    public static HttpMessageHandler CreateHandler(System.Net.IPAddress pinnedIp = null)
    {
        var (useProxy, proxy, _) = Resolve();
        var dec = DecompressionMethods.All;
        if (useProxy && proxy != null)
        {
            var wp = new WebProxy(proxy) { BypassProxyOnLocal = false };
            if (!string.IsNullOrEmpty(proxy.UserInfo))
            {
                var parts = proxy.UserInfo.Split(':', 2);
                wp.Credentials = new NetworkCredential(Uri.UnescapeDataString(parts[0]),
                    parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            }
            return new HttpClientHandler { UseProxy = true, Proxy = wp, AutomaticDecompression = dec };
        }
        if (pinnedIp != null)
        {
            return new SocketsHttpHandler
            {
                UseProxy = false,
                AutomaticDecompression = dec,
                ConnectCallback = async (ctx, ct) =>
                {
                    // 只对已测出的目标端口（443）锁 IP；若重定向到别的主机，仍按原域名正常解析
                    var ip = ctx.DnsEndPoint.Port == 443 ? pinnedIp : null;
                    var socket = new Socket(ip?.AddressFamily ?? AddressFamily.InterNetwork,
                        SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        if (ip != null)
                            await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), ct).ConfigureAwait(false);
                        else
                            await socket.ConnectAsync(ctx.DnsEndPoint.Host, ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                }
            };
        }
        return new HttpClientHandler { UseProxy = false, Proxy = null, AutomaticDecompression = dec };
    }

    /// <summary>创建遵循当前代理状态的 HttpClient。</summary>
    public static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient(CreateHandler()) { Timeout = timeout };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CoA-Launcher");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        return client;
    }
}
//End By leewheel
