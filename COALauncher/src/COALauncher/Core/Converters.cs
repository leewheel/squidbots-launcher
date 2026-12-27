using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace COALauncher.Core;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (parameter is string s && s == "invert") flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v == Visibility.Visible;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var empty = value == null || (value is string s && string.IsNullOrWhiteSpace(s));
        if (parameter is string p && p == "invert") empty = !empty;
        return empty ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>从主题资源字典取共享画刷：零分配，且 ThemeService 热换肤时自动跟随，不产生硬编码色。</summary>
internal static class ThemeBrush
{
    public static Brush Get(string key, string fallbackHex)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var frozen = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallbackHex));
        frozen.Freeze();
        return frozen;
    }

    public static Brush Get(string key) => Get(key, key switch
    {
        "Ok" => "#FF2BE3A0",
        "Warn" => "#FFFFC15E",
        "Violet" => "#FFA855F7",
        "Bad" => "#FFFF5F7A",
        "StrokeStrong" => "#FF1B5C75",
        "BadText" => "#FFFFA8B4",
        "WarnText" => "#FFFFD79A",
        "OkText" => "#FFB8F5D2",
        "TextSoft" => "#FFC2DCEB",
        _ => "#FFDCF2FF",
    });
}

/// <summary>服务状态 → 指示灯颜色（running 成功绿、starting 警告金、stopping 主题紫、foreign 错误红、stopped 低亮描边）。</summary>
public sealed class StateBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var state = value as string ?? "";
        var key = state switch
        {
            "running" => "Ok",
            "starting" or "updating" => "Warn",
            "stopping" => "Violet",
            "foreign" => "Bad",
            _ => "StrokeStrong",
        };
        return ThemeBrush.Get(key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class LevelBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var level = value as string ?? "";
        var key = level switch
        {
            "error" or "bad" => "BadText",
            "warn" => "WarnText",
            "ok" => "OkText",
            _ => "TextSoft",
        };
        return ThemeBrush.Get(key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class StateTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string) switch
    {
        "running" => "运行中",
        "starting" => "启动中",
        "stopping" => "停止中",
        "foreign" => "端口被占用",
        "updating" => "数据库更新中",
        "off" => "已关闭",
        _ => "已停止",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double bytes = 0;
        if (value is long l) bytes = l;
        else if (value is int i) bytes = i;
        else if (value is double d) bytes = d;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1) { bytes /= 1024; unit++; }
        return unit == 0 ? $"{bytes:0} {units[unit]}" : $"{bytes:0.0} {units[unit]}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
}

//By leewheel 20261214 导航/分页：字符串等于参数 → 显示；用于 RadioButton 的选中态（双向）
public sealed class EqualsVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class EqualsCheckedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? parameter as string : Binding.DoNothing;
}

//By leewheel 20261214 数值比较（0 → Collapsed），用来控制“已修改 N 项”这类提示
public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var count = value is int i ? i : 0;
        var invert = parameter is string s && s == "invert";
        var visible = invert ? count == 0 : count > 0;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}