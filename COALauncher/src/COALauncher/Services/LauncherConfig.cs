using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace COALauncher.Services;

public sealed class ServiceConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public string Cwd { get; set; } = ".";
    public int Port { get; set; }
    public bool Console { get; set; }
    public string StopCommand { get; set; } = "";
    public string StopExe { get; set; } = "";
    public List<string> StopArgs { get; set; } = new();
    public int StartTimeout { get; set; } = 120;
    public List<ServiceAlternative> Alternatives { get; set; } = new();
}

public sealed class ServiceAlternative
{
    public string Exists { get; set; } = "";
    public string Label { get; set; } = "";
    public string Exe { get; set; } = "";
    public List<string> Args { get; set; } = new();
}

public sealed class RealmAddress
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "127.0.0.1";
}

//By leewheel 20261214 启动器配置：读取 launcher.config.json（包内 / 服务端 configs 都认），键名与原版一致
public sealed class LauncherConfig
{
    public string AppName { get; set; } = "征服艾泽拉斯 启动器";
    public string Edition { get; set; } = "server";
    public string ClientExecutable { get; set; } = "Ascension.exe";
    public List<string> ProcessNames { get; set; } = new() { "Ascension.exe", "Wow.exe" };
    public List<RealmAddress> Realmlists { get; set; } = new() { new RealmAddress { Name = "本机服务器", Address = "127.0.0.1" } };
    public string GameName { get; set; } = "Conquest of Azeroth";
    public string ServerDescription { get; set; } = "";
    public string FeedUrl { get; set; } = "";
    public string LauncherUpdateUrl { get; set; } = "";
    public string LauncherUpdateRepo { get; set; } = "leewheel/squidbots-launcher";
    public string LauncherUpdateBranch { get; set; } = "main";
    public string UpdateManifestUrl { get; set; } = "";
    //By leewheel 20261214 更新源：GitHub Releases 的 API 地址（国内被墙时可换成自建反代，例：https://gh-api.xxx/repos/leewheel/azerothcore-wotlk-coa/releases）
    public string GithubApi { get; set; } = "";
    //By leewheel 20261230 网络代理模式：auto=自动探测系统代理（默认）、system=强制走系统代理、direct=强制直连
    public string ProxyMode { get; set; } = "auto";
    public string ProxyUrl { get; set; } = "";
    //End By leewheel
    public string DiscordUrl { get; set; } = "";
    public List<ServiceConfig> Services { get; set; } = new();
    public string ConfigSource { get; set; } = "内置默认值";

    public ServiceConfig Service(string id) => Services.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static LauncherConfig Load(AppPaths paths, RepackSettings repack)
    {
        var candidates = new List<string> { Path.Combine(paths.AppDir, "launcher.config.json") };
        if (!string.IsNullOrEmpty(paths.ServerDir))
        {
            candidates.Add(Path.Combine(paths.ServerDir, "configs", "launcher.config.json"));
            candidates.Add(Path.Combine(paths.ServerDir, "Settings", "launcher.config.json"));
        }
        JsonNode node = null;
        string source = null;
        foreach (var file in candidates)
        {
            node = JsonUtil.ReadNode(file);
            if (node != null) { source = file; break; }
        }

        var cfg = new LauncherConfig();
        if (source != null) cfg.ConfigSource = source;
        if (node is JsonObject root)
        {
            cfg.AppName = Str(root["appName"], cfg.AppName);
            cfg.Edition = Str(root["edition"], cfg.Edition);
            cfg.FeedUrl = Str(root["feedUrl"], "");
            cfg.LauncherUpdateUrl = Str(root["launcherUpdateUrl"], "");
            cfg.LauncherUpdateRepo = Str(root["launcherUpdateRepo"], cfg.LauncherUpdateRepo);
            cfg.LauncherUpdateBranch = Str(root["launcherUpdateBranch"], cfg.LauncherUpdateBranch);
            cfg.UpdateManifestUrl = Str(root["updateManifestUrl"], "");
            cfg.GithubApi = Str(root["githubApi"], "");
            cfg.ProxyMode = Str(root["proxyMode"], cfg.ProxyMode);
            cfg.ProxyUrl = Str(root["proxyUrl"], cfg.ProxyUrl);
            cfg.DiscordUrl = Str(root["discordUrl"], "");
            if (root["game"] is JsonObject game)
            {
                cfg.GameName = Str(game["name"], cfg.GameName);
                cfg.ClientExecutable = Str(game["clientExecutable"], cfg.ClientExecutable);
                var names = game["processNames"]?.AsArray();
                if (names != null && names.Count > 0)
                    cfg.ProcessNames = names.Select(n => n?.GetValue<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                var lists = game["realmlists"]?.AsArray();
                if (lists != null && lists.Count > 0)
                {
                    cfg.Realmlists = lists.Where(i => i is JsonObject).Select(i => new RealmAddress
                    {
                        Name = Str(i["name"], Str(i["address"], "127.0.0.1")),
                        Address = Str(i["address"], "127.0.0.1"),
                    }).ToList();
                }
            }
            if (root["server"] is JsonObject server)
            {
                var desc = server["description"];
                cfg.ServerDescription = desc is JsonObject d ? Str(d["zh"], Str(d["en"], "")) : Str(desc, "");
                var services = server["services"]?.AsArray();
                if (services != null && services.Count > 0)
                {
                    cfg.Services = services.Where(s => s is JsonObject).Select(s =>
                    {
                        var svc = new ServiceConfig
                        {
                            Id = Str(s["id"], ""),
                            Name = Str(s["name"], Str(s["id"], "")),
                            Exe = Str(s["exe"], ""),
                            Cwd = Str(s["cwd"], "."),
                            Port = Int(s["port"], 0),
                            Console = Bool(s["console"], false),
                            StopCommand = Str(s["stopCommand"], ""),
                            StopExe = Str(s["stopExe"], ""),
                            StartTimeout = Int(s["startTimeout"], 120),
                        };
                        foreach (var a in s["args"]?.AsArray() ?? new JsonArray()) svc.Args.Add(a?.GetValue<string>() ?? "");
                        foreach (var a in s["stopArgs"]?.AsArray() ?? new JsonArray()) svc.StopArgs.Add(a?.GetValue<string>() ?? "");
                        foreach (var alt in s["alternatives"]?.AsArray() ?? new JsonArray())
                        {
                            if (alt is not JsonObject ao) continue;
                            var item = new ServiceAlternative
                            {
                                Exists = Str(ao["exists"], ""),
                                Label = Str(ao["label"], ""),
                                Exe = Str(ao["start"]?["exe"], ""),
                            };
                            foreach (var a in ao["start"]?["args"]?.AsArray() ?? new JsonArray()) item.Args.Add(a?.GetValue<string>() ?? "");
                            if (!string.IsNullOrEmpty(item.Exists) && !string.IsNullOrEmpty(item.Exe)) svc.Alternatives.Add(item);
                        }
                        return svc;
                    }).Where(s => !string.IsNullOrEmpty(s.Id) && s.Port > 0).ToList();
                }
            }
        }

        if (cfg.Services.Count == 0) cfg.Services = DefaultServices(repack);
        //By leewheel 20261224 端口以 my.ini 为准（老大规则：my.ini 决定 mysqld 真正监听端口），repack.json 仅作兜底
        var iniMysqlPort = ReadMysqlIniPort(paths.ServerDir);
        foreach (var svc in cfg.Services)
        {
            svc.Port = svc.Id switch
            {
                "mysql" when iniMysqlPort > 0 => iniMysqlPort,
                "mysql" when repack.MysqlPort > 0 => repack.MysqlPort,
                "auth" when repack.AuthPort > 0 => repack.AuthPort,
                "world" when repack.WorldPort > 0 => repack.WorldPort,
                _ => svc.Port,
            };
        }
        //End By leewheel
        return cfg;
    }

    //By leewheel 20261224 读取 my.ini [mysqld] 段的 port（与原版 db-config.cjs mysqlPortOf 一致）
    private static int ReadMysqlIniPort(string serverDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(serverDir)) return 0;
            var file = Path.Combine(serverDir, "my.ini");
            if (!File.Exists(file)) return 0;
            var inMysqld = false;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    inMysqld = line.Equals("[mysqld]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inMysqld) continue;
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^port\s*=\s*(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > 0 && p <= 65535) return p;
            }
        }
        catch { }
        return 0;
    }
    //End By leewheel

    private static List<ServiceConfig> DefaultServices(RepackSettings repack) => new()
    {
        new ServiceConfig
        {
            //By leewheel 20261224 MySQL 启动参数对齐官方 1.MySQL.bat（标准 my.ini 绝对路径 + 默认超时对齐原版 960 秒）
            //By leewheel 20261229 加 --no-monitor：MySQL 8.0.12+/9.x Windows 默认在命令行解析前 fork 一个
            //  monitor 父进程（用于支持 SQL RESTART），导致任务管理器出现两个 mysqld.exe。该 fork 发生在读 my.ini
            //  之前，写进 my.ini 无效，必须在启动命令行上禁止，让第二个进程根本不产生。整合包不需要 RESTART。
            Id = "mysql", Name = "MySQL 数据库", Port = repack.MysqlPort > 0 ? repack.MysqlPort : 3396,
            Cwd = ".", Exe = "mysql/bin/mysqld.exe", StartTimeout = 960,
            Args = { "--defaults-file={root}\\my.ini", $"--port={(repack.MysqlPort > 0 ? repack.MysqlPort : 3396)}", "--no-monitor" },
            //End By leewheel
            StopExe = "mysql/bin/mysqladmin.exe", StopArgs = { "--defaults-file=mysql/admin-client.ini", "shutdown" },
        },
        //By leewheel 20261229 老大要求：登录服排到世界服前面。启动顺序本来就是 MySQL → auth → world（见 ServerControl.OrderForStart），
        // 卡片展示顺序（按 Config.Services 顺序）原来 world 在前，与启动顺序不符；调成与启动顺序一致：先登录服后世界服。
        new ServiceConfig
        {
            Id = "auth", Name = "登录服务器", Port = repack.AuthPort > 0 ? repack.AuthPort : 3724,
            Cwd = ".", Exe = "authserver.exe", StartTimeout = 120,
        },
        new ServiceConfig
        {
            Id = "world", Name = "世界服务器", Port = repack.WorldPort > 0 ? repack.WorldPort : 8085,
            Cwd = ".", Exe = "worldserver.exe", Console = true, StartTimeout = 600,
            StopCommand = "server shutdown 1s 0",
        },
    };

    private static string Str(JsonNode node, string fallback)
    {
        try { return node?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    private static int Int(JsonNode node, int fallback)
    {
        try { return node == null ? fallback : node.GetValue<int>(); } catch { return fallback; }
    }

    private static bool Bool(JsonNode node, bool fallback)
    {
        try { return node == null ? fallback : node.GetValue<bool>(); } catch { return fallback; }
    }
}

//By leewheel 20261214 整合包自述文件 Settings/repack.json
public sealed class RepackSettings
{
    public int MysqlPort { get; set; }
    public int AuthPort { get; set; }
    public int WorldPort { get; set; }
    public int RaPort { get; set; }
    public int SoapPort { get; set; }
    public string RaUsername { get; set; } = "local";
    public string RaPassword { get; set; } = "local";
    public string CoreVersion { get; set; } = "";
    public string Edition { get; set; } = "";

    //By leewheel 20270102 核心版本唯一权威源：任何地方刷新后广播，顶栏/首页副标题/首页卡片/设置页/BUG页同步更新
    public static event Action? Changed;

    /// <summary>重新读取 worldserver.exe 实际更新时间并同步到全局 Repack.CoreVersion，然后广播变更。</summary>
    public static string RefreshCurrent(string serverDir)
    {
        var s = Load(serverDir);
        var cur = AppServices.Current?.Repack;
        if (cur != null && !string.IsNullOrWhiteSpace(s.CoreVersion))
            cur.CoreVersion = s.CoreVersion;
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d != null && !d.CheckAccess()) d.BeginInvoke(new Action(() => Changed?.Invoke()));
        else Changed?.Invoke();
        return cur?.CoreVersion ?? s.CoreVersion;
    }
    //End By leewheel

    public static RepackSettings Load(string serverDir)
    {
        var file = Path.Combine(serverDir ?? "", "Settings", "repack.json");
        var node = JsonUtil.ReadNode(file);
        var s = new RepackSettings();
        if (node is JsonObject o)
        {
            s.MysqlPort = Int(o["mysqlPort"], 0);
            s.AuthPort = Int(o["authPort"], 0);
            s.WorldPort = Int(o["worldPort"], 0);
            s.RaPort = Int(o["raPort"], 0);
            s.SoapPort = Int(o["soapPort"], 0);
            s.RaUsername = o["raUsername"]?.GetValue<string>() ?? "local";
            s.RaPassword = o["raPassword"]?.GetValue<string>() ?? "local";
            s.CoreVersion = o["coreVersion"]?.GetValue<string>() ?? "";
            s.Edition = o["edition"]?.GetValue<string>() ?? "";
        }
        //By leewheel 20261227 核心版本不直接信 repack.json 的占位值（实弹 9.9 一直不变）：
        //以同目录 worldserver.exe 的实际更新时间（形如 2026.12.26）为准，并与首页「核心 已更新」卡片同源；
        //即使没有 repack.json 也能从核心 exe 得出真实版本
        s.CoreVersion = ResolveCoreVersion(serverDir, s.CoreVersion);
        return s;
    }

    //By leewheel 20261227 读取核心 exe 实际更新时间作为核心版本显示；没有 exe 才回退 repack.json 声明
    private static string ResolveCoreVersion(string serverDir, string declared)
    {
        try
        {
            var exe = Path.Combine(serverDir ?? "", "worldserver.exe");
            if (File.Exists(exe))
            {
                var stamp = File.GetLastWriteTime(exe);
                if (stamp.Year >= 2020 && stamp <= DateTime.Now.AddDays(1))
                    return stamp.ToString("yyyy.MM.dd");
            }
        }
        catch { }
        return declared;
    }
    //End By leewheel

    private static int Int(JsonNode node, int fallback)
    {
        try { return node == null ? fallback : node.GetValue<int>(); } catch { return fallback; }
    }
}