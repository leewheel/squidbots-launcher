using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using COALauncher.ViewModels;
using Forms = System.Windows.Forms;

namespace COALauncher;

//By leewheel 20261214 主窗口：无边框自绘标题栏 + 顶部导航 + 托盘
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private Forms.NotifyIcon _tray;
    private bool _forceClose;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        var settings = vm.App.Settings;
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;

        //By leewheel 20261226 页面 View 懒加载与缓存
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedTab)) SyncPageView(vm.SelectedTab);
        };
        Loaded += (_, _) => SyncPageView(vm.SelectedTab);

        Closing += OnClosing;
        StateChanged += (_, _) =>
        {
            MaxButton.Content = WindowState == WindowState.Maximized ? "❐" : "▢";
            //By leewheel 20261227 最小化时停掉 3 秒状态轮询，恢复时再启，降低后台 CPU / 磁盘占用
            vm.SetBackgroundPollingActive(WindowState != WindowState.Minimized && IsVisible);
        };
        //By leewheel 20261230 最大化避让任务栏：WindowStyle=None + WindowChrome 下 WPF
        //按「整块屏幕 + 7px 外扩」算最大化矩形（实测 2307x977，工作区只有 2293x912，
        //底边越过任务栏 65px）。用 WM_GETMINMAXINFO 把最大尺寸/位置钉死在工作区，
        //这是 Windows 官方给无边框窗口的标准做法，一次生效，不跟 WPF 的最大化逻辑打架。
        SourceInitialized += (_, _) =>
        {
            var src = (System.Windows.Interop.HwndSource)System.Windows.Interop.HwndSource.FromHwnd(
                new System.Windows.Interop.WindowInteropHelper(this).Handle);
            src?.AddHook(WndProc);
        };
        Loaded += (_, _) => BuildTray();
        //By leewheel 20261227 启动 1.5 秒后自动检测启动器更新（对齐原版 setTimeout(() => launcherUpdates.check(), 1500)），
        // 检测结果不阻塞界面；发现新版由 MainViewModel 显示顶部提示条
        Loaded += async (_, _) =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(1500);
                await vm.AutoCheckLauncherUpdateAsync(true);
            }
            catch { /* 自动检测失败只记日志，绝不弹窗打扰启动 */ }
        };
    }

    //By leewheel 20261226 按需创建页面视图并缓存：已访问过的页只切可见性，未访问过的页连 XAML 都不解析
    private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.UserControl> _pageViews = new();

    private void SyncPageView(string tab)
    {
        var key = string.IsNullOrEmpty(tab) ? "play" : tab;
        System.Windows.Controls.UserControl view = null;
        try
        {
            // 先确保目标页 View 成功创建（XAML 解析异常在这里直接暴露），再切换旧页可见性，绝不把界面留在全空状态
            if (!_pageViews.TryGetValue(key, out view))
            {
                view = CreatePageView(key);
                view.Visibility = Visibility.Collapsed;
                _pageViews[key] = view;
                PageHost.Children.Add(view);
            }
        }
        catch (Exception ex)
        {
            _vm.App.Log.Error($"页面「{key}」创建失败：{ex}");
            view = null;
        }

        foreach (var kv in _pageViews)
            kv.Value.Visibility = ReferenceEquals(kv.Value, view) ? Visibility.Visible : Visibility.Collapsed;

        if (view == null)
            _vm.Ui.Toast($"该页面加载失败（{key}），已保留其它页面可正常切换，详情见日志", "warn");
    }

    private System.Windows.Controls.UserControl CreatePageView(string key) => key switch
    {
        "server" => new Views.ServerView { DataContext = _vm.ServerPage },
        "realms" => new Views.RealmsView { DataContext = _vm.RealmsPage },
        "mpq" => new Views.MpqView { DataContext = _vm.MpqPage },
        "dashboard" => new Views.DashboardView { DataContext = _vm.DashboardPage },
        //By leewheel 20261229 COA小助手（作者：吃吃 QQ：445919061）
        "assistant" => new Views.AssistantView { DataContext = _vm.AssistantPage },
        //End By leewheel
        "modules" => new Views.ModulesView { DataContext = _vm.ModulesPage },
        "coadata" => new Views.CoaDataView { DataContext = _vm.CoaDataPage },
        "bug" => new Views.BugReportView { DataContext = _vm.BugPage },
        "update" => new Views.UpdateView { DataContext = _vm.UpdatePage },
        "config" => new Views.ConfigView { DataContext = _vm.ConfigPage },
        "verify" => new Views.VerifyView { DataContext = _vm.VerifyPage },
        "settings" => new Views.SettingsView { DataContext = _vm.SettingsPage },
        "transfer" => new Views.TransferView { DataContext = _vm.TransferPage },
        "console" => new Views.ConsoleView { DataContext = _vm.ConsolePage },
        "wizard" => new Views.WizardView { DataContext = _vm.WizardPage },
        //By leewheel 20261231 COA 玩家手册（无 VM 依赖，自足页面）
        "help" => new Views.HelpView(),
        //End By leewheel
        _ => new Views.PlayView { DataContext = _vm.Play },
    };
    //End By leewheel

    // ---------------------------------------------------------------- 窗口按钮
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    //By leewheel 20261230 WM_GETMINMAXINFO：把最大化矩形钉到主屏工作区，绝不压任务栏
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0024) return IntPtr.Zero; // WM_GETMINMAXINFO
        try
        {
            var wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<MINMAXINFO>(lParam);
            // 工作区坐标转屏幕物理像素（WPF 按 DIP 布局，这里拿到的 WorkingArea 已是像素）
            mmi.ptMaxPosition.X = wa.Left;
            mmi.ptMaxPosition.Y = wa.Top;
            mmi.ptMaxSize.X = wa.Width;
            mmi.ptMaxSize.Y = wa.Height;
            // 还原态也允许拖到工作区大小，不放大到整屏
            mmi.ptMaxTrackSize.X = wa.Width;
            mmi.ptMaxTrackSize.Y = wa.Height;
            System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, false);
        }
        catch { }
        return IntPtr.Zero;
    }

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (e.ClickCount == 2)
        {
            OnMaximize(sender, e);
            return;
        }
        try { DragMove(); } catch { }
    }

    // ---------------------------------------------------------------- 托盘
    private void BuildTray()
    {
        try
        {
            var icon = LoadIcon();
            _tray = new Forms.NotifyIcon
            {
                Text = "征服艾泽拉斯 启动器",
                Icon = icon,
                Visible = false,
            };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("显示启动器", null, (_, _) => RestoreFromTray());
            menu.Items.Add("停止服务器并退出", null, async (_, _) =>
            {
                await _vm.ShutdownAsync();
                _forceClose = true;
                Dispatcher.Invoke(() =>
                {
                    if (_tray != null) _tray.Visible = false;
                    Close();
                });
            });
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => RestoreFromTray();
        }
        catch (Exception ex)
        {
            _vm.App.Log.Warn("托盘图标创建失败：" + ex.Message);
        }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("Assets/app.ico", UriKind.Relative))?.Stream;
            if (stream != null) return new System.Drawing.Icon(stream);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        _vm.SetBackgroundPollingActive(true);
        Activate();
        Topmost = true;
        Topmost = false;
    }

    // ---------------------------------------------------------------- 关闭
    private async void OnClosing(object sender, CancelEventArgs e)
    {
        SaveGeometry();
        if (_forceClose) return;

        var running = _vm.Services.Any(s => s.State is "running" or "starting");
        if (!running) return;

        if (_vm.App.Settings.TrayOnClose && _tray != null)
        {
            // 缩到托盘：服务器保持运行
            e.Cancel = true;
            Hide();
            _vm.SetBackgroundPollingActive(false);
            _tray.Visible = true;
            _tray.ShowBalloonTip(2500, "还在后台运行", "服务器没停。双击托盘图标可以回到启动器，右键菜单可以直接停服退出。", Forms.ToolTipIcon.Info);
            return;
        }

        if (!_vm.Ui.Confirm("关闭启动器", "服务器还在运行。关闭启动器会把它按规矩停下来（世界服先存档，最多要等几分钟）。\n\n继续关闭？"))
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        IsEnabled = false;
        Title = "正在停止服务器…";
        try
        {
            await _vm.ShutdownAsync();
        }
        finally
        {
            if (_tray != null) _tray.Visible = false;
            _forceClose = true;
            Close();
        }
    }

    //By leewheel 20261224 自更新换手专用退出：只关闭启动器本身，绝不走「服务器还在运行→确认停服」分支，也不停任何服务
    public void ExitForSelfUpdate()
    {
        try { SaveGeometry(); } catch { }
        _forceClose = true;
        try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
        System.Windows.Application.Current.Shutdown(0);
        Environment.Exit(0);
    }

    private void SaveGeometry()
    {
        var settings = _vm.App.Settings;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowWidth = Math.Max(MinWidth, ActualWidth);
            settings.WindowHeight = Math.Max(MinHeight, ActualHeight);
        }
        try { _vm.App.SettingsStore.Save(settings); } catch { }
    }
}