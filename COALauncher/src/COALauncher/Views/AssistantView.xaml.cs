using System.Windows;
using System.Windows.Controls;
using COALauncher.ViewModels;

namespace COALauncher.Views;

/// <summary>
/// COA小助手页后台（作者：吃吃 QQ：445919061）。进页时刷新游戏进程列表。
/// </summary>
//By leewheel 20261229
public partial class AssistantView : UserControl
{
    private AssistantViewModel _vm;

    public AssistantView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _vm = DataContext as AssistantViewModel;
        //By leewheel 20261229 进页刷新进程列表（连游戏用）
        IsVisibleChanged += (_, _) => { if (IsVisible) _vm?.RefreshProcesses(); };
    }

    /// <summary>By leewheel 20261231 共享循环双击：简介弹窗（对齐原版 do_open_shared_cycle_info）。</summary>
    private void OnSharedGridDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not System.Windows.DependencyObject d) return;
        // 只在数据行上双击才触发（排除列头/空白区）
        var row = System.Windows.Controls.ItemsControl.ContainerFromElement(sender as System.Windows.Controls.DataGrid, d) as System.Windows.Controls.DataGridRow;
        if (row?.Item is not ViewModels.AssistantViewModel.SharedCycleItem it) return;
        if (DataContext is ViewModels.AssistantViewModel vm) vm.ShowSharedInfo(it);
    }

    private void OnRefreshProcesses(object sender, RoutedEventArgs e) => _vm?.RefreshProcesses();
}

/// <summary>连发模式：配置存 1..3（对齐原版 cfg press_mode），ComboBox SelectedIndex 是 0..2。</summary>
public sealed class MinusOneConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        var i = value is int n ? n : 1;
        return System.Math.Clamp(i - 1, 0, 2);
    }

    public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        var i = value is int n ? n : 0;
        return System.Math.Clamp(i + 1, 1, 3);
    }
}

/// <summary>
/// By leewheel 20261230 小助手页签选中态：bool → 主题 Brush，直接绑到 Button 的
/// Foreground / Background / BorderBrush。 ThemeService.Apply 是原地改 SolidColorBrush.Color，
/// 所以这里从 Application.Current.Resources 取出的 Brush 对象会随 12 套主题自动变色。
/// parameter: "fg" 前景 / "bg" 底色 / "line" 下划线。
/// </summary>
public sealed class TabActiveBrushConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        bool on = value is true;
        string kind = parameter as string ?? "fg";
        string key = kind switch
        {
            "bg" => on ? "SurfaceAlt" : "",
            "line" => on ? "Accent" : "",
            _ => on ? "AccentText" : "TextTertiary",
        };
        if (key.Length == 0) return System.Windows.Media.Brushes.Transparent;
        var res = System.Windows.Application.Current?.Resources;
        return res != null && res.Contains(key) ? res[key] as System.Windows.Media.Brush
            : System.Windows.Media.Brushes.Transparent;
    }

    public object ConvertBack(object value, System.Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => throw new System.NotImplementedException();
}

/// <summary>
/// By leewheel 20261230 热键录制输入框（对齐原版 HotkeyEdit）：聚焦后直接按组合键自动填入，
/// Backspace 清空；格式校验走 HotkeyUtil.IsValid（ALT/CTRL/SHIFT + 字母/数字/F1-F12）。
/// </summary>
public static class HotkeyCapture
{
    public static readonly System.Windows.DependencyProperty EnabledProperty =
        System.Windows.DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(HotkeyCapture),
            new System.Windows.PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(System.Windows.DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(System.Windows.DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    private static void OnEnabledChanged(System.Windows.DependencyObject d, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.TextBox tb) return;
        if ((bool)e.NewValue)
        {
            tb.PreviewKeyDown += OnPreviewKeyDown;
            tb.GotKeyboardFocus += (_, _) => tb.SelectAll();
            if (tb.ToolTip == null)
                tb.ToolTip = "点进输入框后直接按下组合键即可填入（如 F9 / CTRL-F9），Backspace 清空";
        }
        else tb.PreviewKeyDown -= OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb) return;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        var mods = System.Windows.Input.Keyboard.Modifiers;
        // Tab / Esc 没按修饰键时让焦点正常移动，不当作热键
        if ((key == System.Windows.Input.Key.Tab || key == System.Windows.Input.Key.Escape) && mods == 0) return;

        string combo;
        if (key == System.Windows.Input.Key.Back || key == System.Windows.Input.Key.Delete)
            combo = "";
        else
        {
            var name = KeyName(key);
            if (name == null) { e.Handled = true; return; }   // 只按了修饰键，等主键
            combo = "";
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Control)) combo += "CTRL-";
            else if (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt)) combo += "ALT-";
            else if (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift)) combo += "SHIFT-";
            combo += name;
            if (!COALauncher.Services.Assistant.HotkeyUtil.IsValid(combo, true)) { e.Handled = true; return; }
        }
        e.Handled = true;
        tb.Text = combo;
        tb.CaretIndex = combo.Length;
        tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
    }

    private static string KeyName(System.Windows.Input.Key k)
    {
        if (k >= System.Windows.Input.Key.A && k <= System.Windows.Input.Key.Z) return k.ToString().ToUpperInvariant();
        if (k >= System.Windows.Input.Key.D0 && k <= System.Windows.Input.Key.D9) return ((char)('0' + (k - System.Windows.Input.Key.D0))).ToString();
        if (k >= System.Windows.Input.Key.NumPad0 && k <= System.Windows.Input.Key.NumPad9) return ((char)('0' + (k - System.Windows.Input.Key.NumPad0))).ToString();
        if (k >= System.Windows.Input.Key.F1 && k <= System.Windows.Input.Key.F12) return k.ToString();
        return k switch
        {
            System.Windows.Input.Key.Space => "SPACE",
            System.Windows.Input.Key.Enter => "ENTER",
            System.Windows.Input.Key.Escape => "ESC",
            System.Windows.Input.Key.Tab => "TAB",
            _ => null,
        };
    }
}
