using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class ServiceStatus
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public string State { get; set; } = "stopped";
    public string Other { get; set; } = "";
    public int Pid { get; set; }
    public long MemoryBytes { get; set; }
    public string Variant { get; set; } = "";
    public bool Managed { get; set; }
    public bool HasConsole { get; set; }
    public bool Updating { get; set; }
}

public sealed class ServerResult
{
    public string Output { get; set; } = "";
    public string Archive { get; set; } = "";
    public bool Ok { get; set; } = true;
    public List<string> Lines { get; set; } = new();
}

//By leewheel 20261214 服务端控制：MySQL / 世界服 / 登录服的启停、状态、日志、控制台
// 规则沿用原版 server-control.cjs：只认本整合包目录内的 exe、世界服必须打印初始化完成行、
// 停止时给世界服存档时间（300 秒）后才兜底强杀
public sealed class ServerControl : IDisposable
{
    private static readonly Regex WorldReady = new(@"(?:worldserver-daemon\)\s*ready|WORLD:\s*World Initialized In\s+\d+\s*Minutes?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly TimeSpan ReadyGrace = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UpdatingMax = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan LogQuiet = TimeSpan.FromMinutes(3);

    private sealed class Child
    {
        public Process Process;
        public int Pid;
        public string Exe = "";
        public string LogFile = "";
        public DateTime StartedAt;
        //By leewheel 20261225 authserver 走伪控制台时持有它（进程退出后要 CloseConsole 释放）
        public ConPtyChild Pty;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Child> _children = new();
    private readonly Dictionary<string, string> _transient = new();
    private readonly Dictionary<string, (int code, DateTime at)> _lastExits = new();
    private readonly HashSet<string> _late = new();

    public ServerControl(AppPaths paths, LauncherConfig config, RepackSettings repack, AppLog log)
    {
        Paths = paths;
        Config = config;
        Repack = repack;
        Log = log;
        //By leewheel 20261228 端口以 Server\my.ini 为唯一权威（老大定规，与 SqlUpdateRunner.ResolveMysqlPort 同口径）：
        // 玩家改过 my.ini 端口（如 13396）而 launcher.config.json 仍写 3396 时，启动参数 --port= 会强行把 mysqld 拉到 3396，
        // 更新 SQL 却连 13396 → ERROR 2003 (10048) 反复失败。构造时把内存中的 mysql 服务端口与启动参数一并校正到 my.ini。
        SyncMysqlPortFromIni();
    }

    private static int ReadMyIniPort(string serverRoot)
    {
        try
        {
            var ini = Path.Combine(serverRoot, "my.ini");
            if (!File.Exists(ini)) return 0;
            var text = File.ReadAllText(ini, Encoding.UTF8);
            var sec = Regex.Match(text, @"\[mysqld\]([^\[]*)", RegexOptions.IgnoreCase);
            var body = sec.Success ? sec.Groups[1].Value : text;
            var m = Regex.Match(body, @"^[ \t]*port[ \t]*=[ \t]*(\d{1,5})", RegexOptions.Multiline);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > 0 && p <= 65535) return p;
        }
        catch { }
        return 0;
    }

    private void SyncMysqlPortFromIni()
    {
        var port = ReadMyIniPort(Root);
        if (port <= 0) return;
        var svc = Config?.Services?.FirstOrDefault(s => s.Id.Equals("mysql", StringComparison.OrdinalIgnoreCase));
        if (svc == null) return;
        if (svc.Port != port)
        {
            Log?.Info($"MySQL 端口以 Server\\my.ini 为准：{svc.Port} → {port}（同步启动、停止、状态检测与更新 SQL 端口）");
            svc.Port = port;
        }
        if (svc.Args != null)
            for (var i = 0; i < svc.Args.Count; i++)
                if (svc.Args[i].StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
                    svc.Args[i] = "--port=" + port;
    }

    public AppPaths Paths { get; }
    public LauncherConfig Config { get; }
    public RepackSettings Repack { get; }
    public AppLog Log { get; }

    public string Root => Paths.ServerDir;
    //By leewheel 20261224 原版 control.withBots：模块页关掉 SquidBots 时，开服不使用带机器人的 alternatives 启动变体
    public bool WithBots { get; set; } = true;
    public event Action<IReadOnlyList<ServiceStatus>> StatusChanged;

    public bool IsManaged(string id) { lock (_gate) return _children.ContainsKey(id); }

    public string LogFile(string id) => Path.Combine(Root, "logs", $"launcher-{id}.log");

    public string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relative));
        var root = Path.GetFullPath(Root);
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("路径越出了服务端目录：" + relative);
        return full;
    }

    // ---------------------------------------------------------------- 启动
    //By leewheel 20261224 老大规则：启动顺序必须严格 MySQL 完全启动（真 SQL 就绪）→ authserver → worldserver；
    // 原版同服务并发启动复用 pending 任务，杜绝一键开服与单独启动/自动跟随重复拉起进程。
    private readonly SemaphoreSlim _startAllLock = new(1, 1);
    private readonly Dictionary<string, Task<ServerResult>> _startJobs = new();
    //By leewheel 20261224 开服前准备钩子（原版 prepareStart）：由组合根挂入省电还原与国度卡片配置写入
    public Func<System.Threading.Tasks.Task> PrepareStartHook { get; set; }
    //End By leewheel
    //By leewheel 20261226 对齐原版 startEverything：主服是否跳过（读 Royaumes\coa.json 的 autostart）、以及一键开服后按顺序拉起勾了跟随启动的国度
    //By leewheel 20261226 改异步委托：旧版 Func<bool> 内部 .GetResult() 在 UI 线程死等 ListAsync 投递回 UI 的续体，造成 100% 死锁
    public Func<System.Threading.Tasks.Task<bool>> SkipMainWorldAtStartAsync { get; set; }
    public Func<IProgress<string>, System.Threading.Tasks.Task<List<(string Key, string Error)>>> StartMarkedRealmsAsync { get; set; }
    //End By leewheel

    private static List<ServiceConfig> OrderForStart(IEnumerable<ServiceConfig> services)
    {
        var list = services.ToList();
        var mysql = list.Where(s => s.Id.Equals("mysql", StringComparison.OrdinalIgnoreCase));
        var auth = list.Where(s => s.Id.Equals("auth", StringComparison.OrdinalIgnoreCase));
        var rest = list.Where(s => !s.Id.Equals("mysql", StringComparison.OrdinalIgnoreCase) && !s.Id.Equals("auth", StringComparison.OrdinalIgnoreCase));
        return mysql.Concat(auth).Concat(rest).ToList();
    }

    private static List<ServiceConfig> OrderForStop(IEnumerable<ServiceConfig> services) =>
        OrderForStart(services).AsEnumerable().Reverse().ToList();

    private async Task RunPrepareStartHookAsync()
    {
        if (PrepareStartHook == null) return;
        try { await PrepareStartHook(); }
        catch (Exception ex) { Log.Warn("开服前准备（省电还原/国度卡片）跳过：" + ex.Message); }
    }

    //By leewheel 20261224 对照原版 schema-guard + retryPendingSql：MySQL 完全就绪后、启动登录/世界服前做建表兜底与待办 SQL 补导
    private readonly SemaphoreSlim _dbExtrasLock = new(1, 1);
    private DateTime _lastSchemaGuardAt = DateTime.MinValue;
    private DateTime _lastPendingSqlAt = DateTime.MinValue;

    private async Task EnsureDatabaseReadyExtrasAsync()
    {
        await _dbExtrasLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            bool needSchema = (now - _lastSchemaGuardAt).TotalSeconds > 120;
            bool needPending = (now - _lastPendingSqlAt).TotalSeconds > 60;
            if (!needSchema && !needPending) return;

            var probe = await ProbeMysqlSqlAsync(EffectiveMysqlPort, 5000).ConfigureAwait(false);
            if (!probe.ok) { Log.Warn($"数据库兜底准备暂缓：MySQL 账号探测未通过（{probe.err}）。"); return; }

            var mysqlExe = Path.Combine(Root, "mysql", "bin", "mysql.exe");
            if (!File.Exists(mysqlExe))
            {
                var alt = Path.Combine(Root, "mysql", "mysql.exe");
                if (File.Exists(alt)) mysqlExe = alt;
            }

            if (needSchema)
            {
                Log.Info("MySQL 已完全就绪，正在检查主服与各国度的世界库/角色库/登录库缺失表并自动补齐（仅建表 IF NOT EXISTS，不动已有数据）…");
                await StartupMaintenance.EnsureSchemaAsync(Root, mysqlExe, EffectiveMysqlPort, probe.user, probe.pass,
                    msg => Log.Info(msg), msg => Log.Warn(msg)).ConfigureAwait(false);
                _lastSchemaGuardAt = DateTime.UtcNow;
            }
            if (needPending)
            {
                await StartupMaintenance.RetryPendingSqlAsync(Root, Paths.AppDir, mysqlExe, EffectiveMysqlPort, probe.user, probe.pass,
                    msg => Log.Info(msg), msg => Log.Warn(msg)).ConfigureAwait(false);
                _lastPendingSqlAt = DateTime.UtcNow;
            }
        }
        finally { _dbExtrasLock.Release(); }
    }
    //End By leewheel

    public async Task StartAllAsync(IProgress<string> progress = null, bool includeMainWorld = false)
    {
        await _startAllLock.WaitAsync().ConfigureAwait(false);
        try
        {
            //By leewheel 20261226 对齐原版 startEverything 的 skipCoa：主服关了「跟随启动」（Royaumes\coa.json autostart=false）
            // 且至少有一个国度勾了跟随启动时，一键开服只起 MySQL → 登录服 → 勾选的国度，绝不再起主服 worldserver。
            // 老大 20261226 实弹：只选了鲜活国度（living，唯一 autostart=true），旧代码无视 coa.json 硬起主服 + 跟随国度 = 两个 worldserver。
            //By leewheel 20261228 老大要求「开服改成一键启动服务器」：玩家显式点「一键启动服务器」时 includeMainWorld=true，
            // 必须真正把主服世界服也拉起来（MySQL → 登录服 → 主服世界服），不再因主服「跟随启动」开关被关而只起登录服不起世界服。
            //By leewheel 20261229 修复：只开了「鲜活世界」却出现两个 worldserver。
            //  原因：一键开服 includeMainWorld=true 硬起主服，主服端口一开，后台 FollowWorldTick 又看到
            //  Malfurion 勾着「跟随启动」，于是再自动拉起 Malfurion → 同目录两个 worldserver 同时吃 CPU/内存。
            //  一键开服同样必须尊重「主服跟随启动」开关：主服关了跟随启动且存在勾了跟随启动的国度时，
            //  只起 MySQL → 登录服 → 那些国度；主服要起就显式点主服自己的启动，或把主服跟随启动打开。
            bool skipCoa = false;
            try
            {
                if (SkipMainWorldAtStartAsync != null)
                {
                    skipCoa = await SkipMainWorldAtStartAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) { Log.Warn("读取主服跟随启动设置失败，按默认启动主服：" + ex.Message); }
            //End By leewheel
            Log.Info("一键开服开始：严格按 MySQL 完全启动 → authserver → " + (skipCoa ? "勾选了「跟随启动」的国度（主服已关闭跟随启动，跳过主服 worldserver）" : "worldserver") + " 顺序执行。");
            progress?.Report("正在做开服前准备（省电唤醒 / 国度卡片配置）…");
            await RunPrepareStartHookAsync().ConfigureAwait(false);

            var services = OrderForStart(Config.Services);
            var steps = services.Where(s => !(skipCoa && s.Id is "world" or "coa")).ToList();
            //End By leewheel
            var stepIndex = 0;
            foreach (var svc in steps)
            {
                stepIndex++;
                string stepText = svc.Id switch
                {
                    "mysql" => $"第 {stepIndex}/{steps.Count} 步：启动 MySQL 数据库，并等待完全启动（SELECT 1 可正常执行）…",
                    "auth" => $"第 {stepIndex}/{steps.Count} 步：MySQL 已完全启动，正在检查数据库表结构与待办脚本后启动登录服务器（authserver）…",
                    _ => $"第 {stepIndex}/{steps.Count} 步：登录服务器已就绪，正在启动世界服务器（worldserver）并等待初始化完成…",
                };
                Log.Info(stepText);
                progress?.Report(stepText);
                //By leewheel 20261224 非 mysql 服务启动前先确保建表兜底/待办 SQL 已执行（节流保护，MySQL 刚就绪跑过一次后直接秒过）
                if (!svc.Id.Equals("mysql", StringComparison.OrdinalIgnoreCase))
                    await EnsureDatabaseReadyExtrasAsync().ConfigureAwait(false);
                //End By leewheel
                await StartCoreAsync(svc.Id, runPrepare: false).ConfigureAwait(false);
                Log.Info($"{svc.Name} 已完全就绪，开始下一步。");
            }
            if (skipCoa)
            {
                //By leewheel 20261226 主服被跳过时：按原版顺序在 MySQL + 登录服之后逐个拉起勾了跟随启动的国度（每次只起一个世界服，不并发）
                Log.Info("主服已关闭跟随启动：跳过主服 worldserver，正在启动勾选了「跟随启动」的国度…");
                progress?.Report("主服已关闭跟随启动，正在启动勾了跟随启动的国度…");
                if (StartMarkedRealmsAsync != null)
                {
                    var failed = await StartMarkedRealmsAsync(progress).ConfigureAwait(false);
                    if (failed != null && failed.Count > 0)
                        Log.Warn("跟随国度有启动失败：" + string.Join("；", failed.Select(f => (string.IsNullOrEmpty(f.Key) ? "" : f.Key + "：") + f.Error)));
                }
                progress?.Report("MySQL、登录服务器与勾选的国度已全部就绪（主服未启动）。");
                Log.Info("一键开服全部完成（跳过主服世界服：MySQL → authserver → 跟随国度）。");
                return;
            }
            //End By leewheel
            progress?.Report("MySQL、登录服务器、世界服务器已全部就绪。");
            Log.Info("一键开服全部完成（MySQL → authserver → worldserver）。");
        }
        finally { _startAllLock.Release(); }
    }

    public Task<ServerResult> StartAsync(string id) => StartAsync(id, runPrepare: true);

    private Task<ServerResult> StartAsync(string id, bool runPrepare)
    {
        TaskCompletionSource<ServerResult> tcs;
        lock (_gate)
        {
            if (_startJobs.TryGetValue(id, out var running) && !running.IsCompleted)
            {
                Log.Info($"服务 {id} 已在启动过程中，本次请求复用当前启动任务并等待它就绪。");
                return running;
            }
            tcs = new TaskCompletionSource<ServerResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _startJobs[id] = tcs.Task;
        }
        _ = Task.Run(async () =>
        {
            //By leewheel 20261228 先从 _startJobs 摘除再 SetResult：原来先 SetResult 后 Remove，在 RunContinuationsAsynchronously 下
            // 调用方的 await 续体可能抢在 finally 之前执行，导致停完马上点启动又复用到已完成的旧任务、没有重新拉起进程。
            ServerResult result = null;
            Exception error = null;
            try { result = await StartCoreAsync(id, runPrepare).ConfigureAwait(false); }
            catch (Exception ex) { error = ex; }
            lock (_gate)
                if (_startJobs.TryGetValue(id, out var cur) && ReferenceEquals(cur, tcs.Task))
                    _startJobs.Remove(id);
            if (error != null) tcs.TrySetException(error);
            else tcs.TrySetResult(result);
            //End By leewheel
        });
        return tcs.Task;
    }

    private async Task<ServerResult> StartCoreAsync(string id, bool runPrepare)
    {
        var service = Config.Services.FirstOrDefault(s => s.Id == id) ?? throw new InvalidOperationException("未知服务：" + id);

        //By leewheel 20261214 中文路径硬拦截：MySQL/世界服在中文目录下会读不到文件，必须直接报错
        if (ContainsChinese(Root))
            throw new InvalidOperationException("运行目录包含中文，服务端无法正常工作：请把整个整合包移动到纯英文路径（例如 D:\\Games\\COA）后重新打开启动器。");

        if (id.Contains("world", StringComparison.OrdinalIgnoreCase)) await EnsureWorldConsoleAsync();
        if (id is "world" or "auth")
        {
            await EnsureDatabaseConfigAsync();
            //By leewheel 20261224 单独启动登录服/世界服时也必须先保证 MySQL 完全启动（防绕过一键开服直接起世界服）
            if (!await IsMysqlFullyReadyAsync(service.Port))
            {
                Log.Info($"启动 {service.Name} 前检测到 MySQL 尚未完全就绪，先启动并等待 MySQL 完全启动…");
                await StartAsync("mysql", runPrepare: false).ConfigureAwait(false);
            }
            await EnsureVerifiedDbAccountAsync();
            //By leewheel 20261224 单独启动登录/世界服同样先做建表兜底与待办 SQL 补导（原版 schema-guard 仅挂世界服，现扩展到先起的登录服）
            await EnsureDatabaseReadyExtrasAsync().ConfigureAwait(false);
            //End By leewheel
        }
        if (runPrepare && id is "world" or "auth") await RunPrepareStartHookAsync();
        //End By leewheel

        lock (_gate)
        {
            if (_transient.TryGetValue(id, out var st) && st == "stopping")
                throw new InvalidOperationException($"{service.Name} 正在停止，请等它停完再启动。");
        }

        if (await PortUtil.IsOpenAsync(service.Port))
        {
            var owner = await OwnerAsync(service, true);
            var ours = (owner.pid > 0 && IsOurs(service, owner.pid, owner.file)) || await ProcessAliveAsync(id);
            if (ours)
            {
                if (id != "mysql") return new ServerResult { Ok = true };
                //By leewheel 20261224 已在跑的 MySQL 也必须 SELECT 1 真连通才算完全就绪，不允许只看端口就放行
                var ready = await WaitMysqlSelect1Async(service.Port, 30).ConfigureAwait(false);
                if (ready.ok)
                {
                    await EnsureVerifiedDbAccountAsync().ConfigureAwait(false);
                    return new ServerResult { Ok = true };
                }
                throw new InvalidOperationException($"MySQL 端口 {service.Port} 虽在监听，但 SQL 连接验证未通过（{ready.lastError}）。请先停掉异常的数据库进程再重试。");
                //End By leewheel
            }
            throw new InvalidOperationException($"{service.Name} 起不来：端口 {service.Port} 被别的程序占着（{owner.file ?? "PID " + owner.pid}）。先关掉它，或者用「强制关闭占用程序」。");
        }

        //By leewheel 20261224 对齐原版 startCommand：withBots=true 时若 alternatives 存在则用机器人变体的 exe/参数启动
        var exeRel = service.Exe;
        var launchArgs = service.Args;
        var alt = WithBots ? service.Alternatives.FirstOrDefault(a => File.Exists(Resolve(a.Exists))) : null;
        if (alt != null)
        {
            exeRel = alt.Exe;
            if (alt.Args != null && alt.Args.Count > 0) launchArgs = alt.Args;
            Log.Info($"启动变体：{service.Name} 使用「{alt.Label}」（{alt.Exe}）");
        }
        var exe = Resolve(exeRel);
        if (!File.Exists(exe))
            throw new InvalidOperationException($"{service.Name}：找不到 {exe}。整合包不完整或服务端目录不对，请重新安装或修复整合包。");

        var logFile = LogFile(id);
        Directory.CreateDirectory(Path.GetDirectoryName(logFile));
        RotateLog(logFile);
        //By leewheel 20261225 原始字节落盘（对齐原版 Electron：子进程 stdio 直接写日志文件描述符，不做任何编码转换）。
        // 根因：AzerothCore 在中文 Windows 上用 CharToOemBuffW 输出 OEM/GBK 字节，以前 StandardOutputEncoding=UTF8 把 GBK 字节硬解成
        // U+FFFD 再以 UTF-8 写回，日志里的中文被永久毁成乱码（老大实弹：authserver log 乱码/世界服输出乱码）。
        var logStream = new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        var headerBytes = new UTF8Encoding(false).GetBytes($"\n==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 由启动器启动 ====\n");
        logStream.Write(headerBytes, 0, headerBytes.Length);
        logStream.Flush();
        //End By leewheel

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Resolve(string.IsNullOrWhiteSpace(service.Cwd) ? "." : service.Cwd),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        //By leewheel 20261224 参数规范化：{root} 转标准 Windows 路径（避免 my.ini 混合斜杠），MySQL 强制补 --console（对齐 1.MySQL.bat，否则日志文件空白）
        var hasConsoleArg = false;
        var hasNoMonitorArg = false;
        foreach (var arg in launchArgs)
        {
            var value = arg.Replace("{root}", Path.GetFullPath(Root));
            if (value.StartsWith("--port=", StringComparison.OrdinalIgnoreCase)) value = "--port=" + service.Port;
            if (value.StartsWith("--defaults-file=", StringComparison.OrdinalIgnoreCase))
            {
                var iniPath = value.Substring("--defaults-file=".Length).Trim('"');
                value = "--defaults-file=" + Path.GetFullPath(iniPath);
            }
            if (value.Equals("--console", StringComparison.OrdinalIgnoreCase)) hasConsoleArg = true;
            if (value.Equals("--no-monitor", StringComparison.OrdinalIgnoreCase)) hasNoMonitorArg = true;
            psi.ArgumentList.Add(value);
        }
        if (id == "mysql" && !hasConsoleArg) psi.ArgumentList.Add("--console");
        //By leewheel 20261229 无论内置默认值还是 launcher.config.json / alternatives 覆盖，MySQL 一律强制 --no-monitor：
        //  MySQL 9.7.1 Windows 会在解析命令行前 fork 一个 monitor 父进程（支持 SQL RESTART），导致同目录出现两个 mysqld；
        //  强制加在命令行上从源头禁止该 fork 产生，不靠事后结束进程。
        if (id == "mysql" && !hasNoMonitorArg) psi.ArgumentList.Add("--no-monitor");
        Log.Info($"{service.Name} 启动命令：{exe} {string.Join(" ", psi.ArgumentList)}（工作目录 {psi.WorkingDirectory}）");
        //End By leewheel

        Process process = null;
        ConPtyChild conPty = null;
        try
        {
            //By leewheel 20261225 authserver 走 Windows 伪控制台（ConPTY）：否则它启动日志只有 3.3KB，stdout 全缓冲（4KB）不吐、
            // Auth.log 又被「INFO 且 250ms 才刷盘」憋在缓冲里 → 老大实弹「登录服务器 log 显示不全」。伪控制台里 stdout 按行实时刷出。
            // 世界服/MySQL 不能走伪控制台：它们的输出是 GBK 字节，直接落文件才是原汁原味（世界服输出量大，管道实时可读）。
            if (id == "auth" && psi.ArgumentList.Count == 0)
            {
                try
                {
                    conPty = ConPtyChild.Start(exe, psi.WorkingDirectory);
                    process = conPty.Process;
                }
                catch (Exception ex)
                {
                    Log.Warn($"登录服务器伪控制台启动失败：{ex.Message}，回退普通管道方式。");
                    try { conPty?.Dispose(); } catch { }
                    conPty = null;
                    process = null;
                }
            }
            if (process == null) process = Process.Start(psi);
            //End By leewheel
        }
        catch (Exception ex)
        {
            logStream.Dispose();
            throw new InvalidOperationException($"{service.Name} 启动失败：{ex.Message}");
        }
        if (process == null) throw new InvalidOperationException($"{service.Name} 启动失败：进程没有创建出来。");

        var child = new Child { Process = process, Pid = process.Id, Exe = exe, LogFile = logFile, StartedAt = DateTime.Now, Pty = conPty };
        lock (_gate)
        {
            _children[id] = child;
            _transient[id] = "starting";
        }

        // 输出重定向：世界服的日志面板直接读这份文件
        //By leewheel 20261225 改成读原始字节流（BaseStream）原样写盘：不经字符解码，GBK/UTF-8 字节一律保持原样，读侧用 DecodeLog 自动识别编码
        var writeGate = new object();
        async Task PumpRawAsync(Stream source)
        {
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var read = await source.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                    if (read <= 0) break;
                    lock (writeGate)
                    {
                        logStream.Write(buffer, 0, read);
                        logStream.Flush();
                    }
                }
            }
            catch { }
        }
        //By leewheel 20261225 伪控制台输出（UTF-8 + VT 控制序列）：清掉控制序列后以干净文本写入日志文件
        async Task PumpPtyAsync(Stream source)
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var byteBuf = new byte[8192];
            var charBuf = new char[8192];
            var pending = new StringBuilder();
            try
            {
                while (true)
                {
                    var read = await source.ReadAsync(byteBuf, 0, byteBuf.Length).ConfigureAwait(false);
                    if (read <= 0) break;
                    var cn = decoder.GetChars(byteBuf, 0, read, charBuf, 0, false);
                    if (cn <= 0) continue;
                    pending.Append(charBuf, 0, cn);
                    var clean = ConPtyChild.CleanPty(pending.ToString(), out var tail);
                    pending.Clear();
                    pending.Append(tail);
                    if (clean.Length == 0) continue;
                    var outBytes = Encoding.UTF8.GetBytes(clean);
                    lock (writeGate)
                    {
                        logStream.Write(outBytes, 0, outBytes.Length);
                        logStream.Flush();
                    }
                }
            }
            catch { }
        }

        Task pump, pumpErr;
        if (conPty != null)
        {
            pump = Task.Run(() => PumpPtyAsync(conPty.Output));
            pumpErr = Task.CompletedTask;
        }
        else
        {
            pump = Task.Run(() => PumpRawAsync(process.StandardOutput.BaseStream));
            pumpErr = Task.Run(() => PumpRawAsync(process.StandardError.BaseStream));
        }
        // 子进程退出、两路管道都读完后才关日志文件，避免丢掉最后几行
        _ = Task.WhenAll(pump, pumpErr).ContinueWith(_ =>
        {
            try { logStream.Dispose(); } catch { }
            try { conPty?.Dispose(); } catch { }
        }, TaskScheduler.Default);
        //End By leewheel

        WriteState(id, process.Id, exe);
        _ = process.WaitForExitAsync().ContinueWith(t =>
        {
            lock (_gate)
            {
                _lastExits[id] = (SafeExitCode(process), DateTime.Now);
                _children.Remove(id);
                _transient.Remove(id);
            }
            //By leewheel 20261225 伪控制台退出后立刻关闭：让输出管道 EOF、读取循环收尾（管道里最后几行先读完再关）
            try { child.Pty?.CloseConsole(); } catch { }
            DeleteState(id);
            Log.Info($"{service.Name} 已退出（退出码 {SafeExitCode(process)}）");
            _ = RaiseStatusAsync();
        });

        await RaiseStatusAsync();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(10, service.StartTimeout));
        var waitReady = id.Contains("world", StringComparison.OrdinalIgnoreCase);
        DateTime portOpenedAt = DateTime.MinValue;
        string lastMysqlErr = "";

        //By leewheel 20261224 分服务就绪循环：MySQL 必须 SELECT 1 通过；auth 端口通且进程存活稳定；world 认初始化完成行
        while (DateTime.UtcNow < deadline)
        {
            lock (_gate)
                if (_transient.TryGetValue(id, out var transient) && transient == "stopping") return new ServerResult();

            if (id == "mysql")
            {
                if (process.HasExited)
                    throw FailStart(id, service.Name, logFile, $"启动后异常退出（退出码 {SafeExitCode(process)}）");
                if (await PortUtil.IsOpenAsync(service.Port))
                {
                    var probe = await ProbeMysqlSqlAsync(service.Port, 5000).ConfigureAwait(false);
                    if (probe.ok)
                    {
                        await ApplyVerifiedDbAccountAsync(service.Port, probe.user, probe.pass).ConfigureAwait(false);
                        lock (_gate) _transient.Remove(id);
                        await RaiseStatusAsync();
                        Log.Info($"MySQL 数据库已完全启动并就绪（端口 {service.Port}，SELECT 1 验证通过，账号 {probe.user}）");
                        return new ServerResult();
                    }
                    lastMysqlErr = probe.err;
                }
                await Task.Delay(1500);
                continue;
            }

            if (await PortUtil.IsOpenAsync(service.Port))
            {
                if (portOpenedAt == DateTime.MinValue) portOpenedAt = DateTime.UtcNow;
                var ready = !waitReady || LogShowsReady(id) || (portOpenedAt != DateTime.MinValue && DateTime.UtcNow - portOpenedAt >= ReadyGrace);
                if (ready)
                {
                    if (process.HasExited)
                        throw FailStart(id, service.Name, logFile, $"端口 {service.Port} 刚打开后进程立即退出（退出码 {SafeExitCode(process)}）");
                    if (id == "auth")
                    {
                        // 登录服端口打开后再稳定确认 1 秒进程不退出，确保已真正开始对外服务
                        await Task.Delay(1000);
                        if (process.HasExited) throw FailStart(id, service.Name, logFile, $"监听后进程异常退出（退出码 {SafeExitCode(process)}）");
                    }
                    lock (_gate) _transient.Remove(id);
                    await RaiseStatusAsync();
                    Log.Info($"{service.Name} 已就绪（端口 {service.Port}，进程运行正常）");
                    return new ServerResult();
                }
            }

            // 子进程已退出且未达到就绪条件：立刻报错并附日志原因，绝不空等满超时时间
            if (process.HasExited)
                throw FailStart(id, service.Name, logFile, $"启动过程中退出了（退出码 {SafeExitCode(process)}），端口 {service.Port} 未就绪");

            await Task.Delay(1000);
        }

        lock (_gate)
        {
            if (_transient.TryGetValue(id, out var stopping) && stopping == "stopping") return new ServerResult();
        }

        //By leewheel 20261214 首次启动要应用数据库更新：自己的超时到了不代表失败，
        // 只要 logs\ 还在长就继续等（最长 20 分钟），连续 3 分钟一个字节不动才判卡死
        if (id == "world" && IsManaged("world"))
        {
            var outcome = await WaitWhileUpdatingAsync(service, deadline, async () =>
            {
                if (process.HasExited || !await PortUtil.IsOpenAsync(service.Port)) return false;
                if (portOpenedAt == DateTime.MinValue) portOpenedAt = DateTime.UtcNow;
                return LogShowsReady(id) || DateTime.UtcNow - portOpenedAt >= ReadyGrace;
            });
            if (outcome == "open")
            {
                lock (_gate) _transient.Remove(id);
                await RaiseStatusAsync();
                return new ServerResult();
            }
            if (outcome == "quiet" || outcome == "timeout")
            {
                lock (_gate) _transient.Remove(id);
                await RaiseStatusAsync();
                throw FailStart(id, service.Name, logFile, outcome == "quiet" ? "在应用数据库更新时日志连续 3 分钟无增长，判定卡住" : "应用数据库更新超过最大等待上限");
            }
        }

        lock (_gate) _transient.Remove(id);
        await RaiseStatusAsync();
        var extra = id == "mysql" && !string.IsNullOrEmpty(lastMysqlErr) ? $"，SQL 探测最后返回：{lastMysqlErr}" : "";
        throw FailStart(id, service.Name, logFile, $"在 {service.StartTimeout} 秒内没有就绪（端口 {service.Port}{extra}）");
    }

    //By leewheel 20261224 失败异常统一带日志关键原因（原版 explainFailure 思路），杜绝干巴巴的「没打开端口」掩盖真实报错
    private InvalidOperationException FailStart(string id, string name, string logFile, string reason)
    {
        var tail = ExtractLogReason(logFile);
        Log.Warn($"{name} 启动失败：{reason}{(string.IsNullOrEmpty(tail) ? "" : "；日志线索：" + tail)}");
        return new InvalidOperationException($"{name} 启动失败：{reason}{(string.IsNullOrEmpty(tail) ? "" : $"\n日志中的关键信息：{tail}")}\n日志文件：{logFile}");
    }

    private static string ExtractLogReason(string logFile)
    {
        try
        {
            var info = new FileInfo(logFile);
            if (!info.Exists || info.Length == 0) return "";
            //By leewheel 20261225 按原始字节读出来再 DecodeLog 自动识别编码（子进程日志是 GBK，按 UTF-8 硬读会把中文报错变乱码）
            var text = ReadTail(logFile, 256 * 1024).Replace("\0", "");
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).Where(l => l.Length > 3).ToList();
            string[] keys = { "Access denied", "Can't connect to MySQL", "Failed to reconnect", "DatabasePool Login NOT opened", "doesn't exist", "Can't create", "InnoDB", "ABORTED", "ERROR", "Error" };
            foreach (var key in keys)
            {
                var hit = lines.LastOrDefault(l => l.Contains(key, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(hit)) return hit.Length > 220 ? hit.Substring(0, 220) + "…" : hit;
            }
            var fallback = string.Join(" | ", lines.Where(l => l.Count(ch => ch >= 0x4E00 && ch <= 0x9FFF) >= 2 || l.Any(char.IsLetter)).TakeLast(2));
            return fallback.Length > 220 ? fallback.Substring(0, 220) + "…" : fallback;
        }
        catch { return ""; }
    }

    //MySQL 完全就绪探测：用自带 mysql.exe 以真实账号执行只读 SELECT 1（对齐原版 release-update.cjs waitForMysql）
    private int EffectiveMysqlPort => Config.Service("mysql")?.Port is > 0 ? Config.Service("mysql").Port : (Repack.MysqlPort > 0 ? Repack.MysqlPort : 3396);

    private async Task<bool> IsMysqlFullyReadyAsync(int fallbackPort)
    {
        var port = EffectiveMysqlPort;
        if (!await PortUtil.IsOpenAsync(port, 500)) return false;
        var probe = await ProbeMysqlSqlAsync(port, 4000).ConfigureAwait(false);
        return probe.ok;
    }

    private async Task<(bool ok, string lastError)> WaitMysqlSelect1Async(int port, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        string last = "";
        while (DateTime.UtcNow < end)
        {
            var probe = await ProbeMysqlSqlAsync(port, 4000).ConfigureAwait(false);
            if (probe.ok) return (true, "");
            last = probe.err;
            await Task.Delay(1500);
        }
        return (false, last);
    }

    private async Task<(bool ok, string user, string pass, string err)> ProbeMysqlSqlAsync(int port, int timeoutMs)
    {
        var candidates = new List<(string user, string pass)>();
        void Add(string u, string p)
        {
            if (!string.IsNullOrWhiteSpace(u) && !candidates.Contains((u, p ?? ""))) candidates.Add((u, p ?? ""));
        }
        foreach (var relative in new[] { Path.Combine("configs", "worldserver.conf"), Path.Combine("configs", "authserver.conf") })
        {
            try
            {
                var file = Path.Combine(Root, relative);
                if (!File.Exists(file)) continue;
                var m = Regex.Match(await File.ReadAllTextAsync(file), @"^\s*LoginDatabaseInfo\s*=\s*""([^""]+)""", RegexOptions.Multiline);
                if (!m.Success) continue;
                var f = m.Groups[1].Value.Split(';');
                if (f.Length >= 4) Add(f[2].Trim(), f[3].Trim());
            }
            catch { }
        }
        var admin = ReadAdminClientCredentials();
        if (admin.user.Length > 0) Add(admin.user, admin.pass);

        string lastErr = "没有可用的数据库账号候选";
        foreach (var (user, pass) in candidates)
        {
            var (ok, err) = await TrySelect1WithUserAsync(port, user, pass, timeoutMs).ConfigureAwait(false);
            if (ok) return (true, user, pass, "");
            lastErr = err;
        }
        return (false, "", "", lastErr);
    }

    private async Task<(bool ok, string err)> TrySelect1WithUserAsync(int port, string user, string pass, int timeoutMs)
    {
        var exe = Path.Combine(Root, "mysql", "bin", "mysql.exe");
        if (!File.Exists(exe)) return (false, $"找不到 mysql 客户端：{exe}");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--host=127.0.0.1", $"--port={port}", $"--user={user}", $"--password={pass}", "--protocol=TCP", "--connect-timeout=3", "-N", "-B", "-e", "SELECT 1" })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return (false, "mysql.exe 进程创建失败");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        var exitTask = p.WaitForExitAsync();
        var done = await Task.WhenAny(exitTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (done != exitTask)
        {
            try { p.Kill(true); } catch { }
            return (false, "mysql.exe 连接探测超时");
        }
        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        if (p.ExitCode == 0 && stdout.Contains("1")) return (true, "");
        var lastLine = stderr.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.Contains("Using a password"));
        return (false, lastLine ?? $"mysql.exe 退出码 {p.ExitCode}");
    }

    private (string user, string pass) ReadAdminClientCredentials()
    {
        try
        {
            var ini = Path.Combine(Root, "mysql", "admin-client.ini");
            if (!File.Exists(ini)) return ("", "");
            string user = "", pass = "";
            foreach (var raw in File.ReadAllLines(ini))
            {
                var line = raw.Trim();
                if (line.StartsWith("user=", StringComparison.OrdinalIgnoreCase)) user = line.Substring(5).Trim();
                else if (line.StartsWith("password=", StringComparison.OrdinalIgnoreCase)) pass = line.Substring(9).Trim();
            }
            return (user, pass);
        }
        catch { return ("", ""); }
    }

    private async Task EnsureVerifiedDbAccountAsync()
    {
        var port = EffectiveMysqlPort;
        var probe = await ProbeMysqlSqlAsync(port, 5000).ConfigureAwait(false);
        if (probe.ok) await ApplyVerifiedDbAccountAsync(port, probe.user, probe.pass).ConfigureAwait(false);
    }

    //验证通过的账号密码写回 conf（自动修复旧版错误字段下标把密码写成端口等损坏残留），库名保持不变
    private async Task ApplyVerifiedDbAccountAsync(int port, string user, string pass)
    {
        foreach (var relative in new[] { Path.Combine("configs", "worldserver.conf"), Path.Combine("configs", "authserver.conf") })
        {
            var file = Path.Combine(Root, relative);
            if (!File.Exists(file)) continue;
            try
            {
                var text = await File.ReadAllTextAsync(file);
                var keys = relative.Contains("worldserver", StringComparison.OrdinalIgnoreCase)
                    ? new[] { "LoginDatabaseInfo", "WorldDatabaseInfo", "CharacterDatabaseInfo", "PlayerbotsDatabaseInfo" }
                    : new[] { "LoginDatabaseInfo" };
                var next = text;
                var changed = false;
                foreach (var key in keys)
                {
                    var pattern = new Regex($@"^([ \t]*{key}[ \t]*=[ \t]*"")([^""]*)("")", RegexOptions.Multiline);
                    var m = pattern.Match(next);
                    if (!m.Success) continue;
                    var f = m.Groups[2].Value.Split(';');
                    if (f.Length < 5) continue;
                    if (f[1] == port.ToString() && f[2] == user && f[3] == pass) continue;
                    f[1] = port.ToString();
                    f[2] = user;
                    f[3] = pass;
                    next = pattern.Replace(next, x => x.Groups[1].Value + string.Join(";", f) + x.Groups[3].Value, 1);
                    changed = true;
                }
                if (changed)
                {
                    File.Copy(file, $"{file}.bak-{DateTime.Now:yyyyMMddHHmmss}", true);
                    await File.WriteAllTextAsync(file, next, new UTF8Encoding(false));
                    Log.Info($"已按数据库实际可登录账号修正 {relative}（端口 {port}，账号 {user}，库名保持不变）");
                }
            }
            catch (Exception ex) { Log.Warn($"修正 {relative} 数据库账号失败：{ex.Message}"); }
        }
    }
    //End By leewheel

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    private async Task<string> WaitWhileUpdatingAsync(ServiceConfig service, DateTime deadline, Func<Task<bool>> openNow)
    {
        lock (_gate) _late.Add(service.Id);
        await RaiseStatusAsync();
        var limit = deadline + UpdatingMax;
        long lastSize = DirSize();
        var lastGrow = DateTime.UtcNow;
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_transient.TryGetValue(service.Id, out var st) && st == "stopping") return "quiet";
                }
                if (await openNow()) return "open";
                if (!IsManaged(service.Id)) return "gone";
                var size = DirSize();
                if (size > lastSize) { lastSize = size; lastGrow = DateTime.UtcNow; }
                if (DateTime.UtcNow - lastGrow >= LogQuiet) return "quiet";
                if (DateTime.UtcNow >= limit) return "timeout";
                await Task.Delay(2000);
            }
        }
        finally
        {
            lock (_gate) _late.Remove(service.Id);
            await RaiseStatusAsync();
        }
    }

    private long DirSize()
    {
        try
        {
            var dir = Path.Combine(Root, "logs");
            if (!Directory.Exists(dir)) return 0;
            return Directory.EnumerateFiles(dir).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private bool LogShowsReady(string id)
    {
        try
        {
            var file = LogFile(id);
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0) return false;
            //By leewheel 20261225 日志现在是子进程原始字节（GBK），统一走 ReadTail/DecodeLog 读
            var text = ReadTail(file, 512 * 1024);
            return WorldReady.IsMatch(text);
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- 停止
    //By leewheel 20261225 停服前先停国度世界服的回调（由 AppServices 注入，ServerControl 不反向依赖 RealmService）
    public Func<Task> StopRealmsAsync { get; set; }
    //End By leewheel
    //By leewheel 20261224 停服顺序严格为启动顺序的逆序：worldserver（先存档退出）→ authserver → MySQL 最后关
    public async Task StopAllAsync()
    {
        Log.Info("停止全部服务：按 worldserver → authserver → MySQL 顺序依次停止。");
        //By leewheel 20261225 对齐原版 stopAllServices()：先把运行中的国度世界服停掉，再停主世界服/auth/MySQL
        if (StopRealmsAsync != null)
        {
            try { await StopRealmsAsync(); }
            catch (Exception ex) { Log.Warn($"停止国度世界服时出错：{ex.Message}"); }
        }
        //End By leewheel
        foreach (var svc in OrderForStop(Config.Services))
        {
            try { await StopAsync(svc.Id); }
            catch (Exception ex) { Log.Warn($"停止 {svc.Name} 时出错：{ex.Message}"); }
        }
        Log.Info("全部服务停止流程结束。");
    }
    //End By leewheel

    //By leewheel 20261228 同服务停止任务防重入：玩家连点「停止」复用同一个进行中的停止任务，不会叠起多个 Stop 互相打架或重复跑 mysqladmin
    private readonly Dictionary<string, Task<ServerResult>> _stopJobs = new();

    public Task<ServerResult> StopAsync(string id)
    {
        TaskCompletionSource<ServerResult> tcs;
        TaskCompletionSource<ServerResult> reuse = null;
        lock (_gate)
        {
            if (_stopJobs.TryGetValue(id, out var existing) && !existing.IsCompleted)
            {
                reuse = new TaskCompletionSource<ServerResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                reuse.SetResult(null);
                _ = existing;
                // 直接返回正在执行的那个 Task（缓存到局部变量）
                return existing;
            }
            tcs = new TaskCompletionSource<ServerResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopJobs[id] = tcs.Task;
        }

        _ = Task.Run(async () =>
        {
            ServerResult result = null;
            Exception error = null;
            try { result = await StopCoreAsync(id).ConfigureAwait(false); }
            catch (Exception ex) { error = ex; }
            lock (_gate)
                if (_stopJobs.TryGetValue(id, out var cur) && ReferenceEquals(cur, tcs.Task))
                    _stopJobs.Remove(id);
            if (error != null) tcs.TrySetException(error);
            else tcs.TrySetResult(result);
        });
        return tcs.Task;
    }

    private async Task<ServerResult> StopCoreAsync(string id)
    {
        var service = Config.Services.FirstOrDefault(s => s.Id == id) ?? throw new InvalidOperationException("未知服务：" + id);
        //By leewheel 20261228 MySQL 走专用快速停止通道：适配外部 1.MySQL.bat 启动、mysqld 父子双进程结构，正常几秒停干净
        if (id.Equals("mysql", StringComparison.OrdinalIgnoreCase))
            return await StopMysqlCoreAsync(service).ConfigureAwait(false);
        //End By leewheel
        var wasRunning = await PortUtil.IsOpenAsync(service.Port);
        lock (_gate)
        {
            if (!wasRunning && !_children.ContainsKey(id)) { _transient.Remove(id); }
        }
        if (!wasRunning && !IsManaged(id))
        {
            DeleteState(id);
            return new ServerResult();
        }

        lock (_gate) _transient[id] = "stopping";
        await RaiseStatusAsync();
        try
        {
            Child child;
            lock (_gate) _children.TryGetValue(id, out child);

            //By leewheel 20261228 收集本包目录内该服务的全部同名进程 PID（覆盖 child 为 null 的外部启动实例、ConPty 宿主与实际进程分离等场景）
            var packPids = await CollectPackServicePidsAsync(service, id).ConfigureAwait(false);
            if (child != null && child.Pid > 0 && !packPids.Contains(child.Pid)) packPids.Add(child.Pid);
            if (child != null && child.Process != null)
            {
                try
                {
                    if (!child.Process.HasExited)
                    {
                        if (!packPids.Contains(child.Pid)) packPids.Add(child.Pid);
                    }
                }
                catch { }
            }
            //End By leewheel

            var sentConsoleStop = false;
            if (child != null && service.Console && !string.IsNullOrWhiteSpace(service.StopCommand))
            {
                //By leewheel 20261214 世界服优雅停机：写 server shutdown 让它自己存档，再等最多 300 秒
                try
                {
                    if (!child.Process.HasExited)
                    {
                        await child.Process.StandardInput.WriteLineAsync(service.StopCommand).ConfigureAwait(false);
                        await child.Process.StandardInput.FlushAsync().ConfigureAwait(false);
                        sentConsoleStop = true;
                    }
                }
                catch (Exception ex) { Log.Warn($"向 {service.Name} 发送停机命令失败：{ex.Message}"); }
            }

            //By leewheel 20261228 auth 无存档需求：先给 3 秒自行退出窗口，随后立刻强杀本包 authserver 全部进程（旧逻辑用无 /F 的 taskkill 温和关闭 ConPty 控制台程序，auth 根本不理会）
            if (!service.Console)
            {
                await WaitServiceStoppedAsync(service.Port, packPids, TimeSpan.FromSeconds(wasRunning ? 3 : 2)).ConfigureAwait(false);
                var forcePids = packPids.Where(IsServicePidOwnedByPack).ToList();
                if (forcePids.Count > 0)
                {
                    Log.Info($"正在强制结束 {service.Name} 残留进程（PID：{string.Join(",", forcePids)}）…");
                    await Task.WhenAll(forcePids.Select(pid => ProcessTable.KillTreeAsync(pid, true))).ConfigureAwait(false);
                    await WaitServiceStoppedAsync(service.Port, forcePids, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
            }
            else
            {
                //By leewheel 20261228 关键修复：只有成功把停机命令写进 stdin（sentConsoleStop=true）的世界服才配等满 5 分钟存档；
                // 外部启动/重启启动器导致 child==null（无 stdin 可写）时，旧代码不发命令却在 while 里干等 5 分钟，玩家看到永远「停止中」。
                // 现在无 stdin 可控时只给 20 秒自行响应窗口，随后立即强杀本包全部 worldserver 进程并确认退出。
                var wait = sentConsoleStop ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(wasRunning ? 20 : 5);
                var deadline = DateTime.UtcNow + wait;
                while (DateTime.UtcNow < deadline)
                {
                    var open = await PortUtil.IsOpenAsync(service.Port).ConfigureAwait(false);
                    var alive = child != null && !child.Process.HasExited;
                    if (!open && !alive) break;
                    if (!open && child == null && (await CollectPackServicePidsAsync(service, id).ConfigureAwait(false)).Count == 0) break;
                    await Task.Delay(1000).ConfigureAwait(false);
                }
                var remainingPids = packPids.Where(IsServicePidOwnedByPack).ToList();
                if (await PortUtil.IsOpenAsync(service.Port).ConfigureAwait(false) || remainingPids.Count > 0 || (child != null && !child.Process.HasExited))
                {
                    var extraPids = await CollectPackServicePidsAsync(service, id).ConfigureAwait(false);
                    var all = remainingPids.Union(extraPids).Where(IsServicePidOwnedByPack).ToList();
                    if (all.Count > 0)
                    {
                        Log.Info($"正在强制结束 {service.Name} 进程（PID：{string.Join(",", all)}）…");
                        await Task.WhenAll(all.Select(pid => ProcessTable.KillTreeAsync(pid, true))).ConfigureAwait(false);
                    }
                    await WaitServiceStoppedAsync(service.Port, all, TimeSpan.FromSeconds(12)).ConfigureAwait(false);
                }
            }

            lock (_gate)
            {
                if (_children.TryGetValue(id, out var ch) && ch.Process != null && ch.Process.HasExited)
                {
                    _children.Remove(id);
                    try { ch.Pty?.CloseConsole(); } catch { }
                }
            }
            DeleteState(id);

            var stillOpenAfter = await PortUtil.IsOpenAsync(service.Port, 500).ConfigureAwait(false);
            if (stillOpenAfter)
            {
                var owner = await OwnerAsync(service, true).ConfigureAwait(false);
                throw new InvalidOperationException($"{service.Name} 停止未完成：端口 {service.Port} 仍被进程占用（PID {owner.pid}，{(string.IsNullOrEmpty(owner.file) ? "路径读取受限" : owner.file)}）。可点卡片上的「结束占用」强制处理。");
            }
            Log.Info($"{service.Name} 已停止");
            return new ServerResult();
        }
        finally
        {
            lock (_gate) _transient.Remove(id);
            await RaiseStatusAsync();
        }
    }

    //By leewheel 20261228 MySQL 专用停止：
    // ① 目标严格限定为「本整合包 Server 目录内的 mysqld.exe」（含父/子两个 mysqld 进程与外部 bat 拉起但属于本包的实例），绝不碰 3395 开发库或系统 MySQL 服务；
    // ② 先 mysqladmin shutdown（最多 12 秒，同时监测端口与进程是否已退，停了就立刻往下走，绝不空等）；
    // ③ 未停干净则对本包所有 mysqld PID 并行强杀进程树（taskkill /T /F 只向下杀子进程，父进程也要单独列入 PID 列表才不会漏杀），再等最多 10 秒确认退出；
    // ④ 无论成败 finally 必清 _transient（不会卡在「停止中」）；停不掉时抛出带 PID 与程序路径的明确错误，不静默谎报「已停止」。
    private async Task<ServerResult> StopMysqlCoreAsync(ServiceConfig service)
    {
        lock (_gate) _transient["mysql"] = "stopping";
        try
        {
            var targetPids = await CollectLocalMysqlPidsAsync(service).ConfigureAwait(false);
            var portOpenAtStart = await PortUtil.IsOpenAsync(service.Port, 500).ConfigureAwait(false);
            Log.Info($"开始停止 MySQL 数据库（端口 {service.Port}，本包数据库进程 PID：{(targetPids.Count == 0 ? "无" : string.Join(",", targetPids))}）…");

            if (portOpenAtStart || targetPids.Count > 0)
            {
                // 1) mysqladmin 优雅关闭（--defaults-file 必须放第一个参数；--host/--port 显式指定，防 ini 端口与当前不一致）
                var stopExe = Resolve(service.StopExe);
                var iniPath = Resolve("mysql/admin-client.ini");
                if (File.Exists(stopExe) && File.Exists(iniPath))
                {
                    try
                    {
                        var psi = new ProcessStartInfo(stopExe)
                        {
                            WorkingDirectory = Root,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                        };
                        psi.ArgumentList.Add($"--defaults-file={iniPath}");
                        psi.ArgumentList.Add("--host=127.0.0.1");
                        psi.ArgumentList.Add($"--port={service.Port}");
                        psi.ArgumentList.Add("--protocol=TCP");
                        psi.ArgumentList.Add("shutdown");

                        using var p = Process.Start(psi);
                        if (p != null)
                        {
                            var stderrTask = p.StandardError.ReadToEndAsync();
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                            catch (OperationCanceledException)
                            {
                                try { if (!p.HasExited) p.Kill(true); } catch { }
                                Log.Warn("mysqladmin shutdown 超过 12 秒未返回，转入直接结束进程。");
                            }
                            if (p.HasExited && p.ExitCode != 0)
                            {
                                var err = await stderrTask.ConfigureAwait(false);
                                Log.Warn($"mysqladmin shutdown 返回非零退出码 {p.ExitCode}：{err.Trim()}");
                            }
                        }
                    }
                    catch (Exception ex) { Log.Warn("执行 mysqladmin shutdown 异常（继续直接结束进程兜底）：" + ex.Message); }
                }

                // 2) 优雅停等待窗口：最多再等 10 秒，一旦端口关闭且目标进程全退就立刻结束（正常 1~2 秒完成）
                await WaitMysqlStoppedAsync(service.Port, targetPids, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

                // 3) 还没停干净：对本包 mysqld 全部 PID 并行强杀（父、子进程都列入）
                var remaining = (await CollectLocalMysqlPidsAsync(service).ConfigureAwait(false)).Union(targetPids).ToList();
                remaining = remaining.Where(pid => IsProcessInPackMysql(pid)).ToList();
                // 只有端口仍然开着（说明数据库服务根本没停）或还有本包 mysqld 在监听，才强杀并等确认；仅后台残留进程退出慢时不强杀折腾
                if (await PortUtil.IsOpenAsync(service.Port, 400).ConfigureAwait(false))
                {
                    Log.Info("MySQL 优雅关闭未完成（端口仍监听），正在结束本整合包数据库进程树（PID：" + string.Join(",", remaining) + "）…");
                    await Task.WhenAll(remaining.Select(pid => ProcessTable.KillTreeAsync(pid, true))).ConfigureAwait(false);
                    await WaitMysqlStoppedAsync(service.Port, remaining, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
                else if (remaining.Count > 0)
                {
                    // 端口已关但有残留 mysqld 迟迟不退：再给它 2 秒收尾，仍不退的干净利落地结束掉（纯后台收尾不阻塞太久）
                    await WaitMysqlStoppedAsync(service.Port, remaining, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    var stillAlive = remaining.Where(IsProcessInPackMysql).ToList();
                    if (stillAlive.Count > 0)
                    {
                        Log.Info("清理已停止服务但仍未退出的本包数据库残留进程（PID：" + string.Join(",", stillAlive) + "）…");
                        await Task.WhenAll(stillAlive.Select(pid => ProcessTable.KillTreeAsync(pid, true))).ConfigureAwait(false);
                    }
                }
            }

            // 最终核验：端口是否还开着
            var stillOpen = await PortUtil.IsOpenAsync(service.Port, 500).ConfigureAwait(false);
            if (stillOpen)
            {
                var owner = await OwnerAsync(service, true).ConfigureAwait(false);
                throw new InvalidOperationException($"MySQL 停止未完成：端口 {service.Port} 仍被进程占用（PID {owner.pid}，{(string.IsNullOrEmpty(owner.file) ? "路径读取受限" : owner.file)}）。若确认是残留进程，可点卡片上的「结束占用」。");
            }

            Log.Info("MySQL 数据库 已停止");
            return new ServerResult { Ok = true };
        }
        finally
        {
            lock (_gate)
            {
                _transient.Remove("mysql");
                if (_children.TryGetValue("mysql", out var ch) && ch.Process != null && ch.Process.HasExited)
                    _children.Remove("mysql");
            }
            DeleteState("mysql");
            await RaiseStatusAsync();
        }
    }

    private async Task<List<int>> CollectLocalMysqlPidsAsync(ServiceConfig service)
    {
        var pids = new List<int>();
        try
        {
            var rootPrefix = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
            var rows = await ProcessTable.RowsAsync(true).ConfigureAwait(false);
            foreach (var r in rows)
            {
                if (!r.Name.Equals("mysqld.exe", StringComparison.OrdinalIgnoreCase)) continue;
                var file = ProcessTable.PathOf(r.Pid, true);
                if (!string.IsNullOrEmpty(file) && file.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    pids.Add(r.Pid);
            }
        }
        catch (Exception ex) { Log.Warn("收集本包 mysqld 进程列表异常：" + ex.Message); }
        return pids.Distinct().ToList();
    }

    private bool IsProcessInPackMysql(int pid)
    {
        if (pid <= 0 || !ProcessTable.Alive(pid)) return false;
        try
        {
            var file = ProcessTable.PathOf(pid, true);
            var rootPrefix = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
            return !string.IsNullOrEmpty(file) && file.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                && file.EndsWith("mysqld.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static async Task WaitMysqlStoppedAsync(int port, IEnumerable<int> trackedPids, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var pids = trackedPids.Distinct().ToList();
        DateTime? portClosedAt = null;
        while (DateTime.UtcNow < deadline)
        {
            var open = await PortUtil.IsOpenAsync(port, 400).ConfigureAwait(false);
            if (!open)
            {
                // 端口已关即代表 MySQL 对外服务已停止。给追踪进程最多 2 秒自然退出收尾，绝不再因个别进程收尾慢而空等满 10 秒
                if (!portClosedAt.HasValue) portClosedAt = DateTime.UtcNow;
                var anyAlive = pids.Any(IsProcessAliveSafe);
                if (!anyAlive || (DateTime.UtcNow - portClosedAt.Value).TotalSeconds >= 2.0) return;
            }
            else portClosedAt = null;
            await Task.Delay(400).ConfigureAwait(false);
        }
    }

    private static bool IsProcessAliveSafe(int pid)
    {
        try { return ProcessTable.Alive(pid); } catch { return false; }
    }

    //By leewheel 20261228 收集本包目录内该服务的所有进程 PID（worldserver.exe / authserver.exe），严格限定在 Root 目录内
    private async Task<List<int>> CollectPackServicePidsAsync(ServiceConfig service, string id)
    {
        var names = new List<string>();
        foreach (var rel in ServiceExes(service))
        {
            var fn = Path.GetFileName(rel);
            if (!string.IsNullOrEmpty(fn)) names.Add(fn);
        }
        if (names.Count == 0) names.Add(id == "world" ? "worldserver.exe" : "authserver.exe");
        var rootPrefix = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        var result = new List<int>();
        try
        {
            var rows = await ProcessTable.RowsAsync(true).ConfigureAwait(false);
            foreach (var r in rows)
            {
                if (!names.Any(n => n.Equals(r.Name, StringComparison.OrdinalIgnoreCase))) continue;
                var file = ProcessTable.PathOf(r.Pid, true);
                if (!string.IsNullOrEmpty(file) && file.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    result.Add(r.Pid);
            }
        }
        catch (Exception ex) { Log.Warn($"扫描本包 {service.Name} 进程异常：" + ex.Message); }
        return result.Distinct().ToList();
    }

    private bool IsServicePidOwnedByPack(int pid)
    {
        if (pid <= 0 || !IsProcessAliveSafe(pid)) return false;
        try
        {
            var file = ProcessTable.PathOf(pid, true);
            var rootPrefix = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
            return !string.IsNullOrEmpty(file) && file.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                && (file.EndsWith("worldserver.exe", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("authserver.exe", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("mysqld.exe", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private static async Task WaitServiceStoppedAsync(int port, List<int> pids, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var open = await PortUtil.IsOpenAsync(port, 400).ConfigureAwait(false);
            if (!open)
            {
                // 非 ConPty 外部启动时，端口关闭且追踪进程已退出才算停妥；若还有本包进程在退出清理，给宽限直到超时
                var alive = pids.Where(pid => pid > 0).Any(IsProcessAliveSafe);
                if (!alive) return;
            }
            await Task.Delay(600).ConfigureAwait(false);
        }
    }
    //End By leewheel

    private void RotateLog(string file)
    {
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length > 0) File.Move(file, file + ".1", true);
            else if (File.Exists(file + ".1")) File.Delete(file + ".1");
        }
        catch { }
    }

    private void WriteState(string id, int pid, string exe)
    {
        try
        {
            var dir = Path.Combine(Root, ".state");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, id + ".json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                pid,
                exe,
                started = DateTime.Now.ToString("o"),
            }), new UTF8Encoding(false));
        }
        catch { }
    }

    private void DeleteState(string id)
    {
        try { File.Delete(Path.Combine(Root, ".state", id + ".json")); } catch { }
    }

    private (int pid, string exe) StateRecord(string id)
    {
        try
        {
            var file = Path.Combine(Root, ".state", id + ".json");
            if (!File.Exists(file)) return (0, "");
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file));
            return (node?["pid"]?.GetValue<int>() ?? 0, node?["exe"]?.GetValue<string>() ?? "");
        }
        catch { return (0, ""); }
    }

    // ---------------------------------------------------------------- 状态
    //By leewheel 20261228 关键修复：StatusAsync 整体放到后台线程池执行，绝不在 UI 线程同步跑 OpenProcess / TCP Connect。
    // 旧实现 rows.FirstOrDefault(r => IsOurs(svc, r.Pid, ProcessTable.PathOf(r.Pid))) 先算参数 PathOf，等于每次状态扫描
    // 都对全机 300+ 个进程（含火绒 HipsDaemon、系统保护进程）逐一 OpenProcess，被驱动钩子挂住时一次扫描卡 30~75 秒，
    // 直接把 UI 线程和启停收尾拖死（界面永远停在「停止中」、卡片按停止没反应）。现改为先按候选进程名过滤（只剩几个 PID）再查路径。
    public Task<IReadOnlyList<ServiceStatus>> StatusAsync() => Task.Run(StatusCoreAsync);

    private async Task<IReadOnlyList<ServiceStatus>> StatusCoreAsync()
    {
        var rows = await ProcessTable.RowsAsync().ConfigureAwait(false);
        var map = await PortUtil.ListeningMapAsync().ConfigureAwait(false);
        var portTasks = new Dictionary<string, Task<bool>>();
        foreach (var s in Config.Services) portTasks[s.Id] = PortUtil.IsOpenAsync(s.Port, 400);
        var aliveTasks = new Dictionary<string, Task<bool>>();
        foreach (var s in Config.Services) aliveTasks[s.Id] = ProcessAliveAsync(s.Id);

        var list = new List<ServiceStatus>();
        foreach (var svc in Config.Services)
        {
            var open = await portTasks[svc.Id].ConfigureAwait(false);
            string state;
            lock (_gate)
            {
                if (_transient.TryGetValue(svc.Id, out var t) && t == "stopping") state = "stopping";
                else if (_transient.TryGetValue(svc.Id, out t) && t == "starting" && !open) state = "starting";
                else state = open ? "running" : "stopped";
            }
            if (state == "stopped" && await aliveTasks[svc.Id].ConfigureAwait(false)) state = "starting";
            string other = "";
            if (state == "running")
            {
                var owner = await OwnerAsync(svc, false, map).ConfigureAwait(false);
                if (owner.pid > 0 && !IsOurs(svc, owner.pid, owner.file))
                {
                    state = "foreign";
                    other = string.IsNullOrEmpty(owner.file) ? $"PID {owner.pid}（读不到程序路径）" : owner.file;
                }
            }
            int pid = 0;
            long memory = 0;
            if (state is "running" or "starting")
            {
                // 只对服务候选 exe 文件名匹配的进程查 PathOf（通常 1~4 个），不再对全机几百个无关进程 OpenProcess
                var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ex in ServiceExes(svc)) candidateNames.Add(Path.GetFileName(ex));
                if (candidateNames.Count == 0) candidateNames.Add(Path.GetFileName(svc.Exe));
                var candidates = rows.Where(r => candidateNames.Contains(r.Name)).ToList();
                ProcRow own = null;
                foreach (var cand in candidates)
                {
                    if (IsOurs(svc, cand.Pid, ProcessTable.PathOf(cand.Pid))) { own = cand; break; }
                }
                if (own != null) { pid = own.Pid; memory = own.MemoryBytes > 0 ? own.MemoryBytes : ProcessTable.WorkingSetOf(own.Pid); }
            }
            bool managed;
            lock (_gate) managed = _children.ContainsKey(svc.Id);
            bool updating;
            lock (_gate) updating = _late.Contains(svc.Id);
            list.Add(new ServiceStatus
            {
                Id = svc.Id,
                Name = svc.Name,
                Port = svc.Port,
                State = state,
                Other = other,
                Pid = pid,
                MemoryBytes = memory,
                Variant = VariantOf(svc),
                Managed = managed,
                HasConsole = svc.Console,
                Updating = updating,
            });
        }
        return list;
    }

    public async Task RaiseStatusAsync()
    {
        //By leewheel 20261228 无订阅者时不再白跑全量 StatusAsync（原每次启停步骤内部都同步扫一遍全机进程路径，白白多花好几秒）
        if (StatusChanged == null) return;
        //End By leewheel
        try { StatusChanged?.Invoke(await StatusAsync()); } catch { }
    }

    private string VariantOf(ServiceConfig svc)
    {
        if (!WithBots) return "";
        foreach (var alt in svc.Alternatives)
            if (File.Exists(Path.Combine(Root, alt.Exists))) return alt.Label;
        return "";
    }

    private async Task<(int pid, string file)> OwnerAsync(ServiceConfig service, bool fresh, Dictionary<int, int> map = null)
    {
        map ??= await PortUtil.ListeningMapAsync(fresh);
        if (!map.TryGetValue(service.Port, out var pid) || pid <= 0) return (0, "");
        var file = ProcessTable.PathOf(pid, fresh);
        return (pid, file);
    }

    private bool IsOurs(ServiceConfig service, int pid, string file)
    {
        if (pid <= 0) return false;
        lock (_gate)
        {
            if (_children.TryGetValue(service.Id, out var child) && child.Pid == pid) return true;
        }
        var exes = ServiceExes(service);
        if (!string.IsNullOrEmpty(file) && exes.Count > 0)
            return exes.Any(e => string.Equals(Path.GetFullPath(e), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase));
        var record = StateRecord(service.Id);
        if (record.pid == pid && !string.IsNullOrEmpty(record.exe) && exes.Any(e => string.Equals(Path.GetFullPath(e), Path.GetFullPath(record.exe), StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private List<string> ServiceExes(ServiceConfig service)
    {
        var list = new List<string>();
        void Add(string rel)
        {
            if (string.IsNullOrWhiteSpace(rel)) return;
            try { list.Add(Path.GetFullPath(Path.Combine(Root, rel))); } catch { }
        }
        Add(service.Exe);
        foreach (var alt in service.Alternatives) Add(alt.Exe);
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<bool> ProcessAliveAsync(string id)
    {
        var record = StateRecord(id);
        if (record.pid <= 0 || string.IsNullOrEmpty(record.exe)) return false;
        if (!record.exe.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) { DeleteState(id); return false; }
        if (!ProcessTable.Alive(record.pid)) { DeleteState(id); return false; }
        var rows = await ProcessTable.RowsAsync();
        var row = rows.FirstOrDefault(r => r.Pid == record.pid);
        if (row == null || !row.Name.Equals(Path.GetFileName(record.exe), StringComparison.OrdinalIgnoreCase))
        {
            DeleteState(id);
            return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- 端口扫描
    public async Task<List<ServiceStatus>> ScanPortsAsync()
    {
        var list = new List<ServiceStatus>();
        //By leewheel 20261226 监听表只取一次（旧版循环内每个端口 fresh=true 各拉一张全表），路径缓存统一本轮有效
        var map = await PortUtil.ListeningMapAsync(true);
        foreach (var svc in Config.Services)
        {
            if (!await PortUtil.IsOpenAsync(svc.Port, 400))
            {
                list.Add(new ServiceStatus { Id = svc.Id, Name = svc.Name, Port = svc.Port, State = "stopped" });
                continue;
            }
            var owner = await OwnerAsync(svc, false, map);
            var mine = IsOurs(svc, owner.pid, owner.file) || IsManaged(svc.Id);
            list.Add(new ServiceStatus
            {
                Id = svc.Id,
                Name = svc.Name,
                Port = svc.Port,
                State = mine ? "running" : "foreign",
                Other = owner.file,
                Pid = owner.pid,
            });
        }
        return list;
    }

    public async Task<int> KillPortOwnerAsync(int port)
    {
        var map = await PortUtil.ListeningMapAsync(true);
        if (!map.TryGetValue(port, out var pid) || pid <= 0)
            throw new InvalidOperationException($"端口 {port} 上没有找到监听进程（可能已经自己退出了）。");
        var service = Config.Services.FirstOrDefault(s => s.Port == port);
        if (service != null && IsOurs(service, pid, ProcessTable.PathOf(pid, true)) && IsManaged(service.Id))
        {
            await StopAsync(service.Id);
            return pid;
        }
        await ProcessTable.KillTreeAsync(pid, true);
        return pid;
    }

    /// <summary>关闭启动器时兜底：结束一切位于本整合包目录内的 worldserver/authserver/mysqld。</summary>
    public async Task<List<string>> KillAllInsideAsync()
    {
        var killed = new List<string>();
        var rows = await ProcessTable.RowsAsync(true);
        var candidates = rows.Where(r => new[] { "worldserver.exe", "authserver.exe", "mysqld.exe" }.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var row in candidates)
        {
            var file = ProcessTable.PathOf(row.Pid, true);
            if (string.IsNullOrEmpty(file)) continue;
            if (!file.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            await ProcessTable.KillTreeAsync(row.Pid, true);
            killed.Add($"{file} (PID {row.Pid})");
        }
        return killed;
    }

    // ---------------------------------------------------------------- 日志 / 控制台
    //By leewheel 20261214 世界服日志里的中文是本地代码页（GBK）写出来的，按 UTF-8 硬读会变成「◆◆◆」，
    // 所以先按 UTF-8 严格解，解不通再退回 GB18030；这样中英混排的日志两头都能正常显示。
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    //By leewheel 20261214 .NET 默认没带 GBK 代码页，为了不额外引 NuGet 包，直接问系统要：
    // MultiByteToWideChar 按 54936（GB18030）解，失败再退 936（GBK）
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] bytes, int byteCount, char[] chars, int charCount);

    private static string DecodeCodePage(byte[] bytes, uint codePage)
    {
        if (bytes.Length == 0) return "";
        var need = MultiByteToWideChar(codePage, 0, bytes, bytes.Length, null, 0);
        if (need <= 0) return null;
        var chars = new char[need];
        var got = MultiByteToWideChar(codePage, 0, bytes, bytes.Length, chars, need);
        return got <= 0 ? null : new string(chars, 0, got);
    }

    public static string DecodeLog(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return "";
        try { return StrictUtf8.GetString(bytes); }
        catch
        {
            return DecodeCodePage(bytes, 54936) ?? DecodeCodePage(bytes, 936) ?? Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>读文件尾部若干字节并按编码自动识别解码（中英混排日志专用）。</summary>
    private static string ReadTail(string file, int maxBytes)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var take = (int)Math.Min(fs.Length, maxBytes);
        if (take <= 0) return "";
        fs.Seek(-take, SeekOrigin.End);
        var buffer = new byte[take];
        var read = 0;
        while (read < take)
        {
            var n = fs.Read(buffer, read, take - read);
            if (n <= 0) break;
            read += n;
        }
        return DecodeLog(read == take ? buffer : buffer.Take(read).ToArray());
    }

    //By leewheel 20261225 「登录服务器的日志显示不全」根治：authserver 的 stdout 走管道时 CRT 是全缓冲（4KB），
    // 启动日志只有 3KB 多，没填满缓冲前一个字节都不会吐给启动器，只能看到启动器写的表头；被强杀时缓冲还会整段丢失。
    // 而 authserver 自己的文件输出（Auth.log，每次启动 w 重写、逐行 flush）是完整的，所以登录服日志统一展示 Auth.log；
    // 万一 Auth.log 不存在（配置里去掉了 Auth 输出）才退回 launcher-auth.log。
    public string DisplayLogFile(string id)
    {
        if (string.Equals(id, "auth", StringComparison.OrdinalIgnoreCase))
        {
            var authLog = Path.Combine(Path.Combine(Paths.ServerDir, "logs"), "Auth.log");
            if (File.Exists(authLog)) return authLog;
        }
        return LogFile(id);
    }
    //End By leewheel

    public async Task<string> TailAsync(string id, int lines = 200)
    {
        var service = Config.Services.FirstOrDefault(s => s.Id == id);
        if (service == null) return "";
        var up = await PortUtil.IsOpenAsync(service.Port) || await ProcessAliveAsync(id);
        if (!up) return "";
        var file = DisplayLogFile(id);
        try
        {
            var text = ReadTail(file, 256 * 1024);
            var parts = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", parts.Skip(Math.Max(0, parts.Length - lines)));
        }
        catch { return ""; }
    }

    /// <summary>读世界服自己的 Server.log 末尾若干行（不管服务在不在跑，上次运行的日志也要能看）。</summary>
    //By leewheel 20261214 首页「世界服日志」用这个：原版就是直接铺 Server.log 尾部，不打开目录
    public string ReadServerLog(int lines = 200)
    {
        var file = Path.Combine(Path.Combine(Paths.ServerDir, "logs"), "Server.log");
        try
        {
            if (!File.Exists(file)) return "";
            var text = ReadTail(file, 256 * 1024);
            var parts = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", parts.Skip(Math.Max(0, parts.Length - lines)));
        }
        catch { return ""; }
    }

    /// <summary>Server.log 的文件信息（大小 + 最后写入），首页日志卡片标题上用。</summary>
    public (long Size, DateTime Time)? ServerLogInfo()
    {
        var file = Path.Combine(Path.Combine(Paths.ServerDir, "logs"), "Server.log");
        try
        {
            if (!File.Exists(file)) return null;
            var info = new FileInfo(file);
            return (info.Length, info.LastWriteTime);
        }
        catch { return null; }
    }

    public async Task<string> SendConsoleAsync(string command, string realmKey = "")
    {
        var line = (command ?? "").Trim();
        if (line.Length == 0) throw new InvalidOperationException("命令不能为空。");
        if (line.Contains('\n') || line.Contains('\r')) throw new InvalidOperationException("一次只能发一条命令。");
        line = line.TrimStart('.');

        Child child = null;
        lock (_gate) _children.TryGetValue("world", out child);
        if (string.IsNullOrEmpty(realmKey) && child != null && !child.Process.HasExited)
        {
            await child.Process.StandardInput.WriteLineAsync(line);
            await child.Process.StandardInput.FlushAsync();
            return "（已发送到世界服控制台）";
        }
        var port = Repack.RaPort > 0 ? Repack.RaPort : 3443;
        if (!string.IsNullOrEmpty(realmKey))
        {
            var realm = new RealmService(Paths, Config, Repack, Log).ReadRealm(realmKey);
            if (realm != null && realm.RaPort > 0) port = realm.RaPort;
        }
        return await RaCommandAsync(port, line, 30000);
    }

    //By leewheel 20261225 按原版 live.cjs raCommand 的协议重写：RA 连接后先出的是 "Authentication Required / Username: "，
// 不是 "AC>"！旧实现一上来就等 "AC>" 提示符，导致所有 RA 命令必失败（实弹：停国度世界服报「远程控制台没有给出登录提示」，
// 然后干等 5 分钟再强杀）。正确流程：Username: → 发用户名 → Password: → 发密码 → 出现 AC> 提示符 → 发命令 →
// server shutdown / server restart 发送成功即返回（世界服马上关，不会再有提示符）；其它命令读到下一个 AC> 提示符为止。
    public async Task<string> RaCommandAsync(int port, string command, int timeoutMs = 15000)
    {
        using var client = new TcpClient();
        var connect = client.ConnectAsync("127.0.0.1", port);
        if (await Task.WhenAny(connect, Task.Delay(5000)) != connect)
            throw new InvalidOperationException($"远程控制台没有响应（端口 {port}）。");
        await connect;
        using var stream = client.GetStream();
        var buffer = new byte[8192];
        var data = new StringBuilder();
        var step = 0;   // 0=等 Username:  1=等 Password:  2=等登录后的 AC>  3=等命令应答

        async Task SendLineAsync(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text + "\r\n");
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        string Clean(string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n')
                .Select(l => Regex.Replace(l, @"^[ \t]*AC>[ \t]*", "").Trim())
                .Where(l => l.Length > 0 && !l.Equals(command, StringComparison.Ordinal))
                .ToList();
            return string.Join("\n", lines.TakeLast(30));
        }

        // 登录阶段最多等 13 秒（提示符出现前），发完命令后按一个固定的 timeoutMs 截止时间等应答
        var loginDeadline = DateTime.UtcNow.AddSeconds(13);
        DateTime? commandDeadline = null;
        DateTime Deadline() => commandDeadline ?? loginDeadline;
        var hardDeadline = DateTime.UtcNow.AddMilliseconds(timeoutMs + 15000);
        while (DateTime.UtcNow < hardDeadline)
        {
            var dl = Deadline();
            var left = (int)(dl - DateTime.UtcNow).TotalMilliseconds;
            if (left <= 0) break;
            var readTask = stream.ReadAsync(buffer, 0, buffer.Length);
            var done = await Task.WhenAny(readTask, Task.Delay(Math.Max(50, left)));
            if (done != readTask) break;
            var read = await readTask;
            if (read <= 0) break;
            data.Append(Encoding.UTF8.GetString(buffer, 0, read));
            var text = data.ToString();
            var prompt = Regex.Match(text, @"(?:^|[\r\n])[ \t]*AC>[ \t]*");
            if (step == 0 && text.Contains("Username:"))
            {
                step = 1;
                data.Clear();
                await SendLineAsync(Repack.RaUsername);
            }
            else if (step == 1 && text.Contains("Password:"))
            {
                step = 2;
                data.Clear();
                await SendLineAsync(Repack.RaPassword);
            }
            else if (step == 2 && prompt.Success)
            {
                step = 3;
                commandDeadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                data.Clear();
                await SendLineAsync(command);
                if (Regex.IsMatch(command, @"^\.?server\s+(shutdown|restart)", RegexOptions.IgnoreCase)) return "已发送";
            }
            else if (step == 2 && Regex.IsMatch(text, @"failed|denied|wrong|error", RegexOptions.IgnoreCase))
            {
                throw new InvalidOperationException("远程控制台登录失败，请检查 Settings/repack.json 的 raUsername / raPassword。");
            }
            else if (step == 3 && prompt.Success)
            {
                return Clean(text[..prompt.Index]);
            }
        }
        throw new InvalidOperationException(step < 2 ? "远程控制台没有给出登录提示。" : step == 2 ? "远程控制台登录后没有出现提示符。" : $"远程控制台没有在 {timeoutMs / 1000} 秒内返回命令结果。");
    }
    //End By leewheel

    // ---------------------------------------------------------------- 账号
    //By leewheel 20261226 建号适配「跳过主服、跑跟随国度」模式：旧版只认 _children["world"] 主服进程，
    // 主服跳过时直接拿主服 RA 端口（没监听）硬连超时，或者把命令发给已不存在的主服。
    // 现在：主服在跑走主服 stdin；主服没跑就找正在运行的国度往它的 RA 端口发命令（超时 45 秒容纳机器人满载延迟）；
    // 建号后轮询账号库确认真正落库，GM 等级按原版 main.cjs 用 account_access SQL 兜底并核验，杜绝「提示成功其实没建成」。
    public async Task<string> CreateAccountAsync(string name, string password, bool gm, bool change = false)
    {
        name = (name ?? "").Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9]{3,17}$"))
            throw new InvalidOperationException("账号只能是 3-17 位字母或数字。");
        if (!Regex.IsMatch(password ?? "", @"^[\x21-\x7E]{6,16}$"))
            throw new InvalidOperationException("密码 6-16 位，不能有空格或中文。");

        var commands = change
            ? new List<string> { $"account set password {name} {password} {password}" }
            : new List<string> { $"account create {name} {password}" };

        var db = new MySqlClient(Root, Repack.MysqlPort > 0 ? Repack.MysqlPort : 3396);
        var safeUser = name.ToUpperInvariant();

        async Task<bool> AccountExistsAsync()
        {
            try
            {
                var v = await db.QueryScalarAsync($"SELECT COUNT(*) FROM acore_auth.account WHERE UPPER(username) = '{safeUser}'", 8000);
                return int.TryParse((v ?? "").Trim(), out var n) && n > 0;
            }
            catch { return false; }
        }

        Child child = null;
        lock (_gate) _children.TryGetValue("world", out child);
        if (child != null && !child.Process.HasExited)
        {
            foreach (var c in commands)
            {
                await child.Process.StandardInput.WriteLineAsync(c);
                await child.Process.StandardInput.FlushAsync();
            }
            if (change) return $"已提交修改 {name} 的密码。";
            // stdin 发完马上返回，世界服在机器人满载时要过一会才执行：轮询账号库最多 20 秒确认落库
            for (var i = 0; i < 40; i++)
            {
                if (await AccountExistsAsync())
                {
                    if (gm) await EnsureGmSqlAsync(db, safeUser);
                    return $"已创建账号 {name}{(gm ? "（GM 3 级）" : "")}。";
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
            throw new InvalidOperationException($"已把建号命令发给世界服，但 20 秒内账号库里还没查到 {name}，可能服务器正忙，请稍后再试或到控制台查看结果。");
        }

        // 主服未由启动器托管运行时：找当前正在运行的国度（跟随启动的国度世界服也有完整控制台与 RA）
        var realms = await new RealmService(Paths, Config, Repack, Log).ListAsync().ConfigureAwait(false);
        var liveRealm = realms.FirstOrDefault(r => r.State == "running");
        if (liveRealm == null)
        {
            // 世界服可能是老大用外部外壳起的：主服端口在跑但不在 _children 里，此时退回主服 RA
            var mainPort = Repack.RaPort > 0 ? Repack.RaPort : 3443;
            if (await PortUtil.IsOpenAsync(mainPort, 500).ConfigureAwait(false))
            {
                var outMain = new List<string>();
                foreach (var c in commands)
                    outMain.Add(await RaCommandAsync(mainPort, c, 45000).ConfigureAwait(false));
                return await FinishVerifyAsync(db, name, safeUser, gm, change, outMain, "主服");
            }
            throw new InvalidOperationException("没有正在运行的世界服（主服或跟随国度都没在跑），建号要先「一键开服」。");
        }

        var realmOut = new List<string>();
        foreach (var c in commands)
            realmOut.Add(await RaCommandAsync(liveRealm.RaPort, c, 45000).ConfigureAwait(false));
        return await FinishVerifyAsync(db, name, safeUser, gm, change, realmOut, liveRealm.Name);
    }

    private static async Task EnsureGmSqlAsync(MySqlClient db, string safeUpperUser)
    {
        try
        {
            await db.ExecAsync(
                $"INSERT INTO acore_auth.account_access (id, gmlevel, RealmID, comment) " +
                $"SELECT id, 3, -1, 'launcher' FROM acore_auth.account WHERE UPPER(username) = '{safeUpperUser}' " +
                "ON DUPLICATE KEY UPDATE gmlevel = 3", 10000);
        }
        catch { }
    }

    private static async Task<string> FinishVerifyAsync(MySqlClient db, string name, string safeUpperUser, bool gm, bool change, List<string> rawOutputs, string where)
    {
        var cleaned = rawOutputs.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var joined = string.Join("\n", cleaned);
        if (Regex.IsMatch(joined, @"already exists|账号已存在|invalid account name|syntax", RegexOptions.IgnoreCase))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(joined) ? $"账号 {name} 已存在。" : joined);

        if (change) return $"已在{where}上提交修改 {name} 的密码。";
        for (var i = 0; i < 20; i++)
        {
            try
            {
                var v = await db.QueryScalarAsync($"SELECT COUNT(*) FROM acore_auth.account WHERE UPPER(username) = '{safeUpperUser}'", 8000);
                if (int.TryParse((v ?? "").Trim(), out var n) && n > 0)
                {
                    if (gm) await EnsureGmSqlAsync(db, safeUpperUser);
                    return $"已创建账号 {name}{(gm ? "（GM 3 级）" : "")}（建在{where}，各国度通用）。";
                }
            }
            catch { }
            await Task.Delay(1000).ConfigureAwait(false);
        }
        throw new InvalidOperationException($"已向{where}发送建号命令，但账号库里一直没查到 {name}。服务器返回：{joined}");
    }
    //End By leewheel

    // ---------------------------------------------------------------- 配置自愈
    private async Task EnsureWorldConsoleAsync()
    {
        try
        {
            var file = Path.Combine(Root, "configs", "worldserver.conf");
            if (!File.Exists(file)) return;
            var text = await File.ReadAllTextAsync(file);
            var port = Repack.RaPort > 0 ? Repack.RaPort.ToString() : "3443";
            var wanted = new (string key, string value)[]
            {
                ("Ra.Enable", "1"),
                ("Ra.Port", port),
                ("Ra.IP", "\"127.0.0.1\""),
            };
            var eol = text.Contains("\r\n") ? "\r\n" : "\n";
            var next = text;
            var changed = false;
            foreach (var (key, value) in wanted)
            {
                var pattern = new Regex($@"^([ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*)(.*)$", RegexOptions.Multiline);
                var match = pattern.Match(next);
                if (match.Success)
                {
                    if (match.Groups[2].Value.Trim().Trim('"').Equals(value.Trim('"'), StringComparison.OrdinalIgnoreCase)) continue;
                    next = pattern.Replace(next, m => m.Groups[1].Value + value, 1);
                }
                else
                {
                    next = next.TrimEnd() + $"{eol}{eol}# 由启动器补齐：远程控制台（仅本机）{eol}{key} = {value}{eol}";
                }
                changed = true;
            }
            if (!changed) return;
            File.Copy(file, $"{file}.bak-{DateTime.Now:yyyy-MM-ddTHH-mm-ss}", true);
            await File.WriteAllTextAsync(file, next, new UTF8Encoding(false));
            Log.Info("已修正 worldserver.conf 的远程控制台（RA）配置。");
        }
        catch (Exception ex)
        {
            Log.Warn("远程控制台配置修复失败：" + ex.Message);
        }
    }

    //By leewheel 20261227 开放给更新后收尾调用（更新覆盖 configs 后必须重查端口与关闭数据库自动更新），并修正 playerbots.conf 实际路径
    public async Task EnsureDatabaseConfigAsync()
    {
        try
        {
            //By leewheel 20261224 端口以 Server\my.ini 为准（my.ini 决定 mysqld 实际监听端口），补 PlayerbotsDatabaseInfo 与 playerbots.conf
            var port = Repack.MysqlPort > 0 ? Repack.MysqlPort : 3396;
            var iniMatch = Regex.Match(File.Exists(Path.Combine(Root, "my.ini")) ? File.ReadAllText(Path.Combine(Root, "my.ini")) : "", @"^[ \t]*port[ \t]*=[ \t]*(\d+)", RegexOptions.Multiline);
            if (iniMatch.Success && int.TryParse(iniMatch.Groups[1].Value, out var iniPort) && iniPort > 0) port = iniPort;
            var world = Path.Combine(Root, "configs", "worldserver.conf");
            var auth = Path.Combine(Root, "configs", "authserver.conf");
            var pb = Path.Combine(Root, "configs", "modules", "playerbots.conf");
            if (!File.Exists(pb)) pb = Path.Combine(Root, "modules", "playerbots.conf");
            var changed = new List<string>();
            if (File.Exists(world)) changed.AddRange(await PatchDatabaseFileAsync(world, port, true));
            if (File.Exists(auth)) changed.AddRange(await PatchDatabaseFileAsync(auth, port, false));
            if (File.Exists(pb)) changed.AddRange(await PatchDatabaseFileAsync(pb, port, false));
            if (changed.Count > 0) Log.Info("已修正服务端配置：" + string.Join("；", changed));
        }
        catch (Exception ex)
        {
            Log.Warn("服务端配置检查失败：" + ex.Message);
        }
    }

    private async Task<List<string>> PatchDatabaseFileAsync(string file, int port, bool world)
    {
        var rawBytes = await File.ReadAllBytesAsync(file);
        var hadBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
        var text = Encoding.UTF8.GetString(rawBytes, hadBom ? 3 : 0, rawBytes.Length - (hadBom ? 3 : 0));
        var changed = new List<string>();
        if (hadBom) changed.Add($"{Path.GetFileName(file)} 去掉 UTF-8 BOM");
        // AzerothCore 连接串格式：host;port;user;password;database —— [1] 才是端口，[2] 账号，[3] 密码！旧版误写 fields[3] 把密码改成了端口
        var keys = world
            ? new[] { "LoginDatabaseInfo", "WorldDatabaseInfo", "CharacterDatabaseInfo", "PlayerbotsDatabaseInfo" }
            : new[] { "LoginDatabaseInfo" };
        var next = text;
        foreach (var key in keys)
        {
            var pattern = new Regex($@"^([ \t]*{key}[ \t]*=[ \t]*"")([^""]*)("")", RegexOptions.Multiline);
            var match = pattern.Match(next);
            if (!match.Success) continue;
            var fields = match.Groups[2].Value.Split(';');
            if (fields.Length < 5) continue;
            if (fields[0] == "127.0.0.1" && fields[1] == port.ToString()) continue;
            fields[0] = "127.0.0.1";
            fields[1] = port.ToString();
            next = pattern.Replace(next, m => m.Groups[1].Value + string.Join(";", fields) + m.Groups[3].Value, 1);
            changed.Add($"{key} 端口 → {port}（账号密码保持不变）");
        }
        foreach (var updKey in Path.GetFileName(file).Equals("playerbots.conf", StringComparison.OrdinalIgnoreCase)
                     ? new[] { "Playerbots.Updates.EnableDatabases" }
                     : new[] { "Updates.EnableDatabases" })
        {
            var updates = new Regex($@"^([ \t]*{Regex.Escape(updKey)}[ \t]*=[ \t]*)(\d+)", RegexOptions.Multiline);
            if (updates.IsMatch(next) && updates.Match(next).Groups[2].Value != "0")
            {
                next = updates.Replace(next, m => m.Groups[1].Value + "0", 1);
                changed.Add($"{Path.GetFileName(file)}：{updKey} 关闭数据库自动更新");
            }
        }
        if (changed.Count > 0)
        {
            File.Copy(file, $"{file}.bak-{DateTime.Now:yyyy-MM-ddTHH-mm-ss}", true);
            await File.WriteAllTextAsync(file, next, new UTF8Encoding(false));
        }
        return changed;
    }
    //End By leewheel

    private static bool ContainsChinese(string path)
    {
        foreach (var ch in path)
            if (ch >= 0x4E00 && ch <= 0x9FFF) return true;
        return false;
    }

    public void Dispose()
    {
        // 只释放本进程的记录，不杀服务（服务由调用方按规则决定是否停止）
        lock (_gate) _children.Clear();
    }
}