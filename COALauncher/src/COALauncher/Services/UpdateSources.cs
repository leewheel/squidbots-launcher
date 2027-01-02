//By leewheel 20261227 启动器自更新多通道测速下载（移植自原版 Electron launcher-selfupdate.cjs 的成熟做法）：
//  1) 候选 = GitHub 官方直链 + 实测可用镜像前缀；无 SHA256 时禁用镜像，只走官方；
//  2) 并发探测（先到先收）按吞吐优先排序，镜像先取最低 TCP 延迟 IP；
//  3) 只在「同一个最快源」上开 2 段 Range 并发（多源分片会被最慢的源拖垮，旧版实弹慢 20 倍）；
//  4) 传输中变慢自动重测最快 IP 切主线路并断点续传，全程由调用方做体积 + 文件头 + SHA256 强校验，镜像只做传输加速。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

internal static class UpdateSources
{
    private const string UserAgent = "CoA-Launcher-SelfUpdate";
    //By leewheel 20261228 线路按「最低 TCP 连接延迟 + 实测吞吐」动态择优：
    //  ICMP ping 低不等于 HTTPS 吞吐高（本仓实测 github.com 首字节极快但随后被限速），
    //  因此对每个镜像域名解析出的 IP 逐个测 TCP 443 握手耗时，锁最快 IP 直连；
    //  ConnectCallback 保留原域名 Host/SNI，避免 CDN 节点因 SNI 不匹配返回 403/404。
    //  下载中每 2.5~3 秒用瞬时速率判「线路变慢」，主动重测最快 IP 切主线路并断点续传。
    public enum FileKind { Exe, Zip }

    private const int ReadWatchdogMs = 5000;         // 单次读 5 秒无数据即判半开连接，断线续传/切源
    private const int HeaderTimeoutMs = 10000;       //By leewheel 20261231 HTTP 响应头 10 秒拿不到判死源：
                                                     //  代理黑洞/半开网关时 SendAsync（等响应头）会一路挂到
                                                     //  HttpClient 5 分钟全局超时，表现就是「测速完卡在下载不动」，
                                                     //  多个源排队能卡几十分钟。头超时立刻按废源切下一通道。
    private const long SlowBytesPerSec = 64 * 1024;  // 连续约 2.5 秒低于 64KB/s 判「线路变慢」
    private const int MaxRouteSwitch = 3;            // 单次下载最多主动切线 3 次，防抖动死循环
    private static readonly TimeSpan IpCacheTtl = TimeSpan.FromSeconds(60);
    private static readonly ConcurrentDictionary<string, (IPAddress Ip, DateTime At)> FastIpCache = new(StringComparer.OrdinalIgnoreCase);

    // 专用于「线路没断但明显变慢」，外层收到后重测最快 IP 且**不清 .part/.seg**，换线断点续传
    internal sealed class SlowLinkException : IOException
    {
        public SlowLinkException(string message) : base(message) { }
    }

    private sealed class SpeedWindow
    {
        private readonly List<(DateTime At, long Bytes)> _samples = new();
        private readonly object _gate = new();

        public void Add(long totalBytes)
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (_samples.Count > 0 && totalBytes <= _samples[^1].Bytes) return;
                _samples.Add((now, totalBytes));
                while (_samples.Count > 1 && (now - _samples[0].At).TotalSeconds > 3.0) _samples.RemoveAt(0);
            }
        }

        // 瞬时速率（字节/秒），样本不足时用累计平均兜底，避免刚开局显示 0.0 MB/s
        public double BytesPerSec(long totalBytes, DateTime started)
        {
            lock (_gate)
            {
                if (_samples.Count >= 2)
                {
                    var secs = (_samples[^1].At - _samples[0].At).TotalSeconds;
                    if (secs >= 0.1) return Math.Max(0, (_samples[^1].Bytes - _samples[0].Bytes) / secs);
                }
            }
            var elapsed = (DateTime.UtcNow - started).TotalSeconds;
            return elapsed > 0.02 ? totalBytes / elapsed : 0;
        }

        // 窗口覆盖 ≥2.5 秒且瞬时速率低于阈值时判慢；按时间判而不是按样本数，极慢链路也能及时触发
        public bool IsSlow(out double speed)
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                while (_samples.Count > 1 && (now - _samples[0].At).TotalSeconds > 3.0) _samples.RemoveAt(0);
                if (_samples.Count < 2) { speed = 0; return false; }
                var first = _samples[0];
                var last = _samples[^1];
                var secs = (last.At - first.At).TotalSeconds;
                speed = secs >= 0.1 ? Math.Max(0, (last.Bytes - first.Bytes) / secs) : 0;
                return (now - first.At).TotalSeconds >= 2.5 && speed < SlowBytesPerSec;
            }
        }

        public void Reset() { lock (_gate) _samples.Clear(); }
    }
    //End By leewheel
    // 2026-12-27 4MB 实测：1段 2.85 MB/s、2段 2.55 MB/s、4段 0.28 MB/s、8段 0.29 MB/s、16段 1.11 MB/s
    // 高并发反而被「某一段偶发卡 14 秒」的木桶效应拖死，故取 2 段 + 4 秒慢连接看门狗断线续传。
    private const int DownloadSegments = 2;
    private const int MaxSegments = 12;
    private const int StallWindowMs = 4000;
    private const long StallWindowBytes = 64 * 1024; // 4 秒至少 64KB（≥16KB/s），否则判慢连接重连

    // 实测可用镜像前缀（2026-12-27 对 69MB 真实资产 Range 压测）；顺序仅作兜底，实际以并发测速结果为准
    public static readonly string[] Mirrors =
    {
        "https://cdn.gh-proxy.com/",  // 实测持续下载最快（69MB 14.6s / 8.6MB/s）
        "https://gh-proxy.com/",
        "https://gh-proxy.org/",
        "https://ghfile.geekertao.top/",
        "https://ghproxy.net/",
        "https://ghfast.top/",
        "https://ghproxy.cc/",
        "https://gh.llkk.cc/",
        "https://github.moeyy.xyz/",
        "https://hub.gitmirror.com/",
    };

    //By leewheel 20270102 HuggingFace 更新包仓库（hf-mirror.com 国内镜像优先，huggingface.co 兜底）：
    //  与 GitHub Release 资产同名，走同一份 SHA256 强校验，仅作为传输加速通道，不改变版本判定。
    public static readonly string[] HfResolvePrefixes =
    {
        "https://hf-mirror.com/leewheel/COA-UPDATE/resolve/main/",
        "https://huggingface.co/leewheel/COA-UPDATE/resolve/main/",
    };

    private static readonly HashSet<string> AllowedMirrorHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "gh-proxy.com", "cdn.gh-proxy.com", "gh-proxy.org", "ghfile.geekertao.top",
        "ghproxy.net", "ghfast.top", "ghproxy.cc", "gh.llkk.cc",
        "github.moeyy.xyz", "hub.gitmirror.com",
        "hf-mirror.com", "huggingface.co",
    };

    public static bool IsOfficial(string url) =>
        url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
        || url.Contains(".githubusercontent.com/", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedMirror(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps)
        && AllowedMirrorHosts.Contains(u.Host);

    //By leewheel 20261228/30 pinnedIp 非空时锁该 IP 建 TCP 连接（SNI/Host 仍为原域名）；
    //  走系统代理时由 NetworkProxy 自动忽略 pinnedIp，避免锁 IP 绕过玩家梯子
    private static HttpClient NewClient(IPAddress pinnedIp = null)
    {
        var client = new HttpClient(NetworkProxy.CreateHandler(pinnedIp)) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    /// <summary>测某域名 TCP 443 握手最快的 IP（等价 ping，无需管理员权限）；2.5 秒先到先收。</summary>
    private static async Task<IPAddress> ResolveFastestIpAsync(string host, bool forceRefresh, CancellationToken token)
    {
        // 走系统代理时域名由代理解析，本机测 TCP 443 延迟无意义且会误锁直连 IP
        if (NetworkProxy.IsActive) return null;
        if (string.IsNullOrWhiteSpace(host)) return null;
        if (!forceRefresh && FastIpCache.TryGetValue(host, out var cached) && DateTime.UtcNow - cached.At < IpCacheTtl)
            return cached.Ip;
        IPAddress[] ips;
        try { ips = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false); }
        catch { return null; }
        if (ips.Length == 0) return null;
        if (ips.Length == 1) { FastIpCache[host] = (ips[0], DateTime.UtcNow); return ips[0]; }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var tasks = ips.Select(async ip =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(new IPEndPoint(ip, 443), cts.Token).ConfigureAwait(false);
                return (Ip: ip, Rtt: sw.ElapsedMilliseconds);
            }
            catch { return (Ip: ip, Rtt: long.MaxValue); }
        }).ToArray();
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(2500, cts.Token)).ConfigureAwait(false);
        cts.Cancel();
        var best = tasks.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result)
            .Where(r => r.Rtt < long.MaxValue).OrderBy(r => r.Rtt).Select(r => r.Ip).FirstOrDefault() ?? ips[0];
        FastIpCache[host] = (best, DateTime.UtcNow);
        return best;
    }

    private static IPAddress PinnedIpFor(string url)
    {
        // 只给白名单镜像锁 IP；官方 github.com 走正常 DNS，避免影响 302 到 Azure Blob 的重定向
        // 走系统代理时不锁 IP，否则会绕过代理
        if (NetworkProxy.IsActive) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        return IsAllowedMirror(url) ? FastIpCache.TryGetValue(u.Host, out var hit) ? hit.Ip : null : null;
    }
    //End By leewheel

    /// <summary>生成候选下载地址：官方直链优先，随后 HuggingFace 国内镜像 + 各 GitHub 反代镜像（并发测速择优）。</summary>
    public static List<string> BuildCandidates(string officialUrl, string sha256, int probeLimit = 12)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(officialUrl)) list.Add(officialUrl);
        if (sha256?.Length == 64)
        {
            //By leewheel 20270102 HF 同名资产前置：hf-mirror.com 国内稳定，优先于 gh-proxy 系参与测速
            string fileName = null;
            if (Uri.TryCreate(officialUrl, UriKind.Absolute, out var officialUri))
                fileName = Path.GetFileName(officialUri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                foreach (var prefix in HfResolvePrefixes)
                {
                    var hfUrl = prefix + Uri.EscapeDataString(fileName);
                    if (!list.Contains(hfUrl, StringComparer.OrdinalIgnoreCase)) list.Add(hfUrl);
                }
            }
            foreach (var m in Mirrors)
            {
                // 镜像（反代）要求完整目标 URL：https://gh-proxy.com/https://github.com/<repo>/...
                var url = m + officialUrl;
                if (!list.Contains(url, StringComparer.OrdinalIgnoreCase)) list.Add(url);
            }
        }
        return list.Count <= probeLimit ? list : list.Take(probeLimit).ToList();
    }

    private sealed class Probe
    {
        public string Url;
        public IPAddress PinnedIp;
        public bool Ok;
        public long FirstByteMs;
        public double KBps;
        public string Error;
    }

    internal sealed class RankResult
    {
        public List<string> Ordered = new();
        public List<string> Fast = new(); // 实测吞吐 ≥200KB/s 的源，够 2 个才启用多站点分块
        public string FastestRoute = "";  // 供界面显示当前最快线路（域名 + 锁定 IP）
    }

    /// <summary>
    /// 并发探测候选源并按吞吐优先排序（先到先收：首个成功后最多再等 grace 毫秒，不等最慢的耗满）。
    /// 镜像先取 TCP 443 握手最快的 IP 再探测；探测头 256KB 并校验 MZ（exe）/ PK（zip），避免错误页混入。
    /// </summary>
    public static async Task<RankResult> RankAsync(IEnumerable<string> urls, CancellationToken token, Action<string> log = null,
        FileKind kind = FileKind.Exe, bool forceRefreshIp = false)
    {
        var head = urls.Take(12).ToArray();
        var tail = urls.Skip(12).ToArray();
        if (head.Length == 0) return new RankResult { Ordered = tail.ToList() };

        var probes = new Probe[head.Length];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var graceTimer = new Timer(_ => done.TrySetResult(), null, Timeout.Infinite, Timeout.Infinite);
        //By leewheel 20261228 硬窗口放宽到 9 秒：TCP RTT 选 IP（≤2.5s）+ 256KB 探测（≤6s）叠加，避免收摊过早
        var hardTimer = new Timer(_ => done.TrySetResult(), null, 9000, Timeout.Infinite);
        int cursor = 0, finished = 0;
        var graceArmed = 0;

        async Task Worker()
        {
            while (!cts.IsCancellationRequested)
            {
                int idx = Interlocked.Increment(ref cursor) - 1;
                if (idx >= head.Length) return;
                var url = head[idx];
                //By leewheel 20261228 镜像按最低 TCP 延迟锁 IP；官方直连保留默认 DNS 解析
                IPAddress pinned = null;
                if (IsAllowedMirror(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    pinned = await ResolveFastestIpAsync(uri.Host, forceRefreshIp, cts.Token).ConfigureAwait(false);
                var row = await ProbeAsync(url, pinned, cts.Token, kind).ConfigureAwait(false);
                row.PinnedIp = pinned;
                probes[idx] = row;
                if (row.Ok && Interlocked.Exchange(ref graceArmed, 1) == 0)
                    graceTimer.Change(2000, Timeout.Infinite); // 首个成功后最多再等 2s
                if (Interlocked.Increment(ref finished) >= head.Length) break;
            }
        }

        // 并发探 3 个即可：8 路同时打到镜像会触发瞬时限流，导致「探测全挂但单源下载飞快」
        var workers = Enumerable.Range(0, Math.Min(3, head.Length)).Select(_ => Worker()).ToArray();
        var completed = await Task.WhenAny(done.Task, Task.WhenAll(workers)).ConfigureAwait(false);
        await completed.ConfigureAwait(false);
        cts.Cancel();
        graceTimer.Dispose();
        hardTimer.Dispose();
        try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { }

        log?.Invoke($"网络代理：{NetworkProxy.Describe()}");
        var known = probes.Where(p => p != null).ToList();
        // 吞吐优先、首字节为辅：github.com 302 首字节极快但随后被限速，按首字节排会踩大坑
        var ok = known.Where(p => p.Ok).OrderByDescending(p => p.KBps).ThenBy(p => p.FirstByteMs).ToList();
        var good = ok.Where(p => p.KBps >= 30).Select(p => p.Url).ToList();
        var slow = ok.Where(p => p.KBps < 30).Select(p => p.Url);
        // 探测失败/未及探测的按配置顺序排（实测 cdn.gh-proxy.com 最稳），官方 github.com 被掐时排到镜像之后
        static IEnumerable<string> ByConfigOrder(IEnumerable<string> urls) =>
            urls.OrderBy(u => u.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        var dead = ByConfigOrder(head.Where((_, i) => probes[i] != null && !probes[i].Ok));
        var missed = ByConfigOrder(head.Where((_, i) => probes[i] == null));
        var ordered = good.Concat(slow).Concat(dead).Concat(missed).Concat(tail).ToList();
        var fast = ok.Where(p => p.KBps >= 200).Select(p => p.Url).ToList();
        var route = "";
        if (known.Count > 0)
        {
            var fastest = ok.FirstOrDefault();
            var host = fastest != null ? new Uri(fastest.Url).Host : "无";
            route = fastest != null ? $"{host}（{fastest.PinnedIp?.ToString() ?? "默认解析"}）" : "";
            log?.Invoke($"镜像测速完成：探测 {known.Count} 个源，可用 {ok.Count} 个，最快 {route}（{fastest?.KBps:F0} KB/s，首字节 {fastest?.FirstByteMs ?? 0}ms）");
        }
        return new RankResult { Ordered = ordered, Fast = fast, FastestRoute = route };
    }

    private static async Task<Probe> ProbeAsync(string url, IPAddress pinnedIp, CancellationToken token, FileKind kind)
    {
        var sw = Stopwatch.StartNew();
        long firstByteMs = -1, got = 0;
        int head0 = -1, head1 = -1;
        try
        {
            using var client = NewClient(pinnedIp);
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            readCts.CancelAfter(6000);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 262143);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, readCts.Token).ConfigureAwait(false);
            if ((int)res.StatusCode >= 300) return new Probe { Url = url, Error = "HTTP " + (int)res.StatusCode };
            await using var stream = await res.Content.ReadAsStreamAsync(readCts.Token).ConfigureAwait(false);
            var buf = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buf, readCts.Token).ConfigureAwait(false)) > 0)
            {
                if (firstByteMs < 0) firstByteMs = sw.ElapsedMilliseconds;
                if (head0 < 0) head0 = buf[0];
                else if (head1 < 0) head1 = buf[0];
                got += read;
                if (got >= 262144 || sw.ElapsedMilliseconds >= 6000) break;
            }
            var magicOk = kind == FileKind.Zip ? (head0 == 'P' && head1 == 'K') : (head0 == 'M' && head1 == 'Z');
            if (got < 2 || !magicOk) return new Probe { Url = url, Error = kind == FileKind.Zip ? "非 zip 内容" : "非 exe 内容" };
            return new Probe { Url = url, Ok = true, FirstByteMs = firstByteMs, KBps = got / 1024.0 / Math.Max(0.05, sw.Elapsed.TotalSeconds) };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new Probe { Url = url, Error = "探测超时" };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Probe { Url = url, Error = ex.GetType().Name };
        }
    }

    /// <summary>
    /// 按「最低 TCP 延迟 + 实测吞吐」选主线路，最快源上开 2 段 Range 并发；
    /// 传输中若连续约 2.5 秒瞬时速率低于阈值，主动重测最快 IP 切主线路并断点续传，失败才切下一源。
    /// 调用方负责最终的体积 / 文件头 / SHA256 校验。
    /// </summary>
    public static async Task<string> DownloadFastestAsync(
        string officialUrl, string sha256, string partPath, long expectedSize,
        Action<long, long, double> onProgress, CancellationToken token, Action<string> log = null,
        FileKind kind = FileKind.Exe, Action<string> onRoute = null)
    {
        var candidates = BuildCandidates(officialUrl, sha256);
        var ranked = await RankAsync(candidates, token, log, kind).ConfigureAwait(false);
        var ordered = ranked.Ordered;
        var failures = new List<string>();
        var switches = 0;
        onRoute?.Invoke(ranked.FastestRoute);

        // 「多站点动态抢块」仅在至少 2 个站点实测 ≥200KB/s 时启用：
        // 否则把慢源混进来反而拖累（实测单源 cdn.gh-proxy.com 8.6MB/s，混入 0.1MB/s 源后被拖到 0.46MB/s）。
        // 快源自动多领块、慢源少领，超时块退回队列重派，避免固定平分的木桶效应。
        if (expectedSize >= 8 * 1024 * 1024 && ranked.Fast.Count >= 2)
        {
            var workers = ranked.Fast.Take(3).ToArray();
            var hosts = string.Join(" + ", workers.Select(u => new Uri(u).Host));
            try
            {
                log?.Invoke($"多站点动态分块下载：{hosts}");
                onRoute?.Invoke($"多站点并行：{hosts}");
                await DownloadMultiSourceBlocksAsync(workers, partPath, expectedSize, onProgress, token).ConfigureAwait(false);
                log?.Invoke($"多站点分块下载完成：{hosts}");
                return workers[0];
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failures.Add($"多站点分块: {ex.Message}");
                log?.Invoke($"多站点分块失败（{ex.Message}），退回单源模式");
                CleanupBlocks(partPath, (int)((expectedSize + BlockSize - 1) / BlockSize));
            }
        }

        //By leewheel 20261228 慢速主动切线：不删 .part/.seg，换源后按同一区间 Range 续传，
        //  只在尚未判慢的线路里重测最快 IP，避免来回抖动死循环。
        var idx = 0;
        while (idx < ordered.Count)
        {
            token.ThrowIfCancellationRequested();
            var url = ordered[idx];
            var host = new Uri(url).Host;
            var pinned = PinnedIpFor(url);
            var route = $"{host}{(pinned != null ? $"（{pinned}）" : "")}";
            try
            {
                onRoute?.Invoke(route);
                if (expectedSize >= 8 * 1024 * 1024)
                    await DownloadSegmentedAsync(url, pinned, partPath, expectedSize, onProgress, token).ConfigureAwait(false);
                else
                    await DownloadSingleAsync(url, pinned, partPath, expectedSize, onProgress, token).ConfigureAwait(false);
                log?.Invoke($"下载完成，来源：{route}");
                return url;
            }
            catch (SlowLinkException ex)
            {
                failures.Add($"{route}: {ex.Message}");
                switches++;
                if (switches >= MaxRouteSwitch)
                {
                    log?.Invoke($"主动切线已达 {MaxRouteSwitch} 次，按剩余顺序继续");
                    idx++;
                    continue;
                }
                onRoute?.Invoke("线路变慢，正在重测最快线路…");
                log?.Invoke($"线路 {route} 变慢（{ex.Message}），重测最快 IP 后断点续传");
                var remaining = ordered.Where((_, i) => i != idx).ToArray();
                if (remaining.Length == 0) break;
                var reRank = await RankAsync(remaining, token, log, kind, forceRefreshIp: true).ConfigureAwait(false);
                ordered = reRank.Ordered;
                idx = 0;
                onRoute?.Invoke(reRank.FastestRoute);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failures.Add($"{route}: {ex.Message}");
                log?.Invoke($"来源 {route} 失败（{ex.Message}），切换下一个通道");
                idx++;
            }
        }
        var detail = failures.Count > 4 ? string.Join("；", failures.Take(4)) + $" 等 {failures.Count} 个源" : string.Join("；", failures);
        CleanupSegments(partPath, MaxSegments);
        throw new InvalidOperationException($"所有下载通道均失败：{detail}");
    }
    //End By leewheel

    private const int BlockSize = 1024 * 1024;        // 1MB/块：块够细才能让快源多领、慢源少领

    private static string BlockDir(string partPath) => partPath + ".blocks";
    private static string BlockPath(string partPath, int idx) => Path.Combine(BlockDir(partPath), idx.ToString("D4"));

    private static void CleanupBlocks(string partPath, int count)
    {
        try { if (Directory.Exists(BlockDir(partPath))) Directory.Delete(BlockDir(partPath), true); } catch { }
    }

    /// <summary>
    /// 多站点动态抢块：把文件切成 1MB 块放共享队列，每个站点一个 worker 循环领块下载，
    /// 快源自然多领、慢源少领，超时块退回队列由快源接手；全部完成后按序拼接，最终由调用方做 SHA256 校验。
    /// </summary>
    private static async Task DownloadMultiSourceBlocksAsync(string[] urls, string partPath, long size,
        Action<long, long, double> onProgress, CancellationToken token)
    {
        var dir = BlockDir(partPath);
        Directory.CreateDirectory(dir);
        int count = (int)((size + BlockSize - 1) / BlockSize);
        var queue = new ConcurrentQueue<int>(Enumerable.Range(0, count));
        long done = 0, totalFail = 0;
        var sw = Stopwatch.StartNew();
        var lockObj = new object();

        async Task Worker(string url)
        {
            //By leewheel 20261228 每个站点锁各自最优 IP，并给单次读加 5 秒看门狗，防半开连接卡死
            using var client = NewClient(PinnedIpFor(url));
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Interlocked.Read(ref totalFail) >= count * 3)
                    throw new IOException("所有站点多次重试仍无法完成下载");
                if (!queue.TryDequeue(out var idx)) return;

                var from = (long)idx * BlockSize;
                var to = Math.Min(size - 1, from + BlockSize - 1);
                var blk = BlockPath(partPath, idx);
                bool ok = false;
                for (int attempt = 0; attempt < 2 && !ok; attempt++)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.Range = new RangeHeaderValue(from, to);
                        //By leewheel 20261231 响应头 10 秒超时（见 HeaderTimeoutMs 注释），防代理黑洞挂满 5 分钟
                        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        headerCts.CancelAfter(HeaderTimeoutMs);
                        using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                        if (res.StatusCode != System.Net.HttpStatusCode.PartialContent)
                            throw new IOException($"HTTP {(int)res.StatusCode}");
                        await using var src = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                        await using var dst = new FileStream(blk, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                        var buf = new byte[65536];
                        int read;
                        long got = 0;
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        readCts.CancelAfter(ReadWatchdogMs);
                        while (true)
                        {
                            try { read = await src.ReadAsync(buf, readCts.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            {
                                throw new IOException("块连接卡住，退回队列重派");
                            }
                            if (read <= 0) break;
                            readCts.CancelAfter(ReadWatchdogMs);
                            await dst.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                            got += read;
                        }
                        await dst.FlushAsync(token).ConfigureAwait(false);
                        dst.Close();
                        if (got != to - from + 1) throw new IOException($"块 {idx} 长度不符");
                        ok = true;
                        Interlocked.Exchange(ref totalFail, 0);
                        lock (lockObj)
                        {
                            done += got; // 只统计成功块，重试半截不计入进度
                            onProgress?.Invoke(done, size, done / 1048576.0 / Math.Max(0.1, sw.Elapsed.TotalSeconds));
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        //By leewheel 20261231 头超时转普通失败退回队列重派，不当外部取消把全部 worker 打断
                        throw new IOException("块连接响应头超时");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { try { if (File.Exists(blk)) File.Delete(blk); } catch { } }
                }
                if (!ok)
                {
                    Interlocked.Increment(ref totalFail);
                    queue.Enqueue(idx); // 退回共享队列，交给更快的站点
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }

        await Task.WhenAll(urls.Select(Worker)).ConfigureAwait(false);
        await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true))
        {
            for (int i = 0; i < count; i++)
            {
                var blk = BlockPath(partPath, i);
                if (!File.Exists(blk)) throw new IOException($"缺少块 {i}");
                await using var src = File.OpenRead(blk);
                await src.CopyToAsync(target, 262144, token).ConfigureAwait(false);
            }
        }
        CleanupBlocks(partPath, count);
    }

    private static void CleanupSegments(string partPath, int count)
    {
        for (int i = 0; i < count; i++)
            try { if (File.Exists(partPath + ".seg" + i)) File.Delete(partPath + ".seg" + i); } catch { }
    }

    //By leewheel 20261228 分段下载：锁最低延迟 IP + 单次读 5 秒看门狗 + 3 秒滑动窗口瞬时速率；
    //  半开连接必断线续传，持续偏慢抛 SlowLinkException 交由外层重测最快线路且保留 .seg 断点。
    private static async Task DownloadSegmentedAsync(string url, IPAddress pinnedIp, string partPath, long size,
        Action<long, long, double> onProgress, CancellationToken token)
    {
        const int segments = DownloadSegments;
        var chunk = size / segments;
        var ranges = new (long from, long to)[segments];
        for (int i = 0; i < segments; i++)
        {
            long from = i * chunk;
            long to = i == segments - 1 ? size - 1 : (i + 1) * chunk - 1;
            ranges[i] = (from, to);
        }
        var done = new long[segments];
        var started = DateTime.UtcNow;
        var window = new SpeedWindow();
        var progressLock = new object();

        async Task Segment(int i)
        {
            var segPath = partPath + ".seg" + i;
            var (from, to) = ranges[i];
            // 慢连接最多续传 2 次（累计约 8~10 秒），仍慢就立即切下一个通道，不在废源上死磕
            for (int attempt = 0; attempt < 3; attempt++)
            {
                token.ThrowIfCancellationRequested();
                long existing = File.Exists(segPath) ? new FileInfo(segPath).Length : 0;
                long start = from + existing;
                if (start > to) return; // 该段已下完
                try
                {
                    using var client = NewClient(pinnedIp);
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(start, to);
                    //By leewheel 20261231 响应头 10 秒超时（见 HeaderTimeoutMs 注释），防代理黑洞挂满 5 分钟
                    using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    headerCts.CancelAfter(HeaderTimeoutMs);
                    using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
                    if (res.StatusCode != System.Net.HttpStatusCode.PartialContent)
                        throw new InvalidOperationException($"源不支持分段下载（HTTP {(int)res.StatusCode}）");
                    await using var source = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    await using var target = new FileStream(segPath, existing > 0 ? FileMode.Append : FileMode.Create,
                        FileAccess.Write, FileShare.None, 65536, true);
                    var buf = new byte[65536];
                    int read;
                    // 慢连接看门狗：4 秒窗口不足 64KB 就断线续传；单次 Read 超过 5 秒无数据也强制断开
                    var winStart = DateTime.UtcNow;
                    long winBytes = 0;
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readCts.CancelAfter(ReadWatchdogMs);
                    while (true)
                    {
                        try { read = await source.ReadAsync(buf, readCts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            //By leewheel 20261228 半开连接 5 秒无响应直接交外层重测最快 IP，
                            //  不在废源上重试三轮耗掉十几秒；.seg 断点完整保留
                            throw new SlowLinkException("连接 5 秒无响应，重测最快线路");
                        }
                        if (read <= 0) break;
                        readCts.CancelAfter(ReadWatchdogMs);
                        await target.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                        lock (progressLock) done[i] += read;
                        winBytes += read;
                        if ((DateTime.UtcNow - winStart).TotalMilliseconds >= StallWindowMs)
                        {
                            if (winBytes < StallWindowBytes) throw new IOException("连接过慢，断线续传");
                            winStart = DateTime.UtcNow;
                            winBytes = 0;
                        }
                        long totalDone;
                        lock (progressLock) totalDone = done.Sum();
                        window.Add(totalDone);
                        onProgress?.Invoke(totalDone, size, window.BytesPerSec(totalDone, started) / 1048576.0);
                        if (window.IsSlow(out var slowSpeed))
                            throw new SlowLinkException($"瞬时速率 {slowSpeed / 1024.0:0} KB/s 持续偏慢");
                    }
                    await target.FlushAsync(token).ConfigureAwait(false);
                    target.Close();
                    if (new FileInfo(segPath).Length != to - from + 1)
                        throw new IOException($"分段 {i + 1} 长度不符");
                    return;
                }
                catch (SlowLinkException) { throw; } // 慢速要直达外层重测切主线路，不能被续传重试吞掉
                //By leewheel 20261231 头超时（token 没取消、是我们自己的 headerCts 到点）转成普通失败：
                //  交给重试/切源逻辑，绝不能当外部取消把整个更新打断
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new IOException($"连接 {HeaderTimeoutMs / 1000} 秒无响应（头超时），判废源");
                }
                catch (OperationCanceledException) { throw; }
                catch when (attempt < 2)
                {
                    await Task.Delay(400, token).ConfigureAwait(false);
                }
            }
            throw new IOException($"分段 {i + 1} 连续三次过慢/失败，切换通道");
        }

        await Task.WhenAll(Enumerable.Range(0, segments).Select(Segment)).ConfigureAwait(false);
        await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true))
        {
            for (int i = 0; i < segments; i++)
            {
                var segPath = partPath + ".seg" + i;
                await using var src = File.OpenRead(segPath);
                await src.CopyToAsync(target, 262144, token).ConfigureAwait(false);
            }
        }
        CleanupSegments(partPath, segments);
    }
    //End By leewheel

    //By leewheel 20261228 小文件单连接同样加 5 秒读看门狗与瞬时速率判慢，避免 0.0 MB/s 长时间卡住
    private static async Task DownloadSingleAsync(string url, IPAddress pinnedIp, string partPath, long expectedSize,
        Action<long, long, double> onProgress, CancellationToken token)
    {
        using var client = NewClient(pinnedIp);
        //By leewheel 20261231 响应头 10 秒超时（见 HeaderTimeoutMs 注释），防代理黑洞挂满 5 分钟
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        headerCts.CancelAfter(HeaderTimeoutMs);
        using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        await using var source = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        var buf = new byte[65536];
        int read;
        long done = 0;
        var started = DateTime.UtcNow;
        var window = new SpeedWindow();
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        readCts.CancelAfter(ReadWatchdogMs);
        while (true)
        {
            try { read = await source.ReadAsync(buf, readCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new SlowLinkException("连接 5 秒无响应，重测最快线路");
            }
            if (read <= 0) break;
            readCts.CancelAfter(ReadWatchdogMs);
            await target.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
            done += read;
            window.Add(done);
            onProgress?.Invoke(done, expectedSize, window.BytesPerSec(done, started) / 1048576.0);
            if (window.IsSlow(out var slowSpeed))
                throw new SlowLinkException($"瞬时速率 {slowSpeed / 1048576.0:0.0} MB/s 持续偏慢");
        }
    }
    //End By leewheel
}
