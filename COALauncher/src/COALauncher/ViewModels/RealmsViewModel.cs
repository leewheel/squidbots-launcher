using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

public sealed class RealmModeItem
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public int DefaultBots { get; init; }
    public bool Exists { get; set; }
    public string StateText => Exists ? "已创建" : "未创建";
}

//By leewheel 20261214 国度页：多世界服（每个国度独立端口/配置/角色库），创建、启停、备份、重置
public sealed class RealmsViewModel : PageViewModel
{
    private readonly MainViewModel _main;

    public RealmsViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        foreach (var mode in RealmService.Modes)
            Modes.Add(new RealmModeItem { Key = mode.Key, Name = mode.Name, Description = mode.Description, DefaultBots = mode.DefaultBots });
        SelectedMode = Modes.FirstOrDefault();

        CreateCommand = new AsyncCommand(CreateAsync, () => SelectedMode != null && !SelectedMode.Exists && !IsBusy, ex => Ui.Error("建国度失败", ex.Message));
        RefreshCommand = new AsyncCommand(() => RefreshAsync(false), () => !IsBusy);
        StartAutostartCommand = new AsyncCommand(StartAutostartAsync, () => !IsBusy, ex => Ui.Error("启动国度失败", ex.Message));
        StopAllCommand = new AsyncCommand(StopAllAsync, () => !IsBusy, ex => Ui.Error("停止国度失败", ex.Message));
        EditMainCardCommand = new AsyncCommand(() => EditCardDialogAsync("coa"), () => !IsBusy, ex => Ui.Error("编辑卡片外观失败", ex.Message));
        _ = RefreshAsync(false);
    }

    public ICommand EditMainCardCommand { get; }

    private bool _suppressMainEco;
    private bool _mainEcoOn;
    public bool MainEcoOn
    {
        get => _mainEcoOn;
        set
        {
            if (!Set(ref _mainEcoOn, value) || _suppressMainEco) return;
            _ = SaveMainEcoAsync(value);
        }
    }

    //By leewheel 20261226 主服（CoA）自己的「跟随启动」开关（Royaumes\coa.json 的 autostart，默认开；与原版主服卡片的「随服务器启动」一致）：
    // 关掉后只要还有国度勾了跟随启动，一键开服只起 MySQL + 登录服 + 勾选的国度，不再起主服 worldserver。
    private bool _suppressMainAutostart;
    private bool _mainAutostart = true;
    public bool MainAutostart
    {
        get => _mainAutostart;
        set
        {
            if (!Set(ref _mainAutostart, value) || _suppressMainAutostart) return;
            _ = SaveMainAutostartAsync(value);
        }
    }

    private async Task SaveMainAutostartAsync(bool on)
    {
        try
        {
            App.Realms.SetCoaAutostart(on);
            Ui.Toast(on ? "主服已设为跟随启动：一键开服会启动主服世界服务器。"
                : "主服已取消跟随启动：一键开服只启动 MySQL、登录服务器和勾了「跟随启动」的国度，不再启动主服世界服务器。", "info");
        }
        catch (Exception ex)
        {
            Ui.Error("保存主服跟随启动失败", ex.Message);
            SyncMainAutostart();
        }
    }

    private void SyncMainAutostart()
    {
        _suppressMainAutostart = true;
        try { MainAutostart = App.Realms.CoaAutostart(); }
        catch { MainAutostart = true; }
        finally { _suppressMainAutostart = false; }
    }
    //End By leewheel

    private bool _mainEcoAsleep;
    public bool MainEcoAsleep { get => _mainEcoAsleep; private set => Set(ref _mainEcoAsleep, value); }

    private async Task SaveMainEcoAsync(bool on)
    {
        try
        {
            await App.Eco.SetEnabledAsync("coa", on);
            SyncMainEco();
            //By leewheel 20261230 旧版主服仍是轮询机制，只提示偏好，不假报即时运行态。
            Ui.Toast(on ? "已保存主服省电偏好；旧版按巡检周期请求机器人降载。" : "已保存关闭主服省电；旧版核心不会返回实际活跃比例。", "info");
            //End By leewheel
        }
        catch (Exception ex)
        {
            Ui.Error("保存主服省电模式失败", ex.Message);
            SyncMainEco();
        }
    }

    private void SyncMainEco()
    {
        var st = App.Eco.StatusOf("coa");
        _suppressMainEco = true;
        try { MainEcoOn = st.On; MainEcoAsleep = st.Asleep; }
        finally { _suppressMainEco = false; }
    }

    //By leewheel 20261224 原版 realm-card 齿轮弹窗：编辑游戏「选择服务器」里该国度卡片的名称/副标题/背景/简介/资料片
    public async Task EditCardDialogAsync(string key)
    {
        var title = key == "coa" ? "主服（COA）" : (Items.FirstOrDefault(i => i.Key == key)?.Name ?? key);
        var cards = App.RealmCards.Read();
        var current = cards.Realms.TryGetValue(key, out var found) ? found : App.RealmCards.DefaultFor(key);
        var def = App.RealmCards.DefaultFor(key);
        var perRealm = App.RealmCards.PerRealmSupported();

        var stack = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(0, 0, 6, 0) };
        System.Windows.Controls.TextBlock MakeLabel(string text) => new() { Text = text, Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["Text"], FontSize = 13, Margin = new System.Windows.Thickness(0, 10, 0, 4) };
        System.Windows.Controls.TextBlock MakeHint(string text) => new() { Text = text, Style = (System.Windows.Style)System.Windows.Application.Current.Resources["Small"], TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new System.Windows.Thickness(0, 0, 0, 4) };
        System.Windows.Controls.TextBox MakeInput(string value) => new() { Style = (System.Windows.Style)System.Windows.Application.Current.Resources["Input"], Text = value ?? "", MinHeight = 36, MaxLength = 24 };

        stack.Children.Add(MakeHint($"玩家在登录游戏「选择服务器」时看到的「{title}」卡片。保存后写入卡片配置；登录服正在运行时只重启登录服让它立即生效（不影响游戏内玩家）。"));
        stack.Children.Add(MakeLabel("游戏模式（固定 11 · Conquest of Azeroth）"));
        stack.Children.Add(MakeHint("为什么锁定 11：客户端只把模式 11 当作免费可进入；6（Wildcard）/ 9（Free-Pick）/ 12（Reborn）等官方模式会让「选择服务器」跳到 ascension.gg/shop 商店。模式名文字由下面的简介文本决定。"));
        var modeBox = new System.Windows.Controls.ComboBox { Style = (System.Windows.Style)System.Windows.Application.Current.Resources["ComboDark"], MinHeight = 36, IsEnabled = false };
        modeBox.Items.Add("11 · Conquest of Azeroth");
        modeBox.SelectedIndex = 0;
        stack.Children.Add(modeBox);

        stack.Children.Add(MakeLabel("服务器名（不含 - 号，最多 24 字）"));
        var nameBox = MakeInput(current.Name);
        stack.Children.Add(nameBox);
        if (key == "coa") stack.Children.Add(MakeHint("留空：自动使用「谁可以加入」里设置的服务器名（不含旧副标题）。"));
        stack.Children.Add(MakeLabel("副标题（显示在名字下面的小字，可留空）"));
        var subBox = MakeInput(current.Subtitle);
        stack.Children.Add(subBox);

        stack.Children.Add(MakeLabel("背景卡面（带 ★ 的背景图自带大标题，会替代文字服务器名）"));
        var imageBox = new System.Windows.Controls.ComboBox { Style = (System.Windows.Style)System.Windows.Application.Current.Resources["ComboDark"], ItemsSource = RealmCardsService.Images, DisplayMemberPath = "Label", SelectedValuePath = "Id", MinHeight = 36, SelectedValue = current.Image };
        stack.Children.Add(imageBox);

        stack.Children.Add(MakeLabel("卡片简介文本（客户端自带说明文字）"));
        var descBox = new System.Windows.Controls.ComboBox { Style = (System.Windows.Style)System.Windows.Application.Current.Resources["ComboDark"], ItemsSource = RealmCardsService.Descriptions, DisplayMemberPath = "Label", SelectedValuePath = "Id", MinHeight = 36, SelectedValue = current.Description };
        stack.Children.Add(descBox);
        if (!perRealm) stack.Children.Add(MakeHint("当前登录服核心不支持逐国度独立卡面/简介（缺少 .DescriptionSpell 支持），保存后生效的是游戏模式与服务器名。"));

        stack.Children.Add(MakeLabel("资料片图标（所有国度共用）"));
        var expBox = new System.Windows.Controls.ComboBox { Style = (System.Windows.Style)System.Windows.Application.Current.Resources["ComboDark"], ItemsSource = RealmCardsService.Expansions, DisplayMemberPath = "Label", SelectedValuePath = "Id", MinHeight = 36, SelectedValue = cards.Expansion };
        stack.Children.Add(expBox);

        // 恢复官方默认外观：把控件填回安全默认值（仍需点「保存外观」落盘）
        var resetBtn = new System.Windows.Controls.Button { Content = "填入官方默认外观（再点保存生效）", Style = (System.Windows.Style)System.Windows.Application.Current.Resources["BtnGhost"], HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new System.Windows.Thickness(0, 16, 0, 0) };
        resetBtn.Click += (_, _) =>
        {
            nameBox.Text = def.Name; subBox.Text = def.Subtitle;
            imageBox.SelectedValue = def.Image; descBox.SelectedValue = def.Description; expBox.SelectedValue = 0;
        };
        stack.Children.Add(resetBtn);

        var savedOk = false;
        Ui.ShowForm($"列表卡片外观 · {title}", stack, "保存外观", () =>
        {
            try
            {
                var name = (nameBox.Text ?? "").Trim();
                var sub = (subBox.Text ?? "").Trim();
                foreach (var s in new[] { name, sub })
                {
                    if (s.Contains('-')) throw new InvalidOperationException("名称和副标题里不能带「-」号（客户端会把它当分隔符截断）。请把 - 改成空格或去掉。");
                    if (s.Length > 24) throw new InvalidOperationException("名称/副标题不能超过 24 个字符。");
                }
                var data = App.RealmCards.Read();
                data.Expansion = expBox.SelectedValue is int ex ? ex : 0;
                data.Realms[key] = new RealmCardItem
                {
                    Mode = RealmCardsService.ClientMode,
                    Image = imageBox.SelectedValue as string ?? def.Image,
                    Description = descBox.SelectedValue is long lg ? lg : 0,
                    Name = name,
                    Subtitle = sub,
                };
                var shown = Task.Run(() => App.RealmCards.SaveAndApplyAsync(data, App.Network, App.Server)).GetAwaiter().GetResult();
                savedOk = true;
                Ui.Toast(shown == "now" ? "已保存卡片外观并重启登录服：重开游戏里的服务器列表即可看到新卡片。"
                    : shown == "later" ? "已保存卡片外观：登录服配置已更新，下次启动登录服后生效。"
                    : "已保存卡片外观：下次启动服务器时生效。", "ok");
                return true;
            }
            catch (Exception ex)
            {
                Ui.Error("保存卡片外观失败", ex.Message);
                return false;
            }
        });
        await Task.CompletedTask;
        if (savedOk) await RefreshAsync(true);
    }

    public ObservableCollection<RealmItemViewModel> Items { get; } = new();
    public ObservableCollection<RealmModeItem> Modes { get; } = new();

    private RealmModeItem _selectedMode;
    public RealmModeItem SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (!Set(ref _selectedMode, value)) return;
            if (value != null) NewBots = value.DefaultBots.ToString();
            NewName = value?.Key == "living" ? "" : value?.Name ?? "";
            OnPropertyChanged(nameof(CanEditName));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool CanEditName => SelectedMode?.Key == "living";

    private string _newName = "";
    public string NewName { get => _newName; set => Set(ref _newName, value); }

    private string _newBots = "150";
    public string NewBots { get => _newBots; set => Set(ref _newBots, value); }

    public ICommand CreateCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand StartAutostartCommand { get; }
    public ICommand StopAllCommand { get; }

    public int RunningCount => Items.Count(i => i.State == "running");

    public string Summary => Items.Count == 0
        ? "还没有国度。右侧选一种玩法，点「创建国度」开始。"
        : $"{Items.Count} 个国度，{RunningCount} 个在运行。每个国度有自己的端口、配置和角色库，互不影响。";

    //By leewheel 20261226 国度刷新单飞：主轮询、切页目标刷新、启服回调并发进来时共用同一次拉取，不重复枚举端口与进程
    private readonly object _refreshGate = new();
    private Task _refreshJob;

    public Task RefreshAsync(bool silent)
    {
        lock (_refreshGate)
        {
            if (_refreshJob is { IsCompleted: false }) return _refreshJob;
            _refreshJob = RefreshCoreAsync(silent);
            return _refreshJob;
        }
    }

    private async Task RefreshCoreAsync(bool silent)
    {
        try
        {
            var list = await App.Realms.ListAsync();
            //By leewheel 20261230 鲜活国度刷新时读回真实省电状态；控制台不可用时不阻塞国度列表。
            var living = list.FirstOrDefault(r => r.Key == "living");
            if (living?.State is "running" or "starting") _ = App.Eco.RefreshLivingAsync();
            else App.Eco.ClearLivingRuntime();
            //End By leewheel
            foreach (var realm in list)
            {
                //By leewheel 20261224 新建列表项时必须把新实例赋回局部变量 item，否则下一行 item.SyncEco 空引用导致全部国度加载失败
                var item = Items.FirstOrDefault(i => i.Key == realm.Key);
                if (item == null)
                {
                    item = new RealmItemViewModel(App, Ui, this, realm, EditCardDialogAsync, () => RefreshAsync(true));
                    Items.Add(item);
                }
                else item.Update(realm);
                //End By leewheel
                item.SyncEco(App.Eco.StatusOf(realm.Key));
            }
            SyncMainEco();
            SyncMainAutostart();//By leewheel 20261226 每次刷新同步主服跟随启动开关（读 Royaumes\coa.json）
            foreach (var stale in Items.Where(i => list.All(r => r.Key != i.Key)).ToList()) Items.Remove(stale);
            foreach (var mode in Modes) mode.Exists = list.Any(r => r.Key == mode.Key);
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(RunningCount));
            OnPropertyChanged(nameof(Modes));
            UiCommandRefresh.Request();
        }
        catch (Exception ex)
        {
            App.Log.Error($"读取国度失败：{ex}");
            if (!silent) Ui.Error("读取国度失败", ex.Message);
        }
    }
    //End By leewheel

    private Task CreateAsync() => RunAsync($"正在创建国度 {SelectedMode?.Name}…（要复制角色库结构，可能需要几分钟）", async () =>
    {
        var mode = SelectedMode;
        if (mode == null) return;
        if (!int.TryParse(NewBots, out var bots) || bots < 0 || bots > 2000)
            throw new InvalidOperationException("机器人数量要填 0 - 2000 之间的整数。");
        var progress = new Progress<string>(m => Ui.Toast(m, "info"));
        var realm = await App.Realms.CreateAsync(mode.Key, NewName, bots, progress);
        await RefreshAsync(true);
        Ui.Toast($"国度 {realm.Name} 创建完成，世界端口 {realm.WorldPort}", "ok");
    });

    private Task StartAutostartAsync() => RunAsync("正在启动所有标记了「跟随启动」的国度…", async () =>
    {
        var targets = Items.Where(i => i.Autostart && !i.Disabled && i.State == "stopped").ToList();
        if (targets.Count == 0) { Ui.Info("没有要启动的国度", "没有国度同时满足「跟随启动」且当前是停止状态。"); return; }
        foreach (var realm in targets)
        {
            Ui.Toast($"正在启动 {realm.Name}…", "info");
            await App.Realms.StartAsync(realm.Key, new Progress<string>(m => Ui.Toast(m, "info")));
        }
        await RefreshAsync(true);
        Ui.Toast("国度已启动", "ok");
    });

    private Task StopAllAsync() => RunAsync("正在停止所有国度…", async () =>
    {
        foreach (var realm in Items.Where(i => i.State is "running" or "starting"))
        {
            Ui.Toast($"正在停止 {realm.Name}…", "info");
            await App.Realms.StopAsync(realm.Key);
        }
        await RefreshAsync(true);
        Ui.Toast("国度已全部停止", "info");
    });
}