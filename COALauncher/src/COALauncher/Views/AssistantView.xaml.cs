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