//By leewheel 20261224 配置页整体重写：严格对齐原版 settingsView 业务（三分层国度差异/搜索双段/配方草稿/导入预览/前缀卡/内存建议/历史备份/重建机器人）
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using COALauncher.Core;
using COALauncher.Services;

namespace COALauncher.ViewModels;

public sealed class ConfigRealmChip
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string SubText { get; set; } = "";
}

public sealed class ConfigTabItem : ObservableObject
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string SectionHeader { get; set; } = "";
    public bool HasSectionHeader => !string.IsNullOrEmpty(SectionHeader);
    private int _badge;
    public int BadgeCount
    {
        get => _badge;
        set { if (Set(ref _badge, value)) OnPropertyChanged(nameof(HasBadge)); }
    }
    public bool HasBadge => BadgeCount > 0;
}

public sealed class AllKeySection : ObservableObject
{
    public string Title { get; set; } = "";
    public List<ConfSetting> Items { get; set; } = new();
    public int Count => Items.Count;
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
}

//By leewheel 20261227 配置页右侧整页滚动的表头占位行：
// 顶部卡片/表头以前固定在列表上方（Auto 行或 MaxHeight=340 ScrollViewer），窗口不够高时把下面的参数列表挤成 0~5px 高导致无法滚动设置；
// 现在把表头作为虚拟化列表的第一项，跟参数行一起滚动，表头滚走以后整屏都是参数行（和原版整页滚动一致）
public sealed class ConfigTopRow { }            // 普通分组：顶部三卡 + 分组标题 + 内存建议 + Solo 提示
public sealed class ConfigSearchTopRow { }      // 搜索：顶部三卡 + 精选命中标题/无结果提示
public sealed class ConfigSearchRawHeadRow { }  // 搜索：.conf 其它参数键 标题
public sealed class ConfigAllKeysTopRow { }     // 全部参数：顶部三卡 + 配置文件/过滤框卡片
//End By leewheel

public sealed class ConfFileItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class ConfigViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private List<ConfGroup> _groups = new();
    private readonly List<ConfSetting> _flatSettings = new();
    private readonly Dictionary<ConfSetting, string> _settingGroups = new();
    private List<ConfSetting> _rawCache = new();
    private readonly Dictionary<string, ConfSetting> _rawById = new(StringComparer.OrdinalIgnoreCase);
    private List<AllKeyEntry> _indexCache;
    private bool _allKeysLoaded;
    private bool _loadingRealmTargets;
    private bool _loadingConfig;
    private bool _prefixLoadedOnce;
    private string _loadedRealmKey = null;
    private static readonly string[] QuickIds = { "coa-recommended", "fresh-level-1", "self-found-world", "bots-around-my-level", "rexxar-like" };

    public ConfigViewModel(AppServices app, Ui ui, MainViewModel main) : base(app, ui)
    {
        _main = main;
        SaveCommand = new AsyncCommand(SaveCoreWithToastAsync, () => IsDirty, ex => Ui.Error("保存失败", ex.Message));
        SaveRestartCommand = new AsyncCommand(SaveAndRestartAsync, () => IsDirty, ex => Ui.Error("保存并重启失败", ex.Message));
        DiscardCommand = new RelayCommand(DiscardChanges, () => IsDirty);
        ReloadCommand = new AsyncCommand(async () =>
        {
            if (IsDirty && !Ui.Confirm("放弃未保存的改动？", "重新读取会用磁盘上的已保存值覆盖当前未保存修改。确定继续？")) return;
            await LoadCoreAsync(RealmKey, false);
        }, null, ex => Ui.Error("重新读取失败", ex.Message));

        OpenLogsCommand = new RelayCommand(OpenLogs);
        HistoryCommand = new AsyncCommand(HistoryAsync, null, ex => Ui.Error("恢复历史备份失败", ex.Message));
        PurgeBotsCommand = new AsyncCommand(PurgeBotsAsync, null, ex => Ui.Error("重建机器人失败", ex.Message));

        SavePrefixCommand = new AsyncCommand(SavePrefixAsync, () => PrefixCanSave, ex => Ui.Error("修改机器人名字前缀失败", ex.Message));
        RetryPrefixCommand = new AsyncCommand(LoadPrefixAsync, null, ex => Ui.Error("读取前缀失败", ex.Message));

        ResetSettingCommand = new AsyncCommand(async p =>
        {
            if (p is not ConfSetting s || string.IsNullOrEmpty(RealmKey) || s.Locked) return;
            if (!Ui.Confirm("恢复沿用基础", $"把「{s.Label}」恢复为基础值（{s.CoaValue}）？这会立即去掉这个国度的单独改动。")) return;
            await App.ServerConfig.SaveRealmValuesAsync(RealmKey, new List<(string, string, string, string, bool)> { (s.File, s.Key, s.CoaValue, s.Kind, true) }, null);
            Ui.Toast("已恢复为基础值：" + s.Label, "ok");
            await LoadCoreAsync(RealmKey, true);
        }, null, ex => Ui.Error("恢复基础值失败", ex.Message));

        ApplyRecipeCommand = new RelayCommand(p => { if (p is ConfRecipe r) PrepareRecipe(r); }, p => p is ConfRecipe r && !r.Soon);
        FreshWorldCommand = new AsyncCommand(FreshWorldAsync, null, ex => Ui.Error("Fresh 世界处理失败", ex.Message));
        ApplyRamAdviceCommand = new RelayCommand(ApplyRamAdvice, () => RamSettingFound);

        OpenWizardCommand = new RelayCommand(() => _main.SelectedTab = "wizard");
        ExportCommand = new AsyncCommand(ExportAsync, null, ex => Ui.Error("导出配置档失败", ex.Message));
        ImportCommand = new AsyncCommand(ImportAsync, null, ex => Ui.Error("导入配置档失败", ex.Message));

        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        await RefreshRealmTargetsCoreAsync(false);
        await LoadCoreAsync("", false);
        _ = LoadPrefixSafeAsync();
    }

    // ---------------------------------------------------------------- 集合与绑定属性
    public ObservableCollection<ConfigRealmChip> RealmChips { get; } = new();
    public ObservableCollection<ConfigTabItem> Tabs { get; } = new();
    public ObservableCollection<ConfSetting> VisibleSettings { get; } = new();
    //By leewheel 20261227 三个面板各自把「表头占位行 + 参数行」合成一个虚拟化列表的数据源（整页一起滚动）
    public ObservableCollection<object> GroupRows { get; } = new();
    public ObservableCollection<object> SearchRows { get; } = new();
    public ObservableCollection<object> AllKeyRows { get; } = new();
    //End By leewheel
    public ObservableCollection<ConfSetting> SearchExplained { get; } = new();
    public ObservableCollection<ConfSetting> SearchRaw { get; } = new();
    public ObservableCollection<AllKeySection> AllKeySections { get; } = new();
    public ObservableCollection<ConfFileItem> Files { get; } = new();
    public ObservableCollection<ConfSetting> OwnChanges { get; } = new();

    private ConfigRealmChip _selectedRealmChip;
    public ConfigRealmChip SelectedRealmChip
    {
        get => _selectedRealmChip;
        set
        {
            if (!Set(ref _selectedRealmChip, value)) return;
            var target = value?.Key ?? "";
            OnPropertyChanged(nameof(RealmKey));
            OnPropertyChanged(nameof(IsRealm));
            OnPropertyChanged(nameof(IsMain));
            OnPropertyChanged(nameof(RealmTitle));
            if (!_loadingRealmTargets && target != _loadedRealmKey)
                _ = SwitchRealmAsync(target);
        }
    }

    private async Task SwitchRealmAsync(string target)
    {
        try
        {
            if (IsDirty && !Ui.Confirm("切换国度？", $"当前「{(string.IsNullOrEmpty(_loadedRealmKey) ? "主服" : _loadedRealmKey)}」还有 {ChangedCount} 项未保存改动，切换后将丢弃这些草稿。继续切换？"))
            {
                _loadingRealmTargets = true;
                SelectedRealmChip = RealmChips.FirstOrDefault(c => c.Key == (_loadedRealmKey ?? ""));
                _loadingRealmTargets = false;
                return;
            }
            await LoadCoreAsync(target, false);
        }
        catch (Exception ex) { Ui.Error("切换失败", ex.Message); }
    }

    public string RealmKey => SelectedRealmChip?.Key ?? "";
    public bool IsRealm => !string.IsNullOrEmpty(RealmKey);
    public bool IsMain => !IsRealm;
    public string RealmTitle => IsRealm ? $"国度：{SelectedRealmChip?.Label}" : "主服（基础配置）";

    private string _bannerText = "";
    public string BannerText { get => _bannerText; private set { if (Set(ref _bannerText, value)) OnPropertyChanged(nameof(ShowBanner)); } }
    public bool ShowBanner => !string.IsNullOrEmpty(BannerText);

    private ConfigTabItem _selectedTab;
    public ConfigTabItem SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!Set(ref _selectedTab, value)) return;
            OnPropertyChanged(nameof(SelectedTabId));
            RefreshViewFlags();
            ApplyFilter();
        }
    }
    public string SelectedTabId => SelectedTab?.Id ?? "";

    private string _search = "";
    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) { RefreshViewFlags(); ApplyFilter(); } }
    }

    private bool _isSearching;
    public bool IsSearching { get => _isSearching; private set { if (Set(ref _isSearching, value)) OnPropertyChanged(nameof(ShowPrefixCard)); } }
    private bool _isAllKeysTab;
    public bool IsAllKeysTab { get => _isAllKeysTab; private set => Set(ref _isAllKeysTab, value); }
    private bool _isPresetsTab;
    public bool IsPresetsTab { get => _isPresetsTab; private set => Set(ref _isPresetsTab, value); }
    private bool _isNormalTab;
    public bool IsNormalTab { get => _isNormalTab; private set => Set(ref _isNormalTab, value); }
    public bool ShowPrefixCard => !IsSearching && !IsAllKeysTab;

    private string _groupHeading = "";
    public string GroupHeading { get => _groupHeading; private set => Set(ref _groupHeading, value); }

    private string _changedText = "全部已保存";
    public string ChangedText { get => _changedText; private set => Set(ref _changedText, value); }
    private int _changedCount;
    public int ChangedCount { get => _changedCount; private set => Set(ref _changedCount, value); }
    public bool IsDirty => ChangedCount > 0;

    private bool _worldRunning;
    public bool WorldRunning
    {
        get => _worldRunning;
        private set { if (Set(ref _worldRunning, value)) { OnPropertyChanged(nameof(CanSaveRestart)); OnPropertyChanged(nameof(CanPurgeBots)); } }
    }
    private bool _realmRunning;
    public bool RealmRunning
    {
        get => _realmRunning;
        private set { if (Set(ref _realmRunning, value)) { OnPropertyChanged(nameof(CanSaveRestart)); OnPropertyChanged(nameof(CanPurgeBots)); } }
    }
    public bool CanSaveRestart => IsDirty && (IsRealm ? RealmRunning : WorldRunning);
    public bool CanPurgeBots => IsRealm ? !RealmRunning : (WorldRunning == false && _canPurgeMain);
    private bool _canPurgeMain;

    private string _hint = "数值改动先留在草稿，确认无误后点「保存」写回 conf。";
    public string Hint { get => _hint; private set => Set(ref _hint, value); }

    // 国度的「单独改动」面板
    private bool _changesExpanded = true;
    public bool ChangesExpanded { get => _changesExpanded; set => Set(ref _changesExpanded, value); }
    public bool ShowChangesPanel => IsRealm && !IsSearching;
    private int _ownChangesCount;
    public int OwnChangesCount { get => _ownChangesCount; private set { if (Set(ref _ownChangesCount, value)) { OnPropertyChanged(nameof(OwnChangesTitle)); OnPropertyChanged(nameof(HasOwnChanges)); } } }
    public string OwnChangesTitle => $"这个国度单独改过的设置：{OwnChangesCount} 项";
    public bool HasOwnChanges => OwnChangesCount > 0;

    // 搜索统计
    private int _searchExplainedCount;
    public int SearchExplainedCount { get => _searchExplainedCount; private set => Set(ref _searchExplainedCount, value); }
    private int _searchRawCount;
    public int SearchRawCount { get => _searchRawCount; private set => Set(ref _searchRawCount, value); }
    private string _searchRawMoreText = "";
    public string SearchRawMoreText { get => _searchRawMoreText; private set { if (Set(ref _searchRawMoreText, value)) OnPropertyChanged(nameof(HasSearchRawMore)); } }
    public bool HasSearchRawMore => !string.IsNullOrEmpty(SearchRawMoreText);
    public string SearchNoneText => "没有匹配的精选参数，请看下方文件里的其它参数键。";

    // 全部参数筛选
    private ConfFileItem _selectedFile;
    public ConfFileItem SelectedFile
    {
        get => _selectedFile;
        set { if (Set(ref _selectedFile, value)) ApplyAllKeysFilter(); }
    }
    private string _allKeyFilter = "";
    public string AllKeyFilter { get => _allKeyFilter; set { if (Set(ref _allKeyFilter, value)) ApplyAllKeysFilter(); } }
    private string _allKeyHint = "";
    public string AllKeyHint { get => _allKeyHint; private set => Set(ref _allKeyHint, value); }
    private string _allKeyMoreText = "";
    public string AllKeyMoreText { get => _allKeyMoreText; private set => Set(ref _allKeyMoreText, value); }

    // 机器人名字前缀
    private string _prefixCurrentText = "正在读取当前前缀…";
    public string PrefixCurrentText { get => _prefixCurrentText; private set => Set(ref _prefixCurrentText, value); }
    private string _prefixReasonText = "";
    public string PrefixReasonText { get => _prefixReasonText; private set { if (Set(ref _prefixReasonText, value)) { OnPropertyChanged(nameof(HasPrefixReason)); } } }
    public bool HasPrefixReason => !string.IsNullOrEmpty(PrefixReasonText);
    public string PrefixInputPrefixLengthNote => "2~12 个字符（汉字算 1 个，空格会自动去掉）。改完要重启服务器，才会统一应用到现有机器人；新创建的机器人立即用新前缀。";
    private bool _prefixOk;
    public bool PrefixOk { get => _prefixOk; private set { if (Set(ref _prefixOk, value)) OnPropertyChanged(nameof(PrefixCanSave)); } }
    private bool _prefixBusy;
    public bool PrefixBusy { get => _prefixBusy; private set => Set(ref _prefixBusy, value); }
    private string _prefixInput = "";
    public string PrefixInput
    {
        get => _prefixInput;
        set
        {
            if (Set(ref _prefixInput, value))
            {
                OnPropertyChanged(nameof(PrefixCountText));
                OnPropertyChanged(nameof(PrefixCanSave));
                UiCommandRefresh.Request();
            }
        }
    }
    public string PrefixCountText
    {
        get
        {
            var clean = CleanPrefix(PrefixInput);
            var n = new StringInfo(clean).LengthInTextElements;
            return $"{n}/12 字符（汉字算 1 个）";
        }
    }
    public bool PrefixCanSave
    {
        get
        {
            if (!PrefixOk || PrefixBusy) return false;
            var n = new StringInfo(CleanPrefix(PrefixInput)).LengthInTextElements;
            return n >= 2 && n <= 12;
        }
    }

    // 内存建议
    private string _ramAdviceText = "";
    public string RamAdviceText { get => _ramAdviceText; private set => Set(ref _ramAdviceText, value); }
    private string _ramTooManyText = "";
    public string RamTooManyText { get => _ramTooManyText; private set { if (Set(ref _ramTooManyText, value)) OnPropertyChanged(nameof(RamTooManyVisible)); } }
    public bool RamTooManyVisible => !string.IsNullOrEmpty(RamTooManyText);
    public bool ShowRamAdvice => SelectedTabId == "population" && !IsSearching;
    private bool RamSettingFound => _flatSettings.Any(s => s.Key == "AiPlayerbot.MaxRandomBots");

    public bool SelfFoundNoteVisible => SelectedTabId == "levels" && !IsSearching && SelfFoundOn();

    public List<ConfRecipe> QuickRecipes
    {
        get
        {
            var all = App.ServerConfig.Recipes;
            var list = all.Where(r => QuickIds.Contains(r.Id)).ToList();
            return list.Where(r => !r.Soon || all.Any(x => x.Id == "self-found-world")).ToList();
        }
    }

    public ICommand SaveCommand { get; }
    public ICommand SaveRestartCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand ReloadCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand HistoryCommand { get; }
    public ICommand PurgeBotsCommand { get; }
    public ICommand SavePrefixCommand { get; }
    public ICommand RetryPrefixCommand { get; }
    public ICommand ResetSettingCommand { get; }
    public ICommand ApplyRecipeCommand { get; }
    public ICommand FreshWorldCommand { get; }
    public ICommand ApplyRamAdviceCommand { get; }
    public ICommand OpenWizardCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }

    // ---------------------------------------------------------------- 国度目标列表（防重、防翻倍）
    public void RefreshRealmTargets()
    {
        //MainViewModel 切页时调用（同步签名兼容）
        _ = RefreshRealmTargetsSafeAsync();
    }

    private async Task RefreshRealmTargetsSafeAsync()
    {
        if (_loadingRealmTargets) return;
        _loadingRealmTargets = true;
        try { await RefreshRealmTargetsCoreAsync(true); }
        catch (Exception ex) { App.Log.Warn("配置页刷新国度列表失败：" + ex.Message); }
        finally { _loadingRealmTargets = false; }
    }

    private async Task RefreshRealmTargetsCoreAsync(bool refreshRunningState)
    {
        var realms = await App.Realms.ListAsync();
        var currentKey = SelectedRealmChip?.Key ?? _loadedRealmKey ?? "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };
        var next = new List<ConfigRealmChip> { new() { Key = "", Label = "主服", SubText = "基础设置（所有国度默认沿用这里的值）" } };
        foreach (var r in realms.Where(r => !string.IsNullOrWhiteSpace(r.Key)).OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(r.Key)) continue;
            var label = string.IsNullOrWhiteSpace(r.Name) ? r.Key : r.Name;
            if (next.Any(c => c.Label.Equals(label, StringComparison.OrdinalIgnoreCase))) label = $"{label}（{r.Key}）";
            next.Add(new ConfigRealmChip { Key = r.Key, Label = label, SubText = "目录：" + r.Key });
        }

        if (next.Count != RealmChips.Count || next.Where((c, i) => c.Key != RealmChips[i].Key).Any())
        {
            RealmChips.Clear();
            foreach (var item in next) RealmChips.Add(item);
        }
        _loadingRealmTargets = true;
        SelectedRealmChip = RealmChips.FirstOrDefault(c => c.Key == currentKey) ?? RealmChips.FirstOrDefault();
        _loadingRealmTargets = false;

        var others = RealmChips.Count - 1;
        BannerText = others <= 1 ? ""
            : (string.IsNullOrEmpty(currentKey)
                ? "这里的值同时也是其它国度的默认值，除非某个国度单独改过。"
                : "标着「沿用基础」的是基础设置里的值；改一项就变成这个国度自己的设置；带锁的是游戏模式强制规则。");
        OnPropertyChanged(nameof(ShowBanner));

        if (refreshRunningState) await RefreshRunningStatesAsync();
    }

    private async Task RefreshRunningStatesAsync()
    {
        try
        {
            var statuses = await App.Server.StatusAsync();
            WorldRunning = statuses.Any(s => s.Id == "world" && s.State == "running");
            _canPurgeMain = App.BotMaint.CanPurgeMainBots();
        }
        catch { WorldRunning = false; }
        try
        {
            if (IsRealm)
            {
                var all = await App.Realms.ListAsync();
                var me = all.FirstOrDefault(r => r.Key == RealmKey);
                RealmRunning = me != null && me.State is "running" or "starting";
            }
            else RealmRunning = false;
        }
        catch { RealmRunning = false; }
        OnPropertyChanged(nameof(CanPurgeBots));
        OnPropertyChanged(nameof(CanSaveRestart));
    }

    // ---------------------------------------------------------------- 加载配置与状态
    public async Task LoadAsync(string realmKey) => await LoadCoreAsync(realmKey ?? "", false);

    private async Task LoadCoreAsync(string realmKey, bool preserveDraft)
    {
        if (_loadingConfig) return;
        _loadingConfig = true;
        try
        {
            IsBusy = true;
            BusyText = "正在读取服务端配置…";
            var dictDraft = preserveDraft
                ? _flatSettings.Where(s => s.Changed).GroupBy(s => s.File + "|" + s.Key).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase)
                : null;
            //raw 草稿一并保留
            var rawDraft = preserveDraft
                ? _rawCache.Where(s => s.Changed).GroupBy(s => s.File + "|" + s.Key).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase)
                : null;

            var loaded = await Task.Run(() => App.ServerConfig.Overview(realmKey));
            _groups = loaded.ToList();
            _flatSettings.Clear();
            _depMapsDirty = true;
            _settingGroups.Clear();
            foreach (var g in _groups)
                foreach (var s in g.Settings)
                {
                    s.Edited = _ => OnSettingEdited(s);
                    s.PropertyChanged += OnSettingPropertyChanged;
                    _flatSettings.Add(s);
                    _settingGroups[s] = g.Label;
                    if (dictDraft != null && dictDraft.TryGetValue(s.File + "|" + s.Key, out var dv)) s.Value = dv;
                }

            if (!string.IsNullOrEmpty(realmKey))
            {
                //国度的 Index 不做可编辑缓存（非精选键只读），避免与主服缓存串用
                _rawCache = new List<ConfSetting>();
            }
            else if (!_allKeysLoaded)
            {
                await EnsureAllKeysLoadedAsync();
            }
            else
            {
                //刷新主服 raw 缓存的当前磁盘值，同时保留草稿
                var diskIndex = await Task.Run(() => App.ServerConfig.Index());
                RefreshRawValuesFromDisk(diskIndex, rawDraft);
            }

            if (_loadedRealmKey != realmKey)
            {
                Tabs.Clear();
                _loadedRealmKey = realmKey;
                BuildTabs();
            }
            else if (Tabs.Count == 0) BuildTabs();

            RecalcDirty();
            if (!string.IsNullOrEmpty(realmKey))
            {
                foreach (var rs in _rawCache)
                {
                    rs.LockReason = string.IsNullOrEmpty(OriginalLockReasonOf(rs)) ? "国度的全部参数仅用于查看；非精选参数请到主服页签修改。" : rs.LockReason;
                    rs.Origin = "managed";
                    rs.Raise("Locked"); rs.Raise("IsEnabled"); rs.Raise("LockText"); rs.Raise("LockReason");
                }
            }
            else
            {
                foreach (var rs in _rawCache)
                {
                    rs.LockReason = OriginalLockReasonOf(rs) ?? "";
                    rs.Origin = string.IsNullOrEmpty(rs.LockReason) ? "coa" : "managed";
                    rs.Raise("Locked"); rs.Raise("IsEnabled"); rs.Raise("LockText"); rs.Raise("LockReason");
                }
            }

            var prevTabId = SelectedTab?.Id;
            SelectedTab = Tabs.FirstOrDefault(t => t.Id == prevTabId) ?? Tabs.FirstOrDefault();
            RefreshViewFlags();
            ApplyFilter();

            Hint = string.IsNullOrEmpty(realmKey)
                ? $"主服设置：共 {_flatSettings.Count} 项精选参数。其它国度的默认值来自这里；改动先存草稿，点「保存」写入 conf（写前自动留备份）。"
                : $"国度「{SelectedRealmChip?.Label ?? realmKey}」：「沿用基础」直接跟随主服值，改动后写入 Royaumes\\{realmKey}\\settings.json 成为「仅此国度」；「由游戏模式决定」的项由模式锁定。";

            RefreshOwnChanges();
            await RefreshRunningStatesAsync();
            OnPropertyChanged(nameof(SelfFoundNoteVisible));
            OnPropertyChanged(nameof(CanPurgeBots));
            UiCommandRefresh.Request();
            if (!_prefixLoadedOnce) _ = LoadPrefixSafeAsync();
        }
        catch (Exception ex)
        {
            Ui.Error("读取配置失败", ex.Message);
        }
        finally
        {
            _loadingConfig = false;
            IsBusy = false;
            BusyText = "";
        }
    }

    private void BuildTabs()
    {
        Tabs.Clear();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var groupById = _groups.ToDictionary(g => g.Id, g => g, StringComparer.Ordinal);
        foreach (var sec in App.ServerConfig.Sections)
        {
            var secTabs = new List<ConfigTabItem>();
            foreach (var id in sec.GroupIds)
            {
                if (groupById.TryGetValue(id, out var g))
                {
                    secTabs.Add(new ConfigTabItem { Id = g.Id, Label = g.Label });
                    placed.Add(g.Id);
                }
            }
            if (secTabs.Count == 0) continue;
            secTabs[0].SectionHeader = sec.Label;
            foreach (var t in secTabs) Tabs.Add(t);
        }
        var rest = _groups.Where(g => !placed.Contains(g.Id)).Select(g => new ConfigTabItem { Id = g.Id, Label = g.Label }).ToList();
        rest.Add(new ConfigTabItem { Id = "allkeys", Label = "全部参数" });
        foreach (var t in rest) Tabs.Add(t);
        SelectedTab = Tabs.FirstOrDefault();
    }

    private void RefreshViewFlags()
    {
        var searching = (Search ?? "").Trim().Length >= 2;
        IsSearching = searching;
        IsAllKeysTab = !searching && SelectedTabId == "allkeys";
        IsPresetsTab = !searching && SelectedTabId == "presets";
        IsNormalTab = !searching && !IsAllKeysTab && !IsPresetsTab && SelectedTab != null;
        var grp = _groups.FirstOrDefault(g => g.Id == SelectedTabId);
        GroupHeading = grp?.Label ?? "";
        OnPropertyChanged(nameof(ShowPrefixCard));
        OnPropertyChanged(nameof(ShowChangesPanel));
        OnPropertyChanged(nameof(ShowRamAdvice));
        OnPropertyChanged(nameof(SelfFoundNoteVisible));
        OnPropertyChanged(nameof(QuickRecipes));
        UiCommandRefresh.Request();
    }

    private void ApplyFilter()
    {
        VisibleSettings.Clear();
        SearchExplained.Clear();
        SearchRaw.Clear();
        GroupRows.Clear();
        SearchRows.Clear();
        AllKeyRows.Clear();
        OnPropertyChanged(nameof(SelfFoundNoteVisible));
        if (SelectedTab == null) return;

        if (IsSearching)
        {
            var words = Fold(Search).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            bool Match(string hay) => words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
            var explained = _groups.SelectMany(g => g.Settings).Where(s => Match(Fold($"{s.Key} {s.Label} {s.Help}"))).ToList();
            foreach (var s in explained)
            {
                s.GroupLabel = _settingGroups.TryGetValue(s, out var gl) ? gl : "";
                s.IsOff = ComputeOff(s);
                s.RefreshDerived();
                SearchExplained.Add(s);
            }
            SearchExplainedCount = explained.Count;

            if (IsMain)
            {
                //异步确保 Index 已加载
                if (!_allKeysLoaded) _ = EnsureAllKeysThenRefreshSearchAsync();
                else FillSearchRaw(Match);
            }
            RebuildSearchRows();
            return;
        }

        if (IsAllKeysTab)
        {
            if (!_allKeysLoaded)
            {
                //By leewheel 20261227 索引还没读好也先显示表头（顶部卡片+过滤框），别让整个面板空掉
                RebuildAllKeyRows();
                _ = EnsureAllKeysThenRefreshAllKeysAsync();
            }
            else ApplyAllKeysFilter();
            return;
        }

        var current = _groups.FirstOrDefault(g => g.Id == SelectedTabId);
        if (current != null)
            foreach (var s in current.Settings)
            {
                s.GroupLabel = "";
                s.RefreshDerived();
                if (s.IsOffRowVisible) VisibleSettings.Add(s);
            }

        UpdateRamAdvice();
        OnPropertyChanged(nameof(SelfFoundNoteVisible));
        RebuildGroupRows();
    }

    //By leewheel 20261227 表头占位行 + 参数行合并为一个列表的数据源（用 Add 逐项加，避免 Clear 后多次 CollectionChanged 抖动）
    private void RebuildGroupRows()
    {
        GroupRows.Clear();
        GroupRows.Add(new ConfigTopRow());
        foreach (var s in VisibleSettings) GroupRows.Add(s);
    }

    private void RebuildSearchRows()
    {
        SearchRows.Clear();
        SearchRows.Add(new ConfigSearchTopRow());
        foreach (var s in SearchExplained) SearchRows.Add(s);
        if (IsMain && SearchRaw.Count > 0)
        {
            SearchRows.Add(new ConfigSearchRawHeadRow());
            foreach (var s in SearchRaw) SearchRows.Add(s);
        }
    }

    private void RebuildAllKeyRows()
    {
        AllKeyRows.Clear();
        AllKeyRows.Add(new ConfigAllKeysTopRow());
        foreach (var sec in AllKeySections) AllKeyRows.Add(sec);
    }
    //End By leewheel

    //By leewheel 20261226 配置页输入卡顿根治：
    // 旧版每次按键同时触发 OnSettingPropertyChanged(RecalcDirty) 与 OnSettingEdited(全表 O(N²) 扫描 + 全表 RefreshDerived + 第二次 RecalcDirty)，
    // 再加每次 RecalcDirty 对「Tab 数 × 几千项」重复 LINQ 过滤和全局 InvalidateRequerySuggested，单键延迟高达数百毫秒到数秒。
    // 现改为：主键索引字典 O(1) 定位总开关与受影响子项、只对状态真正变化的子项通知刷新、120ms 防抖合并徽章与按钮刷新。
    private Dictionary<string, ConfSetting> _masterByKeyExact;
    private Dictionary<string, ConfSetting> _masterByKeyLoose;
    private Dictionary<string, List<ConfSetting>> _dependentsByKey;
    private bool _depMapsDirty = true;
    private System.Windows.Threading.DispatcherTimer _dirtyTimer;

    private void EnsureDependencyMaps()
    {
        if (!_depMapsDirty && _dependentsByKey != null) return;
        _masterByKeyExact = new Dictionary<string, ConfSetting>(StringComparer.OrdinalIgnoreCase);
        _masterByKeyLoose = new Dictionary<string, ConfSetting>(StringComparer.OrdinalIgnoreCase);
        _dependentsByKey = new Dictionary<string, List<ConfSetting>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _flatSettings)
        {
            var fk = (item.File ?? "") + "|" + item.Key;
            if (!_masterByKeyExact.ContainsKey(fk)) _masterByKeyExact[fk] = item;
            if (!_masterByKeyLoose.ContainsKey(item.Key)) _masterByKeyLoose[item.Key] = item;
        }
        foreach (var item in _flatSettings)
        {
            if (string.IsNullOrWhiteSpace(item.OffKey)) continue;
            if (!_dependentsByKey.TryGetValue(item.OffKey, out var list)) { list = new List<ConfSetting>(); _dependentsByKey[item.OffKey] = list; }
            list.Add(item);
        }
        _depMapsDirty = false;
    }

    private ConfSetting FindMasterFast(ConfSetting s)
    {
        EnsureDependencyMaps();
        if (_masterByKeyExact.TryGetValue((s.File ?? "") + "|" + s.OffKey, out var exact)) return exact;
        return _masterByKeyLoose.TryGetValue(s.OffKey, out var loose) ? loose : null;
    }

    private bool ComputeOffFast(ConfSetting s)
    {
        if (string.IsNullOrWhiteSpace(s.OffKey) || s.OffValues == null || s.OffValues.Count == 0) return false;
        var master = FindMasterFast(s);
        if (master == null) return false;
        var v = (master.Value ?? "").Trim().ToLowerInvariant() switch { "true" => "1", "false" => "0", var other => other };
        return s.OffValues.Contains(v, StringComparer.OrdinalIgnoreCase);
    }

    private bool ComputeOff(ConfSetting s) => ComputeOffFast(s);

    private void OnSettingEdited(ConfSetting s)
    {
        EnsureDependencyMaps();
        // 只有作为别的参数 OffKey 总开关时才存在联动依赖，绝大多数参数输入连依赖循环都不用进
        if (_dependentsByKey.TryGetValue(s.Key, out var deps))
        {
            foreach (var item in deps)
            {
                var newOff = ComputeOffFast(item);
                if (item.IsOff != newOff)
                {
                    item.IsOff = newOff;
                    item.RefreshDerived();
                }
            }
        }
        RequestRecalcDirty();
        if (SelectedTabId == "population") UpdateRamAdvice();
        OnPropertyChanged(nameof(SelfFoundNoteVisible));
    }

    private void OnSettingPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConfSetting.Value) or nameof(ConfSetting.Original)) RequestRecalcDirty();
    }

    private void RequestRecalcDirty()
    {
        if (_dirtyTimer == null)
        {
            _dirtyTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _dirtyTimer.Tick += (_, _) => { _dirtyTimer.Stop(); RecalcDirty(); };
        }
        if (!_dirtyTimer.IsEnabled) _dirtyTimer.Start();
    }

    private void RecalcDirty()
    {
        if (_dirtyTimer != null && _dirtyTimer.IsEnabled) _dirtyTimer.Stop();
        var byGroup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var curatedDirty = 0;
        foreach (var s in _flatSettings)
        {
            if (!s.Changed) continue;
            curatedDirty++;
            var g = s.Group ?? "";
            byGroup.TryGetValue(g, out var c);
            byGroup[g] = c + 1;
        }
        var rawDirty = 0;
        if (IsMain) { foreach (var s in _rawCache) if (s.Changed && !IsCuratedKeyRaw(s)) rawDirty++; }
        ChangedCount = curatedDirty + rawDirty;
        ChangedText = ChangedCount == 0 ? "全部已保存" : $"{ChangedCount} 项未保存";
        foreach (var t in Tabs)
        {
            t.BadgeCount = t.Id == "allkeys"
                ? (IsMain ? rawDirty : 0)
                : (byGroup.TryGetValue(t.Id, out var bc) ? bc : 0);
        }
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSaveRestart));
        OnPropertyChanged(nameof(CanPurgeBots));
        UiCommandRefresh.Request();
    }
    //End By leewheel

    private void RefreshOwnChanges()
    {
        OwnChanges.Clear();
        if (IsRealm)
        {
            foreach (var s in _flatSettings.Where(s => s.Origin == "own").OrderBy(s => s.Group).ThenBy(s => s.Label))
                OwnChanges.Add(s);
        }
        OwnChangesCount = OwnChanges.Count;
        //By leewheel 20261224 原版 realm-changes：有单独改动默认展开，没有则收起
        ChangesExpanded = OwnChangesCount > 0;
        //End By leewheel
    }

    // ---------------------------------------------------------------- 全部参数 Index 与 raw 行
    private readonly HashSet<string> _curatedRawIds = new(StringComparer.OrdinalIgnoreCase);

    private async Task EnsureAllKeysLoadedAsync()
    {
        var index = await Task.Run(() => App.ServerConfig.Index());
        BuildRawCache(index);
        _indexCache = index;
        _allKeysLoaded = true;
        _sectionLookup.Clear();
        foreach (var e in index) _sectionLookup[e.File + "|" + e.Key] = e.Section ?? "";
        Files.Clear();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in index)
            if (seenFiles.Add(e.File))
                Files.Add(new ConfFileItem { Id = e.File, Name = Path.GetFileName(e.File) });
        if (SelectedFile == null && Files.Count > 0) SelectedFile = Files[0];
    }

    private void BuildRawCache(List<AllKeyEntry> index)
    {
        _rawCache = new List<ConfSetting>();
        _rawById.Clear();
        _curatedRawIds.Clear();
        var curatedSet = new HashSet<string>(App.ServerConfig.AllSettings.Select(s => s.File + "|" + s.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in index)
        {
            var setting = new ConfSetting
            {
                File = entry.File, Key = entry.Key, Group = "__allkeys__", Kind = entry.Kind,
                Label = entry.Key, Help = entry.Description ?? "", Default = entry.Default ?? "",
                Value = entry.Value ?? "", Original = entry.Value ?? "", CoaValue = entry.Value ?? "",
                LockReason = entry.LockedReason ?? "",
                Origin = string.IsNullOrEmpty(entry.LockedReason) ? "coa" : "managed",
            };
            setting.Edited = _ => OnSettingEdited(setting);
            setting.PropertyChanged += OnSettingPropertyChanged;
            _rawCache.Add(setting);
            _rawById[setting.File + "|" + setting.Key] = setting;
            _origLockReasons[setting.File + "|" + setting.Key] = entry.LockedReason ?? "";
            if (curatedSet.Contains(setting.File + "|" + setting.Key)) _curatedRawIds.Add(setting.File + "|" + setting.Key);
        }
    }
    private bool IsCuratedKeyRaw(ConfSetting raw) => _curatedRawIds.Contains(raw.File + "|" + raw.Key);

    private void RefreshRawValuesFromDisk(List<AllKeyEntry> diskIndex, Dictionary<string, string> draft)
    {
        foreach (var entry in diskIndex)
        {
            if (_rawById.TryGetValue(entry.File + "|" + entry.Key, out var s))
            {
                s.Original = entry.Value ?? "";
                s.Value = (draft != null && draft.TryGetValue(entry.File + "|" + entry.Key, out var dv)) ? dv : s.Original;
            }
        }
        //精选与 raw 同键时：若 raw 行也有改动但未在精选里改，统一合并进保存列表
    }

    private async Task EnsureAllKeysThenRefreshSearchAsync()
    {
        await EnsureAllKeysLoadedAsync();
        ApplyFilter();
        RecalcDirty();
    }

    private async Task EnsureAllKeysThenRefreshAllKeysAsync()
    {
        await EnsureAllKeysLoadedAsync();
        ApplyAllKeysFilter();
        RecalcDirty();
    }

    private void FillSearchRaw(Func<string, bool> match)
    {
        //原版 searchView：主服下半部分排除精选，只列其它文件键，最多显示 60 条
        var matches = _rawCache.Where(s => !IsCuratedKeyRaw(s) && match(Fold($"{s.Key} {s.Help} {s.File}"))).ToList();
        SearchRawCount = matches.Count;
        foreach (var s in matches.Take(60))
        {
            s.GroupLabel = "";
            SearchRaw.Add(s);
        }
        SearchRawMoreText = matches.Count > 60 ? $"还有 {matches.Count - 60} 条匹配：再加一个词缩小搜索范围。" : "";
    }

    private void ApplyAllKeysFilter()
    {
        AllKeySections.Clear();
        if (!_allKeysLoaded || SelectedFile == null)
        {
            //By leewheel 20261227 过滤/切文件时同步刷新「表头占位行 + 分组」列表
            RebuildAllKeyRows();
            return;
        }
        var words = Fold(AllKeyFilter).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        bool Match(ConfSetting s) => words.All(w =>
            Fold(s.Key).Contains(w, StringComparison.OrdinalIgnoreCase) ||
            Fold(s.Help).Contains(w, StringComparison.OrdinalIgnoreCase));

        var rows = _rawCache.Where(s => s.File == SelectedFile.Id && Match(s)).ToList();
        AllKeyHint = "这一页列出所选 .conf 文件里的每一个键：说明与默认值来自 .conf.dist，保存方式与其它页签一样。带锁的项由整合包或数据库账号管理不可改。" +
                     (IsRealm ? "（当前为国度：非精选文件键仅可查看，修改请到主服或精选页签进行。）" : "");
        if (rows.Count == 0)
        {
            AllKeyMoreText = "";
            RebuildAllKeyRows();
            return;
        }

        var grouped = rows.GroupBy(s => string.IsNullOrWhiteSpace(GetSectionFor(s)) ? "其它（未分节）" : GetSectionFor(s)).ToList();
        var openAll = words.Length > 0 || grouped.Count <= 4;
        var budget = 400;
        var hiddenOverflow = 0;
        foreach (var g in grouped)
        {
            var take = Math.Max(0, Math.Min(g.Count(), budget));
            budget -= take;
            hiddenOverflow += g.Count() - take;
            if (take == 0) continue;
            AllKeySections.Add(new AllKeySection
            {
                Title = g.Key,
                Items = g.Take(take).ToList(),
                IsExpanded = openAll || g.Count() < 80,
            });
        }
        AllKeyMoreText = hiddenOverflow > 0 ? $"列表较长，已显示前 {400 - Math.Max(0, budget)} 条匹配，还有 {hiddenOverflow} 条未展开：请输入过滤词缩小范围。" : "";
        RebuildAllKeyRows();
    }

    private readonly Dictionary<string, string> _sectionLookup = new(StringComparer.Ordinal);
    private string OriginalLockReasonOf(ConfSetting rs)
        => _origLockReasons.TryGetValue(rs.File + "|" + rs.Key, out var reason) ? reason : rs.LockReason;
    private readonly Dictionary<string, string> _origLockReasons = new(StringComparer.OrdinalIgnoreCase);

    private string GetSectionFor(ConfSetting s)
    {
        var k = s.File + "|" + s.Key;
        if (_sectionLookup.TryGetValue(k, out var sec)) return sec;
        return "";
    }

    // ---------------------------------------------------------------- 保存 / 放弃 / 重启
    private void DiscardChanges()
    {
        foreach (var s in _flatSettings) s.Value = s.Original;
        foreach (var s in _rawCache) s.Value = s.Original;
        ApplyFilter();
        RecalcDirty();
    }

    private async Task<int> SaveAllPendingAsync()
    {
        var merged = new Dictionary<string, ConfSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _flatSettings.Where(s => s.Changed))
            merged[s.File + "|" + s.Key] = s;
        if (IsMain)
            foreach (var s in _rawCache.Where(s => s.Changed && !s.Locked))
            {
                var k = s.File + "|" + s.Key;
                if (!merged.ContainsKey(k)) merged[k] = s;
            }
        var list = merged.Values.ToList();
        if (list.Count == 0) return 0;
        var n = await App.ServerConfig.SaveAsync(list, RealmKey, new Progress<string>(m => BusyText = m));
        //raw 缓存同步新原值
        foreach (var entry in _rawCache) entry.Original = entry.Value;
        foreach (var item in list) item.Original = item.Value;
        foreach (var s in _flatSettings) s.Original = s.Value;
        RecalcDirty();
        if (IsRealm)
        {
            //重读一次使「沿用基础/仅此国度」标签与最新 settings.json 对齐
            await RefreshRealmTargetsCoreAsync(false);
            await LoadCoreAsync(RealmKey, false);
        }
        return n;
    }

    private async Task SaveCoreWithToastAsync()
    {
        var count = await SaveAllPendingAsync();
        Ui.Toast(count > 0
            ? (IsRealm ? $"已保存 {count} 项国度的单独设置（写入 settings.json）。" : $"已保存 {count} 项主服设置（写入前已自动备份原 conf）。")
            : "没有需要保存的改动。",
            "ok");
    }

    private async Task SaveAndRestartAsync()
    {
        var wasRunningIds = (await App.Server.StatusAsync()).Where(s => s.State == "running" && s.Id is "mysql" or "auth" or "world").Select(s => s.Id).ToList();
        await SaveAllPendingAsync();
        if (IsRealm)
        {
            BusyText = "正在停止国度世界服…";
            await App.Realms.StopAsync(RealmKey);
            BusyText = "正在以新配置启动国度世界服…";
            await App.Realms.StartAsync(RealmKey, new Progress<string>(m => BusyText = m));
            Ui.Toast("这个国度已用新设置重新启动。", "ok");
        }
        else
        {
            foreach (var id in new[] { "world", "auth", "mysql" }.Where(wasRunningIds.Contains))
            {
                BusyText = $"正在停止服务 {id}…";
                await App.Server.StopAsync(id);
            }
            foreach (var id in new[] { "mysql", "auth", "world" }.Where(wasRunningIds.Contains))
            {
                BusyText = $"正在启动服务 {id}…";
                await App.Server.StartAsync(id);
            }
            Ui.Toast("主服已用新设置重新启动。", "ok");
        }
        await LoadCoreAsync(RealmKey, false);
    }

    // ---------------------------------------------------------------- 日志 / 历史记录 / 重建机器人
    private void OpenLogs()
    {
        var dir = string.IsNullOrEmpty(RealmKey)
            ? Path.Combine(App.Paths.ServerDir ?? "", "logs")
            : Path.Combine(App.Paths.ServerDir ?? "", "Royaumes", RealmKey, "Logs");
        Ui.OpenFolder(dir);
    }

    private async Task HistoryAsync()
    {
        var backups = App.ServerConfig.ConfigBackups();
        if (backups.Count == 0) { Ui.Info("历史记录", "还没有配置备份。每次点「保存」改动配置前，启动器都会自动留一份历史备份。"); return; }
        var chosen = Ui.PickFromList("历史记录：选择要恢复的保存版本", backups, b => b.Title, b => $"备份时间：{b.WhenText}　目录：{Path.GetFileName(b.Folder)}", "恢复这个版本");
        if (chosen == null) return;
        if (!Ui.Confirm("恢复配置备份？", $"会把 {chosen.FileCount} 个配置文件恢复为 {chosen.WhenText} 保存前的内容（当前状态也会先留备份）。继续？")) return;
        await App.ServerConfig.RestoreConfigBackupAsync(chosen.Stamp);
        Ui.Toast("已从历史备份恢复配置。", "ok");
        await LoadCoreAsync(RealmKey, false);
    }

    private async Task PurgeBotsAsync()
    {
        if (IsRealm) await RunRealmPurgeInteractiveAsync(RealmKey);
        else await RunMainPurgeInteractiveAsync();
    }

    private async Task RunMainPurgeInteractiveAsync()
    {
        if (WorldRunning) { Ui.Info("世界服正在运行", "请先关闭主服世界服（或让启动器处理），世界服运行中不能重建主服机器人。"); return; }
        if (!Ui.Confirm("重建主服的随机机器人？", "会删除主服所有随机机器人账号（你的玩家账号和角色完全保留），启动世界服时自动生成一批全新的 1 级机器人，并清理机器人挂单的拍卖行（真实玩家的拍品会退款返还）。\n\n过程可能要几十分钟，期间请保持启动器打开。确定开始？")) return;
        await RunAsync("正在重建主服机器人…（可在日志里查看进度）", async () =>
        {
            var msg = await App.BotMaint.PurgeMainBotsAsync(new Progress<string>(m => BusyText = m));
            Ui.Info("重建完成", msg);
        });
        await LoadCoreAsync(RealmKey, false);
    }

    private async Task RunRealmPurgeInteractiveAsync(string realmKey)
    {
        if (RealmRunning) { Ui.Info("国度正在运行", "请先关闭这个国度的世界服，再重建它的机器人。"); return; }
        if (!Ui.Confirm("重建这个国度的随机机器人？", $"会删除「{realmKey}」的随机机器人账号（玩家角色保留），并把机器人拍卖品退还给真实买家后生成全新机器人。\n\n过程可能要几十分钟，期间请保持启动器打开。确定开始？")) return;
        await RunAsync("正在重建国度的机器人…", async () =>
        {
            var msg = await App.BotMaint.PurgeRealmBotsAsync(realmKey, new Progress<string>(m => BusyText = m));
            Ui.Info("重建完成", msg);
        });
        await LoadCoreAsync(realmKey, false);
    }

    // ---------------------------------------------------------------- 机器人名字前缀（原版 botPrefixView）
    private async Task LoadPrefixSafeAsync()
    {
        try { await LoadPrefixAsync(); }
        catch (Exception ex) { PrefixOk = false; PrefixCurrentText = "读取失败：" + ex.Message; PrefixReasonText = "点「重试」重新读取。"; }
    }

    private async Task LoadPrefixAsync()
    {
        if (PrefixBusy) return;
        PrefixBusy = true;
        OnPropertyChanged(nameof(PrefixCanSave));
        PrefixCurrentText = "正在读取数据库里的前缀…";
        PrefixReasonText = "";
        try
        {
            var result = await Task.Run(() => App.BotMaint.GetBotPrefixAsync());
            _prefixLoadedOnce = true;
            if (result.Ok)
            {
                PrefixOk = true;
                PrefixInput = result.Prefix;
                PrefixCurrentText = $"当前前缀：「{result.Prefix}」（机器人会叫「{result.Prefix}」+ 各自的名字）";
            }
            else
            {
                PrefixOk = false;
                PrefixCurrentText = PrefixReasonFor(result.Reason, result.Message);
                PrefixReasonText = PrefixHintFor(result.Reason);
            }
        }
        catch (Exception ex)
        {
            PrefixOk = false;
            PrefixCurrentText = "读取失败：" + ex.Message;
            PrefixReasonText = "确认数据库已启动后点「重试」。";
        }
        finally
        {
            PrefixBusy = false;
            OnPropertyChanged(nameof(PrefixCanSave));
        }
    }

    private async Task SavePrefixAsync()
    {
        var clean = CleanPrefix(PrefixInput);
        var len = new StringInfo(clean).LengthInTextElements;
        if (len < 2 || len > 12) { Ui.Toast("前缀长度须为 2~12 个字符（汉字算 1 个，空格不算）", "warn"); return; }
        PrefixBusy = true;
        OnPropertyChanged(nameof(PrefixCanSave));
        try
        {
            var msg = await App.BotMaint.SetBotPrefixAsync(clean);
            PrefixInput = clean;
            Ui.Toast(msg, "ok");
            await LoadPrefixAsync();
        }
        finally { PrefixBusy = false; OnPropertyChanged(nameof(PrefixCanSave)); }
    }

    private static string CleanPrefix(string raw) => string.Join("", (raw ?? "").Where(c => !char.IsWhiteSpace(c)));

    private static string PrefixReasonFor(string reason, string fallback) => reason switch
    {
        "no-server" => "还没设置服务器目录，无法定位数据库。",
        "no-table" => "数据库里还没有存前缀的表。",
        "no-server-off" or "db-down" => "数据库当前连不上（可能服务器还没启动）。",
        "db-auth" => "数据库账号或密码不匹配，读不到前缀。",
        "db-no-schema" => "找不到主服的世界数据库（world 库配置有误）。",
        _ => string.IsNullOrWhiteSpace(fallback) ? "暂时读不到前缀。" : fallback,
    };

    private static string PrefixHintFor(string reason) => reason switch
    {
        "no-table" => "提示：先运行一次整合包更新，或正常启动一次服务器让它自动建表，然后再来点「重试」。",
        "no-server-off" or "db-down" => "提示：先在首页或「服务端」页把数据库（MySQL）启动起来，再点「重试」。",
        "no-server" => "请先在「设置」里指定服务端所在目录。",
        _ => "你可以点「重试」重新尝试读取。",
    };

    // ---------------------------------------------------------------- 配方与 Fresh 世界（原版 prepareRecipe / fresh-world：填进草稿后点保存）
    private void PrepareRecipe(ConfRecipe recipe)
    {
        if (recipe == null || recipe.Soon) return;
        if (recipe.Fresh)
        {
            _ = FreshWorldAsync(recipe);
            return;
        }
        var changed = ApplyRecipeToDraft(recipe, null);
        if (changed == 0) Ui.Toast($"「{recipe.Title}」：这些值当前已经是了，没有需要保存的改动。", "info");
        else Ui.Toast($"已准备好「{recipe.Title}」（{changed} 项改动已标黄）：请检查后点「保存」生效。", "ok");
    }

    private int ApplyRecipeToDraft(ConfRecipe recipe, string overrideXp)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ch in recipe.Changes) map[ch.Key] = ch.Value?.Trim().Trim('"') ?? "";
        if (overrideXp != null) map["AiPlayerbot.RandomBotXPRate"] = overrideXp;

        var changed = 0;
        foreach (var s in _flatSettings)
        {
            if (!map.TryGetValue(s.Key, out var target) || s.Locked) continue;
            var normTarget = target;
            if (string.Equals((s.Original ?? "").Trim(), normTarget, StringComparison.Ordinal)) s.Value = s.Original;
            else
            {
                // 若值未变也清空旧草稿
                s.Value = normTarget;
                changed++;
            }
        }
        RecalcDirty();
        ApplyFilter();
        return changed;
    }

    private async Task FreshWorldAsync() => await FreshWorldAsync(App.ServerConfig.Recipes.FirstOrDefault(r => r.Id == "fresh-level-1"));

    private async Task FreshWorldAsync(ConfRecipe recipe)
    {
        if (recipe == null) { Ui.Info("Fresh 世界", "当前配置目录里没有找到 Fresh 世界方案。"); return; }
        //找当前 AiPlayerbot.RandomBotXPRate 作为默认
        var xpSetting = _flatSettings.FirstOrDefault(s => s.Key == "AiPlayerbot.RandomBotXPRate");
        var currentXp = "1";
        if (xpSetting != null && double.TryParse(xpSetting.Value, out var xv)) currentXp = xv.ToString("0.##");
        var rates = new List<double> { double.Parse(currentXp, System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var r in new[] { 1.0, 1.5, 2.0, 3.0, 5.0 }) if (!rates.Contains(r)) rates.Add(r);
        rates.Sort();
        //把当前值放第一个，方便直接默认选它
        var curVal = rates.First(r => Math.Abs(r - double.Parse(currentXp, System.Globalization.CultureInfo.InvariantCulture)) < 0.001);
        rates.Remove(curVal);
        rates.Insert(0, curVal);

        if (!Ui.TryPickFromList("选择机器人经验倍率", rates, out var pickedRate, r => $"{r:0.##} 倍经验", r => Math.Abs(r - curVal) < 0.001 ? "当前设置值（默认）" : "Fresh 世界常用倍率", "下一步"))
            return;
        var rateText = pickedRate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        //By leewheel 20261224 对齐原版 freshWorldDialog 三选：Yes=重建世界 / No=仅改设置填入草稿 / Cancel=取消不做任何改动
        var goChoice = System.Windows.MessageBox.Show(
            $"【{recipe.Title}】\n\n机器人的一生都保持创建时的等级，只有把现有机器人重做一遍，新方案才会在游戏里显出来。\n\n" +
            $"· 是（Y）：立即保存这套设置（机器人经验 ×{rateText}）→ 备份数据库 → 删除并重建全部随机机器人 → 重新拉起世界服（几分钟，玩家角色保留）。\n" +
            "· 否（N）：仅把这套设置填入上方草稿（不保存、不动现有机器人，稍后自己点「保存」）。\n" +
            "· 取消：什么都不做。\n\n警告：已删除的随机机器人本身不可恢复（操作前会自动备份数据库）。",
            "开始 Fresh 新世界", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Warning);
        if (goChoice == System.Windows.MessageBoxResult.Cancel) return;
        var go = goChoice == System.Windows.MessageBoxResult.Yes;
        ApplyRecipeToDraft(recipe, rateText);
        if (!go)
        {
            Ui.Toast($"已准备好「{recipe.Title}」（倍率 {rateText}）：检查无误后点「保存」生效，现有机器人等级不变。", "info");
            return;
        }

        await RunAsync("Fresh 世界：正在备份并重建随机机器人…", async () =>
        {
            //先保存全部草稿（与原版 fresh-world 一致：保存设置后再备份删号）
            await SaveAllPendingAsync();
            //确保 MySQL 在运行，供备份读取
            var statuses = await App.Server.StatusAsync();
            var mysqlUp = statuses.Any(s => s.Id == "mysql" && s.State == "running");
            if (!mysqlUp) { await App.Server.StartAsync("mysql"); await Task.Delay(4000); }

            BusyText = "正在备份数据库（fresh-world）…";
            await App.Backup.CreateAsync(true, "fresh-world", new Progress<string>(m => BusyText = m));

            var mainWasWorld = (await App.Server.StatusAsync()).Any(s => s.Id == "world" && s.State == "running");
            if (IsRealm)
            {
                await RunRealmPurgeCoreDirectAsync(RealmKey);
            }
            else
            {
                await App.BotMaint.PurgeMainBotsAsync(new Progress<string>(m => BusyText = m));
                if (!mainWasWorld) { try { await App.Server.StartAsync("world"); } catch { } }
            }
            Ui.Toast("Fresh 世界完成：机器人正在按新方案从 1 级重新生成。", "ok");
        });
        await LoadCoreAsync(RealmKey, false);
    }

    private async Task RunRealmPurgeCoreDirectAsync(string realmKey)
    {
        await App.Realms.StopAsync(realmKey);
        await App.BotMaint.PurgeRealmBotsAsync(realmKey, new Progress<string>(m => BusyText = m));
        await App.Realms.StartAsync(realmKey, new Progress<string>(m => BusyText = m));
    }

    // ---------------------------------------------------------------- 内存建议（原版 ramAdvice）
    private void UpdateRamAdvice()
    {
        GetMem(out var totalMb, out var freeMb);
        if (totalMb <= 0) { RamAdviceText = ""; RamTooManyText = ""; return; }
        long advised = Math.Clamp((long)Math.Floor((totalMb - 4500 - 4000) / 7.0 / 50.0) * 50L, 0L, 3000L);
        string Gb(long mb) => (mb / 1024.0).ToString(mb < 10240 ? "0.0" : "0");
        RamAdviceText = $"这台电脑：{Gb(totalMb)} GB 内存（当前空闲 {Gb(freeMb)} GB） · " + (advised > 0 ? $"建议机器人数量不超过 {advised}（一个世界约 4.5 GB + 每个机器人约 7 MB）" : "内存偏紧，建议机器人保持 100 个以内并关闭其它大程序");

        var maxBotsSetting = _flatSettings.FirstOrDefault(s => s.Key == "AiPlayerbot.MaxRandomBots");
        int curBots = 0;
        if (maxBotsSetting != null) int.TryParse(maxBotsSetting.Value, out curBots);
        RamTooManyText = advised > 0 && curBots > advised
            ? $"当前设置的 {curBots} 个机器人超过这台电脑的建议上限（{advised}）：世界服可能出现卡顿或停止运行。"
            : "";
        UiCommandRefresh.Request();
    }

    private void ApplyRamAdvice()
    {
        var s = _flatSettings.FirstOrDefault(x => x.Key == "AiPlayerbot.MaxRandomBots");
        if (s == null || s.Locked) return;
        GetMem(out var totalMb, out _);
        long advised = Math.Clamp((long)Math.Floor((totalMb - 8500) / 7.0 / 50.0) * 50L, 0L, 3000L);
        s.Value = advised.ToString();
        ApplyFilter();
        Ui.Toast($"已把 MaxRandomBots 填为建议值 {advised}（点「保存」生效）", "ok");
    }

    private bool SelfFoundOn()
    {
        var s = _flatSettings.FirstOrDefault(x => x.Key == "AiPlayerbot.CoaSelfFound");
        return s != null && (s.Value ?? "").Trim() == "1";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static void GetMem(out long totalMb, out long freeMb)
    {
        totalMb = 0; freeMb = 0;
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref m))
            {
                totalMb = (long)(m.ullTotalPhys / 1048576UL);
                freeMb = (long)(m.ullAvailPhys / 1048576UL);
            }
        }
        catch { }
    }

    // ---------------------------------------------------------------- 配置档导入 / 导出（原版 profile-export / importProfileDialog）
    private async Task ExportAsync()
    {
        if (IsDirty) { Ui.Toast("请先保存或放弃你的未保存改动：配置档保存的是已经生效的值。", "warn"); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出配置档",
            FileName = $"squidbots-profile-{DateTime.Now:yyyy-MM-dd}.json",
            Filter = "配置档 (*.json)|*.json",
            DefaultExt = ".json",
        };
        if (dlg.ShowDialog() != true) return;
        //By leewheel 20261224 与原版 srvconf:exportProfile 一致：统一导出标准 squidbots-profile（含主服改动与网络联机设置），保证原版/WPF 双向互通
        var node = App.ServerConfig.ExportProfile("");
        {
            try
            {
                var net = App.Network.Read();
                if (net != null && net.Chosen)
                    node["network"] = new JsonObject { ["mode"] = net.Mode, ["address"] = net.Address, ["name"] = net.Name };
            }
            catch { }
        }
        await File.WriteAllTextAsync(dlg.FileName, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        var count = (node["settings"] as JsonArray)?.Count ?? 0;
        Ui.Info("配置档已导出", $"已保存 {count} 项设置到：\n{dlg.FileName}");
    }

    private async Task ImportAsync()
    {
        var file = Ui.PickFile("打开设置配置档", "配置档 (*.json)|*.json|所有文件 (*.*)|*.*");
        if (string.IsNullOrEmpty(file)) return;
        JsonObject data;
        try
        {
            var text = (await File.ReadAllTextAsync(file)).TrimStart('﻿');
            data = JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException("文件内容不是 JSON 对象。");
        }
        catch (Exception ex) when (ex is not InvalidOperationException) { throw new InvalidOperationException("读取 JSON 失败：" + ex.Message); }

        var preview = App.ServerConfig.ReadProfileForPreview(data, Path.GetFileName(file), RealmKey);
        //确保主服导入非精选 raw 键时 Index 已加载
        if (IsMain && !_allKeysLoaded) await EnsureAllKeysLoadedAsync();

        var skippedCount = 0;
        var pure = new List<(string Label, string File, string Old, string New, ConfSetting Target)>();
        foreach (var item in preview.Items)
        {
            if (item.Skip) { skippedCount++; continue; }
            var target = FindEditableSetting(item.File, item.Key, out var isRaw);
            if (target == null || target.Locked || (!IsMain && isRaw)) { skippedCount++; continue; }
            if (string.Equals((target.Value ?? "").Trim(), (item.NewValue ?? "").Trim(), StringComparison.Ordinal)) { skippedCount++; continue; }
            pure.Add((target.Label ?? target.Key, item.File, target.Value ?? "", item.NewValue ?? "", target));
        }

        if (pure.Count == 0) { Ui.Info("导入配置档", "没有需要导入的差异项。"); return; }

        //勾选框列表弹窗（对齐原版确认差异，但更进一步允许逐项勾选）
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = $"{preview.Name}：共 {pure.Count} 项与当前不同。勾选要准备的项后点「准备这些值」——它们只会填入草稿（标记未保存），由你检查后手动点「保存」才写盘。",
            Style = (Style)Application.Current.Resources["Body"], Margin = new Thickness(0, 0, 0, 10)
        });
        if (skippedCount > 0)
            body.Children.Add(new TextBlock { Text = $"另有 {skippedCount} 项因不存在于本机/被锁定/与当前相同而未列入。", Style = (Style)Application.Current.Resources["Small"], Margin = new Thickness(0, 0, 0, 10) });

        var cbs = new List<(CheckBox Box, ConfSetting Target, string NewVal)>();
        foreach (var p in pure)
        {
            var cb = new CheckBox { IsChecked = true, Margin = new Thickness(0, 4, 0, 2), Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Text"] };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = p.Label, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var diff = new TextBlock { Text = $"{p.File}　{p.Old} → {p.New}", Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Muted"], TextWrapping = TextWrapping.Wrap };
            Services.FontScaleService.BindNote(diff, 11);
            sp.Children.Add(diff);
            cb.Content = sp;
            body.Children.Add(cb);
            cbs.Add((cb, p.Target, p.New));
        }

        var includeNet = false;
        CheckBox netBox = null;
        if (preview.Network != null && IsMain)
        {
            netBox = new CheckBox { IsChecked = true, Margin = new Thickness(0, 10, 0, 0), Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Accent"] };
            netBox.Content = $"同时应用配置档附带的网络联机设置（{preview.Network["mode"]} · {preview.Network["address"]} · {preview.Network["name"]}）";
            body.Children.Add(netBox);
        }

        var ok = Ui.ShowForm($"导入配置档（{pure.Count} 项差异）", body, "准备这些值", () => cbs.Any(x => x.Box.IsChecked == true));
        if (!ok) return;

        var applied = 0;
        foreach (var (box, target, val) in cbs)
        {
            if (box.IsChecked == true) { target.Value = val; applied++; }
        }
        if (netBox != null && netBox.IsChecked == true && preview.Network != null)
        {
            includeNet = true;
            try
            {
                await App.Network.SaveAsync(preview.Network["mode"]?.GetValue<string>() ?? "local",
                    preview.Network["address"]?.GetValue<string>() ?? "", preview.Network["name"]?.GetValue<string>() ?? "");
            }
            catch (Exception ex) { Ui.Toast("网络设置应用失败（其余配置已准备到草稿）：" + ex.Message, "warn"); }
        }

        ApplyFilter();
        RecalcDirty();
        Ui.Toast($"{applied} 项已准备好（在上方标黄，尚未写盘）" + (includeNet ? "，网络设置已同步" : "") + "：检查后点「保存」。", "ok");
    }

    private ConfSetting FindEditableSetting(string file, string key, out bool isRaw)
    {
        isRaw = false;
        var s = _flatSettings.FirstOrDefault(x => x.File == file && x.Key == key)
             ?? _flatSettings.FirstOrDefault(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase) && x.Key == key)
             ?? _flatSettings.FirstOrDefault(x => Path.GetFileName(x.File) == Path.GetFileName(file) && x.Key == key);
        if (s != null) return s;
        if (_rawById.TryGetValue(file + "|" + key, out var raw)) { isRaw = true; return raw; }
        if (_rawCache.FirstOrDefault(r => Path.GetFileName(r.File) == Path.GetFileName(file) && r.Key == key) is { } raw2) { isRaw = true; return raw2; }
        return null;
    }

    private static string Fold(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
//End By leewheel
