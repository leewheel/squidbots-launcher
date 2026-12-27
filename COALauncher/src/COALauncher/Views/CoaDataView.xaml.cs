using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using COALauncher.Services;
using COALauncher.ViewModels;

namespace COALauncher.Views;

//By leewheel 20261227 数据资料站页重写（修内嵌白屏）：
//  ① 去掉原先在 Loaded / IsVisibleChanged / PropertyChanged 之间反复跳转的复杂懒加载分支，统一收口到 EnsureAndNavigateAsync；
//  ② 初始化与导航直接走 CoreWebView2.Navigate(target)，不再依赖 WPF Browser.Source 赋值（实测该赋值在此 SDK/运行时组合下可能不触发导航）；
//  ③ 不再随意发 Page.setWebLifecycleState=frozen（避免页面被冻结后没恢复），切走只隐藏控件（WebView2 不可见本就不占前台绘制）；
//  ④ 初始化/导航每一步都写日志或 Toast，失败绝不静默。
public partial class CoaDataView : UserControl
{
    private CoaDataViewModel _vm;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private string _latestUrl = "";
    private string _lastNavigatedUrl = "";
    private bool _navScheduled;

    public CoaDataView()
    {
        InitializeComponent();
        ApplyBackgroundColor();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => { if (IsVisible) ScheduleEnsureNavigate(); };
        DataContextChanged += (_, _) => AttachVm();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyBackgroundColor();
        AttachVm();
        ScheduleEnsureNavigate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = null;
    }

    private void ApplyBackgroundColor()
    {
        try
        {
            if (System.Windows.Application.Current?.Resources["ColBgBase"] is System.Windows.Media.Color c)
                Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch { }
    }

    private void AttachVm()
    {
        var vm = DataContext as CoaDataViewModel;
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVmChanged;
        if (!string.IsNullOrEmpty(_vm.EmbedUrl)) RequestNavigate(_vm.EmbedUrl);
        else if (IsLoaded) ScheduleEnsureNavigate();
    }

    private void OnVmChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoaDataViewModel.EmbedUrl))
            RequestNavigate(_vm?.EmbedUrl);
    }

    private void RequestNavigate(string url)
    {
        _latestUrl = url ?? "";
        _lastNavigatedUrl = ""; // 强制重导航（含手动刷新带时间戳地址）
        ScheduleEnsureNavigate();
    }

    private void ScheduleEnsureNavigate()
    {
        if (_navScheduled) return;
        _navScheduled = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _navScheduled = false;
            _ = EnsureAndNavigateAsync();
        }), DispatcherPriority.Normal);
    }

    private async Task EnsureAndNavigateAsync()
    {
        try
        {
            if (_vm == null) _vm = DataContext as CoaDataViewModel;
            if (_vm != null && string.IsNullOrEmpty(_latestUrl) && !string.IsNullOrEmpty(_vm.EmbedUrl))
                _latestUrl = _vm.EmbedUrl;
            if (string.IsNullOrWhiteSpace(_latestUrl) && _vm != null)
            {
                _vm.Reload();
                _latestUrl = _vm.EmbedUrl ?? "";
            }
            if (string.IsNullOrWhiteSpace(_latestUrl))
            {
                if (Browser.CoreWebView2 != null) Browser.CoreWebView2.NavigateToString("<html><body style='background:#071019'></body></html>");
                return;
            }

            var target = _latestUrl;
            await WebView2EnvProvider.EnsureInitializedAsync(Browser, _initGate);
            if (!ReferenceEquals(Browser, FindName("Browser")) || Browser.CoreWebView2 == null) return;

            // 若用户在初始化期间又点了刷新换了新地址，以最新地址为准
            if (!string.Equals(target, _latestUrl, StringComparison.Ordinal)) target = _latestUrl;
            if (string.IsNullOrWhiteSpace(target)) return;

            var current = Browser.CoreWebView2.Source;
            if (string.Equals(_lastNavigatedUrl, target, StringComparison.Ordinal)
                && string.Equals(current, target, StringComparison.Ordinal)) return;

            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _lastNavigatedUrl = target;
            Browser.CoreWebView2.Navigate(target);
            _vm?.App.Log.Info("资料站发起内嵌导航：" + target);
        }
        catch (Exception ex)
        {
            _lastNavigatedUrl = "";
            _vm?.App.Log.Warn("资料站内嵌浏览器打开失败：" + ex.Message);
            _vm?.Ui.Toast("资料站内嵌浏览器打开失败：" + ex.Message + "（可点右上角「浏览器打开」）", "warn");
        }
    }
}
