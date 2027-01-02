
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

//By leewheel 20261228 更新历史（Server\configs\update-history.dont-delete.json；旧命名与 .coa-launcher 记录自动迁移）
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
    public string Source { get; set; } = "";      // baseline.dont-delete.json / RELEASE.json / repack.json / 空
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
    //By leewheel 20270102 12.27 底包缺失时的轻提示（琥珀色卡片 + 百度网盘直达，不阻断玩家继续玩）
    public string BasePackageHint { get; set; } = "";
    public string BasePackageBaiduUrl { get; set; } = "";
    public bool HasBasePackageHint => !string.IsNullOrWhiteSpace(BasePackageHint);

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

//By leewheel 20261228 更新服务：GitHub 仅保留 12.27 基础大包与当日累计全量包。
//  · 12.27 未完整安装：底包 → 当日包；已完整安装：只核对当日包。
//  · 当日包按完整分钟版本排序；完成身份优先使用 SHA256，老记录才用 Tag + 资产 + 大小 + 时间兼容。
//  · 当日包文件、SQL、dbcheck 全部成功后直接判定最新，不再判断任何旧更新。
//  · 安装 = 下载并校验 zip → 解压 → 备份覆盖 Server/Client → SQL/dbcheck → 写成功记录与底包凭据。
public static class ReleaseUpdate
{
    public const string DefaultApi = "https://api.github.com/repos/leewheel/azerothcore-wotlk-coa/releases";

    //By leewheel 20261228 常驻 GitHub 的 1.58 GB 兜底大包身份（tag 与资产名固定，绝不改名、绝不删 Release、绝不改 zip 字节）
    public const string BaseReleaseTag = "COA-UPDATE-202612280709";
    public const string BaseAssetName = "CoA-Update-2026.12.27-full.zip";
    public const string BaseAssetSha256 = "c42103cac3c866b8768ba4bb79c7524224a76570b23ec1e6814a330f55dbc1b9";
    public const long BaseAssetSize = 1586352305L;
    //By leewheel 20270102 GitHub 撤下 12.27 底包资产后，百度网盘备用下载地址（与 BaseAssetSize/BaseAssetSha256 同一份文件）
    public const string BasePackageBaiduUrl = "https://pan.baidu.com/s/15QgP4w289ng_pCdjppy54Q?pwd=coa2";
    public const string BasePackageHintText =
        "本机尚未完整安装 12.27 基础大包，GitHub 上已无官方底包下载资产。" +
        "可前往百度网盘下载 CoA-Update-2026.12.27-full.zip（提取码 coa2），再用「安装本地更新包 (zip)」安装；" +
        "也可在线从 HuggingFace 镜像自动获取。安装底包后即可正常更新到当日最新包。";
    // 12.27 底包中不会被 12.28 增量覆盖的稳定文件；全部逐字节匹配才可在缺少凭据时补认“已完整落地”。
    public static readonly (string Relative, string Sha256)[] BaseInstallSentinels =
    {
        ("Server/authserver.exe", "d313c1e3b55b3041f82cd27ea56050da2c5ee8b4d2e1d9db7a9beebc67f595ea"),
        ("Server/dbimport.exe", "c28f65b173a021eafa8e35c3f4c354d9c0a7fed6d0588db9813f8b9ac600ff5f"),
        ("Runtime/python/python.exe", "4942b86a6597e5aee0128daa00050ed79bc21f6e709a78eb19cbfeb0c2f39ac9"),
        ("Client/Ascension.exe", "a374a43b9d568e297a20ec29b3862c4d2c378ad87d0a4a11aff46f2e4b966635"),
    };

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
    //By leewheel 20261230 代理连通状态变化（玩家随时开关梯子）时自动重建 HttpClient，不再永久锁死直连
    private static readonly object HttpGate = new();
    private static HttpClient _http;
    private static string _httpProxyKey;
    private static HttpClient Http
    {
        get
        {
            var key = NetworkProxy.CurrentKey();
            lock (HttpGate)
            {
                if (_http == null || _httpProxyKey != key)
                {
                    _http?.Dispose();
                    _http = CreateHttp();
                    _httpProxyKey = key;
                }
                return _http;
            }
        }
    }
    //End By leewheel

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
    public const string HistoryRecordName = "update-history.dont-delete.json";
    public const string BaselineRecordName = "baseline.dont-delete.json";
    public const string BaseReceiptRecordName = "base-package.ok.dont-delete.json";
    public const string SqlImportRecordName = "sql-import.dont-delete.log";
    public const string PendingSqlRecordName = "pending-sql.dont-delete.json";
    public const string LastUpdateRecordName = "last-update.dont-delete.json";

    public static string RecordDir(string launcherRoot, string serverRoot)
    {
        if (!string.IsNullOrEmpty(serverRoot))
        {
            var configs = Path.Combine(serverRoot, "configs");
            if (Directory.Exists(configs)) return configs;
        }
        return Path.Combine(launcherRoot, ".coa-launcher");
    }

    /// <summary>迁移被占用时仍可读旧文件；新防误删文件一旦存在就永远优先。</summary>
    public static string ResolveRecordFile(string directory, string protectedName, string oldName)
    {
        var preferred = Path.Combine(directory, protectedName);
        if (File.Exists(preferred)) return preferred;
        var old = Path.Combine(directory, oldName);
        return File.Exists(old) ? old : preferred;
    }

    public static void MigrateLegacyRecords(string launcherRoot, string serverRoot, AppLog log = null)
    {
        try
        {
            if (string.IsNullOrEmpty(launcherRoot)) return;
            var legacy = Path.Combine(launcherRoot, ".coa-launcher");
            var target = RecordDir(launcherRoot, serverRoot);
            Directory.CreateDirectory(target);

            void MoveRecord(string src, string dst)
            {
                if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase) || !File.Exists(src)) return;
                try
                {
                    if (File.Exists(dst))
                    {
                        if (File.GetLastWriteTimeUtc(src) <= File.GetLastWriteTimeUtc(dst))
                        {
                            File.Delete(src); // 新位置已有同版或更新记录，只清理旧命名副本
                            return;
                        }
                        var bak = dst + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                        File.Copy(dst, bak, true);
                        log?.Info($"更新记录迁移：冲突文件已先备份到 {bak}");
                    }
                    File.Move(src, dst, true);
                    log?.Info($"更新记录迁移：{src} → {dst}");
                }
                catch (Exception ex) { log?.Warn($"更新记录迁移失败（{src} → {dst}）：{ex.Message}"); }
            }

            // 上一版 configs 内的旧命名也自动升级为带 dont-delete 的文件名。
            var renames = new (string OldName, string NewName)[]
            {
                ("update-history.json", HistoryRecordName),
                ("baseline.json", BaselineRecordName),
                ("base-package.ok.json", BaseReceiptRecordName),
                ("sql-import.log", SqlImportRecordName),
                ("pending-sql.json", PendingSqlRecordName),
                ("last-update.json", LastUpdateRecordName),
            };
            foreach (var pair in renames) MoveRecord(Path.Combine(target, pair.OldName), Path.Combine(target, pair.NewName));

            if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(legacy)) return;
            var legacyPairs = new (string OldRel, string NewName)[]
            {
                ("update-history.json", HistoryRecordName),
                (HistoryRecordName, HistoryRecordName),
                ("baseline.json", BaselineRecordName),
                (BaselineRecordName, BaselineRecordName),
                ("base-package.ok.json", BaseReceiptRecordName),
                (BaseReceiptRecordName, BaseReceiptRecordName),
                (@"logs\sql-import.log", SqlImportRecordName),
                (@"logs\" + SqlImportRecordName, SqlImportRecordName),
                ("sql-import.log", SqlImportRecordName),
                (SqlImportRecordName, SqlImportRecordName),
                ("pending-sql.json", PendingSqlRecordName),
                (PendingSqlRecordName, PendingSqlRecordName),
                ("last-update.json", LastUpdateRecordName),
                (LastUpdateRecordName, LastUpdateRecordName),
            };
            foreach (var (oldRel, newName) in legacyPairs) MoveRecord(Path.Combine(legacy, oldRel), Path.Combine(target, newName));
        }
        catch (Exception ex) { log?.Warn($"更新记录迁移检查异常：{ex.Message}"); }
    }

    public void EnsureRecordsMigrated() => MigrateLegacyRecords(LauncherRoot, ServerTarget, _log);

    //By leewheel 20261227/28 数据库导入日志（Server\configs\sql-import.dont-delete.log，与更新记录同目录）
    public string SqlImportLogFile => ResolveRecordFile(StateDir, SqlImportRecordName, "sql-import.log");
    private int MysqlPortHint => _config.Service("mysql")?.Port > 0 ? _config.Service("mysql").Port : 3396;

    public static int ActiveInstallCount;

    //By leewheel 20261230 遵循系统代理自适应：系统代理已启动就走代理，未启动自动回落直连
    private static HttpClient CreateHttp() => NetworkProxy.CreateClient(TimeSpan.FromMinutes(60));
    //End By leewheel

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

    public string HistoryFile => ResolveRecordFile(StateDir, HistoryRecordName, "update-history.json");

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

    private string BaselineFile => ResolveRecordFile(StateDir, BaselineRecordName, "baseline.json");
    private string BaseReceiptFile => ResolveRecordFile(StateDir, BaseReceiptRecordName, "base-package.ok.json");

    //By leewheel 20261228 检测旧版启动器错拷：worldserver.exe 落到了 Server\server\ 下而没覆盖 Server\worldserver.exe
    public bool HasMisNestedServerCore()
    {
        if (string.IsNullOrEmpty(ServerTarget)) return false;
        return File.Exists(Path.Combine(ServerTarget, "server", "worldserver.exe"))
            || File.Exists(Path.Combine(ServerTarget, "server", "authserver.exe"));
    }

    private void WriteBaseReceipt(string tag, string asset, long size, string source, string digest = "")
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
                ["sha256"] = NormalizeDigest(digest),
                ["source"] = source ?? "",
                ["at"] = DateTime.UtcNow.ToString("o"),
            });
        }
        catch (Exception ex) { _log.Warn("写大包安装凭据失败：" + ex.Message); }
    }

    //By leewheel 20261228 覆盖文件前撤回旧成功状态：底包重装/回滚会使当日包失效；当日包重装失败也不能沿用旧完成记录。
    private void PreparePackageInstall(bool isBasePackage)
    {
        var history = ReadHistory();
        var kept = PruneHistoryForPackageInstall(history, isBasePackage);
        if (kept.Count != history.Count)
        {
            WriteHistory(kept);
            _log.Info(isBasePackage
                ? "开始覆盖 12.27 基础大包：已撤回旧底包与当日包完成状态，完整成功后才会重新记账。"
                : "开始覆盖当日累计全量包：已撤回旧当日包完成状态，保留 12.27 底包凭据。 ");
        }
        if (!isBasePackage) return;
        try { if (File.Exists(BaseReceiptFile)) File.Delete(BaseReceiptFile); } catch { }
        try { if (File.Exists(BaselineFile)) File.Delete(BaselineFile); } catch { }
    }

    private readonly object _baseFilesGate = new();
    private string _baseFilesKey = "";
    private bool _baseFilesVerified;

    // 老玩家/手工更新的整合包可能没有启动器凭据；四个官方稳定文件全部匹配时，磁盘本身就是完整安装证据。
    private bool HasBasePackageFilesInstalled(out string detail)
    {
        detail = "";
        try
        {
            var root = LauncherRoot;
            var paths = ReleaseUpdate.BaseInstallSentinels.Select(x => Path.Combine(root, x.Relative.Replace('/', Path.DirectorySeparatorChar))).ToArray();
            if (paths.Any(p => !File.Exists(p))) { detail = "缺少官方稳定文件"; return false; }
            var key = string.Join("|", paths.Select(p => { var fi = new FileInfo(p); return p + ":" + fi.Length + ":" + fi.LastWriteTimeUtc.Ticks; }));
            lock (_baseFilesGate)
            {
                if (key == _baseFilesKey) return _baseFilesVerified;
                var ok = true;
                for (var i = 0; i < paths.Length; i++)
                {
                    using var stream = File.OpenRead(paths[i]);
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
                    if (string.Equals(hash, ReleaseUpdate.BaseInstallSentinels[i].Sha256, StringComparison.Ordinal)) continue;
                    detail = "指纹不匹配：" + ReleaseUpdate.BaseInstallSentinels[i].Relative;
                    ok = false;
                    break;
                }
                _baseFilesKey = key;
                _baseFilesVerified = ok;
                if (ok) detail = "四个官方稳定文件 SHA256 全部匹配";
                return ok;
            }
        }
        catch (Exception ex) { detail = ex.Message; return false; }
    }

    // 判定 12.27 兜底大包是否「真实装好过」：凭据 → 旧成功记录 → 官方稳定文件 SHA256 证据；绝不认 baseline 假补记。
    public bool HasBasePackageVerified()
    {
        if (string.IsNullOrEmpty(ServerTarget) || HasMisNestedServerCore()
            || !File.Exists(Path.Combine(ServerTarget, "worldserver.exe"))) return false;
        var receipt = JsonUtil.ReadNode(BaseReceiptFile) as JsonObject;
        if (receipt != null && receipt["baseOk"]?.GetValue<bool>() == true)
        {
            var digest = NormalizeDigest(receipt["sha256"]?.GetValue<string>() ?? "");
            if (digest.Length == 0 || string.Equals(digest, ReleaseUpdate.BaseAssetSha256, StringComparison.Ordinal)) return true;
        }

        // 兼容旧版在线安装成功记录；本地包若无底包凭据，必须有官方 SHA256 才能补认，不能只凭同名文件。
        var realBase = ReadHistory().FirstOrDefault(h =>
            !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(h.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
                || (!string.Equals(h.Tag, "local", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(h.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase))
                || (string.Equals(h.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(HistoryDigest(h), ReleaseUpdate.BaseAssetSha256, StringComparison.Ordinal))));
        if (realBase != null)
        {
            WriteBaseReceipt(realBase.Tag, realBase.Asset, realBase.AssetSize, "legacy-history-verified", HistoryDigest(realBase));
            return true;
        }

        if (HasBasePackageFilesInstalled(out var filesDetail))
        {
            WriteBaseReceipt("filesystem-fingerprint", ReleaseUpdate.BaseAssetName, ReleaseUpdate.BaseAssetSize, "installed-files-verified", ReleaseUpdate.BaseAssetSha256);
            _log.Info("12.27 底包识别：未发现旧安装凭据，但 " + filesDetail + "，已自动补写 base-package.ok.dont-delete.json。");
            return true;
        }
        return false;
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
                return new BaselineState { Version = version, Date = date, At = saved["at"]?.GetValue<string>() ?? "", Source = BaselineRecordName };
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

    // ---------------------------------------------------------------- 远端：查 GitHub
    public async Task<List<ReleaseInfo>> ListReleasesAsync(int perPage = 100, CancellationToken token = default)
    {
        var url = $"{ApiBase}?per_page={Math.Clamp(perPage, 1, 100)}&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        _log.Info($"检查更新：{url} | 网络：{NetworkProxy.Describe()}");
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
            releases = releases
                .OrderByDescending(ReleaseSortKey, StringComparer.Ordinal)
                .ThenByDescending(r => ParseTime(r.AssetUpdatedAt) ?? DateTime.MinValue)
                .ToList();
            status.Releases = releases.Take(10).ToList();
            status.Latest = releases.FirstOrDefault(r => !IsBasePackage(r) && r.HasZip);
            var baseVerified = HasBasePackageVerified();
            var baseRelease = releases.FirstOrDefault(r => IsBasePackage(r) && r.HasZip);
            if (!baseVerified && baseRelease == null)
            {
                //By leewheel 20270102 改轻提示：不再标红报错阻断，给百度网盘直达与操作指引
                status.BasePackageHint = ReleaseUpdate.BasePackageHintText;
                status.BasePackageBaiduUrl = ReleaseUpdate.BasePackageBaiduUrl;
            }
            else if (status.Latest == null)
                status.Error = "GitHub 上未找到当日累计全量包下载资产，已停止更新判断。";

            // 双包唯一判定入口：底包未完成 → 底包 + 当日包；底包完成 → 仅当日包；当日包完成（或本地核心已比当日包新）→ 空队列。
            var localCoreAt = LocalCoreTime();
            var coreCoversLatest = IsLocalCoreAhead(status.Latest, localCoreAt);
            status.Pending = BuildQueue(releases, status.History, "", "", basePackageVerified: baseVerified, localCoreTime: localCoreAt);
            var dailyCompleted = baseVerified && status.Latest != null && (coreCoversLatest || HasDailyPackageCompleted(status.Latest, status.History));
            _log.Info($"双包更新判断：12.27完整安装={baseVerified}，当日包完整安装={dailyCompleted}"
                + (coreCoversLatest ? $"（本地核心 {localCoreAt:yyyy-MM-dd HH:mm} 晚于当日包 {ReleaseMoment(status.Latest):yyyy-MM-dd HH:mm}，按已最新处理）" : "")
                + " → " + (status.Pending.Count == 0 ? "已是最新" : "待装 " + string.Join("、", status.Pending.Select(r => r.Version))));

            //By leewheel 20261224 判定依据透明展示：当前版本读自哪个文件、基线是什么、线上包是哪天几点传的、为什么装过/没装过
            var lastRec = status.History.LastOrDefault(h => !string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase));
            var coreText = localCoreAt is { } coreAt ? coreAt.ToString("yyyy-MM-dd HH:mm") : "未找到 worldserver.exe";
            status.BasisText = string.Join("\n", new[]
            {
                "模拟器目录：" + (HasServer ? ServerTarget : "未找到（只检查启动器 exe 同级的 Server 目录）"),
                $"当前实际版本：{status.Current}（来源：{versionSource}）",
                $"本地核心：worldserver.exe 编译时间 {coreText}" + (coreCoversLatest ? $"（不早于当日包 {ReleaseMoment(status.Latest):yyyy-MM-dd HH:mm} → 视为已最新，不再提示装这个旧包）" : ""),
                $"整合包声明：{status.BaselineText}（仅用于界面展示，不参与更新队列）；历史安装记录 {status.History.Count} 条，最后一条非基线记录：{(lastRec != null ? $"{lastRec.Version}（{lastRec.When}，{lastRec.Asset}）" : "无")}",
                $"12.27 基础大包：{(baseVerified ? "已完整安装（永久跳过底包，除非明确修复重装或回滚底包）" : "未完整安装（必须先装底包，再装当日包）")}；凭据：{BaseReceiptFile}",
                status.Latest != null
                    ? $"当日累计全量包：{status.Latest.Tag} / {status.Latest.AssetName}（{status.Latest.SizeText}，资产上传时间 {FormatLocalTime(status.Latest.AssetUpdatedAt)}）；{(dailyCompleted ? (coreCoversLatest ? "本地核心已比它新" : "本机指纹匹配且已完整安装") : "本机未完整安装或指纹已变化")}"
                    : "当日累计全量包：未能读取",
                "判定规则：GitHub 只有 12.27 底包与当日包。底包未完成则依次安装两包；底包完成后只核对当日包 Tag、SHA256 与资产更新时间；当日包已完整成功，或本地 Server\\worldserver.exe 已经是更新的核心（不早于当日包时间）则直接判定已最新，不再提示装旧包。baseline 与旧补丁记录不参与过滤。", 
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

    private static bool IsBasePackage(ReleaseInfo release) => ReleaseUpdate.IsBasePackage(release);

    //By leewheel 20261228 双包最终规则：固定的 12.27 底包 + 可多次更新的当日累计全量包。
    private static string ReleaseSortKey(ReleaseInfo release)
    {
        foreach (var text in new[] { release?.Tag, release?.Version, release?.Name, release?.AssetName })
        {
            var match = Regex.Match(text ?? "", @"20\d{10}");
            if (match.Success) return match.Value;
        }
        return (ReleaseUpdate.DateOf(release?.Version) ?? ReleaseUpdate.DateOf(release?.PublishedAt) ?? "00000000") + "0000";
    }

    private static string NormalizeDigest(string digest)
    {
        var value = (digest ?? "").Trim();
        if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        return Regex.IsMatch(value, "^[0-9a-fA-F]{64}$") ? value.ToLowerInvariant() : "";
    }

    private static string HistoryDigest(UpdateHistoryEntry entry)
    {
        var parts = (entry?.AssetKey ?? "").Split('|');
        return parts.Length >= 3 ? NormalizeDigest(parts[^1]) : "";
    }

    private static bool IsBaseHistory(UpdateHistoryEntry entry) =>
        entry != null
        && !string.Equals(entry.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
        && (string.Equals(entry.Tag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Asset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase));

    /// <summary>当日包是否完整成功：优先 SHA256；老记录无指纹时才用 Tag + 资产名 + 大小 + 上传/安装时间兼容。</summary>
    public static bool HasDailyPackageCompleted(ReleaseInfo release, IReadOnlyList<UpdateHistoryEntry> history)
    {
        if (release == null || IsBasePackage(release)) return false;
        var remoteDigest = NormalizeDigest(release.AssetDigest);
        var uploadedAt = ParseTime(release.AssetUpdatedAt);
        foreach (var item in history ?? new List<UpdateHistoryEntry>())
        {
            if (item == null || string.Equals(item.Origin, "baseline", StringComparison.OrdinalIgnoreCase) || IsBaseHistory(item)) continue;
            var itemDigest = HistoryDigest(item);
            var sizeMatches = item.AssetSize <= 0 || release.AssetSize <= 0 || item.AssetSize == release.AssetSize;
            if (remoteDigest.Length > 0 && itemDigest.Length > 0)
            {
                // 同指纹即同一份内容，即使 Tag 改名也不重装；同 Tag 不同指纹则必须重装。
                if (sizeMatches && string.Equals(remoteDigest, itemDigest, StringComparison.Ordinal)) return true;
                continue;
            }

            var tagMatches = !string.IsNullOrWhiteSpace(item.Tag)
                && !string.Equals(item.Tag, "local", StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Tag, release.Tag, StringComparison.OrdinalIgnoreCase);
            var assetMatches = !string.IsNullOrWhiteSpace(item.Asset) && !string.IsNullOrWhiteSpace(release.AssetName)
                && string.Equals(item.Asset.Trim(), release.AssetName.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!sizeMatches || !tagMatches || !assetMatches) continue;

            var installedAt = ParseTime(item.At);
            if (uploadedAt == null || installedAt == null || installedAt.Value.AddMinutes(2) < uploadedAt.Value) continue;
            return true;
        }
        return false;
    }

    //By leewheel 20261229 老大定规：本地 Server\worldserver.exe 已经是 12.29 的（更新过的核心），
    // 就不要再提示/安装那之前的 tag 包，否则会把本地更新的服务端又覆盖回旧版。
    // 核心时间优先读 PE 头编译时间（拷文件/解压都不改它），PE 读不到再回退文件修改时间。
    public DateTime? LocalCoreTime()
    {
        if (ServerTarget.Length == 0) return null;
        var path = Path.Combine(ServerTarget, "worldserver.exe");
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            var dos = new byte[64];
            if (fs.Read(dos, 0, 64) >= 64)
            {
                var pe = BitConverter.ToInt32(dos, 0x3C);
                if (pe > 0 && pe < 0x4000000)
                {
                    fs.Position = pe;
                    var head = new byte[12];
                    if (fs.Read(head, 0, 12) >= 12 && head[0] == 'P' && head[1] == 'E')
                    {
                        var stamp = BitConverter.ToUInt32(head, 8);
                        if (stamp > 0) return DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime;
                    }
                }
            }
        }
        catch (Exception ex) { _log.Warn("读核心编译时间失败，回退文件修改时间：" + ex.Message); }
        try { return File.GetLastWriteTime(path); } catch { return null; }
    }

    /// <summary>发布包的时间点：优先 Tag 里的 yyyyMMddHHmm（本地时间），回退资产上传时间 / 发布时间。</summary>
    public static DateTime? ReleaseMoment(ReleaseInfo release)
    {
        if (release == null) return null;
        foreach (var text in new[] { release.Tag, release.Version, release.Name, release.AssetName })
        {
            var m = Regex.Match(text ?? "", @"20\d{10}");
            if (m.Success && DateTime.TryParseExact(m.Value, "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out var at)) return at;
        }
        if (ParseTime(release.AssetUpdatedAt) is { } updated) return updated.ToLocalTime();
        if (ParseTime(release.PublishedAt) is { } pub) return pub.ToLocalTime();
        return null;
    }

    /// <summary>本地 worldserver.exe 的编译时间不早于该包时间 ⇒ 这个包是本机核心之前的旧包，不必再装。</summary>
    public static bool IsLocalCoreAhead(ReleaseInfo release, DateTime? coreTime)
        => coreTime != null && ReleaseMoment(release) is { } moment && coreTime.Value >= moment;

    public static List<ReleaseInfo> BuildQueue(List<ReleaseInfo> releases, List<UpdateHistoryEntry> history, string baseline, string current, bool respectCoverage = true, bool ignoreHistory = false, bool basePackageVerified = false, DateTime? localCoreTime = null)
    {
        _ = baseline;
        _ = current;
        _ = respectCoverage;
        var usable = (releases ?? new List<ReleaseInfo>()).Where(r => r != null && r.HasZip).ToList();
        var baseRelease = usable.Where(IsBasePackage).OrderByDescending(ReleaseSortKey, StringComparer.Ordinal).FirstOrDefault();
        var dailyRelease = usable.Where(r => !IsBasePackage(r)).OrderByDescending(ReleaseSortKey, StringComparer.Ordinal).FirstOrDefault();
        var queue = new List<ReleaseInfo>();

        if (!basePackageVerified)
        {
            // 底包未完整安装：当日包旧记录一律不可信，必须底包 → 当日包。
            if (baseRelease != null) queue.Add(baseRelease);
            if (dailyRelease != null) queue.Add(dailyRelease);
            return queue;
        }

        // 底包已完成：只判断当日包；当日包已完整完成、或本地核心已比当日包新（12.29 的核心不该再套 12.29 早上的旧包）→ 空队列，不再判断任何旧更新。
        if (dailyRelease != null && !IsLocalCoreAhead(dailyRelease, localCoreTime)
            && (ignoreHistory || !HasDailyPackageCompleted(dailyRelease, history))) queue.Add(dailyRelease);
        return queue;
    }

    // 安装会改变磁盘内容，先撤回对应成功状态；中途失败就不会留下“装坏了却显示已完成”。
    public static List<UpdateHistoryEntry> PruneHistoryForPackageInstall(IReadOnlyList<UpdateHistoryEntry> history, bool isBasePackage)
        => (history ?? new List<UpdateHistoryEntry>())
            .Where(h => string.Equals(h.Origin, "baseline", StringComparison.OrdinalIgnoreCase)
                || (!isBasePackage && IsBaseHistory(h)))
            .ToList();

    //By leewheel 20261214 GitHub 的 published_at（ISO8601）→ DateTime，解析失败返回 null
    private static DateTime? ParseTime(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private static string FormatLocalTime(string iso) =>
        ParseTime(iso) is { } dt ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "未知";

    //By leewheel 20261228 修复/重装也走双包规则：选底包就只重装底包；选当日包时，底包无效才先补底包。
    public List<ReleaseInfo> BuildForceQueue(List<ReleaseInfo> releases, string targetVersion)
    {
        targetVersion = (targetVersion ?? "").Trim();
        var usable = (releases ?? new List<ReleaseInfo>()).Where(r => r != null && r.HasZip).ToList();
        var baseRelease = usable.FirstOrDefault(IsBasePackage);
        var dailyRelease = usable.Where(r => !IsBasePackage(r)).OrderByDescending(ReleaseSortKey, StringComparer.Ordinal).FirstOrDefault();
        var target = targetVersion.Length == 0
            ? dailyRelease
            : usable.FirstOrDefault(r => string.Equals(r.Version, targetVersion, StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Tag, targetVersion, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new List<ReleaseInfo>();

        var queue = new List<ReleaseInfo>();
        if (IsBasePackage(target)) queue.Add(target);
        else
        {
            if (!HasBasePackageVerified() && baseRelease != null) queue.Add(baseRelease);
            queue.Add(target);
        }
        return queue;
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
                    "但当前未能从 GitHub 获取 12.27 基础大包（" + ReleaseUpdate.BaseAssetName + "）的下载信息，已中止本次增量安装。\n" +
                    "请到百度网盘下载 12.27 基础大包：" + ReleaseUpdate.BasePackageBaiduUrl + "（提取码 coa2），下载后用「安装本地更新包 (zip)」安装。");
            clean.RemoveAll(IsBasePackage);
            clean.Insert(0, baseRel);
            _log.Info("大包门禁：未检测到 12.27 大包真实安装凭据，已强制将基础大包排在队列首位（共 " + clean.Count + " 个包）");
            notify?.Invoke("检测到尚未安装 12.27 基础大包，将先自动下载安装基础大包（约 1.58 GB），再接着安装所选更新…");
        }

        // 最终安装队列最多两个包：12.27 底包（仅未完成或用户明确修复重装时）→ 最新当日累计全量包。
        var baseItem = clean.FirstOrDefault(IsBasePackage);
        var dailyItem = clean.Where(r => !IsBasePackage(r)).OrderByDescending(ReleaseSortKey, StringComparer.Ordinal).FirstOrDefault();
        var result = new List<ReleaseInfo>();
        if (baseItem != null) result.Add(baseItem);
        if (dailyItem != null) result.Add(dailyItem);
        return result;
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
            PreparePackageInstall(IsBasePackage(release));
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
                WriteBaseReceipt(release.Tag, release.AssetName, release.AssetSize, "online-install-verified", release.AssetDigest);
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

    private static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<bool> VerifySha256Async(string path, string expectDigest, CancellationToken token)
    {
        var expect = NormalizeDigest(expectDigest);
        if (expect.Length == 0) return true;
        try { return string.Equals(await ComputeSha256Async(path, token).ConfigureAwait(false), expect, StringComparison.Ordinal); }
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
                || name.Equals("dbcheck", StringComparison.OrdinalIgnoreCase)
                //By leewheel 20270101 Document（COA 玩家手册）不走通用覆盖拷贝，由 ApplyLayoutAsync 的差异同步阶段专门处理
                || name.Equals("Document", StringComparison.OrdinalIgnoreCase)) continue;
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

    //By leewheel 20270101 Document 帮助文件差异同步（老大要求：判断帮助有没有更新，没有文件必须补齐）。
    //  清单 <PackRoot>\Document\.coa-manifest.json：相对路径 -> SHA256。
    //  · 包内没有 Document → 直接跳过（老包不受影响）；
    //  · 清单与包内完全一致 → 跳过，不白拷 20+MB；
    //  · 有差异 → 逐文件按实际哈希判断，只拷差异/缺失文件，包内已移除且本地清单登记过的文件删除；
    //  · 清单缺失（首次安装/被玩家删掉）→ 相当于全量补齐。
    //  哈希以磁盘实际内容为准，玩家改过的文件会被包内版本覆盖（帮助文件以包为准）。
    private (int Copied, int Removed) SyncDocumentManual(PackageLayout layout, CancellationToken token,
        IProgress<(string message, double percent)> progress, double fromPct, double toPct)
    {
        var contentRoot = layout.PackageContentRoot ?? layout.TempRoot;
        if (string.IsNullOrEmpty(contentRoot)) return (0, 0);
        var srcRoot = Path.Combine(contentRoot, "Document");
        if (!Directory.Exists(srcRoot)) return (0, 0);

        var dstRoot = Path.Combine(_paths.PackRoot, "Document");   // 与 HelpView.ManualDir 同源
        var manifestPath = Path.Combine(dstRoot, ".coa-manifest.json");
        progress?.Report(("正在比对帮助文件（玩家手册）…", fromPct));

        // 包内清单
        var srcManifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in CollectFiles(srcRoot))
        {
            token.ThrowIfCancellationRequested();
            srcManifest[rel] = Sha256OfFile(Path.Combine(srcRoot, rel));
        }

        // 本地旧清单（只用于清理包内已移除的文件；损坏/缺失按空处理 → 全量补齐）
        var oldManifest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(manifestPath))
            {
                var node = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject;
                if (node != null)
                    foreach (var kv in node)
                        if (kv.Key != null && kv.Value is JsonValue v && v.TryGetValue<string>(out _))
                            oldManifest.Add(kv.Key);
            }
        }
        catch { oldManifest.Clear(); }

        // 快路径：本地清单与包内文件集合一致（无包内已移除的残留），
        // 且本地每个文件的实际哈希与包内逐项一致 → 无更新，直接跳过。
        // 只比内容不比键集合会漏掉「包内删了文件但本地还留着」的清理（harness 场景 4 实测）。
        bool identical = srcManifest.Count > 0
                         && oldManifest.Count == srcManifest.Count
                         && !oldManifest.Any(k => !srcManifest.ContainsKey(k));
        if (identical)
        {
            foreach (var kv in srcManifest)
            {
                token.ThrowIfCancellationRequested();
                var dstFile = Path.Combine(dstRoot, kv.Key);
                if (!File.Exists(dstFile)
                    || !string.Equals(Sha256OfFile(dstFile), kv.Value, StringComparison.Ordinal))
                {
                    identical = false;
                    break;
                }
            }
        }
        if (identical)
        {
            progress?.Report(("帮助文件已是最新", toPct));
            return (0, 0);
        }

        Directory.CreateDirectory(dstRoot);
        var copied = 0;
        foreach (var kv in srcManifest)
        {
            token.ThrowIfCancellationRequested();
            var dstFile = Path.Combine(dstRoot, kv.Key);
            if (File.Exists(dstFile)
                && string.Equals(Sha256OfFile(dstFile), kv.Value, StringComparison.Ordinal))
                continue;   // 内容一致，不重复拷
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile) ?? dstRoot);
            File.Copy(Path.Combine(srcRoot, kv.Key), dstFile, true);
            copied++;
        }

        // 清理包内已移除的文件：只清理本地清单登记过的，玩家自放文件不动
        var removed = 0;
        foreach (var rel in oldManifest)
        {
            if (srcManifest.ContainsKey(rel)) continue;
            try
            {
                var p = Path.GetFullPath(Path.Combine(dstRoot, rel));
                if (p.StartsWith(dstRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                {
                    File.Delete(p);
                    removed++;
                }
            }
            catch { /* 单个清理失败不影响整体 */ }
        }

        // 重写清单
        try
        {
            var node = new JsonObject();
            foreach (var kv in srcManifest.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                node[kv.Key] = kv.Value;
            File.WriteAllText(manifestPath, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 清单写失败下次按全量补齐兜底 */ }

        progress?.Report((copied + removed > 0 ? $"帮助文件已同步（更新 {copied}、清理 {removed}）" : "帮助文件已就绪", toPct));
        return (copied, removed);
    }

    private static List<string> CollectFiles(string root)
    {
        var list = new List<string>();
        if (!Directory.Exists(root)) return list;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(f);
            if (name.Equals(".coa-manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(Path.GetRelativePath(root, f).Replace('\\', '/'));
        }
        return list;
    }

    private static string Sha256OfFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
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

        // 2.5)By leewheel 20270101 老大要求：更新包里的 Document（COA 玩家手册等帮助文件）随更新分发到整合包根。
        //  差异同步：SHA256 清单比对，一致跳过；有差异只拷差异并补齐缺失；包内已删除的清理；首次安装整包补齐。
        var doc = SyncDocumentManual(layout, token, progress, sFrom + fileSpan * 0.98, fileEnd);
        if (doc.Copied > 0 || doc.Removed > 0)
            _log.Info($"帮助文件（Document）同步完成：新增/更新 {doc.Copied} 个、清理 {doc.Removed} 个");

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
        //By leewheel 20261230 仅对 12.29 遗留的鲜活旧节能刷新值做一次性纠正，
        //  此后启动器不再强制设置刷新参数，改由面板节能模式控制。
        RepairLegacyLivingTick();
        //End By leewheel
        await sqlRunner.EnforceDbConfigAfterImportAsync().ConfigureAwait(false);

        progress?.Report(("安装完成，正在收尾…", toPct));
        return (serverFiles, clientFiles, sqlNote);
    }

    //By leewheel 20261230 一次性修复鲜活世界 12.29 遗留的 1000/5000 刷新参数；
    //  只对这组精确旧值生效，不覆盖玩家的其它自定义值，也不在后续更新中强制写入。
    private void RepairLegacyLivingTick()
    {
        var conf = Path.Combine(ServerTarget, "Royaumes", "living", "configs", "worldserver.conf");
        if (!File.Exists(conf)) return;
        try
        {
            var text = File.ReadAllText(conf, Encoding.UTF8);
            var min = ServerConfigService.ReadValue(text, "MinWorldUpdateTime", "plain").Trim();
            var interval = ServerConfigService.ReadValue(text, "MapUpdateInterval", "plain").Trim();
            if (min != "1000" || interval != "5000") return;
            text = ServerConfigService.WriteValue(text, "MinWorldUpdateTime", "10", "");
            text = ServerConfigService.WriteValue(text, "MapUpdateInterval", "50", "");
            File.WriteAllText(conf, text, new UTF8Encoding(false));
            _log.Info("鲜活世界旧节能刷新参数已一次性纠正为 10 / 50；后续由面板节能模式控制。");
        }
        catch (Exception ex) { _log.Warn($"鲜活世界旧刷新参数纠正跳过：{ex.Message}"); }
    }

    //By leewheel 20261230 旧版 3.3.5 zhCN 本地化补丁档（2026-12-09 遗留）含旧 GlueXML 与旧 DBC，
    //  在 CoA64 下触发版本不匹配黑屏/闪退，在 32 位下让成就界面空白；改名为 .old 使其不再被加载。
    private void PruneLegacyZhCNPatches()
    {
        var dir = Path.Combine(ClientTarget, "Data", "zhCN");
        if (!Directory.Exists(dir)) return;
        foreach (var name in new[] { "patch-zhCN.MPQ", "patch-zhCN-2.MPQ", "patch-zhCN-3.MPQ" })
        {
            var file = Path.Combine(dir, name);
            if (!File.Exists(file)) continue;
            try
            {
                var dst = file + ".old";
                var n = 1;
                while (File.Exists(dst)) dst = file + ".old." + (n++);
                File.Move(file, dst);
                _log.Info($"已移除旧本地化补丁档 Data\\zhCN\\{name}，避免覆盖新登录界面与成就数据。");
            }
            catch (Exception ex) { _log.Warn($"旧本地化补丁档 {name} 移出失败（请退出游戏后重试）：{ex.Message}"); }
        }
    }
    //End By leewheel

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

        //By leewheel 20261230 旧版 3.3.5 zhCN 本地化补丁档会覆盖新 GlueXML/成就 DBC，
        //  导致 64 位客户端创建角色黑屏闪退、32 位客户端成就界面空白；移出 Data\zhCN 让位。
        PruneLegacyZhCNPatches();
        //End By leewheel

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
        //By leewheel 20261228 本地包身份只认官方 SHA256，不再用文件名或 worldserver.exe 大小冒充 12.27 底包。
        progress?.Report(("正在计算本地更新包 SHA256，确认包身份…", 1));
        var zipDigest = await ComputeSha256Async(zipPath, token).ConfigureAwait(false);
        var namedBase = string.Equals(Path.GetFileName(zipPath), ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase);
        var isLocalBaseZip = string.Equals(zipDigest, ReleaseUpdate.BaseAssetSha256, StringComparison.OrdinalIgnoreCase);
        if (namedBase && !isLocalBaseZip)
            throw new InvalidOperationException("所选文件虽然命名为 12.27 基础大包，但 SHA256 与官方底包不一致，已拒绝写入底包完成凭据。请重新下载官方 12.27 完整包。 ");

        EnsureRecordsMigrated();
        ReconcileBasePackageState();
        if (!isLocalBaseZip && !HasBasePackageVerified())
        {
            if (!HasBasePackageVerified())
            {
                progress?.Report(("本机未装好 12.27 基础大包，先自动下载安装基础大包…", 0));
                _log.Info("本地包门禁：所选本地 zip 不是基础大包且未检测到 12.27 大包凭据，先在线安装 12.27 基础大包");
                var releases = await ListReleasesAsync(100, token).ConfigureAwait(false);
                var baseRel = releases.FirstOrDefault(IsBasePackage);
                if (baseRel == null)
                    throw new InvalidOperationException("安装本地增量包前必须先安装 12.27 基础大包，但当前无法从 GitHub 获取大包信息，已中止。\n请到百度网盘下载 12.27 基础大包：" + ReleaseUpdate.BasePackageBaiduUrl + "（提取码 coa2），下载后用「安装本地更新包 (zip)」安装。");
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
        PreparePackageInstall(isLocalBaseZip);
        var (serverFiles, clientFiles, sqlNote) = await ApplyLayoutAsync(layout, backup, token, progress, 45, 97, version, "本地包更新").ConfigureAwait(false);

        var zipSize = new FileInfo(zipPath).Length;
        var entryAt = AppendHistory(new UpdateHistoryEntry
        {
            Version = version,
            Tag = "local",
            Asset = Path.GetFileName(zipPath),
            AssetSize = zipSize,
            AssetKey = $"{Path.GetFileName(zipPath)}|{zipSize}|sha256:{zipDigest}",
            Origin = "zip",
            ServerFiles = serverFiles,
            ClientFiles = clientFiles,
        });
        WriteRollbackStamp(backup, version, "local", Path.GetFileName(zipPath), entryAt);
        if (isLocalBaseZip)
            WriteBaseReceipt("local", Path.GetFileName(zipPath), zipSize, "local-zip-verified", zipDigest);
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
    //  同样走 coa_launcher_sql_log 去重、失败立即中止、逐条写 sql-import.dont-delete.log。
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
        var stampTag = stamp?["tag"]?.GetValue<string>() ?? "";
        var stampAsset = stamp?["asset"]?.GetValue<string>() ?? "";
        var isBaseRollback = IsBaseHistory(hit)
            || string.Equals(stampTag, ReleaseUpdate.BaseReleaseTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(stampAsset, ReleaseUpdate.BaseAssetName, StringComparison.OrdinalIgnoreCase);
        if (isBaseRollback)
        {
            // 回滚底包后，当日全量包的文件与 SQL 状态也随之失效；底包凭据必须撤销，下次严格按底包 → 当日包重装。
            var kept = PruneHistoryForPackageInstall(history, true);
            WriteHistory(kept);
            try { if (File.Exists(BaseReceiptFile)) File.Delete(BaseReceiptFile); } catch { }
            try { if (File.Exists(BaselineFile)) File.Delete(BaselineFile); } catch { }
            _log.Info("回滚对象为 12.27 基础大包：底包凭据与全部当日包完成状态已撤销。 ");
        }
        else if (hit != null)
        {
            history.Remove(hit);
            WriteHistory(history);
            _log.Info($"回滚已撤销当日包更新记录：{hit.Version}（{hit.At}）");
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
