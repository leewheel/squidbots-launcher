//By leewheel 20270101 bug_350：说明类文本字号实时设置。
// 只作用于说明、提示、标签与正文说明；按钮、标题、导航、输入框、DataGrid 表头与图标字体保持静态字号，
// 因此不会出现「按钮变形 / 图标变方框 / 分辨率变化」。
// 原理：SciFi.xaml 预置 NoteS* / NoteLH* 动态令牌，Apply 原地替换这些令牌值，
// 元素级 DynamicResource 订阅立即刷新全部引用处，无需重启启动器。
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace COALauncher.Services;

public static class FontScaleService
{
    public const double DefaultScale = 1.0;

    public static IReadOnlyList<double> Scales { get; } = new[] { 1.0, 1.1, 1.25, 1.5 };

    private static readonly Dictionary<string, double> BaseSizes = new()
    {
        ["NoteS9_5"] = 9.5, ["NoteS10"] = 10, ["NoteS10_5"] = 10.5,
        ["NoteS11"] = 11, ["NoteS11_5"] = 11.5, ["NoteS12"] = 12,
        ["NoteS12_5"] = 12.5, ["NoteS13"] = 13,
    };

    private static readonly Dictionary<string, double> BaseLines = new()
    {
        ["NoteLH14"] = 14, ["NoteLH16"] = 16, ["NoteLH17"] = 17,
        ["NoteLH18"] = 18, ["NoteLH19"] = 19, ["NoteLH20"] = 20,
        ["NoteLH21"] = 21, ["NoteLH22"] = 22,
    };

    private static readonly Dictionary<double, string> SizeKeys = new()
    {
        [9.5] = "NoteS9_5", [10] = "NoteS10", [10.5] = "NoteS10_5",
        [11] = "NoteS11", [11.5] = "NoteS11_5", [12] = "NoteS12",
        [12.5] = "NoteS12_5", [13] = "NoteS13",
    };

    public static double Scale { get; private set; } = DefaultScale;

    public static double NormalizeScale(double scale)
    {
        foreach (var s in Scales)
            if (Math.Abs(s - scale) < 0.001) return s;
        return DefaultScale;
    }

    public static double Scaled(double baseSize) => Math.Round(baseSize * Scale, 2);

    /// <summary>给 C# 动态构造的说明文本绑定字号令牌，切换设置时立即刷新（等效 XAML 的 DynamicResource）。</summary>
    public static void BindNote(FrameworkElement target, double baseSize)
    {
        if (target == null) return;
        var key = SizeKeyOf(baseSize);
        if (key != null) target.SetResourceReference(TextElement.FontSizeProperty, key);
        else target.SetValue(TextElement.FontSizeProperty, Scaled(baseSize));
    }

    public static void BindNote(FrameworkContentElement target, double baseSize)
    {
        if (target == null) return;
        var key = SizeKeyOf(baseSize);
        if (key != null) target.SetResourceReference(TextElement.FontSizeProperty, key);
        else target.SetValue(TextElement.FontSizeProperty, Scaled(baseSize));
    }

    private static string SizeKeyOf(double baseSize)
    {
        foreach (var kv in SizeKeys)
            if (Math.Abs(kv.Key - baseSize) < 0.001) return kv.Value;
        return null;
    }

    public static void Apply(double scale)
    {
        Scale = NormalizeScale(scale);
        var res = Application.Current?.Resources;
        if (res == null) return;

        foreach (var kv in BaseSizes) SetRes(res, kv.Key, Math.Round(kv.Value * Scale, 2));
        foreach (var kv in BaseLines) SetRes(res, kv.Key, Math.Round(kv.Value * Scale, 2));
        // Style Setter 内的 DynamicResource 指向 MergedDictionary 的原始键，同步替换该字典
        foreach (var rd in res.MergedDictionaries)
        {
            foreach (var kv in BaseSizes) if (rd.Contains(kv.Key)) SetRes(rd, kv.Key, Math.Round(kv.Value * Scale, 2));
            foreach (var kv in BaseLines) if (rd.Contains(kv.Key)) SetRes(rd, kv.Key, Math.Round(kv.Value * Scale, 2));
        }
        // 资源字典替换在已打开页面上不一定触发 DynamicResource 重算；主动重绑已打开的窗口，确保点选立即生效
        foreach (Window w in Application.Current.Windows) Refresh(w);
    }

    private static void SetRes(ResourceDictionary rd, string key, object value)
    {
        if (rd.Contains(key)) rd.Remove(key);
        rd.Add(key, value);
    }

    private static readonly Dictionary<string, string> StyleSizeKeys = new()
    {
        ["Body"] = "NoteS13", ["Small"] = "NoteS12", ["Mono"] = "NoteS12",
        ["StatLabel"] = "NoteS11_5", ["MetricLabel"] = "NoteS11",
    };

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), Window.LoadedEvent,
            new RoutedEventHandler((s, _) => { if (s is Window w) Refresh(w); }));
    }

    /// <summary>重绑视觉树内所有 NoteS* / NoteLH* 的动态引用，立即取到最新的令牌值。</summary>
    public static void Refresh(DependencyObject root)
    {
        if (root == null) return;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            RebindRef(child);
            BindStyleNote(child);
            Refresh(child);
        }
    }

    // 说明类样式（Small/Body/Mono/StatLabel/MetricLabel）是 sealed Style，其 Setter 不响应资源替换；
    // 给使用这些样式且没有局部字号的 TextBlock 显式绑元素级动态引用，即可实时刷新。
    private static void BindStyleNote(DependencyObject el)
    {
        if (el is not TextBlock tb || tb.Style == null) return;
        if (tb.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue) return;
        var res = Application.Current?.Resources;
        if (res == null) return;
        foreach (var kv in StyleSizeKeys)
        {
            if (ReferenceEquals(tb.Style, res[kv.Key] as Style))
            {
                tb.SetResourceReference(TextElement.FontSizeProperty, kv.Value);
                return;
            }
        }
    }

    private static void RebindRef(DependencyObject el)
    {
        if (el is FrameworkElement fe)
        {
            RebindOne(fe, TextElement.FontSizeProperty);
            RebindOne(fe, TextBlock.LineHeightProperty);
        }
        else if (el is FrameworkContentElement fce)
        {
            RebindOne(fce, TextElement.FontSizeProperty);
            RebindOne(fce, Block.LineHeightProperty);
        }
    }

    private static void RebindOne(DependencyObject el, DependencyProperty dp)
    {
        var expr = el.ReadLocalValue(dp);
        if (expr == null || !expr.GetType().Name.Contains("ResourceReferenceExpression")) return;
        var key = expr.GetType().GetProperty("ResourceKey")?.GetValue(expr);
        if (key == null) return;
        if (el is FrameworkElement fe) fe.SetResourceReference(dp, key);
        else if (el is FrameworkContentElement fce) fce.SetResourceReference(dp, key);
    }
}
