using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using COALauncher.Services;
using COALauncher.ViewModels;

namespace COALauncher.Views;

//By leewheel 20261225 数据信息页（修内嵌浏览器并发重复初始化 bug）：
//  原实现 Loaded + DataContextChanged + Reload 属性通知会同时触发多次 Navigate，而 _ready 在 await 完成后才置 true，
//  导致两次 Navigate 各自新建 Environment 并发调 EnsureCoreWebView2Async，必报环境冲突错。现改为：
//  共享环境单例 + SemaphoreSlim 串行初始化 + CoreWebView2 非空判据 + 只保留最后一次目标地址导航。
//By leewheel 20261226 修复切 TAB 整机卡死：
//  ① WPF 里 Visibility=Collapsed 的控件照样触发 Loaded → 旧代码启动时就在后台把 364 MB 的资料站整站载入 WebView2；
//     现在只有本页真正可见（IsVisible）才初始化 / 导航，隐藏时用 CDP Page.setWebLifecycleState=frozen 冻结页面渲染。
//  ② 切走再切回来不再重新导航（配合 CoaDataViewModel.Reload 不再每次换时间戳）。
public partial class CoaDataView : UserControl
{
    private CoaDataViewModel _vm;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private string _latestUrl = "";

    public CoaDataView()
    {
        InitializeComponent();
        ApplyBackgroundColor();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => OnVisibleChanged();
        DataContextChanged += (_, _) => AttachVm();
    }

    //By leewheel 20261227 WebView2 的 DefaultBackgroundColor 是 System.Drawing.Color，不能用 XAML DynamicResource 塞 Media.Color
    //（否则类型不匹配在属性求值阶段抛 InvalidOperationException，整页连标题都渲染不出来）。改为代码里显式转换。
    private void ApplyBackgroundColor()
    {
        try
        {
            if (System.Windows.Application.Current?.Resources["ColBgBase"] is System.Windows.Media.Color c)
                Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch { }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ApplyBackgroundColor();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = null;
        _ = FreezeAsync(Browser, true);
    }

    private void OnVisibleChanged()
    {
        if (!IsLoaded) return;
        if (IsVisible)
        {
            _ = FreezeAsync(Browser, false);
            AttachVm();
        }
        else
        {
            _ = FreezeAsync(Browser, true);
        }
    }

    private void AttachVm()
    {
        if (!IsLoaded || !IsVisible) return;   // 隐藏页面不挂、不导航（懒加载关键）
        var vm = DataContext as CoaDataViewModel;
        if (ReferenceEquals(vm, _vm))
        {
            if (!string.IsNullOrEmpty(_latestUrl)) RequestNavigate(_latestUrl);
            return;
        }
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVmChanged;
        if (string.IsNullOrEmpty(_vm.EmbedUrl))
            _vm.Reload();   // 由 OnVmChanged 统一触发导航，此处不再重复调 Navigate
        else
            RequestNavigate(_vm.EmbedUrl);
    }

    private void OnVmChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CoaDataViewModel.EmbedUrl))
            RequestNavigate(_vm?.EmbedUrl);
    }

    private void RequestNavigate(string url)
    {
        _latestUrl = url ?? "";
        if (!IsVisible) return;   // 页面不可见时只记地址，等切回来再导航
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                if (_vm == null || !IsVisible) return;
                if (string.IsNullOrWhiteSpace(_latestUrl))
                {
                    if (Browser.CoreWebView2 != null) Browser.NavigateToString("<html><body style='background:#071522'></body></html>");
                    return;
                }
                await WebView2EnvProvider.EnsureInitializedAsync(Browser, _initGate);
                if (!IsVisible) { await FreezeAsync(Browser, true); return; }
                var target = _latestUrl;
                if (string.IsNullOrWhiteSpace(target)) return;
                if (Browser.Source != null && string.Equals(Browser.Source.AbsoluteUri, target, StringComparison.Ordinal)) return;
                Browser.Source = new Uri(target);
            }
            catch (Exception ex)
            {
                _vm?.App.Log.Warn("资料站内嵌浏览器初始化失败：" + ex.Message);
                _vm?.Ui.Toast("资料站内嵌浏览器打开失败，可点击右上角「浏览器打开」查看", "warn");
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    // 页面隐藏时冻结 WebView2 的页面生命周期（停止 JS/渲染占 GPU），切回来恢复；初始化前直接忽略
    private static async Task FreezeAsync(Microsoft.Web.WebView2.Wpf.WebView2 browser, bool frozen)
    {
        try
        {
            var core = browser.CoreWebView2;
            if (core == null) return;
            await core.CallDevToolsProtocolMethodAsync("Page.setWebLifecycleState", frozen ? "{\"state\":\"frozen\"}" : "{\"state\":\"active\"}");
        }
        catch { }
    }
}
//End By leewheel