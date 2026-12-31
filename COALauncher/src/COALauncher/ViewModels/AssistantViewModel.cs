using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;
using COALauncher.Services.Assistant;
using COALauncher.Views;

namespace COALauncher.ViewModels;

/// <summary>
/// COA小助手页（C# 内嵌版，取代「拉起独立 exe」方案）。
/// 引擎逻辑复刻自 COA小助手_v1.0.0 源码工程 engine/coa_engine.py（作者：吃吃 QQ：445919061）。
/// 职业/循环来自包内 keyset（exe 旁 assistant\），与游戏进程无关，构造即载入；
/// 只有「连接」这一步才需要游戏在跑（读 CoAGameParams 共享内存）。
/// </summary>
//By leewheel 20261229
public sealed class AssistantViewModel : PageViewModel
{
    public AssistantViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        ConnectCommand = new AsyncCommand(ConnectAsync);
        DisconnectCommand = new RelayCommand(Disconnect);
        StartCommand = new AsyncCommand(StartAsync, () => CanStart);
        StopCommand = new RelayCommand(Stop);
        RefreshDataCommand = new RelayCommand(LoadAllData);
        //By leewheel 20261231 从共享服务器拉取当前职业共享循环
        RefreshSharedCommand = new AsyncCommand(() => RefreshSharedFromServerAsync(false), () => true);
        OpenDataFolderCommand = new RelayCommand(() => Ui.OpenFolder(DataDir));
        //By leewheel 20261229 原版按钮排命令
        AddCycleCommand = new RelayCommand(AddCycle, () => CanAddCycle);
        CopyCycleCommand = new RelayCommand(CopyCycle, () => CanCopyEditCycle);
        EditCycleCommand = new RelayCommand(EditCycle, () => CanCopyEditCycle);
        DeleteCycleCommand = new RelayCommand(DeleteCycle, () => CanDeleteCycle);
        EnableCycleCommand = new RelayCommand(EnableCycle, () => CanEnableCycle);
        ImportCycleCommand = new RelayCommand(ImportCycle, () => CanAddCycle);
        ExportCycleCommand = new RelayCommand(ExportCycle, () => CanExportCycle);
        AutoMatchKeysCommand = new RelayCommand(AutoMatchKeys, () => CanAutoMatchKeys);
        MacrosCommand = new RelayCommand(ShowMacros, () => CanShowMacros);
        SharePublishCommand = new RelayCommand(SharePublish, () => CanSharePublish);
        AddSharedCycleCommand = new RelayCommand(AddSharedCycle, () => CanAddSharedCycle);
        SetKeysCommand = new RelayCommand(SetKeys, () => CanSetKeys);
        RemoveCacheCommand = new RelayCommand(RemoveCache, () => CanRemoveCache);
        //By leewheel 20261230 选项设置页
        SelectTabPageCommand = new RelayCommand(o => TabPage = o as string ?? "cycles");
        BrowseClientDirCommand = new RelayCommand(BrowseClientDir);
        DeployPluginCommand = new RelayCommand(DeployPlugin);
        RefreshSettingsStatusCommand = new RelayCommand(RefreshSettingsStatus);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        TestShareServerCommand = new RelayCommand(TestShareServer);
        //By leewheel 20261230 参数监控页
        ProbeCommand = new RelayCommand(Probe);
        QueryParamCommand = new RelayCommand(QueryParam);
        AllParamsCommand = new RelayCommand(ShowAllParams);
        ClearLogCommand = new RelayCommand(() => LogLines.Clear());
        //By leewheel 20261229 列表不依赖游戏：进页就有 21 职业 / 70 循环可选
        LoadAllData();
        //By leewheel 20261231 配置迁移（官方 COA小助手 gui_config.json + 我的循环，一次性）+ 客户端目录自动带出
        try
        {
            var migrated = AssistantMigrate.MigrateOfficial(_cfg, DataDir);
            if (migrated != null)
            {
                Log(migrated);
                App.SettingsStore.Save(_cfg);
                LoadAllData();
            }
            if (string.IsNullOrWhiteSpace(_cfg.AssistantClientDir))
            {
                var auto = AssistantMigrate.DetectClientDir();
                if (!string.IsNullOrEmpty(auto))
                {
                    ClientDir = auto;
                    Log("已自动带出客户端目录：" + auto);
                    App.SettingsStore.Save(_cfg);
                }
            }
        }
        catch (Exception ex) { Log("小助手配置迁移失败：" + ex.Message); }
        //By leewheel 20261231 启动器启动即自动部署插件（缺失/版本旧才部署，不再要求手动点）
        try { AutoDeployPluginIfNeeded(); } catch (Exception ex) { Log("插件自动部署失败：" + ex.Message); }
    }

    /// <summary>老大要求：界面上必须写清楚作者与 QQ。</summary>
    public string AuthorText => AssistantService.AuthorText;
    public string VersionText => "C# 内嵌版 v" + AssistantService.Version;

    // ---- 数据目录（exe 内嵌资源，首次运行释放到包内 assistant\）----
    public string DataDir => AssistantData.EnsureDir(App.Log) ?? Path.Combine(App.Paths.AppDir, "assistant");
    // 图标路径基准：构造时解析一次（AssistantData 已释放 class_icons\*.png），条目经宿主 VM 读取
    private string _dataDir;

    // ---- 职业 / 循环（keyset 数据，无需游戏）----
    public ObservableCollection<ClassItem> Classes { get; } = new();
    private ClassItem _selectedClass;
    public ClassItem SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (!Set(ref _selectedClass, value)) return;
            //By leewheel 20261230 记住上次所选职业（下次进页自动选回）
            if (value != null && _cfg.AssistantActiveClass != value.Token)
            {
                _cfg.AssistantActiveClass = value.Token;
                try { App.SettingsStore.Save(_cfg); } catch { }
            }
            RefreshCycles();
            // 换职业后自动选第一条循环，省一次点击
            SelectedCycle = Cycles.FirstOrDefault();
            OnPropertyChanged(nameof(CanStart));
        }
    }

    public ObservableCollection<CycleItem> Cycles { get; } = new();
    private CycleItem _selectedCycle;
    public CycleItem SelectedCycle
    {
        get => _selectedCycle;
        set { if (Set(ref _selectedCycle, value)) OnPropertyChanged(nameof(CanStart)); }
    }

    // ---- 原版双表格：我的循环（data/my_cycles/<中文职业>）+ 共享循环（keyset cycles / rotations_coa）----
    public ObservableCollection<MyCycleItem> MyCycles { get; } = new();
    private MyCycleItem _selectedMyCycle;
    public MyCycleItem SelectedMyCycle
    {
        get => _selectedMyCycle;
        set
        {
            if (Set(ref _selectedMyCycle, value))
            {
                //By leewheel 20261231 两张表互斥选中（对齐原版单选语义）：此前点共享列表后
                //  EffectiveCycle 仍取「我的循环」，导致启动/编辑/键位全部操作错表。
                if (value != null && _selectedSharedCycle != null)
                {
                    _selectedSharedCycle = null;
                    OnPropertyChanged(nameof(SelectedSharedCycle));
                }
                RefreshCycleButtons();
                OnPropertyChanged(nameof(CanStart));
            }
        }
    }

    public ObservableCollection<SharedCycleItem> SharedCycles { get; } = new();
    private SharedCycleItem _selectedSharedCycle;
    public SharedCycleItem SelectedSharedCycle
    {
        get => _selectedSharedCycle;
        set
        {
            if (Set(ref _selectedSharedCycle, value))
            {
                if (value != null && _selectedMyCycle != null)
                {
                    _selectedMyCycle = null;
                    OnPropertyChanged(nameof(SelectedMyCycle));
                }
                RefreshCycleButtons();
                OnPropertyChanged(nameof(CanStart));
            }
        }
    }

    /// <summary>当前选中的循环（我的循环优先；没有我的循环时取共享循环），供「启用/启动/导出」等统一入口使用。</summary>
    public CycleItem EffectiveCycle => SelectedMyCycle?.AsCycleItem() ?? SelectedSharedCycle?.AsCycleItem();
    public bool HasCycleSelection => SelectedMyCycle != null || SelectedSharedCycle != null;

    /// <summary>数据自检：缺 keyset 时在页面上直说，别让界面莫名其妙空着。</summary>
    public string DataStateText => _keyset == null
        ? "数据未就位：缺 " + Path.Combine(DataDir, "keyset_coa.json")
        : $"内置 {_keyset.Classes.Count} 职业 / {_keyset.Cycles.Count} 循环";

    // ---- 游戏进程连接 ----
    public ObservableCollection<GameProcItem> Processes { get; } = new();
    private GameProcItem _selectedProc;
    public GameProcItem SelectedProc
    {
        get => _selectedProc;
        set { if (Set(ref _selectedProc, value)) OnPropertyChanged(nameof(CanConnect)); }
    }

    public bool CanConnect => SelectedProc != null && _gp == null;
    public bool Connected => _gp != null;
    public bool CanDisconnect => _gp != null;

    private AssistantEngine.GameParams _gp;
    private Keyset _keyset;
    private AssistantRunner _runner;

    public string StatusText => _gp == null ? "未连接游戏" : $"已连接  pid={_gp.Pid}  base=0x{_gp.Base.ToInt64():X}  stride={_gp.Stride}";
    public bool Running => _runner?.Running == true;
    //By leewheel 20261229 双表格后启动入口走 EffectiveCycle（我的循环优先，否则共享循环）
    public bool CanStart => Connected && EffectiveCycle != null && !Running;

    private string _stateText = "未连接游戏";
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    private string _stateDot = "stopped";
    public string StateDot { get => _stateDot; private set => Set(ref _stateDot, value); }

    // ---- 命令 ----
    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshDataCommand { get; }
    public ICommand RefreshSharedCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    //By leewheel 20261229 原版按钮排（新增/复制/编辑/删除/启用/导入/导出/刷新循环）
    public ICommand AddCycleCommand { get; }
    public ICommand CopyCycleCommand { get; }
    public ICommand EditCycleCommand { get; }
    public ICommand DeleteCycleCommand { get; }
    public ICommand EnableCycleCommand { get; }
    public ICommand ImportCycleCommand { get; }
    public ICommand ExportCycleCommand { get; }
    //By leewheel 20261230 原版 hdr/she 区按钮：自动匹配键位/宏管理/发布共享/添加循环/设置键位/移除缓存
    public ICommand AutoMatchKeysCommand { get; }
    public ICommand MacrosCommand { get; }
    public ICommand SharePublishCommand { get; }
    public ICommand AddSharedCycleCommand { get; }
    public ICommand SetKeysCommand { get; }
    public ICommand RemoveCacheCommand { get; }
    //By leewheel 20261230 小助手内部页签（对齐原版 topbar navBtns：cycles/settings/monitor/help）
    public ICommand SelectTabPageCommand { get; }
    public ICommand BrowseClientDirCommand { get; }
    public ICommand DeployPluginCommand { get; }
    public ICommand RefreshSettingsStatusCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand TestShareServerCommand { get; }
    public ICommand ProbeCommand { get; }
    public ICommand QueryParamCommand { get; }
    public ICommand AllParamsCommand { get; }
    public ICommand ClearLogCommand { get; }

    // ================================================================
    //By leewheel 20261230 小助手内部页签（老大：设置/监控/帮助各自独立 TAB，不塞循环管理一页）
    // ================================================================
    private string _tabPage = "cycles";
    /// <summary>当前小助手子页：cycles / settings / monitor / help。</summary>
    public string TabPage
    {
        get => _tabPage;
        set
        {
            if (!Set(ref _tabPage, value)) return;
            OnPropertyChanged(nameof(IsCyclesPage));
            OnPropertyChanged(nameof(IsSettingsPage));
            OnPropertyChanged(nameof(IsMonitorPage));
            OnPropertyChanged(nameof(IsHelpPage));
            OnPropertyChanged(nameof(IsCyclesActive));
            OnPropertyChanged(nameof(IsSettingsActive));
            OnPropertyChanged(nameof(IsMonitorActive));
            OnPropertyChanged(nameof(IsHelpActive));
            if (value == "settings") RefreshSettingsStatus();
            if (value == "monitor") StartMonitor();
            else StopMonitor();
        }
    }
    public bool IsCyclesPage => _tabPage == "cycles";
    public bool IsSettingsPage => _tabPage == "settings";
    public bool IsMonitorPage => _tabPage == "monitor";
    public bool IsHelpPage => _tabPage == "help";
    //页签高亮（页内页签靠 IsEnabled=False 走 TabBtn 的选中态，需要每个页签各自的布尔）
    public bool IsCyclesActive => _tabPage == "cycles";
    public bool IsSettingsActive => _tabPage == "settings";
    public bool IsMonitorActive => _tabPage == "monitor";
    public bool IsHelpActive => _tabPage == "help";

    // ---- 选项设置：字段直接绑 LauncherSettings（Save 时才落盘）----
    private LauncherSettings _cfg => App.Settings;
    public string ClientDir { get => _cfg.AssistantClientDir; set { _cfg.AssistantClientDir = value; OnPropertyChanged(); OnPropertyChanged(nameof(ClientStatus)); } }
    public string ShareUrl { get => _cfg.AssistantShareUrl; set { _cfg.AssistantShareUrl = value; OnPropertyChanged(); } }
    public string ShareToken { get => _cfg.AssistantShareToken; set { _cfg.AssistantShareToken = value; OnPropertyChanged(); } }
    public int IntervalMs { get => _cfg.AssistantIntervalMs; set { _cfg.AssistantIntervalMs = value; OnPropertyChanged(); } }
    public int HoldMs { get => _cfg.AssistantHoldMs; set { _cfg.AssistantHoldMs = value; OnPropertyChanged(); } }
    public string ToggleKey { get => _cfg.AssistantToggleKey; set { _cfg.AssistantToggleKey = value; OnPropertyChanged(); OnPropertyChanged(nameof(BottomLeftText)); } }
    public string SingleKey { get => _cfg.AssistantSingleKey; set { _cfg.AssistantSingleKey = value; OnPropertyChanged(); OnPropertyChanged(nameof(BottomLeftText)); } }
    public string StopKey { get => _cfg.AssistantStopKey; set { _cfg.AssistantStopKey = value; OnPropertyChanged(); OnPropertyChanged(nameof(BottomLeftText)); } }
    public string StartKey { get => _cfg.AssistantStartKey; set { _cfg.AssistantStartKey = value; OnPropertyChanged(); } }
    public string PauseKey { get => _cfg.AssistantPauseKey; set { _cfg.AssistantPauseKey = value; OnPropertyChanged(); OnPropertyChanged(nameof(BottomLeftText)); } }
    public int PauseTime { get => _cfg.AssistantPauseTime; set { _cfg.AssistantPauseTime = value; OnPropertyChanged(); } }
    public int PressMode { get => _cfg.AssistantPressMode; set { _cfg.AssistantPressMode = value; OnPropertyChanged(); } }
    public bool StopOutOfCombat { get => _cfg.AssistantStopOutOfCombat; set { _cfg.AssistantStopOutOfCombat = value; OnPropertyChanged(); } }
    public bool BackgroundMode { get => _cfg.AssistantBackgroundMode; set { _cfg.AssistantBackgroundMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(BottomRightText)); } }

    /// <summary>连发模式下拉项（对齐原版 cb_press_mode 三项）。</summary>
    public string[] PressModes { get; } =
    {
        "按住连发键自动连续施法",
        "按连发键开始 / 停止自动连续施法",
        "按连发键开始，中止键停止（推荐）",
    };

    private string _clientStatus = "-", _deployStatus = "-", _bindPath = "-", _bindCounts = "-", _diagStatus = "-", _shareStatus = "未配置服务器时只显示本机内置脚本";
    public string ClientStatus { get => _clientStatus; private set => Set(ref _clientStatus, value); }
    public string DeployStatus { get => _deployStatus; private set => Set(ref _deployStatus, value); }
    public string BindPath { get => _bindPath; private set => Set(ref _bindPath, value); }
    public string BindCounts { get => _bindCounts; private set => Set(ref _bindCounts, value); }
    public string DiagStatus { get => _diagStatus; private set => Set(ref _diagStatus, value); }
    public string ShareStatus { get => _shareStatus; private set => Set(ref _shareStatus, value); }

    // ---- 参数监控：20 项固定监视参数（对齐原版 MONITOR_PARAMS）----
    public sealed class ParamCell
    {
        public string Id { get; init; }
        public string Name { get; init; }
        public string Value { get; set; } = "—";
    }

    public ObservableCollection<ParamCell> MonitorParams { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    private string _queryId = "0326";
    public string QueryId { get => _queryId; set => Set(ref _queryId, value); }
    private string _queryResult = "";
    public string QueryResult { get => _queryResult; private set => Set(ref _queryResult, value); }
    private string _actionLabel = "当前动作：—";
    public string ActionLabel { get => _actionLabel; private set => Set(ref _actionLabel, value); }
    private string _connLabel = "未连接";
    public string ConnLabel { get => _connLabel; private set => Set(ref _connLabel, value); }
    //By leewheel 20261230 热键触发时的界面提示（参数监控页状态条显示）
    public string ToggleFromHotkey => "";
    public string SingleFromHotkey => "";
    public string StopFromHotkey => "";
    public string BurstFromHotkey => "";
    public string InsertPauseFromHotkey => "";
    public string CurCycleLabel => _gp == null
        ? "未连接"
        : "当前循环：" + (string.IsNullOrEmpty(ActiveCycleName) ? "未启用" : ActiveCycleName);

    private static readonly (string Id, string Name)[] MonitorParamIds =
    {
        ("0326","自身血量%"), ("0346","主能量%"), ("0463","主能量值"), ("4726","法力%"), ("4746","能量%"),
        ("4766","符文能量%"), ("0611","姿态/形态"), ("0621","战斗中"), ("0661","移动中"), ("2011","目标存在"),
        ("2021","目标是友方"), ("2031","正在攻击目标"), ("2426","目标血量%"), ("2861","目标距离"), ("3211","近战范围"),
        ("2551","近战敌人数"), ("4846","目标施法剩余"), ("1033","最近施放法术ID"), ("1056","最近法术已过秒"), ("4011","焦点存在"),
    };

    private System.Threading.Timer _monitorTimer;
    private int _monitorBusy;   // 0/1：采样重入保护（Refresh 是跨进程读，别叠线程）

    private void StartMonitor()
    {
        if (MonitorParams.Count == 0)
            foreach (var (id, name) in MonitorParamIds)
                MonitorParams.Add(new ParamCell { Id = id, Name = name });
        _monitorTimer ??= new System.Threading.Timer(_ => SampleOnce(), null, 300, 300);
    }

    private void StopMonitor()
    {
        _monitorTimer?.Dispose();
        _monitorTimer = null;
    }

    private void SampleOnce()
    {
        var gp = _gp;
        if (gp == null)
        {
            foreach (var c in MonitorParams) if (c.Value != "—") c.Value = "—";
            ConnLabel = "未连接";
            ActionLabel = "当前动作：—";
            return;
        }
        if (System.Threading.Interlocked.Exchange(ref _monitorBusy, 1) == 1) return;
        try
        {
            gp.Refresh();
            var vals = MonitorParamIds.Select(id => FormatParam(gp, id.Id)).ToList();
            ConnLabel = "已连接  pid=" + gp.Pid + "  base=0x" + gp.Base.ToInt64().ToString("X");
            for (int i = 0; i < MonitorParams.Count; i++) MonitorParams[i].Value = vals[i];
            OnPropertyChanged(nameof(CurCycleLabel));
        }
        catch (Exception ex)
        {
            ConnLabel = "读取失败：" + ex.Message;
        }
        finally { System.Threading.Interlocked.Exchange(ref _monitorBusy, 0); }
    }

    /// <summary>参数值显示：布尔类给「是/否」，其余保留两位小数（与原版 paramLabel 一致）。</summary>
    private static string FormatParam(AssistantEngine.GameParams gp, string id)
    {
        if (!int.TryParse(id, out var p)) return "—";
        try
        {
            double v = gp.Param(p);
            bool flag = p == 0x0621 || p == 0x0661 || p == 0x2011 || p == 0x2021 || p == 0x2031 || p == 0x3211 || p == 0x4011;
            return flag ? (v > 0.5 ? "是" : "否") : v.ToString("0.##");
        }
        catch { return "—"; }
    }

    private void Probe()
    {
        if (_gp == null) { Ui.Toast("先在循环管理页连接游戏进程", "warn"); return; }
        SampleOnce();
        Ui.Toast("探针已刷新：" + ConnLabel);
    }

    private void ShowAllParams()
    {
        //By leewheel 20261230 全部参数表窗口（未连接时只查表不读值）
        Func<string, string> reader = null;
        if (_gp != null)
        {
            var gp = _gp;
            reader = id =>
            {
                if (gp == null) return "—";
                try { gp.Refresh(); return FormatParam(gp, id); }
                catch { return "—"; }
            };
        }
        var win = new Views.AllParamsWindow(System.Windows.Application.Current?.MainWindow, reader);
        win.ShowDialog();
    }

    private void QueryParam()
    {
        var gp = _gp;
        if (gp == null) { QueryResult = "未连接游戏"; return; }
        if (!int.TryParse((QueryId ?? "").Trim(), out var p)) { QueryResult = "ID 必须是 4 位数字（如 0326）"; return; }
        try { QueryResult = $"参数 {QueryId} = {gp.Param(p):0.####}"; }
        catch (Exception ex) { QueryResult = "查询失败：" + ex.Message; }
    }

    /// <summary>运行日志（对齐原版 log_view，上限 800 行）。</summary>
    private void Log(string msg)
    {
        LogLines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
        while (LogLines.Count > 800) LogLines.RemoveAt(0);
    }

    private void BrowseClientDir()
    {
        var p = Ui.PickFolder("选择 3.3.5 客户端目录", ClientDir);
        if (!string.IsNullOrEmpty(p)) ClientDir = p;
    }

    private void DeployPlugin()
    {
        //By leewheel 20261230 部署插件（对齐原版 do_deploy）：
        //  包内 Interface\AddOns\CoAAssistant → 客户端\Interface\AddOns\CoAAssistant
        //  目录名固定 CoAAssistant：插件 SavedVariables、bindings-cache 匹配、/coa 命令都按这个名字找，
        //  不能写成 CoA（上一版两处都写成 CoA 且包里根本没有 Interface 目录，导致必弹「缺插件资源」）。
        if (string.IsNullOrWhiteSpace(ClientDir) || !Directory.Exists(ClientDir)) { Ui.Toast("先选一个存在的客户端目录", "warn"); return; }
        if (DeployPluginCore(out var err))
        {
            DeployStatus = "已部署  " + Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant");
            Log("插件已部署：" + Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant"));
            Ui.Toast("插件已部署（进游戏或 /reload 后生效）", "ok");
            RefreshSettingsStatus();
        }
        else Ui.Error("部署失败", err);
    }

    /// <summary>部署插件核心（DeployPlugin 与自动部署共用）。失败返回 false 并带原因。</summary>
    private bool DeployPluginCore(out string error)
    {
        error = "";
        var addons = Path.Combine(ClientDir, "Interface", "AddOns");
        if (!Directory.Exists(addons))
        {
            error = "客户端目录下没有 Interface\\AddOns：\n" + addons + "\n请确认选的是 3.3.5 客户端根目录。";
            return false;
        }
        var src = Path.Combine(DataDir, "Interface", "AddOns", "CoAAssistant");
        if (!Directory.Exists(src))
        {
            error = "未找到 " + src + "\n（启动器内置的小助手数据缺 Interface\\AddOns\\CoAAssistant，请重新安装启动器）";
            return false;
        }
        try
        {
            var dst = Path.Combine(addons, "CoAAssistant");
            // 先删旧目录再拷，避免上一版残留的旧 lua 混在里面（原版 do_deploy 同样先 rmtree）
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            CopyDir(src, dst);
            return true;
        }
        catch (Exception ex) { error = ex.Message + "\n如果游戏正在运行，请先完全退出游戏再部署。"; return false; }
    }

    /// <summary>读插件 toc 的 ## Version（缺文件返回 ""）。</summary>
    private static string PluginVersion(string tocPath)
    {
        try
        {
            if (!File.Exists(tocPath)) return "";
            foreach (var ln in File.ReadAllLines(tocPath))
                if (ln.StartsWith("## Version:", StringComparison.OrdinalIgnoreCase))
                    return ln.Substring("## Version:".Length).Trim();
        }
        catch { }
        return "";
    }

    /// <summary>By leewheel 20261231 插件版本校验：客户端部署版本 ≠ 内置版本（或缺文件）返回 true。</summary>
    private bool PluginOutOfDate()
    {
        var src = Path.Combine(DataDir, "Interface", "AddOns", "CoAAssistant", "CoAAssistant.toc");
        var dst = Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant", "CoAAssistant.toc");
        if (!File.Exists(dst)) return true;
        var v1 = PluginVersion(src);
        var v2 = PluginVersion(dst);
        return v1.Length > 0 && v1 != v2;
    }

    /// <summary>By leewheel 20261231 自动部署：客户端目录就绪且插件缺失/版本旧时，随启动器自动部署（对齐作者诉求 7）。</summary>
    private void AutoDeployPluginIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(ClientDir) || !Directory.Exists(ClientDir)) return;
        if (!Directory.Exists(Path.Combine(ClientDir, "Interface", "AddOns"))) return;
        if (!Directory.Exists(Path.Combine(DataDir, "Interface", "AddOns", "CoAAssistant"))) return;
        if (!PluginOutOfDate()) return;
        if (DeployPluginCore(out var err))
        {
            Log("插件版本更新，已自动部署到客户端（进游戏或 /reload 后生效）："
                + Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant"));
            Ui.Toast("小助手插件已自动更新到客户端（/reload 生效）", "ok");
        }
        else Log("插件自动部署失败：" + err);
    }

    private static void CopyDir(string src, string dst)
    {
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = f.Substring(src.Length).TrimStart('\\', '/');
            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(f, target, true);
        }
    }

    private void RefreshSettingsStatus()
    {
        ClientStatus = string.IsNullOrWhiteSpace(ClientDir)
            ? "未设置"
            : (Directory.Exists(ClientDir) ? "就绪  " + ClientDir : "目录不存在  " + ClientDir);
        var addon = string.IsNullOrWhiteSpace(ClientDir) ? "" : Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant");
        DeployStatus = Directory.Exists(addon)
            ? (PluginOutOfDate() ? "已部署但版本旧（会自动更新）  " + addon : "已部署（版本一致）  " + addon)
            : "未部署";
        var wtf = string.IsNullOrWhiteSpace(ClientDir) ? "" : Path.Combine(ClientDir, "WTF", "Account");
        BindPath = Directory.Exists(wtf) ? wtf : "未找到 WTF\\Account";
        BindCounts = "运行时由插件分配（进游戏后 /coa 查看）";
        DiagStatus = Directory.Exists(addon) ? "输入 /coa 查看插件诊断" : "未部署插件，暂无诊断";
        ShareStatus = string.IsNullOrWhiteSpace(ShareUrl) ? "未配置服务器时只显示本机内置脚本" : "已配置：" + ShareUrl;
    }

    private void SaveSettings()
    {
        try
        {
            App.SettingsStore.Save(_cfg);
            ApplyHotkeys();      // 热键改了立刻生效，不用重连
            RefreshSettingsStatus();
            Log("设置已保存");
            Ui.Toast("设置已保存（运行中改间隔需重启循环）", "ok");
        }
        catch (Exception ex) { Ui.Error("保存失败", ex.Message); }
    }

    private void TestShareServer()
    {
        if (string.IsNullOrWhiteSpace(ShareUrl)) { ShareStatus = "未填写服务器地址"; Ui.Toast("先填写服务器地址", "warn"); return; }
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            if (!string.IsNullOrWhiteSpace(ShareToken))
                http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + ShareToken.Trim());
            //By leewheel 20261230 对齐原版 do_test_share_server：探 /api/v1/health（原来错用 /api/cycles）
            var resp = http.GetAsync(ShareUrl.TrimEnd('/') + "/api/v1/health").GetAwaiter().GetResult();
            var ok = resp.IsSuccessStatusCode;
            ShareStatus = (ok ? "连接成功  HTTP " : "服务器返回  HTTP ") + (int)resp.StatusCode;
            Ui.Toast("共享服务器" + (ok ? "连接成功" : "可达但返回异常") + "  HTTP " + (int)resp.StatusCode, ok ? "ok" : "warn");
        }
        catch (Exception ex) { ShareStatus = "连接失败：" + ex.Message; Ui.Toast("共享服务器连接失败：" + ex.Message, "warn"); }
    }

    public sealed class GameProcItem
    {
        public int Pid { get; init; }
        public string Name { get; init; }
        public string Display => $"{Name}（PID {Pid}）";
    }

    public sealed class ClassItem
    {
        private readonly AssistantViewModel _vm;
        public ClassItem(AssistantViewModel vm) { _vm = vm; }
        public string Token { get; init; }
        public string Cn { get; init; }
        public int Index { get; init; }
        /// <summary>职业圆形图标（class_icons\<TOKEN>.png，与原版小助手同源）。</summary>
        public string IconPath => Path.Combine(_vm._dataDir, "class_icons", Token + ".png");
    }

    public sealed class CycleItem
    {
        private readonly AssistantViewModel _vm;
        public CycleItem(AssistantViewModel vm) { _vm = vm; }
        public CycleInfo Info { get; init; }
        /// <summary>循环行小图标（与原版一致：复用职业图标 18px）。</summary>
        public string IconPath => Path.Combine(_vm._dataDir, "class_icons", Info.Class + ".png");
        // CycleInfo 的 Name/Steps 是公共字段，WPF 绑定路径只认属性 —— 这里加属性代理给 UI 用
        public string CycleName => Info.Name;
        public int StepCount => Info.Steps;
    }

    // ---- 原版双表格条目（对齐 coa_qt.py list_class_cycles / _refresh_cycles 的 6 列）----
    public sealed class MyCycleItem
    {
        private readonly AssistantViewModel _vm;
        public MyCycleItem(AssistantViewModel vm) { _vm = vm; }
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        /// <summary>By leewheel 20261231 只读私有副本（.coacyc，共享服务器未公开源码的循环）：不可编辑/复制/导出。</summary>
        public bool Readonly { get; init; }
        /// <summary>状态列：● 已启用 / 只读 / 空</summary>
        public string Status => _vm.ActiveCycleName == Name ? "● 已启用" : (Readonly ? "只读" : "");
        public string Source => Readonly ? "只读副本" : "自定义";
        public string Modified { get; init; } = "";
        /// <summary>原版评分列（用户自建循环无评分数据，留空占位）。</summary>
        public string Rating => "";
        /// <summary>原版「循环说明」列 = INI 头部 Desc= 行（和共享循环同一取法）。</summary>
        public string Description => CycleDesc.Read(Path);
        public string IconPath => System.IO.Path.Combine(_vm._dataDir, "class_icons", (_vm.SelectedClass?.Token ?? "") + ".png");
        public CycleItem AsCycleItem() => new(_vm) { Info = new CycleInfo { Name = Name, File = System.IO.Path.GetFileName(Path), Class = _vm.SelectedClass?.Token, Path = Path } };
    }

    public sealed class SharedCycleItem
    {
        private readonly AssistantViewModel _vm;
        public SharedCycleItem(AssistantViewModel vm) { _vm = vm; }
        public CycleInfo Info { get; init; }
        /// <summary>By leewheel 20261231 来源：内置脚本 / 共享服务器（对齐原版 shared 表）。</summary>
        public string Source { get; init; } = "内置脚本";
        public string Author { get; init; } = "COA小助手";
        public string Modified { get; init; } = "";
        /// <summary>未公开源码的服务器循环：本机缓存为只读副本（.coacyc）。</summary>
        public bool Readonly { get; init; }
        /// <summary>服务器共享循环的服务器 ID（内置为空）。</summary>
        public string ServerId { get; init; } = "";
        /// <summary>是否已添加进「我的循环」（shared_server.json added 记录）。</summary>
        public bool Added { get; init; }
        public string Name => Info.Name;
        public int Steps => Info.Steps;
        public string IconPath => Path.Combine(_vm._dataDir, "class_icons", Info.Class + ".png");
        /// <summary>状态列：已添加 > 内置/共享/私有。</summary>
        public string Status => Added ? "● 已添加" : (Source == "内置脚本" ? "内置" : (Readonly ? "私有" : "共享"));
        /// <summary>原版「循环说明」列（CycleInfo 没有该字段，WPF 绑字段还会静默失败，这里给属性）。</summary>
        public string Description => Info.Description;
        public CycleItem AsCycleItem() => new(_vm) { Info = Info };
        /// <summary>已添加记录的来源键（shared_server.json added 判定用）。</summary>
        public string AddedKey => Source == "内置脚本" ? "builtin:" + Name : "server:" + ServerId;
    }

    // ---- 数据载入 ----
    private void LoadAllData()
    {
        Classes.Clear();
        Cycles.Clear();
        _keyset = null;
        _dataDir = DataDir;
        try
        {
            _keyset = Keyset.Load(_dataDir);
            foreach (var (token, info) in _keyset.Classes
                         .OrderBy(kv => kv.Value.TryGetProperty("index", out var ix) ? ix.GetInt32() : 99))
            {
                Classes.Add(new ClassItem(this)
                {
                    Token = token,
                    Cn = info.TryGetProperty("cn", out var cn) ? cn.GetString() : token,
                    Index = info.TryGetProperty("index", out var ix) ? ix.GetInt32() : 0,
                });
            }
            if (Classes.Count > 0)
            {
                //By leewheel 20261230 恢复上次所选职业；没有记录或已失效回退第一个
                var want = _cfg.AssistantActiveClass;
                SelectedClass = Classes.FirstOrDefault(c => string.Equals(c.Token, want, StringComparison.OrdinalIgnoreCase))
                                ?? Classes[0];
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn("小助手数据载入失败：" + ex.Message);
            Ui.Error("数据载入失败", ex.Message + "\n目录：" + _dataDir);
        }
        OnPropertyChanged(nameof(DataStateText));
        OnPropertyChanged(nameof(CanStart));
    }

    private void RefreshCycles()
    {
        Cycles.Clear();
        MyCycles.Clear();
        SharedCycles.Clear();
        if (_keyset == null || SelectedClass == null) return;
        //By leewheel 20261229 对齐原版 list_class_cycles：我的循环=data/my_cycles/<中文职业>/*.INI（玩家自建），
        //共享循环=keyset cycles（rotations_coa 内置脚本）。发布包无 my_cycles 目录时上表为空，与原版首启一致。
        foreach (var c in _keyset.Cycles.Where(c => c.Class == SelectedClass.Token))
            SharedCycles.Add(new SharedCycleItem(this) { Info = c, Modified = "内置" });
        var myDir = Path.Combine(_dataDir, "my_cycles", SelectedClass.Cn);
        if (Directory.Exists(myDir))
        {
            foreach (var f in Directory.EnumerateFiles(myDir, "*.INI", SearchOption.AllDirectories).OrderBy(x => x))
                MyCycles.Add(new MyCycleItem(this)
                {
                    Name = Path.GetFileNameWithoutExtension(f),
                    Path = f,
                    Modified = File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm"),
                });
            //By leewheel 20261231 只读私有副本（.coacyc）：共享服务器未公开源码的循环，可运行但不可编辑
            foreach (var f in Directory.EnumerateFiles(myDir, "*.coacyc", SearchOption.AllDirectories).OrderBy(x => x))
                MyCycles.Add(new MyCycleItem(this)
                {
                    Name = Path.GetFileNameWithoutExtension(f),
                    Path = f,
                    Readonly = true,
                    Modified = File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm"),
                });
        }

        //By leewheel 20261231 合并共享服务器缓存条目（shared_server.json + shared_cycles/<职业>/）
        try
        {
            var meta = SharedCyclesService.LoadMeta(_dataDir);
            foreach (var kv in SharedCyclesService.CachedForClass(meta, SelectedClass.Cn))
            {
                var e = kv.Value;
                var svFile = e.TryGetPropertyValue("file", out var fv) && fv is JsonValue fvv ? fvv.GetValue<string>() : "";
                var svName = e.TryGetPropertyValue("name", out var nv) && nv is JsonValue nvv ? nvv.GetValue<string>() : "";
                var svAuthor = e.TryGetPropertyValue("author", out var av) && av is JsonValue avv ? avv.GetValue<string>() : "";
                var svUpdated = e.TryGetPropertyValue("updated_at", out var uv) && uv is JsonValue uvv ? uvv.GetValue<string>() : "";
                var svDesc = e.TryGetPropertyValue("desc", out var dv) && dv is JsonValue dvv ? dvv.GetValue<string>() : "";
                var svPublic = e.TryGetPropertyValue("source_public", out var pv) && pv is JsonValue pvv && pvv.GetValue<bool>();
                if (string.IsNullOrWhiteSpace(svFile) || string.IsNullOrWhiteSpace(svName)) continue;
                var cachePath = Path.Combine(SharedCyclesService.CacheDir(_dataDir, SelectedClass.Cn), svFile);
                if (!File.Exists(cachePath)) continue;   // 缓存文件被手删就不再显示（刷新服务器会重拉）
                SharedCycles.Add(new SharedCycleItem(this)
                {
                    Info = new CycleInfo { Name = svName, File = svFile, Class = SelectedClass.Token, Path = cachePath, Description = svDesc },
                    Source = "共享服务器",
                    Author = string.IsNullOrWhiteSpace(svAuthor) ? "匿名玩家" : svAuthor,
                    Modified = svUpdated,
                    Readonly = !svPublic,
                    ServerId = kv.Key,
                    Added = SharedCyclesService.AddedEntry(meta, SelectedClass.Cn, "server:" + kv.Key) != null,
                });
            }
        }
        catch { /* 服务器缓存合并失败不影响内置列表 */ }

        // 内置条目的「● 已添加」标记
        try
        {
            var meta2 = SharedCyclesService.LoadMeta(_dataDir);
            for (int i = 0; i < SharedCycles.Count; i++)
            {
                var it = SharedCycles[i];
                if (it.Source == "内置脚本" && !it.Added
                    && SharedCyclesService.AddedEntry(meta2, SelectedClass.Cn, it.AddedKey) != null)
                    SharedCycles[i] = new SharedCycleItem(this)
                    {
                        Info = it.Info, Source = it.Source, Author = it.Author, Modified = it.Modified,
                        Readonly = it.Readonly, ServerId = it.ServerId, Added = true,
                    };
            }
        }
        catch { }
        // 首条循环（我的优先）作为默认选中，与原版 active_cycle 行为一致；
        //By leewheel 20261230 有上次启用的循环时优先选回它并保持「已启用」状态
        //By leewheel 20261231 两张表互斥选中：只选一张表的一条（上次启用在哪张表就选回哪张）
        var active = _cfg.AssistantActiveCycle;
        var activeMy = MyCycles.FirstOrDefault(c => c.Name == active);
        var activeShared = SharedCycles.FirstOrDefault(c => c.Name == active);
        if (activeMy != null) SelectedMyCycle = activeMy;
        else if (activeShared != null) SelectedSharedCycle = activeShared;
        else if (MyCycles.Count > 0) SelectedMyCycle = MyCycles[0];
        else SelectedSharedCycle = SharedCycles.Count > 0 ? SharedCycles[0] : null;
        ActiveCycleName = (SelectedMyCycle?.Name == active || SelectedSharedCycle?.Name == active) ? active : "";
        RefreshCycleButtons();
    }

    /// <summary>按钮可用性（对齐原版 _on_cycle_selection：删除仅自定义循环；复制/编辑/导出对内置脚本可用）。</summary>
    public bool CanDeleteCycle => SelectedMyCycle != null;
    public bool CanCopyEditCycle => SelectedMyCycle != null || SelectedSharedCycle != null;
    public bool CanAddCycle => SelectedClass != null;
    public bool CanEnableCycle => EffectiveCycle != null;
    public bool CanExportCycle => SelectedMyCycle != null || SelectedSharedCycle != null;
    public bool CanAutoMatchKeys => SelectedClass != null;
    public bool CanShowMacros => EffectiveCycle != null;
    public bool CanSharePublish => SelectedMyCycle != null;
    public bool CanAddSharedCycle => SelectedSharedCycle != null;
    public bool CanSetKeys => EffectiveCycle != null;
    public bool CanRemoveCache => SelectedSharedCycle != null;
    public string ActiveCycleName { get; private set; } = "";

    //By leewheel 20261230 底栏状态条（对齐原版 _update_bottom 7201-7217）：左=当前循环/状态/热键，右=发键方式
    public string BottomLeftText
    {
        get
        {
            var cn = SelectedClass?.Cn ?? "-";
            var cyc = string.IsNullOrEmpty(ActiveCycleName) ? "未启用" : ActiveCycleName;
            var state = Running ? "运行中" : "空闲";
            var k = _cfg;
            return $"当前循环：{cn} / {cyc}   ｜   {state}   ｜   连发 {k.AssistantToggleKey} · 单发 {k.AssistantSingleKey} · 中止 {k.AssistantStopKey} · 暂停 {k.AssistantPauseKey}";
        }
    }
    //By leewheel 20261230 发键方式随选项设置页「后台按键模式」开关变化（对齐原版底栏 status_right）
    public string BottomRightText => _cfg.AssistantBackgroundMode
        ? "发键：后台 PostMessage · 不注入 DLL"
        : "发键：前台 SendInput · 不注入 DLL";

    private void RefreshCycleButtons()
    {
        OnPropertyChanged(nameof(CanDeleteCycle));
        OnPropertyChanged(nameof(CanCopyEditCycle));
        OnPropertyChanged(nameof(CanAddCycle));
        OnPropertyChanged(nameof(CanEnableCycle));
        OnPropertyChanged(nameof(CanExportCycle));
    }

    // ---- 连接游戏 ----
    public void RefreshProcesses()
    {
        var keep = SelectedProc?.Pid;
        Processes.Clear();
        foreach (var (pid, name) in AssistantEngine.ListGameProcesses())
            Processes.Add(new GameProcItem { Pid = pid, Name = name });
        if (keep.HasValue) SelectedProc = Processes.FirstOrDefault(p => p.Pid == keep.Value);
        OnPropertyChanged(nameof(CanConnect));
    }

    private async Task ConnectAsync()
    {
        await RunAsync("连接游戏进程", async () =>
        {
            var proc = SelectedProc;
            if (proc == null) { Ui.Toast("先在右边选一个游戏进程", "warn"); return; }
            AssistantEngine.GameParams gp = null;
            string err = null;
            await Task.Run(() =>
            {
                try
                {
                    //By leewheel 20261229 句柄必须随 GameParams 生命周期走，不能 using 掉（否则读完就失效）
                    gp = new AssistantEngine.GameParams(new AssistantEngine.ProcReader(proc.Pid));
                }
                catch (Exception ex) { err = ex.Message; }
            });
            if (gp == null)
            {
                StateText = "连接失败";
                StateDot = "stopped";
                Ui.Error("连接失败", err + "\n（角色要进世界且插件已加载；权限不足就用管理员重开启动器）");
                return;
            }
            _gp = gp;
            StateText = "已连接";
            StateDot = "running";
            StartHotkeys();
            Ui.Toast("已连接 " + gp.Pid + "（GameParams 0x" + gp.Base.ToInt64().ToString("X") + "）");
            RaiseAll();
        });
    }

    private void Disconnect()
    {
        Stop();
        StopHotkeys();
        _gp?.Proc?.Dispose();
        _gp = null;
        StateText = "未连接游戏";
        StateDot = "stopped";
        RaiseAll();
    }

    // ---- 全局热键（对齐原版 _hotkey_loop：连发/单发/中止/启动/暂停）----
    private AssistantHotkeys _hk;

    /// <summary>连接成功后起热键守护；配置改了重新 Apply。</summary>
    private void StartHotkeys()
    {
        if (_hk == null)
        {
            _hk = new AssistantHotkeys();
            _hk.Toggle += () => Dispatcher(nameof(ToggleFromHotkey), DoToggleFromHotkey);
            _hk.Single += () => Dispatcher(nameof(SingleFromHotkey), DoSingleStep);
            _hk.Stop += () => Dispatcher(nameof(StopFromHotkey), DoStopFromHotkey);
            _hk.BurstDown += () => Dispatcher(nameof(BurstFromHotkey), DoBurstDown);
            _hk.BurstUp += () => Dispatcher(nameof(BurstFromHotkey), DoBurstUp);
            _hk.InsertPause += () => Dispatcher(nameof(InsertPauseFromHotkey), DoInsertPause);
        }
        ApplyHotkeys();
    }

    private void ApplyHotkeys()
    {
        if (_hk == null) return;
        var c = _cfg;
        //By leewheel 20261230 每个循环可单独绑定单发/连发触发键（对齐原版 cycle_keys），留空用全局
        var burst = c.AssistantToggleKey;
        var single = c.AssistantSingleKey;
        var ck = $"{SelectedClass?.Token}/{ActiveCycleName}";
        if (!string.IsNullOrEmpty(ActiveCycleName) && c.AssistantCycleKeys != null
            && c.AssistantCycleKeys.TryGetValue(ck, out var pair) && pair != null)
        {
            if (!string.IsNullOrWhiteSpace(pair.Burst)) burst = pair.Burst.Trim();
            if (!string.IsNullOrWhiteSpace(pair.Single)) single = pair.Single.Trim();
        }
        _hk.Apply(burst, single, c.AssistantStopKey,
            c.AssistantStartKey, c.AssistantPauseKey, c.AssistantPressMode);
    }

    private void StopHotkeys() { _hk?.Dispose(); _hk = null; }

    /// <summary>热键回调在守护线程上，UI 相关通知必须回 UI 线程。</summary>
    private void Dispatcher(string prop, Action act)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess()) act();
        else d.BeginInvoke(act);
        OnPropertyChanged(prop);
    }

    private void DoToggleFromHotkey()
    {
        if (_runner != null && _runner.Running) { Stop(); return; }
        if (CanStart) StartCommand.Execute(null);
        else Ui.Toast(Running ? "循环已在跑" : "先选循环并连接游戏", "warn");
    }

    private void DoSingleStep()
    {
        //By leewheel 20261231 对齐原版 do_single_step：循环未运行时单发键直接忽略（此前会误启动持续输出）
        if (_runner?.Running != true) { Ui.Toast("循环未启动，单发键已忽略", "warn"); return; }
        _runner.RequestSingleStep();
        Log("单发一步");
    }

    private void DoStopFromHotkey() => Stop();

    private void DoBurstDown()
    {
        // 连发模式 3：按下开始、中止键停止
        if (_runner == null && CanStart) StartAsync();
    }

    private void DoBurstUp() { if (_runner?.Running == true) Stop(); }

    private void DoInsertPause()
    {
        //By leewheel 20261230 对齐原版 do_insert_pause：按暂停键插 N 秒暂停（运行中的循环停手，过后自动继续）
        var sec = Math.Clamp(_cfg.AssistantPauseTime, 1, 600);
        _runner?.PauseSeconds(sec);
        Log("插入暂停 " + sec + " 秒");
        Ui.Toast($"已暂停 {sec} 秒", "info");
    }

    // ---- 循环启停 ----
    private async Task StartAsync()
    {
        await RunAsync("启动循环", () =>
        {
            if (_gp == null) { Ui.Toast("先连接游戏进程", "warn"); return Task.CompletedTask; }
            var cur = EffectiveCycle;
            if (cur == null) { Ui.Toast("先选一个循环", "warn"); return Task.CompletedTask; }
            //By leewheel 20261231 对齐原版 class_match 拦截：插件把玩家职业写进 Param[0111]（职业ID-1），
            //  游戏角色职业 ≠ 所选职业时拒绝启动，避免按出错误技能
            try
            {
                int gameCls = (int)_gp.Param(111) + 1;
                if (gameCls > 0 && SelectedClass != null && gameCls != SelectedClass.Index)
                {
                    var gameCn = Classes.FirstOrDefault(c => c.Index == gameCls)?.Cn ?? ("职业ID " + gameCls);
                    Ui.Error("职业不一致",
                        "游戏当前角色职业是「" + gameCn + "」，但小助手当前选的是「" + SelectedClass.Cn + "」。\n\n" +
                        "为避免按错键，请先在左侧切换到游戏正在玩的职业，或在游戏内 /reload 后重试。");
                    Log($"职业不一致：游戏={gameCn}，助手={SelectedClass.Cn}，已阻止启动");
                    return Task.CompletedTask;
                }
            }
            catch { /* 读不到职业参数时不拦截（插件未写入/老版本） */ }
            //By leewheel 20261229 我的循环直接用自身文件路径，共享循环才走 keyset 查找
            //By leewheel 20261231 共享服务器缓存条目直接用缓存文件路径（FindCycleFile 只认内置）
            var path = SelectedMyCycle?.Path
                ?? (!string.IsNullOrEmpty(cur.Info.Path) && File.Exists(cur.Info.Path) ? cur.Info.Path : _keyset?.FindCycleFile(DataDir, cur.Info));
            if (path == null || !File.Exists(path))
            {
                Ui.Error("循环文件缺失", cur.Info.File + "\n查找目录：" + DataDir);
                return Task.CompletedTask;
            }
            var cycle = Cycle.FromIni(path);
            //By leewheel 20261230 键位设置窗口里取消勾选的步骤：持久化读取并传给运行器（跳过这些步）
            var cycleName = SelectedMyCycle?.Name ?? SelectedSharedCycle?.Name ?? cycle.Name;
            var disabled = CycleControl.Get(_dataDir, SelectedClass?.Token ?? "", cycleName);
            _runner = new AssistantRunner(_gp, cycle, _keyset, _keyset.Names, disabled,
                SelectedClass.Token, m => App.Log.Info("[小助手] " + m));
            //By leewheel 20261231 对齐原版：订阅发键动作刷新「当前动作」；脱战/GameParams 丢失自动停止时复位状态栏
            _runner.ActionFired += (s, k) => Dispatcher(nameof(ActionLabel),
                () => ActionLabel = "当前动作：" + s + " [" + k + "]");
            _runner.AutoStopped += msg => Dispatcher(nameof(StateText), () => DoAutoStopped(msg));
            //By leewheel 20261231 读玩家游戏内实际绑定（bindings-cache.wtf）覆盖静态键位：
            //  玩家改键 /reload 后助手跟着新键走，不再发旧键
            var overlay = BindingOverlay.Load(ClientDir);
            _runner.KeyOverlay = overlay;
            if (overlay.Total > 0)
                Log($"键位覆盖：bindings-cache.wtf 命中 SPELL {overlay.Spell.Count} / MACRO {overlay.Macro.Count}，" +
                    $"忽略不安全键 {overlay.UnsafeSkipped.Count} 个");
            //By leewheel 20261230 选项设置页参数生效（对齐原版 cfg interval_ms / hold_ms / background_mode）
            _runner.IntervalSec = Math.Clamp(_cfg.AssistantIntervalMs, 10, 2000) / 1000.0;
            _runner.HoldMs = Math.Clamp(_cfg.AssistantHoldMs, 0, 2000);
            _runner.Background = _cfg.AssistantBackgroundMode;
            //By leewheel 20261230 连发模式 1/3 靠热键 down/up 控制；模式 2 常驻跑。
            //没配连发键时退化成单发模式（按单发键放一步），否则线程空转没意义。
            //By leewheel 20261231 修复：模式 1（按住连发）是正常连跑、靠松手 BurstUp 停止，
            //  此前误设成单步模式导致按住连发不可用；只有没配连发键才退化成单发
            _runner.SingleStepMode = string.IsNullOrWhiteSpace(_cfg.AssistantToggleKey);
            _runner.Start();
            Log("循环已启动：" + cycle.Name + "  间隔 " + _cfg.AssistantIntervalMs + "ms  按住 " + _cfg.AssistantHoldMs + "ms" + (_cfg.AssistantBackgroundMode ? "  后台模式" : ""));
            StateText = "运行中：" + cycle.Name;
            StateDot = "running";
            Ui.Toast("循环已启动：" + cycle.Name + "（" + cycle.Steps.Count + " 步）");
            RaiseAll();
            return Task.CompletedTask;
        });
    }

    private void Stop()
    {
        try
        {
            _runner?.Stop();
            _runner?.Dispose();
            _runner = null;
            if (_gp != null) { StateText = "已连接"; StateDot = "running"; }
            Log("循环已停止");
            RaiseAll();
        }
        catch (Exception ex) { Ui.Error("停止失败", ex.Message); }
    }

    /// <summary>By leewheel 20261231 Runner 自动停止（脱战/GameParams 丢失）回调：复位状态栏与按钮（对齐原版 _handle_game_lost）。</summary>
    private void DoAutoStopped(string msg)
    {
        try
        {
            _runner?.Stop();
            _runner?.Dispose();
            _runner = null;
            if (_gp != null) { StateText = "已连接"; StateDot = "running"; }
            ActionLabel = msg.Contains("GameParams") ? "当前动作：GameParams 丢失，循环已停止" : "当前动作：—";
            Log(msg);
            Ui.Toast(msg, "warn");
            RaiseAll();
        }
        catch (Exception ex) { Ui.Error("自动停止处理失败", ex.Message); }
    }

    // ---- 原版按钮排实现（新增/复制/编辑/删除/启用/导入/导出）----
    //By leewheel 20261229 对齐 coa_qt.py：新增=打开循环编辑器（占位：先弹提示，编辑器后续做）；
    //复制/编辑/删除=基于 my_cycles 文件操作；启用=记录 ActiveCycleName 并刷新状态列。
    private void AddCycle()
    {
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        //By leewheel 20261230 新增循环打开可视化循环编辑器（对齐原版 _open_cycle_editor），不再只弹目录
        var ctx = BuildEditorContext(SelectedClass.Cn, "", "", "", "新循环", "");
        RunCycleEditor(ctx);
    }

    private void CopyCycle()
    {
        //By leewheel 20261231 对齐原版 do_copy_cycle：复制=打开循环编辑器另存「X - 副本」
        //  （此前直接 File.Copy 不改 INI [段名]，副本的循环名和原版不一致）
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        string path = null, origin = "", initName = "", initDesc = "", text = "";
        if (SelectedMyCycle != null && File.Exists(SelectedMyCycle.Path))
        {
            if (SelectedMyCycle.Readonly) { Ui.Toast("只读副本不能复制（防止源码泄露）", "warn"); return; }
            path = SelectedMyCycle.Path; origin = "我的循环";
            initName = SelectedMyCycle.Name; initDesc = CycleDesc.Read(path); text = IniText.Read(path);
        }
        else if (SelectedSharedCycle != null)
        {
            if (SelectedSharedCycle.Readonly) { Ui.Toast("未公开源码的共享循环不能复制", "warn"); return; }
            path = SelectedSharedCycle.Source == "共享服务器" && File.Exists(SelectedSharedCycle.Info.Path)
                ? SelectedSharedCycle.Info.Path
                : _keyset?.FindCycleFile(_dataDir, SelectedSharedCycle.Info);
            if (path == null || !File.Exists(path)) { Ui.Toast("循环文件缺失", "warn"); return; }
            origin = SelectedSharedCycle.Source;
            initName = SelectedSharedCycle.Name; initDesc = CycleDesc.Read(path); text = IniText.Read(path);
        }
        if (string.IsNullOrEmpty(text)) { Ui.Toast("先选一条循环", "warn"); return; }
        // 保存时编辑器会按新 [段名] 渲染文本（Render），与原版 render_cycle_doc 一致
        var ctx = BuildEditorContext(SelectedClass.Cn, "", origin, text, initName + " - 副本", initDesc);
        RunCycleEditor(ctx);
    }

    private void EditCycle()
    {
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        string path = null, origin = "", initName = "", initDesc = "", text = "";
        if (SelectedMyCycle != null && File.Exists(SelectedMyCycle.Path))
        {
            //By leewheel 20261231 只读私有副本（未公开源码的共享循环）不可编辑
            if (SelectedMyCycle.Readonly) { Ui.Toast("这条是未公开源码的只读副本，不能编辑", "warn"); return; }
            path = SelectedMyCycle.Path;
            initName = SelectedMyCycle.Name;
            initDesc = CycleDesc.Read(path);
            text = IniText.Read(path);
        }
        else if (SelectedSharedCycle != null)
        {
            // 内置脚本 / 共享循环：编辑保存时另存为「我的循环」，不改动原文件
            if (SelectedSharedCycle.Source == "共享服务器" && SelectedSharedCycle.Readonly)
            { Ui.Toast("未公开源码的共享循环不能查看/编辑源码", "warn"); return; }
            var p = SelectedSharedCycle.Source == "共享服务器" && File.Exists(SelectedSharedCycle.Info.Path)
                ? SelectedSharedCycle.Info.Path
                : _keyset?.FindCycleFile(_dataDir, SelectedSharedCycle.Info);
            if (p == null || !File.Exists(p)) { Ui.Toast("循环文件缺失", "warn"); return; }
            origin = SelectedSharedCycle.Source;
            initName = SelectedSharedCycle.Name;
            initDesc = CycleDesc.Read(p);
            text = IniText.Read(p);
        }
        if (string.IsNullOrEmpty(text)) { Ui.Toast("先选一条循环", "warn"); return; }
        //By leewheel 20261230 打开可视化循环编辑器（取代原来用系统记事本打开 INI）
        var ctx = BuildEditorContext(SelectedClass.Cn, path, origin, text, initName, initDesc);
        RunCycleEditor(ctx);
    }

    /// <summary>组装循环编辑器入参（键位表 / 技能候选 / 已有循环名 / spell_names）。</summary>
    private CycleEditorContext BuildEditorContext(string cn, string localPath, string originLabel,
        string baseText, string initName, string initDesc)
    {
        var token = SelectedClass?.Token ?? "";
        var keys = new Dictionary<string, string>();
        if (_keyset != null && _keyset.Classes.TryGetValue(token, out var ci))
        {
            foreach (var kv in StepInfoMap.FromJson(ci))
            {
                var k = kv.Value.Key;
                if (string.IsNullOrEmpty(k) && kv.Value.Variants != null)
                    k = kv.Value.Variants.FirstOrDefault(v => !string.IsNullOrEmpty(v.Key))?.Key;
                if (!string.IsNullOrEmpty(k)) keys[kv.Key] = k;
            }
        }
        var existing = new List<string>();
        if (_keyset != null)
            foreach (var c in _keyset.Cycles.Where(c => c.Class == token)) existing.Add(c.Name);
        var myDir = Path.Combine(_dataDir, "my_cycles", cn);
        try
        {
            if (Directory.Exists(myDir))
                foreach (var f in Directory.EnumerateFiles(myDir, "*.INI", SearchOption.AllDirectories))
                    existing.Add(Path.GetFileNameWithoutExtension(f));
        }
        catch { }
        return new CycleEditorContext
        {
            ClassCn = cn,
            ClassToken = token,
            MyCyclesDir = myDir,
            LocalPath = localPath ?? "",
            OriginLabel = originLabel ?? "",
            BaseText = baseText ?? "",
            InitName = initName ?? "",
            InitDesc = initDesc ?? "",
            KeyBySkill = keys,
            Names = _keyset?.Names ?? new Dictionary<string, List<int>>(),
            SkillChoices = keys.Keys.ToList(),
            ExistingNames = existing,
            Log = m => Log(m),
        };
    }

    /// <summary>打开循环编辑器；保存成功后刷新列表并选中刚保存的循环。</summary>
    private void RunCycleEditor(CycleEditorContext ctx)
    {
        Directory.CreateDirectory(ctx.MyCyclesDir);
        var owner = System.Windows.Application.Current?.MainWindow;
        var win = new Views.CycleEditorWindow(owner, ctx);
        if (win.ShowDialog() != true) return;
        RefreshCycles();
        var saved = MyCycles.FirstOrDefault(c =>
            string.Equals(c.Path, win.SavedPath, StringComparison.OrdinalIgnoreCase));
        if (saved != null) SelectedMyCycle = saved;
        else if (!string.IsNullOrEmpty(win.SavedName))
            SelectedMyCycle = MyCycles.FirstOrDefault(c => c.Name == win.SavedName) ?? SelectedMyCycle;
        RefreshCycleButtons();
        OnPropertyChanged(nameof(CanStart));
        Ui.Toast("已保存循环：" + (win.SavedName ?? ""), "ok");
    }

    private void DeleteCycle()
    {
        if (SelectedMyCycle == null) { Ui.Toast("内置脚本不能删除；如需修改请「编辑」另存", "warn"); return; }
        try
        {
            File.Delete(SelectedMyCycle.Path);
            LoadAllData();
            Ui.Toast("已删除： " + SelectedMyCycle.Name, "ok");
        }
        catch (Exception ex) { Ui.Error("删除失败", ex.Message); }
    }

    private void EnableCycle()
    {
        var c = EffectiveCycle;
        if (c == null) { Ui.Toast("先选一条循环", "warn"); return; }
        ActiveCycleName = c.Info.Name;
        //By leewheel 20261230 记住上次启用（职业 + 循环），下次打开小助手自动选回
        _cfg.AssistantActiveClass = SelectedClass?.Token ?? "";
        _cfg.AssistantActiveCycle = c.Info.Name;
        try { App.SettingsStore.Save(_cfg); } catch (Exception ex) { Log("保存启用状态失败：" + ex.Message); }
        RefreshCycles();
        ApplyHotkeys();   // 该循环若绑定了单独触发键，启用后立刻生效
        StateText = "已启用：" + c.Info.Name;
        OnPropertyChanged(nameof(BottomLeftText));
        Ui.Toast("已启用循环： " + c.Info.Name, "ok");
        RaiseAll();
    }

    private void ImportCycle()
    {
        //By leewheel 20261231 对齐原版 do_import_cycle：解析校验 + 无[段名]报错 +
        //  同名循环覆盖确认（本地的确认覆盖/改名，只读或非本地的自动改名），不再静默覆盖
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        var p = Ui.PickFile("导入循环 INI", "循环文件 (*.INI)|*.INI;*.ini|所有文件 (*.*)|*.*");
        if (string.IsNullOrEmpty(p)) return;
        try
        {
            var txt = IniText.Read(p);
            var doc = CycleDoc.Parse(txt);
            if (string.IsNullOrWhiteSpace(doc.Name)) { Ui.Error("导入失败", "没有找到 [循环名] 段"); return; }

            // 解析校验（与编辑器同口径），有错误先确认
            var errs = new List<string>();
            foreach (var st in doc.Steps)
            {
                var e = ConditionText.Validate(st.Expr);
                if (e != null) errs.Add($"[{st.Skill}] {e}");
            }
            if (errs.Count > 0)
            {
                var ans = System.Windows.MessageBox.Show($"循环有 {errs.Count} 个条件解析错误：\n{string.Join("\n", errs.Take(5))}\n\n仍然导入？",
                    "存在解析错误", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
                if (ans != System.Windows.MessageBoxResult.Yes) return;
            }

            var dir = Path.Combine(_dataDir, "my_cycles", SelectedClass.Cn);
            Directory.CreateDirectory(dir);
            var name = doc.Name;
            string overwritePath = null;
            var exist = MyCycles.FirstOrDefault(c => string.Equals(c.Name, doc.Name, StringComparison.OrdinalIgnoreCase));
            if (exist != null && File.Exists(exist.Path))
            {
                if (exist.Readonly)
                {
                    name = SharedCyclesService.UniqueLocalName(doc.Name, dir).Replace("-我的", "-导入");
                }
                else
                {
                    var ov = System.Windows.MessageBox.Show($"当前职业已存在同名循环「{doc.Name}」：\n{exist.Path}\n\n覆盖该循环？（选「否」自动改名导入）",
                        "覆盖同名循环", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
                    if (ov == System.Windows.MessageBoxResult.Yes) overwritePath = exist.Path;
                    else name = SharedCyclesService.UniqueLocalName(doc.Name, dir).Replace("-我的", "-导入");
                }
            }

            string outPath;
            var txt2 = txt;
            if (overwritePath != null) { outPath = overwritePath; }
            else
            {
                if (!string.Equals(name, doc.Name, StringComparison.Ordinal))
                    txt2 = doc.Render(name, doc.Desc);
                outPath = Path.Combine(dir, SafeName(name) + ".INI");
            }
            IniText.WriteGb18030(outPath, txt2);
            LoadAllData();
            Log($"已导入循环：{name} -> {outPath}（步骤 {doc.Steps.Count}，错误 {errs.Count}）");
            Ui.Toast("已导入： " + name, "ok");
        }
        catch (Exception ex) { Ui.Error("导入失败", ex.Message); }
    }

    /// <summary>文件名净化（与编辑器 SafeFileName 同口径）。</summary>
    private static string SafeName(string s)
    {
        foreach (var ch in "\\/:*?\"<>|") s = s.Replace(ch, '_');
        s = (s ?? "").Trim();
        return s.Length == 0 ? "cycle" : s;
    }

    private void ExportCycle()
    {
        //By leewheel 20261230 对齐原版 do_export_cycle：另存为对话框选路径，按 GB18030 写盘
        if (SelectedMyCycle?.Readonly == true || SelectedSharedCycle?.Readonly == true)
        { Ui.Toast("未公开源码的循环不能导出", "warn"); return; }
        var src = SelectedMyCycle?.Path
            ?? (SelectedSharedCycle != null
                ? (SelectedSharedCycle.Source == "共享服务器" && File.Exists(SelectedSharedCycle.Info.Path)
                    ? SelectedSharedCycle.Info.Path
                    : _keyset?.FindCycleFile(_dataDir, SelectedSharedCycle.Info))
                : null);
        if (src == null || !File.Exists(src)) { Ui.Toast("先选一条循环", "warn"); return; }
        try
        {
            var name = EffectiveCycle?.Info?.Name ?? Path.GetFileNameWithoutExtension(src);
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出循环 INI",
                Filter = "循环文件 (*.INI)|*.INI|所有文件 (*.*)|*.*",
                FileName = name + ".INI",
                OverwritePrompt = true,
            };
            if (dlg.ShowDialog() != true) return;
            var text = IniText.Read(src);
            IniText.WriteGb18030(dlg.FileName, text);
            Log("已导出循环：" + name + " -> " + dlg.FileName);
            Ui.Toast("已导出：" + dlg.FileName, "ok");
        }
        catch (Exception ex) { Ui.Error("导出失败", ex.Message); }
    }

    // ---- 原版 hdr/she 区功能（自动匹配键位/宏管理/发布共享/添加循环/设置键位/移除缓存）----

    /// <summary>解析当前循环 INI（我的循环用自身路径，共享循环走 keyset 定位）。</summary>
    private Cycle ResolveCycle()
    {
        var c = EffectiveCycle;
        if (c == null) return null;
        try
        {
            var path = SelectedMyCycle?.Path ?? (_keyset != null ? _keyset.FindCycleFile(_dataDir, c.Info) : null);
            return path != null && File.Exists(path) ? Cycle.FromIni(path) : null;
        }
        catch { return null; }
    }

    /// <summary>当前循环所需键位条目（步骤技能 → keyset steps），供宏管理/键位显示用。</summary>
    private (Cycle cyc, Dictionary<string, JsonStepInfo> steps) ResolveCycleSteps()
    {
        var cyc = ResolveCycle();
        if (cyc == null || _keyset == null || !_keyset.Classes.TryGetValue(SelectedClass?.Token ?? "", out var ci))
            return (cyc, new Dictionary<string, JsonStepInfo>());
        return (cyc, StepInfoMap.FromJson(ci));
    }

    private void AutoMatchKeys()
    {
        //By leewheel 20261231 实装「自动匹配键位」（对齐原版 do_sync_keys 的核心）：
        //  读游戏实际绑定（bindings-cache.wtf）→ 覆盖运行时键位 + 把差异写回 CoAKeyData.lua 期望键位。
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        if (string.IsNullOrWhiteSpace(ClientDir) || !Directory.Exists(ClientDir))
        {
            Ui.Info("自动匹配键位", "请先在「选项设置」里填写客户端目录（游戏所在目录），再点自动匹配。");
            return;
        }
        try
        {
            var ov = BindingOverlay.Load(ClientDir);
            if (ov.Total == 0)
            {
                Ui.Info("自动匹配键位",
                    "没有从客户端 bindings-cache.wtf 读到任何技能/宏绑定。\n" +
                    "请在游戏内 /reload（或退出角色）让插件导出键位，再点「自动匹配键位」。\n" +
                    "文件位置：WTF\\Account\\<账号>\\bindings-cache.wtf");
                return;
            }

            // 统计本职业可被覆盖的条目
            var stepsMap = new Dictionary<string, JsonStepInfo>();
            if (_keyset != null && _keyset.Classes.TryGetValue(SelectedClass.Token, out var ci))
                stepsMap = StepInfoMap.FromJson(ci);
            int changed = 0, blocked = 0;
            var changes = new List<string>();
            var keydataPath = Path.Combine(_dataDir, "Interface", "AddOns", "CoAAssistant", "CoAKeyData.lua");
            foreach (var (skill, raw) in stepsMap)
            {
                if (string.Equals(raw.Kind, "none", StringComparison.OrdinalIgnoreCase)) continue;
                if (!ov.TryGetKey(raw.Kind, skill, raw.MacroName, out var realKey))
                {
                    if (ov.UnsafeSkipped.Any(u => u.StartsWith(skill + "="))) blocked++;
                    continue;
                }
                var oldKey = (raw.Key ?? "").Trim().ToUpperInvariant();
                if (oldKey == realKey) continue;
                // 写回期望键位（模板 + 客户端插件目录），插件 /reload 后按新键绑定
                if (File.Exists(keydataPath)
                    && KeyDataLua.WriteDesired(keydataPath, SelectedClass.Index,
                        string.Equals(raw.Kind, "macro", StringComparison.OrdinalIgnoreCase) ? "macro" : "spell",
                        string.Equals(raw.Kind, "macro", StringComparison.OrdinalIgnoreCase) ? raw.MacroName : skill,
                        realKey, out var err))
                {
                    changed++;
                    if (changes.Count < 10) changes.Add($"{skill}: {oldKey} -> {realKey}");
                }
            }

            // 客户端已部署插件时同步 CoAKeyData.lua
            var clientKeydata = Path.Combine(ClientDir, "Interface", "AddOns", "CoAAssistant", "CoAKeyData.lua");
            var syncedClient = false;
            try
            {
                if (File.Exists(clientKeydata)) { File.Copy(keydataPath, clientKeydata, true); syncedClient = true; }
            }
            catch { }

            // 运行中的循环立刻换新键
            if (_runner != null) _runner.KeyOverlay = ov;

            Log($"自动匹配键位：绑定 {ov.Total} 个，写回 {changed} 条，跳过 {blocked} 个，" +
                (syncedClient ? "已同步到客户端插件目录" : "客户端插件目录未部署"));
            Ui.Info("自动匹配键位",
                $"读取到游戏内绑定：SPELL {ov.Spell.Count} 个 / MACRO {ov.Macro.Count} 个\n" +
                $"写回键位表：{changed} 条（跳过不安全键 {blocked} 个）\n" +
                (changed > 0 ? "\n变更：\n" + string.Join("\n", changes) : "\n键位表与游戏内绑定一致，无需变更。") +
                "\n\n" + (syncedClient ? "已同步 CoAKeyData.lua 到客户端；" : "") +
                "请在游戏内 /reload（或退出角色）生效。");
        }
        catch (Exception ex) { Ui.Error("自动匹配键位失败", ex.Message); }
    }

    private void ShowMacros()
    {
        //By leewheel 20261230 宏管理升级为表格窗口（对齐原版 do_show_macros + collect_cycle_macros）：
        //  列出当前循环所有 kind=macro 步骤的宏名/键位/对应步骤/宏体，选中看详情，可复制宏体。
        var (cyc, steps) = ResolveCycleSteps();
        if (cyc == null) { Ui.Toast("先选一条循环", "warn"); return; }
        var rows = new List<Views.MacroRow>();
        var seen = new Dictionary<string, Views.MacroRow>();
        foreach (var st in cyc.Steps)
        {
            var skill = st.Skill ?? "";
            string name = "", body = "", key = "—";
            if (steps.TryGetValue(skill, out var info))
            {
                var eff = StepResolver.Resolve(cyc, info, skill);
                if (eff?.Kind != "macro") continue;
                name = eff.MacroName ?? "";
                body = eff.Body ?? "";
                if (!string.IsNullOrEmpty(eff.Key)) key = eff.Key;
            }
            else if (skill.StartsWith("(宏)"))
            {
                name = skill.Substring(3).Trim();
                var mn = name;
                if (!cyc.Macros.TryGetValue(mn, out body)) cyc.Macros.TryGetValue(skill, out body);
                body ??= "";
            }
            else continue;
            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(body)) continue;
            var k = name + "|" + body;
            if (seen.TryGetValue(k, out var row))
            {
                if (!row.Steps.Contains(skill)) row.Steps += "、" + skill;
                continue;
            }
            row = new Views.MacroRow
            {
                Name = string.IsNullOrEmpty(name) ? (string.IsNullOrEmpty(key) ? "（未命名宏）" : key) : name,
                Key = key,
                Steps = skill + "（#" + st.Num + "）",
                Body = body,
            };
            seen[k] = row;
            rows.Add(row);
        }
        var win = new Views.MacrosWindow(System.Windows.Application.Current?.MainWindow, cyc.Name, rows,
            SyncMacrosToGame);
        win.ShowDialog();
    }

    /// <summary>By leewheel 20261231 对齐原版 add_to_game：未连接先连接，走 CTRL_MACRO_REQ 同步宏与键位；
    ///  插件未响应时重连一次再试（/reload 会重建 Lua 表，旧缓存地址可能失效）。</summary>
    private (bool Ok, int Created, int Updated, int Existed, int Failed, string Error) SyncMacrosToGame()
    {
        if (_gp == null) ConnectAsync().Wait(8000);
        if (_gp == null) return (false, 0, 0, 0, 0, "未连接游戏：请先点「连接 / 探针」进入游戏世界后再同步");
        var res = _gp.RequestAddMacros(2.0, syncBind: true);
        if (!res.Ok && res.Error != null && res.Error.Contains("未响应"))
        {
            // /reload 后旧 GameParams 地址可能失效：重连一次再试
            try
            {
                _gp = null;
                ConnectAsync().Wait(8000);
                if (_gp != null)
                {
                    Log("宏管理重新连接游戏成功：pid=" + _gp.Pid);
                    res = _gp.RequestAddMacros(2.0, syncBind: true);
                }
            }
            catch (Exception ex) { Log("宏管理重新连接失败：" + ex.Message); }
        }
        if (res.Ok) Log($"同步宏到游戏：created={res.Created} updated={res.Updated} existed={res.Existed} failed={res.Failed}");
        else Log("同步宏到游戏失败：" + res.Error);
        return res;
    }

    private void SharePublish()
    {
        //By leewheel 20261231 修复并实装发布到共享服务器（对齐原版 build_publish_payload + share_publish_cycle）：
        //  旧实现把源文件复制到自己身上（File.Copy 同一路径）必然抛 IOException；
        //  现在弹发布对话框（作者名/公开源码），公开发明文 content，私有发 SecureChannel 封包 sealed，服务端只存密文。
        var src = SelectedMyCycle?.Path;
        if (src == null || !File.Exists(src)) { Ui.Toast("先在「我的循环」选一条再发布", "warn"); return; }
        if (SelectedMyCycle.Readonly) { Ui.Toast("只读副本不能发布；请先编辑另存为自己的循环", "warn"); return; }
        try
        {
            var txt = IniText.Read(src);
            var doc = CycleDoc.Parse(txt);
            if (doc.Steps.Count == 0) { Ui.Error("发布失败", "循环没有任何可用步骤（ConditionN），无法发布。"); return; }

            var win = new Views.SharePublishWindow(System.Windows.Application.Current?.MainWindow,
                doc.Name, doc.Desc, _cfg.AssistantAuthorName, ShareUrl,
                string.IsNullOrWhiteSpace(ShareUrl) ? "尚未配置共享服务器地址，请先到「选项设置 → 共享服务器」填写并测试。" : "");
            if (win.ShowDialog() != true || !win.Confirmed) return;
            var author = win.Author;
            if (!string.IsNullOrWhiteSpace(author) && _cfg.AssistantAuthorName != author)
            {
                _cfg.AssistantAuthorName = author;
                try { App.SettingsStore.Save(_cfg); } catch { }
            }

            var payload = SharedCyclesService.BuildPublishPayload(SelectedClass.Token, SelectedClass.Cn,
                author, doc.Name, doc.Desc, txt, win.SourcePublic);
            var resp = SharedCyclesService.Publish(ShareUrl, ShareToken, payload);
            var newId = resp.TryGetPropertyValue("id", out var idv) && idv is JsonValue idv2 ? idv2.ToJsonString() : "";
            Log("已发布循环到共享服务器：" + doc.Name + (newId.Length > 0 ? "（ID " + newId + "）" : "")
                + (win.SourcePublic ? "，公开源码" : "，未公开源码（其他玩家只能运行）"));
            Ui.Toast("已发布：" + doc.Name, "ok");
        }
        catch (Exception ex)
        {
            Log("发布失败：" + ex.Message);
            Ui.ErrorPlain("发布失败", ex.Message);
        }
    }

    private void AddSharedCycle()
    {
        //By leewheel 20261231 添加共享循环（对齐原版 add_shared_cycle_to_mine）：
        //  双击简介后添加；防重名（-我的 后缀）；未公开源码写 .coacyc 只读封包；已添加过的直接提示。
        var it = SelectedSharedCycle;
        if (it == null) { Ui.Toast("先在「共享循环」选一条", "warn"); return; }
        try
        {
            var meta = SharedCyclesService.LoadMeta(_dataDir);
            if (SharedCyclesService.AddedEntry(meta, SelectedClass.Cn, it.AddedKey) != null)
            {
                Ui.Toast("这条循环已经添加过了（状态列有 ● 已添加）", "info");
                return;
            }
            string txt;
            if (it.Source == "内置脚本")
            {
                var src = _keyset?.FindCycleFile(_dataDir, it.Info);
                if (src == null || !File.Exists(src)) { Ui.Error("添加失败", "找不到内置循环文件：" + it.Info.File); return; }
                txt = IniText.Read(src);
            }
            else
            {
                if (it.Readonly)
                {
                    // 未公开源码：读 .coacyc 只读副本原文（仍是封包），落到我的循环保持只读
                    var sealedB64 = System.IO.File.ReadAllText(it.Info.Path, System.Text.Encoding.UTF8).Trim();
                    AddReadonlyCopy(meta, it, sealedB64);
                    return;
                }
                txt = IniText.Read(it.Info.Path);
            }

            var dir = Path.Combine(_dataDir, "my_cycles", SelectedClass.Cn);
            Directory.CreateDirectory(dir);
            var localName = SharedCyclesService.UniqueLocalName(it.Name, dir);
            var outPath = Path.Combine(dir, localName + ".INI");
            IniText.WriteGb18030(outPath, txt);
            SharedCyclesService.SetAdded(meta, SelectedClass.Cn, it.AddedKey, localName, outPath, readonlyCopy: false);
            SharedCyclesService.SaveMeta(_dataDir, meta);
            Log("已添加共享循环：" + it.Name + " -> " + localName + (localName != it.Name ? "（重名自动加后缀）" : ""));
            Ui.Toast("已添加：" + localName, "ok");
            LoadAllData();
        }
        catch (Exception ex) { Ui.Error("添加失败", ex.Message); }
    }

    /// <summary>未公开源码的共享循环 → 我的循环放 .coacyc 只读封包副本（对齐原版 COAS1/.coacyc 机制）。</summary>
    private void AddReadonlyCopy(JsonObject meta, SharedCycleItem it, string sealedB64)
    {
        var dir = Path.Combine(_dataDir, "my_cycles", SelectedClass.Cn);
        Directory.CreateDirectory(dir);
        var localName = SharedCyclesService.UniqueLocalName(it.Name, dir);
        var outPath = Path.Combine(dir, localName + ".coacyc");
        System.IO.File.WriteAllText(outPath, sealedB64 + Environment.NewLine, System.Text.Encoding.UTF8);
        SharedCyclesService.SetAdded(meta, SelectedClass.Cn, it.AddedKey, localName, outPath, readonlyCopy: true);
        SharedCyclesService.SaveMeta(_dataDir, meta);
        Log("已添加共享循环（未公开源码，只读副本）：" + it.Name + " -> " + localName);
        Ui.Toast("已添加（只读副本）：" + localName, "ok");
        LoadAllData();
    }

    /// <summary>共享循环双击：简介弹窗（作者/说明/更新时间/来源/已添加），带「添加到我的循环」按钮。</summary>
    public void ShowSharedInfo(SharedCycleItem it)
    {
        if (it == null) { Ui.Toast("先在「共享循环」选一条", "warn"); return; }
        try
        {
            var meta = SharedCyclesService.LoadMeta(_dataDir);
            var added = SharedCyclesService.AddedEntry(meta, SelectedClass.Cn, it.AddedKey) != null;
            var win = new Views.SharedCycleInfoWindow(System.Windows.Application.Current?.MainWindow, it, added);
            win.ShowDialog();
            if (win.AddRequested && !added)
            {
                SelectedSharedCycle = it;
                AddSharedCycle();
            }
        }
        catch (Exception ex) { Ui.Error("查看简介失败", ex.Message); }
    }

    private void RemoveCache()
    {
        //By leewheel 20261231 实装移除缓存（对齐原版 do_remove_shared_cycle）：
        //  服务器共享循环删本机缓存文件 + meta 条目（服务器上的不删）；内置脚本无缓存。
        var it = SelectedSharedCycle;
        if (it == null) { Ui.Toast("先在「共享循环」选一条", "warn"); return; }
        if (it.Source == "内置脚本") { Ui.Info("移除缓存", "内置脚本没有本机缓存，不需要移除。"); return; }
        if (!Ui.Confirm("移除缓存",
            "从本机删除这条服务器共享循环的缓存：\n" + it.Info.Path +
            "\n\n服务器上这条循环不会被删除；下次刷新共享服务器会重新下载。\n确定移除吗？")) return;
        try
        {
            var meta = SharedCyclesService.LoadMeta(_dataDir);
            var cycles = meta.TryGetPropertyValue("cycles", out var c) && c is JsonObject co ? co : null;
            if (cycles != null && cycles.ContainsKey(it.ServerId)) cycles.Remove(it.ServerId);
            SharedCyclesService.SaveMeta(_dataDir, meta);
            try { File.Delete(it.Info.Path); } catch { }
            // 移除已添加记录
            if (meta.TryGetPropertyValue("added", out var a) && a is JsonObject added
                && added.TryGetPropertyValue(SelectedClass.Cn, out var per) && per is JsonObject perObj
                && perObj.TryGetPropertyValue(it.AddedKey, out var ent) && ent is JsonObject entObj)
            {
                var lp = entObj.TryGetPropertyValue("local_path", out var lpv) && lpv is JsonValue lpv2 ? lpv2.GetValue<string>() : "";
                if (string.Equals(lp, it.Info.Path, StringComparison.OrdinalIgnoreCase)) perObj.Remove(it.AddedKey);
            }
            Log("已移除共享循环缓存：" + it.Name);
            Ui.Toast("已移除缓存：" + it.Name, "ok");
            LoadAllData();
        }
        catch (Exception ex) { Ui.Error("移除失败", ex.Message); }
    }

    /// <summary>By leewheel 20261231 从共享服务器拉取当前职业的共享循环到本机缓存（对齐 refresh_shared_from_server）。</summary>
    private async Task RefreshSharedFromServerAsync(bool silent)
    {
        if (SelectedClass == null) { if (!silent) Ui.Toast("先选一个职业", "warn"); return; }
        if (string.IsNullOrWhiteSpace(ShareUrl))
        {
            if (!silent) Ui.Info("拉取共享循环", "请先到「选项设置 → 共享服务器」填写服务器地址。");
            return;
        }
        await RunAsync("正在拉取共享循环", () =>
        {
            try
            {
                var remote = SharedCyclesService.ListCycles(ShareUrl, ShareToken, SelectedClass.Token);
                var cacheDir = SharedCyclesService.CacheDir(_dataDir, SelectedClass.Cn);
                Directory.CreateDirectory(cacheDir);
                var meta = SharedCyclesService.LoadMeta(_dataDir);
                if (!meta.TryGetPropertyValue("cycles", out var c) || c is not JsonObject cycles)
                    meta["cycles"] = cycles = new JsonObject();

                int added = 0, updated = 0, removed = 0, unchanged = 0;
                var remoteIds = new HashSet<string>();
                foreach (var item in remote)
                {
                    remoteIds.Add(item.Id);
                    // 未变判定：本地缓存条目的 sha/updated/公开性 一致则跳过下载
                    cycles.TryGetPropertyValue(item.Id, out var haveNode);
                    var have = haveNode is JsonObject;
                    var old = haveNode as JsonObject;
                    var same = have
                        && Str(old, "sha256") == item.Sha256 && item.Sha256.Length > 0
                        && Str(old, "updated_at") == item.Updated
                        && old.TryGetPropertyValue("source_public", out var opv) && opv is JsonValue opvv && opvv.GetValue<bool>() == item.SourcePublic
                        && File.Exists(Path.Combine(cacheDir, Str(old, "file")));
                    if (same) { unchanged++; continue; }

                    var contentObj = SharedCyclesService.GetCycle(ShareUrl, ShareToken, item.Id);
                    var sourcePublic = item.SourcePublic;
                    if (contentObj.TryGetPropertyValue("source_public", out var spv) && spv is JsonValue spvv && spvv.TryGetValue<bool>(out var spb))
                        sourcePublic = spb;
                    var safeName = SafeCacheFile(item.Name);
                    var file = safeName + (sourcePublic ? ".INI" : ".coacyc");
                    var outPath = Path.Combine(cacheDir, file);
                    if (sourcePublic)
                    {
                        var content = contentObj.TryGetPropertyValue("content", out var ctv) && ctv is JsonValue ctvv ? ctvv.GetValue<string>() : "";
                        if (string.IsNullOrEmpty(content)) throw new InvalidOperationException("共享循环「" + item.Name + "」服务器返回空内容");
                        System.IO.File.WriteAllText(outPath, content, new System.Text.UTF8Encoding(false));
                    }
                    else
                    {
                        var sealedB64 = contentObj.TryGetPropertyValue("sealed", out var slv) && slv is JsonValue slvv ? slvv.GetValue<string>() : "";
                        if (string.IsNullOrEmpty(sealedB64)) throw new InvalidOperationException("私有循环「" + item.Name + "」服务器未返回加密内容");
                        System.IO.File.WriteAllText(outPath, sealedB64 + Environment.NewLine, System.Text.Encoding.UTF8);
                    }
                    cycles[item.Id] = new JsonObject
                    {
                        ["server_id"] = item.Id,
                        ["name"] = item.Name,
                        ["file"] = file,
                        ["class_cn"] = SelectedClass.Cn,
                        ["class_token"] = item.ClassToken,
                        ["author"] = item.Author,
                        ["desc"] = item.Desc,
                        ["updated_at"] = item.Updated,
                        ["sha256"] = contentObj.TryGetPropertyValue("sha256", out var shv) && shv is JsonValue shvv ? shvv.GetValue<string>() : item.Sha256,
                        ["source_public"] = sourcePublic,
                    };
                    if (have) updated++; else added++;
                }

                // 服务器已下架的：删本机缓存与 meta 条目（只清服务器来源）
                var toRemove = new List<string>();
                foreach (var kv in cycles)
                {
                    var e = kv.Value as JsonObject;
                    if (e == null) continue;
                    var ecn = e.TryGetPropertyValue("class_cn", out var ecnv) && ecnv is JsonValue ecnv2 ? ecnv2.GetValue<string>() : "";
                    if (ecn != SelectedClass.Cn) continue;
                    if (!remoteIds.Contains(kv.Key))
                    {
                        var fn = e.TryGetPropertyValue("file", out var fnv) && fnv is JsonValue fnv2 ? fnv2.GetValue<string>() : "";
                        if (fn.Length > 0)
                        {
                            var fp = Path.Combine(cacheDir, fn);
                            if (fp.StartsWith(cacheDir, StringComparison.OrdinalIgnoreCase)) try { File.Delete(fp); } catch { }
                        }
                        toRemove.Add(kv.Key);
                        removed++;
                    }
                }
                foreach (var id in toRemove) cycles.Remove(id);
                SharedCyclesService.SaveMeta(_dataDir, meta);

                LoadAllData();
                var summary = $"共享服务器：新增 {added}，更新 {updated}，下架移除 {removed}，未变 {unchanged}";
                Log(summary);
                if (!silent) Ui.Toast(summary, "ok");
            }
            catch (Exception ex)
            {
                Log("拉取共享循环失败：" + ex.Message);
                if (!silent) Ui.ErrorPlain("拉取共享循环失败", ex.Message);
            }
            return Task.CompletedTask;
        });
    }

    private static string Str(JsonObject o, string key)
        => o != null && o.TryGetPropertyValue(key, out var v) && v is JsonValue vv ? (vv.GetValue<string>() ?? "") : "";

    private static string SafeCacheFile(string s)
    {
        foreach (var ch in "\\/:*?\"<>|") s = (s ?? "").Replace(ch, '_');
        s = (s ?? "").Trim();
        return s.Length == 0 ? "cycle" : s;
    }

    private void SetKeys()
    {
        //By leewheel 20261230 键位设置窗口（对齐原版 do_show_keys）：启用/禁用步骤（持久化+立即生效）、
        //  每条循环的单发/连发触发键、实际/期望键位显示与双击修改（写 CoAKeyData.lua）。
        if (SelectedClass == null) { Ui.Toast("先选一个职业", "warn"); return; }
        var c = EffectiveCycle;
        if (c == null) { Ui.Toast("先选一条循环", "warn"); return; }
        var path = SelectedMyCycle?.Path
            ?? (!string.IsNullOrEmpty(c.Info.Path) && File.Exists(c.Info.Path) ? c.Info.Path : _keyset?.FindCycleFile(_dataDir, c.Info));
        if (path == null || !File.Exists(path)) { Ui.Toast("找不到循环文件", "warn"); return; }

        var ctx = new KeySettingsContext
        {
            ClassCn = SelectedClass.Cn,
            ClassToken = SelectedClass.Token,
            ClassIndex = SelectedClass.Index,
            CycleName = SelectedMyCycle?.Name ?? SelectedSharedCycle?.Name ?? c.Info.Name,
            CyclePath = path,
            DataDir = _dataDir,
            ClientDir = ClientDir,
            Keyset = _keyset,
            Names = _keyset?.Names ?? new Dictionary<string, List<int>>(),
            Cfg = _cfg,
            SaveCfg = () =>
            {
                try { App.SettingsStore.Save(_cfg); }
                catch (Exception ex) { Log("保存设置失败：" + ex.Message); }
            },
            Prompt = (t, l, i) => Ui.Prompt(t, l, i),
            OnDisabledChanged = set => _runner?.SetDisabled(set),
            Log = m => Log(m),
            OriginLabel = SelectedMyCycle != null ? "我的循环" : "内置脚本：可设置键位/勾选步骤，编辑会另存为我的循环",
        };
        var win = new Views.KeySettingsWindow(System.Windows.Application.Current?.MainWindow, ctx);
        win.ShowDialog();
        ApplyHotkeys();
        OnPropertyChanged(nameof(BottomLeftText));
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(Connected));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(Running));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(BottomLeftText));
        OnPropertyChanged(nameof(BottomRightText));
    }
}