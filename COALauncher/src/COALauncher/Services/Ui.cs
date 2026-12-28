using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace COALauncher.Services;

//By leewheel 20261214 界面通用交互：提示、确认、输入、选目录/文件、打开目录
public sealed class Ui
{
    public Action<string, string> ToastAction { get; set; }

    public void Toast(string message, string level = "info") => ToastAction?.Invoke(message, level);

    public bool Confirm(string title, string message)
    {
        var owner = Application.Current?.MainWindow;
        var result = owner != null && owner.IsVisible
            ? MessageBox.Show(owner, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question)
            : MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        return result == MessageBoxResult.OK;
    }

    public void Info(string title, string message)
    {
        var owner = Application.Current?.MainWindow;
        if (owner != null && owner.IsVisible) MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public void Error(string title, string message)
    {
        //By leewheel 20261228 玩家直接截图报错弹窗时常常看不出用的是哪一版启动器：
        // 所有错误弹窗统一附上启动器版本、整合包版本与安装目录，截图/复制即可判定版本。
        var app = AppServices.Current;
        var diag = $"\n\n—— 诊断信息 ——\n启动器版本：{(app == null ? "未知" : app.AppVersion)}\n" +
                   $"整合包版本：{(string.IsNullOrWhiteSpace(app?.Repack?.CoreVersion) ? "未知" : app.Repack.CoreVersion)}\n" +
                   $"安装目录：{app?.Paths?.PackRoot ?? ""}";
        var body = (message ?? "") + diag;
        var owner = Application.Current?.MainWindow;
        if (owner != null && owner.IsVisible) MessageBox.Show(owner, body, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(body, title, MessageBoxButton.OK, MessageBoxImage.Error);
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
        t1.SetValue(TextBlock.FontSizeProperty, 13.0);
        var t2 = new FrameworkElementFactory(typeof(TextBlock));
        t2.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(".") { Converter = new FuncTextConverter<T>(line2 ?? (_ => "")) });
        t2.SetValue(TextBlock.FontSizeProperty, 11.0);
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