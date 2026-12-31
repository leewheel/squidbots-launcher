//By leewheel 20261231 全窗口深色标题栏（老大截图实弹：编辑循环窗口标题栏是系统默认白色，
// 与全暗主题格格不入）。用 DWM 的 DWMWA_USE_IMMERSIVE_DARK_MODE 让系统画深色标题栏，
// 不需要自绘 WindowChrome。Win10 1809+ 用属性 20，个别旧版本用 19，两个都试；失败静默降级为系统默认。
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace COALauncher.Services;

public static class DarkTitleBar
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>在 App 启动时挂一次：之后所有 Window（含各弹窗）Loaded 时自动套深色标题栏。</summary>
    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => Apply(s as Window)));
    }

    public static void Apply(Window w)
    {
        try
        {
            if (w == null) return;
            var hwnd = new WindowInteropHelper(w).EnsureHandle();
            var on = 1;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE, ref on, sizeof(int));
        }
        catch { /* 老系统/远程会话不支持就保持系统默认，不影响功能 */ }
    }
}
//End By leewheel
