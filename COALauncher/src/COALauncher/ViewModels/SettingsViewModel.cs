using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 设置页：路径、开机自启、关闭行为、启动页、多实例
public sealed class SettingsViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public SettingsViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        RebuildInstances();

        BrowseServerCommand = new AsyncCommand(BrowseServerAsync, () => !IsBusy, ex => Ui.Error("选择目录失败", ex.Message));
        BrowseClientCommand = new AsyncCommand(BrowseClientAsync, () => !IsBusy, ex => Ui.Error("选择目录失败", ex.Message));
        AddInstanceCommand = new RelayCommand(AddInstance);
        SwitchInstanceCommand = new AsyncCommand((Func<object, Task>)(p => SwitchInstanceAsync(p)), _ => !IsBusy, ex => Ui.Error("切换实例失败", ex.Message));
        RemoveInstanceCommand = new RelayCommand(RemoveInstance);
        OpenSettingsCommand = new RelayCommand(() => Ui.OpenFolder(App.Paths.DataDir));
        ResetCommand = new RelayCommand(ResetAdvanced);
        //By leewheel 20261230 网络代理：手动测试一次，让玩家立刻看到通不通
        TestProxyCommand = new RelayCommand(RefreshProxyStatus);
        //End By leewheel
        //By leewheel 20261215 游戏内时间（configs\modules\coa.conf 的 CoA.Clock.*）
        // 设置按国度分开：主服与每个国度的 coa.conf 各读各写，切换国度即重新读取
        SaveClockCommand = new AsyncCommand(SaveClockAsync, () => !IsBusy, ex => Ui.Error("保存游戏内时间失败", ex.Message));
        LoadClockCommand = new RelayCommand(LoadClock);

        ClockTargets.Add("主服");
        ClockKeys["主服"] = "";
        foreach (var realm in main.RealmsPage.Items)
        {
            if (string.IsNullOrEmpty(realm.Key)) continue;
            var label = string.IsNullOrWhiteSpace(realm.Name) ? realm.Key : realm.Name;
            if (ClockTargets.Contains(label)) label = label + "（" + realm.Key + "）";
            ClockTargets.Add(label);
            ClockKeys[label] = realm.Key;
        }
        _clockTarget = "主服";

        //By leewheel 20261229 12 套主题配色 + 固定 / 随机 / 依次循环三种模式
        RefreshThemeSelection();
        SelectThemeCommand = new RelayCommand(param => SelectTheme(param as ThemeOption));
        //End By leewheel

        //By leewheel 20270102 核心版本变更时同步刷新设置页版本号
        RepackSettings.Changed += () => OnPropertyChanged(nameof(VersionText));
        ApplyStartWithWindows(App.Settings.StartWithWindows); // 让注册表与设置一致
        LoadClock();
    }

    //By leewheel 20261229 主题色与切换模式
    public System.Collections.ObjectModel.ObservableCollection<ThemeOption> ThemeOptions { get; } = new();
    public ICommand SelectThemeCommand { get; private set; }

    public string ThemeMode
    {
        get => ThemeService.NormalizeMode(App.Settings.ThemeMode);
        set
        {
            var mode = ThemeService.NormalizeMode(value);
            if (mode == ThemeService.NormalizeMode(App.Settings.ThemeMode)) return;
            try
            {
                App.Settings.ThemeMode = mode;
                App.SettingsStore.Save(App.Settings);
                // 切到自动模式时立即选出新配色，窗口运行期间保持；重启再按模式继续选色
                if (mode != ThemeService.FixedMode)
                {
                    var id = ThemeService.GetStartupId(App.Settings);
                    ThemeService.Apply(id);
                    App.SettingsStore.RememberStartupTheme(id);
                }
                else
                {
                    var id = ThemeService.NormalizeId(App.Settings.ThemeId);
                    ThemeService.Apply(id);
                }
                RefreshThemeSelection();
                Ui.Toast($"主题模式已切换：{ThemeModeText}", "ok");
            }
            catch (Exception ex)
            {
                Ui.Error("切换主题模式失败", ex.Message);
            }
        }
    }

    public string ThemeModeText => ThemeMode switch
    {
        ThemeService.RandomMode => "随机",
        ThemeService.CycleMode => "依次循环",
        _ => "固定",
    };

    public string ThemeModeHint => ThemeMode == ThemeService.FixedMode
        ? "固定：点选下方任意配色立即生效并保存，重启后保持。"
        : ThemeMode == ThemeService.RandomMode
            ? "随机：每次新开启动器随机换一套（尽量不连续重复），窗口运行期间保持不变。"
            : "依次循环：每次新开启动器按下方顺序换下一套，从第 12 套回到第 1 套。";

    public string CurrentThemeBadge
    {
        get
        {
            var name = ThemeService.Presets.FirstOrDefault(p => p.Id.Equals(ThemeService.ActiveId, StringComparison.OrdinalIgnoreCase))?.Name
                       ?? ThemeService.Presets[0].Name;
            return "实际显示：" + name;
        }
    }

    private void RefreshThemeSelection()
    {
        if (ThemeOptions.Count == 0)
            foreach (var p in ThemeService.Presets) ThemeOptions.Add(new ThemeOption(p));
        foreach (var item in ThemeOptions)
            item.IsSelected = string.Equals(item.Palette.Id, ThemeService.ActiveId, StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(ThemeMode));
        OnPropertyChanged(nameof(ThemeModeText));
        OnPropertyChanged(nameof(ThemeModeHint));
        OnPropertyChanged(nameof(CurrentThemeBadge));
    }

    private void SelectTheme(ThemeOption option)
    {
        if (option == null) return;
        try
        {
            // 玩家手动点某一套配色，即回到固定模式并记住该选色
            App.Settings.ThemeMode = ThemeService.FixedMode;
            App.Settings.ThemeId = option.Palette.Id;
            ThemeService.Apply(option.Palette.Id);
            App.SettingsStore.Save(App.Settings);
            RefreshThemeSelection();
            Ui.Toast($"已切换主题：{option.Palette.Name}（固定，已自动保存）", "ok");
        }
        catch (Exception ex)
        {
            Ui.Error("切换主题失败", ex.Message);
        }
    }
    //End By leewheel

    public ObservableCollection<string> Instances { get; } = new();

    public string ServerDir => App.Paths.ServerDir;
    public string ClientDir => string.IsNullOrWhiteSpace(App.Paths.ClientDir) ? "未设置" : App.Paths.ClientDir;
    public string DataDir => App.Paths.DataDir;
    public string SettingsFile => App.Paths.SettingsFile;
    public string ConfigSource => App.Config.ConfigSource;
    public string VersionText => $"启动器 {App.AppVersion}   ·   核心 {App.Repack.CoreVersion}";

    // ---------------------------------------------------------------- 开关
    public bool StartWithWindows
    {
        get => App.Settings.StartWithWindows;
        set
        {
            if (value == App.Settings.StartWithWindows) return;
            App.Settings.StartWithWindows = value;
            App.SettingsStore.Save(App.Settings);
            ApplyStartWithWindows(value);
            OnPropertyChanged();
        }
    }

    public bool StartServerOnOpen
    {
        get => App.Settings.StartServerOnOpen;
        set { if (value == App.Settings.StartServerOnOpen) return; App.Settings.StartServerOnOpen = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool MinimizeOnLaunch
    {
        get => App.Settings.MinimizeOnLaunch;
        set { if (value == App.Settings.MinimizeOnLaunch) return; App.Settings.MinimizeOnLaunch = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool TrayOnClose
    {
        get => App.Settings.TrayOnClose;
        set { if (value == App.Settings.TrayOnClose) return; App.Settings.TrayOnClose = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool Notifications
    {
        get => App.Settings.Notifications;
        set { if (value == App.Settings.Notifications) return; App.Settings.Notifications = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool BetaUpdates
    {
        get => App.Settings.BetaUpdates;
        set { if (value == App.Settings.BetaUpdates) return; App.Settings.BetaUpdates = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool AutoCheckAddons
    {
        get => App.Settings.AutoCheckAddons;
        set { if (value == App.Settings.AutoCheckAddons) return; App.Settings.AutoCheckAddons = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool RestartWorldOnCrash
    {
        get => App.Settings.RestartWorldOnCrash;
        set { if (value == App.Settings.RestartWorldOnCrash) return; App.Settings.RestartWorldOnCrash = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool DailyBackup
    {
        get => App.Settings.DailyBackup;
        set { if (value == App.Settings.DailyBackup) return; App.Settings.DailyBackup = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public bool ReduceMotion
    {
        get => App.Settings.ReduceMotion;
        set { if (value == App.Settings.ReduceMotion) return; App.Settings.ReduceMotion = value; App.SettingsStore.Save(App.Settings); OnPropertyChanged(); }
    }

    public string StartPage
    {
        get => App.Settings.StartPage;
        set
        {
            if (value == App.Settings.StartPage || string.IsNullOrEmpty(value)) return;
            App.Settings.StartPage = value;
            App.SettingsStore.Save(App.Settings);
            OnPropertyChanged();
        }
    }

    //By leewheel 20270101 bug_350：说明类文本字号，切换即时生效（按钮/标题/导航不变）
    public string NoteFontScaleOption
    {
        get => App.Settings.NoteFontScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)) return;
            s = FontScaleService.NormalizeScale(s);
            if (Math.Abs(s - App.Settings.NoteFontScale) < 0.001) return;
            App.Settings.NoteFontScale = s;
            FontScaleService.Apply(s);
            App.SettingsStore.Save(App.Settings);
            OnPropertyChanged();
        }
    }
    //End By leewheel

    //By leewheel 20261228 「开始游戏」客户端位数二选一：32 = Ascension.exe，64 = CoA64.exe；切换后立即保存并刷新游戏页状态

    public string LaunchClientBits
    {
        get => App.Settings.ClientBits;
        set
        {
            if (value != "32" && value != "64") return;
            if (value == App.Settings.ClientBits) return;
            App.Settings.ClientBits = value;
            App.SettingsStore.Save(App.Settings);
            OnPropertyChanged();
            _ = _main.Play.RefreshClientAsync();
        }
    }
    //End By leewheel

    // ---------------------------------------------------------------- 命令
    public ICommand BrowseServerCommand { get; }
    public ICommand BrowseClientCommand { get; }
    public ICommand AddInstanceCommand { get; }
    public ICommand SwitchInstanceCommand { get; }
    public ICommand RemoveInstanceCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand ResetCommand { get; }

    //By leewheel 20261230 网络代理：每个玩家的梯子端口都不一样，这里由他自己填，绝不写死
    public ICommand TestProxyCommand { get; private set; }

    public string ProxyMode
    {
        get => string.IsNullOrWhiteSpace(App.Settings.ProxyMode) ? "auto" : App.Settings.ProxyMode;
        set
        {
            var v = (value ?? "auto").Trim().ToLowerInvariant();
            if (v != "auto" && v != "manual" && v != "direct") v = "auto";
            if (v == App.Settings.ProxyMode) return;
            App.Settings.ProxyMode = v;
            App.SettingsStore.Save(App.Settings);
            NetworkProxy.Configure(v, App.Settings.ProxyUrl);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProxyHint));
            RefreshProxyStatus();
        }
    }

    public string ProxyUrl
    {
        get => App.Settings.ProxyUrl ?? "";
        set
        {
            var v = LauncherSettings.NormalizeProxyUrl(value);
            // 允许输入过程中保留原样，保存时再规范化（否则玩家打一半就被改写很别扭）
            if ((App.Settings.ProxyUrl ?? "") == value) return;
            App.Settings.ProxyUrl = value;
            App.SettingsStore.Save(App.Settings);
            NetworkProxy.ApplyManual(ProxyMode, v);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProxyHint));
            RefreshProxyStatus();
        }
    }

    private string _proxyStatus = "";
    public string ProxyStatus { get => _proxyStatus; private set => Set(ref _proxyStatus, value); }

    public string ProxyHint
    {
        get
        {
            var mode = ProxyMode;
            if (mode == "direct") return "强制直连，不走任何代理。";
            if (mode == "manual")
                return string.IsNullOrWhiteSpace(LauncherSettings.NormalizeProxyUrl(ProxyUrl))
                    ? "请填写你梯子的本地地址，例如 127.0.0.1:7890（Clash）、127.0.0.1:10808（v2rayN）、127.0.0.1:1080（SS）。"
                    : "只用你填的地址，不自动识别。改完立即生效，不用重启启动器。";
            return "自动识别：优先用系统代理，其次试常见本地端口，都没有就直连。找不到时请切到「手动填写」。";
        }
    }

    public void RefreshProxyStatus()
    {
        try { ProxyStatus = "当前：" + NetworkProxy.TestAndDescribe(); }
        catch (Exception ex) { ProxyStatus = "当前：探测失败（" + ex.Message + "）"; }
    }
    //End By leewheel

    // ---------------------------------------------------------------- 游戏内时间
    public ICommand SaveClockCommand { get; }
    public ICommand LoadClockCommand { get; }

    //By leewheel 20261215 时钟是按国度分的：显示名 → 国度目录名（"" = 主服）
    public ObservableCollection<string> ClockTargets { get; } = new();
    private readonly System.Collections.Generic.Dictionary<string, string> ClockKeys = new();
    private string _clockTarget = "主服";
    public string ClockTarget
    {
        get => _clockTarget;
        set
        {
            if (!Set(ref _clockTarget, value)) return;
            LoadClock();
        }
    }
    public string ClockRealmKey => ClockKeys.TryGetValue(ClockTarget ?? "", out var k) ? k : "";

    //By leewheel 20261215 国度清单是异步读的：进设置页时补一遍，别只剩「主服」（按目录名去重）
    public void RefreshClockTargets()
    {
        foreach (var realm in _main.RealmsPage.Items)
        {
            if (string.IsNullOrEmpty(realm.Key) || ClockKeys.Values.Contains(realm.Key)) continue;
            var label = string.IsNullOrWhiteSpace(realm.Name) ? realm.Key : realm.Name;
            if (ClockTargets.Contains(label)) label = label + "（" + realm.Key + "）";
            ClockTargets.Add(label);
            ClockKeys[label] = realm.Key;
        }
        LoadClock();
    }

    private bool _clockFollowLocal = true;
    public bool ClockFollowLocal
    {
        get => _clockFollowLocal;
        set
        {
            if (!Set(ref _clockFollowLocal, value)) return;
            OnPropertyChanged(nameof(ClockFixed));
            OnPropertyChanged(nameof(ClockModeText));
        }
    }
    public bool ClockFixed { get => !_clockFollowLocal; set => ClockFollowLocal = !value; }

    private int _clockHour = 8;
    private int _clockMinute;
    private string _clockHourText = "8";
    private string _clockMinuteText = "0";

    //By leewheel 20261224 时钟时分输入用字符串承载（用户清空/输入过程中不红框不吞字），保存时按原版规则解析并夹在合法区间
    public string ClockHourText
    {
        get => _clockHourText;
        set { if (Set(ref _clockHourText, value)) { if (int.TryParse(value, out var h)) _clockHour = Math.Clamp(h, 0, 23); OnPropertyChanged(nameof(ClockModeText)); } }
    }
    public string ClockMinuteText
    {
        get => _clockMinuteText;
        set { if (Set(ref _clockMinuteText, value)) { if (int.TryParse(value, out var m)) _clockMinute = Math.Clamp(m, 0, 59); OnPropertyChanged(nameof(ClockModeText)); } }
    }
    public int ClockHour { get => _clockHour; set { value = Math.Clamp(value, 0, 23); if (Set(ref _clockHour, value)) { _clockHourText = value.ToString(); OnPropertyChanged(nameof(ClockHourText)); OnPropertyChanged(nameof(ClockModeText)); } } }
    public int ClockMinute { get => _clockMinute; set { value = Math.Clamp(value, 0, 59); if (Set(ref _clockMinute, value)) { _clockMinuteText = value.ToString(); OnPropertyChanged(nameof(ClockMinuteText)); OnPropertyChanged(nameof(ClockModeText)); } } }

    private bool _clockConfigured = true;
    public bool ClockConfigured { get => _clockConfigured; private set => Set(ref _clockConfigured, value); }

    public string ClockModeText => _clockFollowLocal ? "跟随电脑本地时间" : $"每天固定 {_clockHour:00}:{_clockMinute:00}";
    public string ClockFile => App.Clock.ConfFileFor(ClockRealmKey);

    private void LoadClock()
    {
        var state = App.Clock.Read(ClockRealmKey);
        ClockConfigured = state.Configured;
        _clockFollowLocal = state.Mode != 1;
        _clockHour = state.Hour;
        _clockMinute = state.Minute;
        _clockHourText = state.Hour.ToString();
        _clockMinuteText = state.Minute.ToString();
        OnPropertyChanged(nameof(ClockFollowLocal));
        OnPropertyChanged(nameof(ClockFixed));
        OnPropertyChanged(nameof(ClockHour));
        OnPropertyChanged(nameof(ClockMinute));
        OnPropertyChanged(nameof(ClockHourText));
        OnPropertyChanged(nameof(ClockMinuteText));
        OnPropertyChanged(nameof(ClockModeText));
        OnPropertyChanged(nameof(ClockFile));
    }

    private Task SaveClockAsync() => RunAsync("正在写入游戏内时间…", async () =>
    {
        if (!int.TryParse(_clockHourText?.Trim(), out var hour) || !int.TryParse(_clockMinuteText?.Trim(), out var minute))
        {
            Ui.Error("游戏内时间", "请把小时填成 0~23 的数字、分钟填成 0~59 的数字（例如 08 时 30 分）。");
            return;
        }
        hour = Math.Clamp(hour, 0, 23);
        minute = Math.Clamp(minute, 0, 59);
        _clockHour = hour; _clockMinute = minute;
        _clockHourText = hour.ToString(); _clockMinuteText = minute.ToString();
        OnPropertyChanged(nameof(ClockHour)); OnPropertyChanged(nameof(ClockMinute));
        OnPropertyChanged(nameof(ClockHourText)); OnPropertyChanged(nameof(ClockMinuteText));
        var state = App.Clock.Write(ClockFollowLocal ? 0 : 1, hour, minute, ClockRealmKey);
        _clockFollowLocal = state.Mode != 1;
        OnPropertyChanged(nameof(ClockFollowLocal));
        OnPropertyChanged(nameof(ClockFixed));
        OnPropertyChanged(nameof(ClockModeText));
        Ui.Toast($"游戏内时间已保存：{state.Text}（重启世界服生效）", "ok");
        await Task.CompletedTask;
    });

    public void ReloadPaths()
    {
        OnPropertyChanged(nameof(ServerDir));
        OnPropertyChanged(nameof(ClientDir));
    }

    private void RebuildInstances()
    {
        Instances.Clear();
        if (Instances.Count == 0) Instances.Add("（当前）" + App.Paths.ServerDir);
        foreach (var path in App.Settings.Instances) Instances.Add(path);
    }

    private Task BrowseServerAsync() => RunAsync("正在切换服务端目录…", async () =>
    {
        var dir = Ui.PickFolder("选择服务端目录（含 worldserver.exe 的那一层）", App.Paths.ServerDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        var normalized = AppPaths.NormalizeServerRoot(dir);
        if (!System.IO.File.Exists(System.IO.Path.Combine(normalized, "worldserver.exe")))
        {
            if (!Ui.Confirm("这里没有 worldserver.exe", "选中的目录里找不到 worldserver.exe，整合包可能不完整。还是用它吗？")) return;
        }
        App.SetServerDir(normalized);
        ReloadPaths();
        OnPropertyChanged(nameof(ConfigSource));
        _main.SettingsPage.ReloadPaths();
        await _main.RefreshAsync(true);
        Ui.Toast("服务端目录已更新", "ok");
    });

    private Task BrowseClientAsync() => RunAsync("正在切换客户端目录…", async () =>
    {
        var dir = Ui.PickFolder("选择游戏客户端目录（含 Data 的那一层）", App.Paths.ClientDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        App.SetClientDir(dir);
        ReloadPaths();
        await _main.Play.RefreshClientAsync();
        Ui.Toast("客户端目录已更新", "ok");
        await Task.CompletedTask;
    });

    private void AddInstance()
    {
        var dir = Ui.PickFolder("把哪个目录登记为备用实例？", App.Paths.ServerDir);
        if (string.IsNullOrWhiteSpace(dir)) return;
        var full = System.IO.Path.GetFullPath(dir);
        if (App.Settings.Instances.Any(i => string.Equals(i, full, StringComparison.OrdinalIgnoreCase))) return;
        if (App.Settings.Instances.Count >= 12) { Ui.Error("太多了", "最多登记 12 个实例。"); return; }
        App.Settings.Instances.Add(full);
        App.SettingsStore.Save(App.Settings);
        RebuildInstances();
        Ui.Toast("已登记实例", "ok");
    }

    private Task SwitchInstanceAsync(object parameter) => RunAsync("正在切换实例…", async () =>
    {
        var path = parameter as string;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("（当前）")) { Ui.Info("这是当前实例", "先在列表里选一个别的实例。"); return; }
        var normalized = AppPaths.NormalizeServerRoot(path);
        if (!System.IO.Directory.Exists(normalized)) { Ui.Error("目录不存在", normalized); return; }
        App.SetServerDir(normalized);
        ReloadPaths();
        await _main.RefreshAsync(true);
        Ui.Toast("已切换到 " + normalized, "ok");
    });

    private void RemoveInstance(object parameter)
    {
        var path = parameter as string;
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("（当前）")) return;
        App.Settings.Instances.RemoveAll(i => string.Equals(i, path, StringComparison.OrdinalIgnoreCase));
        App.SettingsStore.Save(App.Settings);
        RebuildInstances();
    }

    private void ResetAdvanced()
    {
        if (!Ui.Confirm("恢复默认设置", "会把启动器的界面设置恢复默认（路径和实例保留）。继续？")) return;
        App.Settings.StartWithWindows = false;
        App.Settings.StartServerOnOpen = false;
        App.Settings.MinimizeOnLaunch = true;
        App.Settings.TrayOnClose = false;
        App.Settings.Notifications = true;
        App.Settings.BetaUpdates = false;
        App.Settings.AutoCheckAddons = true;
        App.Settings.RestartWorldOnCrash = false;
        App.Settings.DailyBackup = false;
        App.Settings.ReduceMotion = false;
        App.Settings.StartPage = "play";
        //By leewheel 20261228 恢复默认界面设置时客户端位数也回 32 位
        App.Settings.ClientBits = "32";
        //End By leewheel
        //By leewheel 20270101 恢复默认界面设置时说明文字也回默认字号
        App.Settings.NoteFontScale = FontScaleService.DefaultScale;
        FontScaleService.Apply(App.Settings.NoteFontScale);
        //End By leewheel
        App.SettingsStore.Save(App.Settings);
        ApplyStartWithWindows(false);
        OnPropertyChanged(string.Empty);
    }

    // ---------------------------------------------------------------- 开机自启
    private void ApplyStartWithWindows(bool enabled)
    {
        try
        {
            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKey, true);
            if (key == null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) key.SetValue("COALauncher", $"\"{exe}\"");
            }
            else if (key.GetValue("COALauncher") != null)
            {
                key.DeleteValue("COALauncher", false);
            }
        }
        catch (Exception ex)
        {
            App.Log.Warn("设置开机自启失败：" + ex.Message);
            Ui.Toast("设置开机自启失败：" + ex.Message, "warn");
        }
    }
}