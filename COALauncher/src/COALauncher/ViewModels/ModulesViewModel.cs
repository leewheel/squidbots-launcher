using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;
using COALauncher.Views;

namespace COALauncher.ViewModels;

public sealed class RealmTarget : ObservableObject
{
    private string _key = "";
    public string Key { get => _key; set => Set(ref _key, value); }

    private string _label = "";
    public string Label { get => _label; set => Set(ref _label, value); }

    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
}

public sealed class RealmModuleRow
{
    public RealmModuleState State { get; set; }
    public string Id => State.Id;
    public string Label => State.Label;
    public string Hint => State.Hint;
    public string OriginText => State.Origin == "own" ? "仅此国度" : "沿用基础";
    public bool IsOwn => State.Origin == "own";
    public bool ToggleEnabled => Id != "multirace"; // 多种族已停用，国度模式同样置灰
    public string RestoreText => $"恢复沿用基础（当前{(State.CoaOn ? "开" : "关")}）";
}

//By leewheel 20261224 模块页 VM：严格对齐原版 modulesView（主服 8 张独立业务卡）+ realmModulesView（国度三层差异卡）
//  原 bug：主服把同一批模块既画成「模块总览卡」又画成「CoA 8 模块」卡片，同一开关同屏出现两次；已彻底去重。
public sealed class ModulesViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private readonly ObservableCollection<RealmTarget> _realmOptions = new();
    private readonly ObservableCollection<RealmModuleRow> _realmModules = new();

    public ModulesViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        RealmOptions = new System.Collections.ObjectModel.ReadOnlyObservableCollection<RealmTarget>(_realmOptions);
        RealmModules = new ReadOnlyObservableCollection<RealmModuleRow>(_realmModules);

        RefreshCommand = new AsyncCommand(() => RunAsync("刷新模块状态", ReloadAsync), onError: ex => Ui.Error("刷新模块状态失败", ex.Message));
        ToggleModuleCommand = new AsyncCommand(p => RunAsync("切换模块", () => ToggleModuleAsync((string)p)), onError: ex => Ui.Error("切换模块失败", ex.Message));
        RestoreModuleCommand = new AsyncCommand(p => RunAsync("恢复沿用基础", () => RestoreModuleAsync((string)p)), onError: ex => Ui.Error("恢复沿用失败", ex.Message));
        SelectRealmCommand = new AsyncCommand(p => SelectRealmAsync((string)p), onError: ex => Ui.Error("加载模块失败", ex.Message));
        ClientPatchCommand = new AsyncCommand(ToggleClientPatchAsyncSafe, onError: ex => Ui.Error("切换客户端补丁失败", ex.Message));
        MultiracePlanCommand = new AsyncCommand(PreviewMultiracePlanAsyncSafe, onError: ex => Ui.Error("生成计划失败", ex.Message));
        AhbotSettingsCommand = new AsyncCommand(OpenAhbotSettingsAsync, onError: ex => Ui.Error("打开拍卖行设置失败", ex.Message));
        EmptyAhbotCommand = new AsyncCommand(EmptyAhbotAsync, onError: ex => Ui.Error("清空拍卖行失败", ex.Message));
        DungeonDiffCommand = new AsyncCommand(p => ToggleDungeonDiffSafeAsync((string)p), onError: ex => Ui.Error("保存副本难度失败", ex.Message));
        EnchanterTierCommand = new AsyncCommand(p => ToggleEnchanterTierSafeAsync((string)p), onError: ex => Ui.Error("保存附魔档位失败", ex.Message));
        SaveEnchanterCostsCommand = new AsyncCommand(() => { SaveEnchanterCosts(); return Task.CompletedTask; });
        MindSettingsCommand = new AsyncCommand(() => { OpenMindSettings(); return Task.CompletedTask; });
    }

    private async Task SelectRealmAsync(string key)
    {
        var target = string.IsNullOrEmpty(key) ? "" : key;
        if (RealmKey != target) RealmKey = target;
        else await RunAsync("加载模块", ReloadAsync);
        foreach (var o in _realmOptions) o.IsCurrent = o.Key == target;
    }

    private async Task ToggleClientPatchAsyncSafe() => await RunAsync("切换多种族客户端补丁", ToggleClientPatchAsync);
    private async Task PreviewMultiracePlanAsyncSafe() => await RunAsync("生成多种族切换计划", PreviewMultiracePlanAsync);
    private async Task ToggleDungeonDiffSafeAsync(string diff) => await RunAsync("保存副本难度", () => ToggleDungeonDiffAsync(diff));
    private async Task ToggleEnchanterTierSafeAsync(string tier) => await RunAsync("保存附魔档位", () => ToggleEnchanterTierAsync(tier));

    public ReadOnlyObservableCollection<RealmTarget> RealmOptions { get; }
    public ReadOnlyObservableCollection<RealmModuleRow> RealmModules { get; }

    private string _realmKey = "";
    public string RealmKey
    {
        get => _realmKey;
        set
        {
            if (!Set(ref _realmKey, value ?? "")) return;
            NotifyState();
            _ = RunAsync("加载模块", ReloadAsync);
        }
    }

    private bool _hasRealmSelector;
    public bool HasRealmSelector { get => _hasRealmSelector; set => Set(ref _hasRealmSelector, value); }

    private bool _isRealmMode;
    public bool IsRealmMode { get => _isRealmMode; private set => Set(ref _isRealmMode, value); }

    private bool _isMainMode = true;
    public bool IsMainMode { get => _isMainMode; private set => Set(ref _isMainMode, value); }

    private string _realmBanner = "";
    public string RealmBanner { get => _realmBanner; private set => Set(ref _realmBanner, value); }

    private string _lockedModulesNote = "";
    public string LockedModulesNote { get => _lockedModulesNote; private set => Set(ref _lockedModulesNote, value); }

    private bool _hasLockedModules;
    public bool HasLockedModules { get => _hasLockedModules; private set => Set(ref _hasLockedModules, value); }

    private MainModulesStatus _s = new();
    private string _lockedRealmHint = "";
    public string LockedRealmHint { get => _lockedRealmHint; private set => Set(ref _lockedRealmHint, value); }

    public ICommand RefreshCommand { get; }
    public ICommand ToggleModuleCommand { get; }
    public ICommand RestoreModuleCommand { get; }
    public ICommand SelectRealmCommand { get; }
    public ICommand ClientPatchCommand { get; }
    public ICommand MultiracePlanCommand { get; }
    public ICommand AhbotSettingsCommand { get; }
    public ICommand EmptyAhbotCommand { get; }
    public ICommand DungeonDiffCommand { get; }
    public ICommand EnchanterTierCommand { get; }
    public ICommand SaveEnchanterCostsCommand { get; }
    public ICommand MindSettingsCommand { get; }

    public bool WorldRunning => _s.WorldRunning;
    public bool WorldStopped => !_s.WorldRunning;

    // SquidBots
    public bool SquidEnabled => _s.SquidEnabled;
    public bool SquidInstalled => _s.SquidInstalled;
    public string SquidStatusText => !_s.SquidInstalled ? "本服务端未安装 CoA Bots" : _s.SquidEnabled ? "已开启" : "已关闭";
    public bool SquidToggleEnabled => _s.SquidInstalled && !_s.WorldRunning;

    // Multirace
    public string MultiraceCoreText => _s.MultiraceCore ? "核心支持多种族 ✓" : "核心不支持多种族（worldserver.exe 未包含 CoACustomRaces.Enable）";
    public string DbcCountText => $"种族 DBC 文件：{_s.DbcCount} / {_s.DbcNeeded}" + (_s.DbcCount >= _s.DbcNeeded ? " ✓" : "");
    public string ClientPatchText => "客户端补丁：" + _s.ClientPatchText;
    public bool MultiraceEnabled => _s.MultiraceEnabled;
    public bool MultiraceBots => _s.MultiraceBots;
    public string MultiraceModeText => !_s.MultiraceEnabled ? "当前：关闭" : _s.MultiraceBots ? "当前：开启（包含机器人生成多种族）" : "当前：仅玩家开启（机器人不生成）";
    //By leewheel 20261227 多种族开关与相关操作统一置灰停用（仅保留状态只读展示）
    public bool MultiraceToggleEnabled => false;
    public bool CanToggleClientPatch => false;
    public string ClientPatchButtonText => _s.ClientPatchState is "yes" or "partial" ? "在游戏里关闭补丁（移除客户端补丁）" : "在游戏里启用补丁（安装客户端补丁）";
    public bool MultiraceScriptAvailable => _s.MultiraceScript;
    private string _multiracePlanText = "";
    public string MultiracePlanText { get => _multiracePlanText; private set => Set(ref _multiracePlanText, value); }

    // Ahbot
    public bool AhbotEnabled => _s.AhbotEnabled;
    public bool AhbotAvailable => _s.AhbotAvailable;
    public bool AhbotToggleEnabled => _s.AhbotAvailable && !_s.WorldRunning;
    public string AhbotRunHint => _s.WorldRunning ? "拍卖行参数修改后保存会立即执行 ahbot reload；开关与清空拍卖行需世界服按提示操作。" : "清空拍卖行需要世界服正在运行（通过远程控制台执行 ahbot empty）。";
    public bool CanEmptyAhbot => _s.AhbotAvailable && _s.WorldRunning;

    // Dungeon Clear
    public bool DungeonEnabled => _s.DungeonEnabled;
    public bool DungeonAvailable => _s.DungeonAvailable;
    public bool DungeonToggleEnabled => _s.DungeonAvailable && !_s.WorldRunning;
    public bool DungeonDifficultyVisible => _s.DungeonDifficultyKnown;
    public bool DiffNormal => _s.Difficulties.Any(d => d.Id == "normal" && d.Checked);
    public bool DiffHeroic => _s.Difficulties.Any(d => d.Id == "heroic" && d.Checked);
    public bool DiffMythic => _s.Difficulties.Any(d => d.Id == "mythic" && d.Checked);
    public string DifficultySummary => string.Join("、", _s.Difficulties.Where(d => d.Checked).Select(d => d.Label));
    public bool DifficultyButtonsEnabled => !_s.WorldRunning;

    // Enchanter
    public bool EnchanterEnabled => _s.EnchanterEnabled;
    public bool EnchanterAvailable => _s.EnchanterAvailable;
    public bool EnchanterToggleEnabled => _s.EnchanterAvailable && !_s.WorldRunning;
    public bool EnchanterTier60 => true;
    public bool EnchanterTier70 { get => _s.EnchanterTier70; private set { _s.EnchanterTier70 = value; OnPropertyChanged(); } }
    public bool EnchanterTier80 { get => _s.EnchanterTier80; private set { _s.EnchanterTier80 = value; OnPropertyChanged(); } }

    private string _cost60 = "1", _cost70 = "5", _cost80 = "10";
    public string Cost60Text { get => _cost60; set => Set(ref _cost60, value); }
    public string Cost70Text { get => _cost70; set => Set(ref _cost70, value); }
    public string Cost80Text { get => _cost80; set => Set(ref _cost80, value); }

    // Mind
    public bool MindAvailable => _s.MindAvailable;
    public bool MindInUse => _s.Mind != null && _s.Mind.Enable;
    public string MindUrlText => _s.Mind?.Url ?? "";
    public string MindModelText => _s.Mind?.Model ?? "";

    // Rotation
    public bool RotationEnabled => _s.RotationEnabled;
    public bool RotationAvailable => _s.RotationAvailable;
    public bool RotationToggleEnabled => _s.RotationAvailable && !_s.WorldRunning;
    public string RotationStatusText => !_s.RotationAvailable ? "当前服务端核心不支持（未找到 CoA.RotationAssist.Enable）" : _s.RotationEnabled ? "已开启" : "已关闭";

    // Manastorm
    public bool ManastormEnabled => _s.ManastormEnabled;
    public bool ManastormAvailable => _s.ManastormAvailable;
    public bool ManastormToggleEnabled => _s.ManastormAvailable && !_s.WorldRunning;

    public async Task ReloadAsync()
    {
        // 刷新国度下拉（保留当前选中项）
        var realms = await App.Realms.ListAsync();
        var keep = RealmKey;
        _realmOptions.Clear();
        _realmOptions.Add(new RealmTarget { Key = "", Label = "主服（基础）", IsCurrent = _realmKey == "" });
        foreach (var r in realms.OrderBy(r => r.Key))
            _realmOptions.Add(new RealmTarget { Key = r.Key, Label = string.IsNullOrWhiteSpace(r.Name) ? r.Key : $"{r.Name}（{r.Key}）", IsCurrent = _realmKey == r.Key });
        HasRealmSelector = _realmOptions.Count >= 2; // 与原版一致：已创建国度 < 2 时不显示国度选择条
        if (keep != "" && !_realmOptions.Any(o => o.Key == keep)) keep = "";
        if (_realmKey != keep) { _realmKey = keep; OnPropertyChanged(nameof(RealmKey)); }

        IsRealmMode = keep != "";
        IsMainMode = !IsRealmMode;
        LockedRealmHint = realms.FirstOrDefault(r => r.Key == keep)?.ModeName ?? "";
        RealmBanner = IsMainMode
            ? "当前查看：主服（基础）模块。其它国度默认沿用这里的基础值，除非某个国度单独改过。"
            : $"当前查看：{(_realmOptions.FirstOrDefault(o => o.Key == keep)?.Label ?? keep)} 的模块。「沿用基础」表示跟随主服；改动后只写入这个国度的 settings.json（下次启动生效）。";

        if (IsMainMode)
        {
            _s = await App.ModulesMain.StatusAsync();
            Cost60Text = _s.EnchanterCost60.ToString(CultureInfo.InvariantCulture);
            Cost70Text = _s.EnchanterCost70.ToString(CultureInfo.InvariantCulture);
            Cost80Text = _s.EnchanterCost80.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            var list = App.ServerConfig.ModulesOf(keep);
            // 与原版 realmModulesView 一致：origin === 'mode' 的卡不画开关，只在底部列出模块名
            var shown = list.Where(m => m.Origin != "mode").ToList();
            _realmModules.Clear();
            foreach (var m in shown) _realmModules.Add(new RealmModuleRow { State = m });
            var locked = list.Where(m => m.Origin == "mode").Select(m => m.Label).ToList();
            HasLockedModules = locked.Count > 0;
            LockedModulesNote = HasLockedModules
                ? $"由游戏模式决定（不单独开关，也不提供重复开关）：{string.Join("、", locked)}。" + (_lockedRealmHint.Length > 0 ? $"（当前游戏模式：{_lockedRealmHint}）" : "")
                : "";
        }
        NotifyState();
    }

    private void NotifyState()
    {
        foreach (var p in new[] { nameof(WorldRunning), nameof(WorldStopped), nameof(SquidEnabled), nameof(SquidInstalled), nameof(SquidStatusText), nameof(SquidToggleEnabled),
            nameof(MultiraceCoreText), nameof(DbcCountText), nameof(ClientPatchText), nameof(MultiraceEnabled), nameof(MultiraceBots), nameof(MultiraceModeText), nameof(MultiraceToggleEnabled),
            nameof(CanToggleClientPatch), nameof(ClientPatchButtonText), nameof(MultiraceScriptAvailable),
            nameof(AhbotEnabled), nameof(AhbotAvailable), nameof(AhbotToggleEnabled), nameof(AhbotRunHint), nameof(CanEmptyAhbot),
            nameof(DungeonEnabled), nameof(DungeonAvailable), nameof(DungeonToggleEnabled), nameof(DungeonDifficultyVisible), nameof(DiffNormal), nameof(DiffHeroic), nameof(DiffMythic), nameof(DifficultySummary), nameof(DifficultyButtonsEnabled),
            nameof(EnchanterEnabled), nameof(EnchanterAvailable), nameof(EnchanterToggleEnabled), nameof(EnchanterTier60), nameof(EnchanterTier70), nameof(EnchanterTier80),
            nameof(MindAvailable), nameof(MindInUse), nameof(MindUrlText), nameof(MindModelText),
            nameof(RotationEnabled), nameof(RotationAvailable), nameof(RotationToggleEnabled), nameof(RotationStatusText),
            nameof(ManastormEnabled), nameof(ManastormAvailable), nameof(ManastormToggleEnabled) }) OnPropertyChanged(p);
        OnPropertyChanged(nameof(RealmModules));
    }

    private async Task ToggleModuleAsync(string id)
    {
        if (id == "multirace") { Notify("多种族功能已停用，不可操作"); return; }
        var m = App.ModulesMain;
        if (IsRealmMode)
        {
            var cur = _realmModules.FirstOrDefault(r => r.Id == id)?.State;
            if (cur == null) return;
            await App.ServerConfig.SetModuleAsync(RealmKey, id, cur.On ? "off" : "on");
            Notify("已保存到该国度 settings.json，下次启动这个国度时生效");
            await ReloadAsync();
            return;
        }

        var s = await m.StatusAsync();
        if (s.WorldRunning && id != "ahbot" && id != "mind") throw new InvalidOperationException("主服世界服正在运行，请先停服再切换模块开关。");
        switch (id)
        {
            case "squidbots":
                m.SetSquidBots(!s.SquidEnabled);
                Notify($"SquidBots 随机机器人已{(s.SquidEnabled ? "关闭" : "开启")}（下次开服生效）");
                break;
            case "multirace":
            {
                var on = !s.MultiraceEnabled;
                if (s.MultiraceScript)
                {
                    var plan = await m.RunMultiraceScriptAsync(on, false);
                    if (!Ui.Confirm(on ? "开启多种族（客户端与服务端一起改）？" : "关闭多种族？", plan))
                    {
                        Notify("已取消切换多种族");
                        return;
                    }
                    var result = await m.RunMultiraceScriptAsync(on, true);
                    Ui.Info("多种族切换完成", result);
                }
                else
                {
                    m.SetMultiraceConf(on, on);
                    Notify(on ? "已写入多种族配置（CoACustomRaces.Enable = 1）" : "已关闭多种族配置");
                }
                break;
            }
            case "ahbot":
                m.SetAhbot(!s.AhbotEnabled);
                Notify($"拍卖行（ahbot）已{(s.AhbotEnabled ? "关闭" : "开启")}");
                break;
            case "dungeon":
                m.SetDungeon(!s.DungeonEnabled);
                Notify($"Dungeon Clear 已{(s.DungeonEnabled ? "关闭" : "开启")}（重启服务器后生效）");
                break;
            case "enchanter":
                m.SetEnchanter(!s.EnchanterEnabled);
                Notify($"附魔 NPC 已{(s.EnchanterEnabled ? "关闭" : "开启")}（下次开服生效）");
                break;
            case "rotation":
                m.SetRotation(!s.RotationEnabled);
                Notify($"输出循环助手已{(s.RotationEnabled ? "关闭" : "开启")}");
                break;
            case "manastorm":
                m.SetManastorm(!s.ManastormEnabled);
                Notify($"Manastorm 无尽模式已{(s.ManastormEnabled ? "关闭" : "开启")}");
                break;
        }
        await ReloadAsync();
    }

    private async Task RestoreModuleAsync(string id)
    {
        if (id == "multirace") { Notify("多种族功能已停用，不可操作"); return; }
        if (string.IsNullOrEmpty(RealmKey)) return;
        await App.ServerConfig.SetModuleAsync(RealmKey, id, "coa");
        Notify("已恢复沿用主服基础设置（删除此国度的差异项）");
        await ReloadAsync();
    }

    private async Task ToggleClientPatchAsync()
    {
        var on = _s.ClientPatchState is not ("yes" or "partial");
        if (on)
        {
            if (_s.DbcCount < _s.DbcNeeded) throw new InvalidOperationException($"种族 DBC 不足（{_s.DbcCount}/{_s.DbcNeeded}），服务端与客户端不能混装。");
            if (!Ui.Confirm("安装多种族客户端补丁？", "将启用客户端补丁目录下的多种族 MPQ 与 EsteriaAppearance.dll。其它补丁（patch-T、patch-Z、dinput8.dll）不会被动。")) return;
        }
        else if (!Ui.Confirm("关闭多种族客户端补丁？", "会把客户端补丁文件改名为 .disabled（不删除），下次需要时可重新启用。")) return;
        var msg = await Task.Run(() => App.ModulesMain.RunClientPatchAndConfAsync(on));
        Ui.Info("客户端补丁已更新", msg);
        await ReloadAsync();
    }

    private async Task PreviewMultiracePlanAsync()
    {
        var target = !_s.MultiraceEnabled;
        var plan = await App.ModulesMain.RunMultiraceScriptAsync(target, false);
        MultiracePlanText = plan;
        Notify("已生成切换计划预览（未实际执行，点击主开关并按确认才会执行）");
    }

    private async Task OpenAhbotSettingsAsync()
    {
        var realm = IsRealmMode ? RealmKey : "";
        await ModuleDialogs.ShowAhbotDialogAsync(Ui, App.ModulesMain, realm, async msg =>
        {
            Notify(msg);
            await ReloadAsync();
        });
    }

    private async Task EmptyAhbotAsync()
    {
        if (!Ui.Confirm("清空拍卖行？", "将通过游戏内远程控制台（RA）向正在运行的主服世界服发送 ahbot empty，把 Gavelgrin 机器人挂出的拍卖品清空（玩家正常上架的商品不受影响）。\n\n确定执行？")) return;
        var msg = await App.ModulesMain.EmptyAuctionAsync();
        Ui.Info("清空拍卖行结果", msg);
    }

    private async Task ToggleDungeonDiffAsync(string diff)
    {
        if (_s.WorldRunning) throw new InvalidOperationException("服务器正在运行，请先停服再改副本难度。");
        var list = new List<string>();
        foreach (var d in new[] { "normal", "heroic", "mythic" })
        {
            var has = _s.Difficulties.Any(x => x.Id == d && x.Checked);
            var want = d == diff ? !has : has;
            if (want) list.Add(d);
        }
        if (list.Count == 0) { Notify("至少要保留一种难度（普通、英雄、史诗三选一以上）。", "warn"); return; }
        App.ModulesMain.SetDungeonDifficulties(list);
        Notify("副本难度已保存（重启服务器后生效）");
        await ReloadAsync();
    }

    private async Task ToggleEnchanterTierAsync(string tier)
    {
        if (_s.WorldRunning) throw new InvalidOperationException("服务器正在运行，请先停服再改附魔档位。");
        if (tier == "60") return; // 原版 60 级恒勾选且不可取消
        var set = new List<string> { "60" };
        if (tier == "70" ? !_s.EnchanterTier70 : _s.EnchanterTier70) set.Add("70");
        if (tier == "80" ? !_s.EnchanterTier80 : _s.EnchanterTier80) set.Add("80");
        App.ModulesMain.SetEnchanterTiers(set);
        Notify("附魔档位已保存（重启服务器后生效）");
        await ReloadAsync();
    }

    public void SaveEnchanterCosts()
    {
        if (!_s.EnchanterAvailable || _s.WorldRunning) return;
        try
        {
            var c60 = ParseGold(Cost60Text, 1);
            var c70 = ParseGold(Cost70Text, 5);
            var c80 = ParseGold(Cost80Text, 10);
            if (c60 != _s.EnchanterCost60) App.ModulesMain.SetEnchanterCost("60", c60);
            if (c70 != _s.EnchanterCost70) App.ModulesMain.SetEnchanterCost("70", c70);
            if (c80 != _s.EnchanterCost80) App.ModulesMain.SetEnchanterCost("80", c80);
            if (c60 != _s.EnchanterCost60 || c70 != _s.EnchanterCost70 || c80 != _s.EnchanterCost80)
            {
                Notify("附魔价格已保存（重启服务器后生效）");
                _ = RunAsync("刷新附魔价格", ReloadAsync);
            }
        }
        catch (Exception ex) { Notify(ex.Message, "err"); _ = RunAsync("还原价格", ReloadAsync); }
    }

    private static int ParseGold(string text, int fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (!int.TryParse(text.Trim(), out var v) || v < 0 || v > 100000) throw new InvalidOperationException("附魔价格必须是 0 ~ 100000 之间的整数金币。");
        return v;
    }

    private void OpenMindSettings()
    {
        ModuleDialogs.ShowMindDialog(Ui, App.ModulesMain, async msg =>
        {
            Notify(msg);
            await ReloadAsync();
        });
    }

    //By leewheel 20261226 RefreshRealmTargets 加并发防重与 3 秒缓存，切页/主刷新同时触发时不重复拉进程端口表
    private bool _refreshingTargets;
    private DateTime _targetsAt = DateTime.MinValue;

    public async Task RefreshRealmTargets()
    {
        if (_refreshingTargets) return;
        if (DateTime.UtcNow - _targetsAt < TimeSpan.FromSeconds(3)) return;
        _refreshingTargets = true;
        try
        {
            await RefreshRealmTargetsCoreAsync();
            _targetsAt = DateTime.UtcNow;
        }
        catch { }
        finally { _refreshingTargets = false; }
    }

    private async Task RefreshRealmTargetsCoreAsync()
    {
        var realms = await App.Realms.ListAsync();
        _realmOptions.Clear();
        _realmOptions.Add(new RealmTarget { Key = "", Label = "主服（基础）", IsCurrent = _realmKey == "" });
        foreach (var r in realms.OrderBy(r => r.Key))
            _realmOptions.Add(new RealmTarget { Key = r.Key, Label = string.IsNullOrWhiteSpace(r.Name) ? r.Key : $"{r.Name}（{r.Key}）", IsCurrent = _realmKey == r.Key });
        HasRealmSelector = _realmOptions.Count >= 2;
        if (_realmKey != "" && !_realmOptions.Any(o => o.Key == _realmKey))
        {
            _realmKey = "";
            OnPropertyChanged(nameof(RealmKey));
        }
    }

    //By leewheel 20261226 切到模块页走 RunAsync 忙碌防重，避免连点/并发刷新叠加读取
    public async Task RefreshAsync() => await RunAsync("正在读取模块状态…", ReloadAsync);
}
//End By leewheel
