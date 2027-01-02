using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 主窗口模型：导航、顶部状态、全局提示，以及各页面模型
public sealed class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    //By leewheel 20261227 启动器自更新后台自动检测：启动查一次，之后每 30 分钟复查（对齐原版 setInterval 30 分钟）
    private readonly DispatcherTimer _launcherCheckTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private bool _launcherTimerStarted;
    private string _notifiedLauncherVersion = "";
    private string _dismissedLauncherVersion = "";
    private int _tick;
    //By leewheel 20261228 _polling 已改为下方 _pollStartedAtUtc 时间戳看门狗
    private DateTime _lastPollErrorLogAt = DateTime.MinValue;

    public MainViewModel(AppServices app, Ui ui)
    {
        App = app;
        Ui = ui;
        ui.ToastAction = ShowToast;

        //By leewheel 20261226 各页面 ViewModel 改为按需懒创建（见下方属性 getter）：
        // 原构造器一次性 new 出全部 15 个 VM，其中更新页立刻连发 GitHub 请求、配置页同步读全量配置、
        // 资源页后台打开大型 MPQ、首页同步读网络设置等，导致启动与首次切页同时争抢磁盘/网络/线程池。
        //End By leewheel

        //By leewheel 20261228 服务卡片各自独立启停锁，完成后回调 RefreshAsync(false) 立即刷新全部卡片状态与底部状态栏
        //By leewheel 20261229 按 Config.Services 顺序构建（默认 mysql → auth → world，与启动顺序一致），不再硬编码顺序
        foreach (var service in app.Config.Services)
            Services.Add(new ServiceItemViewModel(app, ui, ServerPage, service, w => RefreshAsync(w)));

        _poll.Tick += async (_, _) => await PollAsync();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastVisible = false; };
        //By leewheel 20261227 每 30 分钟自动复查启动器更新（发现新版只显示提示条，不打断当前操作）
        _launcherCheckTimer.Tick += async (_, _) => await AutoCheckLauncherUpdateAsync(true);
        //End By leewheel

        SelectedTab = app.Settings.StartPage == "server" ? "server" : "play";

        RefreshFoldersCommand = new RelayCommand(() => { App.ResolveFolders(); App.Reload(); RebuildServices(); _ = RefreshAsync(true); });
        OpenServerFolderCommand = new RelayCommand(() => ui.OpenFolder(App.Paths.ServerDir));
        OpenClientFolderCommand = new RelayCommand(() => ui.OpenFolder(App.Paths.ClientDir));
        OpenLogsCommand = new RelayCommand(() => ui.OpenFolder(App.Paths.LogDir));
        OpenBackupsCommand = new RelayCommand(() => ui.OpenFolder(App.Backup.Folder));
        NavigateCommand = new RelayCommand(p => SelectedTab = p as string ?? "play");
        //By leewheel 20261229 提交服务已恢复：点「问题提交」直接进提交表单页（bug 页）。
        // 此前权限被封时用 Ui.Notice 弹窗挡一下，现已恢复可提交，弹窗去掉。
        ShowIssueSubmitBlockedCommand = new RelayCommand(() => SelectedTab = "bug");
        //End By leewheel
        ShowAboutCommand = new RelayCommand(ShowAbout);
        ShowTokenCommand = new RelayCommand(ShowToken);
        //By leewheel 20261225 服务端子页「控制台」已删（与顶部「控制台」TAB 重复），这里指向顶部控制台页
        OpenConsoleTabCommand = new RelayCommand(() => { SelectedTab = "console"; });
        //By leewheel 20261224 原版 force-update.js：强制更新遮罩点「立即更新」后关掉遮罩并跳更新页（本次会话不再重复弹，下次重启再查）
        ForceMaskGoCommand = new RelayCommand(() =>
        {
            ForceMaskVisible = false;
            SelectedTab = "update";
        });
        //By leewheel 20261227 启动器新版本顶部提示条：立即更新 / 稍后。
        // 老大定规：点「立即更新」并确认后直接在顶部提示条里执行下载/校验/安装，不切换到更新页
        LauncherNoticeGoCommand = new AsyncCommand(RunTopLauncherUpdateAsync,
            () => !_launcherTopBusy,
            ex => Ui.Error("更新启动器失败", ex.Message));
        //End By leewheel
        LauncherNoticeDismissCommand = new RelayCommand(() =>
        {
            _dismissedLauncherVersion = _notifiedLauncherVersion;
            LauncherNoticeVisible = false;
        });
        //End By leewheel
    }

    //By leewheel 20261227 启动器自更新自动检测与顶部提示条（修复：之前只有打开更新页才会检测，启动后永远不会自动查新版）
    public async Task AutoCheckLauncherUpdateAsync(bool force = false)
    {
        try
        {
            if (!_launcherTimerStarted)
            {
                _launcherTimerStarted = true;
                _launcherCheckTimer.Start();
            }
            await UpdatePage.AutoCheckLauncherAsync(force);
        }
        catch (Exception ex) { App.Log.Warn("启动器自动检测更新失败：" + ex.Message); }
    }

    //By leewheel 20261227 顶部提示条直接执行启动器自更新：不切页，确认后顶部显示进度条与阶段文字；取消/失败则恢复提示条
    private bool _launcherTopBusy;

    private async Task RunTopLauncherUpdateAsync()
    {
        if (_launcherTopBusy) return;
        _launcherTopBusy = true;
        LauncherNoticeVisible = false;
        try
        {
            var page = UpdatePage;
            await page.ConfirmAndInstallLauncherAsync();
            if (page.LauncherInfo != null && page.LauncherInfo.IsNewer && _dismissedLauncherVersion != _notifiedLauncherVersion)
                LauncherNoticeVisible = true;
        }
        finally
        {
            _launcherTopBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void NotifyLauncherUpdate(LauncherUpdateInfo info)
    {
        if (info == null || !info.IsNewer) return;
        _notifiedLauncherVersion = info.Version ?? "";
        if (_dismissedLauncherVersion == _notifiedLauncherVersion) return;
        LauncherNoticeText = $"发现新版启动器 {info.Version}（当前 {info.CurrentVersion}{(string.IsNullOrWhiteSpace(info.SizeText) ? "" : " · " + info.SizeText)}）";
        LauncherNoticeVisible = true;
        App.Log.Info($"自动检测到新版启动器：{info.CurrentVersion} → {info.Version}，已在顶部显示更新提示");
    }

    private bool _launcherNoticeVisible;
    public bool LauncherNoticeVisible { get => _launcherNoticeVisible; private set => Set(ref _launcherNoticeVisible, value); }
    private string _launcherNoticeText = "";
    public string LauncherNoticeText { get => _launcherNoticeText; private set => Set(ref _launcherNoticeText, value); }
    public ICommand LauncherNoticeGoCommand { get; }
    public ICommand LauncherNoticeDismissCommand { get; }
    //End By leewheel

    private bool _forceMaskVisible;
    public bool ForceMaskVisible { get => _forceMaskVisible; private set => Set(ref _forceMaskVisible, value); }
    private string _forceMaskCurrent = "";
    public string ForceMaskCurrent { get => _forceMaskCurrent; private set => Set(ref _forceMaskCurrent, value); }
    private string _forceMaskMin = "";
    public string ForceMaskMin { get => _forceMaskMin; private set => Set(ref _forceMaskMin, value); }
    private string _forceMaskReason = "";
    public string ForceMaskReason { get => _forceMaskReason; private set => Set(ref _forceMaskReason, value); }
    public ICommand ForceMaskGoCommand { get; }

    public Task CheckForcePolicyAsync()
    {
        //By leewheel 20261227 老大定规：不再限制更新，不更新也一直可以玩。
        // 启动强制更新全屏遮罩永久关闭：不再请求远端策略，也不会再挡住玩家。
        ForceMaskVisible = false;
        return Task.CompletedTask;
    }
    //End By leewheel

    public AppServices App { get; }
    public Ui Ui { get; }

    public ObservableCollection<ServiceItemViewModel> Services { get; } = new();

    //By leewheel 20261229 国度世界服卡片：每个运行中的国度一张，随 RealmService 轮询同步增删
    public ObservableCollection<RealmWorldCard> RealmCards { get; } = new();

    //By leewheel 20261226 15 个页面 ViewModel 懒加载属性（首次访问才实例化，之后复用同一实例）
    private PlayViewModel _play; public PlayViewModel Play => _play ??= new PlayViewModel(App, Ui, this);
    private ServerViewModel _serverPage; public ServerViewModel ServerPage => _serverPage ??= new ServerViewModel(App, Ui, this);
    private RealmsViewModel _realmsPage; public RealmsViewModel RealmsPage => _realmsPage ??= new RealmsViewModel(App, Ui, this);
    private MpqViewModel _mpqPage; public MpqViewModel MpqPage => _mpqPage ??= new MpqViewModel(App, Ui, this);
    private DashboardViewModel _dashboardPage; public DashboardViewModel DashboardPage => _dashboardPage ??= new DashboardViewModel(App, Ui, this);
    //By leewheel 20261229 COA小助手（作者：吃吃 QQ：445919061）
    private AssistantViewModel _assistantPage; public AssistantViewModel AssistantPage => _assistantPage ??= new AssistantViewModel(App, Ui, this);
    //End By leewheel
    private ModulesViewModel _modulesPage; public ModulesViewModel ModulesPage => _modulesPage ??= new ModulesViewModel(App, Ui, this);
    private TransferViewModel _transferPage; public TransferViewModel TransferPage => _transferPage ??= new TransferViewModel(App.Realms, App, Ui);
    private ConsoleViewModel _consolePage; public ConsoleViewModel ConsolePage => _consolePage ??= new ConsoleViewModel(App, Ui, this);
    private WizardViewModel _wizardPage; public WizardViewModel WizardPage => _wizardPage ??= new WizardViewModel(App, Ui, this);
    private CoaDataViewModel _coaDataPage; public CoaDataViewModel CoaDataPage => _coaDataPage ??= new CoaDataViewModel(App, Ui);
    private BugReportViewModel _bugPage; public BugReportViewModel BugPage => _bugPage ??= new BugReportViewModel(App, Ui);
    private UpdateViewModel _updatePage; public UpdateViewModel UpdatePage => _updatePage ??= new UpdateViewModel(App, Ui, this);
    private ConfigViewModel _configPage; public ConfigViewModel ConfigPage => _configPage ??= new ConfigViewModel(App, Ui, this);
    private VerifyViewModel _verifyPage; public VerifyViewModel VerifyPage => _verifyPage ??= new VerifyViewModel(App, Ui, this);
    private SettingsViewModel _settingsPage; public SettingsViewModel SettingsPage => _settingsPage ??= new SettingsViewModel(App, Ui, this);
    //End By leewheel

    public ICommand RefreshFoldersCommand { get; }
    public ICommand OpenServerFolderCommand { get; }
    public ICommand OpenClientFolderCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand OpenBackupsCommand { get; }
    public ICommand NavigateCommand { get; }
    public ICommand ShowIssueSubmitBlockedCommand { get; }
    public ICommand ShowAboutCommand { get; }
    public ICommand ShowTokenCommand { get; }
    public ICommand OpenConsoleTabCommand { get; }

    // ---------------------------------------------------------------- 顶部信息
    public string AppName => App.Config.AppName;

    public string VersionText => $"启动器 {App.AppVersion}   ·   核心 {(!string.IsNullOrWhiteSpace(App.Repack.CoreVersion) ? App.Repack.CoreVersion : "未知")}";

    //By leewheel 20261227 核心文件更新后刷新顶部「核心」版本显示，避免标题栏一直停在旧值/占位值
    //By leewheel 20270102 统一走 RepackSettings.RefreshCurrent，广播给首页/设置/BUG 页，消除三处显示不一致
    public void RefreshCoreVersionText()
    {
        try { RepackSettings.RefreshCurrent(App.Paths.ServerDir); } catch { }
        OnPropertyChanged(nameof(VersionText));
    }
    //End By leewheel

    public string ServerDirText => App.Paths.ServerDir;
    public string ClientDirText => string.IsNullOrEmpty(App.Paths.ClientDir) ? "未设置客户端目录" : App.Paths.ClientDir;

    private string _selectedTab = "play";
    public string SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!Set(ref _selectedTab, value)) return;
            //By leewheel 20261230 切到「问题提交」页时初始化结果阅读区（首次自动拉一次，受 30 秒限流约束）
            if (value == "bug") BugPage.InitResults();
            //End By leewheel
            OnPropertyChanged(nameof(IsPlay));
            OnPropertyChanged(nameof(IsServer));
            OnPropertyChanged(nameof(IsRealms));
            OnPropertyChanged(nameof(IsMpq));
            OnPropertyChanged(nameof(IsDashboard));
            //By leewheel 20261229 COA小助手
            OnPropertyChanged(nameof(IsAssistant));
            //End By leewheel
            OnPropertyChanged(nameof(IsUpdate));
            OnPropertyChanged(nameof(IsConfig));
            OnPropertyChanged(nameof(IsVerify));
            OnPropertyChanged(nameof(IsSettings));
            OnPropertyChanged(nameof(IsModules));
            OnPropertyChanged(nameof(IsCoaData));
            OnPropertyChanged(nameof(IsBug));
            OnPropertyChanged(nameof(IsTransfer));
            OnPropertyChanged(nameof(IsConsole));
            OnPropertyChanged(nameof(IsWizard));
            //By leewheel 20261226 切页触发全部走轻量/防重入口（诊断首次自动跑、向异步读一次、更新本地读后台化+自动检查 60s 节流）；
            // 首页在线数定时器只在切回首页时启用，离开首页立即停表
            Play.SetPageActive(value == "play");
            if (value == "verify") _ = VerifyPage.EnterAsync();
            if (value == "console") _ = ConsolePage.RefreshAsync(true);
            if (value == "wizard") _ = WizardPage.EnsureLoadedAsync();
            if (value == "update") _ = OpenUpdateTabAsync();
            if (value == "dashboard") _ = DashboardPage.RefreshAsync();
            if (value == "modules") _ = ModulesPage.RefreshAsync();
            if (value == "coadata") CoaDataPage.Reload();
            //By leewheel 20261215 设置是按国度分的：进「配置」「设置」前先把国度列表刷一遍，页面里才有每个国度可选
            // 20261226 模块页自己的 ReloadAsync 已刷国度下拉，这里不再重复；配置/设置加 5 秒节流防连切重刷
            if (value == "config" || value == "settings") _ = RefreshRealmTargetsAsync();
            //End By leewheel
        }
    }

    private async Task OpenUpdateTabAsync()
    {
        try
        {
            await UpdatePage.RefreshLocalAsync();
            UpdatePage.AutoCheckOnOpen();
            //By leewheel 20261227 打开更新页时也自动复查启动器版本（60 秒节流；启动时已查过则不会重复请求）
            await UpdatePage.AutoCheckLauncherAsync(false);
        }
        catch (Exception ex) { App.Log.Warn("更新页本地信息刷新失败：" + ex.Message); }
    }

    private bool _refreshingRealmTargets;
    private DateTime _realmTargetsAt = DateTime.MinValue;

    private async Task RefreshRealmTargetsAsync()
    {
        if (_refreshingRealmTargets) return;
        if (DateTime.UtcNow - _realmTargetsAt < TimeSpan.FromSeconds(5)) return;
        _refreshingRealmTargets = true;
        try
        {
            await RealmsPage.RefreshAsync(true);
            ConfigPage.RefreshRealmTargets();
            SettingsPage.RefreshClockTargets();
            _realmTargetsAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            App.Log.Info("刷新国度清单失败：" + ex.Message);
        }
        finally { _refreshingRealmTargets = false; }
    }

    public bool IsPlay => SelectedTab == "play";
    public bool IsServer => SelectedTab == "server";
    public bool IsRealms => SelectedTab == "realms";
    public bool IsMpq => SelectedTab == "mpq";
    public bool IsDashboard => SelectedTab == "dashboard";
    //By leewheel 20261229 COA小助手
    public bool IsAssistant => SelectedTab == "assistant";
    //End By leewheel
    public bool IsUpdate => SelectedTab == "update";
    public bool IsConfig => SelectedTab == "config";
    public bool IsVerify => SelectedTab == "verify";
    public bool IsSettings => SelectedTab == "settings";
    public bool IsModules => SelectedTab == "modules";
    public bool IsCoaData => SelectedTab == "coadata";
    public bool IsBug => SelectedTab == "bug";
    public bool IsTransfer => SelectedTab == "transfer";
    public bool IsConsole => SelectedTab == "console";
    public bool IsWizard => SelectedTab == "wizard";

    private string _statusText = "正在检查服务状态…";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    private string _statusState = "stopped";
    public string StatusState { get => _statusState; private set => Set(ref _statusState, value); }

    private string _statusDetail = "";
    public string StatusDetail { get => _statusDetail; private set => Set(ref _statusDetail, value); }

    private string _toastText = "";
    public string ToastText { get => _toastText; private set => Set(ref _toastText, value); }

    private string _toastLevel = "info";
    public string ToastLevel { get => _toastLevel; private set => Set(ref _toastLevel, value); }

    private bool _toastVisible;
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }

    public void ShowToast(string message, string level)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ToastText = message;
        ToastLevel = level;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
        if (level is "err" or "error") App.Log.Error(message);
    }

    private void RebuildServices()
    {
        Services.Clear();
        foreach (var service in App.Config.Services)
            Services.Add(new ServiceItemViewModel(App, Ui, ServerPage, service, w => RefreshAsync(w)));
        SyncRealmCards();
    }

    //By leewheel 20261229 同步国度世界服卡片：按 _realmsPage.Items 中 State=="running" 的国度增删 RealmCards。
    // 只镜像运行中国度，停止后卡片自动消失；卡片启停回调 RefreshAsync(false) 会触发下一轮同步。
    private void SyncRealmCards()
    {
        if (_realmsPage == null) return;
        var running = _realmsPage.Items.Where(r => r.State == "running").ToList();
        // 移除已停止的
        foreach (var stale in RealmCards.Where(c => running.All(r => r.Key != c.Key)).ToList())
            RealmCards.Remove(stale);
        // 新增刚运行的
        foreach (var realm in running)
        {
            if (RealmCards.Any(c => c.Key == realm.Key)) continue;
            RealmCards.Add(new RealmWorldCard(App, Ui, ServerPage, realm, w => RefreshAsync(w)));
        }
    }

    // ---------------------------------------------------------------- 生命周期
    public async Task InitializeAsync()
    {
        //By leewheel 20261214 启动留一行日志：排查“玩家点了没反应”时先看这行确认目录和组件状态
        App.Log.Info($"启动器 {App.AppVersion} 启动；服务端 {App.Paths.ServerDir}；客户端 {ClientDirText}；MPQ {(App.Mpq != null ? "StormLib 可用" : "不可用：" + App.MpqError)}");
        try
        {
            await RefreshAsync(true);
        }
        catch (Exception ex)
        {
            App.Log.Warn("首次刷新状态失败：" + ex.Message);
        }
        _poll.Start();
        _ = CheckForcePolicyAsync();   //By leewheel 20261224 启动时按原版 force-update.js 检查强制更新遮罩

        if (App.Settings.StartServerOnOpen)
        {
            try
            {
                //By leewheel 20261226 自动开服同样放线程池执行，Progress 在 UI 线程构造仍可正常回抛 Toast
                var startProgress = new Progress<string>(m => ShowToast(m, "info"));
                await Task.Run(() => App.Server.StartAllAsync(startProgress, includeMainWorld: true));
                await RefreshAsync(true);
            }
            catch (Exception ex)
            {
                ShowToast("自动启动服务器失败：" + ex.Message, "err");
            }
        }
    }

    /// <summary>窗口最小化或缩到托盘时暂停 3 秒状态轮询，避免后台空转读进程/端口/日志。</summary>
    public void SetBackgroundPollingActive(bool active)
    {
        if (active)
        {
            if (!_poll.IsEnabled) _poll.Start();
        }
        else if (_poll.IsEnabled) _poll.Stop();
    }

    private readonly object _pollLock = new();
    private DateTime _pollStartedAtUtc = DateTime.MinValue;

    private async Task PollAsync()
    {
        //By leewheel 20261228 轮询看门狗：原 bool _polling 一旦 RefreshAsync 内部某一步（如国度/数据库查询）卡住不返回就永久为 true，
        // 界面状态永远定格在那一刻（实弹：登录服已停止却永久显示「停止中」）。改为时间戳占用，超 25 秒未完成自动放行下一轮并记日志。
        bool isWatchdogTakeover = false;
        lock (_pollLock)
        {
            var elapsed = (DateTime.UtcNow - _pollStartedAtUtc).TotalSeconds;
            if (elapsed < 25) return;
            if (_pollStartedAtUtc != DateTime.MinValue && elapsed >= 25) isWatchdogTakeover = true;
            _pollStartedAtUtc = DateTime.UtcNow;
        }
        if (isWatchdogTakeover) App.Log.Warn("状态轮询超过 25 秒未完成，看门狗已放行新一轮状态刷新（上一轮任务放弃等待）。");
        try
        {
            await RefreshAsync(_tick++ % 2 == 0);
        }
        catch (Exception ex)
        {
            //By leewheel 20261225 轮询失败不弹窗打扰玩家，但 30 秒节流写一次日志（原空 catch 曾把状态栏不更新原因完全吞掉）
            if ((DateTime.UtcNow - _lastPollErrorLogAt).TotalSeconds > 30)
            {
                _lastPollErrorLogAt = DateTime.UtcNow;
                App.Log.Warn("服务状态轮询异常（下次自动重试）：" + ex.Message);
            }
            //End By leewheel
        }
        finally
        {
            lock (_pollLock) _pollStartedAtUtc = DateTime.MinValue;
        }
    }

    public async Task RefreshAsync(bool withRealms)
    {
        var statuses = await App.Server.StatusAsync();
        foreach (var status in statuses)
        {
            var item = Services.FirstOrDefault(s => s.Id == status.Id);
            item?.Update(status);
        }
        //By leewheel 20261226 服务卡片实时日志只在「服务端」页可见时读盘解码（原来不管在哪个 TAB 每 3 秒都读三张卡日志）
        if (SelectedTab == "server")
        {
            foreach (var item in Services) item.RefreshLogTail();
            //By leewheel 20261229 国度世界服卡片日志同样只在服务端页可见时刷新
            foreach (var card in RealmCards) card.RefreshLogTail();
        }
        UpdateSummary();

        if (withRealms)
        {
            await RealmsPage.RefreshAsync(true);
            //By leewheel 20261229 国度列表刷新后同步国度世界服卡片（增删运行中的卡片）
            SyncRealmCards();
        }
        Play.UpdateSummary();
        //By leewheel 20261214 控制台页在前台时跟着轮询刷新（20261226 改后台异步读盘，体积没变内部直接跳过）
        if (SelectedTab == "console") await ConsolePage.RefreshAsync();
    }

    private void UpdateSummary()
    {
        var rows = Services.ToList();
        var running = rows.Count(s => s.State == "running");
        var foreign = rows.Count(s => s.State == "foreign");
        var busy = rows.Count(s => s.State is "starting" or "stopping" or "updating");

        if (foreign > 0)
        {
            StatusState = "foreign";
            StatusText = "端口被占用";
            StatusDetail = string.Join("、", rows.Where(s => s.State == "foreign").Select(s => $"{s.Name}({s.Port})"));
        }
        else if (busy > 0)
        {
            StatusState = "starting";
            StatusText = rows.First(s => s.State is "starting" or "stopping" or "updating").StateHint;
            StatusDetail = string.Join("、", rows.Where(s => s.State is "starting" or "stopping" or "updating").Select(s => s.Name));
        }
        //By leewheel 20261226 底部状态栏同样认可「主服跳过、跟随国度世界服在跑」的状态：
        // 主服跳过时下方的 world 行永远 stopped，running 永远小于 rows.Count，旧逻辑会一直显示黄色「部分服务在运行」。
        else
        {
            var mysqlOk = rows.FirstOrDefault(s => s.Id == "mysql")?.State == "running";
            var authOk = rows.FirstOrDefault(s => s.Id == "auth")?.State == "running";
            //By leewheel 20261229 Services 集合只含主服三卡（mysql/auth/world），不含国度卡片，直接统计即可
            var mainWorldOk = rows.FirstOrDefault(s => s.Id == "world")?.State == "running";
            var runningRealmNames = _realmsPage == null
                ? new System.Collections.Generic.List<string>()
                : _realmsPage.Items.Where(r => r.State == "running").Select(r => r.Name).ToList();
            var anyWorldOk = mainWorldOk || runningRealmNames.Count > 0;

            if (mysqlOk && authOk && anyWorldOk)
            {
                StatusState = "running";
                StatusText = "服务器运行中";
                var parts = rows.Where(s => s.State == "running").Select(s => s.Name).ToList();
                parts.AddRange(runningRealmNames);
                StatusDetail = string.Join("、", parts);
            }
            else if (running == 0 && runningRealmNames.Count == 0)
            {
                StatusState = "stopped";
                StatusText = "服务器已停止";
                StatusDetail = "游戏、数据库都没有在运行";
            }
            else
            {
                StatusState = "starting";
                StatusText = "部分服务在运行";
                StatusDetail = string.Join("、", rows.Where(s => s.IsRunning).Select(s => s.Name).Concat(runningRealmNames));
            }
        }
        //End By leewheel
    }

    /// <summary>关闭启动器：把它管着的服务按规则停掉（世界服先存档）。</summary>
    public async Task ShutdownAsync()
    {
        //By leewheel 20261225 对齐原版 stopEverything → stopAllServices：退出启动器前先停掉所有国度世界服，
        // 否则国度世界服会在 MySQL 被停掉后孤零零挂在后台（原来漏了这一步）
        try { await App.Realms.StopAllRunningAsync(); }
        catch (Exception ex) { App.Log.Warn("退出时停止国度世界服失败：" + ex.Message); }
        //End By leewheel
        var running = Services.Where(s => s.State is "running" or "starting").ToList();
        if (running.Count == 0) return;
        foreach (var service in running.OrderByDescending(s => s.Id == "mysql"))
        {
            try
            {
                await App.Server.StopAsync(service.Id);
            }
            catch (Exception ex)
            {
                App.Log.Warn($"退出时停止 {service.Name} 失败：{ex.Message}");
            }
        }
    }

    private void ShowToken()
    {
        try
        {
            var window = new Views.TokenWindow { Owner = System.Windows.Application.Current.MainWindow };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            App.Log.Error("打赏弹窗打不开：" + ex);
            Ui.Error("打赏弹窗打不开", ex.Message);
        }
    }

    private void ShowAbout()
    {
        var text =
            $"{App.Config.AppName}\n\n" +
            $"启动器版本：{App.AppVersion}\n" +
            $"核心版本：{App.Repack.CoreVersion}\n" +
            $"服务端目录：{App.Paths.ServerDir}\n" +
            $"客户端目录：{ClientDirText}\n" +
            $"MPQ 组件：{(App.Mpq != null ? "StormLib（内置）" : "不可用：" + App.MpqError)}\n\n" +
            "本程序为《征服艾泽拉斯》整合包专用启动器，单文件绿色版，不留系统残留。";
        Ui.Info("关于", text);
    }
}