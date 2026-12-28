//By leewheel 20261224 启动器自身在线更新（原版 launcher-selfupdate.cjs 口径）：
//  1) 查询：GitHub 官方 raw 清单 launcher-release.json + 官方 API releases 双通道直连（带 no-cache），取版本更高者；
//     By leewheel 20261228 官方两条都不通时启用第三通道：jsDelivr 数据 API 解析最新 Release 标签 → 固定标签路径取清单（再退回 @main）；
//  2) 比对：版本号 1.0.yyyyMMddHHmm 按 long 分段比较（第三段超 20 亿，绝不能用 int 或 System.Version 溢出）；
//  3) 下载：By leewheel 20261227 官方 github.com 直链在此网络下 443 不通，改为并发探测官方直链 + 实测镜像，
//     按首字节延迟选最快源、同源自开 4 段 Range 并发下载到 <exe目录>\Update\launcher\，失败自动切下一源；
//     镜像仅在具备 64 位 SHA256 时放行，只做传输加速，不降低安全边界；
//  4) 校验：大小 + PE 头 MZ + sha256（坏包直接删，绝不拿去换手）；
//  5) 换手：调用官方 <exe目录>\LauncherUpdate\Update.exe --staged=...（无更新器时用内置脚本兜底），重启不触发停服逻辑。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class LauncherUpdateInfo
{
    public string Tag { get; set; } = "";
    public string Version { get; set; } = "";
    public string RemoteVersion => Version;
    public string CurrentVersion { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string AssetUrl { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Error { get; set; } = "";
    public string Source { get; set; } = "";
    public bool IsNewer { get; set; }
    public bool FoundRelease => !string.IsNullOrEmpty(AssetUrl) && Error.Length == 0;

    // 界面主操作是否可执行：只要查到了远端发布包就能装（新版升级或已最新时重装线上版）
    public bool HasUpdate => FoundRelease;
    public string SizeText => Bytes <= 0 ? "" : (Bytes / 1048576.0).ToString("0.0") + " MB";
    public string NotesPlain => ReleaseUpdate.PlainNotes(Notes);
}

public sealed class LauncherUpdateService
{
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private readonly HttpClient _http;

    public LauncherUpdateService(AppPaths paths, AppLog log, string repo = "", string branch = "", string manifestUrl = "")
    {
        _paths = paths;
        _log = log;
        Repo = string.IsNullOrWhiteSpace(repo) ? "leewheel/squidbots-launcher" : repo.Trim();
        Branch = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();
        ManifestUrl = string.IsNullOrWhiteSpace(manifestUrl)
            ? $"https://raw.githubusercontent.com/{Repo}/{Branch}/launcher-release.json"
            : manifestUrl.Trim();

        //By leewheel 20261228 第三通道：jsDelivr 镜像清单兜底（官方 raw 与 api.github.com 都不通时仍能检查更新）
        ManifestFallbackUrls = new[]
        {
            $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/launcher-release.json",
            $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/squidbots-launcher/launcher-release.json",
        };

        // 直连：禁用系统代理与一切反代，原版 Electron 默认 netFetch 也是直连
        var handler = new HttpClientHandler { UseProxy = false, Proxy = null, AutomaticDecompression = System.Net.DecompressionMethods.All };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CoA-Launcher-SelfUpdate");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json, application/json");
    }

    public string Repo { get; }
    public string Branch { get; }
    public string ManifestUrl { get; }
    public IReadOnlyList<string> ManifestFallbackUrls { get; }

    // 本机启动器版本：优先取 InformationalVersion（形如 1.0.202612241800，精确到分钟，与原版发版一致）
    public static string CurrentVersion()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            var plus = info.IndexOf('+');
            if (plus >= 0) info = info[..plus];
            var m = System.Text.RegularExpressions.Regex.Match(info, @"\d+\.\d+\.\d{6,}");
            if (m.Success) return m.Value;
            var asmVer = asm.GetName().Version;
            if (asmVer != null) return $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(1, asmVer.Build)}";
        }
        catch { }
        return "1.0.0";
    }

    // 点分版本按 long 逐段比（1.0.202612150803 第三段超 int 上限，必须用 long）
    public static int CompareDotVersion(string a, string b)
    {
        static long[] Parts(string s)
        {
            var parts = (s ?? "").Trim().TrimStart('v', 'V').Split('.');
            var result = new long[4];
            for (var i = 0; i < parts.Length && i < 4; i++)
            {
                var digits = new string(parts[i].TakeWhile(char.IsDigit).ToArray());
                if (long.TryParse(digits, out var v)) result[i] = v;
            }
            return result;
        }
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < 4; i++)
        {
            if (x[i] != y[i]) return x[i] > y[i] ? 1 : -1;
        }
        return 0;
    }

    private static string CleanVersion(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"\d+\.\d+\.\d+");
        return m.Success ? m.Value : "";
    }

    public async Task<LauncherUpdateInfo> CheckAsync(CancellationToken token = default)
    {
        var info = new LauncherUpdateInfo { CurrentVersion = CurrentVersion() };
        var candidates = new List<LauncherUpdateInfo>();
        var errors = new List<string>();

        // 通道 1：官方 raw 清单（带时间戳参数绕开 CDN 几分钟缓存）
        try
        {
            var manifestInfo = await FromManifestAsync(ManifestUrl, token).ConfigureAwait(false);
            if (manifestInfo != null) { manifestInfo.Source = "raw 清单"; candidates.Add(manifestInfo); }
            else errors.Add("清单无有效版本");
        }
        catch (Exception ex) { errors.Add("清单：" + ex.Message); }

        // 通道 2：官方 GitHub API（只直连 api.github.com，绝不套任何反代前缀）
        try
        {
            var apiInfo = await FromGithubApiAsync(token).ConfigureAwait(false);
            if (apiInfo != null) { apiInfo.Source = "GitHub API"; candidates.Add(apiInfo); }
            else errors.Add("API 无有效发布");
        }
        catch (Exception ex) { errors.Add("API：" + ex.Message); }

        // 通道 3（By leewheel 20261228）：jsDelivr 镜像清单兜底。
        //  只在官方两条通道全部失败时才请求；先查 jsDelivr 数据 API 解析最新 Release 标签，
        //  再用标签固定路径取清单（避免 @main 分支缓存滞后 12 小时拿到旧版本），最后才退回 @main。
        //  镜像只传清单正文，下载 URL 仍由清单内 tag 拼 github.com 官方地址并经 SHA256 + PE 校验，安全边界不变。
        if (candidates.Count == 0)
        {
            var tried = 0;
            foreach (var fallbackUrl in await ResolveJsDelivrManifestUrlsAsync(token).ConfigureAwait(false))
            {
                tried++;
                try
                {
                    var mirrorInfo = await FromManifestAsync(fallbackUrl, token).ConfigureAwait(false);
                    if (mirrorInfo != null)
                    {
                        mirrorInfo.Source = "jsDelivr 镜像清单";
                        candidates.Add(mirrorInfo);
                        break;
                    }
                    errors.Add($"jsDelivr#{tried} 无有效版本");
                }
                catch (Exception ex) { errors.Add($"jsDelivr#{tried}：" + ex.Message); }
            }
        }

        if (candidates.Count == 0)
        {
            info.Error = "检查启动器更新失败：官方 raw 清单、GitHub API 与 jsDelivr 兜底通道均不可用（" + string.Join("；", errors) + "）。请检查网络能否直连 github.com / cdn.jsdelivr.net。";
            return info;
        }

        candidates.Sort((x, y) => CompareDotVersion(y.Version, x.Version));
        var best = candidates[0];
        best.CurrentVersion = info.CurrentVersion;
        best.IsNewer = CompareDotVersion(best.Version, best.CurrentVersion) > 0;
        _log.Info($"启动器自更新检查：本机 {best.CurrentVersion}，线上最新 {best.Version}（{best.AssetName}，{best.Bytes} B），是否更新：{best.IsNewer}（来源：{best.Source}）");
        return best;
    }

    //By leewheel 20261228 jsDelivr 兜底地址解析：先用数据 API 找最新 Release 标签（标签不可变、立即可取），
    //  取不到再把 @main 两份路径当最后兜底（可能滞后，但聊胜于无）。
    private async Task<List<string>> ResolveJsDelivrManifestUrlsAsync(CancellationToken token)
    {
        var urls = new List<string>();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var api = $"https://data.jsdelivr.com/v1/packages/gh/{Repo}?_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            using var req = new HttpRequestMessage(HttpMethod.Get, api);
            req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
            using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (res.IsSuccessStatusCode)
            {
                var text = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var tag = PickLatestJsDelivrTag(text);
                if (tag.Length > 0)
                {
                    var escaped = Uri.EscapeDataString(tag);
                    urls.Add($"https://cdn.jsdelivr.net/gh/{Repo}@{escaped}/launcher-release.json");
                    urls.Add($"https://cdn.jsdelivr.net/gh/{Repo}@{escaped}/squidbots-launcher/launcher-release.json");
                }
            }
        }
        catch { }

        foreach (var url in ManifestFallbackUrls)
            if (!urls.Contains(url, StringComparer.OrdinalIgnoreCase)) urls.Add(url);
        return urls;
    }

    internal static string PickLatestJsDelivrTag(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || o["versions"] is not JsonArray versions) return "";
            string bestTag = "", bestVersion = "";
            foreach (var node in versions)
            {
                var tag = node?["version"]?.GetValue<string>() ?? "";
                var version = CleanVersion(tag);
                if (version.Length == 0) continue;
                if (bestVersion.Length == 0 || CompareDotVersion(version, bestVersion) > 0)
                {
                    bestVersion = version;
                    bestTag = tag;
                }
            }
            return bestTag;
        }
        catch { return ""; }
    }

    private async Task<LauncherUpdateInfo> FromManifestAsync(string manifestUrl, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var url = manifestUrl + (manifestUrl.Contains('?') ? "&" : "?") + "_=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        req.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");
        var text = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        return ParseManifestJson(text, Repo);
    }

    //By leewheel 20261228 抽出纯解析函数，供官方清单/镜像清单共用并可在自检里无网络验证
    internal static LauncherUpdateInfo ParseManifestJson(string text, string repo)
    {
        if (JsonNode.Parse(text) is not JsonObject o) return null;

        var version = CleanVersion(o["version"]?.GetValue<string>() ?? o["title"]?.GetValue<string>() ?? "");
        var asset = o["asset"]?.GetValue<string>() ?? "";
        if (version.Length == 0 || asset.Length == 0 || !asset.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var tag = o["title"]?.GetValue<string>() ?? o["tag"]?.GetValue<string>() ?? "";
        var sha = (o["sha256"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
        var size = long.TryParse(o["size"]?.ToString(), out var s) ? s : 0;

        // 清单没直接给 url 时按官方 Release tag/title 规则拼官方下载地址，绝不拼镜像前缀
        var downloadUrl = o["url"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(downloadUrl) && tag.Length > 0)
            downloadUrl = $"https://github.com/{repo}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(asset)}";

        return new LauncherUpdateInfo
        {
            Tag = tag,
            Version = version,
            AssetName = asset,
            AssetUrl = downloadUrl,
            Bytes = size,
            Sha256 = sha,
            Notes = o["notes"]?.GetValue<string>() ?? "",
        };
    }

    private async Task<LauncherUpdateInfo> FromGithubApiAsync(CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var api = $"https://api.github.com/repos/{Repo}/releases?per_page=10&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        using var req = new HttpRequestMessage(HttpMethod.Get, api);
        req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        using var res = await _http.SendAsync(req, cts.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");
        var text = await res.Content.ReadAsStringAsync(cts.Token);
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        var list = doc.RootElement.EnumerateArray()
            .Where(r => !(r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True))
            .ToList();
        if (list.Count == 0) return null;

        // 原版规则：先按标题 COA-LAUNCHER- 前缀找，再退回第一个带 exe 资产的正式版
        var chosen = list.FirstOrDefault(r => (r.TryGetProperty("name", out var n) ? n.GetString() : "")?.StartsWith("COA-LAUNCHER-", StringComparison.OrdinalIgnoreCase) == true);
        if (chosen.ValueKind != JsonValueKind.Object) chosen = list.FirstOrDefault(r => HasExe(r));
        if (chosen.ValueKind != JsonValueKind.Object) return null;

        var title = chosen.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
        var tagName = chosen.TryGetProperty("tag_name", out var tg) ? tg.GetString() ?? "" : "";
        var version = CleanVersion(title.Replace("COA-LAUNCHER-", "", StringComparison.OrdinalIgnoreCase)) ?? CleanVersion(tagName);
        if (string.IsNullOrEmpty(version)) version = CleanVersion(tagName);
        if (string.IsNullOrEmpty(version)) return null;

        if (!chosen.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        JsonElement asset = default;
        foreach (var a in assets.EnumerateArray())
        {
            var an = a.TryGetProperty("name", out var anp) ? anp.GetString() ?? "" : "";
            if (!an.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (an.Contains(version, StringComparison.Ordinal)) { asset = a; break; }
            if (asset.ValueKind != JsonValueKind.Object) asset = a;
        }
        if (asset.ValueKind != JsonValueKind.Object) return null;

        var assetName = asset.TryGetProperty("name", out var ann) ? ann.GetString() ?? "" : "";
        var assetUrl = asset.TryGetProperty("browser_download_url", out var au) ? au.GetString() ?? "" : "";
        var bytes = asset.TryGetProperty("size", out var asz) && asz.TryGetInt64(out var b) ? b : 0;
        var digest = asset.TryGetProperty("digest", out var dg) ? dg.GetString() ?? "" : "";
        var sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : "";

        if (sha.Length == 0)
        {
            var body = chosen.TryGetProperty("body", out var bp) ? bp.GetString() ?? "" : "";
            var m = System.Text.RegularExpressions.Regex.Match(body, @"sha-?256\s*[:=]\s*([0-9a-fA-F]{64})");
            if (m.Success) sha = m.Groups[1].Value.ToLowerInvariant();
        }

        return new LauncherUpdateInfo
        {
            Tag = tagName,
            Version = version,
            AssetName = assetName,
            AssetUrl = assetUrl,
            Bytes = bytes,
            Sha256 = sha,
            Notes = chosen.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "",
        };
    }

    private static bool HasExe(JsonElement r) =>
        r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array
        && assets.EnumerateArray().Any(a => (a.TryGetProperty("name", out var n) ? n.GetString() : "")?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>
    /// 下载并换上线上发布的新启动器。返回非空字符串表示「请立即调用 ExitForSelfUpdate 关闭本进程让更新器接手」。
    /// </summary>
    public async Task<string> InstallAsync(LauncherUpdateInfo info, IProgress<(string stage, double percent)> progress = null,
        CancellationToken token = default, IProgress<string> log = null)
    {
        //By leewheel 20261227 详细过程回调 + 阶段进度：启动器自更新每一步都给界面明确反馈，不再黑盒等待
        void LogLine(string text)
        {
            try { log?.Report(text); } catch { }
            try { _log.Info("启动器自更新：" + text); } catch { }
        }
        void Stage(double pct, string stage, string logLine = null)
        {
            try { progress?.Report((stage, pct)); } catch { }
            if (!string.IsNullOrWhiteSpace(logLine)) LogLine(logLine);
        }
        //End By leewheel
        if (string.IsNullOrEmpty(info.AssetUrl)) throw new InvalidOperationException("没有可下载的官方地址，请先点检测更新。");
        // 安全边界：官方直链无条件允许；镜像只在有 64 位 SHA256 时才放行（镜像仅加速传输，完整性由 SHA256 保证）
        var officialOnly = UpdateSources.IsOfficial(info.AssetUrl);
        var mirrorAllowed = info.Sha256.Length == 64 && UpdateSources.IsAllowedMirror(info.AssetUrl);
        if (!officialOnly && !mirrorAllowed)
            throw new InvalidOperationException("拒绝从非 GitHub 官方且无 SHA256 校验的地址下载启动器：" + info.AssetUrl);

        token.ThrowIfCancellationRequested();
        Stage(1, "准备更新启动器…", $"开始更新启动器：本机 {CurrentVersion()} → 目标 {info.Version}（{info.AssetName}，{info.SizeText}）");
        Stage(3, "检查运行中的世界服…", "检查世界服是否正在运行（若正在运行会拦下，避免断开控制台导致停服）…");
        // 原版铁律：本树下世界服在跑时不许重启启动器（控制台管道 EOF 会把世界服带停机）
        EnsureWorldNotRunningForRestart();
        LogLine("世界服未运行，允许重启启动器进行更新");

        var exe = Environment.ProcessPath ?? Path.Combine(_paths.AppDir, "COALauncher.exe");
        var dir = Path.GetDirectoryName(exe) ?? _paths.AppDir;
        var downloadDir = Path.Combine(dir, "Update", "launcher");
        Directory.CreateDirectory(downloadDir);
        var finalFile = Path.Combine(downloadDir, Sanitize(info.AssetName));
        var partFile = finalFile + ".part";
        Stage(5, "检查本地更新缓存…", $"当前启动器：{exe}\n下载缓存目录：{downloadDir}");

        // 1) 缓存命中且校验通过就直接复用（省得每次重下几百 MB）
        var cacheOk = File.Exists(finalFile) && (info.Bytes <= 0 || new FileInfo(finalFile).Length == info.Bytes)
                      && (info.Sha256.Length == 0 || HashOf(finalFile).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                      && HasPeHeader(finalFile);
        if (cacheOk)
        {
            //By leewheel 20261227 修正缓存大小提示的括号优先级（原写法 ToString 会先于除法求值）
            var cacheSize = new FileInfo(finalFile).Length;
            var cacheSizeText = info.Bytes > 0 ? info.SizeText : (cacheSize / 1048576.0).ToString("0.0") + " MB";
            Stage(80, $"复用已下载并校验通过的 {info.AssetName}，无需重下",
                $"发现本地缓存 {info.AssetName}（{cacheSizeText}），大小与 SHA256 校验通过，直接复用");
            //End By leewheel
        }
        else
        {
            if (File.Exists(finalFile))
            {
                LogLine($"旧缓存文件大小或校验值不匹配，删除后重新下载：{finalFile}");
                try { File.Delete(finalFile); } catch { }
            }
            var dlStart = DateTime.UtcNow;
            Stage(6, $"正在测速并挑选最快的下载源…",
                $"并发探测官方直链与镜像，按实测响应选最快通道：{info.AssetName}（{(info.Bytes > 0 ? info.SizeText : "大小未知")}）");
            //By leewheel 20261228 速度改为 3 秒滑动窗口瞬时 MB/s（DownloadFastestAsync 已完成单位换算），
            //  并把当前线路与文件进度一并显示，避免再出现「75% / 0.0 MB/s」看不出卡在哪条线路的情况
            var routeLabel = "测速中…";
            await UpdateSources.DownloadFastestAsync(info.AssetUrl, info.Sha256, partFile, info.Bytes, (done, total, speed) =>
            {
                var pct = total > 0 ? 6 + Math.Min(72.0, done * 72.0 / total) : 20;
                var totalText = total > 0 ? $" / {total / 1048576.0:0.0} MB" : "";
                var filePct = total > 0 ? $"文件 {done * 100.0 / total:0}%" : "";
                var routeText = string.IsNullOrWhiteSpace(routeLabel) ? "" : $" · {routeLabel}";
                // 低速时显示 KB/s，避免「0.0 MB/s」看起来像彻底卡死
                var speedText = speed >= 0.1 ? $"{speed:0.0} MB/s" : $"{speed * 1024:0} KB/s";
                try { progress?.Report(($"下载 {info.AssetName}：{done / 1048576.0:0.0}{totalText}（{filePct}，{speedText}{routeText}）", pct)); } catch { }
            }, token, LogLine, onRoute: route =>
            {
                routeLabel = route;
                LogLine($"当前下载线路：{route}");
            }).ConfigureAwait(false);
            //End By leewheel

            token.ThrowIfCancellationRequested();
            var partLen = new FileInfo(partFile).Length;
            var elapsed = Math.Max(0.1, (DateTime.UtcNow - dlStart).TotalSeconds);
            LogLine($"下载完成：{partLen / 1048576.0:0.0} MB，用时 {elapsed:0.0} 秒（平均 {partLen / 1048576.0 / elapsed:0.0} MB/s）");
            if (partLen < 1024 * 1024 || (info.Bytes > 0 && partLen != info.Bytes))
            {
                try { File.Delete(partFile); } catch { }
                throw new InvalidOperationException($"下载大小不对（应为 {info.Bytes} 字节，实际 {partLen} 字节），已中止，未覆盖任何文件。");
            }
            if (!HasPeHeader(partFile))
            {
                try { File.Delete(partFile); } catch { }
                throw new InvalidOperationException("下载的文件不是有效的 Windows 程序（缺少 PE 头），已删除中止。");
            }
            Stage(82, "检查下载文件大小与程序头…", "下载文件大小与程序头（MZ）检查通过");
            if (info.Sha256.Length > 0)
            {
                Stage(86, "正在校验新版本文件 SHA256…");
                LogLine($"正在校验 SHA256：期望 {info.Sha256[..12]}…");
                var hash = HashOf(partFile);
                if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(partFile); } catch { }
                    throw new InvalidOperationException($"SHA256 校验不一致（期望 {info.Sha256[..12]}…，实际 {hash[..12]}…），已删除坏包中止。");
                }
                LogLine($"SHA256 校验通过：{hash[..12]}…");
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(finalFile)) File.Delete(finalFile);
            File.Move(partFile, finalFile);
            LogLine($"新版本文件已就绪：{finalFile}");
            Stage(90, "新版本文件校验通过，已就绪");
        }

        // 清理旧缓存：只保留最近 2 个版本（原版 2026-12-03 规则，防几百 MB 的 exe 把盘塞满）
        try
        {
            var cleaned = 0;
            foreach (var old in Directory.EnumerateFiles(downloadDir, "CoA-Launcher-*.exe")
                         .Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc)
                         .Skip(2))
            {
                if (!string.Equals(old.FullName, finalFile, StringComparison.OrdinalIgnoreCase))
                    try { old.Delete(); cleaned++; } catch { }
            }
            if (cleaned > 0) LogLine($"已清理旧缓存 {cleaned} 个，仅保留最近 2 个版本");
        }
        catch { }

        // 2) 换手：优先官方 LauncherUpdate\Update.exe（按映像路径清进程树、确认句柄释放、改名覆盖、自动重启）
        var shaActual = info.Sha256.Length > 0 ? info.Sha256 : HashOf(finalFile);
        var updater = Path.Combine(dir, "LauncherUpdate", "Update.exe");
        if (File.Exists(updater) && new FileInfo(updater).Length > 0)
        {
            Stage(96, "正在启动更新器换手并重启…", $"启动独立更新器：{updater}");
            var args = new List<string>
            {
                $"--target={exe}",
                $"--root={dir}",
                $"--pid={Environment.ProcessId}",
                "--restart=1",
                "--wait-ms=1200",
                $"--staged={finalFile}",
                $"--sha256={shaActual}",
                $"--size={new FileInfo(finalFile).Length}",
                $"--version={info.Version}",
            };
            var psi = new ProcessStartInfo(updater)
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
            _log.Info($"启动器自更新：已启动官方 Update.exe 换手到 {info.Version}（staged={finalFile}）");
            LogLine("更新器已启动：本窗口关闭后将替换启动器文件、清理旧版残留并自动打开新版本");
            LogLine($"更新器详细日志：{Path.Combine(dir, "Update", "update.log")}");
            return "独立更新器 Update.exe 已接手：本窗口马上关闭，由它完成替换并自动打开新启动器（不影响数据库与服务器）。";
        }

        // 兜底：无 Update.exe 时用换手脚本（等本进程退出后覆盖并重启）
        Stage(96, "未找到独立更新器，正在准备内置换手脚本…",
            "未找到 LauncherUpdate\\Update.exe，改用内置换手脚本（等待本窗口退出后覆盖并重启）");
        var script = Path.Combine(Path.GetTempPath(), "coa-wpf-swap-" + Guid.NewGuid().ToString("N")[..8] + ".cmd");
        var backup = exe + ".old";
        var body = string.Join("\r\n", new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            "ping 127.0.0.1 -n 4 >nul",
            $"copy /y \"{exe}\" \"{backup}\" >nul",
            $"move /y \"{finalFile}\" \"{exe}\" >nul",
            $"start \"\" \"{exe}\"",
            $"del /f /q \"{backup}\" >nul",
            "del /f /q \"%~f0\" >nul",
        });
        File.WriteAllText(script, body, new UTF8Encoding(false));
        Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir });
        _log.Info("启动器自更新：已启动内置换手脚本（未找到 LauncherUpdate\\Update.exe）");
        LogLine("换手脚本已启动：本窗口关闭后覆盖启动器并自动重新打开新版本");
        return "换手脚本已启动：本窗口马上关闭，完成替换后会自动重新打开启动器。";
    }

    //By leewheel 20261227 清理旧版换手残留：
    // 官方 LauncherUpdate\Update.exe 换手时会把旧启动器改名为「<名>.old.exe」，旧版 Electron 还会留下「<名>.new.json」；
    // 这些清理原本只有 Electron 启动器启动时会做，WPF 版换手完从不清理，导致整合包根目录一直留着旧 exe 和元数据文件。
    public static void CleanupSwapLeftovers(AppLog log = null)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var baseName = Path.GetFileNameWithoutExtension(exe);
            // 当前 exe 名 + 原 Electron 启动器的固定名（老版本换手遗留也一并清掉）
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { baseName, "CoA启动器" };
            int removed = 0;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file);
                bool hit = false;
                foreach (var t in targets)
                {
                    if (name.Equals(t + ".old.exe", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(t + ".new.json", StringComparison.OrdinalIgnoreCase)
                        || name.Equals(t + ".exe.old", StringComparison.OrdinalIgnoreCase)
                        || System.Text.RegularExpressions.Regex.IsMatch(name,
                            "^" + System.Text.RegularExpressions.Regex.Escape(t) + @"\.\d+\.old\.exe$",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    { hit = true; break; }
                }
                if (!hit) continue;
                // 删不掉（被杀毒/旧进程占用）就留给下次启动再试，不影响启动
                try { File.Delete(file); removed++; } catch { }
            }
            if (removed > 0) log?.Info($"启动器启动清理：已删除上次更新残留的旧启动器/元数据文件 {removed} 个");
        }
        catch { }
    }
    //End By leewheel

    private void EnsureWorldNotRunningForRestart()
    {
        foreach (var p in Process.GetProcessesByName("worldserver"))
        {
            try
            {
                var path = p.MainModule?.FileName ?? "";
                if (!string.IsNullOrEmpty(path) && path.StartsWith(_paths.AppDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("世界服（worldserver）正在运行中，现在重启启动器会断开服务器控制台管道导致世界服停机。\n请先在首页/服务端页停止世界服，再点「更新启动器」。");
            }
            catch (InvalidOperationException) { throw; }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }
    }

    private static bool HasPeHeader(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 'M' && fs.ReadByte() == 'Z';
        }
        catch { return false; }
    }

    private static string HashOf(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static string Sanitize(string name)
    {
        var clean = System.Text.RegularExpressions.Regex.Replace(name ?? "launcher.exe", @"[^\w\.\-]+", "_");
        return string.IsNullOrWhiteSpace(clean) ? "launcher.exe" : clean;
    }
}
//End By leewheel
