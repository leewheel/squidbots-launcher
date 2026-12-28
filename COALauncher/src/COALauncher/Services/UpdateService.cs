using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 一个 GitHub Release（正式版，不含草稿/预发布）
public sealed class ReleaseInfo
{
    public string Version { get; set; } = "";        // 用于比较/展示的版本（tag → name → 资产名，取第一个带日期的）
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string AssetUrl { get; set; } = "";
    public long AssetSize { get; set; }
    public string AssetDigest { get; set; } = "";
    public string AssetUpdatedAt { get; set; } = "";   //By leewheel 20261224 资产最后覆盖上传时间（精确识别重打包，替代粗糙的 8 位日期猜测）
    public int Coverage { get; set; }                 // 0 = 普通补丁；>0 = 涵盖到这一天的累积包；1 = 全量

    public bool HasZip => !string.IsNullOrEmpty(AssetUrl);
    public string DateText => DateOf(Version) is { Length: 8 } d ? $"{d[..4]}-{d[4..6]}-{d[6..]}" : PublishedAt;
    public string SizeText => AssetSize > 0 ? $"{AssetSize / 1048576.0:0.0} MB" : "";
    public string AssetKey => HasZip ? $"{AssetName}|{AssetSize}|{AssetDigest}" : "";

    private static string DateOf(string text) => ReleaseUpdate.DateOf(text);
}

//By leewheel 20261214 更新历史里的一条（写 Server\configs\update-history.json，与原版同结构；老 .coa-launcher 记录自动迁移）
public sealed class UpdateHistoryEntry
{
    public string Version { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Asset { get; set; } = "";
    public long AssetSize { get; set; }
    public string AssetKey { get; set; } = "";
    public string Origin { get; set; } = "update";    // update / baseline / zip
    public string At { get; set; } = "";
    public int ServerFiles { get; set; }
    public int ClientFiles { get; set; }

    public string When => DateTime.TryParse(At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
        ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : At;
    public string Title => string.IsNullOrWhiteSpace(Version) ? Asset : Version;
    public string Detail => ServerFiles > 0 || ClientFiles > 0
        ? $"服务端 {ServerFiles} 个 / 客户端 {ClientFiles} 个"
        : (AssetSize > 0 ? $"{AssetSize / 1048576.0:0.0} MB" : "");
    public string OriginText => Origin switch { "baseline" => "整合包自带", "zip" => "本地更新包", _ => "在线更新" };
    //By leewheel 20261225 旧版 Electron 启动器把资产对象直接拼成了 asset="[object Object]" 的脏记录写进历史文件，
    // 界面照读就会给玩家显示一串 [object Object]（更新页「更新记录」实弹），展示前滤掉这种垃圾串。
    public string AssetText => string.IsNullOrWhiteSpace(Asset) || Asset.StartsWith("[object ", StringComparison.OrdinalIgnoreCase) ? "" : Asset;
    //End By leewheel
}

//By leewheel 20261214 整合包自述：Server\RELEASE.json（当前版本、核心、强制更新下限）
public sealed class RepackRelease
{
    public string ReleaseId { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string ForceMinVersion { get; set; } = "";
    public string ForceReason { get; set; } = "";
    public string Core { get; set; } = "";
    public string CoreVersion { get; set; } = "";
    //By leewheel 20261227 当前版本号的实际来源说明（声明文件 / 本地更新记录 / 核心文件更新时间）
    public string VersionSource { get; set; } = "";

    public string CurrentText => string.IsNullOrWhiteSpace(ReleaseId) ? "未标注" : ReleaseId;
    public string DateText => ReleaseUpdate.DateOf(ReleaseDate) is { Length: 8 } d ? $"{d[..4]}-{d[4..6]}-{d[6..]}" : ReleaseDate;
    public string Baseline => ReleaseUpdate.DateOf(ReleaseId) ?? ReleaseUpdate.DateOf(ReleaseDate) ?? "";
}

//By leewheel 20261224 基线三源状态（原版 release-baseline.cjs readBaseline）
public sealed class BaselineState
{
    public string Version { get; set; } = "";
    public int Date { get; set; }                 // yyyyMMdd，0 = 无可信基线
    public string At { get; set; } = "";
    public string Source { get; set; } = "";      // baseline.json / RELEASE.json / repack.json / 空
    public string Describe => Date > 0 ? $"{Version}（来源：{Source}）" : "无可信基线（按已装记录与当前版本判断，不跳过任何同日或更新补丁）";
}

//By leewheel 20261214 一次「检查更新」的结果：当前版本 + 远端版本 + 待装队列 + 历史
public sealed class ReleaseStatus
{
    public RepackRelease Repack { get; set; } = new();
    public string Current { get; set; } = "";
    public ReleaseInfo Latest { get; set; }
    public List<ReleaseInfo> Pending { get; set; } = new();
    public List<ReleaseInfo> Releases { get; set; } = new();
    public List<UpdateHistoryEntry> History { get; set; } = new();
    public string Error { get; set; } = "";
    public string BotsVersion { get; set; } = "";
    //By leewheel 20261224 界面展示判断依据，玩家一眼看懂为什么提示最新或有更新
    public string InstalledRecorded { get; set; } = "";
    public string BaselineText { get; set; } = "";
    public string CurrentSourceText { get; set; } = "";
    public string BasisText { get; set; } = "";      //By leewheel 20261224 完整判定依据（给玩家在界面上核对）
    public List<string> IgnoredVersions { get; set; } = new();

    //By leewheel 20261214 强制更新：远端 force-update.json 与本包 RELEASE.json 取更严的那个
    public string ForceMinVersion { get; set; } = "";
    public string ForceReason { get; set; } = "";
    public bool NeedsForce { get; set; }

    public bool UpToDate => Pending.Count == 0 && string.IsNullOrEmpty(Error);
    public bool HasForce => NeedsForce;
    public string PendingText => Pending.Count == 0 ? "已是最新" : $"有 {Pending.Count} 个更新包待安装";
}

//By leewheel 20261214 强制更新策略（仓库 Document\update-packages\force-update.json）
public sealed class ForcePolicy
{
    public string MinVersion { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool BlockStart { get; set; } = true;
}

//By leewheel 20261214 更新服务：完全对齐原版 release-update.cjs 的口径
//  · 当前版本 = Server\RELEASE.json 的 releaseId（没有才退回历史最后一条非基线记录）
//  · 远端版本 = GitHub Releases（api.github.com/repos/leewheel/azerothcore-wotlk-coa/releases）
//  · 待装队列 = 新→旧拉 30 个正式版，去掉已装（历史里有版本/日期/包指纹）、没有 zip 的、早于整合包基线的，
//    再按累积包（累计基线: 2026xxxx / 资产名带 full）裁掉被覆盖的更早补丁，最后排成【旧 → 新】。
//  · 安装 = 逐个下载 zip → 解压 → 覆盖 Server（和 Client，如果包里有）→ 逐文件备份 → 记历史
public static class ReleaseUpdate
{
    public const string DefaultApi = "https://api.github.com/repos/leewheel/azerothcore-wotlk-coa/releases";

    //By leewheel 20261228 常驻 GitHub 的 1.58 GB 兜底大包身份（tag 与资产名固定，绝不改名、绝不删 Release、绝不改 zip 字节）
    public const string BaseReleaseTag = "COA-UPDATE-202612280709";
    public const string BaseAssetName = "CoA-Update-2026.12.27-full.zip";
    public const long BaseCoreExeSize = 97714688L; // 12.27 full zip 内 server/worldserver.exe 精确字节数，用于识别本地 zip 是否为大包

    public static bool IsBasePackage(ReleaseInfo release)
    {
        if (release == null) return false;
        return string.Equals(release.Tag, BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(release.AssetName, BaseAssetName, StringComparison.OrdinalIgnoreCase);
    }

    //By leewheel 20261228 后续累积增量包标记「累积覆盖: YYYYMMDD」（表示已包含自该日起相对兜底大包的全部改动）。
    // 旧版启动器不认这个词 → Coverage=0 不做裁剪，最多把 12.28 一起重装一遍（幂等无害），绝不会裁掉兜底大包；
    // 新版启动器识别该标记 → 只装最新累积包即可，前面非大包的历史增量自动跳过，但兜底大包永远豁免。
    public static bool IsCumulativeSinceBase(ReleaseInfo release)
    {
        if (release == null) return false;
        return Regex.IsMatch(release.Notes ?? "", @"累积覆盖\s*[:：=]\s*20\d{2}[.\-_/]?\d{1,2}[.\-_/]?\d{1,2}");
    }
    //End By leewheel

    /// <summary>从任意文本里抠出 20YYMMDD（"COA-UPDATE-202612142100" / "2026.12.14" / "2026-12-14" 都认）。</summary>
    public static string DateOf(string text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return null;
        var compact = Regex.Match(raw, @"(20\d{2})(\d{2})(\d{2})");
        if (compact.Success)
        {
            var month = int.Parse(compact.Groups[2].Value);
            var day = int.Parse(compact.Groups[3].Value);
            if (month is >= 1 and <= 12 && day is >= 1 and <= 31) return compact.Groups[1].Value + compact.Groups[2].Value + compact.Groups[3].Value;
        }
        var split = Regex.Match(raw, @"(20\d{2})\s*(?:[.\-_/年]\s*)?(\d{1,2})\s*[.\-_/月]\s*(\d{1,2})\s*日?");
        if (split.Success)
        {
            var month = int.Parse(split.Groups[2].Value);
            var day = int.Parse(split.Groups[3].Value);
            if (month is >= 1 and <= 12 && day is >= 1 and <= 31)
                return $"{split.Groups[1].Value}{month:00}{day:00}";
        }
        return null;
    }

    /// <summary>日期统一压成 20YYMMDD 再拼回原串（"2026.11.5" → "20261105"）。</summary>
    public static string NormalizeVersion(string text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return "";
        var date = DateOf(raw);
        if (date == null) return raw;
        var compactIdx = raw.IndexOf(date[..4] + date[4..6] + date[6..], StringComparison.Ordinal);
        if (compactIdx >= 0) return raw[..compactIdx] + date + raw[(compactIdx + 8)..];
        var split = Regex.Match(raw, @"(20\d{2})\s*(?:[.\-_/年]\s*)?(\d{1,2})\s*[.\-_/月]\s*(\d{1,2})\s*日?");
        if (!split.Success) return raw;
        return raw[..split.Index] + date + raw[(split.Index + split.Length)..];
    }

    public static bool IsSemver(string text) => Regex.IsMatch(text ?? "", @"^\s*v?\d+\.\d+(\.\d+)?([-.+].*)?$");

    //By leewheel 20261215 更新说明是 markdown：剥掉标题/加粗/代码符号，保留换行与列表，直接当纯文本给界面
    public static string PlainNotes(string text)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        var output = new StringBuilder();
        var blanks = 0;
        var started = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.TrimStart().StartsWith("```")) continue;
            line = Regex.Replace(line, @"^\s{0,3}#{1,6}\s*", "");
            line = Regex.Replace(line, @"^\s*>+\s?", "");
            line = Regex.Replace(line, @"^\s*[-*+]\s+", "· ");
            line = Regex.Replace(line, @"\*\*(.+?)\*\*", "$1");
            line = Regex.Replace(line, @"__(.+?)__", "$1");
            line = Regex.Replace(line, @"`([^`]*)`", "$1");
            line = Regex.Replace(line, @"!\[[^\]]*\]\([^)]*\)", "");
            line = Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");
            if (string.IsNullOrWhiteSpace(line))
            {
                if (!started || blanks >= 1) continue;   // 开头的空行不要，连续空行最多留一行
                blanks++;
                output.AppendLine();
                continue;
            }
            started = true;
            blanks = 0;
            output.AppendLine(line);
        }
        return output.ToString().Trim();
    }

    //By leewheel 20261227 版本比较重写（实弹：当前 COA-UPDATE-202612160033 被判成「低于最低版本 2026.12.05」，还要求往更低版本更新）：
    //  旧实现用 int.TryParse 解析第一串连续数字，而 202612160033 这类 12 位版本号超出 int 上限直接解析失败成 0，
    //  于是任何 COA-UPDATE-… 版本都比 0 还小，跟日期版本比较永远判「更低」。现在按长整型/日期段拆分比较：
    //  · 8 位或 12 位的 20xx 紧凑日期段拆成 年/月/日/时/分（如 COA-UPDATE-202612160033 → 2026-12-16 00:33）；
    //  · 点分版本（2026.12.05 或 1.0.xxxx）逐段比较，缺少的段按 0 补；
    //  · 任何一段都不再溢出。
    public static int CompareVersions(string a, string b)
    {
        static long[] Parts(string text)
        {
            var runs = Regex.Matches(text ?? "", @"\d+").Cast<Match>().Select(m => m.Value).ToList();
            var compact = runs.FirstOrDefault(r => r.Length >= 8 && r.StartsWith("20", StringComparison.Ordinal));
            if (compact != null)
            {
                var s = compact.PadRight(12, '0').Substring(0, 12);
                return new[]
                {
                    long.Parse(s.Substring(0, 4)), long.Parse(s.Substring(4, 2)), long.Parse(s.Substring(6, 2)),
                    long.Parse(s.Substring(8, 2)), long.Parse(s.Substring(10, 2))
                };
            }
            var parts = new long[5];
            // 点分写在中间夹一个紧凑日期（如 1.0.202612270632）时，日期之前的段也保留比较意义
            var head = runs.FirstOrDefault(r => r.Length >= 8 && r.StartsWith("20", StringComparison.Ordinal));
            if (head != null && runs.IndexOf(head) > 0)
            {
                var idx = runs.IndexOf(head);
                for (var i = 0; i < idx && i < 2; i++) long.TryParse(runs[i], out parts[i]);
                var s = head.PadRight(12, '0').Substring(0, 12);
                parts[2] = long.Parse(s.Substring(0, 4));
                parts[3] = long.Parse(s.Substring(4, 2)) * 100 + long.Parse(s.Substring(6, 2));
                parts[4] = long.Parse(s.Substring(8, 2)) * 100 + long.Parse(s.Substring(10, 2));
                return parts;
            }
            for (var i = 0; i < runs.Count && i < 5; i++) long.TryParse(runs[i], out parts[i]);
            return parts;
        }
        var left = Parts(a);
        var right = Parts(b);
        for (var i = 0; i < 5; i++) if (left[i] != right[i]) return left[i] > right[i] ? 1 : -1;
        return 0;
    }
    //End By leewheel
}

public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateHttp();

    private readonly AppPaths _paths;
    private readonly LauncherConfig _config;
    private readonly LauncherSettings _settings;
    private readonly AppLog _log;
    //By leewheel 20261227 用于 SQL 导入阶段自动拉起整合包 MySQL（更新包 SQL 必须真正执行，不能只拷文件）
    private readonly ServerControl _serverControl;

    //By leewheel 20261227 最近一次非基线更新记录（按历史文件修改时间缓存，避免每次读 1MB 历史文件卡界面）
    private readonly object _lastHistoryGate = new();
    private DateTime _lastHistoryWriteUtc = DateTime.MinValue;
    private string _lastHistoryVersion = "";
    private string _lastHistoryWhen = "";
    //End By leewheel

    public UpdateService(AppPaths paths, LauncherConfig config, LauncherSettings settings, AppLog log,
        Action<LauncherSettings> saveSettings = null, ServerControl serverControl = null)
    {
        _paths = paths;
        _config = config;
        _settings = settings ?? new LauncherSettings();
        _log = log;
        SaveConfigCallback = saveSettings;
        _serverControl = serverControl;
        EnsureRecordsMigrated();
    }

    //By leewheel 20261228 更新记录可靠目录：放在 Server\configs（随整合包走、玩家清启动器根目录 .coa-launcher 不会丢），
    //  构造/检查更新时自动把老目录里的历史、基线、大包凭据、SQL 日志与待办标记迁过来（新位置更新则只清理老副本，绝不丢数据）。
    public static string RecordDir(string launcherRoot, string serverRoot)
    {
        if (!string.IsNullOrEmpty(serverRoot))
        {
            var configs = Path.Combine(serverRoot, "configs");
            if (Directory.Exists(configs)) return configs;
        }
        return Path.Combine(launcherRoot, ".coa-launcher");
    }

    public static void MigrateLegacyRecords(string launcherRoot, string serverRoot, AppLog log = null)
    {
        try
        {
            if (string.IsNullOrEmpty(launcherRoot)) return;
            var legacy = Path.Combine(launcherRoot, ".coa-launcher");
            var target = RecordDir(launcherRoot, serverRoot);
            if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(legacy)) return;
            Directory.CreateDirectory(target);
            var pairs = new (string OldRel, string NewName)[]
            {
                ("update-history.json", "update-history.json"),
                ("baseline.json", "baseline.json"),
                ("base-package.ok.json", "base-package.ok.json"),
                (@"logs\sql-import.log", "sql-import.log"),
                ("sql-import.log", "sql-import.log"),
                ("pending-sql.json", "pending-sql.json"),
                ("last-update.json", "last-update.json"),
            };
            foreach (var (oldRel, newName) in pairs)
            {
                var src = Path.Combine(legacy, oldRel);
                var dst = Path.Combine(target, newName);
                try
                {
                    if (!File.Exists(src)) continue;
                    if (File.Exists(dst))
                    {
                        if (File.GetLastWriteTimeUtc(src) <= File.GetLastWriteTimeUtc(dst))
                        {
                            File.Delete(src);
                            continue;
                        }
                        var bak = dst + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                        File.Copy(dst, bak, true);
                        log?.Info($"更新记录迁移：已备份新位置旧文件 {bak}");
                    }
                    File.Move(src, dst, true);
                    log?.Info($"更新记录迁移：{src} → {dst}");
                }
                catch (Exception ex) { log?.Warn($"更新记录迁移失败（{src} → {dst}）：{ex.Message}"); }
            }
        }
        catch (Exception ex) { log?.Warn($"更新记录迁移检查异常：{ex.Message}"); }
    }

    public void EnsureRecordsMigrated() => MigrateLegacyRecords(LauncherRoot, ServerTarget, _log);

    //By leewheel 20261227/28 数据库导入日志（已迁到 Server\configs\sql-import.log，与更新记录同目录）
    public string SqlImportLogFile => Path.Combine(StateDir, "sql-import.log");
    private int MysqlPortHint => _config.Service("mysql")?.Port > 0 ? _config.Service("mysql").Port : 3396;

    public static int ActiveInstallCount;

    //By leewheel 20261214 直连，不走系统代理：原版 Electron 的 fetch 也是直连，
// 而系统里挂着一个没开的本地代理（127.0.0.1:7897）会让检查更新直接报“目标计算机积极拒绝”。
    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { UseProxy = false, Proxy = null, AutomaticDecompression = System.Net.DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(60) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CoA-Launcher");
        return client;
    }

    //By leewheel 20261224 强制更新策略只走 GitHub 官方直连（老大明令：不用任何反代/镜像代理链接）
    public static readonly string[] ForcePolicyUrls =
    {
        "https://raw.githubusercontent.com/leewheel/azerothcore-wotlk-coa/main/Document/update-packages/force-update.json",
    };

    /// <summary>读仓库里的强制更新策略；两个地址都拿不到就返回空策略（不阻断任何操作）。</summary>
    public async Task<ForcePolicy> LoadForcePolicyAsync(CancellationToken token = default)
    {
        foreach (var url in ForcePolicyUrls)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                var text = await Http.GetStringAsync(url, cts.Token);
                if (JsonNode.Parse(text) is not JsonObject o) continue;
                return new ForcePolicy
                {
                    MinVersion = o["minVersion"]?.GetValue<string>() ?? "",
                    Reason = o["reason"]?.GetValue<string>() ?? "",
                    BlockStart = o["blockStart"]?.GetValue<bool>() ?? true,
                };
            }
            catch (Exception ex)
            {
                _log.Info("读强制更新策略失败（" + url + "）：" + ex.Message);
            }
        }
        return new ForcePolicy();
    }

    //By leewheel 20261214 远端策略与本包 RELEASE.json 取更严的那个（原版 force:check 的口径）
    private static (string min, string reason) MergeForce(RepackRelease repack, ForcePolicy policy)
    {
        var localMin = repack.ForceMinVersion;
        var min = !string.IsNullOrWhiteSpace(localMin) && !string.IsNullOrWhiteSpace(policy.MinVersion)
            ? (ReleaseUpdate.CompareVersions(localMin, policy.MinVersion) > 0 ? localMin : policy.MinVersion)
            : (!string.IsNullOrWhiteSpace(localMin) ? localMin : policy.MinVersion);
        var reason = string.Equals(min, localMin, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(repack.ForceReason)
            ? repack.ForceReason
            : policy.Reason;
        return (min, reason);
    }

    //By leewheel 20261225 强制更新远端策略缓存与并发合并：原版只在启动/手动检查时读一次，
    //  此前启动遮罩、开服门禁、自更新回调并发调用导致同时发 3~4 个 GitHub raw 8 秒超时请求、刷错误日志。
    //  本地 RELEASE.json 下限每次仍实时读取合并，缓存只针对远端 force-update.json 的拉取结果（3 分钟）。
    private readonly SemaphoreSlim _forcePolicyGate = new(1, 1);
    private DateTime _forcePolicyAt = DateTime.MinValue;
    private ForcePolicy _forcePolicyCache;
    //By leewheel 20261226 负缓存标记：远端地址目前稳定 404 或超时，旧版失败不缓存导致每次点一键开服都重新卡 8 秒网络超时
    private bool _forcePolicyNegativeCache;
    private DateTime _forcePolicyNegativeAt = DateTime.MinValue;

    private async Task<ForcePolicy> LoadForcePolicyCachedAsync(CancellationToken token)
    {
        await _forcePolicyGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_forcePolicyCache != null && (DateTime.UtcNow - _forcePolicyAt).TotalMinutes < 3)
                return _forcePolicyCache;
            if (_forcePolicyNegativeCache && (DateTime.UtcNow - _forcePolicyNegativeAt).TotalSeconds < 60)
                return null;
            try
            {
                var policy = await LoadForcePolicyAsync(token).ConfigureAwait(false);
                _forcePolicyCache = policy;
                _forcePolicyAt = DateTime.UtcNow;
                _forcePolicyNegativeCache = false;
                return policy;
            }
            catch
            {
                // 网络超时/取消或远端 404：记 60 秒负缓存，本次异常仍抛给调用方按原逻辑记日志/忽略
                _forcePolicyNegativeCache = true;
                _forcePolicyNegativeAt = DateTime.UtcNow;
                throw;
            }
        }
        finally { _forcePolicyGate.Release(); }
    }

    /// <summary>现在是否必须更新：必须更新就返回策略（含下限与理由），否则 null。</summary>
    public Task<ForcePolicy> ForceRequiredAsync(CancellationToken token = default)
    {
        //By leewheel 20261227 老大定规：从现在开始不再限制更新，不更新也一直可以玩。
        // 保留方法签名给现有调用方，但永远不返回强制策略：不读远端 force-update.json、不看 RELEASE.json 下限、不发网络请求。
        return Task.FromResult<ForcePolicy>(null);
    }
    //End By leewheel

    /// <summary>更新前备份放这里（模拟器目录\Backups\releases\&lt;时间戳&gt;）。</summary>
    public string BackupRoot => Path.Combine(HasServer ? ServerTarget : LauncherRoot, "Backups", "releases");

    //By leewheel 20261214 更新只认「启动器 exe 所在目录」这一棵树（相对路径），
    // 绝不拿 launcher-settings.json 里记的其它绝对路径来判版本 —— 否则把启动器拷到新目录，
    // 版本/历史还是读旧包那份，界面就永远说“已是最新”。
    public string LauncherRoot => _paths.AppDir;

    /// <summary>exe 根目录里的模拟器（含 worldserver.exe 或 configs 的那一层）；找不到就是空串。</summary>
    //By leewheel 20261226 ServerTarget 加 5 秒缓存：大量按钮 CanExecute 与 ReadRepack 每次都会调它，
    // 原实现一次 get 连做 6~8 次 File.Exists/Directory.Exists 磁盘探测，命令重查风暴时纯靠磁盘 syscalls 拖慢 UI。
    private string _serverTargetCache = "";
    private DateTime _serverTargetCacheAt = DateTime.MinValue;

    public string ServerTarget
    {
        get
        {
            if (DateTime.UtcNow - _serverTargetCacheAt < TimeSpan.FromSeconds(5)) return _serverTargetCache;
            static bool Looks(string dir) =>
                File.Exists(Path.Combine(dir, "worldserver.exe"))
                || (Directory.Exists(Path.Combine(dir, "configs"))
                    && (Directory.Exists(Path.Combine(dir, "mysql")) || Directory.Exists(Path.Combine(dir, "Core"))));
            var found = "";
            var inner = Path.Combine(_paths.AppDir, "Server");
            if (Directory.Exists(inner) && Looks(inner)) found = inner;
            else if (Looks(_paths.AppDir)) found = _paths.AppDir;
            _serverTargetCache = found;
            _serverTargetCacheAt = DateTime.UtcNow;
            return found;
        }
    }

    public bool HasServer => !string.IsNullOrEmpty(ServerTarget);
    //End By leewheel

    /// <summary>exe 根目录里的客户端（含 Data 或 Ascension.exe）；没有就空串。</summary>
    public string ClientTarget
    {
        get
        {
            foreach (var dir in new[] { Path.Combine(_paths.AppDir, "Client"), _paths.AppDir })
            {
                if (!Directory.Exists(dir)) continue;
                if (Directory.Exists(Path.Combine(dir, "Data"))
                    || File.Exists(Path.Combine(dir, "Ascension.exe"))
                    || File.Exists(Path.Combine(dir, "Wow.exe"))) return dir;
            }
            return "";
        }
    }

    /// <summary>版本/历史/大包凭据等核心更新记录放在 Server\configs（无服务端时回落 exe 根目录 .coa-launcher）。</summary>
    public string StateDir => RecordDir(LauncherRoot, ServerTarget);

    /// <summary>解压临时目录（仍放在 exe 根目录的 .coa-launcher 下，避免几 GB 临时文件塞进 configs，换目录互不串缓存）。</summary>
    public string WorkRoot => Path.Combine(LauncherRoot, ".coa-launcher", "update-work");

    /// <summary>下载的 zip 缓存目录（与原版一致放在 exe 根目录 Update\&lt;tag&gt;\ 下，已下好校验通过就复用不重复下载）。</summary>
    public string DownloadCacheRoot => Path.Combine(LauncherRoot, "Update");

    public string HistoryFile => Path.Combine(StateDir, "update-history.json");

    //By leewheel 20261224 更新源固定 GitHub 官方 api.github.com 直连，拒绝任何第三方反代/代理链接（避免被劫持或返回陈旧缓存）
    private string ApiBase
    {
        get
        {
            var configured = (_config.GithubApi ?? "").Trim().TrimEnd('/');
            if (configured.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase)) return configured;
            return ReleaseUpdate.DefaultApi;
        }
    }

    // ---------------------------------------------------------------- 本地：当前版本与基线（严格对齐原版 release-baseline.cjs）
    private string ServerRootOrEmpty => HasServer ? ServerTarget : "";

    //By leewheel 20261227 读最近一条非基线安装记录（缓存按历史文件最后修改时间失效）
    private (string Version, string When) LastInstalledHistory()
    {
        try
        {
            var fi = new FileInfo(HistoryFile);
            if (!fi.Exists) return ("", "");
            lock (_lastHistoryGate)
            {
                if (fi.LastWriteTimeUtc != _lastHistoryWriteUtc)
                {
                    var last = ReadHistory().LastOrDefault(h =>
                        !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase) && IntDate(h.Version) > 0);
                    _lastHistoryWriteUtc = fi.LastWriteTimeUtc;
                    _lastHistoryVersion = last?.Version ?? "";
                    _lastHistoryWhen = last?.When ?? "";
                }
                return (_lastHistoryVersion, _lastHistoryWhen);
            }
        }
        catch { return ("", ""); }
    }

    //By leewheel 20261227 把日期压成版本号：沿用原声明前缀（如 coa-publish-），只替换日期部分
    private static string VersionWithDate(string declaredId, int date)
    {
        var compact = date.ToString(CultureInfo.InvariantCulture);
        var raw = (declaredId ?? "").Trim();
        var m = Regex.Match(raw, @"^(.*?)(20\d{6})");
        var prefix = m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "coa-publish-";
        return prefix + compact;
    }
    //End By leewheel

    public RepackRelease ReadRepack()
    {
        // 只读 exe 根目录下模拟器的版本声明，绝不回退去读启动器目录或别处（避免拷目录后串版本）
        var baseDir = HasServer ? ServerTarget : "";
        var node = string.IsNullOrEmpty(baseDir) ? null : JsonUtil.ReadNode(Path.Combine(baseDir, "RELEASE.json"));
        var repackNode = string.IsNullOrEmpty(baseDir) ? null : JsonUtil.ReadNode(Path.Combine(baseDir, "Settings", "repack.json"));
        var info = new RepackRelease
        {
            CoreVersion = !string.IsNullOrEmpty(baseDir) ? RepackSettings.Load(baseDir).CoreVersion : "",
        };
        if (node is JsonObject o)
        {
            info.ReleaseId = o["releaseId"]?.GetValue<string>() ?? "";
            info.ReleaseDate = o["releaseDate"]?.GetValue<string>() ?? "";
            info.ForceMinVersion = o["forceMinVersion"]?.GetValue<string>() ?? "";
            info.ForceReason = o["forceReason"]?.GetValue<string>() ?? "";
            info.Core = o["core"]?.GetValue<string>() ?? "";
        }
        // 没有 RELEASE.json 时，读 Settings\repack.json 的 release / releaseId（原版 inspectRepack 同源），coreVersion 只在能解析日期时参考
        if (string.IsNullOrWhiteSpace(info.ReleaseId) && repackNode is JsonObject r)
        {
            info.ReleaseId = r["release"]?.GetValue<string>() ?? r["releaseId"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(info.ReleaseDate)) info.ReleaseDate = r["releaseDate"]?.GetValue<string>() ?? "";
        }

        //By leewheel 20261227 当前版本纠偏（实弹：核心已更新到 12-26，但 RELEASE.json 还是打包时的 12-15）：
        // 取「声明文件 / 本地更新记录 / 核心 exe 修改时间」三者里最新的日期作为实际当前版本，避免面板拿过期的静态声明当现状。
        if (!string.IsNullOrEmpty(baseDir))
        {
            var declaredId = info.ReleaseId;
            var bestDate = 0;
            var bestVersion = info.ReleaseId;
            var bestSource = "";
            void Consider(int date, string version, string source)
            {
                if (date > bestDate)
                {
                    bestDate = date;
                    bestVersion = version;
                    bestSource = source;
                }
            }

            var declaredDate = IntDate(info.ReleaseId);
            if (declaredDate == 0) declaredDate = IntDate(info.ReleaseDate);
            if (declaredDate > 0)
                Consider(declaredDate, string.IsNullOrWhiteSpace(info.ReleaseId) ? VersionWithDate("", declaredDate) : info.ReleaseId,
                    "RELEASE.json 版本声明（打包基线）");

            var (histVersion, histWhen) = LastInstalledHistory();
            var histDate = IntDate(histVersion);
            if (histDate > 0)
                Consider(histDate, histVersion, $"本地更新记录 {histVersion}（安装于 {histWhen}）");

            foreach (var exeName in new[] { "worldserver.exe", "authserver.exe" })
            {
                var exePath = Path.Combine(baseDir, exeName);
                if (!File.Exists(exePath)) continue;
                var stamp = File.GetLastWriteTime(exePath);
                if (stamp.Year < 2020 || stamp > DateTime.Now.AddDays(1)) continue;
                var d = int.Parse(stamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                Consider(d, VersionWithDate(declaredId, d), $"核心文件 {exeName} 修改时间 {stamp:yyyy-MM-dd HH:mm}");
            }

            if (bestDate > 0)
            {
                info.ReleaseId = bestVersion;
                info.ReleaseDate = $"{bestDate / 10000:0000}-{bestDate / 100 % 100:00}-{bestDate % 100:00}";
                info.VersionSource = bestSource;
            }
        }
        //End By leewheel
        return info;
    }

    public string LastRecordedVersion() => ReadHistory().LastOrDefault(h => !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase))?.Version ?? "";

    public string LocalVersion()
    {
        var r = ReadRepack();
        if (!string.IsNullOrWhiteSpace(r.ReleaseId)) return r.ReleaseId;
        var last = LastRecordedVersion();
        return last.Length > 0 ? last : "未标注";
    }

    private static int IntDate(string text)
    {
        var d = ReleaseUpdate.DateOf(text);
        return d != null && int.TryParse(d, out var n) ? n : 0;
    }

    public BaselineState ReadDiskRelease()
    {
        if (string.IsNullOrEmpty(ServerRootOrEmpty)) return new BaselineState();
        var release = JsonUtil.ReadNode(Path.Combine(ServerRootOrEmpty, "RELEASE.json")) as JsonObject;
        if (release != null)
        {
            var id = release["releaseId"]?.GetValue<string>() ?? "";
            var dt = release["releaseDate"]?.GetValue<string>() ?? "";
            var d = IntDate(id) != 0 ? IntDate(id) : IntDate(dt);
            if (d > 0) return new BaselineState { Version = string.IsNullOrWhiteSpace(id) ? dt : id, Date = d, Source = "RELEASE.json" };
        }
        var repack = JsonUtil.ReadNode(Path.Combine(ServerRootOrEmpty, "Settings", "repack.json")) as JsonObject;
        if (repack != null)
        {
            foreach (var key in new[] { "release", "releaseId", "coreVersion" })
            {
                var v = repack[key]?.GetValue<string>() ?? "";
                var d = IntDate(v);
                // 原版：repack.json 里 "9.9" 这类占位值解析不出 20YYMMDD 就不算数
                if (d > 0) return new BaselineState { Version = v, Date = d, Source = "repack.json(" + key + ")" };
            }
        }
        return new BaselineState();
    }

    private string BaselineFile => Path.Combine(StateDir, "baseline.json");
    private string BaseReceiptFile => Path.Combine(StateDir, "base-package.ok.json");

    //By leewheel 20261228 检测旧版启动器错拷：worldserver.exe 落到了 Server\server\ 下而没覆盖 Server\worldserver.exe
    public bool HasMisNestedServerCore()
    {
        if (string.IsNullOrEmpty(ServerTarget)) return false;
        return File.Exists(Path.Combine(ServerTarget, "server", "worldserver.exe"))
            || File.Exists(Path.Combine(ServerTarget, "server", "authserver.exe"));
    }

    private void WriteBaseReceipt(string tag, string asset, long size, string source)
    {
        try
        {
            Directory.CreateDirectory(StateDir);
            JsonUtil.WriteNode(BaseReceiptFile, new JsonObject
            {
                ["baseOk"] = true,
                ["tag"] = tag ?? "",
                ["asset"] = asset ?? "",
                ["assetSize"] = size,
                ["source"] = source ?? "",
                ["at"] = DateTime.UtcNow.ToString("o"),
            });
        }
        catch (Exception ex) { _log.Warn("写大包安装凭据失败：" + ex.Message); }
    }

    // 判定 12.27 兜底大包是否「真实装好过」：绝不认 Origin=baseline 的假补记，也绝不认模糊版本/同日兜底记录
    public bool HasBasePackageVerified()
    {
        if (string.IsNullOrEmpty(ServerTarget) || HasMisNestedServerCore()) return false;
        var receipt = JsonUtil.ReadNode(BaseReceiptFile) as JsonObject;
        if (receipt != null && receipt["baseOk"]?.GetValue<bool>() == true) return true;

        var realBase = ReadHistory().FirstOrDefault(h =>
            !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
            && ((!string.IsNullOrWhiteSpace(h.Tag) && string.Equals(h.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(h.Asset) && string.Equals(h.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase))));
        if (realBase == null) return false;
        WriteBaseReceipt(realBase.Tag, realBase.Asset, realBase.AssetSize, "legacy-history-verified");
        return true;
    }

    // 每次检查更新前自愈：发现错拷 Server\server 或大包只有假补记时，清理假历史并把错拷目录隔离到备份区（不直接删），
    // 让 BuildQueue 重新把 12.27 大包和受影响的后续增量包按正确顺序排进待装队列。
    private void ReconcileBasePackageState()
    {
        try
        {
            var misNested = HasMisNestedServerCore();
            if (misNested)
            {
                var history = ReadHistory();
                // 错拷发生时之后安装的增量包也可能只拷进了嵌套目录 / 写了假成功历史，一并撤掉非 baseline 更新记录让其重排
                var kept = history.Where(h => string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)).ToList();
                if (kept.Count != history.Count)
                {
                    WriteHistory(kept);
                    _log.Warn($"大包自愈：检测到 Server\\server\\worldserver.exe 错拷残留，已撤回 {history.Count - kept.Count} 条不可信的非基线安装记录，重排更新队列。");
                }
                // 只删除无效凭据：玩家装好大包后若旧版错拷目录 Server\server 残留未清，不能把真实安装凭据一并抹掉，
                // 否则每次检查更新都会重排大包、反复要求重下 1.58GB。
                try
                {
                    var receipt = JsonUtil.ReadNode(BaseReceiptFile) as JsonObject;
                    if (receipt == null || receipt["baseOk"]?.GetValue<bool>() != true)
                        if (File.Exists(BaseReceiptFile)) File.Delete(BaseReceiptFile);
                }
                catch { }
                var bfile = BaselineFile;
                try { if (File.Exists(bfile)) File.Delete(bfile); } catch { }   // 让 baseline 回到磁盘 RELEASE.json，后续包不被日期误过滤

                // 把错拷的 Server\server 目录挪到 Backups\misnested-quarantine（保留可回滚，绝不直接删玩家文件），否则 HasMisNestedServerCore 永远为真
                if (File.Exists(Path.Combine(ServerTarget, "worldserver.exe")))
                {
                    var badDir = Path.Combine(ServerTarget, "server");
                    var quarantineRoot = Path.Combine(LauncherRoot, "Backups", "misnested-quarantine", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    Directory.CreateDirectory(quarantineRoot);
                    try
                    {
                        Directory.Move(badDir, Path.Combine(quarantineRoot, "server"));
                        _log.Warn("大包自愈：已把错拷目录 Server\\server 挪到备份隔离区 " + quarantineRoot);
                    }
                    catch (Exception ex) { _log.Error("移动错拷目录失败：" + ex.Message); }
                }
            }
            else
            {
                // 清掉大包 baseline 假记录；若 HasBasePackageVerified 仍 false，顺带清掉大包同名假记录（BuildQueue 大包分支本身已忽略）
                var history = ReadHistory();
                var kept = history.Where(h => !(string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(h.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(h.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase)))).ToList();
                if (kept.Count != history.Count) WriteHistory(kept);
            }

            //By leewheel 20261228 越级安装污染自愈：玩家被旧版启动器跳过 12.27 大包直接装了 12.28 增量且失败时，
            // 历史里可能残留「无大包凭据却有 12.28 成功记录」。若此刻不撤回，装完 12.27 大包后 BuildQueue 会认为
            // 12.28 已装过而跳过它，导致文件/数据库版本错位。撤回非基线记录并清掉 baseline.json，让大包与后续增量按序重排。
            if (!HasBasePackageVerified())
            {
                var history = ReadHistory();
                var kept = PruneUnverifiedNonBaseHistory(history, false);
                if (kept.Count != history.Count)
                {
                    WriteHistory(kept);
                    _log.Warn($"大包自愈：未检测到 12.27 大包凭据，已撤回 {history.Count - kept.Count} 条越级安装的非基线记录，重排大包与后续增量。");
                }
                try { if (File.Exists(BaselineFile)) File.Delete(BaselineFile); } catch { }
            }
        }
        catch (Exception ex) { _log.Warn("大包状态自愈检查异常（已忽略，不影响继续）：" + ex.Message); }
    }

    // 未验证 12.27 大包凭据时，任何非基线安装记录都视为越级安装的污染记录，必须撤回让大包与后续增量按序重排
    public static List<UpdateHistoryEntry> PruneUnverifiedNonBaseHistory(IReadOnlyList<UpdateHistoryEntry> history, bool baseVerified)
        => baseVerified
            ? history.ToList()
            : history.Where(h => string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)).ToList();

    public BaselineState ReadBaseline()
    {
        if (JsonUtil.ReadNode(BaselineFile) is JsonObject saved)
        {
            var version = saved["version"]?.GetValue<string>() ?? "";
            var date = int.TryParse(saved["date"]?.ToString(), out var n) ? n : 0;
            if (date == 0) date = IntDate(version);
            if (date > 0 || version.Length > 0)
                return new BaselineState { Version = version, Date = date, At = saved["at"]?.GetValue<string>() ?? "", Source = "baseline.json" };
        }
        return ReadDiskRelease();
    }

    //By leewheel 20261224 原版 reconcile：磁盘事实为准。baseline.json 高于磁盘时回落（允许回落），并摘除晚于磁盘的 origin=baseline 补记
    public bool ReconcileBaseline()
    {
        var disk = ReadDiskRelease();
        if (disk.Date == 0) return false;
        var changed = false;
        var savedNode = JsonUtil.ReadNode(BaselineFile) as JsonObject;
        if (savedNode != null)
        {
            var savedVersion = savedNode["version"]?.GetValue<string>() ?? "";
            var savedDate = int.TryParse(savedNode["date"]?.ToString(), out var n) ? n : IntDate(savedVersion);
            if (savedDate > disk.Date)
            {
                JsonUtil.WriteNode(BaselineFile, new JsonObject { ["version"] = disk.Version, ["date"] = disk.Date, ["at"] = DateTime.UtcNow.ToString("o") });
                _log.Info($"基线对齐：baseline.json ({savedVersion}/{savedDate}) 高于磁盘声明 ({disk.Version}/{disk.Date})，按磁盘重写。");
                changed = true;
            }
        }
        var history = ReadHistory();
        var kept = history.Where(item =>
        {
            if (!string.Equals(item.Origin, "baseline", StringComparison.OrdinalIgnoreCase)) return true;
            //By leewheel 20261228 兜底大包永不属于「整合包自带」，清掉历史被误补记的 baseline 假记录
            if (string.Equals(item.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase)) return false;
            var stamp = Math.Max(IntDate(item.Version), IntDate(item.At));
            return !(stamp > disk.Date);
        }).ToList();
        if (kept.Count != history.Count)
        {
            WriteHistory(kept);
            _log.Info($"基线对齐：移除 {history.Count - kept.Count} 条晚于磁盘版本的整合包自带补记。");
            changed = true;
        }
        return changed;
    }

    // 只前进不后退：写入基线（整轮更新成功后推进）
    public void WriteBaselineAdvance(string version)
    {
        var date = IntDate(version);
        if (date == 0) return;
        var current = ReadBaseline();
        if (current.Date > 0 && date < current.Date) return;
        JsonUtil.WriteNode(BaselineFile, new JsonObject { ["version"] = version, ["date"] = date, ["at"] = DateTime.UtcNow.ToString("o") });
    }

    public List<string> IgnoredReleases()
    {
        return (_settings.IgnoredReleases ?? new List<string>()).ToList();
    }

    public void IgnoreRelease(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return;
        var list = IgnoredReleases();
        if (!list.Contains(version, StringComparer.Ordinal)) list.Add(version);
        if (list.Count > 30) list = list.Skip(list.Count - 30).ToList();
        _settings.IgnoredReleases = list;
        SaveConfigCallback?.Invoke(_settings);
    }

    //By leewheel 20261224 保存启动器配置的回调（AppServices 注入）
    public Action<LauncherSettings> SaveConfigCallback { get; set; }

    public List<UpdateHistoryEntry> ReadHistory()
    {
        try
        {
            var text = File.Exists(HistoryFile) ? File.ReadAllText(HistoryFile, Encoding.UTF8).TrimStart('\uFEFF') : "";
            if (string.IsNullOrWhiteSpace(text)) return new List<UpdateHistoryEntry>();
            var node = JsonNode.Parse(text, null, new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            return node is JsonArray array
                ? array.OfType<JsonObject>().Select(o =>
                {
                    //By leewheel 20261224 兼容原版 files:{server,client} 嵌套结构，原版装的记录也能正确显示文件数
                    var files = o["files"] as JsonObject;
                    var sf = int.TryParse(o["serverFiles"]?.ToString(), out var v1) ? v1
                        : (int.TryParse(files?["server"]?.ToString(), out var v2) ? v2 : 0);
                    var cf = int.TryParse(o["clientFiles"]?.ToString(), out var w1) ? w1
                        : (int.TryParse(files?["client"]?.ToString(), out var w2) ? w2 : 0);
                    var assetSize = long.TryParse(o["assetSize"]?.ToString(), out var size) ? size : 0;
                    var assetKey = o["assetKey"]?.GetValue<string>() ?? "";
                    var assetName = o["asset"]?.GetValue<string>() ?? "";
                    if (assetKey.Length == 0 && assetName.Length > 0 && assetSize > 0) assetKey = $"{assetName}|{assetSize}|";
                    return new UpdateHistoryEntry
                    {
                        Version = o["version"]?.GetValue<string>() ?? "",
                        Tag = o["tag"]?.GetValue<string>() ?? "",
                        Asset = assetName,
                        AssetSize = assetSize,
                        AssetKey = assetKey,
                        Origin = o["origin"]?.GetValue<string>() ?? "update",
                        At = o["at"]?.GetValue<string>() ?? "",
                        ServerFiles = sf,
                        ClientFiles = cf,
                    };
                }).ToList()
                : new List<UpdateHistoryEntry>();
        }
        catch (Exception ex)
        {
            _log.Error("读更新历史失败：" + ex.Message);
            return new List<UpdateHistoryEntry>();
        }
    }

    //By leewheel 20261224 返回实际写入的 At 时间戳，供 rollback.json 共用同一个值（原版回滚撤记录匹配根因修复）
    private string AppendHistory(UpdateHistoryEntry entry)
    {
        var list = ReadHistory();
        if (string.IsNullOrWhiteSpace(entry.At)) entry.At = DateTime.UtcNow.ToString("o");
        list.Add(entry);
        if (list.Count > 200) list = list.Skip(list.Count - 200).ToList();
        WriteHistory(list);
        return entry.At;
    }

    private List<ReleaseInfo> DropIgnored(List<ReleaseInfo> list)
    {
        var ignored = new HashSet<string>(IgnoredReleases(), StringComparer.OrdinalIgnoreCase);
        return ignored.Count == 0 ? list : list.Where(r => !ignored.Contains(r.Version)).ToList();
    }

    // 原版 baselineCovered：被基线覆盖但 history 还没记的补丁，补记成 origin=baseline（不动正在安装时的并发记录）
    private void RecordBaselineCovered(List<ReleaseInfo> releases, string baselineVersion)
    {
        var baseDate = IntDate(baselineVersion);
        if (baseDate == 0) return;
        var history = ReadHistory();
        var doneKeys = new HashSet<string>(history.Where(h => h.AssetKey.Length > 0).Select(h => h.AssetKey), StringComparer.OrdinalIgnoreCase);
        var doneVersions = new HashSet<string>(history.Where(h => h.Version.Length > 0).Select(h => h.Version), StringComparer.OrdinalIgnoreCase);
        var doneDates = new HashSet<string>(history.Select(h => IntDate(h.Version)).Where(d => d > 0).Select(d => d.ToString()), StringComparer.Ordinal);
        var added = new List<UpdateHistoryEntry>();
        foreach (var r in releases)
        {
            if (!r.HasZip || r.Version.Length == 0 || IsBasePackage(r)) continue; // 大包永不参与基线自带补记
            var patchDate = IntDate(r.Version) != 0 ? IntDate(r.Version) : IntDate(r.PublishedAt);
            if (patchDate <= 0 || patchDate >= baseDate) continue;
            //By leewheel 20261224 基线补记只针对带 tag 或同日且晚于资产上传的记录，不拿粗糙日期吞掉后发的包
            if (doneKeys.Contains(r.AssetKey) || doneVersions.Contains(r.Version) || doneVersions.Contains(r.Tag)) continue;
            added.Add(new UpdateHistoryEntry { Version = r.Version, Tag = r.Tag, Asset = r.AssetName, AssetSize = r.AssetSize, AssetKey = r.AssetKey, Origin = "baseline", At = DateTime.UtcNow.ToString("o") });
        }
        if (added.Count > 0)
        {
            history.AddRange(added);
            WriteHistory(history);
            _log.Info($"基线补记：{added.Count} 个早于基线的补丁已记为整合包自带（origin=baseline）。");
        }
    }

    // ---------------------------------------------------------------- 远端：查 GitHub
    public async Task<List<ReleaseInfo>> ListReleasesAsync(int perPage = 100, CancellationToken token = default)
    {
        var url = $"{ApiBase}?per_page={Math.Clamp(perPage, 1, 100)}&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        _log.Info("检查更新：" + url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        using var response = await Http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub 返回 {(int)response.StatusCode}"
                + ((int)response.StatusCode == 403 ? "（可能是访问频率限制，请稍后再试）" : ""));
        var text = await response.Content.ReadAsStringAsync(token);
        var array = JsonNode.Parse(text) as JsonArray ?? new JsonArray();
        var list = new List<ReleaseInfo>();
        foreach (var item in array.OfType<JsonObject>())
        {
            if (item["draft"]?.GetValue<bool>() == true) continue;
            if (item["prerelease"]?.GetValue<bool>() == true) continue;
            var assets = new List<(string name, long size, string url, string digest, string updatedAt)>();
            foreach (var asset in item["assets"]?.AsArray()?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                assets.Add((asset["name"]?.GetValue<string>() ?? "", long.TryParse(asset["size"]?.ToString(), out var s) ? s : 0,
                            asset["browser_download_url"]?.GetValue<string>() ?? "", asset["digest"]?.GetValue<string>() ?? "",
                            asset["updated_at"]?.GetValue<string>() ?? ""));
            var tag = item["tag_name"]?.GetValue<string>() ?? "";
            var name = item["name"]?.GetValue<string>() ?? tag;
            var pick = assets.FirstOrDefault(a => Regex.IsMatch(a.name, @"^coa-?update.*\.zip$", RegexOptions.IgnoreCase));
            if (string.IsNullOrEmpty(pick.name)) pick = assets.FirstOrDefault(a => a.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            var release = new ReleaseInfo
            {
                Tag = tag,
                Name = name,
                Notes = (item["body"]?.GetValue<string>() ?? ""),
                PublishedAt = item["published_at"]?.GetValue<string>() ?? "",
                HtmlUrl = item["html_url"]?.GetValue<string>() ?? "",
                AssetName = pick.name ?? "",
                AssetUrl = pick.url ?? "",
                AssetSize = pick.size,
                AssetDigest = pick.digest ?? "",
                AssetUpdatedAt = pick.updatedAt ?? "",
            };
            release.Version = VersionOf(release);
            release.Coverage = CoverageOf(release);
            list.Add(release);
        }
        return list;
    }

    private static string VersionOf(ReleaseInfo release)
    {
        var candidates = new List<string> { release.Tag, release.Name, release.AssetName };
        candidates = candidates.Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).ToList();
        foreach (var text in candidates)
        {
            var clean = Regex.Replace(text, @"\.zip$", "", RegexOptions.IgnoreCase);
            if (ReleaseUpdate.DateOf(clean) != null) return ReleaseUpdate.NormalizeVersion(clean);
        }
        var fallback = candidates.FirstOrDefault() ?? "";
        var stamp = ReleaseUpdate.DateOf(release.PublishedAt);
        return fallback.Length > 0 && stamp != null ? $"{fallback}-{stamp}" : fallback;
    }

    private static int CoverageOf(ReleaseInfo release)
    {
        var m = Regex.Match(release.Notes ?? "", @"(?:累计基线|cumulative)\s*[:：=]\s*(20\d{2})[.\-_/]?(\d{1,2})[.\-_/]?(\d{1,2})", RegexOptions.IgnoreCase);
        if (m.Success) return int.Parse($"{m.Groups[1].Value}{int.Parse(m.Groups[2].Value):00}{int.Parse(m.Groups[3].Value):00}");
        if (Regex.IsMatch(release.AssetName ?? "", @"(^|[-_.])full([-_.]|$)", RegexOptions.IgnoreCase)) return 1;
        return 0;
    }

    // ---------------------------------------------------------------- 组装状态
    public async Task<ReleaseStatus> CheckAsync(CancellationToken token = default)
    {
        ReconcileBaseline();
        EnsureRecordsMigrated();
        ReconcileBasePackageState();
        var status = new ReleaseStatus { Repack = ReadRepack() };
        var baseline = ReadBaseline();
        status.InstalledRecorded = LastRecordedVersion();
        status.Current = !string.IsNullOrWhiteSpace(status.Repack.ReleaseId) ? status.Repack.ReleaseId : (status.InstalledRecorded.Length > 0 ? status.InstalledRecorded : "未标注");
        var relFile = Path.Combine(ServerTarget, "RELEASE.json");
        var versionSource = !string.IsNullOrWhiteSpace(status.Repack.VersionSource)
            ? status.Repack.VersionSource
            : (status.Repack.ReleaseId.Length > 0 ? relFile : "本地更新记录最后一条");
        status.CurrentSourceText = versionSource;
        status.BaselineText = baseline.Describe;
        status.History = ReadHistory();
        status.IgnoredVersions = IgnoredReleases();
        status.BotsVersion = ReadBotsVersion();
        if (!HasServer)
            status.Error = "这个目录里只有启动器，没有模拟器（找不到 Server\\worldserver.exe 或 configs）：版本状态未知，只列远端发布，请把启动器放回整合包根目录再更新。";

        try
        {
            var releases = await ListReleasesAsync(100, token);
            //By leewheel 20261227 线上发布按版本日期从新到旧排（同日再按资产上传时间），不再依赖 GitHub 接口返回顺序，
            // 避免「最新（GitHub）」拿到的不是日期最新的那一版（实弹：当前 12-26，却被更早的 12-16 当成最新来要求更新）
            releases = releases
                .OrderByDescending(r => IntDate(r.Version) != 0 ? IntDate(r.Version) : IntDate(r.PublishedAt))
                .ThenByDescending(r => ParseTime(r.PublishedAt) ?? DateTime.MinValue)
                .ToList();
            status.Releases = releases.Take(10).ToList();
            status.Latest = releases.FirstOrDefault();
            if (releases.Count > 0 && baseline.Date > 0 && ActiveInstallCount == 0)
            {
                RecordBaselineCovered(releases, baseline.Version);
                status.History = ReadHistory();
            }
            // 与原版 pendingReleases 口径：有基线日期传基线版本，没有可信基线传空字符串（退回 current 比较，同日不跳过）
            status.Pending = DropIgnored(BuildQueue(releases, status.History, baseline.Date > 0 ? baseline.Version : "", status.Current,
                basePackageVerified: HasBasePackageVerified()));
            _log.Info($"更新判断：当前 {status.Current}，基线 {baseline.Version}({baseline.Source}/{baseline.Date})，已装记录 {status.History.Count} 条 → "
                + (status.Pending.Count == 0 ? "已是最新" : "待装 " + string.Join("、", status.Pending.Select(r => r.Version))));

            //By leewheel 20261224 判定依据透明展示：当前版本读自哪个文件、基线是什么、线上包是哪天几点传的、为什么装过/没装过
            var lastRec = status.History.LastOrDefault(h => !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase));
            status.BasisText = string.Join("\n", new[]
            {
                "模拟器目录：" + (HasServer ? ServerTarget : "未找到（只检查启动器 exe 同级的 Server 目录）"),
                $"当前实际版本：{status.Current}（来源：{versionSource}）",
                $"整合包声明基线：{status.BaselineText}（仅代表整合包打包时的初始声明，用于计算哪些线上补丁已包含，不代表当前实际版本）；历史安装记录 {status.History.Count} 条，最后一条非基线记录：{(lastRec != null ? $"{lastRec.Version}（{lastRec.When}，{lastRec.Asset}）" : "无")}",
                $"12.27 基础大包凭据：{(status.Pending.Any(IsBasePackage) ? "未验证（待装队列含 1.58GB 基线大包）" : "已验证（不再要求重装基线大包）")}（{BaseReceiptFile}）",
                status.Latest != null
                    ? $"线上最新：{status.Latest.Tag} / 包 {status.Latest.AssetName}（{status.Latest.SizeText}，资产上传时间 {FormatLocalTime(status.Latest.AssetUpdatedAt)}）"
                    : "线上最新：未能读取",
                //By leewheel 20261227 明确告知：当前实际版本比线上发布更新时不回退、不进待装队列
                (status.Latest != null && status.Latest.Version.Length > 0 && status.Current.Length > 0
                    && ReleaseUpdate.CompareVersions(status.Latest.Version, status.Current) < 0
                        ? $"版本比较：当前实际版本 {status.Current} 高于线上最新发布 {status.Latest.Version}，不回退、不提示降级更新。"
                        : ""),
                "判定规则：只读上面这个模拟器目录的版本声明与 Server\\configs 下的更新记录（历史、基线、大包凭据，老 .coa-launcher 记录会自动迁入）；Tag/版本号/同名包安装时间晚于资产上传时间即判已装；比当前实际版本更旧的线上包一律不进待装队列。",
            }.Where(line => !string.IsNullOrEmpty(line)));
        }
        catch (Exception ex)
        {
            status.Error = ex.Message;
            _log.Error("检查更新失败：" + ex.Message);
        }

        //By leewheel 20261227 老大定规：不再限制更新，不更新也一直可以玩。
        // 更新页不再做强制更新判断，也不再请求远端 force-update.json；下限与理由全部置空，保留字段只为兼容旧数据绑定。
        status.ForceMinVersion = "";
        status.NeedsForce = false;
        status.ForceReason = "";
        _log.Info("强制更新限制已关闭：不再判断最低版本，更新完全自愿");
        return status;
    }

    //By leewheel 20261224 待装队列：旧 → 新。
    // 判定「装过」铁律（解决老大两条实弹：①已装过的又提示可更新 ②拷到没更新的目录反而报已最新）：
    //   a) Tag 精确相等（COA-UPDATE-yyyyMMddHHmm 精确到分钟）→ 装过；
    //   b) Version 规范化后相等或等于远端 Tag → 装过；
    //   c) 资产文件名相同：大小一致（或历史未记大小但安装时间晚于资产最后上传时间）→ 装过；
    //   d) 纯老记录（无 tag、资产名也不同）：只有「安装时间晚于远端资产最后上传时间」且同日才兜底算装过，
    //      绝不再用「同一天日期相等就算装过」把同一天后来新发/重传的包误杀成已最新。
    //By leewheel 20261228 转发到 ReleaseUpdate 的大包/累积包判定（BuildQueue 在 UpdateService 内）
    private static bool IsBasePackage(ReleaseInfo release) => ReleaseUpdate.IsBasePackage(release);
    private static bool IsCumulativeSinceBase(ReleaseInfo release) => ReleaseUpdate.IsCumulativeSinceBase(release);

    public static List<ReleaseInfo> BuildQueue(List<ReleaseInfo> releases, List<UpdateHistoryEntry> history, string baseline, string current, bool respectCoverage = true, bool ignoreHistory = false, bool basePackageVerified = false)
    {
        static DateTime? ParseIso(string s) =>
            DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt) ? dt.ToUniversalTime() : null;

        bool Done(ReleaseInfo release, string patchDate)
        {
            if (ignoreHistory) return false;
            if (IsBasePackage(release))
            {
                //By leewheel 20261228 与 HasBasePackageVerified() 口径统一：
                // 本地 zip / 在线安装成功后写下的 base-package.ok.json 凭据同样算「大包已装」；
                // 否则玩家用本地 zip 装完 12.27 大包后，待装队列仍会反复要求重下 1.58GB 基线包。
                if (basePackageVerified) return true;
                // 大包只认「非 baseline 补记 + 精确 Tag 或精确资产名」，不走 Version 模糊匹配与同日兜底
                foreach (var item in history)
                {
                    if (string.Equals(item.Origin, "baseline", StringComparison.OrdinalIgnoreCase)) continue;
                    var tagMatch = !string.IsNullOrWhiteSpace(item.Tag) && string.Equals(item.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase);
                    var assetMatch = !string.IsNullOrWhiteSpace(item.Asset) && string.Equals(item.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase);
                    if (!tagMatch && !assetMatch) continue;
                    var assetUpBase = ParseIso(release.AssetUpdatedAt);
                    var installedAtBase = ParseIso(item.At);
                    if (assetUpBase != null && installedAtBase != null && assetUpBase.Value > installedAtBase.Value.AddMinutes(2)
                        && item.AssetSize > 0 && item.AssetSize != release.AssetSize)
                        continue;
                    return true;
                }
                return false;
            }
            var assetUploadedAt = ParseIso(release.AssetUpdatedAt);
            foreach (var item in history)
            {
                // a) Tag 精确匹配（排除本地包占位 tag）
                if (!string.IsNullOrWhiteSpace(item.Tag) && !string.Equals(item.Tag, "local", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.Tag, release.Tag, StringComparison.OrdinalIgnoreCase))
                {
                    // 同 tag 但资产后来覆盖重传（远端资产上传时间晚于安装时间，且大小/指纹明显不同）才提示重装
                    var installedAt = ParseIso(item.At);
                    if (assetUploadedAt != null && installedAt != null && assetUploadedAt.Value > installedAt.Value.AddMinutes(2)
                        && item.AssetSize > 0 && item.AssetSize != release.AssetSize)
                        continue;
                    return true;
                }
                // b) Version 精确匹配
                var itemVer = ReleaseUpdate.NormalizeVersion(item.Version);
                var relVer = ReleaseUpdate.NormalizeVersion(release.Version);
                if (!string.IsNullOrWhiteSpace(itemVer) && itemVer.Length >= 6
                    && (string.Equals(itemVer, relVer, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Version?.Trim(), release.Tag, StringComparison.OrdinalIgnoreCase)))
                    return true;

                // c) 资产文件名相同
                if (!string.IsNullOrWhiteSpace(item.Asset) && !string.IsNullOrWhiteSpace(release.AssetName)
                    && string.Equals(item.Asset.Trim(), release.AssetName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    if (item.AssetSize > 0 && item.AssetSize == release.AssetSize) return true;
                    var installedAt = ParseIso(item.At);
                    if (assetUploadedAt == null || installedAt == null) return true;   // 无精确时间信息时同名即视为同一份包
                    if (installedAt.Value >= assetUploadedAt.Value.AddMinutes(-2)) return true; // 安装时间晚于该资产最后一次上传 → 装的就是这份
                    // 安装早于资产最后一次上传 → 同名资产之后被覆盖重传过，继续往下让其它条件决定
                }

                // d) 纯老记录最后兜底（仅限无 tag 且无资产名的纯老记录，且同日 + 安装时间晚于资产最后上传时间；
                //    有 tag 或资产名的记录绝不走同日猜测，避免同日不同分钟的 tag（如大包 COA-UPDATE-202612280709 与当日增量）互相误吞）
                if (string.IsNullOrWhiteSpace(item.AssetKey) && string.IsNullOrWhiteSpace(item.Tag) && string.IsNullOrWhiteSpace(item.Asset)
                    && !string.IsNullOrEmpty(patchDate) && IntDateStr(item.Version) == patchDate)
                {
                    var installedAt = ParseIso(item.At);
                    if (assetUploadedAt == null || (installedAt != null && installedAt.Value >= assetUploadedAt.Value.AddMinutes(-2)))
                        return true;
                }
            }
            return false;
        }

        static string IntDateStr(string text) => ReleaseUpdate.DateOf(text) ?? "";

        static string DateOfRelease(ReleaseInfo release) =>
            ReleaseUpdate.DateOf(release.Version) ?? ReleaseUpdate.DateOf(release.AssetName) ?? ReleaseUpdate.DateOf(release.PublishedAt);

        var baseDate = ReleaseUpdate.DateOf(baseline);
        var currentDate = string.IsNullOrWhiteSpace(current) ? null : ReleaseUpdate.DateOf(current);

        var ordered = releases
            .Select((release, index) => (release, index))
            .Where(pair =>
            {
                var release = pair.release;
                var patchDate = DateOfRelease(release);
                if (string.IsNullOrWhiteSpace(release.Version)) return false;   // 没有版本号无从比较
                if (Done(release, patchDate)) return false;                     // 装过了
                if (!release.HasZip) return false;                              // 没有 zip 无从安装
                //By leewheel 20261228 兜底大包规则（老大定）：没装过大包必先装大包，再装后续增量包。
                // 大包是否待装只看 Done(装过没有)，不受 baseline/current 日期比较过滤，保证不被“日期较旧”误跳过。
                if (IsBasePackage(release)) return true;
                //End By leewheel
                if (baseDate != null && patchDate != null && string.CompareOrdinal(patchDate, baseDate) < 0) return false; // 整合包已自带
                //By leewheel 20261227 实弹：当前实际版本已经是 2026.12.26，线上最新发布却是更早的 2026.12.16，旧逻辑只在「没有基线」时才和当前版本比，
                // 有基线时只按基线过滤，于是把比当前版本更旧的包又塞进待装队列，界面提示「发现 1 个更新包待安装」，等于要求玩家往低版本更新。
                // 修复：无论有没有基线，只要线上包的日期严格早于当前实际版本日期，一律不进待装队列；同一天发布的仍允许（重传修复包当日可重装）。
                if (!string.IsNullOrWhiteSpace(current))
                {
                    if (currentDate != null && patchDate != null)
                    {
                        if (string.CompareOrdinal(patchDate, currentDate) < 0) return false;
                    }
                    else if (currentDate == null && patchDate == null && ReleaseUpdate.CompareVersions(release.Version, current) <= 0)
                    {
                        return false;
                    }
                }
                //End By leewheel
                return true;
            })
            //By leewheel 20261228 兜底大包永远排最前；其余增量包按发布时间旧 → 新（同刻按 GitHub 返回顺序反排）
            .OrderByDescending(pair => IsBasePackage(pair.release))
            .ThenBy(pair => ParseTime(pair.release.PublishedAt) ?? DateTime.MinValue)
            .ThenByDescending(pair => pair.index)
            .ToList();

        //By leewheel 20261214 累积包裁剪：取“最靠后”那个带覆盖声明的包，只砍它**前面**、且被它涵盖的补丁；
        // 它自己必须留在队列里（之前把累积包自己一起砍掉，空目录就误报“已是最新”）。
        var coverAt = -1;
        if (respectCoverage)
            for (var i = ordered.Count - 1; i >= 0; i--)
                if (ordered[i].release.Coverage > 0 || IsCumulativeSinceBase(ordered[i].release)) { coverAt = i; break; }
        if (respectCoverage && coverAt > 0)
        {
            var cover = ordered[coverAt].release.Coverage;
            var sinceBase = IsCumulativeSinceBase(ordered[coverAt].release);
            var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < coverAt; i++)
            {
                var release = ordered[i].release;
                if (IsBasePackage(release)) continue; // 兜底大包永不参与覆盖裁剪
                if (sinceBase) { drop.Add(release.Version); continue; } // 已包含 12.28 起全部改动的累积包：跳过更早的非大包补丁
                if (cover == 1) { drop.Add(release.Version); continue; }
                var patchDate = DateOfRelease(release);
                if (patchDate != null && string.CompareOrdinal(patchDate, cover.ToString(CultureInfo.InvariantCulture)) >= 0)
                    drop.Add(release.Version);
            }
            if (drop.Count > 0) ordered = ordered.Where(pair => !drop.Contains(pair.release.Version)).ToList();
        }

        return ordered.Take(30).Select(pair => pair.release).ToList();
    }

    //By leewheel 20261214 GitHub 的 published_at（ISO8601）→ DateTime，解析失败返回 null
    private static DateTime? ParseTime(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private static string FormatLocalTime(string iso) =>
        ParseTime(iso) is { } dt ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "未知";

    //By leewheel 20261224 强制更新队列（原版 queueUpTo 语义）：
    // 目标那一版一定重装；目标之前的只补没装过的；比目标新的不装；不点名目标（装最新）时启用累积包覆盖裁剪
    public List<ReleaseInfo> BuildForceQueue(List<ReleaseInfo> releases, string targetVersion)
    {
        var history = ReadHistory();
        targetVersion = (targetVersion ?? "").Trim();
        var all = BuildQueue(releases, new List<UpdateHistoryEntry>(), "", "", respectCoverage: string.IsNullOrEmpty(targetVersion), ignoreHistory: true)
            .OrderByDescending(r => IsBasePackage(r))
            .ThenBy(r => ParseTime(r.PublishedAt) ?? DateTime.MinValue).ToList();
        if (all.Count == 0) return all;
        var target = targetVersion.Length > 0 ? all.FirstOrDefault(r => r.Version == targetVersion) : all[all.Count - 1];
        if (target == null) return new List<ReleaseInfo>();
        var targetDate = ReleaseUpdate.DateOf(target.PublishedAt) ?? ReleaseUpdate.DateOf(target.Version);
        var keep = all.Where(r =>
        {
            var date = ReleaseUpdate.DateOf(r.PublishedAt) ?? ReleaseUpdate.DateOf(r.Version);
            if (targetDate != null && date != null && string.CompareOrdinal(date, targetDate) > 0) return false;
            if (string.Equals(r.Version, target.Version, StringComparison.Ordinal)) return true;
            return !BuildQueue(new List<ReleaseInfo> { r }, history, "", "", false).Any(x => x.Version == r.Version);
        }).ToList();
        return keep;
    }

    private string ReadBotsVersion()
    {
        foreach (var relative in new[] { @"CoA-Bots\release.json", "release.json" })
        {
            var node = JsonUtil.ReadNode(Path.Combine(HasServer ? ServerTarget : LauncherRoot, relative));
            if (node is JsonObject o)
            {
                var version = o["version"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(version)) return version;
            }
        }
        return "";
    }

    // ---------------------------------------------------------------- 安装待装队列
    //By leewheel 20261228 铁律门禁：任何在线更新入口（全部安装 / 单包「安装所选版本」/ 修复重装）只要含非大包更新，
    // 而本机没有 12.27 大包真实安装凭据，强制把线上 12.27 大包插到队列第一位；拉不到大包信息直接抛错拒绝装增量。
    private async Task<List<ReleaseInfo>> EnforceBasePackageFirstAsync(IReadOnlyList<ReleaseInfo> queue, Action<string> notify, CancellationToken token)
    {
        var clean = queue.Where(r => r != null && r.HasZip)
            .GroupBy(r => (r.Tag ?? "") + "|" + (r.AssetName ?? ""), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToList();

        if (clean.Count(r => !IsBasePackage(r)) > 0 && !HasBasePackageVerified())
        {
            var releases = await ListReleasesAsync(100, token).ConfigureAwait(false);
            var baseRel = releases.FirstOrDefault(IsBasePackage);
            if (baseRel == null)
                throw new InvalidOperationException(
                    "检测到本机尚未成功安装 12.27 基础大包。为防止文件与数据库版本错位，必须先装基础大包再装后续增量包；\n" +
                    "但当前未能从 GitHub 获取 12.27 基础大包（" + ReleaseUpdate.BaseAssetName + "）的下载信息，已中止本次增量安装。请检查网络后重试。");
            clean.RemoveAll(IsBasePackage);
            clean.Insert(0, baseRel);
            _log.Info("大包门禁：未检测到 12.27 大包真实安装凭据，已强制将基础大包排在队列首位（共 " + clean.Count + " 个包）");
            notify?.Invoke("检测到尚未安装 12.27 基础大包，将先自动下载安装基础大包（约 1.58 GB），再接着安装所选更新…");
        }

        // LINQ OrderByDescending 是稳定排序：大包提到最前，其余非大包保持原有先后顺序不变
        return clean.OrderByDescending(IsBasePackage).ToList();
    }

    public async Task<string> InstallQueueAsync(IReadOnlyList<ReleaseInfo> queue,
        IProgress<(string message, double percent)> progress, CancellationToken token)
    {
        if (queue == null || queue.Count == 0) return "已经是最新的，没有需要安装的更新包。";
        //By leewheel 20261214 只往 exe 根目录这棵树里装；别处没有模拟器就直接拒绝，不许乱写外部绝对路径
        if (!HasServer)
            throw new InvalidOperationException("这个目录里只有启动器，没有模拟器（找不到 Server\\worldserver.exe 或 configs），更新包没地方装。请把启动器放到整合包根目录再更新。");
        //By leewheel 20261228 铁律：安装前先自愈错拷状态；未装好大包的任何增量队列都强制先插 12.27 大包
        EnsureRecordsMigrated();
        ReconcileBasePackageState();
        queue = await EnforceBasePackageFirstAsync(queue, msg => progress?.Report((msg, 0)), token).ConfigureAwait(false);
        EnsureServerNotRunning("安装更新");
        Interlocked.Increment(ref ActiveInstallCount);
        try
        {
        Directory.CreateDirectory(WorkRoot);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var installed = new List<string>();
        var sqlNotes = new List<string>();

        for (var index = 0; index < queue.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var release = queue[index];
            var slot = (index, queue.Count);
            progress?.Report(($"正在下载 {release.Version}（{index + 1}/{queue.Count}）", index * 100.0 / queue.Count));

            //By leewheel 20261224 下载缓存放 exe 根目录 Update\<tag>\<资产名>：已下载且大小/SHA256 匹配的直接复用不重复下载
            var zipDir = Path.Combine(DownloadCacheRoot, Sanitize(release.Tag.Length > 0 ? release.Tag : release.Version));
            Directory.CreateDirectory(zipDir);
            var zip = Path.Combine(zipDir, Sanitize(release.AssetName));
            await EnsureZipDownloadedAsync(release, zip, message => progress?.Report((message, index * 100.0 / queue.Count)), token);

            var basePct = index * 100.0 / queue.Count;
            var span = 100.0 / queue.Count;
            var temp = Path.Combine(WorkRoot, "extract", $"{stamp}-{index}");
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            await ExtractWithProgressAsync(zip, temp, progress, token, basePct + span * 0.05, basePct + span * 0.45).ConfigureAwait(false);

            var layout = ResolveLayout(temp, _config.ClientExecutable);
            if (layout.Tasks.Count == 0)
                throw new InvalidOperationException($"更新包 {release.Version} 里找不到服务端或客户端内容。");
            var backup = Path.Combine(BackupRoot, $"{stamp}-{index}");
            var (serverFiles, clientFiles, sqlNote) = await ApplyLayoutAsync(layout, backup, token, progress,
                basePct + span * 0.45, basePct + span * 0.97, release.Version, "在线更新").ConfigureAwait(false);

            // SQL 导入与表结构核对全部通过后才写历史与推进基线；SQL 失败已在上面抛错中止，绝不记「更新成功」
            var addedFiles = ReadAddedList(Path.Combine(backup, "added-files.txt"));
            var entryAt = AppendHistory(new UpdateHistoryEntry
            {
                Version = release.Version,
                Tag = release.Tag,
                Asset = release.AssetName,
                AssetSize = release.AssetSize,
                AssetKey = release.AssetKey,
                Origin = "update",
                ServerFiles = serverFiles,
                ClientFiles = clientFiles,
            });
            WriteRollbackStamp(backup, release.Version, release.Tag, release.AssetName, entryAt);
            if (IsBasePackage(release))
                WriteBaseReceipt(release.Tag, release.AssetName, release.AssetSize, "online-install-verified");
            installed.Add(release.Version);
            if (!string.IsNullOrEmpty(sqlNote)) sqlNotes.Add($"{release.Version}：{sqlNote}");
            _log.Info($"更新包安装完成：{release.Version}（服务端 {serverFiles} 个 / 客户端 {clientFiles} 个" + (sqlNote.Length > 0 ? $"，{sqlNote}" : "") + $"，备份 {backup}）");

            try { Directory.Delete(temp, true); } catch { }
            _ = addedFiles;
            _ = slot;
        }

        progress?.Report(("更新完成", 100));
        if (installed.Count > 0) WriteBaselineAdvance(queue[queue.Count - 1].Version);
        PruneDownloadCache(3);
        var message = $"已安装 {installed.Count} 个更新包：{string.Join("、", installed)}。旧文件备份在 {BackupRoot}。";
        if (sqlNotes.Count > 0) message += "\n数据库：" + string.Join("\n", sqlNotes) + $"\nSQL 导入日志：{SqlImportLogFile}";
        if (installed.Count > 0) message += "\n更新完请重启启动器与服务端，让新的配置与数据生效。";
        await Task.CompletedTask;
        return message;
        }
        finally { Interlocked.Decrement(ref ActiveInstallCount); }
    }

    //By leewheel 20261224 下载前先看缓存：大小匹配且 sha256 校验通过就直接复用，不重复下载几百 MB
    private async Task EnsureZipDownloadedAsync(ReleaseInfo release, string target, Action<string> notify, CancellationToken token)
    {
        if (File.Exists(target) && new FileInfo(target).Length == release.AssetSize && release.AssetSize > 0
            && await VerifySha256Async(target, release.AssetDigest, token))
        {
            notify?.Invoke($"复用已下载并校验通过的 {release.AssetName}（{release.SizeText}），跳过下载");
            return;
        }
        if (File.Exists(target)) { try { File.Delete(target); } catch { } }
        await DownloadAsync(release, target, notify, token);
    }

    private static async Task<bool> VerifySha256Async(string path, string expectDigest, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(expectDigest)) return true;
        try
        {
            var expect = expectDigest.Replace("sha256:", "", StringComparison.OrdinalIgnoreCase).Trim();
            await using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, token));
            return hash.Equals(expect, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void PruneDownloadCache(int keep)
    {
        try
        {
            var root = DownloadCacheRoot;
            if (!Directory.Exists(root)) return;
            var dirs = Directory.EnumerateDirectories(root)
                .Select(d => new DirectoryInfo(d))
                .Where(d => d.Name.StartsWith("COA-", StringComparison.OrdinalIgnoreCase) || d.Name.StartsWith("coa-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.LastWriteTimeUtc).ToList();
            foreach (var old in dirs.Skip(keep))
            {
                try { old.Delete(true); } catch { }
            }
        }
        catch { }
    }

    //By leewheel 20261228 机器人面板 Python 加载着 <整合包>\Runtime\python\libcrypto-3.dll 等运行库。
    // 安装更新前必须先停掉它并等进程真正退出，否则覆盖 Runtime\python 会触发 Windows 原生
    //「The process cannot access the file ... because it is being used by another process」整次更新失败。
    private void StopOwnDashboardPython()
    {
        if (string.IsNullOrWhiteSpace(LauncherRoot)) return;
        var pyDir = Path.GetFullPath(Path.Combine(LauncherRoot, "Runtime", "python"));
        foreach (var name in new[] { "python", "pythonw" })
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    if (string.IsNullOrEmpty(path) || !Path.GetFullPath(path).StartsWith(pyDir, StringComparison.OrdinalIgnoreCase)) continue;
                    try { p.Kill(entireProcessTree: true); } catch { }
                    try { p.WaitForExit(10000); } catch { }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
    }

    //By leewheel 20261224 安装/回滚前确认本树下的世界服与登录服没在运行（运行中覆盖 exe 必失败，还会留下半新半旧的目录）
    private void EnsureServerNotRunning(string action)
    {
        if (string.IsNullOrWhiteSpace(LauncherRoot)) return;
        StopOwnDashboardPython();
        var running = new List<string>();
        foreach (var name in new[] { "worldserver", "authserver", "python", "pythonw" })
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    if (!string.IsNullOrEmpty(path) && path.StartsWith(LauncherRoot, StringComparison.OrdinalIgnoreCase))
                        running.Add($"{name}.exe (PID {p.Id})");
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        //By leewheel 20261228 游戏客户端开着也会锁死 Data\*.MPQ（File.Move 报 Access to the path is denied），安装前一并拦截提醒
        foreach (var name in new[] { "Ascension", "Wow", "Wow-64", "MMgr64" })
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    if (!string.IsNullOrEmpty(path) && (path.StartsWith(LauncherRoot, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(ClientTarget) && path.StartsWith(ClientTarget, StringComparison.OrdinalIgnoreCase))))
                        running.Add($"{Path.GetFileName(path)} (PID {p.Id})");
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        //End By leewheel
        if (running.Count > 0)
            throw new InvalidOperationException($"{action}前请先退出游戏并停掉服务端：以下进程正在运行中（{string.Join("、", running)}），直接覆盖文件会失败或报拒绝访问。请到首页停止服务器并完全退出游戏后再试。");
    }

    private static List<string> ReadAddedList(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file).Where(l => !string.IsNullOrWhiteSpace(l)).ToList() : new List<string>(); }
        catch { return new List<string>(); }
    }
    //By leewheel 20261228 整合包下载接入多线路择优（最低 TCP 延迟 IP + 慢速重测切源 + 断点续传）：
    //  无 64 位 SHA256 时只走官方直连，不放行镜像；探测按 ZIP 的 PK 头校验；落位前仍做体积 + SHA256 强校验。
    private async Task DownloadAsync(ReleaseInfo release, string target, Action<string> notify, CancellationToken token)
    {
        var sha = (release.AssetDigest ?? "").Replace("sha256:", "", StringComparison.OrdinalIgnoreCase).Trim();
        var routeLabel = "测速中…";
        notify?.Invoke($"正在测速并挑选最快线路下载 {release.AssetName}（{release.SizeText}）…");
        await UpdateSources.DownloadFastestAsync(release.AssetUrl, sha, target, release.AssetSize, (done, total, speed) =>
        {
            var totalText = total > 0 ? $" / {total / 1048576.0:0.0} MB" : "";
            var pct = total > 0 ? done * 100.0 / total : 0;
            var speedText = speed >= 0.1 ? $"{speed:0.0} MB/s" : $"{speed * 1024:0} KB/s";
            notify?.Invoke($"下载 {release.AssetName}：{done / 1048576.0:0.0}{totalText}（{pct:0}%，{speedText} · {routeLabel}）");
        }, token, _log.Info, UpdateSources.FileKind.Zip, route =>
        {
            routeLabel = route;
            _log.Info($"更新包当前线路：{route}");
        }).ConfigureAwait(false);

        if (File.Exists(target) && release.AssetSize > 0 && new FileInfo(target).Length != release.AssetSize)
        {
            var actual = new FileInfo(target).Length;
            try { File.Delete(target); } catch { }
            throw new InvalidOperationException($"{release.AssetName} 下载不完整（{actual} ≠ {release.AssetSize} 字节）。");
        }
        if (!await VerifySha256Async(target, release.AssetDigest, token))
        {
            try { File.Delete(target); } catch { }
            throw new InvalidOperationException($"{release.AssetName} 的 sha256 与 GitHub 官方登记的不一致，已删除坏包中止。");
        }
    }
    //End By leewheel

    //By leewheel 20261227 修复 zip 目录识别：精确标记（worldserver.exe / Ascension.exe）优先，
    // 禁止用顶层 configs 目录把整个 zip 根误判成服务端根（实弹：12-15 与 12-27 完整包都被装成
    // Server\server\worldserver.exe，真正的 Server\worldserver.exe 从未被覆盖）。
    private static string FindContentRoot(string temp, string[] markers, string[] folders)
    {
        bool Looks(string dir) => markers.Any(m => File.Exists(Path.Combine(dir, m)))
                                  || folders.Any(f => Directory.Exists(Path.Combine(dir, f)));
        if (Looks(temp)) return temp;
        foreach (var dir in Directory.EnumerateDirectories(temp))
            if (Looks(dir)) return dir;
        foreach (var dir in Directory.EnumerateDirectories(temp))
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (Looks(sub)) return sub;
        return null;
    }

    private sealed class PackageCopyTask
    {
        public string From;
        public string To;
        public string Label;
        public string Phase;
    }

    private sealed class PackageLayout
    {
        public readonly List<PackageCopyTask> Tasks = new();
        public long ExpectedCoreSize; // zip 内 worldserver.exe 的字节数，0 表示包里没有核心
        public long ExpectedAuthSize; // zip 内 authserver.exe 的字节数，0 表示包里没有登录服核心
        public string ClientRootPath; // 客户端内容根（含 data\mpq 条目补丁与普通文件）
        public string WholeMpqDir;    // 包顶层 mpq\*.mpq（整档直接覆盖 Client\Data）
        public string SqlRoot;        //By leewheel 20261227 包内 server\SQL（或顶层 SQL）目录：导入数据库用，绝不照抄到 Server\SQL
        public string PackageContentRoot; // 包内容根（找 dbcheck 清单用）
        public string TempRoot;       // 本次解压目录根
    }

    private static bool HasCoreExe(string dir) =>
        File.Exists(Path.Combine(dir, "worldserver.exe")) || File.Exists(Path.Combine(dir, "authserver.exe"));

    private static bool HasClientMarker(string dir) =>
        File.Exists(Path.Combine(dir, "Ascension.exe")) || File.Exists(Path.Combine(dir, "Wow.exe"))
        || Directory.Exists(Path.Combine(dir, "Data"));

    private static List<string> SafeChildDirs(string dir)
    {
        try
        {
            return Directory.EnumerateDirectories(dir)
                .Where(d =>
                {
                    var n = Path.GetFileName(d);
                    return !n.Equals("Backups", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("logs", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("Logs", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("Data", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("data", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("mysql", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals(".git", StringComparison.OrdinalIgnoreCase);
                }).ToList();
        }
        catch { return new List<string>(); }
    }

    private PackageLayout ResolveLayout(string temp, string clientExecutable)
    {
        var layout = new PackageLayout();

        //By leewheel 20261228 彻底修复带外层包裹目录 zip 的错拷致命 Bug（实弹：CoA-Update-2026.12.28-inc.zip）：
        // 旧逻辑把「含 configs 文件夹的外层目录」当成 serverRoot，结果 worldserver.exe 落进 Server\\server\\，
        // 真正的 Server\\worldserver.exe 没覆盖，ExpectedCoreSize 又等于 0 跳过校验，最后写了假成功历史。
        // 新铁律：serverRoot 内必须直接含 worldserver.exe / authserver.exe，且优先找 <内容根>/server 结构（支持 0~3 层包裹）。
        string FindServerRoot()
        {
            for (var depth = 0; depth <= 3; depth++)
            {
                var dirs = new List<string> { temp };
                for (var d = 0; d < depth; d++)
                    dirs = dirs.SelectMany(SafeChildDirs).ToList();
                var named = dirs.FirstOrDefault(x => string.Equals(Path.GetFileName(x), "server", StringComparison.OrdinalIgnoreCase) && HasCoreExe(x));
                if (named != null) return named;
                var direct = dirs.FirstOrDefault(x => HasCoreExe(x) && !Path.GetFileName(x).Equals("Royaumes", StringComparison.OrdinalIgnoreCase));
                if (direct != null) return direct;
            }
            return null;
        }

        string serverRoot = FindServerRoot();
        string contentRoot;
        if (serverRoot != null)
        {
            var parent = Directory.GetParent(serverRoot);
            contentRoot = parent != null && string.Equals(Path.GetFileName(serverRoot), "server", StringComparison.OrdinalIgnoreCase)
                ? parent.FullName
                : serverRoot;
        }
        else
        {
            // 无核心 exe 的包（纯 SQL / 纯配置 / 纯客户端）：若 temp 下只有一个包裹目录则认该包裹目录为内容根
            var topDirs = SafeChildDirs(temp);
            contentRoot = topDirs.Count == 1 && !HasClientMarker(temp) ? topDirs[0] : temp;
        }

        var clientMarkers = new[] { clientExecutable, "Ascension.exe", "Wow.exe" }
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        bool IsValidClientDir(string dir) =>
            !string.IsNullOrEmpty(dir)
            && !string.Equals(dir, serverRoot, StringComparison.OrdinalIgnoreCase)
            && (serverRoot == null || !dir.StartsWith(serverRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            && HasClientMarker(dir);

        string clientRoot = null;
        foreach (var cand in new[] { Path.Combine(contentRoot, "client"), Path.Combine(contentRoot, "Client"), Path.Combine(temp, "client"), Path.Combine(temp, "Client") })
            if (IsValidClientDir(cand)) { clientRoot = cand; break; }
        if (clientRoot == null && IsValidClientDir(contentRoot)
            && !Directory.Exists(Path.Combine(contentRoot, "server")))
            clientRoot = contentRoot;

        if (serverRoot != null)
        {
            layout.Tasks.Add(new PackageCopyTask { From = serverRoot, To = ServerTarget, Label = "Server", Phase = "服务端" });
            var core = Path.Combine(serverRoot, "worldserver.exe");
            if (File.Exists(core)) layout.ExpectedCoreSize = new FileInfo(core).Length;
            var auth = Path.Combine(serverRoot, "authserver.exe");
            if (File.Exists(auth)) layout.ExpectedAuthSize = new FileInfo(auth).Length;
        }

        // 顶层散项映射（从 contentRoot 枚举，兼容有无外层包裹目录；绝不把 serverRoot/clientRoot 再拷一遍）
        foreach (var dir in SafeChildDirs(contentRoot))
        {
            if (string.Equals(dir, serverRoot, StringComparison.OrdinalIgnoreCase)
                || string.Equals(dir, clientRoot, StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileName(dir);
            if (name.Equals("Backups", StringComparison.OrdinalIgnoreCase)
                || name.Equals("logs", StringComparison.OrdinalIgnoreCase)
                || name.Equals("mpq", StringComparison.OrdinalIgnoreCase)
                || name.Equals("SQL", StringComparison.OrdinalIgnoreCase)
                || name.Equals("dbcheck", StringComparison.OrdinalIgnoreCase)) continue;
            var belongsToPackRoot = name.Equals("CoA-Bots", StringComparison.OrdinalIgnoreCase)
                                    || name.Equals("Runtime", StringComparison.OrdinalIgnoreCase);
            var targetDir = Path.Combine(belongsToPackRoot ? LauncherRoot : ServerTarget, name);
            layout.Tasks.Add(new PackageCopyTask
            {
                From = dir,
                To = targetDir,
                Label = belongsToPackRoot ? "Root" : "Server",
                Phase = "附加 " + name,
            });
        }

        layout.ClientRootPath = clientRoot;
        var wholeMpq = Path.Combine(contentRoot, "mpq");
        layout.WholeMpqDir = Directory.Exists(wholeMpq) ? wholeMpq : (Directory.Exists(Path.Combine(temp, "mpq")) ? Path.Combine(temp, "mpq") : null);
        layout.SqlRoot = SqlUpdateRunner.LocatePackageSqlRoot(temp, serverRoot);
        layout.PackageContentRoot = contentRoot;
        layout.TempRoot = temp;
        return layout;
    }

    // 安装后强校验：核心 exe 必须真正落到 ServerTarget 根且大小与包内一致，否则不写成功历史、不推进基线
    private void VerifyCoreLanded(PackageLayout layout)
    {
        if (layout.ExpectedCoreSize <= 0) return;
        var landed = Path.Combine(ServerTarget, "worldserver.exe");
        var actual = File.Exists(landed) ? new FileInfo(landed).Length : -1;
        if (actual != layout.ExpectedCoreSize)
            throw new InvalidOperationException(
                $"安装校验失败：{landed} 未覆盖到位（期望 {layout.ExpectedCoreSize} 字节，实际 {(actual < 0 ? "文件不存在" : actual + " 字节")}）。已中止，未写入更新记录。");
        if (layout.ExpectedAuthSize > 0)
        {
            var landedAuth = Path.Combine(ServerTarget, "authserver.exe");
            var actualAuth = File.Exists(landedAuth) ? new FileInfo(landedAuth).Length : -1;
            if (actualAuth != layout.ExpectedAuthSize)
                throw new InvalidOperationException(
                    $"安装校验失败：{landedAuth} 未覆盖到位（期望 {layout.ExpectedAuthSize} 字节，实际 {(actualAuth < 0 ? "文件不存在" : actualAuth + " 字节")}）。已中止，未写入更新记录。");
        }
    }

    // 逐条目解压并上报进度；在后台线程调用，UI 线程保持响应；带 zip-slip 防护与取消
    private static async Task<int> ExtractWithProgressAsync(string zipPath, string temp,
        IProgress<(string message, double percent)> progress, CancellationToken token, double fromPct, double toPct)
    {
        Directory.CreateDirectory(temp);
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.FullName)).ToList();
        var totalBytes = entries.Sum(e => (long)e.Length);
        var rootFull = Path.GetFullPath(temp).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long doneBytes = 0;
        int doneEntries = 0;
        var last = DateTime.MinValue;
        var buf = new byte[131072];
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.GetFullPath(Path.Combine(temp, entry.FullName));
            if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新包内存在非法路径：" + entry.FullName);
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
                doneEntries++;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? temp);
            await using (var src = entry.Open())
            await using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
            {
                int read;
                while ((read = await src.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                    doneBytes += read;
                    if ((DateTime.UtcNow - last).TotalMilliseconds >= 150)
                    {
                        last = DateTime.UtcNow;
                        var ratio = totalBytes > 0
                            ? (double)doneBytes / totalBytes
                            : (double)doneEntries / Math.Max(1, entries.Count);
                        progress?.Report(($"解压更新包：{doneEntries}/{entries.Count} 项，{doneBytes / 1048576.0:0}/{totalBytes / 1048576.0:0} MB",
                            fromPct + (toPct - fromPct) * ratio));
                    }
                }
            }
            doneEntries++;
        }
        progress?.Report(($"解压完成：{doneEntries} 项", toPct));
        return doneEntries;
    }

    //By leewheel 20261227 安装全流程含 SQL：换文件前先把 MySQL 拉活（连不上/库不存在时一个文件都不动），
    //  换完文件导入 server\SQL → dbcheck 核对 → 关闭核心自动更新并校准端口，全部通过才由调用方写历史与基线。
    private async Task<(int ServerFiles, int ClientFiles, string SqlNote)> ApplyLayoutAsync(PackageLayout layout, string backup,
        CancellationToken token, IProgress<(string message, double percent)> progress, double fromPct, double toPct,
        string versionLabel = "", string originLabel = "更新包更新")
    {
        var span = toPct - fromPct;
        var serverFiles = 0;
        var clientFiles = 0;
        var sqlNote = "";

        var hasSql = SqlUpdateRunner.HasSqlScripts(layout.SqlRoot);
        var hasDbCheck = SqlUpdateRunner.HasSchemaManifest(layout.PackageContentRoot ?? "", layout.TempRoot ?? "");
        SqlSession session = null;
        var sqlRunner = new SqlUpdateRunner(ServerTarget, LauncherRoot, _log, _serverControl, MysqlPortHint);

        if (hasSql || hasDbCheck)
        {
            session = await sqlRunner.PrepareDatabaseAsync(
                msg => progress?.Report((msg, fromPct)), token).ConfigureAwait(false);
        }

        //By leewheel 20261227：SQL 导入与表结构核对优先放在文件/MPQ 阶段之前（老大定规：SQL 有错 1 分钟内反馈，不再陪跑 20 分钟 MPQ 才报错）；
        //  已导入脚本由 coa_launcher_sql_log 自动跳过，重试不会重复导；进度条全程单调前进。
        var sqlStageSpan = span * (hasSql || hasDbCheck ? 0.40 : 0.0);
        var sqlStageEnd = fromPct + sqlStageSpan;
        var fileSpan = span - sqlStageSpan;
        var fileEnd = toPct;

        if (hasSql)
        {
            var sqlRes = await sqlRunner.ImportSqlTreeAsync(session, layout.SqlRoot, versionLabel, originLabel,
                progress, fromPct, fromPct + sqlStageSpan * 0.86, token).ConfigureAwait(false);
            sqlNote = sqlRes.SummaryText;
            if (hasDbCheck)
            {
                await sqlRunner.RunDbCheckAsync(session, layout.PackageContentRoot ?? layout.TempRoot, layout.SqlRoot,
                    sqlRes, progress, fromPct + sqlStageSpan * 0.86, sqlStageEnd, token).ConfigureAwait(false);
                sqlNote = sqlRes.SummaryText;
            }
            sqlRunner.ClearPendingSqlMarkers();
            foreach (var w in sqlRes.Warnings) _log.Warn("SQL 阶段提示：" + w);
        }
        else if (hasDbCheck)
        {
            var sqlRes = new SqlImportResult { LogFile = sqlRunner.SqlLogFile };
            await sqlRunner.RunDbCheckAsync(session, layout.PackageContentRoot ?? layout.TempRoot, layout.SqlRoot,
                sqlRes, progress, fromPct, sqlStageEnd, token).ConfigureAwait(false);
            sqlNote = sqlRes.SummaryText;
        }

        // 1) 服务端与顶层附加散项（SQL 目录不照抄，已交由前面的数据库导入处理）
        var sFrom = sqlStageEnd;
        var sTo = sFrom + fileSpan * 0.35;
        var tasks = layout.Tasks;
        for (var i = 0; i < tasks.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var t = tasks[i];
            var segFrom = sFrom + (sTo - sFrom) * i / tasks.Count;
            var segTo = sFrom + (sTo - sFrom) * (i + 1) / tasks.Count;
            var n = CopyTree(t.From, t.To, backup, t.Label, token,
                relative => relative.StartsWith("Backups" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            || relative.StartsWith("logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            || relative.Contains(@"Tools\Dashboard\data", StringComparison.OrdinalIgnoreCase)
                            || relative.EndsWith("dashboard.json", StringComparison.OrdinalIgnoreCase)
                            || (t.Label == "Server" && (relative.Equals("SQL", StringComparison.OrdinalIgnoreCase)
                                || relative.StartsWith("SQL" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))),
                progress, segFrom, segTo, t.Phase);
            serverFiles += n;
        }

        // 2) 客户端（普通文件 + 插件清理 + 整档 MPQ + 条目注入 + DBC 双发布）
        if (layout.ClientRootPath != null && !string.IsNullOrEmpty(ClientTarget))
        {
            var cFrom = sTo;
            var cMid = sFrom + fileSpan * 0.62;
            var cTo = sFrom + fileSpan * 0.98;
            clientFiles = await ApplyClientPackageAsync(layout.ClientRootPath, layout.WholeMpqDir, backup,
                token, progress, cFrom, cMid, cTo).ConfigureAwait(false);
        }

        VerifyCoreLanded(layout);
        progress?.Report(("数据库脚本已就绪，文件与客户端补丁已落地…", fileEnd));
        //End By leewheel

        //By leewheel 20261227 应用包里的 configs/configs.patch.json 增量配置（机器人版本行 3.6.1、新参数等），
        //  然后统一校准数据库端口并关闭核心自动更新（防补丁或包内 conf 把它们改回去）。
        var patchFile = new[]
        {
            Path.Combine(layout.PackageContentRoot ?? "", "configs", "configs.patch.json"),
            Path.Combine(layout.TempRoot ?? "", "configs", "configs.patch.json"),
        }.FirstOrDefault(p => File.Exists(p));
        if (patchFile != null)
        {
            progress?.Report(("正在写入配置增量补丁（保留玩家自定义参数）…", toPct));
            var cp = await Task.Run(() => ConfigPatchApplier.Apply(ServerTarget, patchFile, _log), token).ConfigureAwait(false);
            if (cp.Keys > 0) _log.Info($"配置补丁完成：{cp.Files} 个文件、{cp.Keys} 项变更");
        }
        await sqlRunner.EnforceDbConfigAfterImportAsync().ConfigureAwait(false);

        progress?.Report(("安装完成，正在收尾…", toPct));
        return (serverFiles, clientFiles, sqlNote);
    }

    //By leewheel 20261227 客户端完整归位（对齐原版 release-update.cjs）：
    //  · client\data\mpq\<档>.mpq\<内部路径> 是「MPQ 条目补丁」，必须注入 Client\Data\<档>.mpq，绝不照抄成文件夹；
    //  · 每个 DBFilesClient\*.dbc 注入客户端档后，同步一份字节到 <Server>\<DataDir>\dbc\<表>.dbc；
    //  · 旧插件按 .coa-remove.txt 与同名目录先挪到 .coa-removed-addons；旧 patch-ZZZ.mpq 让位改名 .old；
    //  · 动了客户端补丁档/普通文件后清 Cache（保留 itemnamecache / itemtextcache），防止新表套旧索引卡「验证成功」。
    private async Task<int> ApplyClientPackageAsync(string clientRoot, string wholeMpqDir, string backup,
        CancellationToken token, IProgress<(string message, double percent)> progress, double pFrom, double pMid, double pTo)
    {
        // 0) 已废除的 DBC 老目录：出现即中止（与原版守则一致，防止两套表互相覆盖）
        foreach (var legacy in new[] { Path.Combine(clientRoot, "data", "dbc"), Path.Combine(clientRoot, "Data", "dbc") })
            if (Directory.Exists(legacy))
                throw new InvalidOperationException($"更新包里出现了已废弃的 DBC 目录：{legacy}。DBC 只放在 data\\mpq\\<档>.mpq\\DBFilesClient\\ 下，请重新打包。");

        // 1) 旧插件清理（先挪走再拷新）
        progress?.Report(("清理旧插件目录…", pFrom));
        var pruned = PruneLegacyAddons(clientRoot, token);
        if (pruned > 0) _log.Info($"客户端插件：已把 {pruned} 个旧目录挪到 .coa-removed-addons 备份");

        // 2) 普通文件复制（跳过 data\mpq、mapblp、WTF、Cache）
        var sep = Path.DirectorySeparatorChar;
        var clientFiles = CopyTree(clientRoot, ClientTarget, backup, "Client", token,
            relative => relative.StartsWith("data" + sep + "mpq" + sep, StringComparison.OrdinalIgnoreCase)
                        || relative.Equals("data" + sep + "mpq", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("mapblp" + sep, StringComparison.OrdinalIgnoreCase)
                        || relative.Equals("mapblp", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("WTF" + sep, StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Cache" + sep, StringComparison.OrdinalIgnoreCase),
            progress, pFrom, pMid, "客户端文件");

        // 3) 顶层 mpq\*.mpq 整档直接覆盖 Client\Data\
        if (wholeMpqDir != null)
        {
            foreach (var mpq in Directory.EnumerateFiles(wholeMpqDir, "*.mpq", SearchOption.TopDirectoryOnly))
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(ClientTarget, "Data", Path.GetFileName(mpq));
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? ClientTarget);
                File.Copy(mpq, target, true);
                clientFiles++;
            }
        }

        // 4) 收集 MPQ 条目补丁分组（跳过 *.disabled 目录，支持多级档路径如 enUS\locale-enUS.MPQ）
        var mpqPatchRoot = Path.Combine(clientRoot, "data", "mpq");
        var groups = new List<(string ArchiveRel, string Dir)>();
        if (Directory.Exists(mpqPatchRoot))
            CollectMpqGroups(mpqPatchRoot, mpqPatchRoot, groups);

        // 5) 旧 patch-ZZZ.mpq 让位：包里已不再提供 ZZZ 时改名为 .old，防止它盖住 ZZN / ZZM
        var pkgHasZzz = (wholeMpqDir != null && File.Exists(Path.Combine(wholeMpqDir, "patch-ZZZ.mpq")))
            || groups.Any(g => g.ArchiveRel.Equals("patch-ZZZ.mpq", StringComparison.OrdinalIgnoreCase));
        var legacyZzz = Path.Combine(ClientTarget, "Data", "patch-ZZZ.mpq");
        if (!pkgHasZzz && File.Exists(legacyZzz) && File.Exists(legacyZzz + ".old") == false)
        {
            try { File.Move(legacyZzz, legacyZzz + ".old"); _log.Info("旧地图档 Data\\patch-ZZZ.mpq 已改名为 .old 避免覆盖新内容"); }
            catch (Exception ex) { throw new InvalidOperationException($"旧地图档 patch-ZZZ.mpq 改名失败（可能被游戏占用，请退出游戏）：{ex.Message}"); }
        }

        // 6) 逐档注入 MPQ + DBC 双发布
        var totalEntries = groups.Sum(g => Directory.EnumerateFiles(g.Dir, "*", SearchOption.AllDirectories).Count());
        var doneEntries = 0;
        var mpqAdded = 0;
        var dbcSynced = 0;
        var dbcDir = ServerDbcDir(ServerTarget);

        for (var gi = 0; gi < groups.Count; gi++)
        {
            token.ThrowIfCancellationRequested();
            var (archiveRel, dir) = groups[gi];
            var items = new List<(string DiskFile, string ArcName)>();
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var arc = Path.GetRelativePath(dir, f).Replace('/', '\\');
                items.Add((f, arc));
            }

            var target = Path.Combine(ClientTarget, "Data", archiveRel.Replace('/', Path.DirectorySeparatorChar));
            var workTarget = ResolveMpqTarget(archiveRel, target, out var skipWarning);
            if (workTarget == null)
            {
                _log.Warn($"跳过 {archiveRel}：{skipWarning}");
                doneEntries += items.Count;
                progress?.Report(($"跳过 {archiveRel}：{skipWarning}（已完成 {doneEntries}/{totalEntries} 条）",
                    pMid + (pTo - pMid) * doneEntries / Math.Max(1, totalEntries)));
                continue;
            }

            var mpqDirToInject = groups[gi].Dir;
            var lastReport = DateTime.MinValue;
            var maxOverallForGroup = doneEntries; // 本档进度只增不减（重建/回读阶段回调 d 会重算，不能让它倒退）
            // libmpq 事务注入 + 逐字节回读核验 + StormLib 交叉验证 + 失败自动修复（参考 MPQEditor）
            // 注意：回调 d/t 是「当前处理阶段内的步数/总步数」（流式重建时 t 是原档+新增的总条目数，远大于本次注入条数），
            // 只能按 d/t 的比例折算本档 items.Count，绝不能把 d 直接当注入条数累加（否则会出现 19199/9418）。
            var inj = await Task.Run(() => Mpq.LibMpqUpdater.InjectAndVerify(workTarget, mpqDirToInject,
                (d, t, name) =>
                {
                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds < 100 && d != t) return;
                    lastReport = DateTime.UtcNow;
                    var frac = t > 0 ? Math.Clamp((double)d / t, 0, 1) : 0;
                    var est = doneEntries + (int)Math.Round(items.Count * frac);
                    if (est > maxOverallForGroup) maxOverallForGroup = est;
                    var overall = Math.Min(totalEntries, maxOverallForGroup);
                    var phaseLabel = name == null ? ""
                        : name.StartsWith("重写未变条目", StringComparison.Ordinal) ? "（合并原档旧条目以重建补丁档）"
                        : name.StartsWith("回读核验", StringComparison.Ordinal) ? "（回读核验字节中）"
                        : name.StartsWith("事务写入", StringComparison.Ordinal) ? "（增量事务写入中）"
                        : "（写入新补丁中）";
                    progress?.Report(($"注入补丁档 {gi + 1}/{groups.Count}：{archiveRel}（本档 {items.Count} 条{phaseLabel}｜累计 {overall}/{totalEntries}）",
                        pMid + (pTo - pMid) * overall / Math.Max(1, totalEntries)));
                }, token, s => _log.Info(s)), token).ConfigureAwait(false);
            mpqAdded += inj.Total;
            _log.Info($"MPQ 注入完成 {archiveRel} → {Path.GetFileName(workTarget)}：{inj.Message}");

            // 同步 DBFilesClient\*.dbc 到服务端 <DataDir>\dbc\
            foreach (var it in items)
            {
                var segs = it.ArcName.Split('\\');
                if (segs.Length < 2 || !segs[0].Equals("dbfilesclient", StringComparison.OrdinalIgnoreCase)) continue;
                var table = segs[segs.Length - 1];
                if (!table.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(dbcDir);
                var dst = Path.Combine(dbcDir, table);
                File.Copy(it.DiskFile, dst, true);
                if (new FileInfo(dst).Length != new FileInfo(it.DiskFile).Length)
                    throw new InvalidOperationException($"DBC {table} 同步服务端副本不完整：{dst}");
                dbcSynced++;
            }

            doneEntries += items.Count;
            progress?.Report(($"已注入 {archiveRel}（累计 {doneEntries}/{totalEntries} 条，同步服务端 DBC {dbcSynced} 张）",
                pMid + (pTo - pMid) * doneEntries / Math.Max(1, totalEntries)));
            await Task.Yield();
        }

        // 7) 清 WDB 缓存（保留物品名/物品文本缓存，避免卡「验证成功」）
        if (totalEntries > 0 || wholeMpqDir != null || clientFiles > 0)
        {
            try
            {
                var (freedMb, kept) = ClearWdbCache(ClientTarget);
                _log.Info($"客户端 WDB 缓存已清理（释放约 {freedMb:0} MB，保留物品缓存 {kept} 份）");
            }
            catch (Exception ex) { _log.Warn("清理客户端 WDB 缓存失败（不影响已注入内容）：" + ex.Message); }
        }

        progress?.Report(($"客户端完成：注入 MPQ 条目 {mpqAdded} 条、同步服务端 DBC {dbcSynced} 张", pTo));
        return clientFiles;
    }

    private static void CollectMpqGroups(string root, string dir, List<(string, string)> output)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith(".mpq", StringComparison.OrdinalIgnoreCase))
                output.Add((Path.GetRelativePath(root, sub).Replace(Path.DirectorySeparatorChar, '/'), sub));
            else
                CollectMpqGroups(root, sub, output);
        }
    }

    // 原版 bug_163 规则：目标档不在 Data\ 时去 .disabled 目录找（搬回再注入 / 目录已停用跳过 / 真没有才中止）
    private static string ResolveMpqTarget(string archiveRel, string target, out string warning)
    {
        warning = null;
        if (File.Exists(target)) return target;
        var parent = Path.GetDirectoryName(target);
        var disabledParent = parent + ".disabled";
        var disabledFile = Path.Combine(disabledParent, Path.GetFileName(target));
        if (File.Exists(disabledFile))
        {
            try
            {
                Directory.CreateDirectory(parent);
                File.Move(disabledFile, target);
                return target;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"补丁档 {archiveRel} 在已停用目录里，搬回失败（请退出游戏）：{ex.Message}");
            }
        }
        if (Directory.Exists(disabledParent))
        {
            warning = $"语言目录 {Path.GetFileName(disabledParent)} 已停用，客户端不加载它";
            return null;
        }
        throw new InvalidOperationException($"补丁档不存在，无法注入：{archiveRel}（目标 {target}）。请先确认客户端补丁档齐全。更新中止");
    }

    private string ServerDbcDir(string serverTarget)
    {
        var dataDir = "ClientData";
        try
        {
            var conf = Path.Combine(serverTarget, "configs", "worldserver.conf");
            if (File.Exists(conf))
            {
                var m = Regex.Match(File.ReadAllText(conf), @"^[ \t]*DataDir[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
                if (m.Success && m.Groups[1].Value.Trim().Length > 0) dataDir = m.Groups[1].Value.Trim();
            }
        }
        catch { }
        return Path.Combine(serverTarget, dataDir.Replace('/', Path.DirectorySeparatorChar), "dbc");
    }

    private int PruneLegacyAddons(string clientRoot, CancellationToken token)
    {
        var srcRoot = Path.Combine(clientRoot, "Interface", "AddOns");
        var dstRoot = Path.Combine(ClientTarget, "Interface", "AddOns");
        if (!Directory.Exists(srcRoot) || !Directory.Exists(dstRoot)) return 0;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var bin = Path.Combine(ClientTarget, ".coa-removed-addons", stamp);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listFile = Path.Combine(srcRoot, ".coa-remove.txt");
        if (File.Exists(listFile))
            foreach (var line in File.ReadAllLines(listFile))
            {
                var name = line.Trim();
                if (name.Length > 0 && !name.StartsWith("#")) targets.Add(name);
            }
        foreach (var dir in Directory.EnumerateDirectories(srcRoot))
        {
            var name = Path.GetFileName(dir);
            if (!targets.Contains(name) && Directory.Exists(Path.Combine(dstRoot, name))) targets.Add(name);
        }
        var removed = 0;
        foreach (var name in targets)
        {
            token.ThrowIfCancellationRequested();
            var from = Path.Combine(dstRoot, name);
            if (!Directory.Exists(from)) continue;
            Directory.CreateDirectory(bin);
            try { Directory.Move(from, Path.Combine(bin, name)); removed++; }
            catch
            {
                try { CopyDir(from, Path.Combine(bin, name)); Directory.Delete(from, true); removed++; }
                catch (Exception ex) { throw new InvalidOperationException($"旧插件目录既挪不走也删不掉：Interface\\AddOns\\{name}（{ex.Message}）。请先退出游戏。更新中止"); }
            }
        }
        return removed;
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to) ?? dst);
            File.Copy(f, to, true);
        }
    }

    // 原版 client-tools.cjs clearCache：Cache 整目录清掉，但保留 WDB\<locale>\itemnamecache.wdb 与 itemtextcache.wdb
    private static (double FreedMb, int Kept) ClearWdbCache(string clientRoot)
    {
        var cache = Path.Combine(clientRoot, "Cache");
        if (!Directory.Exists(cache)) return (0, 0);
        var stash = Path.Combine(clientRoot, ".coa-cache-keep");
        var kept = new List<(string Locale, string File, string StashPath)>();
        var wdb = Path.Combine(cache, "WDB");
        if (Directory.Exists(wdb))
            foreach (var locDir in Directory.EnumerateDirectories(wdb))
            {
                foreach (var f in Directory.EnumerateFiles(locDir))
                {
                    var fn = Path.GetFileName(f);
                    if (!fn.Equals("itemnamecache.wdb", StringComparison.OrdinalIgnoreCase)
                        && !fn.Equals("itemtextcache.wdb", StringComparison.OrdinalIgnoreCase)) continue;
                    var locale = Path.GetFileName(locDir);
                    var st = Path.Combine(stash, locale, fn);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(st));
                        File.Move(f, st, true);
                        kept.Add((locale, fn, st));
                    }
                    catch { }
                }
            }
        long before = 0;
        foreach (var f in Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories))
            try { before += new FileInfo(f).Length; } catch { }
        var keptBytes = kept.Sum(k => new FileInfo(k.StashPath).Length);
        try { Directory.Delete(cache, true); } catch { }
        foreach (var k in kept)
        {
            try
            {
                var to = Path.Combine(cache, "WDB", k.Locale, k.File);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Move(k.StashPath, to, true);
            }
            catch { }
        }
        try { if (Directory.Exists(stash)) Directory.Delete(stash, true); } catch { }
        return (Math.Max(0, before - keptBytes) / 1048576.0, kept.Count);
    }

    private int CopyTree(string from, string to, string backup, string label, CancellationToken token,
        Func<string, bool> skip, IProgress<(string message, double percent)> progress = null,
        double fromPct = 0, double toPct = 0, string phaseName = "")
    {
        if (string.IsNullOrEmpty(to)) return 0;
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList();
        var total = files.Count;
        var count = 0;
        var added = new List<string>();
        var last = DateTime.MinValue;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(from, file);
            if (skip(relative)) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? to);
            if (File.Exists(target))
            {
                var keep = Path.Combine(backup, label, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(keep) ?? backup);
                try { File.Copy(target, keep, true); } catch { }
            }
            else
            {
                added.Add(label + "|" + relative.Replace('\\', '/'));
            }
            File.Copy(file, target, true);
            count++;
            if ((DateTime.UtcNow - last).TotalMilliseconds >= 150 || count == total)
            {
                last = DateTime.UtcNow;
                var pct = fromPct + (toPct - fromPct) * count / Math.Max(1, total);
                progress?.Report(($"{phaseName}安装：{count}/{total} 个文件（{Path.GetFileName(file)}）", pct));
            }
        }
        //By leewheel 20261224 记录本次安装新增的文件（回滚时把它们移走，不留垃圾），存到备份目录 added-files.txt
        if (added.Count > 0)
        {
            try
            {
                Directory.CreateDirectory(backup);
                var listFile = Path.Combine(backup, "added-files.txt");
                File.AppendAllLines(listFile, added, Encoding.UTF8);
            }
            catch (Exception ex) { _log.Warn("写新增文件清单失败：" + ex.Message); }
        }
        return count;
    }

    private static string Sanitize(string name)
    {
        var clean = Regex.Replace(name ?? "update.zip", @"[^\w\.\-]+", "_");
        return string.IsNullOrWhiteSpace(clean) ? "update.zip" : clean;
    }

    // ---------------------------------------------------------------- 本地更新包（zip）
    public async Task<string> InstallZipAsync(string zipPath, IProgress<(string message, double percent)> progress, CancellationToken token)
    {
        if (!File.Exists(zipPath)) throw new InvalidOperationException("更新包不存在：" + zipPath);
        if (!HasServer) throw new InvalidOperationException("启动器所在目录里没有可安装的模拟器，拒绝写入其它目录。");
        EnsureServerNotRunning("安装本地更新包");
        Interlocked.Increment(ref ActiveInstallCount);
        try
        {
        //By leewheel 20261228 本地 zip 铁律门禁：非大包 zip 而本机未装好 12.27 大包时，先自动在线下载安装大包，再装本地包
        bool isLocalBaseZip = false;
        using (var probe = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            isLocalBaseZip = string.Equals(Path.GetFileName(zipPath), ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase)
                || probe.Entries.Any(e => (e.FullName.Equals("server/worldserver.exe", StringComparison.OrdinalIgnoreCase)
                                           || e.FullName.EndsWith("/server/worldserver.exe", StringComparison.OrdinalIgnoreCase))
                                          && e.Length == ReleaseUpdate.BaseCoreExeSize);
        }
        if (!isLocalBaseZip && !HasBasePackageVerified())
        {
            EnsureRecordsMigrated();
        ReconcileBasePackageState();
            if (!HasBasePackageVerified())
            {
                progress?.Report(("本机未装好 12.27 基础大包，先自动下载安装基础大包…", 0));
                _log.Info("本地包门禁：所选本地 zip 不是基础大包且未检测到 12.27 大包凭据，先在线安装 12.27 基础大包");
                var releases = await ListReleasesAsync(100, token).ConfigureAwait(false);
                var baseRel = releases.FirstOrDefault(IsBasePackage);
                if (baseRel == null)
                    throw new InvalidOperationException("安装本地增量包前必须先安装 12.27 基础大包，但当前无法从 GitHub 获取大包信息，已中止。请检查网络后重试。");
                await InstallQueueAsync(new List<ReleaseInfo> { baseRel }, progress, token).ConfigureAwait(false);
            }
            EnsureServerNotRunning("安装本地更新包");
        }
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backup = Path.Combine(BackupRoot, stamp + "-zip");
        var temp = Path.Combine(WorkRoot, "extract", stamp + "-zip");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        await ExtractWithProgressAsync(zipPath, temp, progress, token, 5, 45).ConfigureAwait(false);

        var layout = ResolveLayout(temp, _config.ClientExecutable);
        if (layout.Tasks.Count == 0)
            throw new InvalidOperationException("这个 zip 里找不到服务端（worldserver.exe / configs）或客户端（Data）内容，不是整合包更新包。");
        var version = ReleaseUpdate.NormalizeVersion(Path.GetFileNameWithoutExtension(zipPath));
        var (serverFiles, clientFiles, sqlNote) = await ApplyLayoutAsync(layout, backup, token, progress, 45, 97, version, "本地包更新").ConfigureAwait(false);

        var zipSize = new FileInfo(zipPath).Length;
        var entryAt = AppendHistory(new UpdateHistoryEntry
        {
            Version = version,
            Tag = "local",
            Asset = Path.GetFileName(zipPath),
            AssetSize = zipSize,
            AssetKey = $"{Path.GetFileName(zipPath)}|{zipSize}|",
            Origin = "zip",
            ServerFiles = serverFiles,
            ClientFiles = clientFiles,
        });
        WriteRollbackStamp(backup, version, "local", Path.GetFileName(zipPath), entryAt);
        if (isLocalBaseZip)
            WriteBaseReceipt("local", Path.GetFileName(zipPath), zipSize, "local-zip-verified");
        WriteBaselineAdvance(version);
        try { Directory.Delete(temp, true); } catch { }
        _log.Info($"本地更新包已安装：{zipPath}（服务端 {serverFiles} / 客户端 {clientFiles}，备份 {backup}）");
        progress?.Report(("安装完成", 100));
        await Task.CompletedTask;
        var msg = $"已安装本地更新包：服务端 {serverFiles} 个文件、客户端 {clientFiles} 个文件。备份：{backup}";
        if (!string.IsNullOrEmpty(sqlNote)) msg += $"\n数据库：{sqlNote}\nSQL 导入日志：{SqlImportLogFile}";
        return msg;
        }
        finally { Interlocked.Decrement(ref ActiveInstallCount); }
    }

    //By leewheel 20261227 手动补导数据库 SQL（更新页「补导数据库 SQL」按钮）：
    //  支持选更新包 zip（只抽其中的 SQL 与 dbcheck 清单，不重下、不换其他文件）、SQL 目录本身或含 SQL 的整合包目录；
    //  同样走 coa_launcher_sql_log 去重、失败立即中止、逐条写 sql-import.log。
    public async Task<string> ImportSqlStandaloneAsync(string sourcePath, IProgress<(string message, double percent)> progress, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new InvalidOperationException("没有选择 SQL 来源。");
        if (!HasServer) throw new InvalidOperationException("启动器所在目录里没有模拟器，拒绝执行数据库脚本。");
        EnsureServerNotRunning("执行数据库 SQL");
        Interlocked.Increment(ref ActiveInstallCount);
        string tempExtract = null;
        try
        {
            string sqlRoot = null, packageRoot = null;
            if (File.Exists(sourcePath) && sourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                tempExtract = Path.Combine(WorkRoot, "sql-only", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true);
                Directory.CreateDirectory(tempExtract);
                (sqlRoot, packageRoot) = await ExtractSqlFromZipAsync(sourcePath, tempExtract, progress, token).ConfigureAwait(false);
            }
            else if (Directory.Exists(sourcePath))
            {
                (sqlRoot, packageRoot) = LocateSqlSourceInDirectory(sourcePath);
            }
            else throw new InvalidOperationException("找不到所选路径：" + sourcePath);

            if (string.IsNullOrEmpty(sqlRoot) || !SqlUpdateRunner.HasSqlScripts(sqlRoot))
                throw new InvalidOperationException("所选位置没有找到可导入的 SQL 脚本（需要 SQL\\<库名>\\*.sql 或 server\\SQL\\<库名>\\*.sql 结构）。");

            var sqlRunner = new SqlUpdateRunner(ServerTarget, LauncherRoot, _log, _serverControl, MysqlPortHint);
            var session = await sqlRunner.PrepareDatabaseAsync(msg => progress?.Report((msg, 2)), token).ConfigureAwait(false);
            var versionLabel = ReleaseUpdate.NormalizeVersion(Path.GetFileNameWithoutExtension(sourcePath.TrimEnd('\\', '/')) ?? "sql");
            var result = await sqlRunner.ImportSqlTreeAsync(session, sqlRoot, versionLabel, "手动补导 SQL", progress, 5, 85, token).ConfigureAwait(false);
            var dbCheckRoot = !string.IsNullOrEmpty(packageRoot) && Directory.Exists(packageRoot) ? packageRoot : sqlRoot;
            if (SqlUpdateRunner.HasSchemaManifest(dbCheckRoot))
                await sqlRunner.RunDbCheckAsync(session, dbCheckRoot, sqlRoot, result, progress, 85, 97, token).ConfigureAwait(false);
            sqlRunner.ClearPendingSqlMarkers();
            await sqlRunner.EnforceDbConfigAfterImportAsync().ConfigureAwait(false);
            foreach (var w in result.Warnings) _log.Warn("SQL 补导提示：" + w);
            progress?.Report(("数据库 SQL 执行完成", 100));
            var msg = (string.IsNullOrEmpty(result.SummaryText) ? "数据库脚本已处理完成。" : result.SummaryText)
                      + $"\n逐条 OK/FAIL 日志：{result.LogFile}";
            return msg;
        }
        finally
        {
            if (tempExtract != null) { try { Directory.Delete(tempExtract, true); } catch { } }
            Interlocked.Decrement(ref ActiveInstallCount);
        }
    }

    private static (string SqlRoot, string PackageRoot) LocateSqlSourceInDirectory(string dir)
    {
        // 1) 目录本身就是 SQL 根（直接含库名子目录或散落 .sql）
        var subDirs = Directory.EnumerateDirectories(dir).ToList();
        var hasDbSubDir = subDirs.Any(d => Regex.IsMatch(Path.GetFileName(d), @"^[A-Za-z0-9_]{1,64}$")
            && Directory.EnumerateFiles(d, "*.sql", SearchOption.AllDirectories).Any());
        if (hasDbSubDir || Directory.EnumerateFiles(dir, "*.sql", SearchOption.TopDirectoryOnly).Any())
        {
            var parent = Directory.GetParent(dir)?.FullName ?? dir;
            return (dir, parent);
        }
        // 2) <dir>/server/SQL 或 <dir>/SQL
        var s1 = SqlUpdateRunner.FindChildDir(Path.Combine(dir, "server"), "SQL");
        if (s1 != null) return (s1, dir);
        var s2 = SqlUpdateRunner.FindChildDir(dir, "SQL");
        if (s2 != null) return (s2, dir);
        // 3) 一层外层包裹目录
        foreach (var sub in subDirs)
        {
            var s3 = SqlUpdateRunner.FindChildDir(Path.Combine(sub, "server"), "SQL");
            if (s3 != null) return (s3, sub);
            var s4 = SqlUpdateRunner.FindChildDir(sub, "SQL");
            if (s4 != null) return (s4, sub);
        }
        return (null, dir);
    }

    // 只从 zip 里抽取 SQL 目录与 dbcheck/*.json（不抽几 GB 的客户端/服务端文件），保证补导快且不碰无关文件
    private static async Task<(string SqlRoot, string PackageRoot)> ExtractSqlFromZipAsync(string zipPath, string destDir,
        IProgress<(string message, double percent)> progress, CancellationToken token)
    {
        Directory.CreateDirectory(destDir);
        using var archive = ZipFile.OpenRead(zipPath);
        var groups = new Dictionary<string, List<(ZipArchiveEntry Entry, string Name)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in archive.Entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue;
            var name = e.FullName.Replace('\\', '/');
            var m = Regex.Match(name, @"^(?:[^/]+/)?(?:server/)?SQL/", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var prefix = m.Value;
            if (!groups.TryGetValue(prefix, out var list)) groups[prefix] = list = new List<(ZipArchiveEntry, string)>();
            list.Add((e, name));
        }
        if (groups.Count == 0)
            throw new InvalidOperationException($"这个 zip（{Path.GetFileName(zipPath)}）里没有 server/SQL 目录，不是带数据库脚本的更新包。");
        var best = groups.OrderByDescending(kv => kv.Value.Count).First().Key;
        var entries = groups[best];
        var sqlOutRoot = Path.Combine(destDir, "SQL");
        var pkgOutRoot = Path.Combine(destDir, "pkg");
        var totalBytes = entries.Sum(x => (long)x.Entry.Length);
        long doneBytes = 0;
        var lastReport = DateTime.MinValue;
        var rootFull = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var buf = new byte[131072];

        foreach (var (entry, name) in entries)
        {
            token.ThrowIfCancellationRequested();
            var rel = name.Substring(best.Length);
            var target = Path.GetFullPath(Path.Combine(sqlOutRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("压缩包内存在非法路径：" + entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? sqlOutRoot);
            await using (var src = entry.Open())
            await using (var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
            {
                int read;
                while ((read = await src.ReadAsync(buf, token).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), token).ConfigureAwait(false);
                    doneBytes += read;
                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 150)
                    {
                        lastReport = DateTime.UtcNow;
                        progress?.Report(($"正在提取 zip 内的 SQL 脚本：{doneBytes / 1048576.0:0.0}/{totalBytes / 1048576.0:0.0} MB",
                            1 + 3 * (totalBytes > 0 ? (double)doneBytes / totalBytes : 1)));
                    }
                }
            }
        }

        // 顺带抽取同层的 dbcheck/*.json 清单（如果有）
        var headMatch = Regex.Match(best, @"^([^/]+/)?(?:server/)?SQL/$", RegexOptions.IgnoreCase);
        var headPrefix = headMatch.Success ? headMatch.Groups[1].Value : "";
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(headPrefix + "dbcheck/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var relName = Path.GetFileName(name);
            var target = Path.Combine(pkgOutRoot, "dbcheck", relName);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            entry.ExtractToFile(target, true);
        }
        return (sqlOutRoot, pkgOutRoot);
    }

    // ---------------------------------------------------------------- 备份 / 回滚
    public List<UpdateBackupInfo> Backups()
    {
        if (!Directory.Exists(BackupRoot)) return new List<UpdateBackupInfo>();
        var list = new List<UpdateBackupInfo>();
        foreach (var dir in Directory.EnumerateDirectories(BackupRoot))
        {
            var info = new UpdateBackupInfo
            {
                Name = Path.GetFileName(dir),
                Path = dir,
                At = Directory.GetCreationTime(dir),
            };
            var stamp = JsonUtil.ReadNode(Path.Combine(dir, RollbackStampName));
            if (stamp is JsonObject o)
            {
                info.Version = o["version"]?.GetValue<string>() ?? "";
                info.Tag = o["tag"]?.GetValue<string>() ?? "";
                info.Asset = o["asset"]?.GetValue<string>() ?? "";
                info.AtText = o["at"]?.GetValue<string>() ?? "";
                info.ServerFiles = int.TryParse(o["serverFiles"]?.ToString(), out var sf) ? sf : 0;
                info.ClientFiles = int.TryParse(o["clientFiles"]?.ToString(), out var cf) ? cf : 0;
            }
            if (string.IsNullOrWhiteSpace(info.Version))
            {
                // 老备份没有 rollback.json：从目录里数文件，至少让用户知道能恢复多少
                info.ServerFiles = CountFiles(Path.Combine(dir, "Server"));
                info.ClientFiles = CountFiles(Path.Combine(dir, "Client"));
            }
            list.Add(info);
        }
        return list.OrderByDescending(x => x.At).ToList();
    }

    private static int CountFiles(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() : 0; }
        catch { return 0; }
    }

    //By leewheel 20261214 每个备份目录写一份 rollback.json：回滚时据此把对应的那条更新记录也撤掉，
    // 否则回滚完历史里还记着“这一版装过”，界面上永远不会再提示这一版。
    private const string RollbackStampName = "rollback.json";

    private void WriteRollbackStamp(string backupDir, string version, string tag, string asset, string at = null)
    {
        try
        {
            Directory.CreateDirectory(backupDir);
            JsonUtil.WriteNode(Path.Combine(backupDir, RollbackStampName), new JsonObject
            {
                ["version"] = version,
                ["tag"] = tag,
                ["asset"] = asset,
                ["at"] = at ?? DateTime.Now.ToString("o"),
                ["serverFiles"] = CountFiles(Path.Combine(backupDir, "Server")),
                ["clientFiles"] = CountFiles(Path.Combine(backupDir, "Client")),
            });
        }
        catch (Exception ex)
        {
            _log.Error("写回滚标记失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 回滚：把备份里的文件盖回服务端/客户端，撤销对应的更新记录，并把“回滚前的现在”再备一份，
    /// 这样回滚本身也能反悔。回滚前会先确认世界服没在跑（覆盖正在运行的程序会失败）。
    /// </summary>
    public async Task<string> RollbackAsync(string backupDir, IProgress<(string message, double percent)> progress = null)
    {
        if (!Directory.Exists(backupDir)) throw new InvalidOperationException("备份目录不存在。");
        if (string.IsNullOrEmpty(ServerTarget)) throw new InvalidOperationException("当前启动器同级没有模拟器目录，拒绝回滚。");
        EnsureServerNotRunning("回滚更新");
        var serverFrom = Path.Combine(backupDir, "Server");
        var clientFrom = Path.Combine(backupDir, "Client");
        var rootFrom = Path.Combine(backupDir, "Root"); //By leewheel 20261227 顶层 CoA-Bots / Runtime 备份映射到整合包根
        if (!Directory.Exists(serverFrom) && !Directory.Exists(clientFrom) && !Directory.Exists(rootFrom))
            throw new InvalidOperationException("这份备份里没有文件可恢复（目录为空）。");

        var stamp = JsonUtil.ReadNode(Path.Combine(backupDir, RollbackStampName));
        var version = stamp?["version"]?.GetValue<string>() ?? "";
        var at = stamp?["at"]?.GetValue<string>() ?? "";
        var atLocal = ParseTime(at)?.ToLocalTime();

        // 1) 先把“回滚前的现在”备一份（包括本次新增将被移走的文件），回滚本身也能反悔
        var safety = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-before-rollback");
        progress?.Report(("正在备份当前文件…", 5));
        var safetyFiles = 0;
        var movedAdded = 0;
        foreach (var (from, to, label) in new[]
                 {
                     (serverFrom, ServerTarget, "Server"),
                     (clientFrom, ClientTarget, "Client"),
                     (rootFrom, LauncherRoot, "Root"),
                 })
        {
            if (!Directory.Exists(from) || string.IsNullOrEmpty(to)) continue;
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(from, file);
                var current = Path.Combine(to, relative);
                if (!File.Exists(current)) continue;
                var keep = Path.Combine(safety, label, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(keep) ?? safety);
                try { File.Copy(current, keep, true); safetyFiles++; } catch { }
            }
        }

        //By leewheel 20261224 把这次更新新增加的文件移到 safety\_removed-added 下（不直接物理删除，回滚可反悔），
        // 否则回滚只盖旧文件，新增的模块/插件/SQL 文件留在磁盘上永远清不干净。
        foreach (var line in ReadAddedList(Path.Combine(backupDir, "added-files.txt")))
        {
            var parts = line.Split('|', 2);
            if (parts.Length != 2) continue;
            var to = string.Equals(parts[0], "Server", StringComparison.OrdinalIgnoreCase) ? ServerTarget
                     : string.Equals(parts[0], "Root", StringComparison.OrdinalIgnoreCase) ? LauncherRoot
                     : ClientTarget;
            if (string.IsNullOrEmpty(to)) continue;
            var rel = parts[1].Replace('/', Path.DirectorySeparatorChar);
            var current = Path.Combine(to, rel);
            if (!File.Exists(current)) continue;
            try
            {
                var keep = Path.Combine(safety, "_removed-added", parts[0], rel);
                Directory.CreateDirectory(Path.GetDirectoryName(keep) ?? safety);
                File.Move(current, keep, true);
                movedAdded++;
            }
            catch { }
        }

        // 2) 盖回备份里的文件（含被安装包恢复的 RELEASE.json 等版本声明）
        var count = 0;
        var total = CountFiles(serverFrom) + CountFiles(clientFrom) + CountFiles(rootFrom);
        foreach (var (from, to, _) in new[]
                 {
                     (serverFrom, ServerTarget, "Server"),
                     (clientFrom, ClientTarget, "Client"),
                     (rootFrom, LauncherRoot, "Root"),
                 })
        {
            if (!Directory.Exists(from) || string.IsNullOrEmpty(to)) continue;
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(from, file);
                var target = Path.Combine(to, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? to);
                try
                {
                    if (File.Exists(target))
                    {
                        var attributes = File.GetAttributes(target);
                        if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(target, attributes & ~FileAttributes.ReadOnly);
                    }
                    File.Copy(file, target, true);
                    count++;
                    if (total > 0 && count % 20 == 0) progress?.Report(($"正在恢复 {relative}", 10 + count * 85.0 / total));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"恢复 {relative} 失败：{ex.Message}（世界服/登录服是否还在运行？先停掉再回滚）");
                }
            }
        }

        // 3) 撤掉对应的更新记录（精确 At 匹配 → 版本号匹配 → 老备份兜底：备份创建时间之后安装的最新一条非基线记录），并让基线随磁盘回落
        var history = ReadHistory();
        var hit = !string.IsNullOrWhiteSpace(at)
            ? history.LastOrDefault(h => string.Equals(h.At, at, StringComparison.OrdinalIgnoreCase))
            : null;
        if (hit == null && !string.IsNullOrWhiteSpace(version))
            hit = history.LastOrDefault(h => !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(h.Version, version, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ReleaseUpdate.NormalizeVersion(h.Version), ReleaseUpdate.NormalizeVersion(version), StringComparison.OrdinalIgnoreCase)));
        if (hit == null)
        {
            // 老备份（没有 rollback.json）：找出在这份备份落盘之后写入的最新一条安装记录撤掉
            var dirTime = Directory.GetCreationTimeUtc(backupDir);
            hit = history.LastOrDefault(h =>
            {
                if (string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)) return false;
                var t = ParseTime(h.At);
                return t == null || t.Value >= dirTime.AddMinutes(-5) || (atLocal != null && t.Value.ToLocalTime() >= atLocal.Value.AddMinutes(-5));
            });
        }
        var undoneText = hit != null ? hit.Version : version;
        if (hit != null)
        {
            history.Remove(hit);
            WriteHistory(history);
            _log.Info($"回滚已撤销更新记录：{hit.Version}（{hit.At}）");
        }
        ReconcileBaseline();

        progress?.Report(("回滚完成", 100));
        _log.Info($"回滚完成：恢复 {count} 个文件，移走本次新增 {movedAdded} 个文件（{backupDir}），回滚前状态备份 {safetyFiles} 个文件到 {safety}");
        await Task.CompletedTask;
        var name = string.IsNullOrWhiteSpace(version) ? (string.IsNullOrWhiteSpace(undoneText) ? Path.GetFileName(backupDir) : undoneText) : version;
        return $"已回滚：恢复 {count} 个旧文件、移走本次新增 {movedAdded} 个文件，更新记录{(string.IsNullOrWhiteSpace(undoneText) ? "无对应项" : $"「{undoneText}」已撤销")}。下次检查更新会重新提示对应版本。回滚前的状态另存为 {Path.GetFileName(safety)}（还能再回滚回来）。";
    }

    private void WriteHistory(List<UpdateHistoryEntry> list)
    {
        if (list.Count > 200) list = list.Skip(list.Count - 200).ToList();
        var array = new JsonArray();
        foreach (var item in list)
        {
            array.Add(new JsonObject
            {
                ["version"] = item.Version,
                ["tag"] = item.Tag,
                ["asset"] = item.Asset,
                ["assetSize"] = item.AssetSize,
                ["assetKey"] = item.AssetKey,
                ["origin"] = item.Origin,
                ["at"] = item.At,
                ["serverFiles"] = item.ServerFiles,
                ["clientFiles"] = item.ClientFiles,
            });
        }
        JsonUtil.WriteNode(HistoryFile, array);
    }

    //By leewheel 20261224 旧更新备份清理（原版 update:oldBackups / update:freeBackups）：
    // 只认 Backups\<ver>-<yyyymmdd>-<hhmmss> 且带 backup.json 的目录，留最新一份、绝不动含 after- 子目录的回滚留存；先改名 .deleting 再删
    private List<(string Name, string Dir, long Bytes)> OlderUpdateBackups()
    {
        var result = new List<(string, string, long)>();
        if (string.IsNullOrEmpty(ServerRootOrEmpty)) return result;
        var root = Path.Combine(ServerRootOrEmpty, "Backups");
        if (!Directory.Exists(root)) return result;
        var nameRe = new Regex(@"^\d+(?:\.\d+)*[\w.-]*-(\d{8})-(\d{6})$");
        var all = new List<(string Name, string Dir, string Stamp, bool HoldsPlay)>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(dir);
            var m = nameRe.Match(name);
            if (!m.Success) continue;
            if (!File.Exists(Path.Combine(dir, "backup.json"))) continue;
            var holdsPlay = Directory.EnumerateFileSystemEntries(dir).Any(p => Path.GetFileName(p).StartsWith("after-", StringComparison.OrdinalIgnoreCase));
            all.Add((name, dir, m.Groups[1].Value + m.Groups[2].Value, holdsPlay));
        }
        var sorted = all.OrderBy(x => x.Stamp, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
        foreach (var item in sorted.Take(Math.Max(0, sorted.Count - 1)).Where(x => !x.HoldsPlay))
        {
            long bytes = 0;
            try { foreach (var f in Directory.EnumerateFiles(item.Dir, "*", SearchOption.AllDirectories)) bytes += new FileInfo(f).Length; } catch { }
            result.Add((item.Name, item.Dir, bytes));
        }
        return result;
    }

    public (int Count, long Bytes, List<string> Names) OldBackupsSummary()
    {
        var items = OlderUpdateBackups();
        return (items.Count, items.Sum(x => x.Bytes), items.Select(x => x.Name).ToList());
    }

    public (int Removed, long FreedBytes) FreeOldBackups()
    {
        if (ActiveInstallCount > 0) throw new InvalidOperationException("正在更新中，请等这次更新结束再清理旧备份。");
        var items = OlderUpdateBackups();
        var removed = 0;
        long freed = 0;
        var logFile = Path.Combine(ServerRootOrEmpty, "logs", "launcher-backups.log");
        foreach (var item in items)
        {
            var doomed = item.Dir + ".deleting";
            try
            {
                if (Directory.Exists(doomed)) Directory.Delete(doomed, true);
                Directory.Move(item.Dir, doomed);
                Directory.Delete(doomed, true);
                removed++;
                freed += item.Bytes;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(logFile));
                    File.AppendAllText(logFile, $"{DateTime.Now:O} older update backup deleted: {item.Name} ({item.Bytes / 1048576} MB)\n", Encoding.UTF8);
                }
                catch { }
            }
            catch (Exception ex) { _log.Warn("清理旧备份失败 " + item.Name + "：" + ex.Message); }
        }
        return (removed, freed);
    }
}

//By leewheel 20261214 界面上的一份“可回滚备份”
public sealed class UpdateBackupInfo
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime At { get; set; }
    public string Version { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Asset { get; set; } = "";
    public string AtText { get; set; } = "";
    public int ServerFiles { get; set; }
    public int ClientFiles { get; set; }

    public string Title => string.IsNullOrWhiteSpace(Version) ? Name : Version;
    public string When => string.IsNullOrWhiteSpace(AtText) ? At.ToString("yyyy-MM-dd HH:mm") : AtText;
    public string Detail => ServerFiles + ClientFiles == 0
        ? "空备份"
        : $"服务端 {ServerFiles} 个 / 客户端 {ClientFiles} 个";
}
