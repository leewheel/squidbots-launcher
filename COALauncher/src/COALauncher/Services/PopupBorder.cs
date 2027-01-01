using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace COALauncher.Services;

//By leewheel 20270101 老大要求2：所有弹窗补一条醒目边线 —— 系统边框在深色主题下几乎隐形，
//  弹窗叠在主窗口上时分不清。Loaded 后把窗口内容包进 1px 主题描边（AccentText 亮青）。
//  只处理系统边框窗口（WindowStyle=None 的自绘弹窗已自带边线）；主窗口不加。
//  独立 Install() 形态：App.OnStartup 注册，harness 也能直接装来实测。
public static class PopupBorder
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(Window), Window.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                try
                {
                    if (s is not Window w) return;
                    if (ReferenceEquals(w, Application.Current?.MainWindow)) return;
                    if (w.WindowStyle == WindowStyle.None) return;
                    if (w.Content is UIElement child
                        && !(child is Border ob && Equals(ob.Tag, "coa-window-border")))
                    {
                        // 先断开原内容的逻辑父子关系（harness 实测：直接赋值 Child 会抛「已是另一个元素的逻辑子元素」）
                        w.Content = null;
                        w.Content = new Border
                        {
                            Tag = "coa-window-border",
                            BorderBrush = Application.Current?.TryFindResource("AccentText") as Brush
                                          ?? new SolidColorBrush(Color.FromRgb(0x6B, 0xE6, 0xFC)),
                            BorderThickness = new Thickness(1),
                            Child = child,
                        };
                    }
                }
                catch { /* 单个窗口包边失败不影响功能 */ }
            }));
    }
}
