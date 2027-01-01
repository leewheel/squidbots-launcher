using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using COALauncher.Services;
using COALauncher.ViewModels;

namespace COALauncher;

//By leewheel 20261214 应用入口：单实例、全局异常兜底、组合根、主窗口
public partial class App : Application
{
    private Mutex _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        //By leewheel 20261231 所有窗口（含弹窗）Loaded 时自动套 DWM 深色标题栏，跟全暗主题一致
        Services.DarkTitleBar.Install();

        //By leewheel 20270101 老大要求2：所有弹窗补一条醒目边线（详见 Services/PopupBorder.cs）
        Services.PopupBorder.Install();
        //End By leewheel

        //By leewheel 20261228 命令行 API：COALauncher.exe --cli <command> ...
        // 无界面、不占单实例锁、不建后台定时器，结果以 JSON 输出到 stdout 及 --out 指定文件
        if (e.Args != null && e.Args.Any(a => string.Equals(a, "--cli", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-cli", StringComparison.OrdinalIgnoreCase)))
        {
            int code;
            // 必须放到线程池线程执行：UI 线程带 DispatcherSynchronizationContext，直接 GetResult 会与内部未 ConfigureAwait(false) 的 await 互相死锁
            try { code = System.Threading.Tasks.Task.Run(() => Services.CliCommandRunner.RunAsync(e.Args)).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                TryLog("CLI 未捕获异常：" + ex);
                Services.CliCommandRunner.WriteLastError(ex, e.Args);
                code = 1;
            }
            Shutdown(code);
            return;
        }
        //End By leewheel

        //By leewheel 20261224 单实例按「启动器 exe 所在目录」区分（与原版 Electron 按 userData 目录锁一致）：
        //同一目录重复打开唤起已有窗口；把启动器拷到另一个未更新目录时互不拦截，各自只认自己 exe 同级的模拟器。
        var exeFull = System.IO.Path.GetFullPath(Environment.ProcessPath ?? AppDomain.CurrentDomain.FriendlyName);
        var exeDirKey = (System.IO.Path.GetDirectoryName(exeFull) ?? "").TrimEnd('\\').ToUpperInvariant();
        var hashBytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exeDirKey));
        var dirHash = Convert.ToHexString(hashBytes).Substring(0, 16);
        _mutex = new Mutex(true, $@"Local\COALauncher-9C1F-4E2A-COA-{dirHash}", out var created);
        if (!created)
        {
            ActivateExistingWindow(exeFull);
            Shutdown();
            return;
        }
        //End By leewheel

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            TryLog("未处理的异常：" + ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            //By leewheel 20261214 记完整堆栈，只记 Message 定位不到是哪条后台链出的问题
            TryLog("后台任务异常：" + args.Exception?.GetBaseException());
            args.SetObserved();
        };

        try
        {
            var services = AppServices.Create();
            //By leewheel 20261227 启动即清理上一版自更新换手留下的 .old.exe / .new.json 残留
            LauncherUpdateService.CleanupSwapLeftovers(services.Log);
            //End By leewheel
            //By leewheel 20261229 只有取得单实例锁的图形启动才选色，主窗口在第一帧就使用该配色
            var startupThemeId = ThemeService.GetStartupId(services.Settings);
            ThemeService.Apply(startupThemeId);
            //By leewheel 20270101 bug_350：说明类文本字号（默认 100%，老玩家零变化；新窗口 Loaded 自动绑定）
            FontScaleService.Install();
            FontScaleService.Apply(services.Settings.NoteFontScale);
            //End By leewheel
            var ui = new Ui();
            var vm = new MainViewModel(services, ui);
            var window = new MainWindow(vm);
            MainWindow = window;
            window.Show();
            // 窗口成功打开后才记录随机结果或推进循环；无法写设置时不影响启动
            try { services.SettingsStore.RememberStartupTheme(startupThemeId); }
            catch (Exception ex) { services.Log.Warn("主题已应用，但未能保存下次启动的换色进度：" + ex.Message); }
            //End By leewheel
            _ = vm.InitializeAsync();
        }
        catch (Exception ex)
        {
            TryLog("启动失败：" + ex);
            MessageBox.Show("启动器启动失败：\n" + ex.Message + "\n\n详细日志：" + ex, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void TryLog(string message)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "configs", "logs");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    //By leewheel 20261226 修复异常弹窗把主窗口和整机锁死：
    // 旧版对每次 UI 异常都在异常栈里直接 MessageBox.Show(owner) 模态弹窗并 e.Handled=true；
    // 当异常来自 HwndTarget.UpdateWindowSettings（如 1816 配额不足，WM_WINDOWPOSCHANGED 消息处理中）时，
    // 模态框会禁用主窗口并嵌套泵消息，立刻再次触发窗口位置更新与 1816，形成无限模态循环。
    // 现在：① 窗口/渲染/Win32 配额类异常只记日志 + 非模态 Toast 提示，绝不弹模态框；
    //       ② 其它异常也推迟到当前消息泵退出后再弹，并加单飞锁与 15 秒冷却，绝不嵌套弹窗。
    private bool _errorDialogOpen;
    private DateTime _lastErrorBoxAt = DateTime.MinValue;

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var ex = e.Exception;
        TryLog("界面异常：" + ex);
        try
        {
            if (MainWindow?.DataContext is MainViewModel vm)
                vm.App.Log.Error("界面异常：" + ex.Message);
        }
        catch { }
        e.Handled = true;

        var isWindowRenderError = ex is System.ComponentModel.Win32Exception
            || ex.GetType().FullName?.Contains("Render", StringComparison.OrdinalIgnoreCase) == true
            || (ex.StackTrace?.Contains("HwndTarget", StringComparison.Ordinal) == true);

        if (isWindowRenderError)
        {
            // 配额/分层窗口/渲染通道异常：后台下一帧通常可自愈，只给节流后的非模态轻提示
            if ((DateTime.UtcNow - _lastErrorBoxAt).TotalSeconds >= 15)
            {
                _lastErrorBoxAt = DateTime.UtcNow;
                try { (MainWindow?.DataContext as MainViewModel)?.Ui.Toast("界面窗口刷新遇到系统配额抖动，已自动跳过并继续运行（详见 crash.log）", "warn"); } catch { }
            }
            return;
        }

        if (_errorDialogOpen || (DateTime.UtcNow - _lastErrorBoxAt).TotalSeconds < 15) return;
        _lastErrorBoxAt = DateTime.UtcNow;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_errorDialogOpen) return;
            _errorDialogOpen = true;
            try
            {
                if (MainWindow != null && MainWindow.IsLoaded)
                    MessageBox.Show(MainWindow, "操作出错了：" + ex.Message, "出错了", MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    MessageBox.Show("操作出错了：" + ex.Message, "出错了", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
            finally { _errorDialogOpen = false; }
        }), DispatcherPriority.Background);
    }
    //End By leewheel

    //By leewheel 20261224 唤起与本 exe 路径完全相同的已运行实例主窗口（不同目录的同名启动器不互相影响）
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void ActivateExistingWindow(string exeFull)
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("COALauncher"))
            {
                try
                {
                    if (!string.Equals(p.MainModule?.FileName, exeFull, StringComparison.OrdinalIgnoreCase)) continue;
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    ShowWindow(h, 9); // SW_RESTORE
                    SetForegroundWindow(h);
                    return;
                }
                catch { }
            }
        }
        catch { }
    }
    //End By leewheel

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}