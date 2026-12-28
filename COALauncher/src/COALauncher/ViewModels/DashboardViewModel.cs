using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

/// <summary>
/// 机器人面板页：CoA-Bots 自带的 squidbots.py 网页面板，启动器负责起停进程、把真实路径写进 dashboard.json，
/// 页面里用 WebView2 直接显示 127.0.0.1:端口，玩家不用另外开浏览器。
/// </summary>
//By leewheel 20261214
public sealed class DashboardViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public DashboardViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;

        StartCommand = new AsyncCommand(() => StartAsync(true), () => !IsBusy && Available, ex => Ui.Error("启动面板失败", ex.Message));
        StopCommand = new AsyncCommand(StopAsync, () => !IsBusy);
        RefreshCommand = new AsyncCommand(RefreshAsync, () => !IsBusy);
        OpenBrowserCommand = new RelayCommand(() => Ui.OpenUrl(Url));
        OpenFolderCommand = new RelayCommand(() => Ui.OpenFolder(App.Dashboard.Folder));
        OpenLogCommand = new RelayCommand(() => Ui.OpenFolder(Path.Combine(App.Paths.PackRoot, "logs")));

        _ = RefreshAsync();
    }

    public string FolderText => App.Dashboard.Folder;
    public string PythonText => App.Dashboard.Python;
    public string Url => App.Dashboard.Url;

    private string _versionText = "";
    public string VersionText { get => _versionText; private set => Set(ref _versionText, value); }

    private string _stateText = "面板未启动";
    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }

    private string _stateDot = "stopped";
    public string StateDot { get => _stateDot; private set => Set(ref _stateDot, value); }

    private string _detail = "";
    public string Detail { get => _detail; private set => Set(ref _detail, value); }

    private bool _available;
    public bool Available
    {
        get => _available;
        private set { if (Set(ref _available, value)) OnPropertyChanged(nameof(NotAvailable)); }
    }

    public bool NotAvailable => !Available;

    private bool _running;
    public bool Running
    {
        get => _running;
        private set { if (Set(ref _running, value)) OnPropertyChanged(nameof(CanEmbed)); }
    }

    /// <summary>面板在跑才让 WebView2 加载，避免每次切页都去连一个空端口。</summary>
    public bool CanEmbed => Running;

    private string _embedUrl = "";
    /// <summary>WebView2 实际要打开的地址：只有真的在跑才给，页面据此决定是否 Source。</summary>
    public string EmbedUrl { get => _embedUrl; private set => Set(ref _embedUrl, value); }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenBrowserCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand OpenLogCommand { get; }

    private bool _refreshing;

    public async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        DashboardService.Info info;
        try { info = await App.Dashboard.StatusAsync(); }
        catch { _refreshing = false; return; }
        _refreshing = false;
        Available = info.Available;
        Running = info.Running;
        VersionText = string.IsNullOrEmpty(info.Version) ? "未标注版本" : "面板 " + info.Version;
        if (!info.Available)
        {
            StateText = "这个整合包没有机器人面板";
            StateDot = "foreign";
            Detail = "缺少 CoA-Bots\\Tools\\Dashboard\\squidbots.py 或 Runtime\\python\\python.exe。";
            EmbedUrl = "";
        }
        else if (info.Running)
        {
            StateText = "面板正在运行";
            StateDot = "running";
            Detail = info.Url;
            EmbedUrl = info.Url;
        }
        else
        {
            StateText = "面板未启动";
            StateDot = "stopped";
            Detail = string.IsNullOrEmpty(info.BlockedBy)
                ? "点「启动面板」把机器人仪表盘拉起来。"
                : $"端口 {info.Port} 正被{info.BlockedBy}占用。点「启动面板」会自动改用空闲端口启动本包面板，不影响占用方。";
            EmbedUrl = "";
        }
        UiCommandRefresh.Request();
    }

    private async Task StartAsync(bool mainRealm)
    {
        IsBusy = true;
        try
        {
            var info = await App.Dashboard.StartAsync(mainRealm, m => Ui.Toast(m, "info"));
            Running = info.Running;
            EmbedUrl = info.Running ? info.Url : "";
            Ui.Toast(info.Running ? "机器人面板已启动" : "面板没有起来，看 logs\\launcher-dashboard.log", info.Running ? "ok" : "err");
            await RefreshAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StopAsync()
    {
        IsBusy = true;
        try
        {
            App.Dashboard.Stop();
            await Task.Delay(300);
            EmbedUrl = "";
            await RefreshAsync();
            Ui.Toast("机器人面板已停止", "ok");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
//End By leewheel