using System;
using System.IO;
using System.Linq;
using COALauncher.Services.Mpq;

namespace COALauncher.Services;

//By leewheel 20261214 组合根：一次性把路径、配置、设置、各服务装配好，界面只拿这一份
public sealed class AppServices
{
    public AppPaths Paths { get; private set; }
    public SettingsStore SettingsStore { get; private set; }
    public LauncherSettings Settings => SettingsStore.Current;
    public LauncherConfig Config { get; private set; }
    public RepackSettings Repack { get; private set; }
    public AppLog Log { get; private set; }
    public ServerControl Server { get; private set; }
    public RealmService Realms { get; private set; }
    public BackupService Backup { get; private set; }
    public ClientService Client { get; private set; }
    public ServerConfigService ServerConfig { get; private set; }
    public DiagnosticsService Diagnostics { get; private set; }
    public UpdateService Update { get; private set; }
    public MpqService Mpq { get; private set; }
    public DashboardService Dashboard { get; private set; }
    //By leewheel 20261229 COA小助手（作者：吃吃）：整合包 Tools\COAAssistant 下的第三方桌面工具
    public AssistantService Assistant { get; private set; }
    //End By leewheel
    public PdumpService Pdump { get; private set; }
    public ClockService Clock { get; private set; }
    public LiveService Live { get; private set; }
    public LauncherUpdateService LauncherUpdate { get; private set; }
    //By leewheel 20261224 主服模块页业务、机器人维护（前缀/重建/成就清理）、主服网络设置
    public ModulesMainService ModulesMain { get; private set; }
    public BotMaintenanceService BotMaint { get; private set; }
    public NetworkService Network { get; private set; }
    public MaintenanceExtrasService MaintenanceExtras { get; private set; }
    //By leewheel 20261224 原版国度卡片外观与省电模式服务
    public RealmCardsService RealmCards { get; private set; }
    public EcoService Eco { get; private set; }
    //End By leewheel
    //By leewheel 20261230 BUG 本地凭证（查询码 + 本机密钥），支撑「我的提交」结果阅读区
    public BugCredentialStore BugCredentials { get; private set; }
    public BugResultService BugResults { get; private set; }
    //End By leewheel
    //By leewheel 20261224 自动跟随国度巡检（与原版 followWorldStart 同源：主服世界服一在跑，勾了跟随且未关闭的国度自动拉起）
    private static System.Threading.Timer _followTimer;
    private static System.Threading.Timer _ecoTimer;
    private static readonly System.Threading.SemaphoreSlim _followGate = new(1, 1);
    private static bool _followArmed = true;
    private static int _followTickCount;
    //End By leewheel
    //End By leewheel
    public string MpqError { get; private set; } = "";

    private bool _headlessCli;
    //By leewheel 20261228 headlessCli=true 时不建后台跟随/省电定时器，防止命令行跑完退出前或并行操作时自动拉起别的国度
    public static AppServices Create(bool headlessCli = false)
    {
        var services = new AppServices { _headlessCli = headlessCli };
        services.Paths = new AppPaths();
        services.SettingsStore = new SettingsStore(services.Paths.SettingsFile);
        services.ResolveFolders();
        services.Log = new AppLog(services.Paths.LogDir);
        services.Reload();
        Current = services;
        return services;
    }

    /// <summary>重新读配置（切换实例、改路径后调用），所有依赖配置的服务一起重建。</summary>
    public void Reload()
    {
        Repack = RepackSettings.Load(Paths.ServerDir);
        Config = LauncherConfig.Load(Paths, Repack);
        //By leewheel 20261230 按配置初始化 GitHub 网络代理自适应；玩家开全局代理时自动跟随系统代理
        //  优先级：玩家在设置页亲手填的 > launcher.config.json 里的 proxyMode/proxyUrl > 内置 auto
        //  这样每个玩家都能填自己梯子的端口，绝不写死任何 IP/端口。
        ResolveProxyAndApply();
        //End By leewheel
        Server = new ServerControl(Paths, Config, Repack, Log);
        Realms = new RealmService(Paths, Config, Repack, Log);
        //By leewheel 20261225 主页面「停止服务器」联动先停国度世界服（对齐原版 stopAllServices → realms.stopAll）
        Server.StopRealmsAsync = () => Realms.StopAllRunningAsync();
        //End By leewheel
        //By leewheel 20261226 对齐原版 startEverything：主服关了「跟随启动」(Royaumes\coa.json autostart=false) 且还有国度勾了跟随启动时，
        // 一键开服跳过主服 worldserver，只起 MySQL → authserver → 勾选的国度；否则会把主服和鲜活国度一起拉起来变成两个 worldserver
        //By leewheel 20261226 禁止在 UI 线程用 .GetResult() 包异步（与 ListAsync 未 ConfigureAwait(false) 叠加成主线程 Monitor.Wait 死锁），直接传异步 Task
        Server.SkipMainWorldAtStartAsync = () => Realms.SkipCoaAtStartAsync();
        Server.StartMarkedRealmsAsync = progress => Realms.StartMarkedAsync(progress);
        //End By leewheel
        Backup = new BackupService(Paths, Repack, Log);
        //By leewheel 20261228 客户端启动exe随设置页 32/64 位选择变化，注入设置仓库
        Client = new ClientService(Paths, Config, Repack, Log, SettingsStore);
        //End By leewheel
        ServerConfig = new ServerConfigService(Paths, Realms, Log);
        Diagnostics = new DiagnosticsService(Paths, Config, Repack, Server, Client, Log);
        Update = new UpdateService(Paths, Config, Settings, Log, s => SettingsStore.Save(s), Server);
        Dashboard = new DashboardService(Paths, Log);
        //By leewheel 20261229 COA小助手集成（作者：吃吃 QQ：445919061）
        Assistant = new AssistantService(Paths, Log);
        //End By leewheel
        Pdump = new PdumpService(Paths, Server, Realms, Repack, Log);
        Clock = new ClockService(Paths, Log);
        //By leewheel 20261230 BUG 本地凭证库（本机密钥 + 已提交记录）
        BugCredentials = new BugCredentialStore(Paths);
        BugResults = new BugResultService(this);
        //End By leewheel
        //By leewheel 20261224 时钟国度的读写改走 settings.json 持久化，必须关联配置服务
        Clock.ConfigResolver = () => ServerConfig;
        ModulesMain = new ModulesMainService(Paths, Settings, ServerConfig, Server, Log, Realms, s => SettingsStore.Save(s));
        //By leewheel 20261224 主服 SquidBots 开关与启服变体同步（Reload 重建对象时也要同步上）
        Server.WithBots = !Settings.Modules.TryGetValue("squidbots", out var squidOn) || squidOn;
        ModulesMain.SquidBotsChanged = on => Server.WithBots = on;
        BotMaint = new BotMaintenanceService(Paths, Repack, Server, Realms, ServerConfig, Log);
        Network = new NetworkService(Paths, Repack, Log);
        MaintenanceExtras = new MaintenanceExtrasService(Paths, Server, Realms, Log);
        //By leewheel 20261224 国度卡片外观与省电模式装配，挂接开服前 prepareStart 钩子
        RealmCards = new RealmCardsService(Paths, Log);
        Eco = new EcoService(Paths, Repack, Server, Log);
        //By leewheel 20261224 对照原版 main.cjs prepareStart 完整链：省电唤醒 → 国度卡片配置 → 网络 BindIP 应用（仅已选择时）→ 轮换助手缺键补 0 → 日志降噪
        Server.PrepareStartHook = async () =>
        {
            await Eco.WakeStoppedAsync().ConfigureAwait(false);
            await RealmCards.ApplyAsync().ConfigureAwait(false);
            try
            {
                var net = Network.Read();
                if (net.Chosen)
                {
                    var changed = Network.ApplyFiles(net);
                    if (changed.Count > 0) Log.Info("网络设置已应用到服务端配置文件：" + string.Join("、", changed));
                }
            }
            catch (Exception ex) { Log.Warn("开服网络设置应用跳过：" + ex.Message); }
            StartupMaintenance.KeepRotationOff(Paths.ServerDir, Path.Combine(Paths.ServerDir ?? "", "worldserver.exe"), msg => Log.Info(msg));
            StartupMaintenance.QuietPlayerLogger(Paths.ServerDir, msg => Log.Info(msg));
        };
        //End By leewheel
        //By leewheel 20261228 启动即执行路径守卫：把历史遗留的绝对 LogsDir/DataDir/TalentBuildsPath 纠成包内相对路径
        try
        {
            var root = Paths.ServerDir;
            foreach (var c in ConfigPathGuard.NormalizeMain(root)) Log.Info("路径纠偏：" + c);
            var realmsDir = Path.Combine(root, "Royaumes");
            if (Directory.Exists(realmsDir))
                foreach (var dir in Directory.GetDirectories(realmsDir))
                    foreach (var c in ConfigPathGuard.NormalizeRealm(root, Path.GetFileName(dir))) Log.Info("路径纠偏：" + c);
        }
        catch (Exception ex) { Log.Warn("路径守卫执行跳过：" + ex.Message); }
        // 后台守护定时器全局只建一次（Reload 切换实例后回调通过 AppServices 当前实例解析，不重复挂表）
        if (!_headlessCli)
        {
            if (_followTimer == null)
            {
                _followTimer = new System.Threading.Timer(_ =>
                {
                    var app = Current;
                    if (app != null) _ = app.FollowWorldTickAsync();
                }, null, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(5));
            }
            if (_ecoTimer == null)
            {
                _ecoTimer = new System.Threading.Timer(_ =>
                {
                    var app = Current;
                    if (app != null) _ = app.Eco.TickAsync();
                }, null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60));
                // 启动器一打开：延迟把上次断电/强杀留在未运行世界里的省电休眠值还原（与原版启动钩子一致）
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                    try { await Current.Eco.WakeStoppedAsync().ConfigureAwait(false); } catch { }
                });
            }
        }
        //End By leewheel
        Diagnostics.CrashArchiveAction = () => Task.FromResult($"已归档 {MaintenanceExtras.ArchiveCrashes()} 个崩溃文件（移到各 Crashes\\archive 目录）。");
        Diagnostics.FirewallOpenOverride = async () =>
        {
            var realms = await Realms.ListAsync();
            return await Network.OpenFirewallAsync(realms.Where(r => r.WorldPort > 0).Select(r => r.WorldPort).ToList());
        };
        //End By leewheel
        Live = new LiveService(Paths, Repack, Log);
        //By leewheel 20261224 启动器自更新仓库/分支/清单地址与 config 同步（默认 leewheel/squidbots-launcher，官方直连无反代）
        LauncherUpdate = new LauncherUpdateService(Paths, Log, Config.LauncherUpdateRepo, Config.LauncherUpdateBranch,
            Config.LauncherUpdateUrl.Length > 0 && Config.LauncherUpdateUrl.Contains("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ? Config.LauncherUpdateUrl : "");
        try
        {
            Mpq = new MpqService(Paths, Log, Client);
            MpqError = "";
        }
        catch (Exception ex)
        {
            Mpq = null;
            MpqError = ex.Message;
            Log.Error("MPQ 组件加载失败：" + ex.Message);
        }
    }

    //By leewheel 20261230 代理配置优先级：玩家设置页填的 > 包内 launcher.config.json > 内置 auto。
    //  玩家的地址各人不同（clash 7890/7897、v2ray 10808、ssr 1080、公司代理 8080…），必须由他自己填，
    //  所以这里绝不写死任何默认端口；设置里留空时再回落到配置文件的 proxyUrl，最后才靠 auto 自动识别。
    private void ResolveProxyAndApply()
    {
        var st = Settings;
        var mode = string.IsNullOrWhiteSpace(st?.ProxyMode) ? "" : st.ProxyMode.Trim();
        var url = st?.ProxyUrl ?? "";
        // 玩家在设置里动过（manual / direct）就以他的为准
        var playerSet = !string.IsNullOrWhiteSpace(mode)
                        && (mode.Equals("manual", StringComparison.OrdinalIgnoreCase)
                            || mode.Equals("direct", StringComparison.OrdinalIgnoreCase));
        if (playerSet)
        {
            NetworkProxy.Configure(mode, url);
            return;
        }
        // 玩家没动过：先看配置文件有没有指定，有就用配置的
        if (!string.IsNullOrWhiteSpace(Config?.ProxyUrl) || !string.IsNullOrWhiteSpace(Config?.ProxyMode))
        {
            NetworkProxy.Configure(Config.ProxyMode, Config.ProxyUrl);
            return;
        }
        NetworkProxy.Configure(mode, url);
    }
    //End By leewheel

    public void ResolveFolders()
    {
        // 服务端：设置里的路径（相对路径按启动器目录解析）→ 包内 Server → 启动器目录本身
        var server = Resolve(Settings.InstallPaths.TryGetValue("server", out var s) ? s : "");
        if (string.IsNullOrEmpty(server) || !Directory.Exists(server))
        {
            var candidate = Path.Combine(Paths.PackRoot, "Server");
            server = Directory.Exists(candidate) ? candidate : Paths.PackRoot;
        }
        Paths.ServerDir = AppPaths.NormalizeServerRoot(server);

        // 客户端：设置 → 包内 Client → 包里含 Data 的目录
        var client = Resolve(Settings.InstallPaths.TryGetValue("game", out var g) ? g : "");
        if (string.IsNullOrEmpty(client) || !Directory.Exists(client))
        {
            var candidate = Path.Combine(Paths.PackRoot, "Client");
            client = Directory.Exists(candidate) ? candidate : "";
        }
        Paths.ClientDir = client;

        string Resolve(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            try { return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(Paths.AppDir, value)); }
            catch { return ""; }
        }
    }

    public void SetServerDir(string dir)
    {
        Paths.ServerDir = AppPaths.NormalizeServerRoot(dir);
        Settings.InstallPaths["server"] = Paths.ServerDir;
        SettingsStore.Save(Settings);
        Reload();
    }

    public void SetClientDir(string dir)
    {
        Paths.ClientDir = dir;
        Settings.InstallPaths["game"] = dir;
        SettingsStore.Save(Settings);
        Reload();
    }

    //By leewheel 20261224 后台自动跟随：主服世界服端口在监听（不管谁拉起的），就把勾了「跟随启动」且未关闭、未在跑的国度自动拉起
    public async System.Threading.Tasks.Task FollowWorldTickAsync()
    {
        if (!await _followGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            var worldPort = Repack.WorldPort > 0 ? Repack.WorldPort : 8085;
            if (!await PortUtil.IsOpenAsync(worldPort, 300).ConfigureAwait(false))
            {
                _followArmed = true;
                return;
            }
            _followTickCount++;
            // 每 6 次巡检（约 30 秒）防一次被关闭国度因 realmlist 重灌复活
            if (_followTickCount % 6 == 0)
            {
                try { await Realms.SyncDisabledRealmlistAsync().ConfigureAwait(false); } catch { }
            }
            if (!_followArmed) return;
            _followArmed = false;
            List<RealmInfo> list;
            try { list = await Realms.ListAsync().ConfigureAwait(false); } catch { return; }
            var targets = list.Where(r => r.Autostart && !r.Disabled && string.Equals(r.State, "stopped", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var realm in targets)
            {
                try
                {
                    Log.Info($"跟随主服自动启动国度「{realm.Name}」…");
                    await Realms.StartAsync(realm.Key).ConfigureAwait(false);
                }
                catch (Exception ex) { Log.Warn($"跟随自动启动国度「{realm.Name}」失败：{ex.Message}"); }
            }
        }
        finally { _followGate.Release(); }
    }

    public static AppServices Current { get; private set; }

    public string AppVersion
    {
        get
        {
            //By leewheel 20261224 优先显示精确到分钟的 InformationalVersion（与原版 1.0.yyyyMMddHHmm 版本口径一致）
            var info = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(AppServices).Assembly)?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) return info.Split('+')[0];
            //End By leewheel
            var v = typeof(AppServices).Assembly.GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}