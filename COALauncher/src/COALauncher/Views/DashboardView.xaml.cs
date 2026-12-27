using System;
using System.ComponentModel;
using System.Threading;
using System.Windows.Controls;
using COALauncher.ViewModels;

namespace COALauncher.Views;

//By leewheel 20261225 机器人面板页：WebView2 环境改用全局共享单例 + SemaphoreSlim 串行初始化，
//  消除原 SyncBrowser 每次无判重创建新 Environment 导致「already initialized with a different CoreWebView2Environment」的隐患；
//  同时避免同一地址重复赋值 Source 引起面板刷新闪屏。
public partial class DashboardView : UserControl
{
    private DashboardViewModel _vm;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private int _navVersion;

    public DashboardView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        //By leewheel 20261226 修复切 TAB 整机卡死：隐藏页面不初始化 WebView2（Collapsed 也会触发 Loaded）；
        // 真正可见才挂 VB 并导航，切走时冻结页面渲染，切回来恢复。
        IsVisibleChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            if (IsVisible) { if (_vm == null) OnDataContextChanged(this, new System.Windows.DependencyPropertyChangedEventArgs()); else SyncBrowser(); }
            else { Interlocked.Increment(ref _navVersion); _ = FreezeBrowserAsync(true); }
        };
        Loaded += (_, _) => { if (IsVisible && _vm == null) OnDataContextChanged(this, new System.Windows.DependencyPropertyChangedEventArgs()); };
        Unloaded += (_, _) => { Detach(); _ = FreezeBrowserAsync(true); };
    }

    private async System.Threading.Tasks.Task FreezeBrowserAsync(bool frozen)
    {
        try
        {
            var core = Browser.CoreWebView2;
            if (core == null) return;
            await core.CallDevToolsProtocolMethodAsync("Page.setWebLifecycleState", frozen ? "{\"state\":\"frozen\"}" : "{\"state\":\"active\"}");
        }
        catch { }
    }

    private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        Detach();
        _vm = DataContext as DashboardViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnViewModelChanged;
        if (IsLoaded && IsVisible) SyncBrowser();   //By leewheel 20261226 隐藏页面不初始化 WebView2
    }

    private void Detach()
    {
        if (_vm != null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = null;
        Interlocked.Increment(ref _navVersion);
    }

    private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.EmbedUrl)) SyncBrowser();
    }

    private async void SyncBrowser()
    {
        if (!IsVisible) return;   //By leewheel 20261226 页面不可见绝不初始化/导航
        var url = _vm?.EmbedUrl ?? "";
        int ver = Interlocked.Increment(ref _navVersion);
        try
        {
            _ = FreezeBrowserAsync(false);   // 恢复页面生命周期（若之前被冻结）
            if (string.IsNullOrWhiteSpace(url))
            {
                // 面板未运行时只在已初始化过的情况下清空页面，不提前初始化隐藏控件
                if (Browser.CoreWebView2 != null && ver == _navVersion && _vm != null)
                    Browser.NavigateToString("<html><body style='background:#071522'></body></html>");
                return;
            }
            await WebView2EnvProvider.EnsureInitializedAsync(Browser, _initGate);
            if (ver != _navVersion || _vm == null) return;

            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            if (Browser.CoreWebView2.Source == null || !string.Equals(Browser.CoreWebView2.Source, url, StringComparison.Ordinal))
                Browser.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            _vm?.App.Log.Warn("机器人面板内嵌浏览器初始化失败：" + ex.Message);
            _vm?.Ui.Toast("机器人面板内嵌浏览器打开失败，请确认 WebView2 运行库已安装", "warn");
        }
    }

    //By leewheel 20261214 打开机器人帮助（离线命令手册）
    private void OnBotHelp(object sender, System.Windows.RoutedEventArgs e)
    {
        var window = new BotHelpWindow { Owner = System.Windows.Window.GetWindow(this) };
        window.ShowDialog();
    }
    //End By leewheel
}
