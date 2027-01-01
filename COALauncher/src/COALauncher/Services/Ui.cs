using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace COALauncher.Services;

//By leewheel 20261214 界面通用交互：提示、确认、输入、选目录/文件、打开目录
public sealed class Ui
{
    public Action<string, string> ToastAction { get; set; }

    public void Toast(string message, string level = "info") => ToastAction?.Invoke(message, level);

    //By leewheel 20261230 统一主题弹窗：Info / Error / Confirm 全部走自绘窗体，
    // 面板/标题栏/文字/按钮取当前主题画刷，不再出现系统白底蓝感叹号（老大实弹截图指出）。
    public bool Confirm(string title, string message)
        => ThemeDialog(title, message, MessageBoxButton.OKCancel, showHead: false) == MessageBoxResult.OK;

    public void Info(string title, string message)
        => ThemeDialog(title, message, MessageBoxButton.OK, showHead: false);

    //By leewheel 20261229 「问题提交」弹窗改为自绘深色窗体：
    // 系统 MessageBox 是白底 + 感叹号，和启动器深色科幻配色对不上（老大实弹「和UI不是一个色调」）。
    // 这里沿用 Prompt/ShowForm 那套 DynamicResource 画刷，换主题时自动跟色。
    //End By leewheel
    public void Notice(string title, string message, bool withGesture = false, bool showHead = true)
        => ThemeDialog(title, message, MessageBoxButton.OK, showHead, withGesture);

    /// <summary>全项目统一的自绘主题弹窗：取当前主题画刷，OK / OKCancel 两种形态。</summary>
    private static MessageBoxResult ThemeDialog(string title, string message, MessageBoxButton buttons,
        bool showHead, bool withGesture = false)
    {
        var res = Application.Current?.Resources;
        Brush Br(string key, string fallback)
            => res != null && res[key] is Brush b ? b : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));

        var window = new Window
        {
            Title = title,
            Width = 476,
            MinWidth = 380,
            MaxWidth = 720,
            SizeToContent = SizeToContent.Height,
            //长文本（环境信息/诊断信息）不能把确认按钮顶出屏幕
            MaxHeight = Math.Max(280, SystemParameters.WorkArea.Height * 0.75),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current?.MainWindow,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Icon = Application.Current?.MainWindow?.Icon,
        };

        //整窗自绘：无边框 + 圆角主题面板 + 自绘标题栏，面板用 Panel、标题栏用 HeaderBg 压深
        //By leewheel 20270101 边线从暗 CardBorder 换成亮 AccentText（老大要求：弹窗必须有醒目边线，
        //  叠在主窗口上一眼能分辨；跟 XAML 弹窗的全局包边同色）
        var card = new Border
        {
            Background = Br("Panel", "#FF0C1F2D"),
            BorderBrush = Br("AccentText", "#FF6BE6FC"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
        };

        var titleBar = new Grid { Background = Br("HeaderBg", "#F2091520"), Height = 32 };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = title,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 12,
            Foreground = Br("TextSecondary", "#FFCED1D4"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        Grid.SetColumn(titleText, 0);
        titleBar.Children.Add(titleText);

        var close = new Button
        {
            Content = "✕",
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12,
            Width = 34,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Br("TextTertiary", "#FFA7ACB1"),
            Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(0, 0, 4, 0),
        };
        close.Click += (_, _) => window.Close();
        Grid.SetColumn(close, 1);
        titleBar.Children.Add(close);
        titleBar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) window.DragMove(); };

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        if (withGesture)
        {
            var glyph = GestureHand();
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(glyph);
        }

        if (showHead)
        {
            var head = new TextBlock
            {
                Text = title,
                Style = (Style)(res != null && res["H2"] is Style hs ? hs : null),
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Br("Text", "#FFF5F6F6"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10),
            };
            root.Children.Add(head);
        }

        //短提示居中、长文本（含路径/多行说明）左对齐，避免每行长短不一看着乱
        var text = message ?? "";
        var longText = text.Contains('\n') || text.Length > 60;
        var body = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 13,
            LineHeight = 21,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Br("TextSecondary", "#FFCED1D4"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = longText ? TextAlignment.Left : TextAlignment.Center,
        };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height * 0.65 - 160),
            Margin = new Thickness(0, 0, 0, 18),
            Content = body,
        };
        root.Children.Add(scroll);

        var result = MessageBoxResult.None;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var ok = new Button
        {
            Content = buttons == MessageBoxButton.OKCancel ? "确定" : "知道了",
            Width = 104,
            IsDefault = true,
        };
        if (res != null && res["BtnPrimary"] is Style ps) ok.Style = ps;
        ok.Click += (_, _) => { result = MessageBoxResult.OK; window.Close(); };
        bar.Children.Add(ok);

        if (buttons == MessageBoxButton.OKCancel)
        {
            var cancel = new Button { Content = "取消", Width = 104, Margin = new Thickness(10, 0, 0, 0), IsCancel = true };
            if (res != null && res["Btn"] is Style bs) cancel.Style = bs;
            cancel.Click += (_, _) => { result = MessageBoxResult.Cancel; window.Close(); };
            bar.Children.Add(cancel);
        }
        else
        {
            ok.IsCancel = true;
        }
        root.Children.Add(bar);

        var inner = new Grid();
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(titleBar, 0);
        inner.Children.Add(titleBar);
        Grid.SetRow(root, 1);
        inner.Children.Add(root);
        card.Child = inner;
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (result == MessageBoxResult.None) result = MessageBoxResult.Cancel;
                window.Close();
            }
        };

        var host = new Grid { Margin = new Thickness(10) };
        host.Children.Add(card);
        window.Content = host;
        window.Loaded += (_, _) => ok.Focus();
        window.ShowDialog();
        return result;
    }

    //By leewheel 20261229 图标位不用感叹号，改成一只手竖中指：直接用系统的 🖕（U+1F595）彩色 emoji，
    // Segoe UI Emoji 里就是参考图那只手，比手搓几何图形准。缺字形的老系统退回文本手势符号。
    //End By leewheel
    private static TextBlock GestureHand()
    {
        var res = Application.Current?.Resources;
        return new TextBlock
        {
            Text = "\U0001F595",
            FontFamily = EmojiFamily(),
            FontSize = 42,
            Foreground = res != null && res["Text"] is Brush b ? b : new SolidColorBrush(Color.FromRgb(0xF5, 0xF6, 0xF6)),
            TextAlignment = TextAlignment.Center,
        };
    }

    // emoji 字体：Win10/11 自带 Segoe UI Emoji；查注册表确认装了才用，没装退回雅黑避免掉成方框
    private static FontFamily _emojiFamily;
    private static bool _emojiProbed;
    private static FontFamily EmojiFamily()
    {
        if (_emojiFamily != null) return _emojiFamily;
        if (!_emojiProbed)
        {
            _emojiProbed = true;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
                foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
                {
                    if (name.IndexOf("Segoe UI Emoji", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _emojiFamily = new FontFamily("Segoe UI Emoji");
                        break;
                    }
                }
            }
            catch { /* 保持默认字体 */ }
        }
        return _emojiFamily ?? new FontFamily("Microsoft YaHei UI");
    }

    /// <summary>
    /// By leewheel 20261230 纯文案错误弹窗：沿用自绘主题窗体 Notice（与主 UI 12 套主题同色），
    /// 不附版本/安装目录等诊断信息，也不显示红叉系统图标。
    /// 用于「BUG提交服务器故障」这类要求只显示固定提示、不泄露任何环境/服务器信息的场景。
    /// </summary>
    public void ErrorPlain(string title, string message) => Notice(title, message ?? "", withGesture: false, showHead: false);

    public void Error(string title, string message)
    {
        //By leewheel 20261228 玩家直接截图报错弹窗时常常看不出用的是哪一版启动器：
        // 所有错误弹窗统一附上启动器版本、整合包版本与安装目录，截图/复制即可判定版本。
        var app = AppServices.Current;
        var diag = $"\n\n—— 诊断信息 ——\n启动器版本：{(app == null ? "未知" : app.AppVersion)}\n" +
                   $"整合包版本：{(string.IsNullOrWhiteSpace(app?.Repack?.CoreVersion) ? "未知" : app.Repack.CoreVersion)}\n" +
                   $"安装目录：{app?.Paths?.PackRoot ?? ""}";
        var body = (message ?? "") + diag;
        Notice(title, body, withGesture: false, showHead: false);
    }

    public string Prompt(string title, string label, string initial = "")
    {
        var window = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current?.MainWindow,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            Background = (Brush)Application.Current.Resources["BgBase"],
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        var box = new TextBox { Text = initial, Style = (Style)Application.Current.Resources["Input"], Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "确定", Style = (Style)Application.Current.Resources["BtnPrimary"], Width = 96, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Style = (Style)Application.Current.Resources["Btn"], Width = 96, IsCancel = true };
        string result = null;
        ok.Click += (_, _) => { result = box.Text.Trim(); window.Close(); };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        panel.Children.Add(row);
        window.Content = panel;
        window.Loaded += (_, _) => box.Focus();
        window.ShowDialog();
        return result;
    }

    public string PickFolder(string title, string initial = "")
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string PickFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    //By leewheel 20261214 BUG 提交要一次选多张截图
    public string[] PickFiles(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true, Multiselect = true };
        return dialog.ShowDialog() == true ? dialog.FileNames : Array.Empty<string>();
    }

    public void OpenFolder(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("打不开目录：" + ex.Message, "err"); }
    }

    public void OpenWithDefault(string path)
    {
        try
        {
            if (!File.Exists(path)) { Toast("文件不存在：" + path, "warn"); return; }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("打不开文件：" + ex.Message, "err"); }
    }

    //By leewheel 20261214 用系统默认浏览器打开网址（机器人面板要在外部浏览器看时用）
    public void OpenUrl(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) { Toast("打不开网址：" + ex.Message, "err"); }
    }

    //By leewheel 20261224 列表选择弹窗（恢复备份/历史配置还原不再让玩家手打文件名）与通用表单弹窗
    public bool TryPickFromList<T>(string title, System.Collections.Generic.IList<T> items, out T selected, Func<T, string> line1, Func<T, string> line2 = null, string okText = "确定")
    {
        selected = default;
        if (items == null || items.Count == 0) { Info(title, "暂无可选项。"); return false; }
        var window = new Window
        {
            Title = title, Width = 660, Height = 440,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current?.MainWindow,
            Background = (Brush)Application.Current.Resources["BgBase"],
            Foreground = (Brush)Application.Current.Resources["Text"],
        };
        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["H2"], Margin = new Thickness(0, 0, 0, 10) };
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        var list = new ListBox { Style = (Style)Application.Current.Resources["PlainList"], Margin = new Thickness(0, 0, 0, 12) };
        var dt = new DataTemplate();
        var sp = new FrameworkElementFactory(typeof(StackPanel));
        var t1 = new FrameworkElementFactory(typeof(TextBlock));
        t1.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(".") { Converter = new FuncTextConverter<T>(line1) });
        t1.SetValue(TextBlock.FontSizeProperty, FontScaleService.Scaled(13.0));
        var t2 = new FrameworkElementFactory(typeof(TextBlock));
        t2.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(".") { Converter = new FuncTextConverter<T>(line2 ?? (_ => "")) });
        t2.SetValue(TextBlock.FontSizeProperty, FontScaleService.Scaled(11.0));
        t2.SetValue(TextBlock.MarginProperty, new Thickness(0, 3, 0, 0));
        t2.SetValue(TextBlock.VisibilityProperty, line2 != null ? Visibility.Visible : Visibility.Collapsed);
        sp.AppendChild(t1); sp.AppendChild(t2);
        dt.VisualTree = sp;
        list.ItemTemplate = dt;
        foreach (var it in items) list.Items.Add(it);
        list.SelectedIndex = 0;
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) { window.DialogResult = true; window.Close(); } };
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = okText, Style = (Style)Application.Current.Resources["BtnPrimary"], Width = 110, IsDefault = true, Margin = new Thickness(0, 0, 10, 0) };
        var cancel = new Button { Content = "取消", Style = (Style)Application.Current.Resources["Btn"], Width = 96, IsCancel = true };
        ok.Click += (_, _) => { if (list.SelectedItem == null) return; window.DialogResult = true; window.Close(); };
        bar.Children.Add(ok); bar.Children.Add(cancel);
        Grid.SetRow(bar, 2);
        root.Children.Add(bar);

        window.Content = root;
        if (window.ShowDialog() == true && list.SelectedItem is T picked)
        {
            selected = picked;
            return true;
        }
        return false;
    }

    // 兼容旧签名：返回选中项或 default（值类型请优先使用 TryPickFromList）
    public T PickFromList<T>(string title, System.Collections.Generic.IList<T> items, Func<T, string> line1, Func<T, string> line2 = null, string okText = "确定")
        => TryPickFromList(title, items, out T picked, line1, line2, okText) ? picked : default;
    //End By leewheel

    private sealed class FuncTextConverter<T> : System.Windows.Data.IValueConverter
    {
        private readonly Func<T, string> _fn;
        public FuncTextConverter(Func<T, string> fn) { _fn = fn; }
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value == null) return "";
            return _fn((T)value) ?? "";
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotImplementedException();
    }

    public bool ShowForm(string title, FrameworkElement body, string okText, Func<bool> onSave)
    {
        var window = new Window
        {
            Title = title, Width = 620, SizeToContent = SizeToContent.Height, MaxHeight = 780,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current?.MainWindow,
            ResizeMode = ResizeMode.CanResize,
            Background = (Brush)Application.Current.Resources["BgBase"],
            Foreground = (Brush)Application.Current.Resources["Text"],
        };
        var dock = new DockPanel { Margin = new Thickness(20) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = okText, Style = (Style)Application.Current.Resources["BtnPrimary"], Width = 120, IsDefault = true, Margin = new Thickness(0, 0, 10, 0) };
        var cancel = new Button { Content = "取消", Style = (Style)Application.Current.Resources["Btn"], Width = 100, IsCancel = true };
        ok.Click += (_, _) =>
        {
            if (onSave == null || onSave()) { window.DialogResult = true; window.Close(); }
        };
        bar.Children.Add(ok); bar.Children.Add(cancel);
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dock.Children.Add(scroll);
        window.Content = dock;
        return window.ShowDialog() == true;
    }
    //End By leewheel
}