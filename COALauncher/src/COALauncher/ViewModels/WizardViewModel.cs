using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

//By leewheel 20261214 向导里的一个选项（同类里只能选一个）
public sealed class WizardChoice : ObservableObject
{
    private bool _selected;
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hint { get; set; } = "";
    public bool Advised { get; set; }
    public string AdvisedText => Advised ? "推荐" : "";
    public Action<WizardChoice> Pick { get; set; }
    public bool Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value) && value) Pick?.Invoke(this); }
    }
}

//By leewheel 20261214 汇总里的一条「键：旧值 → 新值」
public sealed class WizardChange
{
    public string Label { get; set; } = "";
    public string Key { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string File { get; set; } = "";
}

//By leewheel 20261214 开服向导：几个问题配好整个世界（只改服务端与机器人配置，绝不动角色与账号）
public sealed class WizardViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private readonly Dictionary<string, ConfSetting> _byKey = new(StringComparer.OrdinalIgnoreCase);
    private bool _loading;

    public WizardViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        //By leewheel 20261226 重读按钮改异步后台读配置，切走向导回来不再同步覆盖未保存草稿
        ReloadCommand = new RelayCommand(_ => _ = LoadAsync());
        ApplyCommand = new AsyncCommand(_ => ApplyAsync(), _ => CanApply);
        Each(Styles, ("living", "活的艾泽拉斯", "机器人从 1 到 60 级到处都有，城镇与副本立刻热闹", true),
                     ("selffound", "独狼自力更生", "机器人跟你一样从零长大，60 级才配好终局装备", false),
                     ("fresh", "从 1 级重新开始（送装备）", "机器人从 1 级开始，但服务端按等级发装备，轻松起步", false));
        Each(Pvp, ("pve", "和平", "野外没有机器人打你，战场照常", false),
                  ("some", "有点危险", "30% 机器人是高风险，只打高风险与战争模式玩家", true),
                  ("lots", "PvP 世界", "一半机器人是高风险，野外就是战场", false));
        Each(BgMode, ("off", "关", "", false), ("player", "只有玩家排队时", "", false), ("auto", "机器人自己排", "", true));
        Each(Scaling, ("normal", "原版难度", "", false), ("ascension", "随等级缩放", "", true));
        Each(Collect, ("all", "全部解锁", "外观、坐骑、小宠物一上线就全有", true), ("earn", "自己收集", "靠打怪做任务慢慢收集", false));
        //By leewheel 20261226 构造时不在 UI 线程同步 Load()（原实现读全部 conf 磁盘文件卡启动），改为首次进入时异步加载
    }

    // ---------------------------------------------------------------- 选项组
    public ObservableCollection<WizardChoice> Styles { get; } = new();
    public ObservableCollection<WizardChoice> BotsCounts { get; } = new();
    public ObservableCollection<WizardChoice> XpRates { get; } = new();
    public ObservableCollection<WizardChoice> BotXpRates { get; } = new();
    public ObservableCollection<WizardChoice> Pvp { get; } = new();
    public ObservableCollection<WizardChoice> BgMode { get; } = new();
    public ObservableCollection<WizardChoice> Scaling { get; } = new();
    public ObservableCollection<WizardChoice> Collect { get; } = new();
    public ObservableCollection<WizardChoice> Money { get; } = new();
    public ObservableCollection<WizardChoice> Languages { get; } = new();
    public ObservableCollection<WizardChange> Changes { get; } = new();

    public RelayCommand ReloadCommand { get; }
    public AsyncCommand ApplyCommand { get; }

    private void Each(ObservableCollection<WizardChoice> list, params (string value, string label, string hint, bool advised)[] items)
    {
        foreach (var (value, label, hint, advised) in items)
        {
            var choice = new WizardChoice { Value = value, Label = label, Hint = hint, Advised = advised };
            choice.Pick = picked =>
            {
                foreach (var item in list) if (!ReferenceEquals(item, picked)) item.Selected = false;
                if (Style != picked.Value && list == Styles) { }
                ApplyPick(list, picked.Value);
            };
            list.Add(choice);
        }
    }

    //By leewheel 20261227 所有选项组统一强制互斥：同组有且仅有一个 Selected=true
    //（原 Bug：BotsCounts/XpRates/BotXpRates/Money/Languages 的 Pick 委托没取消兄弟项，点过的按钮永久亮，最后全亮分不清当前值）
    private void Pick(ObservableCollection<WizardChoice> list, string value)
    {
        foreach (var item in list) item.Selected = item.Value == value;
    }

    private void ApplyPick(ObservableCollection<WizardChoice> list, string value)
    {
        foreach (var item in list) item.Selected = item.Value == value; // 同步视觉互斥（设为 false 不会再次触发 Pick，无递归）
        if (list == Styles) Style = value;
        else if (list == BotsCounts) Bots = value;
        else if (list == XpRates) Xp = value;
        else if (list == BotXpRates) BotXp = value;
        else if (list == Pvp) PvpMode = value;
        else if (list == BgMode) Bg = value;
        else if (list == Scaling) ScalingMode = value;
        else if (list == Collect) CollectMode = value;
        else if (list == Money) MoneyValue = value;
        else if (list == Languages) Lang = value;
        Recompute();
    }

    // ---------------------------------------------------------------- 选择结果
    private string _style = "living";
    public string Style { get => _style; set => Set(ref _style, value); }
    private string _bots = "500";
    public string Bots { get => _bots; set { if (Set(ref _bots, value)) Raise(nameof(BotsStatusHint)); } }

    // 第 2 节直接显示「当前生效」与「本次选择」对照，避免玩家只看胶囊高亮误以为已生效
    public string BotsStatusHint
    {
        get
        {
            var cur = Value("AiPlayerbot.MaxRandomBots");
            var curText = string.IsNullOrWhiteSpace(cur) ? "?" : cur;
            if (curText == Bots)
                return $"当前配置已是 {curText} 个；若刚改过 conf 仍需重启世界服 worldserver 才会重新读取。";
            return $"当前配置 {curText} 个 → 本次选择 {Bots} 个（要点「应用设置」写入配置并重启世界服后才会变）";
        }
    }
    private string _xp = "1";
    public string Xp { get => _xp; set => Set(ref _xp, value); }
    private string _botXp = "1";
    public string BotXp { get => _botXp; set => Set(ref _botXp, value); }
    private string _pvpMode = "some";
    public string PvpMode { get => _pvpMode; set => Set(ref _pvpMode, value); }
    private string _bg = "auto";
    public string Bg { get => _bg; set => Set(ref _bg, value); }
    private string _scalingMode = "ascension";
    public string ScalingMode { get => _scalingMode; set => Set(ref _scalingMode, value); }
    private string _collectMode = "all";
    public string CollectMode { get => _collectMode; set => Set(ref _collectMode, value); }
    private string _moneyValue = "0";
    public string MoneyValue { get => _moneyValue; set => Set(ref _moneyValue, value); }
    private string _lang = "-1";
    public string Lang { get => _lang; set => Set(ref _lang, value); }

    private bool _around = true;
    public bool Around { get => _around; set { if (Set(ref _around, value)) Recompute(); } }
    private bool _lfg = true;
    public bool Lfg { get => _lfg; set { if (Set(ref _lfg, value)) Recompute(); } }
    private bool _missions = true;
    public bool Missions { get => _missions; set { if (Set(ref _missions, value)) Recompute(); } }
    private string _missionCount = "3";
    public string MissionCount { get => _missionCount; set { if (Set(ref _missionCount, value)) Recompute(); } }
    private bool _questSync = true;
    public bool QuestSync { get => _questSync; set { if (Set(ref _questSync, value)) Recompute(); } }
    private bool _guildBank;
    public bool GuildBank { get => _guildBank; set { if (Set(ref _guildBank, value)) Recompute(); } }
    private bool _riding = true;
    public bool Riding { get => _riding; set { if (Set(ref _riding, value)) Recompute(); } }
    private bool _flights;
    public bool Flights { get => _flights; set { if (Set(ref _flights, value)) Recompute(); } }
    private bool _wear = true;
    public bool Wear { get => _wear; set { if (Set(ref _wear, value)) Recompute(); } }
    private bool _losses;
    public bool Losses { get => _losses; set { if (Set(ref _losses, value)) Recompute(); } }
    private bool _arenaAuto = true;
    public bool ArenaAuto { get => _arenaAuto; set { if (Set(ref _arenaAuto, value)) Recompute(); } }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private string _status = "点了「应用」才会写配置；角色、账号、小号一律不动。";
    public string Status { get => _status; private set => Set(ref _status, value); }

    public bool CanApply => Changes.Count > 0 && !IsBusy;

    //By leewheel 20261214 生活档：一键设成「原汁原味」或「舒服一点」
    public RelayCommand LifeAuthenticCommand => new(_ => { Flights = false; MoneyValue = "0"; Pick(Money, "0"); Wear = true; Recompute(); });
    public RelayCommand LifeComfortCommand => new(_ => { Flights = true; MoneyValue = "100000"; Pick(Money, "100000"); Wear = false; Recompute(); });

    // ---------------------------------------------------------------- 读数
    //By leewheel 20261226 异步加载重构：Overview 磁盘扫描放后台线程，回填 ObservableCollection 在 UI 线程继续；
    // 首次进入自动加载一次，切页返回不覆盖玩家已选但未点「应用」的草稿，手动点重读才强制重读。
    private bool _loadedOnce;
    private bool _loadingFromDisk;

    public Task EnsureLoadedAsync() => _loadedOnce ? Task.CompletedTask : LoadAsync();

    public async Task LoadAsync()
    {
        if (_loadingFromDisk) return;
        _loadingFromDisk = true;
        try
        {
            var groups = await Task.Run(() => App.ServerConfig.Overview(""));
            ApplyGroups(groups);
            _loadedOnce = true;
        }
        catch (Exception ex)
        {
            App.Log.Warn("向导读取配置失败：" + ex.Message);
        }
        finally { _loadingFromDisk = false; }
    }

    public void Load()
    {
        try { ApplyGroups(App.ServerConfig.Overview("")); _loadedOnce = true; }
        catch { }
    }

    private void ApplyGroups(IReadOnlyList<ConfGroup> groups)
    {
        _loading = true;
        try
        {
            _byKey.Clear();
            foreach (var setting in groups.SelectMany(g => g.Settings))
            {
                if (!_byKey.ContainsKey(setting.Key)) _byKey[setting.Key] = setting;
            }

            // 用现有配置回填当前选择，玩家一进来看到的就是「现在是什么」
            Style = Value("AiPlayerbot.CoaSelfFound") == "1" ? "selffound"
                : Value("AiPlayerbot.DisableRandomLevels") == "1" ? "fresh" : "living";
            Bots = FirstNonEmpty(Value("AiPlayerbot.MaxRandomBots"), "500");
            Xp = FirstNonEmpty(Value("Rate.XP.Kill"), "1");
            BotXp = FirstNonEmpty(Value("AiPlayerbot.RandomBotXPRate"), "1");
            PvpMode = Value("AiPlayerbot.CoaRulesetForBots") == "0" ? "pve"
                : double.TryParse(Value("AiPlayerbot.CoaRulesetHighRiskPct"), out var pct) && pct >= 50 ? "lots" : "some";
            Bg = Value("AiPlayerbot.RandomBotJoinBG") == "0" ? "off" : Value("AiPlayerbot.RandomBotAutoJoinBG") == "0" ? "player" : "auto";
            ArenaAuto = Value("AiPlayerbot.RandomBotAutoJoinBGRatedArena2v2Count") != "0";
            ScalingMode = Value("CoA.CreatureScaling.Enable") == "1" ? "ascension" : "normal";
            CollectMode = Value("CoA.UnlockAllVanity") == "0" ? "earn" : "all";
            MoneyValue = FirstNonEmpty(Value("StartPlayerMoney"), "0");
            Around = Value("AiPlayerbot.OnlineSelection.FollowPlayerLevels") != "0";
            Lfg = Value("AiPlayerbot.RandomBotJoinLfg") != "0";
            Missions = Value("AiPlayerbot.Missions.Enable") != "0";
            MissionCount = FirstNonEmpty(Value("AiPlayerbot.Missions.MaxPerPlayer"), "3");
            QuestSync = Value("AiPlayerbot.SyncQuestWithPlayer") != "0";
            GuildBank = Value("AiPlayerbot.GuildBankDeposit.Enable") == "1";
            Riding = Value("CoA.MaxRidingFromStart") != "0";
            Flights = Value("InstantFlightPaths") == "1";
            Wear = Value("DurabilityLoss.OnDeath") != "0";
            Losses = Value("HighRisk.Losses") == "1";
            Lang = FirstNonEmpty(Value("AiPlayerbot.BotTextLocale"), "-1");

            // 机器人数与倍率的候选
            BotsCounts.Clear();
            foreach (var n in new[] { "100", "250", "500", "1000", "1500", "2000" })
                BotsCounts.Add(new WizardChoice { Value = n, Label = n, Pick = c => ApplyPick(BotsCounts, c.Value) });
            foreach (var list in new[] { XpRates, BotXpRates })
            {
                list.Clear();
                foreach (var n in new[] { "1", "2", "3", "5" })
                {
                    var target = list;
                    list.Add(new WizardChoice { Value = n, Label = $"× {n}", Advised = n == "1", Pick = c => ApplyPick(target, c.Value) });
                }
            }
            Money.Clear();
            foreach (var (value, label, advised) in new[] { ("0", "没钱（原汁原味）", true), ("10000", "1 金", false), ("100000", "10 金", false), ("1000000", "100 金", false) })
                Money.Add(new WizardChoice { Value = value, Label = label, Advised = advised, Pick = c => ApplyPick(Money, c.Value) });

            // 聊天语言直接用服务端设置里的候选项
            Languages.Clear();
            if (_byKey.TryGetValue("AiPlayerbot.BotTextLocale", out var langSetting))
            {
                foreach (var choice in langSetting.Choices)
                    Languages.Add(new WizardChoice { Value = choice.Value, Label = choice.Label, Pick = c => ApplyPick(Languages, c.Value) });
            }

            Pick(Styles, Style);
            Pick(BotsCounts, Bots);
            Pick(XpRates, Xp);
            Pick(BotXpRates, BotXp);
            Pick(Pvp, PvpMode);
            Pick(BgMode, Bg);
            Pick(Scaling, ScalingMode);
            Pick(Collect, CollectMode);
            Pick(Money, MoneyValue);
            Pick(Languages, Lang);
        }
        finally { _loading = false; }
        //By leewheel 20261227 必须在 _loading=false 之后再 Recompute：否则 Recompute 首行 if (_loading) return 直接跳过，
        // 导致刚应用完 LoadAsync() 重读后 Changes 里还残留上一笔改动、CanApply/Summary 不准。
        Recompute();
        Raise(nameof(BotsStatusHint));
    }

    private string Value(string key) => _byKey.TryGetValue(key, out var s) ? (s.Value ?? "").Trim() : "";
    private static string FirstNonEmpty(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    // ---------------------------------------------------------------- 计算改动
    private Dictionary<string, string> Wanted()
    {
        var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Style == "living") { want["AiPlayerbot.CoaSelfFound"] = "0"; want["AiPlayerbot.DisableRandomLevels"] = "0"; }
        if (Style == "selffound") { want["AiPlayerbot.CoaSelfFound"] = "1"; want["AiPlayerbot.DisableRandomLevels"] = "1"; want["AiPlayerbot.CoaSelfFoundBotsPercent"] = "20"; }
        if (Style == "fresh") { want["AiPlayerbot.CoaSelfFound"] = "0"; want["AiPlayerbot.DisableRandomLevels"] = "1"; want["AiPlayerbot.LevelBrackets.Enabled"] = "0"; }

        want["AiPlayerbot.MinRandomBots"] = Bots;
        want["AiPlayerbot.MaxRandomBots"] = Bots;
        if (Around)
        {
            want["AiPlayerbot.EnablePeriodicOnlineOffline"] = "1";
            want["AiPlayerbot.OnlineSelection.FollowPlayerLevels"] = "1";
            want["AiPlayerbot.OnlineSelection.LevelWindow"] = "5";
        }
        else want["AiPlayerbot.OnlineSelection.FollowPlayerLevels"] = "0";

        foreach (var key in new[] { "Rate.XP.Kill", "Rate.XP.Quest", "Rate.XP.Explore" }) want[key] = Xp;
        want["AiPlayerbot.RandomBotXPRate"] = BotXp;

        if (PvpMode == "pve") want["AiPlayerbot.CoaRulesetForBots"] = "0";
        if (PvpMode == "some")
        {
            want["AiPlayerbot.CoaRulesetForBots"] = "1";
            want["AiPlayerbot.CoaRulesetHighRiskPct"] = "30";
            want["AiPlayerbot.CoaRulesetWarModePct"] = "0";
        }
        if (PvpMode == "lots")
        {
            want["AiPlayerbot.CoaRulesetForBots"] = "1";
            want["AiPlayerbot.CoaRulesetHighRiskPct"] = "50";
        }

        want["AiPlayerbot.RandomBotJoinBG"] = Bg == "off" ? "0" : "1";
        want["AiPlayerbot.RandomBotAutoJoinBG"] = Bg == "auto" || (ArenaAuto && Bg != "off") ? "1" : "0";
        want["AiPlayerbot.RandomBotAutoJoinBGWSCount"] = Bg == "auto" ? "1" : "0";
        want["AiPlayerbot.RandomBotAutoJoinBGABCount"] = Bg == "auto" ? "1" : "0";
        want["AiPlayerbot.RandomBotAutoJoinBGRatedArena2v2Count"] = ArenaAuto && Bg != "off" ? "1" : "0";
        want["AiPlayerbot.RandomBotAutoJoinBGRatedArena3v3Count"] = ArenaAuto && Bg != "off" ? "1" : "0";

        want["AiPlayerbot.RandomBotJoinLfg"] = Lfg ? "1" : "0";
        want["AiPlayerbot.Missions.Enable"] = Missions ? "1" : "0";
        if (Missions) want["AiPlayerbot.Missions.MaxPerPlayer"] = MissionCount;
        want["AiPlayerbot.SyncQuestWithPlayer"] = QuestSync ? "1" : "0";
        want["AiPlayerbot.GuildBankDeposit.Enable"] = GuildBank ? "1" : "0";

        want["CoA.CreatureScaling.Enable"] = ScalingMode == "ascension" ? "1" : "0";
        want["CoA.UnlockAllVanity"] = CollectMode == "all" ? "1" : "0";
        want["CoA.UnlockLocalAppearanceCatalog"] = CollectMode == "all" ? "1" : "0";
        want["CoA.AutoCollectAppearances"] = "1";
        want["CoA.LearnOwnedCompanions"] = "1";
        want["CoA.MaxRidingFromStart"] = Riding ? "1" : "0";
        want["InstantFlightPaths"] = Flights ? "1" : "0";
        want["StartPlayerMoney"] = MoneyValue;
        want["DurabilityLoss.OnDeath"] = Wear ? "10" : "0";
        want["DurabilityLoss.OnSpiritResurrect"] = Wear ? "25" : "0";
        want["HighRisk.Losses"] = Losses ? "1" : "0";
        want["AiPlayerbot.BotTextLocale"] = Lang;
        return want;
    }

    private void Recompute()
    {
        if (_loading) return;
        Changes.Clear();
        var want = Wanted();
        var count = 0;
        foreach (var (key, value) in want)
        {
            if (!_byKey.TryGetValue(key, out var setting)) continue;      // 这版服务端没有的键，跳过而不是硬写
            var now = (setting.Value ?? "").Trim();
            var same = string.Equals(now, value, StringComparison.Ordinal) ||
                       (setting.Kind is "int" or "float" && double.TryParse(now, out var a) && double.TryParse(value, out var b) && Math.Abs(a - b) < 0.0001);
            if (same) continue;
            Changes.Add(new WizardChange
            {
                Label = string.IsNullOrEmpty(setting.Label) ? key : setting.Label,
                Key = key,
                From = string.IsNullOrEmpty(now) ? "（未设置）" : now,
                To = value,
                File = setting.File,
            });
            count++;
        }
        Summary = count == 0 ? "当前选择已全部写入配置文件（如刚写入，需重启世界服生效）。" : $"未写入改动：{count} 项设置待应用（点「应用设置」写入，写前自动备份）。";
        Raise(nameof(BotsStatusHint));
        Raise(nameof(CanApply));
        ApplyCommand.RaiseCanExecuteChanged();
    }

    private async Task ApplyAsync()
    {
        if (Changes.Count == 0) return;
        IsBusy = true;
        Status = "正在写入配置…";
        try
        {
            var list = new List<ConfSetting>();
            foreach (var change in Changes)
            {
                if (!_byKey.TryGetValue(change.Key, out var setting)) continue;
                setting.Value = change.To;      // Changed 由 Original 对比得出
                list.Add(setting);
            }
            var written = await App.ServerConfig.SaveAsync(list, "");
            Status = written > 0
                ? $"已写入 {written} 项到配置文件（{System.IO.Path.Combine(App.ServerConfig.ServerRoot, "configs", "modules", "playerbots.conf")}）。必须真正重启世界服 worldserver 才会生效；只重登角色或只重启登录服无效。"
                : "没有写入任何改动（当前配置已与选择一致）。";
            Notify(Status, "ok");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Status = "写入失败：" + ex.Message;
            Notify(Status, "err");
        }
        finally
        {
            IsBusy = false;
        }
    }
}