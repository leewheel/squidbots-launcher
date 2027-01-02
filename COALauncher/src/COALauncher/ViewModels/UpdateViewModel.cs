//By leewheel 20261224 更新页（全面对齐原版 release:check / release:apply / release:applyAll / release:localZip /
//  release:forceRemote / release:rollback / launcher:check / launcher:install）：
//  · 只认启动器 exe 同级 Server 目录这一棵树（相对路径，绝不串别的绝对目录）；
//  · 版本清单认 GitHub 官方，下载通道并发测速择优（GitHub / HuggingFace 国内镜像 / 反代），统一按官方 SHA256 强校验；
//  · 检查更新（整合包）与检测启动器更新职责分开，不重复；强制重装到指定版本真实可用；回滚真实恢复并撤销更新记录。
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

public sealed class UpdateViewModel : PageViewModel
{
    private ReleaseStatus _status;
    private CancellationTokenSource _runCts;
    private readonly MainViewModel _main;

    public UpdateViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        CheckCommand = new AsyncCommand(() => CheckAsync(false), () => !IsBusy, ex => Ui.Error("检查更新失败", ex.Message));
        InstallCommand = new AsyncCommand(InstallAsync, () => Pending.Count > 0 && !IsBusy && App.Update.HasServer, ex => Ui.Error("安装更新失败", ex.Message));
        InstallOneCommand = new AsyncCommand(o => InstallOneAsync(o as ReleaseInfo), o => o is ReleaseInfo && !IsBusy && App.Update.HasServer, ex => Ui.Error("安装更新失败", ex.Message));
        InstallZipCommand = new AsyncCommand(InstallZipAsync, () => !IsBusy && App.Update.HasServer, ex => Ui.Error("安装更新包失败", ex.Message));
        //By leewheel 20261227 手动补导数据库 SQL + 查看逐条 OK/FAIL 日志入口
        ImportSqlCommand = new AsyncCommand(ImportSqlAsync, () => !IsBusy && App.Update.HasServer, ex => Ui.Error("数据库 SQL 执行失败", ex.Message));
        OpenSqlLogCommand = new RelayCommand(OpenSqlLog);
        RollbackCommand = new AsyncCommand(RollbackAsync, () => SelectedBackup != null && !IsBusy, ex => Ui.Error("回滚失败", ex.Message));
        ForceInstallCommand = new AsyncCommand(ForceInstallAsync, () => SelectedForce != null && !IsBusy && App.Update.HasServer, ex => Ui.Error("强制更新失败", ex.Message));
        ForceNowCommand = new AsyncCommand(ForceNowAsync, () => !IsBusy && App.Update.HasServer && HasForce, ex => Ui.Error("强制更新失败", ex.Message));
        CancelRunCommand = new RelayCommand(() => _runCts?.Cancel(), () => IsBusy);
        OpenBackupFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Update.BackupRoot));
        OpenReleasePageCommand = new RelayCommand(() => OpenUrl(DisplayRelease is { HtmlUrl.Length: > 0 } r ? r.HtmlUrl : "https://github.com/leewheel/azerothcore-wotlk-coa/releases"));
        OpenHistoryCommand = new RelayCommand(() => Ui.OpenFolder(App.Update.StateDir));
        OpenDownloadFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Update.DownloadCacheRoot));
        //By leewheel 20261228 更新说明一键复制，方便玩家把更新文档发给别人或留存
        CopyNotesCommand = new RelayCommand(CopyNotes, () => CanCopyNotes);
        //By leewheel 20270102 12.27 底包缺失时的百度网盘轻提示操作
        OpenBasePackageBaiduCommand = new RelayCommand(() => OpenUrl(BasePackageBaiduUrl), () => HasBasePackageHint);
        CopyBasePackageLinkCommand = new RelayCommand(CopyBasePackageLink, () => HasBasePackageHint);
        //End By leewheel

        //By leewheel 20261224 启动器自更新：检查（launcher:check）与执行换手（launcher:install）
        CheckLauncherCommand = new AsyncCommand(() => AutoCheckLauncherAsync(true), () => !LauncherBusy && !IsBusy, ex => Ui.Error("检测启动器更新失败", ex.Message));
        InstallLauncherCommand = new AsyncCommand(InstallLauncherAsync, () => !LauncherBusy && !IsBusy, ex => Ui.Error("更新启动器失败", ex.Message));
        //By leewheel 20261227 自更新进度遮罩里的取消按钮（只取消正在进行的下载/校验，未进入换手前安全）
        //By leewheel 20261227 只有真正在安装时才允许取消；仅检测更新（LauncherBusy）不显示遮罩也不给取消
        CancelLauncherCommand = new RelayCommand(() => _runCts?.Cancel(), () => LauncherInstalling);
        //End By leewheel

        LoadLocal();
        _ = CheckAsync(true);
        //By leewheel 20261227 启动器自更新检测不再只靠本构造函数：由主窗口启动 1.5 秒后调用 AutoCheckLauncherAsync 并每 30 分钟复查；
        // 打开更新页时也会按 60 秒节流补查，避免两次并发请求互相把 LauncherBusy 顶掉
    }

    private DateTime _lastLauncherCheckAt = DateTime.MinValue;

    //By leewheel 20261227 启动器自更新自动检测统一入口：带 60 秒节流；查到新版通知主界面显示顶部提示条
    public async Task AutoCheckLauncherAsync(bool force = false)
    {
        if (LauncherBusy) return;
        if (!force && (DateTime.UtcNow - _lastLauncherCheckAt).TotalSeconds < 60) return;
        _lastLauncherCheckAt = DateTime.UtcNow;
        await CheckLauncherAsync();
        if (_launcherInfo != null && _launcherInfo.IsNewer) _main?.NotifyLauncherUpdate(_launcherInfo);
    }
    //End By leewheel

    // ---------------------------------------------------------------- 启动器自更新
    private LauncherUpdateInfo _launcherInfo;
    public LauncherUpdateInfo LauncherInfo => _launcherInfo;

    private string _launcherState = "正在自动检测启动器版本…";
    public string LauncherState { get => _launcherState; private set { if (Set(ref _launcherState, value)) OnPropertyChanged(nameof(LauncherState)); } }

    private string _launcherButtonText = "下载并更新启动器";
    public string LauncherButtonText { get => _launcherButtonText; private set { if (Set(ref _launcherButtonText, value)) OnPropertyChanged(nameof(LauncherButtonText)); } }

    private bool _launcherBusy;
    public bool LauncherBusy { get => _launcherBusy; private set { if (Set(ref _launcherBusy, value)) { OnPropertyChanged(nameof(LauncherBusy)); CommandManager.InvalidateRequerySuggested(); } } }

    //By leewheel 20261227 自更新透明过程：进度条数值（0~100）+ 逐步过程日志（最新的在最上方）+ 取消命令
    private double _launcherProgress;
    public double LauncherProgress { get => _launcherProgress; private set => Set(ref _launcherProgress, value); }

    //By leewheel 20261227 是否正在「安装」启动器更新（遮罩/进度条/取消按钮只绑定这个布尔；
    //  自动检测更新只置 LauncherBusy，不应弹出「正在更新启动器」大遮罩挡住更新页）
    private bool _launcherInstalling;
    public bool LauncherInstalling
    {
        get => _launcherInstalling;
        private set { if (Set(ref _launcherInstalling, value)) { OnPropertyChanged(nameof(LauncherInstalling)); CommandManager.InvalidateRequerySuggested(); } }
    }
    //End By leewheel
    public ObservableCollection<string> LauncherLog { get; } = new();
    public ICommand CancelLauncherCommand { get; }

    private void AddLauncherLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        // 逐行记时（多行文本按行拆开，避免日志框里挤成一团）
        foreach (var raw in line.Split('\n'))
        {
            var text = raw.Trim();
            if (text.Length == 0) continue;
            LauncherLog.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        }
        while (LauncherLog.Count > 80) LauncherLog.RemoveAt(LauncherLog.Count - 1);
    }
    //End By leewheel

    public string LauncherCurrentVersion => App.LauncherUpdate != null ? LauncherUpdateService.CurrentVersion() : "1.0.0";
    public string LauncherRemoteText => _launcherInfo == null || !_launcherInfo.FoundRelease ? "" : $"{_launcherInfo.Version}（{_launcherInfo.AssetName} · {_launcherInfo.SizeText}）";

    public ICommand CheckLauncherCommand { get; }
    public ICommand InstallLauncherCommand { get; }

    private async Task CheckLauncherAsync()
    {
        if (LauncherBusy) return;
        LauncherBusy = true;
        LauncherState = "正在从 GitHub 官方渠道直连检测启动器更新…";
        try
        {
            _launcherInfo = await App.LauncherUpdate.CheckAsync();
            OnPropertyChanged(nameof(LauncherInfo));
            OnPropertyChanged(nameof(LauncherRemoteText));
            if (!string.IsNullOrEmpty(_launcherInfo.Error))
            {
                LauncherState = _launcherInfo.Error;
                LauncherButtonText = "重试检测后再安装";
            }
            else if (_launcherInfo.IsNewer)
            {
                LauncherState = $"发现新版启动器：{LauncherRemoteText}。本机版本 {_launcherInfo.CurrentVersion}。\n点下方按钮会从 GitHub 官方直链下载，校验大小、SHA256 与程序头后由官方更新器换手并自动重启。";
                LauncherButtonText = $"下载并更新启动器到 { _launcherInfo.Version }";
            }
            else
            {
                LauncherState = $"启动器已是最新版本：本机 {_launcherInfo.CurrentVersion}，线上最新 {_launcherInfo.Version}（{_launcherInfo.SizeText}）。\n若当前启动器文件损坏或想换为线上发布包，也可点下方按钮重新安装线上版本。";
                LauncherButtonText = "重新安装线上启动器版本";
            }

            var runningExe = System.IO.Path.GetFileName(Environment.ProcessPath ?? "");
            if (_launcherInfo.FoundRelease && !_launcherInfo.AssetName.Equals(runningExe, StringComparison.OrdinalIgnoreCase)
                && runningExe.StartsWith("COALauncher", StringComparison.OrdinalIgnoreCase))
            {
                LauncherState += $"\n提示：线上该渠道发布的是官方包「{_launcherInfo.AssetName}」，执行换手会替换当前启动器文件并重启为该发布程序。";
            }
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception ex)
        {
            //By leewheel 20261227 自动检测异常不再向上冒泡成未观察任务异常，只在启动器更新区显示失败原因并记日志
            _launcherInfo = _launcherInfo ?? new LauncherUpdateInfo { CurrentVersion = LauncherCurrentVersion, Error = ex.Message };
            LauncherState = "检测启动器更新失败：" + ex.Message;
            LauncherButtonText = "重试检测后再安装";
            App.Log.Warn("检测启动器更新异常：" + ex.Message);
        }
        finally { LauncherBusy = false; }
    }

    //By leewheel 20261227 顶部提示条「立即更新」入口：确认后直接在顶部执行启动器更新，不切换到更新页
    public Task ConfirmAndInstallLauncherAsync() => InstallLauncherAsync();
    //End By leewheel

    private async Task InstallLauncherAsync()
    {
        if (_launcherInfo == null || !_launcherInfo.FoundRelease)
        {
            await CheckLauncherAsync();
            if (_launcherInfo == null || !_launcherInfo.FoundRelease) { Ui.Error("无法更新启动器", _launcherInfo?.Error ?? "还没查到线上启动器版本。"); return; }
        }

        // 对齐原版 gate()：装服务端更新包/强制更新有新版启动器时提示；启动器更新本身若本机比线上还新，明确提示目标版本
        var msg = _launcherInfo.IsNewer
            ? $"将把启动器更新到 {_launcherInfo.Version}（{_launcherInfo.AssetName}，{_launcherInfo.SizeText}）。\n下载后校验 SHA256，再由更新程序替换当前启动器并自动重启。\n\n注意：如果世界服正在运行，会被拦下并提示先停服，以保护正在打的游戏进度。继续？"
            : $"本机版本 {_launcherInfo.CurrentVersion} 已不低于线上版本 {_launcherInfo.Version}。\n确定要把线上发布的「{_launcherInfo.AssetName}」（{_launcherInfo.SizeText}）重新安装到当前启动器位置并重启吗？";
        if (!Ui.Confirm("更新启动器", msg)) return;

        LauncherBusy = true;
        LauncherInstalling = true;
        LauncherProgress = 0;
        LauncherLog.Clear();
        AddLauncherLog($"开始更新启动器：{_launcherInfo.CurrentVersion} → {_launcherInfo.Version}（{_launcherInfo.AssetName}，{_launcherInfo.SizeText}）");
        _runCts = new CancellationTokenSource();
        var progress = new Progress<(string stage, double percent)>(p =>
        {
            LauncherState = $"{p.stage}（{p.percent:0}%）";
            if (p.percent >= 0 && p.percent <= 100) LauncherProgress = p.percent;
        });
        //By leewheel 20261227 自更新全程跑后台线程 + 逐步日志回调：下载/哈希/文件搬运不再卡死 UI（原版在 UI 上下文连续读流 + 同步 SHA256 导致未响应）
        var logProgress = new Progress<string>(line => AddLauncherLog(line));
        try
        {
            var info = _launcherInfo;
            var token = _runCts.Token;
            var message = await Task.Run(() => App.LauncherUpdate.InstallAsync(info, progress, token, logProgress));
            LauncherProgress = 100;
            LauncherState = message;
            AddLauncherLog("已交给更新器：本窗口即将关闭，新版本会自动打开并清理旧版残留文件");
            Ui.Toast("新启动器已就绪，正在换手重启…", "ok");
            await Task.Delay(1200);
            if (System.Windows.Application.Current.MainWindow is MainWindow mw) mw.ExitForSelfUpdate();
            else Environment.Exit(0);
        }
        catch (OperationCanceledException)
        {
            LauncherState = "已取消更新启动器：未替换当前启动器，已下载的部分保留在缓存里，下次可断点续传。";
            AddLauncherLog("用户取消更新：未修改当前启动器文件");
        }
        catch (Exception ex)
        {
            LauncherState = "更新启动器失败：" + ex.Message;
            AddLauncherLog("更新失败：" + ex.Message);
            Ui.Error("更新启动器失败", ex.Message);
        }
        finally
        {
            LauncherInstalling = false;
            LauncherBusy = false;
            //End By leewheel
        }
    }

    // ---------------------------------------------------------------- 集合与命令
    public string PendingButtonText => $"开始更新（装全部 {Pending.Count} 个待装包）";
    public string ForceButtonText => SelectedForce != null ? $"重装到 {SelectedForce.Version}" : "先选择要装到的版本";

    public ObservableCollection<ReleaseInfo> Pending { get; } = new();
    public ObservableCollection<ReleaseInfo> Releases { get; } = new();
    public ObservableCollection<UpdateHistoryEntry> History { get; } = new();
    public ObservableCollection<UpdateBackupInfo> Backups { get; } = new();

    public ICommand CheckCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand InstallOneCommand { get; }
    public ICommand InstallZipCommand { get; }
    public ICommand RollbackCommand { get; }
    public ICommand ForceInstallCommand { get; }
    public ICommand ForceNowCommand { get; }
    public ICommand CancelRunCommand { get; }

    public ObservableCollection<ReleaseInfo> ForceOptions { get; } = new();
    private ReleaseInfo _selectedForce;
    public ReleaseInfo SelectedForce
    {
        get => _selectedForce;
        set { if (Set(ref _selectedForce, value)) { OnPropertyChanged(nameof(ForceButtonText)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public ICommand OpenBackupFolderCommand { get; }
    public ICommand OpenReleasePageCommand { get; }
    public ICommand OpenHistoryCommand { get; }
    public ICommand OpenDownloadFolderCommand { get; }
    //By leewheel 20261228 更新说明一键复制命令
    public ICommand CopyNotesCommand { get; }
    public ICommand OpenBasePackageBaiduCommand { get; }
    public ICommand CopyBasePackageLinkCommand { get; }
    //End By leewheel

    // ---------------------------------------------------------------- 版本信息
    private string _currentVersion = "未标注";
    public string CurrentVersion { get => _currentVersion; private set => Set(ref _currentVersion, value); }

    private string _currentDate = "";
    public string CurrentDate { get => _currentDate; private set { if (Set(ref _currentDate, value)) Raise(nameof(CurrentDateText)); } }
    public string CurrentDateText => string.IsNullOrWhiteSpace(CurrentDate) ? "" : $"({CurrentDate})";

    //By leewheel 20261227 当前实际版本的来源说明（悬停提示与判定依据都用到）
    private string _versionSource = "";
    public string VersionSource { get => _versionSource; private set => Set(ref _versionSource, value); }

    private string _coreText = "";
    public string CoreText { get => _coreText; private set { if (Set(ref _coreText, value)) Raise(nameof(CoreSummary)); } }

    private string _botsText = "";
    public string BotsText { get => _botsText; private set { if (Set(ref _botsText, value)) Raise(nameof(CoreSummary)); } }

    //By leewheel 20261227 版本卡「核心」一行合并显示，交给单个 TextBlock 省略裁剪，长文本不再与上一行重叠
    public string CoreSummary => string.IsNullOrWhiteSpace(CoreText) ? BotsText
        : (string.IsNullOrWhiteSpace(BotsText) ? CoreText : $"{CoreText}  ·  {BotsText}");

    private ReleaseInfo _latest;
    public ReleaseInfo Latest { get => _latest; private set { if (Set(ref _latest, value)) { Raise(nameof(LatestVersion)); Raise(nameof(LatestDate)); Raise(nameof(LatestDateText)); Raise(nameof(Notes)); Raise(nameof(CanCopyNotes)); } } }

    // 选中某个发布版本时下方「更新说明」显示该版本的说明（原版点列表任意版本可看它的说明），未选中显示最新版
    private ReleaseInfo _selectedRelease;
    public ReleaseInfo SelectedRelease
    {
        get => _selectedRelease;
        set { if (Set(ref _selectedRelease, value)) { Raise(nameof(DisplayRelease)); Raise(nameof(NotesTitle)); Raise(nameof(Notes)); Raise(nameof(CanCopyNotes)); } }
    }
    public ReleaseInfo DisplayRelease => SelectedRelease ?? Latest;
    public string NotesTitle => DisplayRelease == null ? "更新说明" : $"更新说明 · {DisplayRelease.Version}";

    public string LatestVersion => Latest?.Version ?? "—";
    public string LatestDate => Latest?.DateText ?? "";
    public string LatestDateText => string.IsNullOrWhiteSpace(LatestDate) ? "" : $"({LatestDate})";
    public string Notes => string.IsNullOrWhiteSpace(DisplayRelease?.Notes) ? "（这个版本没有写更新说明）" : ReleaseUpdate.PlainNotes(DisplayRelease.Notes);
    //By leewheel 20261228 只有当前展示的版本真有更新说明时才允许一键复制，避免复制占位提示
    public bool CanCopyNotes => !string.IsNullOrWhiteSpace(DisplayRelease?.Notes);

    private void CopyNotes()
    {
        if (!CanCopyNotes) return;
        try
        {
            System.Windows.Clipboard.SetText(Notes);
            Ui.Toast("更新说明已复制到剪贴板，可以直接粘贴。", "ok");
        }
        catch (Exception ex)
        {
            Ui.Toast("复制到剪贴板失败：" + ex.Message, "warn");
        }
    }
    //End By leewheel

    private string _statusText = "正在检查更新…";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

    private string _basisText = "";
    public string BasisText { get => _basisText; private set => Set(ref _basisText, value); }

    private string _targetDirText = "";
    public string TargetDirText { get => _targetDirText; private set => Set(ref _targetDirText, value); }

    private bool _upToDate;
    public bool UpToDate { get => _upToDate; private set => Set(ref _upToDate, value); }

    private string _error = "";
    public string Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    private string _basePackageHint = "";
    public string BasePackageHint { get => _basePackageHint; private set { if (Set(ref _basePackageHint, value)) Raise(nameof(HasBasePackageHint)); } }
    public string BasePackageBaiduUrl { get; private set; } = "";
    public bool HasBasePackageHint => !string.IsNullOrWhiteSpace(BasePackageHint);

    private string _forceReason = "";
    public string ForceReason { get => _forceReason; private set { if (Set(ref _forceReason, value)) Raise(nameof(HasForce)); } }
    public bool HasForce => !string.IsNullOrWhiteSpace(ForceReason);

    private string _forceMinVersion = "";
    public string ForceMinVersion { get => _forceMinVersion; private set => Set(ref _forceMinVersion, value); }

    public bool HasServerDir => App.Update.HasServer;
    public string ForceMinText => $"最低要求版本：{ForceMinVersion}";

    private string _stage = "";
    public string Stage { get => _stage; private set => Set(ref _stage, value); }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    private bool _showProgress;
    public bool ShowProgress { get => _showProgress; private set => Set(ref _showProgress, value); }

    public string PendingCountText => Pending.Count == 0 ? "没有待安装的更新包（下方也可从最近发布里单装某一版）" : $"{Pending.Count} 个更新包待安装（按发布顺序，旧 → 新）";

    private UpdateBackupInfo _selectedBackup;
    public UpdateBackupInfo SelectedBackup
    {
        get => _selectedBackup;
        set { if (Set(ref _selectedBackup, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    //By leewheel 20261226 本地备份/历史枚举移后台线程（老备份目录无 rollback.json 时要递归数几万文件，原来同步卡 UI），
    // 读取结果回到 UI 线程一次性写入集合。
    public async Task RefreshLocalAsync()
    {
        var data = await Task.Run(() =>
        {
            var repack = App.Update.ReadRepack();
            var history = App.Update.ReadHistory().AsEnumerable().Reverse().Take(30).ToList();
            List<UpdateBackupInfo> backups;
            try { backups = App.Update.Backups(); } catch { backups = new List<UpdateBackupInfo>(); }
            return (repack, history, backups, App.Update.HasServer, App.Update.ServerTarget);
        });
        ApplyLocal(data.repack, data.history, data.backups, data.Item4, data.Item5);
    }

    private void ApplyLocal(Services.RepackRelease repack, List<UpdateHistoryEntry> history, List<UpdateBackupInfo> backups, bool hasServer, string serverTarget)
    {
        ApplyRepackDisplay(repack);
        TargetDirText = hasServer ? serverTarget : "未找到模拟器（请放在整合包根目录，同级应有 Server 文件夹）";
        History.Clear();
        foreach (var item in history) History.Add(item);
        Backups.Clear();
        foreach (var item in backups) Backups.Add(item);
    }

    //By leewheel 20261227 当前版本/日期/来源统一从 RepackRelease 应用（本地刷新与检查更新后都走这里，避免检查完仍显示旧值）
    private void ApplyRepackDisplay(RepackRelease repack)
    {
        CurrentVersion = repack.CurrentText;
        CurrentDate = repack.DateText;
        VersionSource = repack.VersionSource ?? "";
        CoreText = string.IsNullOrWhiteSpace(repack.Core) ? (string.IsNullOrWhiteSpace(repack.CoreVersion) ? "" : repack.CoreVersion) : repack.Core;
    }
    //End By leewheel

    private void LoadLocal()
    {
        var repack = App.Update.ReadRepack();
        ApplyRepackDisplay(repack);
        TargetDirText = App.Update.HasServer ? App.Update.ServerTarget : "未找到模拟器（请放在整合包根目录，同级应有 Server 文件夹）";
        LoadHistory();
        LoadBackups();
    }

    private void LoadHistory()
    {
        History.Clear();
        foreach (var item in App.Update.ReadHistory().AsEnumerable().Reverse().Take(30))
            History.Add(item);
    }

    private void LoadBackups()
    {
        Backups.Clear();
        try { foreach (var item in App.Update.Backups()) Backups.Add(item); }
        catch { }
    }

    //By leewheel 20261224 切到更新页自动直连检查一次（离线/报错只显示在页面状态框，不弹窗打扰）
    //By leewheel 20261226 自动检查加 60 秒节流：来回切更新页不再每次都打 GitHub API + 强制策略，手动点「检查更新」不受限
    private DateTime _lastAutoCheckAt = DateTime.MinValue;

    public void AutoCheckOnOpen()
    {
        if (IsBusy || (DateTime.UtcNow - _lastAutoCheckAt).TotalSeconds < 60) return;
        _lastAutoCheckAt = DateTime.UtcNow;
        _ = CheckAsync(true);
    }
    //End By leewheel

    private async Task CheckAsync(bool silent)
    {
        if (IsBusy) return;
        if (silent) _lastAutoCheckAt = DateTime.UtcNow;
        IsBusy = true;
        if (!silent) StatusText = "正在从 GitHub 官方直连检查更新…";
        Error = "";
        BasePackageHint = "";
        BasePackageBaiduUrl = "";
        try
        {
            _status = await App.Update.CheckAsync();
            ApplyRepackDisplay(_status.Repack);
            Latest = _status.Latest;
            SelectedRelease = null;
            BotsText = string.IsNullOrWhiteSpace(_status.BotsVersion) ? "" : "机器人 v" + _status.BotsVersion;
            Pending.Clear();
            foreach (var item in _status.Pending) Pending.Add(item);
            Releases.Clear();
            foreach (var item in _status.Releases) Releases.Add(item);
            ForceOptions.Clear();
            foreach (var item in _status.Releases.Where(r => (r.AssetName ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) ForceOptions.Add(item);
            if (SelectedForce == null || !ForceOptions.Any(f => f.Version == SelectedForce.Version)) SelectedForce = ForceOptions.FirstOrDefault();
            LoadHistory();
            UpToDate = _status.UpToDate;
            ForceReason = _status.ForceReason;
            ForceMinVersion = _status.ForceMinVersion;
            Raise(nameof(ForceMinText));
            BasisText = string.IsNullOrWhiteSpace(_status.BasisText)
                ? (_status.Error.Length > 0 ? "检查失败原因：" + _status.Error : "")
                : _status.BasisText + "\n（模拟器目录：" + TargetDirText + "）";
            StatusText = _status.BasePackageHint.Length > 0
                ? "12.27 基础大包尚未安装，可按下方提示从百度网盘下载。"
                : (_status.Error.Length > 0
                    ? _status.Error
                    : (_status.Pending.Count == 0 ? "已经是最新版本。" : $"发现 {_status.Pending.Count} 个更新包待安装。"));
            Error = _status.Error;
            BasePackageHint = _status.BasePackageHint;
            BasePackageBaiduUrl = _status.BasePackageBaiduUrl;
            Raise(nameof(PendingCountText));
            Raise(nameof(PendingButtonText));
            CommandManager.InvalidateRequerySuggested();
            if (_main != null) _ = _main.CheckForcePolicyAsync();
        }
        catch (Exception ex)
        {
            StatusText = "检查更新失败：" + ex.Message;
            Error = ex.Message;
            if (!silent) throw;
        }
        finally { IsBusy = false; }
    }

    //By leewheel 20261224 原版 assertLauncherFresh：检测到线上有新版启动器时先提示（老大选「先更新启动器」就切去装启动器）
    private async Task<bool> EnsureLauncherFreshBeforePackAsync()
    {
        try
        {
            var info = await App.LauncherUpdate.CheckAsync();
            if (!info.FoundRelease || !info.IsNewer) return true;
            //By leewheel 20261228 实弹：旧启动器存在「未装 12.27 大包却放行装 12.28」与「包裹目录错拷 Server\server」缺陷，
            // 绝不能再让玩家点「否仍继续」绕过启动器修复。改为强制二选一：先升级启动器（本次不装更新包），或暂不安装。
            var r = System.Windows.MessageBox.Show(
                $"检测到线上已发布新版启动器 {info.Version}（当前本机 {info.CurrentVersion}）。\n" +
                "旧版启动器缺少基础大包强制门禁与最新目录识别修复，直接安装更新包容易漏装/错拷文件。\n\n" +
                "· 「是」：先更新启动器（启动器更新后请重新点击安装更新包）\n" +
                "· 「否」：暂不安装更新包",
                "需要先更新启动器", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
            if (r == System.Windows.MessageBoxResult.Yes)
            {
                await CheckLauncherAsync();
                await InstallLauncherAsync();
            }
            return false;
        }
        catch { return true; }   // 离线查不到启动器版本时不阻塞更新
    }

    private async Task<bool> RunInstallQueueAsync(List<ReleaseInfo> queue, string title)
    {
        if (queue.Count == 0) return false;
        if (!await EnsureLauncherFreshBeforePackAsync()) return false;
        IsBusy = true;
        ShowProgress = true;
        Progress = 0;
        _runCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(string message, double percent)>(p => { Stage = p.message; Progress = p.percent; });
            StatusText = $"正在安装 {title}…";
            //By leewheel 20261227 解压/备份/覆盖是 CPU+磁盘密集型同步操作，必须丢到线程池，
            // 否则 UI 线程被阻塞：窗口卡死、进度条停在 5% 不动、连取消按钮都点不了
            var message = await Task.Run(() => App.Update.InstallQueueAsync(queue, progress, _runCts.Token), _runCts.Token);
            StatusText = message;
            Stage = "安装完成";
            Progress = 100;
            Ui.Info("更新完成", message);
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消本次更新（已装完的包保留记录，未装完的下次继续）。";
            Stage = "已取消";
            return false;
        }
        finally
        {
            ShowProgress = false;
            Stage = "";
            IsBusy = false;
            LoadLocal();
            await CheckAsync(true);
        }
    }

    private async Task InstallAsync()
    {
        if (Pending.Count == 0) return;
        var queue = Pending.ToList();
        var total = queue.Sum(r => r.AssetSize);
        if (!Ui.Confirm("安装更新",
            $"目标模拟器目录（只装这里）：\n{App.Update.ServerTarget}\n\n将按顺序安装 {queue.Count} 个更新包（共约 {total / 1048576.0:0} MB）：\n"
            + string.Join("\n", queue.Take(12).Select(r => "· " + r.Version + "（" + r.SizeText + "）")) + (queue.Count > 12 ? $"\n…等共 {queue.Count} 个" : "")
            + $"\n\n每个包含 SQL 的包都会自动导入数据库并核对表结构（失败立即中止、不记成功）；旧文件会逐份备份到：{App.Update.BackupRoot}\n继续？")) return;
        await RunInstallQueueAsync(queue, $"{queue.Count} 个更新包");
    }

    private async Task InstallOneAsync(ReleaseInfo one)
    {
        if (one == null) return;
        var baseOk = App.Update.HasBasePackageVerified();
        var baseNotice = (!baseOk && !ReleaseUpdate.IsBasePackage(one))
            ? "\n\n【重要】未检测到 12.27 基础大包完整安装凭据：启动器将先安装 12.27，再自动安装当日累计全量包。"
            : (ReleaseUpdate.IsBasePackage(one)
                ? "\n\n【注意】这是 12.27 基础大包修复重装：完成后当日累计全量包需要重新安装。"
                : "\n\n当日包是累计全量包，只需安装这一份；若同日多次发布，会按完整版本时间、SHA256 与资产更新时间准确判断。");
        if (!Ui.Confirm("安装所选版本", $"目标模拟器目录：{App.Update.ServerTarget}\n\n将安装版本：\n· {one.Version}\n  资产：{one.AssetName}（{one.SizeText}）{baseNotice}\n继续？")) return;
        await RunInstallQueueAsync(new List<ReleaseInfo> { one }, one.Version);
    }

    private async Task ForceInstallAsync()
    {
        var target = SelectedForce;
        if (target == null) { Ui.Info("先选一版", "先在「修复重装」里选一个要重装到的目标版本。"); return; }
        await RunForceToAsync(target, false);
    }

    //By leewheel 20261224 强制更新横幅「立即更新」：有待装就装待装队列；无待装（例如重打包同名）就强制重装线上最新版
    private async Task ForceNowAsync()
    {
        if (Pending.Count > 0)
        {
            await InstallAsync();
            return;
        }
        var target = Latest ?? ForceOptions.FirstOrDefault();
        if (target == null) { await CheckAsync(false); target = Latest ?? ForceOptions.FirstOrDefault(); }
        if (target == null) { Ui.Error("强制更新失败", "GitHub 上暂时没有可下载的正式版 zip 更新包。"); return; }
        await RunForceToAsync(target, true);
    }

    private async Task RunForceToAsync(ReleaseInfo target, bool forceOnlyTargetWhenFull)
    {
        // queueUpTo：点名目标版本时把该版本之前未装的补丁一起按旧→新补齐，目标一定重装；不点名（装最新）时认累积包
        var queue = App.Update.BuildForceQueue(_status?.Releases ?? new List<ReleaseInfo>(), forceOnlyTargetWhenFull && target.Version == Latest?.Version ? "" : target.Version);
        if (queue.Count == 0) queue = new List<ReleaseInfo> { target };
        var total = queue.Sum(r => r.AssetSize);
        if (!Ui.Confirm("重装到 " + target.Version,
            $"目标模拟器目录（只装这里）：{App.Update.ServerTarget}\n\n将从 GitHub 官方直连重新下载 {queue.Count} 个包（共约 {total / 1048576.0:0} MB），按顺序覆盖到 {target.Version}：\n"
            + string.Join("\n", queue.Take(10).Select(r => "· " + r.Version)) + "\n\n"
            + $"· 目标版本即使历史里记着装过也一定重装（专治文件坏了 / 重打包）\n· 旧文件逐个备份到：{App.Update.BackupRoot}\n\n继续？")) return;
        await RunInstallQueueAsync(queue, "重装到 " + target.Version);
    }

    private async Task InstallZipAsync()
    {
        var file = Ui.PickFile("选择本地更新包（zip）", "更新包 (*.zip)|*.zip|所有文件 (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(file)) return;
        if (!Ui.Confirm("安装本地更新包", $"会把：\n{file}\n\n里面的服务端/客户端文件覆盖到：\n{App.Update.ServerTarget}\n并自动导入包内 server\\SQL 下的数据库脚本（已导入过的自动跳过）。\n（旧文件先逐份备份到 Backups\\releases，可回滚）。继续？")) return;
        IsBusy = true;
        ShowProgress = true;
        _runCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(string message, double percent)>(p => { Stage = p.message; Progress = p.percent; });
            StatusText = "正在安装本地更新包…";
            //By leewheel 20261227 同上：本地 zip 解压与 1.6GB 文件覆盖全部走后台线程，UI 保持可响应
            var message = await Task.Run(() => App.Update.InstallZipAsync(file, progress, _runCts.Token), _runCts.Token);
            StatusText = message;
            Ui.Info("安装完成", message);
        }
        catch (Exception ex)
        {
            StatusText = "安装本地更新包失败：" + ex.Message;
            Ui.Error("安装本地更新包失败", ex.Message);
        }
        finally
        {
            ShowProgress = false;
            Stage = "";
            IsBusy = false;
            LoadLocal();
            await CheckAsync(true);
        }
    }

    //By leewheel 20261227 补导数据库 SQL：旧版 WPF 只把 SQL 拷到 Server\SQL 没导库，这里支持一键补导该目录、更新包 zip 或 SQL 目录
    public ICommand ImportSqlCommand { get; }
    public ICommand OpenSqlLogCommand { get; }

    private async Task ImportSqlAsync()
    {
        var serverSqlDir = System.IO.Path.Combine(App.Update.ServerTarget, "SQL");
        string source = null;
        if (SqlUpdateRunner.HasSqlScripts(serverSqlDir))
        {
            var choice = System.Windows.MessageBox.Show(
                $"检测到以前安装落在下面目录的数据脚本（拷了文件但还没进数据库）：\n{serverSqlDir}\n\n" +
                "· 「是」：直接补导这个目录（已导入过且内容未改的脚本自动跳过）\n" +
                "· 「否」：改选更新包 zip（只导包内 SQL，不动其他文件）\n" +
                "· 「取消」：本次不执行",
                "补导数据库 SQL", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
            if (choice == System.Windows.MessageBoxResult.Cancel) return;
            source = choice == System.Windows.MessageBoxResult.Yes
                ? serverSqlDir
                : Ui.PickFile("选择包含数据库脚本的更新包 zip", "更新包 (*.zip)|*.zip|所有文件 (*.*)|*.*");
        }
        else
        {
            var choice = System.Windows.MessageBox.Show(
                "选择要导入的数据库脚本来源：\n\n· 「是」：选择更新包 zip（只抽取其中的 server\\SQL 导入）\n· 「否」：选择 SQL 目录或已解压的更新包目录",
                "补导数据库 SQL", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
            if (choice == System.Windows.MessageBoxResult.Cancel) return;
            source = choice == System.Windows.MessageBoxResult.Yes
                ? Ui.PickFile("选择包含数据库脚本的更新包 zip", "更新包 (*.zip)|*.zip|所有文件 (*.*)|*.*")
                : Ui.PickFolder("选择 SQL 目录（含 <库名>\\*.sql）或更新包目录", App.Update.ServerTarget);
        }
        if (string.IsNullOrWhiteSpace(source)) return;

        if (!Ui.Confirm("确认执行数据库脚本",
            $"目标模拟器：{App.Update.ServerTarget}\nSQL 来源：{source}\n\n" +
            "规则：\n· 按库名子目录与自然数字顺序导入，逐个脚本显示进度；\n· 已导入且内容未变的脚本自动跳过（与原版同一张记录表）；\n" +
            "· 任何一个脚本失败立即中止并记入日志，不谎报成功。\n\n确认开始？")) return;

        IsBusy = true;
        ShowProgress = true;
        Progress = 0;
        _runCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(string message, double percent)>(p =>
            {
                Stage = p.message;
                if (p.percent >= 0 && p.percent <= 100) Progress = p.percent;
            });
            StatusText = "正在执行数据库 SQL…";
            var message = await Task.Run(() => App.Update.ImportSqlStandaloneAsync(source, progress, _runCts.Token), _runCts.Token);
            StatusText = message;
            Progress = 100;
            Stage = "数据库 SQL 执行完成";
            Ui.Info("数据库 SQL 执行完成", message);
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消 SQL 导入：已成功的脚本已记入记录表，下次补导自动跳过。";
            Ui.Info("已取消", StatusText);
        }
        catch (Exception ex)
        {
            StatusText = "数据库 SQL 执行失败：" + ex.Message;
            Ui.Error("数据库 SQL 执行失败", ex.Message);
        }
        finally
        {
            ShowProgress = false;
            Stage = "";
            IsBusy = false;
            LoadLocal();
        }
    }

    private void OpenSqlLog()
    {
        try
        {
            var file = App.Update.SqlImportLogFile;
            if (System.IO.File.Exists(file))
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            else
            {
                var dir = System.IO.Path.GetDirectoryName(file);
                Ui.OpenFolder(dir);
                Ui.Info("还没有 SQL 日志", "还没有执行过数据库脚本导入；日志目录已打开，导入后会生成 sql-import.dont-delete.log（逐条记录 OK / FAIL 与耗时）。");
            }
        }
        catch (Exception ex) { Ui.Error("打不开 SQL 日志", ex.Message); }
    }
    //End By leewheel

    private async Task RollbackAsync()
    {
        var row = SelectedBackup;
        if (row == null) return;
        if (!Ui.Confirm("回滚这一版更新",
            $"会把这份备份里当时替换前的旧文件盖回现在的模拟器：\n{row.Path}\n\n"
            + $"· 恢复服务端 {row.ServerFiles} 个 / 客户端 {row.ClientFiles} 个备份文件\n"
            + $"· 本次更新新增加的文件会移到安全备份里清走（不直接物理删除）\n"
            + $"· 更新记录里对应这一版会被撤销，下次检查更新会重新提示\n"
            + $"· 回滚前的当前文件会另存一份（还能再回滚回来）\n\n继续？")) return;
        IsBusy = true;
        ShowProgress = true;
        try
        {
            StatusText = "正在回滚…";
            var progress = new Progress<(string message, double percent)>(p => { Stage = p.message; Progress = p.percent; });
            var message = await App.Update.RollbackAsync(row.Path, progress);
            StatusText = message;
            Ui.Info("回滚完成", message);
        }
        finally
        {
            ShowProgress = false;
            Stage = "";
            IsBusy = false;
            LoadLocal();
            await CheckAsync(true);
        }
    }

    private void CopyBasePackageLink()
    {
        if (!HasBasePackageHint) return;
        try
        {
            System.Windows.Clipboard.SetText(BasePackageBaiduUrl);
            Ui.Toast("12.27 基础大包百度网盘链接已复制（提取码 coa2）。", "ok");
        }
        catch (Exception ex)
        {
            Ui.Toast("复制到剪贴板失败：" + ex.Message, "warn");
        }
    }

    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) { Ui.Info("没有地址", "这个版本没有发布页地址。"); return; }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Ui.Error("打不开链接", ex.Message); }
    }
}
