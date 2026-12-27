//By leewheel 20261227 启动器自更新多通道测速下载（移植自原版 Electron launcher-selfupdate.cjs 的成熟做法）：
//  1) 候选 = GitHub 官方直链 + 实测可用镜像前缀；无 SHA256 时禁用镜像，只走官方；
//  2) 并发探测（上限 8、先到先收）按首字节延迟排序，选最快的那个源；
//  3) 只在「同一个最快源」上开 4 段 Range 并发（多源分片会被最慢的源拖垮，旧版实弹慢 20 倍）；
//  4) 失败自动切下一个源，全程由调用方做体积 + PE 头 + SHA256 强校验，镜像只做传输加速。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

internal static class UpdateSources
{
    private const string UserAgent = "CoA-Launcher-SelfUpdate";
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

    private static readonly HashSet<string> AllowedMirrorHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "gh-proxy.com", "cdn.gh-proxy.com", "gh-proxy.org", "ghfile.geekertao.top",
        "ghproxy.net", "ghfast.top", "ghproxy.cc", "gh.llkk.cc",
        "github.moeyy.xyz", "hub.gitmirror.com",
    };

    public static bool IsOfficial(string url) =>
        url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
        || url.Contains(".githubusercontent.com/", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedMirror(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps)
        && AllowedMirrorHosts.Contains(u.Host);

    private static HttpClient NewClient()
    {
        var client = new HttpClient(new HttpClientHandler { UseProxy = false, Proxy = null, AutomaticDecompression = System.Net.DecompressionMethods.All })
        { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    /// <summary>生成候选下载地址：官方直链优先，随后前 4 个镜像 + 其余镜像（探测名额只取前 9 个）。</summary>
    public static List<string> BuildCandidates(string officialUrl, string sha256, int probeLimit = 12)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(officialUrl)) list.Add(officialUrl);
        if (sha256?.Length == 64)
        {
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
        public bool Ok;
        public long FirstByteMs;
        public double KBps;
        public string Error;
    }

    internal sealed class RankResult
    {
        public List<string> Ordered = new();
        public List<string> Fast = new(); // 实测吞吐 ≥200KB/s 的源，够 2 个才启用多站点分块
    }

    /// <summary>
    /// 并发探测候选源并按吞吐优先排序（先到先收：首个成功后最多再等 grace 毫秒，不等最慢的耗满）。
    /// 探测头 256KB 并校验 MZ，避免把返回错误页的镜像当成可用源。
    /// </summary>
    public static async Task<RankResult> RankAsync(IEnumerable<string> urls, CancellationToken token, Action<string> log = null)
    {
        var head = urls.Take(12).ToArray();
        var tail = urls.Skip(12).ToArray();
        if (head.Length == 0) return new RankResult { Ordered = tail.ToList() };

        var probes = new Probe[head.Length];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var graceTimer = new Timer(_ => done.TrySetResult(), null, Timeout.Infinite, Timeout.Infinite);
        var hardTimer = new Timer(_ => done.TrySetResult(), null, 6000, Timeout.Infinite);
        int cursor = 0, finished = 0;
        var graceArmed = 0;

        async Task Worker()
        {
            while (!cts.IsCancellationRequested)
            {
                int idx = Interlocked.Increment(ref cursor) - 1;
                if (idx >= head.Length) return;
                var row = await ProbeAsync(head[idx], cts.Token).ConfigureAwait(false);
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
        if (known.Count > 0)
        {
            var fastest = ok.FirstOrDefault();
            var host = fastest != null ? new Uri(fastest.Url).Host : "无";
            log?.Invoke($"镜像测速完成：探测 {known.Count} 个源，可用 {ok.Count} 个，最快 {host}（{fastest?.KBps:F0} KB/s，首字节 {fastest?.FirstByteMs ?? 0}ms）");
        }
        return new RankResult { Ordered = ordered, Fast = fast };
    }

    private static async Task<Probe> ProbeAsync(string url, CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        long firstByteMs = -1, got = 0;
        int head0 = -1, head1 = -1;
        try
        {
            using var client = NewClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 262143);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)res.StatusCode >= 300) return new Probe { Url = url, Error = "HTTP " + (int)res.StatusCode };
            await using var stream = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buf = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
            {
                if (firstByteMs < 0) firstByteMs = sw.ElapsedMilliseconds;
                if (head0 < 0) head0 = buf[0];
                else if (head1 < 0) head1 = buf[0];
                got += read;
                if (got >= 262144 || sw.ElapsedMilliseconds >= 6000) break;
            }
            if (got < 2 || head0 != 'M' || head1 != 'Z') return new Probe { Url = url, Error = "非 exe 内容" };
            return new Probe { Url = url, Ok = true, FirstByteMs = firstByteMs, KBps = got / 1024.0 / Math.Max(0.05, sw.Elapsed.TotalSeconds) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Probe { Url = url, Error = ex.GetType().Name };
        }
    }

    /// <summary>
    /// 按测速顺序逐源尝试下载到 partPath；最快源上开 4 段 Range 并发，失败自动切下一源。
    /// 调用方负责最终的体积 / PE / SHA256 校验。
    /// </summary>
    public static async Task<string> DownloadFastestAsync(
        string officialUrl, string sha256, string partPath, long expectedSize,
        Action<long, long, double> onProgress, CancellationToken token, Action<string> log = null)
    {
        var candidates = BuildCandidates(officialUrl, sha256);
        var ranked = await RankAsync(candidates, token, log).ConfigureAwait(false);
        var ordered = ranked.Ordered;
        var failures = new List<string>();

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

        foreach (var url in ordered)
        {
            token.ThrowIfCancellationRequested();
            var host = new Uri(url).Host;
            try
            {
                if (expectedSize >= 8 * 1024 * 1024)
                    await DownloadSegmentedAsync(url, partPath, expectedSize, onProgress, token).ConfigureAwait(false);
                else
                    await DownloadSingleAsync(url, partPath, expectedSize, onProgress, token).ConfigureAwait(false);
                log?.Invoke($"下载完成，来源：{host}");
                return url;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failures.Add($"{host}: {ex.Message}");
                log?.Invoke($"来源 {host} 失败（{ex.Message}），切换下一个通道");
                CleanupSegments(partPath, MaxSegments);
            }
        }
        var detail = failures.Count > 4 ? string.Join("；", failures.Take(4)) + $" 等 {failures.Count} 个源" : string.Join("；", failures);
        throw new InvalidOperationException($"所有下载通道均失败：{detail}");
    }

    private const int BlockSize = 1024 * 1024;        // 1MB/块：块够细才能让快源多领、慢源少领
    private const int BlockTimeoutMs = 6000;          // 单块 6 秒超时，超时退回队列重派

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
            using var client = NewClient();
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
                        using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                        if (res.StatusCode != System.Net.HttpStatusCode.PartialContent)
                            throw new IOException($"HTTP {(int)res.StatusCode}");
                        await using var src = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                        await using var dst = new FileStream(blk, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                        var buf = new byte[65536];
                        int read;
                        long got = 0;
                        var win = DateTime.UtcNow;
                        while ((read = await src.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                            got += read;
                            if ((DateTime.UtcNow - win).TotalMilliseconds >= BlockTimeoutMs)
                                throw new IOException("块下载超时");
                            win = DateTime.UtcNow;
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

    private static async Task DownloadSegmentedAsync(string url, string partPath, long size, Action<long, long, double> onProgress, CancellationToken token)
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
        var sw = Stopwatch.StartNew();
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
                    using var client = NewClient();
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Range = new RangeHeaderValue(start, to);
                    using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    if (res.StatusCode != System.Net.HttpStatusCode.PartialContent)
                        throw new InvalidOperationException($"源不支持分段下载（HTTP {(int)res.StatusCode}）");
                    await using var source = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    await using var target = new FileStream(segPath, existing > 0 ? FileMode.Append : FileMode.Create,
                        FileAccess.Write, FileShare.None, 65536, true);
                    var buf = new byte[65536];
                    int read;
                    // 慢连接看门狗：4 秒窗口不足 64KB 就断线续传，不让单条卡死连接拖垮整次下载
                    var winStart = DateTime.UtcNow;
                    long winBytes = 0;
                    while ((read = await source.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
                    {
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
                        onProgress?.Invoke(totalDone, size, totalDone / 1048576.0 / Math.Max(0.1, sw.Elapsed.TotalSeconds));
                    }
                    await target.FlushAsync(token).ConfigureAwait(false);
                    target.Close();
                    if (new FileInfo(segPath).Length != to - from + 1)
                        throw new IOException($"分段 {i + 1} 长度不符");
                    return;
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

    private static async Task DownloadSingleAsync(string url, string partPath, long expectedSize, Action<long, long, double> onProgress, CancellationToken token)
    {
        using var client = NewClient();
        using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        await using var source = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        var buf = new byte[65536];
        int read;
        long done = 0;
        var sw = Stopwatch.StartNew();
        while ((read = await source.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
            done += read;
            onProgress?.Invoke(done, expectedSize, done / 1048576.0 / Math.Max(0.1, sw.Elapsed.TotalSeconds));
        }
    }
}
