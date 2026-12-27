//By leewheel 20261226 主页「注册账号」弹窗：不离开首页直接建号（对齐原版 serverhome.js showAccountRegister）
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using COALauncher.Services;
using COALauncher.ViewModels;

namespace COALauncher.Views;

public partial class RegisterAccountWindow : Window
{
    private readonly AppServices _app;
    private readonly Ui _ui;
    private readonly MainViewModel _main;
    private bool _creating;

    public RegisterAccountWindow(AppServices app, Ui ui, MainViewModel main)
    {
        _app = app;
        _ui = ui;
        _main = main;
        InitializeComponent();
        Loaded += async (_, _) => await RefreshStateAsync();
    }

    private async Task RefreshStateAsync()
    {
        try
        {
            var (running, label) = await FindRunningWorldAsync();
            if (running)
            {
                TargetText.Text = $"当前世界服：{label}（建号保存在共用账号库，所有国度可登录）";
                FormPanel.Visibility = Visibility.Visible;
                NotRunningPanel.Visibility = Visibility.Collapsed;
                CreateBtn.Visibility = Visibility.Visible;
                StartServerBtn.Visibility = Visibility.Collapsed;
                CreateBtn.IsEnabled = !_creating;
                _ = Dispatcher.BeginInvoke(new Action(() => AccountBox.Focus()));
            }
            else
            {
                FormPanel.Visibility = Visibility.Collapsed;
                NotRunningPanel.Visibility = Visibility.Visible;
                CreateBtn.Visibility = Visibility.Collapsed;
                StartServerBtn.Visibility = Visibility.Visible;
                StartServerBtn.IsEnabled = !_main.Play.IsBusy;
            }
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
            StatusText.Text = "检查世界服状态失败：" + ex.Message;
            FormPanel.Visibility = Visibility.Visible;
        }
    }

    // 找一个正在运行的世界服：优先主服，其次正在运行的跟随国度
    private async Task<(bool running, string label)> FindRunningWorldAsync()
    {
        var statuses = await Task.Run(() => _app.Server.StatusAsync()).ConfigureAwait(false);
        var mainWorld = statuses.FirstOrDefault(s => s.Id == "world");
        if (mainWorld != null && mainWorld.State == "running") return (true, "主服");

        var realms = await Task.Run(() => _app.Realms.ListAsync()).ConfigureAwait(false);
        foreach (var r in realms)
            if (r.State == "running") return (true, $"{r.Name}（端口 {r.WorldPort}）");
        return (false, "");
    }

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (_creating) return;
        var name = (AccountBox.Text ?? "").Trim();
        var password = PasswordBox.Password ?? "";
        if (!Regex.IsMatch(name, "^[A-Za-z0-9]{3,17}$"))
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x79));
            StatusText.Text = "账号格式不对：请输入 3-17 位字母或数字（不要空格）。";
            AccountBox.Focus();
            return;
        }
        if (!Regex.IsMatch(password, @"^[\x21-\x7E]{6,16}$"))
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x79));
            StatusText.Text = "密码格式不对：请输入 6-16 位字符，不能有空格或中文。";
            PasswordBox.Focus();
            return;
        }

        _creating = true;
        CreateBtn.IsEnabled = false;
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x8C, 0xE8, 0xFF));
        StatusText.Text = "正在创建账号…（世界服机器人满载时可能要等十几秒，请勿重复点击）";
        try
        {
            var result = await _app.Server.CreateAccountAsync(name, password, GmCheck.IsChecked == true);
            PasswordBox.Password = "";
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xE0, 0xA0));
            StatusText.Text = string.IsNullOrWhiteSpace(result) ? $"已创建账号 {name}，现在就能用它登录游戏。" : result + "\n现在就能用它登录游戏。";
            _ui.Toast(string.IsNullOrWhiteSpace(result) ? $"已创建账号 {name}" : result, "ok");
            AccountBox.Focus();
            AccountBox.SelectAll();
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A));
            StatusText.Text = "创建失败：" + ex.Message;
        }
        finally
        {
            _creating = false;
            CreateBtn.IsEnabled = true;
        }
    }

    private void OnStartServerClick(object sender, RoutedEventArgs e)
    {
        Close();
        if (_main.Play.StartServerCommand.CanExecute(null))
            _main.Play.StartServerCommand.Execute(null);
    }

    private void OnGoAccountsClick(object sender, RoutedEventArgs e)
    {
        Close();
        _main.SelectedTab = "server";
        _main.ServerPage.SubTab = "accounts";
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
//End By leewheel
