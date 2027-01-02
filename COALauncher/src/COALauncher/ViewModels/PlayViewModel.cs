using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 游戏页：一眼看到“能不能玩”，加上开服/进游戏/客户端修复
public sealed class PlayViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public PlayViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;

        LaunchCommand = new AsyncCommand(LaunchAsync, () => CanLaunch, ex => Ui.Error("启动游戏失败", ex.Message));
        StartServerCommand = new AsyncCommand(StartServerAsync, () => !IsBusy, ex => Ui.Error("开服失败", ex.Message));
        StopServerCommand = new AsyncCommand(StopServerAsync, () => !IsBusy, ex => Ui.Error("停服失败", ex.Message));
        OpenClientFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Paths.ClientDir));
        OpenWtfCommand = new RelayCommand(() => Ui.OpenFolder(System.IO.Path.Combine(App.Paths.ClientDir ?? "", "WTF")));
        //By leewheel 20261225 首页「客户端工具」条已删（与「设置」「服务端→备份」等功能重复），
        // FixRealmlist / ApplyResolution / ClearCache / BackupSettings / RestoreSettings / LocateClient / BackupWorld 一并不再挂到首页

        //By leewheel 20261214 首页英雄区补齐原版的四颗动作 + 右侧六张快捷卡
        CheckUpdateCommand = new RelayCommand(() => _main.SelectedTab = "update");
        //By leewheel 20261226 对齐原版 showAccountRegister：主页点「注册账号」直接弹建号窗口，不再跳走服务端账号页
        RegisterCommand = new RelayCommand(() =>
        {
            try
            {
                var win = new Views.RegisterAccountWindow(App, Ui, _main)
                {
                    Owner = System.Windows.Application.Current?.MainWindow
                };
                win.ShowDialog();
            }
            catch (Exception ex) { App.Log.Error("打开注册窗口失败：" + ex); Ui.Error("打开注册窗口失败", ex.Message); }
        });
        //End By leewheel
        OpenVerifyCommand = new RelayCommand(() => _main.SelectedTab = "verify");
        OpenDashboardCommand = new RelayCommand(() => _main.SelectedTab = "dashboard");
        OpenCoaDataCommand = new RelayCommand(() => _main.SelectedTab = "coadata");
        OpenSettingsCommand = new RelayCommand(() => _main.SelectedTab = "settings");
        //By leewheel 20261225 首页「谁可以加入」直接落到服务端页的网络设置子页（原来是落到「设置」页，那里根本没有联机设置）
        OpenNetworkCommand = new RelayCommand(() => { _main.SelectedTab = "server"; _main.ServerPage.SubTab = "network"; });
        RefreshCoreCommand = new AsyncCommand(async () => { await RefreshClientAsync(); RefreshCoreInfo(); }, () => !IsBusy);

        //By leewheel 20270102 核心版本全局联动：顶栏/首页副标题/核心卡片同源同步
        RepackSettings.Changed += OnCoreVersionChanged;
        RefreshCoreInfo();
        _ = RefreshClientAsync();
        //By leewheel 20261225 首页已删「补丁说明」「世界服日志」「客户端工具」三块（老大：首页太长、更新说明不要、日志别到处放），
        // 对应的命令与后台拉取一并移除，首页只保留：英雄区 / 免费声明 / 在线情况 / COA 数据信息
        RefreshLiveCommand = new AsyncCommand(async () => await RefreshLiveAsync(), () => true, ex => Ui.Error("读取在线情况失败", ex.Message));
        _ = RefreshLiveAsync(true);    // 首页在线情况：开页先读一次
        //By leewheel 20261225 对齐原版 serverhome.js 的 setInterval(refreshLive, 10000)：在线情况每 10 秒自动刷新
        // （否则开服后「世界服状态」一直停在开页那一刻的「没开服」）；静默执行，不弹报错
        //By leewheel 20261226 在线读数改线程池 Timer：原 DispatcherTimer 默认 Background 优先级，首页特效 Render 动画与轮询回调持续排满队列时，
        // 定时器与 await 续体被饿死在 Background 队列里（老大实弹：读数时间停在 18:02:39 再也不动）。线程池 Timer 直接在后台线程触发，不受 UI 队列优先级影响。
        _liveTimer = new System.Threading.Timer(_ => { if (_pageActive) _ = RefreshLiveAsync(true); }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _pageActive = false;
        SetPageActive(true);
        //End By leewheel
    }

    // ---------------------------------------------------------------- 首页英雄区
    public string HeroTitle => App.Config.AppName.Replace("启动器", "服务器");
    public string VersionLine => $"启动器版本 {App.AppVersion}   ·   核心 {(string.IsNullOrWhiteSpace(App.Repack.CoreVersion) ? "未知" : App.Repack.CoreVersion)}   ·   {App.Config.Edition}";

    private string _serverLine = "服务器已停止。";
    public string ServerLine { get => _serverLine; private set => Set(ref _serverLine, value); }

    private bool _serverRunning;
    public bool IsServerRunning { get => _serverRunning; private set { if (Set(ref _serverRunning, value)) { OnPropertyChanged(nameof(IsServerStopped)); } } }
    public bool IsServerStopped => !IsServerRunning;

    public string MySqlPill => Pill("mysql", "MySQL 数据库");
    public string AuthPill => Pill("auth", "登录服务器");
    public string MySqlState => _main.Services.FirstOrDefault(s => s.Id == "mysql")?.State ?? "stopped";
    public string AuthState => _main.Services.FirstOrDefault(s => s.Id == "auth")?.State ?? "stopped";
    public string RealmState => _main.RealmsPage.Items.FirstOrDefault(r => r.State == "running")?.State ?? "stopped";

    private string _realmPill = "国度 未启动";
    public string RealmPill { get => _realmPill; private set => Set(ref _realmPill, value); }

    //By leewheel 20261229 首页状态胶囊：每个运行中的国度一条，随 RealmService 轮询同步增删
    public System.Collections.ObjectModel.ObservableCollection<RealmPillItem> RealmPills { get; } = new();

    private string _coreUpdated = "已就绪";
    public string CoreUpdated { get => _coreUpdated; private set => Set(ref _coreUpdated, value); }

    private string _botsVersion = "核心已内置";
    public string BotsVersion { get => _botsVersion; private set => Set(ref _botsVersion, value); }

    private string _gameCardText = "还没有读取客户端";
    public string GameCardText { get => _gameCardText; private set => Set(ref _gameCardText, value); }

    private string _verifyCardText = "点开做一次全面检查";
    public string VerifyCardText { get => _verifyCardText; private set => Set(ref _verifyCardText, value); }

    //By leewheel 20261225 「谁可以加入」卡片按真实网络设置显示（对齐原版 net.cardLocal/open），不再写死一句「仅限这台电脑」
    public string JoinCardText
    {
        get
        {
            try
            {
                //By leewheel 20261226 网络设置文件 30 秒缓存一次，不再每 3 秒轮询都同步读盘解析 JSON
                if (DateTime.UtcNow - _netReadAt > TimeSpan.FromSeconds(30))
                {
                    var n = App.Network.Read();
                    _joinCardTextCache = n.Mode == "open" ? $"其他电脑可连：{n.Address}" : "仅限这台电脑";
                    _netReadAt = DateTime.UtcNow;
                }
                return _joinCardTextCache;
            }
            catch { return _joinCardTextCache; }
        }
    }

    public ICommand CheckUpdateCommand { get; }
    public ICommand RegisterCommand { get; }
    public ICommand OpenVerifyCommand { get; }
    public ICommand OpenDashboardCommand { get; }
    public ICommand OpenCoaDataCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenNetworkCommand { get; }
    public ICommand RefreshCoreCommand { get; }

    private string Pill(string id, string label)
    {
        var row = _main.Services.FirstOrDefault(s => s.Id == id);
        if (row == null) return label + " 未配置";
        var mem = string.IsNullOrWhiteSpace(row.MemoryText) ? "" : "  " + row.MemoryText;
        return label + mem;
    }

    private void OnCoreVersionChanged()
    {
        void Apply()
        {
            var core = App.Repack?.CoreVersion;
            CoreUpdated = string.IsNullOrWhiteSpace(core) ? "没有找到 worldserver.exe" : $"已更新 {core}";
            OnPropertyChanged(nameof(VersionLine));
            OnPropertyChanged(nameof(CoreLine));
        }
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) Apply();
        else d.BeginInvoke(new Action(Apply));
    }

    private void RefreshCoreInfo()
    {
        //By leewheel 20270102 统一取 RepackSettings.RefreshCurrent（worldserver.exe 实际更新时间），
        // 由 Changed 事件同步刷新 CoreUpdated / VersionLine / CoreLine，杜绝与顶栏版本不一致
        _main.RefreshCoreVersionText();
        var version = App.Dashboard?.Version;
        BotsVersion = string.IsNullOrWhiteSpace(version) ? "核心已内置" : $"核心已内置 v{version}";
    }

    // ---------------------------------------------------------------- 世界服日志
    //By leewheel 20261225 首页「世界服日志」整块已删（世界服日志看服务端页卡片实时日志或顶部「控制台」TAB 即可）

    public MainViewModel Main => _main;
    public System.Collections.ObjectModel.ObservableCollection<ServiceItemViewModel> Services => _main.Services;

    //By leewheel 20261215 首页「在线情况」：在线玩家 / 机器人在线 / 世界服占用（原版 live:stats）
    private LiveSnapshot _live = new();
    public LiveSnapshot Live => _live;
    public string LivePlayers => _live.PlayersText;
    public string LiveBots => _live.Bots < 0 ? "—" : (_live.BotsInCombat > 0 ? $"{_live.Bots}（{_live.BotsInCombat} 个在打）" : _live.Bots.ToString());
    public string LiveMemory => _live.MemoryText;
    public string LiveHeartbeat => _live.HeartbeatText;
    public string LiveUpdated => _liveStamp == "" ? "还没读过" : "读数时间 " + _liveStamp;

    private string _liveStamp = "";
    public ICommand RefreshLiveCommand { get; private set; }
    //By leewheel 20261226 线程池定时器 + 原子防重入标志 + 25 秒硬上限兜底，保证读数绝不永久卡死
    private System.Threading.Timer _liveTimer;
    private int _liveBusyFlag;
    private volatile bool _pageActive = true;
    private DateTime _lastLiveFailLogAt = DateTime.MinValue;
    private DateTime _netReadAt = DateTime.MinValue;
    private string _joinCardTextCache = "仅限这台电脑";

    public void SetPageActive(bool active)
    {
        _pageActive = active;
        if (active)
        {
            _liveTimer?.Change(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(10));
            _ = RefreshLiveAsync(true);
        }
        else
        {
            _liveTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public async Task RefreshLiveAsync(bool quiet = false)
    {
        if (Interlocked.CompareExchange(ref _liveBusyFlag, 1, 0) != 0) return;
        try
        {
            var snapTask = Task.Run(() => App.Live.SnapshotAsync());
            var done = await Task.WhenAny(snapTask, Task.Delay(TimeSpan.FromSeconds(25))).ConfigureAwait(false);
            if (ReferenceEquals(done, snapTask))
            {
                var snap = await snapTask.ConfigureAwait(false);
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        _live = snap;
                        _liveStamp = DateTime.Now.ToString("HH:mm:ss");
                        OnPropertyChanged(nameof(Live));
                        OnPropertyChanged(nameof(LivePlayers));
                        OnPropertyChanged(nameof(LiveBots));
                        OnPropertyChanged(nameof(LiveMemory));
                        OnPropertyChanged(nameof(LiveHeartbeat));
                        OnPropertyChanged(nameof(LiveUpdated));
                    }).Task.ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            if (!quiet) Ui.Error("读取在线情况失败", ex.Message);
            else if (DateTime.UtcNow - _lastLiveFailLogAt > TimeSpan.FromSeconds(60))
            {
                _lastLiveFailLogAt = DateTime.UtcNow;
                App.Log.Info("首页在线读数自动刷新失败（下次自动重试）：" + ex.Message);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _liveBusyFlag, 0);
            //By leewheel 20270102 运行期间核心 exe 被更新包替换后，10 秒内自动同步全 UI 核心版本号
            try { RepackSettings.RefreshCurrent(App.Paths.ServerDir); } catch { }
        }
    }
    //End By leewheel

    //By leewheel 20261225 首页「补丁说明」整块已删（更新说明只在「更新」TAB 看，首页不再重复铺一遍）

    public string GameTitle => App.Config.GameName;
    public string CoreLine => $"核心 {(!string.IsNullOrWhiteSpace(App.Repack.CoreVersion) ? App.Repack.CoreVersion : "未知")}   ·   启动器 {App.AppVersion}   ·   {App.Config.Edition}";
    public string ServerRoot => App.Paths.ServerDir;

    private ClientInfo _client = new();
    public ClientInfo Client { get => _client; private set => Set(ref _client, value); }

    private bool _clientBusy;
    public bool ClientBusy { get => _clientBusy; private set => Set(ref _clientBusy, value); }

    //By leewheel 20261226 游戏运行状态独立缓存（每 4 秒随状态轮询重查，不跑 DirSize 磁盘统计），游戏关掉后「开始游戏」自动恢复可点
    private bool _gameRunningCache;
    private DateTime _gameCheckAt = DateTime.MinValue;

    private bool IsGameRunningNow()
    {
        if (DateTime.UtcNow - _gameCheckAt < TimeSpan.FromSeconds(4)) return _gameRunningCache;
        _gameCheckAt = DateTime.UtcNow;
        //By leewheel 20261228 运行状态识别同时覆盖 Ascension.exe 与 CoA64.exe，切位数后按钮状态准确
        var names = (App.Config.ProcessNames != null && App.Config.ProcessNames.Count > 0
                ? App.Config.ProcessNames
                : new List<string> { "Ascension.exe", "Wow.exe" })
            .Concat(new[] { "Ascension.exe", "CoA64.exe" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        //End By leewheel
        foreach (var raw in names)
        {
            var baseName = System.IO.Path.GetFileNameWithoutExtension(raw);
            if (string.IsNullOrWhiteSpace(baseName)) continue;
            System.Diagnostics.Process[] procs = null;
            try
            {
                procs = System.Diagnostics.Process.GetProcessesByName(baseName);
                if (procs.Length > 0) { _gameRunningCache = true; return true; }
            }
            catch { }
            finally
            {
                if (procs != null) foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
        }
        _gameRunningCache = false;
        return false;
    }

    //By leewheel 20261226 对齐原版 playButton：客户端目录有效且不忙碌时按钮就不灰掉（游戏已开着时按钮显示「游戏运行中」，点了给明确说明）；
    // 世界服和跟随国度都没开时点「开始游戏」自动先一键开服再拉起游戏（原版 gamePlay({startServer}) 行为）
    public bool CanLaunch => Client.Exists && Client.ExecutableExists && !IsBusy;
    public string PlayButtonText => IsGameRunningNow() ? "游戏运行中" : "开始游戏";
    public string PlayButtonHint => IsGameRunningNow()
        ? "游戏客户端正在运行中（点按只查看提示，不会重复开第二个客户端）"
        : IsServerRunning ? "启动游戏客户端进入游戏" : "服务器还没开：点一下会先帮你一键启动服务器，起来后自动进游戏";
    //End By leewheel

    // ---------------------------------------------------------------- 展示文本
    private string _summary = "还没有读取到服务器状态";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _realmSummary = "——";
    public string RealmSummary { get => _realmSummary; private set => Set(ref _realmSummary, value); }

    private string _clientState = "未设置客户端目录";
    public string ClientState { get => _clientState; private set => Set(ref _clientState, value); }

    private string _clientDetail = "";
    public string ClientDetail { get => _clientDetail; private set => Set(ref _clientDetail, value); }

    //By leewheel 20261214 客户端指示灯状态：直接给出状态枚举值，交给 StateBrush 上色
    private string _clientDotState = "stopped";
    public string ClientDotState { get => _clientDotState; private set => Set(ref _clientDotState, value); }

    private string _realmlistState = "—";
    public string RealmlistState { get => _realmlistState; private set => Set(ref _realmlistState, value); }

    private string _playHint = "点「一键启动服务器」，等世界服初始化完成后就能进游戏。";
    public string PlayHint { get => _playHint; private set => Set(ref _playHint, value); }

    public ICommand LaunchCommand { get; }
    public ICommand StartServerCommand { get; }
    public ICommand StopServerCommand { get; }
    public ICommand OpenClientFolderCommand { get; }
    public ICommand OpenWtfCommand { get; }

    //By leewheel 20261214 首页底部「备份世界库」：直接调备份服务，产物落在 Server\Backups
    public ICommand BackupWorldCommand { get; }

    private async Task BackupWorldAsync()
    {
        IsBusy = true;
        try
        {
            var entry = await App.Backup.CreateAsync(true, "首页快捷备份", new Progress<string>(m => Ui.Toast(m, "info")));
            Ui.Toast($"世界库备份完成：{entry.Name}", "ok");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------------------------------------------------------- 状态汇总
    private string _summarySignature = "";

    //By leewheel 20261226 摘要刷新无变化静默跳过：不再每 3 秒无条件触发 9 个属性重绑与全局命令重查
    public void UpdateSummary()
    {
        var rows = _main.Services.ToList();
        var running = rows.Count(s => s.State == "running");
        var realms = _main.RealmsPage.Items.Where(r => r.State == "running").Select(r => r.Name).ToList();
        var world = rows.FirstOrDefault(s => s.Id == "world");
        var liveRealm = _main.RealmsPage.Items.FirstOrDefault(r => r.State == "running");
        var gameRunning = IsGameRunningNow();
        //By leewheel 20261226 摘要签名纳入游戏进程状态与 IsBusy，游戏退出/忙碌切换时同步刷新按钮可用性
        var sig = string.Join("|", rows.Select(r => r.State + ":" + r.MemoryText).Append(string.Join(",", realms)))
                  + "|" + liveRealm?.MemoryText + "|" + RealmlistState + "|" + ClientState + "|" + gameRunning + "|" + IsBusy;
        if (sig == _summarySignature) return;
        _summarySignature = sig;
        _gameRunningCache = gameRunning;

        //By leewheel 20261226 「服务器在运行」必须同时认可跟随国度：一键开服跳过主服只起国度（如 Malfurion）时，
        // 主服 world 卡片是 stopped 但国度世界服已经在跑——旧代码只看主服 world，导致按钮不变「停止服务器」、文字误报世界服没起来。
        var mysqlUp = rows.FirstOrDefault(s => s.Id == "mysql")?.State == "running";
        var authUp = rows.FirstOrDefault(s => s.Id == "auth")?.State == "running";
        var mainWorldUp = world?.State == "running";
        var worldUp = world?.State is "running" or "starting";
        var anyWorldUp = worldUp || liveRealm != null;
        var serverReady = mysqlUp && authUp && (mainWorldUp || liveRealm != null);

        Summary = $"MySQL {Hint(rows, "mysql")}   ·   世界服 {(worldUp ? "运行中" : (liveRealm != null ? liveRealm.Name + " 运行中" : Hint(rows, "world")))}   ·   登录服 {Hint(rows, "auth")}";
        RealmSummary = realms.Count == 0 ? "没有国度在运行" : $"{realms.Count} 个国度在运行：{string.Join("、", realms)}";

        PlayHint = serverReady
            ? "服务器已就绪，点「开始游戏」就能玩。"
            : anyWorldUp ? "正在做开服前准备：登录服与数据库就绪后即可进入游戏。"
            : running == 0 ? "服务器没有启动：点「一键启动服务器」。" : "有服务还没起来，去「服务端」页看看哪一项不对。";

        IsServerRunning = anyWorldUp;
        ServerLine = IsServerRunning
            ? (liveRealm != null && !worldUp
                ? $"服务器运行中（{liveRealm.Name}）。玩家连接 127.0.0.1:{liveRealm.WorldPort}。"
                : $"服务器运行中{(liveRealm == null ? "" : $"（含 {liveRealm.Name}）")}。玩家连接 127.0.0.1。")
            : running > 0 ? "部分服务在运行：世界服还没起来，进不去游戏。" : "服务器已停止。点「一键启动服务器」就能玩。";
        RealmPill = liveRealm == null
            ? "国度 未启动"
            : $"{liveRealm.Name}{(string.IsNullOrWhiteSpace(liveRealm.MemoryText) ? "" : "  " + liveRealm.MemoryText)}";
        //By leewheel 20261229 同步首页国度胶囊：运行中的国度各一条，停止后自动消失
        SyncRealmPills();
        OnPropertyChanged(nameof(MySqlPill));
        OnPropertyChanged(nameof(AuthPill));
        OnPropertyChanged(nameof(MySqlState));
        OnPropertyChanged(nameof(AuthState));
        OnPropertyChanged(nameof(RealmState));
        OnPropertyChanged(nameof(JoinCardText));
        GameCardText = string.IsNullOrWhiteSpace(RealmlistState) ? ClientState : $"{RealmlistState}";
        VerifyCardText = serverReady ? "服务都在跑，点开复查一遍" : "点开做一次全面检查";

        OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(PlayButtonText));
        OnPropertyChanged(nameof(PlayButtonHint));
        UiCommandRefresh.Request();
    }
    //End By leewheel

    //By leewheel 20261229 同步首页国度胶囊：运行中的国度各一条，停止后自动消失
    private void SyncRealmPills()
    {
        var running = _main.RealmsPage.Items.Where(r => r.State == "running").ToList();
        foreach (var stale in RealmPills.Where(p => running.All(r => r.Key != p.Key)).ToList())
            RealmPills.Remove(stale);
        foreach (var realm in running)
        {
            if (RealmPills.Any(p => p.Key == realm.Key)) continue;
            RealmPills.Add(new RealmPillItem
            {
                Key = realm.Key,
                Text = realm.Name + (string.IsNullOrWhiteSpace(realm.MemoryText) ? "" : "  " + realm.MemoryText),
                State = "running"
            });
        }
    }

    private static string Hint(System.Collections.Generic.IEnumerable<ServiceItemViewModel> rows, string id)
    {
        var row = rows.FirstOrDefault(s => s.Id == id);
        if (row == null) return "未配置";
        return row.StateHint;
    }

    public async Task RefreshClientAsync()
    {
        ClientBusy = true;
        try
        {
            Client = await App.Client.InfoAsync();
            _gameRunningCache = Client.Running;
            if (!Client.Exists)
            {
                ClientState = "没有找到客户端目录";
                ClientDetail = "在「设置」里选择游戏客户端目录（含 Data 的那一层）。";
                ClientDotState = "foreign";
            }
            else if (!Client.ExecutableExists)
            {
                ClientState = "客户端目录里缺少游戏程序";
                ClientDetail = Client.Executable;
                ClientDotState = "foreign";
            }
            else if (Client.Running)
            {
                ClientState = "游戏正在运行";
                ClientDetail = Client.Executable;
                ClientDotState = "starting";
            }
            else
            {
                ClientState = "可以进入游戏";
                ClientDetail = $"{Client.Executable}   分辨率 {(string.IsNullOrEmpty(Client.Resolution) ? "未设置" : Client.Resolution)}   缓存 {Client.CacheBytes / 1048576.0:0.0} MB";
                ClientDotState = "running";
            }

            RealmlistState = Client.RealmlistState switch
            {
                "ok" => "已指向本机登录服",
                "wrong" => $"指向了 {Client.RealmlistValue}（应为 {Client.RealmlistExpected}）",
                _ => "缺少 realmlist，进游戏会连不上",
            };
            OnPropertyChanged(nameof(CanLaunch));
        OnPropertyChanged(nameof(PlayButtonText));
        OnPropertyChanged(nameof(PlayButtonHint));
        }
        catch (Exception ex)
        {
            Ui.Toast("读取客户端信息失败：" + ex.Message, "err");
        }
        finally
        {
            ClientBusy = false;
            UiCommandRefresh.Request();
        }
    }

    // ---------------------------------------------------------------- 操作
    //By leewheel 20261227 老大定规：从今以后不再限制更新，不更新也一直可以玩。
    // 开服/进游戏不再做强制更新拦截，也不再请求远端策略（直接放行，永远不会弹「需要先更新」）
    private Task<bool> EnsureUpdateGateAsync()
    {
        return Task.FromResult(true);
    }
    //End By leewheel

    private Task LaunchAsync() => RunAsync("正在启动游戏…", async () =>
    {
        //By leewheel 20261214 强制更新未完成时不许进游戏（原版 force:check 的 blockStart 语义）
        if (!await EnsureUpdateGateAsync()) return;
        if (IsGameRunningNow())
        {
            Ui.Info("游戏已在运行", "游戏客户端已经在运行了，切到游戏窗口继续玩即可，不用重复启动。");
            await RefreshClientAsync();
            return;
        }
        if (Client.RealmlistState != "ok")
        {
            if (!Ui.Confirm("realmlist 不对", $"客户端的 realmlist 现在是「{(string.IsNullOrWhiteSpace(Client.RealmlistValue) ? "空" : Client.RealmlistValue)}」，应指向 {Client.RealmlistExpected}。\n要我先修正再进游戏吗？")) return;
            await App.Client.ConfigureRealmlistAsync();
        }
        //By leewheel 20261226 对齐原版 gamePlay({startServer:true})：主服和跟随国度都没在跑时，先帮玩家把服务器拉起来再进游戏，
        // 不再让玩家进登录界面干瞪眼掉线
        UpdateSummary();
        if (!IsServerRunning)
        {
            Ui.Toast("服务器还没开，先帮你一键启动服务器，服务器起来后自动进游戏…", "info");
            var startProgress = new Progress<string>(m => Ui.Toast(m, "info"));
            await Task.Run(() => App.Server.StartAllAsync(startProgress, includeMainWorld: true));
            await _main.RefreshAsync(true);
            UpdateSummary();
            if (!IsServerRunning)
            {
                Ui.Error("服务器还没就绪", "开服命令已执行完，但世界服还没进入运行状态。请稍等世界服加载完后再点「开始游戏」。");
                return;
            }
        }
        await App.Client.LaunchGameAsync();
        Ui.Toast("游戏已启动", "ok");
        await RefreshClientAsync();
        //By leewheel 20261226 修复「进游戏后最小化启动器」完全不生效（老大实弹）：旧代码只弹了一句「启动器可以最小化」的提示，
        // 根本没执行最小化。对齐原版 main.cjs 的 window.minimize()：游戏拉起成功后直接把主窗口最小化到任务栏，让出前台给游戏。
        if (App.Settings.MinimizeOnLaunch)
        {
            var mainWin = System.Windows.Application.Current?.MainWindow;
            if (mainWin != null) mainWin.WindowState = System.Windows.WindowState.Minimized;
        }
        //End By leewheel
    });

    //By leewheel 20261225 忙碌提示文案与实际严格启动顺序保持一致（原为 MySQL、世界服、登录服 误导顺序）
    private Task StartServerAsync() => RunAsync("正在一键启动服务器（MySQL 完全就绪 → 登录服 → 主服世界服）…", async () =>
    {
        //By leewheel 20261214 强制更新未完成时不许开服（避免拿旧核心跑新库）
        if (!await EnsureUpdateGateAsync()) return;
        //By leewheel 20261228 一键启动服务器包含主服世界服（includeMainWorld=true），不再因跟随启动开关跳过主服 worldserver
        var progress = new Progress<string>(m => Ui.Toast(m, "info"));
        await Task.Run(() => App.Server.StartAllAsync(progress, includeMainWorld: true));
        await _main.RefreshAsync(true);
        Ui.Toast("服务器已启动（MySQL / 登录服 / 主服世界服均已就绪）", "ok");
    });

    private Task StopServerAsync() => RunAsync("正在停止服务器（世界服会先存档）…", async () =>
    {
        await App.Server.StopAllAsync();
        await _main.RefreshAsync(true);
        Ui.Toast("服务器已全部停止", "info");
    });

    private Task FixRealmlistAsync() => RunAsync("正在写入 realmlist…", async () =>
    {
        var value = await App.Client.ConfigureRealmlistAsync();
        Ui.Toast("realmlist 已指向 " + value, "ok");
        await RefreshClientAsync();
    });

    private Task ApplyResolutionAsync() => RunAsync("正在按主屏分辨率刷新游戏设置…", async () =>
    {
        var value = await App.Client.ApplyResolutionAsync();
        Ui.Toast("游戏分辨率已写成 " + value, "ok");
        await RefreshClientAsync();
    });

    private Task ClearCacheAsync() => RunAsync("正在清理客户端缓存…", async () =>
    {
        if (!Ui.Confirm("清理缓存", "会删除客户端 Cache 目录（不影响角色与设置）。继续？")) return;
        await Task.Run(() => App.Client.ClearCache());
        Ui.Toast("缓存已清理", "ok");
        await RefreshClientAsync();
    });

    private Task BackupSettingsAsync() => RunAsync("正在备份游戏设置…", async () =>
    {
        var entry = await Task.Run(() => App.Client.BackupSettings("manual"));
        Ui.Toast("已备份游戏设置：" + entry.Name, "ok");
        await Task.CompletedTask;
    });

    private void RestoreSettings()
    {
        var list = App.Client.SettingsBackups();
        if (list.Count == 0) { Ui.Info("没有备份", "还没有备份过游戏设置。"); return; }
        //By leewheel 20261224 对齐原版 WTF 恢复列表：点选备份还原（不再手输文件名），还原前自动保留当前设置副本
        if (!Ui.TryPickFromList("恢复游戏设置", list, out var chosen,
            b => $"{b.CreatedAt:yyyy-MM-dd HH:mm}　{b.Name}",
            b => "选中后恢复这一份界面设置（现有设置会先自动另存一份）", "恢复这一份")) return;
        try
        {
            App.Client.RestoreSettings(chosen);
            Ui.Toast("设置已恢复", "ok");
        }
        catch (Exception ex)
        {
            Ui.Error("恢复失败", ex.Message);
        }
    }

    private void LocateClient()
    {
        var dir = Ui.PickFolder("选择游戏客户端目录（含 Data 的那一层）", App.Paths.ClientDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        if (!AppPaths.LooksLikeClient(dir))
        {
            if (!Ui.Confirm("这个目录不太像客户端", "里面没看到 Data 或游戏程序。还是要用它吗？")) return;
        }
        App.SetClientDir(dir);
        Ui.Toast("客户端目录已更新", "ok");
        _ = RefreshClientAsync();
        OnPropertyChanged(nameof(Client));
        _main.SettingsPage.ReloadPaths();
    }
}

//By leewheel 20261229 首页状态胶囊：每个运行中的国度一条
public sealed class RealmPillItem
{
    public string Key { get; init; } = "";
    public string Text { get; init; } = "";
    public string State { get; init; } = "running";
}