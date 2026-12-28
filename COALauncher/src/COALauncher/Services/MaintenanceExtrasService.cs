using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261224 诊断维护扩展：对齐原版 verify:cleanLogs / verify:archiveCrashes / support:report
public sealed class MaintenanceExtrasService
{
    private static readonly string[] CrashFolders = { "Core/Crashes", "CoA-Bots/Core/Crashes", "Crashes", "CrashDumps" };

    private readonly AppPaths _paths;
    private readonly ServerControl _server;
    private readonly RealmService _realms;
    private readonly AppLog _log;

    public MaintenanceExtrasService(AppPaths paths, ServerControl server, RealmService realms, AppLog log)
    {
        _paths = paths; _server = server; _realms = realms; _log = log;
    }

    private string Root => _paths.ServerDir ?? "";

    public int RecentCrashCount(int days = 7)
    {
        var count = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in CrashFolders)
        {
            var dir = Path.Combine(Root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (!Regex.IsMatch(Path.GetFileName(f), @"\.(txt|dmp)$", RegexOptions.IgnoreCase)) continue;
                try
                {
                    var info = new FileInfo(f);
                    if ((DateTime.Now - info.LastWriteTime).TotalDays < days)
                        count.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f), Path.GetFileNameWithoutExtension(f))));
                }
                catch { }
            }
        }
        return count.Count;
    }

    // 原版 archiveCrashes：把崩溃 .txt/.dmp 移进各自目录下的 archive 子目录
    public int ArchiveCrashes()
    {
        if (string.IsNullOrWhiteSpace(Root)) throw new InvalidOperationException("请先设置服务器目录。");
        var moved = 0;
        foreach (var folder in CrashFolders)
        {
            var dir = Path.Combine(Root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (!Regex.IsMatch(Path.GetFileName(file), @"\.(txt|dmp)$", RegexOptions.IgnoreCase)) continue;
                var destDir = Path.Combine(dir, "archive");
                Directory.CreateDirectory(destDir);
                var dest = Path.Combine(destDir, Path.GetFileName(file));
                if (File.Exists(dest))
                {
                    dest = Path.Combine(destDir, Path.GetFileNameWithoutExtension(file) + "-" + DateTime.Now.ToString("HHmmss") + Path.GetExtension(file));
                }
                File.Move(file, dest);
                moved++;
            }
        }
        _log.Info($"崩溃转储归档完成：移动 {moved} 个文件到 archive 子目录。");
        return moved;
    }

    // 原版 verify:cleanLogs：旧轮转日志总是删；当前大日志 (>100MB) 只在世界服全停时删；不删目录
    public async Task<(int Deleted, long Freed, int Kept, bool WorldOn)> CleanLogsAsync()
    {
        if (string.IsNullOrWhiteSpace(Root)) throw new InvalidOperationException("请先设置服务器目录。");
        var folders = new List<string> { "logs", "Core/Logs", "CoA-Bots/Core/Logs", "Logs" };
        var realmsDir = Path.Combine(Root, "Royaumes");
        if (Directory.Exists(realmsDir))
            foreach (var d in Directory.GetDirectories(realmsDir)) folders.Add(Path.Combine("Royaumes", Path.GetFileName(d), "Logs"));

        var services = await _server.StatusAsync();
        var worldOn = services.Any(s => s.Id.IndexOf("world", StringComparison.OrdinalIgnoreCase) >= 0 && s.State != "stopped");
        try
        {
            var realms = await _realms.ListAsync();
            if (realms.Any(r => r.State is "running" or "starting" or "stopping")) worldOn = true;
        }
        catch { }

        var deleted = 0;
        var freed = 0L;
        var kept = 0;
        foreach (var folder in folders)
        {
            var dir = Path.Combine(Root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(file);
                long size = 0;
                try { size = new FileInfo(file).Length; } catch { continue; }
                var isOld = Regex.IsMatch(name, @"\.\d+$") || Regex.IsMatch(name, @"\.log\.\d+", RegexOptions.IgnoreCase);
                var isBig = size > 100L * 1024 * 1024;
                if (!isOld && !isBig) continue;
                if (!isOld && worldOn) { kept++; continue; }
                try { File.Delete(file); deleted++; freed += size; } catch { kept++; }
            }
        }
        _log.Info($"清理日志完成：删除 {deleted} 个，释放 {freed / 1048576} MB，保留 {kept} 个（世界服运行中={worldOn}）。");
        return (deleted, freed, kept, worldOn);
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Regex.Replace(text, @"(password\s*[=:]\s*)[^\s;""']+", "$1***", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"((?:mysql|pwd|密码)[^\s=]{0,10}\s*[=:]\s*)[^\s;]+", "$1***", RegexOptions.IgnoreCase);
        return text;
    }

    private static async Task<string> TailTextAsync(string file, int maxBytes = 4 * 1024 * 1024)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = (int)Math.Min(fs.Length, maxBytes);
        fs.Seek(-size, SeekOrigin.End);
        var buf = new byte[size];
        int off = 0, n;
        while (off < size && (n = await fs.ReadAsync(buf, off, size - off)) > 0) off += n;
        return Encoding.UTF8.GetString(buf, 0, off);
    }

    // 原版 support:report：report.txt（系统/游戏/服务端摘要，脱敏）+ 客户端最新 5 个 Errors 和 Logs + 服务端 launcher 日志与服务端各主要日志末尾
    public async Task<string> BuildSupportReportAsync(string zipPath, string gameRoot, string clientRealmlist, List<ServiceStatus> serviceStatuses, string botsVersion)
    {
        if (string.IsNullOrWhiteSpace(zipPath)) throw new InvalidOperationException("未指定保存路径。");
        var osDesc = $"Windows {Environment.OSVersion.Version} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})";
        var ramGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0;
        var ramText = $"Memory: {ramGb:0.0} GB physical total";
        var cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "CPU";

        string GetVersionFromLastUpdate()
        {
            //By leewheel 20261228 优先 Server\configs\last-update.dont-delete.json，旧命名兼容回落。
            var file = new[]
            {
                Path.Combine(Root, "configs", "last-update.dont-delete.json"),
                Path.Combine(Root, "configs", "last-update.json"),
                Path.Combine(Root, "..", ".coa-launcher", "last-update.dont-delete.json"),
                Path.Combine(Root, "..", ".coa-launcher", "last-update.json")
            }.FirstOrDefault(System.IO.File.Exists);
            if (string.IsNullOrEmpty(file)) return "";
            var o = JsonUtil.ReadNode(file) as System.Text.Json.Nodes.JsonObject;
            return o?["version"]?.GetValue<string>() ?? o?["tag"]?.GetValue<string>() ?? "";
        }
        var releaseInfo = JsonUtil.ReadNode(Path.Combine(Root, "RELEASE.json")) as System.Text.Json.Nodes.JsonObject;
        var repackRelease = GetVersionFromLastUpdate();
        if (string.IsNullOrWhiteSpace(repackRelease)) repackRelease = releaseInfo?["releaseId"]?.GetValue<string>() ?? "未标注";

        var summaryLines = new List<string>
        {
            $"COALauncher {typeof(MaintenanceExtrasService).Assembly.GetName().Version} — {DateTime.UtcNow:O}",
            $"{osDesc}\n{ramText}\nCPU: {cpu} x{Environment.ProcessorCount}",
            "",
            gameRoot.Length > 0 ? $"Game: installed, folder {gameRoot}" : "Game: 未设置游戏客户端目录",
            $"Realm address: {clientRealmlist}",
            "",
            $"服务器目录：{(Root.Length > 0 ? Root : "未配置本地服务器")}",
            $"整合包版本：{repackRelease}",
            $"机器人：{(botsVersion.Length > 0 ? botsVersion : "未读取到版本文件")}",
            $"服务：{string.Join("、", serviceStatuses.Select(s => $"{s.Name} {s.State}"))}",
        };
        string summary = Redact(string.Join("\n", summaryLines));

        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void AddEntry(string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            sw.Write(content);
        }
        async Task AddFileAsync(string file, string name)
        {
            if (!File.Exists(file)) return;
            try { AddEntry(name, Redact(await TailTextAsync(file))); } catch { }
        }
        void AddNewestFiles(string dir, int maxCount, string pattern, string zipPrefix)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, pattern).OrderByDescending(f => new FileInfo(f).LastWriteTime).Take(maxCount))
                AddFileAsync(f, $"{zipPrefix}/{Path.GetFileName(f)}").GetAwaiter().GetResult();
        }

        AddEntry("report.txt", summary);
        if (!string.IsNullOrWhiteSpace(gameRoot))
        {
            AddNewestFiles(Path.Combine(gameRoot, "Errors"), 5, "*.txt", "client/Errors");
            AddNewestFiles(Path.Combine(gameRoot, "Logs"), 5, "*.log", "client/Logs");
            AddNewestFiles(Path.Combine(gameRoot, "Logs"), 5, "*.txt", "client/Logs");
        }
        if (Root.Length > 0)
        {
            AddNewestFiles(Path.Combine(Root, "logs"), 12, "launcher-*.log", "server/launcher/logs");
            foreach (var name in new[] { "Errors.log", "Server.log", "Auth.log", "world-console.log", "supervisor.log", "CoaBots.log" })
                await AddFileAsync(Path.Combine(Root, "logs", name), $"server/logs/{name}");
            await AddFileAsync(Path.Combine(Root, "logs", "launcher.log"), "server/logs/launcher.log");
            await AddFileAsync(Path.Combine(Root, "mysql", "logs", "mysql-error.log"), "server/mysql/mysql-error.log");
            var confDir = Path.Combine(Root, "configs");
            if (Directory.Exists(confDir)) AddNewestFiles(Path.Combine(Root, "logs"), 8, "*.log", "server/logs");
        }
        return zipPath;
    }
}
//End By leewheel
