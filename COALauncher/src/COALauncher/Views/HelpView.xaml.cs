using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace COALauncher.Views;

//By leewheel 20261231 COA 玩家手册页：
//  手册 = 整合包 Document\COA玩家手册\（HTML + 素材目录，随整合包/更新包分发，不占 exe 体积）。
//  WebView2 用 SetVirtualHostNameToFolderMapping 把 manual.local 映射到手册目录，相对路径素材原样可用；
//  初始化复用 Dashboard 的全局 WebView2EnvProvider 单例 + 可见才加载（避免隐藏页初始化卡顿）。
public partial class HelpView : UserControl
{
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool _navigated;

    public HelpView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            if (IsVisible) SyncBrowser();
        };
        Loaded += (_, _) => { if (IsVisible) SyncBrowser(); };
    }

    /// <summary>手册根目录：&lt;整合包&gt;\Document\COA玩家手册。</summary>
    public static string ManualDir => Path.Combine(
        Services.AppServices.Current?.Paths?.PackRoot ?? "", "Document", "COA玩家手册");

    public static string ManualHtmlPath => Path.Combine(ManualDir, "COA玩家手册.html");

    private async void SyncBrowser()
    {
        try
        {
            if (!File.Exists(ManualHtmlPath))
            {
                MissingPanel.Visibility = Visibility.Visible;
                return;
            }
            MissingPanel.Visibility = Visibility.Collapsed;
            if (_navigated) return;   // 手册是静态文件，本会话只导航一次
            await WebView2EnvProvider.EnsureInitializedAsync(Browser, _initGate);
            var core = Browser.CoreWebView2;
            if (core == null) return;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.SetVirtualHostNameToFolderMapping("manual.local", ManualDir,
                CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("https://manual.local/" + Uri.EscapeDataString("COA玩家手册.html"));
            _navigated = true;
        }
        catch (Exception)
        {
            // WebView2 运行库缺失等：显示占位文案，不弹窗打断
            MissingPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnOpenBrowser(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(ManualHtmlPath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ManualHtmlPath) { UseShellExecute = true });
        }
        catch { }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ManualDir;
            if (!Directory.Exists(dir)) dir = Path.GetDirectoryName(ManualDir) ?? "";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch { }
    }
}
