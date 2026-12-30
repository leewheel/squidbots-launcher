//By leewheel 20261230 网络代理自适应。设计原则（老大明确要求）：
//  1) **绝不写死任何 IP / 端口**。每个玩家的梯子端口都不一样（clash 常见 7890/7897、v2ray 10808/10809、
//     ssr 1080、公司代理 8080…），硬编码必然只对作者本人有效。
//  2) 代理来源按优先级自动收集：玩家手动填的 > 环境变量 > Windows 系统代理（WinINET）> 一个个试常见端口。
//  3) 判定「可用」必须是**真的能转发 HTTPS**（发 CONNECT 拿到 200），
//     而不是「端口能连上」——端口通但代理进程没在出网的情况非常常见，
//     之前只测 TCP 连通会误判成可用，结果所有请求都打到一个黑洞里，表现就是「开着代理却 0 速度」。
//  4) 全都不通时自动回落直连，不报「目标计算机积极拒绝」。
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace COALauncher.Services;

internal static class NetworkProxy
{
    public enum Mode { Auto, Manual, Direct }

    private static readonly object Gate = new();
    private static readonly TimeSpan ProbeTtl = TimeSpan.FromSeconds(5);
    private static readonly Uri ProbeTarget = new("https://github.com/");

    private static Mode _mode = Mode.Auto;
    private static Uri _manualProxy;
    private static DateTime _lastProbe = DateTime.MinValue;
    private static bool _useProxy;
    private static Uri _activeProxy;
    private static string _description = "直连（未探测）";
    // 手动指定且已验证通过的地址，下次探测时优先复用（避免玩家填对了却被自动探测覆盖）
    private static string _lastGoodManual = "";

    /// <summary>
    /// 读取 launcher.config.json / 玩家设置里的 proxyMode 与 proxyUrl 并重置探测缓存。
    /// modeText: auto=自动（系统代理+常见端口）、manual=只用下面填的地址、direct=强制直连。
    /// </summary>
    public static void Configure(string modeText, string proxyUrl)
    {
        var mode = Mode.Auto;
        if (string.Equals(modeText, "manual", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "system", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "proxy", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "代理", StringComparison.Ordinal))
            mode = Mode.Manual;
        else if (string.Equals(modeText, "direct", StringComparison.OrdinalIgnoreCase)
            || string.Equals(modeText, "直连", StringComparison.Ordinal))
            mode = Mode.Direct;

        Uri manual = null;
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            var s = proxyUrl.Trim();
            if (!s.Contains("://")) s = "http://" + s;
            Uri.TryCreate(s, UriKind.Absolute, out manual);
        }

        lock (Gate)
        {
            _mode = mode;
            _manualProxy = manual;
            _lastProbe = DateTime.MinValue;
        }
    }

    /// <summary>玩家在设置页改了代理：立即生效，不用重开启动器。</summary>
    public static void ApplyManual(string modeText, string proxyUrl)
    {
        Configure(modeText, proxyUrl);
        Resolve(forceRefresh: true);
    }

    /// <summary>当前生效的代理状态；5 秒内复用缓存，避免每次请求都做探测。</summary>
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
            return (false, null, "直连（已设为不使用代理）");

        // 优先级 1：玩家自己填的地址（只有填了才算，绝不猜）
        if (_manualProxy != null)
        {
            if (_manualProxy.Scheme != Uri.UriSchemeHttp && _manualProxy.Scheme != Uri.UriSchemeHttps)
                return (false, null, $"直连（填写的地址协议 {_manualProxy.Scheme} 不支持，请填 http://IP:端口）");
            var verdict = VerifyTunnel(_manualProxy);
            if (verdict.Ok)
            {
                _lastGoodManual = _manualProxy.ToString();
                return (true, _manualProxy, $"手动设置 {_manualProxy.Authority}（已连通）");
            }
            // manual 模式下填错就是填错，明确告诉玩家，不要偷偷直连让人以为在走代理
            if (_mode == Mode.Manual)
                return (false, null, $"直连（手动设置的 {_manualProxy.Authority} 不可用：{verdict.Reason}）");
            return (false, null, $"直连（手动设置的 {_manualProxy.Authority} 不可用：{verdict.Reason}）");
        }

        if (_mode == Mode.Manual)
            return (false, null, "直连（选了手动代理但地址没填，请在设置里填写，例如 127.0.0.1:7890）");

        // 优先级 2：Windows 系统代理（直接读注册表 Internet Settings）。
        //  这是玩家认知里的「我开着代理」——梯子勾「系统代理」就是写这里。
        //  **不能**用 HttpClient.DefaultProxy 来读：.NET 在 Windows 上会把 HTTP_PROXY/HTTPS_PROXY
        //  环境变量混进 DefaultProxy 的结果里，而各种开发工具/沙箱常往环境变量塞一个自己的内部端口，
        //  结果真正的梯子（注册表里的 7897）被顶掉，表现就是「明明开着代理却全部超时」。
        var registryProxy = ReadSystemProxyFromRegistry();
        if (registryProxy != null)
        {
            var verdict = VerifyTunnel(registryProxy);
            if (verdict.Ok) return (true, registryProxy, $"系统代理 {registryProxy.Authority}（已连通）");
        }

        // 优先级 3：环境变量（有些命令行梯子只设环境变量，不写注册表）
        foreach (var name in new[] { "HTTPS_PROXY", "https_proxy", "ALL_PROXY", "all_proxy", "HTTP_PROXY", "http_proxy" })
        {
            var raw = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Uri.TryCreate(raw.Contains("://") ? raw : "http://" + raw, UriKind.Absolute, out var envProxy)) continue;
            if (envProxy.Scheme != Uri.UriSchemeHttp && envProxy.Scheme != Uri.UriSchemeHttps) continue;
            var verdict = VerifyTunnel(envProxy);
            if (verdict.Ok) return (true, envProxy, $"环境变量 {name} {envProxy.Authority}（已连通）");
        }

        // 优先级 4：常见本地代理端口自动探测。**这是探测候选，不是写死默认值**：
        //  只有真的能转发 HTTPS 才会被采用，探测不到就直连；玩家也可以在设置里手填任意端口。
        var detected = ScanCommonPorts();
        if (detected != null)
            return (true, detected.Value.Proxy, $"自动识别本地代理 {detected.Value.Proxy.Authority}（已连通）");

        return (false, null, "直连（未发现可用代理）");
    }

    /// <summary>
    /// 直接读注册表拿真正的「Windows 系统代理」：HKCU\...\Internet Settings 的 ProxyEnable + ProxyServer。
    /// ProxyServer 可能是 "127.0.0.1:7897"，也可能是 "http=127.0.0.1:7897;https=127.0.0.1:7897"
    /// 这种分协议写法，都要能解析；从不使用环境变量，避免被工具注入的内部端口顶掉。
    /// </summary>
    private static Uri ReadSystemProxyFromRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key == null) return null;
            var enable = key.GetValue("ProxyEnable");
            if (enable == null || Convert.ToInt32(enable) == 0) return null;
            var server = key.GetValue("ProxyServer") as string;
            if (string.IsNullOrWhiteSpace(server)) return null;

            var raw = server.Trim();
            // 形如 http=127.0.0.1:7897;https=127.0.0.1:7897;ftp=... → 优先取 https，其次 http
            if (raw.Contains('='))
            {
                string https = null, http = null, any = null;
                foreach (var part in raw.Split(';'))
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2) continue;
                    var scheme = kv[0].Trim().ToLowerInvariant();
                    var addr = kv[1].Trim();
                    if (scheme == "https") https = addr;
                    else if (scheme == "http") http = addr;
                    else if (any == null) any = addr;
                }
                raw = https ?? http ?? any;
                if (string.IsNullOrWhiteSpace(raw)) return null;
            }

            if (!raw.Contains("://")) raw = "http://" + raw;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
            return uri;
        }
        catch { return null; }
    }

    /// <summary>常见本地代理端口候选：只是「可以试着连一下」的清单，命中还必须通过 HTTPS 转发校验。</summary>
    private static readonly int[] CommonProxyPorts =
    {
        7890, 7891, 7897, 7899,   // Clash / Clash Verge / Mihomo
        10808, 10809, 10810,      // v2rayN / v2rayNG
        1080, 1081, 1087,         // Shadowsocks / SOCKS
        2080, 2081,               // 部分机场客户端
        8889, 8888,               // 其他
        8080, 8081, 3128, 8118,   // 公司/校园 HTTP 代理
    };

    private static (Uri Proxy, string Reason)? ScanCommonPorts()
    {
        // 并发探测 + 总预算 2 秒：15 个端口串行各等 1.2 秒最坏要 18 秒，启动会被明显拖慢；
        //  并发后最坏也只花约 2 秒，且全部不通时立刻回落直连，玩家无感。
        var found = new List<(Uri Proxy, string Reason)>();
        var done = new ManualResetEventSlim(false);
        int remaining = CommonProxyPorts.Length;
        foreach (var port in CommonProxyPorts)
        {
            var candidate = new Uri($"http://127.0.0.1:{port}");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var verdict = VerifyTunnel(candidate);
                    if (verdict.Ok) lock (found) found.Add((candidate, verdict.Reason));
                }
                catch { }
                finally
                {
                    if (Interlocked.Decrement(ref remaining) == 0) { try { done.Set(); } catch { } }
                }
            });
        }
        done.Wait(2200);
        lock (found)
        {
            if (found.Count == 0) return null;
            // 多个都通时按「常见度」取第一个，行为可预测
            var pick = found.OrderBy(f => Array.IndexOf(CommonProxyPorts, f.Proxy.Port)).First();
            return pick;
        }
    }

    /// <summary>
    /// 真正的可用性校验：向代理发 HTTP CONNECT，确认它能把 github.com:443 打通并返回 200。
    /// 只测 TCP 端口连通是不够的——端口开着但代理没在出网（进程刚启动/订阅失效/规则拦截）时，
    /// 连接会「假活」，请求全部超时，界面表现就是「开着代理却 0 速度」。
    /// </summary>
    private static (bool Ok, string Reason) VerifyTunnel(Uri proxy)
    {
        try
        {
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            var connect = socket.ConnectAsync(proxy.Host, proxy.Port);
            if (!connect.Wait(1200)) return (false, "端口连接超时");

            // 走 http 代理要握手 CONNECT；https 代理直接 TLS，这里只对 http 做隧道验证
            var req = $"CONNECT {ProbeTarget.Host}:443 HTTP/1.1\r\nHost: {ProbeTarget.Host}:443\r\nProxy-Connection: Keep-Alive\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(req);
            socket.SendTimeout = 2000;
            socket.Send(bytes);
            socket.ReceiveTimeout = 2500;
            var buf = new byte[256];
            var n = socket.Receive(buf);
            if (n <= 0) return (false, "代理无响应");
            var head = Encoding.ASCII.GetString(buf, 0, n);
            var firstLine = head.Split('\n')[0].Trim();
            // 期望 "HTTP/1.1 200 Connection established"
            if (firstLine.Contains(" 200")) return (true, "CONNECT 200");
            if (firstLine.Contains(" 407")) return (false, "代理需要账号密码（407）");
            if (firstLine.Contains(" 403")) return (false, "代理拒绝转发（403）");
            return (false, $"代理返回 {firstLine}");
        }
        catch (Exception ex)
        {
            return (false, ex.GetType().Name);
        }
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

    /// <summary>给设置页用：强制重新探测一次并返回一句话结果，方便玩家点「测试」时立刻看到通不通。</summary>
    public static string TestAndDescribe() => Resolve(forceRefresh: true).Description;
}
//End By leewheel
