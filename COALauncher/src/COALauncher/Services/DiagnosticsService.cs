using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class DiagnosticItem
{
    public string Level { get; set; } = "ok";   // ok / warn / error / info
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string FixId { get; set; } = "";
    public string FixLabel { get; set; } = "";
    public string Category { get; set; } = "";
}

//By leewheel 20261214 诊断：把“为什么起不来”翻成一条条看得懂、能修的检查项
public sealed class DiagnosticsService
{
    private readonly AppPaths _paths;
    private readonly LauncherConfig _config;
    private readonly RepackSettings _repack;
    private readonly ServerControl _server;
    private readonly ClientService _client;
    private readonly AppLog _log;

    public DiagnosticsService(AppPaths paths, LauncherConfig config, RepackSettings repack, ServerControl server, ClientService client, AppLog log)
    {
        _paths = paths;
        _config = config;
        _repack = repack;
        _server = server;
        _client = client;
        _log = log;
    }

    public async Task<List<DiagnosticItem>> RunAsync()
    {
        var items = new List<DiagnosticItem>();
        var root = _paths.ServerDir;
        //By leewheel 20261214 分段计时：诊断里有几处要碰几 GB 的档和外部进程，卡住时得能看出是哪一段
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string stage) => _log.Info($"诊断进度：{stage}（{watch.ElapsedMilliseconds} ms）");
        Mark("开始");

        // 1. 目录
        items.Add(Directory.Exists(root)
            ? Ok("服务端目录", root)
            : Error("服务端目录不存在", $"没有找到 {root}。整合包不完整，或者启动器放错了位置。", "create-dirs", "创建目录"));

        if (!string.IsNullOrEmpty(root) && ContainsChinese(root))
            items.Add(Error("运行目录含中文", "服务端在中文路径下会读不到文件，请把整合包移到纯英文路径（例如 D:\\Games\\COA）。", "", ""));

        // 2. 关键文件
        foreach (var (name, relative) in new[]
        {
            ("世界服务器", "worldserver.exe"),
            ("登录服务器", "authserver.exe"),
            ("MySQL 服务", @"mysql\bin\mysqld.exe"),
            ("MySQL 客户端", @"mysql\bin\mysql.exe"),
            ("备份工具", @"mysql\bin\mysqldump.exe"),
            ("MySQL 配置", "my.ini"),
            ("数据库客户端配置", @"mysql\admin-client.ini"),
            ("世界服配置", @"configs\worldserver.conf"),
            ("登录服配置", @"configs\authserver.conf"),
            ("整合包自述", @"Settings\repack.json"),
        })
        {
            var full = Path.Combine(root, relative);
            items.Add(File.Exists(full)
                ? Ok(name, relative)
                : Warn(name + "缺失", $"{relative} 不存在。整合包不完整，先跑一次检查更新或重装。".Trim()));
        }

        // 3. 端口
        var ports = await _server.ScanPortsAsync();
        Mark("端口扫描完成");
        foreach (var port in ports)
        {
            if (port.State == "foreign")
                items.Add(Error($"{port.Name} 端口被占用", $"端口 {port.Port} 被 {(string.IsNullOrEmpty(port.Other) ? "PID " + port.Pid : port.Other)} 占着，服务起不来。", "kill-port:" + port.Port, "结束占用进程"));
            else if (port.State == "running") items.Add(Ok($"{port.Name} 端口", $"端口 {port.Port} 正常监听"));
            else items.Add(Info($"{port.Name} 端口", $"端口 {port.Port} 空闲"));
        }

        // 4. 数据库
        var mysqlOpen = await PortUtil.IsOpenAsync(_repack.MysqlPort > 0 ? _repack.MysqlPort : 3396);
        if (!mysqlOpen)
        {
            items.Add(Info("数据库连通性", "MySQL 没有启动，启动服务器后会自动检查。"));
        }
        else
        {
            var db = new MySqlClient(root, _repack.MysqlPort);
            try
            {
                var own = await db.IsOwnServerAsync();
                items.Add(own ? Ok("数据库归属", "当前端口上的 MySQL 就是本整合包自己的库")
                    : Error("数据库归属不对", "这个端口上的 MySQL 是别的整合包的库。先停掉它，否则备份/更新会写错库。", "", ""));
                if (own)
                {
                    foreach (var name in new[] { "acore_auth", "acore_world", "acore_characters" })
                        items.Add(await db.DatabaseExistsAsync(name)
                            ? Ok("数据库 " + name, "存在")
                            : Error("数据库 " + name + " 缺失", "游戏数据库不完整，先跑一次数据库导入。"));
                }
            }
            catch (Exception ex)
            {
                items.Add(Error("数据库连接失败", ex.Message));
            }
        }

        // 5. 客户端
        var client = await _client.InfoAsync();
        Mark("客户端信息完成");
        if (!client.Exists)
            items.Add(Warn("客户端目录", "没有找到客户端目录，游戏相关功能不可用。", "locate-client", "选择客户端目录"));
        else
        {
            items.Add(client.ExecutableExists ? Ok("游戏客户端", client.Executable) : Warn("游戏可执行文件", "找不到 " + client.Executable, "locate-client", "选择客户端目录"));
            if (client.RealmlistState == "ok") items.Add(Ok("realmlist", "已指向本机登录服（" + client.RealmlistExpected + "）"));
            else if (client.RealmlistState == "wrong") items.Add(Warn("realmlist 不对", $"当前是 {client.RealmlistValue}，应为 {client.RealmlistExpected}。", "fix-realmlist", "一键修正"));
            else items.Add(Warn("realmlist 缺失", "客户端里没有 realmlist，进游戏会连不上。", "fix-realmlist", "一键写入"));
        }

        //By leewheel 20261215 客户端完整性：原版 dir-integrity.cjs 的判据（四个基础 MPQ + 至少一个补丁档 + 语言目录 + Interface/WTF）
        if (client.Exists)
        {
            var croot = client.Root;
            var data = Path.Combine(croot, "Data");
            if (!Directory.Exists(data))
                items.Add(Error("客户端 Data 目录缺失", $"没有 {data}。客户端不是完整的一份游戏目录。"));
            else
            {
                var maps = new[] { "common.MPQ", "common-2.MPQ", "expansion.MPQ", "lichking.MPQ" };
                var noMap = maps.Where(m => !File.Exists(Path.Combine(data, m))).ToList();
                items.Add(noMap.Count == 0
                    ? Ok("客户端基础数据", "common / common-2 / expansion / lichking 四个 MPQ 都在")
                    : Error("客户端基础数据缺失", "缺 " + string.Join("、", noMap) + "。这一份客户端跑不起来，换一份完整的。"));
                var patches = Directory.EnumerateFiles(data, "patch-*.mpq").Count()
                              + Directory.EnumerateFiles(data, "patch-*.MPQ").Count();
                items.Add(patches > 0
                    ? Ok("客户端补丁档", $"Data 下有 {patches} 个补丁档")
                    : Error("客户端没有补丁档", "Data 下至少要有一个 patch-*.MPQ，否则 COA 的内容全都看不到。", "open-mpq", "去资源页看补丁档"));
                var locales = new[] { "enUS", "zhCN", "zhTW", "enGB", "koKR", "frFR", "deDE", "esES", "ruRU" };
                items.Add(locales.Any(l => Directory.Exists(Path.Combine(data, l)))
                    ? Ok("客户端语言目录", "Data 下有语言目录")
                    : Warn("客户端语言目录缺失", "Data 下没有 enUS/zhCN 之类的语言目录，界面文字可能是空白。"));
            }
            if (!Directory.Exists(Path.Combine(croot, "Interface")))
                items.Add(Warn("插件目录缺失", "没有 Interface\\，插件（含 SquidBotsLite）都用不了。"));
            if (!Directory.Exists(Path.Combine(croot, "WTF")))
                items.Add(Info("存档目录", "没有 WTF\\，第一次进游戏会自动建。"));
        }
        Mark("客户端完整性完成");

        //By leewheel 20261224 防火墙检查改按真实 netsh GBK 输出与原版规则名（SquidBots <目录> ports / COA-Launcher-<port>）识别
        try
        {
            var open = new List<string>();
            var closed = new List<string>();
            foreach (var (name, port) in new[]
                     {
                         ("登录服", _repack.AuthPort > 0 ? _repack.AuthPort : 3724),
                         ("世界服", _repack.WorldPort > 0 ? _repack.WorldPort : 8085),
                     })
            {
                var exists = await FirewallRuleExistsAsync(port);
                if (exists) open.Add($"{name} {port}");
                else closed.Add($"{name} {port}");
            }
            if (closed.Count == 0)
                items.Add(Ok("防火墙", "登录服/世界服端口都已放行：" + string.Join("、", open)));
            else
                items.Add(Warn("防火墙没有放行", $"未放行：{string.Join("、", closed)}。只在自己电脑玩不用管；要别人连进来就得放行（需要管理员授权）。",
                    "open-firewall", "一键放行端口"));
        }
        catch (Exception ex)
        {
            items.Add(Info("防火墙", "读不到防火墙状态：" + ex.Message));
        }
        Mark("防火墙检查完成");

        // 6. MPQ 补丁档
        try
        {
            var mpq = new Mpq.MpqService(_paths, _log, _client);
            var archives = mpq.FindArchives();
            if (archives.Count == 0) items.Add(Info("MPQ 补丁档", "客户端 Data 下没有补丁档（纯服务端整合包可忽略）。"));
            else
            {
                //By leewheel 20261214 只打开注入目标档（patch-ZZN.mpq）和体积最大的补丁档，最多 3 个：
                // 客户端里有几十个补丁档，其中 patch-I.MPQ 单是 SFileOpenArchive 就要 37 秒，
                // 逐个打开会让诊断页几十秒空白（玩家会以为卡死）。其余档只看文件系统大小。
                var targets = new List<Mpq.ArchiveInfo>();
                var zzn = archives.FirstOrDefault(a => string.Equals(a.Name, "patch-ZZN.mpq", StringComparison.OrdinalIgnoreCase));
                if (zzn != null) targets.Add(zzn);
                foreach (var big in archives.Where(a => a.Name.StartsWith("patch", StringComparison.OrdinalIgnoreCase) && a != zzn)
                             .OrderByDescending(a => a.Bytes).Take(2))
                    targets.Add(big);

                var broken = new List<string>();
                foreach (var archive in targets)
                {
                    try
                    {
                        var info = mpq.Inspect(archive.Path);
                        if (!string.IsNullOrEmpty(info.Error)) broken.Add($"{info.Name}（{info.Error}）");
                        //By leewheel 20261225 接近 4 GB 不再一律报警：先读 MPQ 头判断格式版本，只有「暴雪原版 V1」（formatVersion=0，32 位偏移）才会在 4GB 上限翻车；
                        // V2/V3/V4（formatVersion≥1，带 64 位高偏移表）超过 4GB 也正常，不报错。
                        else if (info.Bytes > 3758096384L && Mpq.MpqService.IsLegacyMpqV1(archive.Path))
                            items.Add(Warn("补丁档接近 4 GB", $"{info.Name} 已 {info.Bytes / 1073741824.0:0.00} GB，且是暴雪原版 MPQ V1（formatVersion=0，只有 32 位偏移），超过 4 GB 会读错，建议重排或分档。"));
                        //End By leewheel
                    }
                    catch (Exception ex) { broken.Add($"{archive.Name}（{ex.Message}）"); }
                }
                var targets2 = string.Join("、", targets.Select(t => t.Name));
                items.Add(broken.Count == 0
                    ? Ok("MPQ 补丁档", archives.Count == 0 ? "没有补丁档" : $"共 {archives.Count} 个档；抽查 {targets2} 可正常读取")
                    : Error("MPQ 补丁档损坏", string.Join("；", broken)));
            }
        }
        catch (Exception ex)
        {
            items.Add(Warn("MPQ 组件", ex.Message));
        }
        Mark("MPQ 检查完成");

        // 7. 磁盘空间
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(root) ?? "C:\\");
            var free = drive.AvailableFreeSpace / 1073741824.0;
            items.Add(free < 5 ? Warn("磁盘空间", $"{drive.Name} 只剩 {free:0.0} GB，更新与备份可能失败。")
                : Ok("磁盘空间", $"{drive.Name} 剩余 {free:0.0} GB"));
        }
        catch { }

        // 8. 日志里的错误
        try
        {
            foreach (var name in new[] { "Server.log", "Errors.log" })
            {
                var file = Path.Combine(root, name);
                if (!File.Exists(file)) continue;
                //By leewheel 20261226 只读日志末尾 256KB，不再 File.ReadAllLines 整读几百 MB 的 Server.log 把内存和 GC 拖爆
                string[] lines;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var take = (int)Math.Min(fs.Length, 256 * 1024);
                    if (take <= 0) continue;
                    fs.Seek(-take, SeekOrigin.End);
                    var buf = new byte[take];
                    var read = 0;
                    while (read < take) { var n = fs.Read(buf, read, take - read); if (n <= 0) break; read += n; }
                    var text = ServerControl.DecodeLog(read == take ? buf : buf.Take(read).ToArray());
                    lines = text.Replace("\r\n", "\n").Split('\n');
                }
                var errors = lines.Where(l => Regex.IsMatch(l, @"\b(ERROR|FATAL|错误)\b")).TakeLast(3).ToList();
                //End By leewheel
                if (errors.Count > 0)
                    items.Add(Warn(name + " 里有错误", string.Join("\n", errors), "open-logs", "打开日志"));
            }
        }
        catch { }

        // 9. 国度
        try
        {
            var realms = new RealmService(_paths, _config, _repack, _log);
            var list = await realms.ListAsync();
            if (list.Count > 0)
                items.Add(Ok("国度", $"{list.Count} 个国度：{string.Join("、", list.Select(r => r.Name))}"));
        }
        catch { }

        Mark("国度检查完成，共 " + items.Count + " 项");

        //By leewheel 20261216 机器人专项（原版 verify 的 bots 一组）：配置读对了没、账号够不够、mmaps 在不在
        try
        {
            var botsDir = Path.Combine(root, "CoA-Bots");
            var botsConf = Path.Combine(root, "configs", "modules", "playerbots.conf");
            if (!Directory.Exists(botsDir))
                items.Add(Error("机器人模块没装", $"没有 {botsDir}。机器人相关功能全都用不了。", "open-modules", "去模块页看"));
            else if (!File.Exists(botsConf))
                items.Add(Error("机器人配置缺失", $"没有 {botsConf}。世界服起来后机器人一个都不会有。"));
            else
            {
                var text = File.ReadAllText(botsConf);
                var enabled = Regex.Match(text, @"^[ \t]*AiPlayerbot\.Enabled[ \t]*=[ \t]*(.+)$", RegexOptions.Multiline)?.Groups[1].Value.Trim();
                var min = Regex.Match(text, @"^[ \t]*AiPlayerbot\.MinRandomBots[ \t]*=[ \t]*(\d+)", RegexOptions.Multiline)?.Groups[1].Value;
                var max = Regex.Match(text, @"^[ \t]*AiPlayerbot\.MaxRandomBots[ \t]*=[ \t]*(\d+)", RegexOptions.Multiline)?.Groups[1].Value;
                items.Add(enabled == "0"
                    ? Warn("机器人被关掉了", "playerbots.conf 里 AiPlayerbot.Enabled = 0，进游戏看不到机器人。", "", "")
                    : Ok("机器人配置", $"已开启，随机机器人区间 {min ?? "?"} – {max ?? "?"} 人"));

                var db = new MySqlClient(root, _repack.MysqlPort > 0 ? _repack.MysqlPort : 3396);
                try
                {
                    var accounts = await db.QueryScalarAsync("SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE 'rnd%'", 15000);
                    items.Add(int.TryParse(accounts, out var count) && count > 0
                        ? Ok("机器人账号", $"auth 库里 {count} 个机器人账号")
                        : Error("机器人账号是空的", "auth 库里没有 rnd 开头的账号，机器人会在第一次启动时才建；如果一直没建出来，检查 AccountCreate 相关日志。"));
                }
                catch (Exception ex) { items.Add(Info("机器人账号", "查不到（数据库没开？）：" + ex.Message)); }
            }

            // mmaps 是机器人寻路的地图数据：缺了机器人会站着不动
            var mmaps = Path.Combine(root, "ClientData", "mmaps");
            items.Add(Directory.Exists(mmaps)
                ? Ok("寻路数据 mmaps", "mmaps 目录在")
                : Warn("缺少 mmaps", $"没有 {mmaps}。机器人会站着不动、副本队也带不起来；首页的「装配」会下载或生成它。", "open-mpq", "去资源页看"));
        }
        catch (Exception ex) { items.Add(Info("机器人检查", ex.Message)); }
        Mark("机器人检查完成");

        //By leewheel 20261216 登录端口 3724 常被 Windows 保留给别的服务（原版 verify 的端口保留区检查）
        try
        {
            var (code, output) = await RunAsync("netsh", "interface ipv4 show excludedportrange protocol=tcp");
            if (code == 0)
            {
                var authPort = _repack.AuthPort > 0 ? _repack.AuthPort : 3724;
                var hit = Regex.Matches(output, @"(\d+)\s+(\d+)")
                    .Select(m => (start: int.Parse(m.Groups[1].Value), end: int.Parse(m.Groups[2].Value)))
                    .FirstOrDefault(r => authPort >= r.start && authPort <= r.end);
                items.Add(hit.end > 0
                    ? Error("登录端口被系统占用", $"端口 {authPort} 落在 Windows 保留段 {hit.start}-{hit.end} 里，登录服起不来。用管理员执行：net stop winnat 后重试，或把 authserver 端口改到保留段外。")
                    : Ok("系统保留端口", $"登录端口 {authPort} 不在 Windows 保留段里"));
            }
        }
        catch (Exception ex) { items.Add(Info("保留端口", ex.Message)); }
        Mark("端口保留区检查完成");

        //By leewheel 20261216 日志体积与崩溃归档（原版 verify 的 logs / crash 项）
        try
        {
            foreach (var name in new[] { "Server.log", "Errors.log" })
            {
                var file = Path.Combine(root, name);
                if (!File.Exists(file)) continue;
                var mb = new FileInfo(file).Length / 1048576.0;
                if (mb > 64)
                    items.Add(Warn(name + " 太大", $"{mb:0} MB。日志 appender 已经是截断模式，说明这一次运行写了很久；需要时清空它。", "open-logs", "打开日志"));
            }
            foreach (var cdir in new[] { "CrashDumps", "Crashes", @"Core\Crashes", @"CoA-Bots\Core\Crashes" })
            {
                var crash = Path.Combine(root, cdir);
                if (!Directory.Exists(crash)) continue;
                var recent = Directory.GetFiles(crash).Where(f => Regex.IsMatch(f, @"\.(txt|dmp)$", RegexOptions.IgnoreCase)).Select(f => new FileInfo(f)).Count(f => (DateTime.Now - f.LastWriteTime).TotalDays <= 7);
                if (recent > 0) items.Add(Warn("最近有崩溃报告", $"7 天内 {crash} 有 {recent} 个崩溃文件（.txt/.dmp）。可归档到 archive 子目录不再计数。", "archive-crashes", "归档崩溃报告"));
            }
        }
        catch { }
        Mark("日志与崩溃检查完成");

        return items;
    }

    public async Task<string> FixAsync(string fixId)
    {
        if (string.IsNullOrEmpty(fixId)) return "";
        if (fixId.StartsWith("kill-port:"))
        {
            var port = int.Parse(fixId.Split(':')[1]);
            var pid = await _server.KillPortOwnerAsync(port);
            return $"已结束占用端口 {port} 的进程（PID {pid}）。";
        }
        switch (fixId)
        {
            case "create-dirs":
                foreach (var dir in new[] { _paths.ServerDir, Path.Combine(_paths.ServerDir, "logs"), Path.Combine(_paths.ServerDir, "Backups"), Path.Combine(_paths.ServerDir, ".state") })
                    Directory.CreateDirectory(dir);
                return "已创建缺失的目录。";
            case "fix-realmlist":
                return "realmlist 已写入：" + await _client.ConfigureRealmlistAsync();
            case "locate-client":
                return "请在设置页里选择客户端目录。";
            case "open-mpq":
                return "资源页（导航「资源」）里能看到客户端所有补丁档，缺档时用更新页补齐。";
            case "open-firewall":
                return await OpenFirewallAsync();
            case "archive-crashes":
            {
                if (CrashArchiveAction != null) return await CrashArchiveAction();
                return "未配置归档服务。";
            }
            case "open-crash":
                OpenFolderIfExists(Path.Combine(_paths.ServerDir, "CrashDumps"));
                return "已打开崩溃目录。";
            case "open-modules":
            case "open-logs":
                OpenFolderIfExists(Path.Combine(_paths.ServerDir, "logs"));
                return "已打开日志目录。";
            default:
                return "";
        }
    }

    private static void OpenFolderIfExists(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch { }
    }

    private static DiagnosticItem Ok(string title, string detail) => new() { Level = "ok", Title = title, Detail = detail };

    //By leewheel 20261215 防火墙规则名固定成 COA-Launcher-Auth / -World，查和加都用同一个名字
    private static string RuleName(int port) => "COA-Launcher-" + port;

    private static async Task<bool> FirewallRuleExistsAsync(int port)
    {
        // netsh 在中文 Windows 下输出 GBK（CP936），不是 UTF-8
        var (code, output) = await RunAsync("netsh", $"advfirewall firewall show rule name=\"{RuleName(port)}\"");
        return code == 0 && (output.Contains("规则名") || output.Contains("Rule Name", StringComparison.OrdinalIgnoreCase));
    }

    //By leewheel 20261224 一键放行：统一走原版 network:firewall 提权规则脚本（含国度端口），由 NetworkService 提供
    public Func<Task<string>> FirewallOpenOverride { get; set; }
    public Func<Task<string>> CrashArchiveAction { get; set; }

    private async Task<string> OpenFirewallAsync()
    {
        if (FirewallOpenOverride != null) return await FirewallOpenOverride();
        var root = _paths.ServerDir ?? "";
        var ports = new[] { _repack.AuthPort > 0 ? _repack.AuthPort : 3724, _repack.WorldPort > 0 ? _repack.WorldPort : 8085 };
        var script = Path.Combine(Path.GetTempPath(), "coa-diag-firewall.ps1");
        var lines = ports.Select(p => $"netsh advfirewall firewall add rule name=\"COA-Launcher-{p}\" dir=in action=allow protocol=TCP localport={p}");
        System.IO.File.WriteAllText(script, string.Join("\r\n", lines), System.Text.Encoding.UTF8);
        var esc = script.Replace("'", "''");
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -Command \"Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','{esc}'\"")
        { UseShellExecute = false, CreateNoWindow = true };
        using var proc = System.Diagnostics.Process.Start(psi);
        if (proc == null) return "无法启动提权窗口。";
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0 ? $"已发起放行登录/世界端口（{string.Join("、", ports)}）。" : "防火墙放行被取消或未授权。";
    }

    private static async Task<(int code, string output)> RunAsync(string exe, string args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.Default, StandardErrorEncoding = System.Text.Encoding.Default,
            };
            using var process = System.Diagnostics.Process.Start(psi);
            if (process == null) return (-1, "无法启动 " + exe);
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, string.IsNullOrWhiteSpace(stdout) ? stderr : stdout);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
    private static DiagnosticItem Info(string title, string detail) => new() { Level = "info", Title = title, Detail = detail };
    private static DiagnosticItem Warn(string title, string detail, string fixId = "", string fixLabel = "") => new() { Level = "warn", Title = title, Detail = detail, FixId = fixId, FixLabel = fixLabel };
    private static DiagnosticItem Error(string title, string detail, string fixId = "", string fixLabel = "") => new() { Level = "error", Title = title, Detail = detail, FixId = fixId, FixLabel = fixLabel };

    private static bool ContainsChinese(string path)
    {
        foreach (var ch in path) if (ch >= 0x4E00 && ch <= 0x9FFF) return true;
        return false;
    }
}