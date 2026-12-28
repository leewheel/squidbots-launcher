using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace COALauncher.Services;

public sealed class ClientInfo
{
    public bool Exists { get; set; }
    public string Root { get; set; } = "";
    public string Executable { get; set; } = "";
    public bool ExecutableExists { get; set; }
    public string RealmlistState { get; set; } = "missing";
    public string RealmlistValue { get; set; } = "";
    public string RealmlistExpected { get; set; } = "";
    public List<string> RealmlistFiles { get; set; } = new();
    public bool Running { get; set; }
    public long CacheBytes { get; set; }
    public string Resolution { get; set; } = "";
}

//By leewheel 20261214 客户端：路径识别、realmlist 读写、启动游戏、分辨率、设置备份、清缓存
public sealed class ClientService
{
    private static readonly Regex RealmlistRule = new(@"^\s*set\s+realmlist\s+""?([^""\r\n]*?)""?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private readonly AppPaths _paths;
    private readonly LauncherConfig _config;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;
    //By leewheel 20261228 读取玩家在设置页选的 32/64 位客户端
    private readonly SettingsStore _settings;
    //End By leewheel

    public ClientService(AppPaths paths, LauncherConfig config, RepackSettings repack, AppLog log, SettingsStore settings = null)
    {
        _paths = paths;
        _config = config;
        _repack = repack;
        _log = log;
        //By leewheel 20261228 注入设置仓库，实时取当前 ClientBits
        _settings = settings;
        //End By leewheel
    }

    public string Root => _paths.ClientDir ?? "";
    private int AuthPort => _repack.AuthPort > 0 ? _repack.AuthPort : 3724;
    private string ExpectedRealmlist => AuthPort != 3724 ? $"127.0.0.1:{AuthPort}" : "127.0.0.1";

    //By leewheel 20261214 客户端根目录纠偏：玩家可能选到包根（含 Game\），真正的客户端在 Game 下某个子目录里，
    // 这里按「有 Data / 有游戏程序」自动往下找一层，chs 汉化客户端优先
    public string ActualRoot()
    {
        if (string.IsNullOrEmpty(Root)) return "";
        if (Sound(Root)) return Root;
        var game = Path.Combine(Root, "Game");
        if (!Directory.Exists(game)) return Root;
        if (Sound(game)) return game;
        try
        {
            var candidates = Directory.EnumerateDirectories(game)
                .Where(Sound)
                .OrderByDescending(d => d.Contains("chs", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.Contains("CoA Client", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count > 0) return candidates[0];
        }
        catch { }
        return Root;

        static bool Sound(string dir)
        {
            try
            {
                return Directory.Exists(Path.Combine(dir, "Data"))
                       || File.Exists(Path.Combine(dir, "Ascension.exe"))
                       //By leewheel 20261228 识别 64 位客户端目录
                       || File.Exists(Path.Combine(dir, "CoA64.exe"))
                       //End By leewheel
                       || File.Exists(Path.Combine(dir, "Wow.exe"))
                       || File.Exists(Path.Combine(dir, "Wow-64.exe"));
            }
            catch { return false; }
        }
    }

    //By leewheel 20261228 玩家选中的客户端程序名：32 位 = Ascension.exe，64 位 = CoA64.exe
    public string SelectedExecutableName => _settings?.Current.ClientBits == "64" ? "CoA64.exe" : "Ascension.exe";
    //End By leewheel

    //By leewheel 20261228 严格按设置页选中的那一个 exe 启动，找不到就报错，不偷偷回退到另一个位数（保证二选一互斥）
    public string FindExecutable()
    {
        var root = ActualRoot();
        return Path.Combine(root, SelectedExecutableName);
    }
    //End By leewheel

    public async Task<ClientInfo> InfoAsync()
    {
        var root = ActualRoot();
        var info = new ClientInfo { Root = root, Exists = Directory.Exists(root) };
        info.Executable = FindExecutable();
        info.ExecutableExists = File.Exists(info.Executable);
        var files = ReadRealmlistFiles();
        info.RealmlistFiles = files.Select(f => f.file).ToList();
        info.RealmlistValue = files.FirstOrDefault().value ?? "";
        info.RealmlistExpected = ExpectedRealmlist;
        info.RealmlistState = !files.Any() ? "missing"
            : files.All(f => Good(f.value)) ? "ok" : "wrong";
        //By leewheel 20261228 进程检测覆盖两个客户端 exe，避免切到 64 位后仍显示「游戏未运行」
        var names = (_config.ProcessNames ?? new List<string>())
            .Concat(new[] { "Ascension.exe", "CoA64.exe" })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        //End By leewheel
        var rows = await ProcessTable.RowsAsync();
        info.Running = rows.Any(r => names.Contains(r.Name, StringComparer.OrdinalIgnoreCase));
        info.CacheBytes = DirSize(Path.Combine(root, "Cache"));
        info.Resolution = ReadResolution();
        return info;

        bool Good(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var parts = value.Trim().ToLowerInvariant().Split(':');
            var host = parts[0];
            var port = parts.Length > 1 && int.TryParse(parts[1], out var p) ? p : 3724;
            return (host == "127.0.0.1" || host == "localhost") && port == AuthPort;
        }
    }

    public List<(string file, string value)> ReadRealmlistFiles()
    {
        var list = new List<(string, string)>();
        var root = ActualRoot();
        void Read(string relative)
        {
            try
            {
                var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) return;
                var match = RealmlistRule.Match(File.ReadAllText(path));
                if (match.Success) list.Add((relative, match.Groups[1].Value.Trim()));
            }
            catch { }
        }
        Read("WTF/Config.wtf");
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.Combine(root, "Data")))
            {
                var name = Path.GetFileName(dir);
                if (Regex.IsMatch(name, "^[a-z]{2}[A-Z]{2}$")) Read($"Data/{name}/realmlist.wtf");
            }
        }
        catch { }
        Read("realmlist.wtf");
        return list;
    }

    public async Task<string> ConfigureRealmlistAsync(string address = null)
    {
        var root = ActualRoot();
        var value = string.IsNullOrWhiteSpace(address) ? ExpectedRealmlist : address.Trim();
        if (!Regex.IsMatch(value, @"^[A-Za-z0-9.\-]{1,253}(:\d{1,5})?$"))
            throw new InvalidOperationException("realmlist 地址不合法。");
        var desired = $"set realmlist {value}\r\n";
        var targets = new List<string>();
        if (File.Exists(Path.Combine(root, "realmlist.wtf"))) targets.Add("realmlist.wtf");
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(Path.Combine(root, "Data")))
                if (Regex.IsMatch(Path.GetFileName(dir), "^[a-z]{2}[A-Z]{2}$")) targets.Add($"Data/{Path.GetFileName(dir)}/realmlist.wtf");
        }
        catch { }
        if (targets.Count == 0) targets.Add("realmlist.wtf");

        foreach (var relative in targets)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            var current = File.Exists(path) ? await File.ReadAllTextAsync(path) : "";
            if (current == desired) continue;
            if (!string.IsNullOrEmpty(current)) BackupOnce(root, relative, current);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            await File.WriteAllTextAsync(path, desired, new UTF8Encoding(false));
        }

        var config = Path.Combine(root, "WTF", "Config.wtf");
        if (File.Exists(config))
        {
            var text = await File.ReadAllTextAsync(config);
            var updated = Regex.Replace(text, @"^SET realmlist .*$", $"SET realmList \"{value}\"", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (updated != text)
            {
                BackupOnce(root, "WTF/Config.wtf", text);
                await File.WriteAllTextAsync(config, updated, new UTF8Encoding(false));
            }
        }
        _log.Info($"已把客户端 realmlist 指向 {value}（{root}）");
        return value;
    }

    public async Task<string> LaunchGameAsync()
    {
        var exe = FindExecutable();
        //By leewheel 20261228 明确提示选中的客户端 exe 缺失（不自动换另一个位数）
        if (!File.Exists(exe)) throw new InvalidOperationException($"找不到所选的{(_settings?.Current.ClientBits == "64" ? "64" : "32")}位游戏客户端：{exe}");
        //End By leewheel
        //By leewheel 20261228 防双开同时认两个客户端进程，避免 32/64 位互相重复启动
        var names = (_config.ProcessNames ?? new List<string>())
            .Concat(new[] { "Ascension.exe", "CoA64.exe", Path.GetFileName(exe) })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        //End By leewheel
        var rows = await ProcessTable.RowsAsync(true);
        if (rows.Any(r => names.Contains(r.Name, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("游戏已经在运行了。");
        //By leewheel 20261228 中文 locale 下客户端要求 Data\zhCN 基础档存在；缺失时本地自动复制补齐（不含 patch-zhCN）
        ZhCnLocaleHelper.EnsureZhCnArchives(ActualRoot(), _log);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = ActualRoot(),
            UseShellExecute = true,
            Verb = "open",
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("游戏没有启动起来。");
        _log.Info($"已启动游戏（PID {p.Id}）：{exe}");
        return exe;
    }

    public string ReadResolution()
    {
        try
        {
            var config = Path.Combine(ActualRoot(), "WTF", "Config.wtf");
            if (!File.Exists(config)) return "";
            var text = File.ReadAllText(config);
            var match = Regex.Match(text, @"SET\s+gxResolution\s+""([^""]+)""", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : "";
        }
        catch { return ""; }
    }

    /// <summary>按主屏分辨率刷新 Config.wtf 的 gxResolution（游戏窗口与屏幕对齐）。</summary>
    public async Task<string> ApplyResolutionAsync()
    {
        var root = ActualRoot();
        var config = Path.Combine(root, "WTF", "Config.wtf");
        if (!File.Exists(config)) throw new InvalidOperationException("客户端还没有 WTF/Config.wtf，先启动一次游戏。");
        var width = (int)SystemParameters.PrimaryScreenWidth;
        var height = (int)SystemParameters.PrimaryScreenHeight;
        var text = await File.ReadAllTextAsync(config);
        var value = $"{width}x{height}";
        var updated = Regex.IsMatch(text, @"SET\s+gxResolution\s+""[^""]*""", RegexOptions.IgnoreCase)
            ? Regex.Replace(text, @"SET\s+gxResolution\s+""[^""]*""", $"SET gxResolution \"{value}\"", RegexOptions.IgnoreCase)
            : text.TrimEnd() + $"\r\nSET gxResolution \"{value}\"\r\n";
        BackupOnce(root, "WTF/Config.wtf", text);
        await File.WriteAllTextAsync(config, updated, new UTF8Encoding(false));
        _log.Info($"已把游戏分辨率写成 {value}");
        return value;
    }

    // ---------------------------------------------------------------- 设置备份
    public string BackupRoot => Path.Combine(ActualRoot(), ".coa-launcher", "settings-backups");

    public List<BackupEntry> SettingsBackups()
    {
        var list = new List<BackupEntry>();
        if (!Directory.Exists(BackupRoot)) return list;
        foreach (var dir in Directory.EnumerateDirectories(BackupRoot))
        {
            var info = new DirectoryInfo(dir);
            list.Add(new BackupEntry
            {
                Name = info.Name,
                Path = dir,
                CreatedAt = info.CreationTime,
                Size = info.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length),
            });
        }
        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public BackupEntry BackupSettings(string label = "manual")
    {
        var root = ActualRoot();
        var wtf = Path.Combine(root, "WTF");
        if (!Directory.Exists(wtf)) throw new InvalidOperationException("客户端没有 WTF 目录，先启动一次游戏。");
        var name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{label}";
        var target = Path.Combine(BackupRoot, name);
        Directory.CreateDirectory(target);
        CopyDir(wtf, Path.Combine(target, "WTF"));
        var interfaceDir = Path.Combine(root, "Interface", "WTF");
        if (Directory.Exists(interfaceDir)) CopyDir(interfaceDir, Path.Combine(target, "Interface-WTF"));
        _log.Info("已备份游戏设置：" + name);
        return new BackupEntry { Name = name, Path = target, CreatedAt = DateTime.Now, Size = 0 };
    }

    public void RestoreSettings(BackupEntry entry)
    {
        if (!Directory.Exists(entry.Path)) throw new InvalidOperationException("设置备份不存在。");
        var wtf = Path.Combine(entry.Path, "WTF");
        if (Directory.Exists(wtf))
        {
            var dst = Path.Combine(ActualRoot(), "WTF");
            if (Directory.Exists(dst)) BackupOnceDir(dst);
            CopyDir(wtf, dst, true);
        }
        _log.Info("已恢复游戏设置：" + entry.Name);
    }

    private void BackupOnce(string root, string relative, string content)
    {
        try
        {
            var file = Path.Combine(root, ".coa-launcher", "realmlist-backup", relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, content, new UTF8Encoding(false));
        }
        catch { }
    }

    private void BackupOnceDir(string dir)
    {
        try
        {
            var target = Path.Combine(ActualRoot(), ".coa-launcher", "settings-backups", $"{DateTime.Now:yyyyMMdd-HHmmss}-auto");
            if (!Directory.Exists(target)) CopyDir(dir, Path.Combine(target, "WTF"));
        }
        catch { }
    }

    public void ClearCache()
    {
        var cache = Path.Combine(ActualRoot(), "Cache");
        if (Directory.Exists(cache)) Directory.Delete(cache, true);
        _log.Info("已清空客户端 Cache。");
    }

    private static void CopyDir(string source, string target, bool clean = false)
    {
        if (clean && Directory.Exists(target)) Directory.Delete(target, true);
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, target));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, target), true);
    }

    private static long DirSize(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return 0;
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }
}