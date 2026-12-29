using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261224 选项增加选中状态同步（配置页按钮组实时高亮）
public sealed class ConfChoice : Core.ObservableObject
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
}
//End By leewheel

//By leewheel 20261224 配置项模型：支持鲜活世界目录合并、offWhen/hideOff 联动、managed 锁定原因与缺失默认值标记
public sealed class ConfSetting : Core.ObservableObject
{
    public string Key { get; set; } = "";
    public string File { get; set; } = "";
    public string Group { get; set; } = "";
    public string Kind { get; set; } = "text";
    public string When { get; set; } = "restart";
    public string WhenLabel { get; set; } = "";
    public string Label { get; set; } = "";
    public string Help { get; set; } = "";
    public string Default { get; set; } = "";
    public bool Living { get; set; }
    public bool NotClassic { get; set; }
    public bool Missing { get; set; }
    public string OffKey { get; set; } = "";
    public List<string> OffValues { get; set; } = new();
    public bool HideOff { get; set; }
    public string LockReason { get; set; } = "";
    private bool _isOff;
    public bool IsOff
    {
        get => _isOff;
        //By leewheel 20261224 补全联动通知属性名（此前只通知不存在的 IsDisabled）
        set { if (Set(ref _isOff, value)) { OnPropertyChanged(nameof(IsEnabled)); OnPropertyChanged(nameof(IsOffRowVisible)); OnPropertyChanged(nameof(IsEnabledHint)); } }
    }
    public string LockText => !string.IsNullOrWhiteSpace(LockReason) ? LockReason : Origin switch
    {
        "mode" => "由游戏模式强制设定，此国度不可改",
        "managed" => "每次启动由整合包重写，不能在此改",
        _ => "此项已锁定",
    };
    public Action<ConfSetting> Edited;

    private string _value = "";
    private string _original = "";
    public string Value
    {
        get => _value;
        set
        {
            if (Set(ref _value, value))
            {
                OnPropertyChanged(nameof(Changed));
                OnPropertyChanged(nameof(BoolValue));
                OnPropertyChanged(nameof(ChoiceLabel));
                //By leewheel 20261224 同步选项组高亮
                foreach (var c in Choices) c.IsCurrent = string.Equals(c.Value, Value, StringComparison.Ordinal);
                //End By leewheel
                Edited?.Invoke(this);
            }
        }
    }
    public string Original { get => _original; set { if (Set(ref _original, value)) { OnPropertyChanged(nameof(Changed)); OnPropertyChanged(nameof(OriginalDisplay)); } } }
    public List<ConfChoice> Choices
    {
        get => _choices;
        set
        {
            _choices = value ?? new List<ConfChoice>();
            foreach (var c in _choices) c.IsCurrent = string.Equals(c.Value, Value, StringComparison.Ordinal);
        }
    }
    private List<ConfChoice> _choices = new();
    public bool Changed => !string.Equals(Value ?? "", Original ?? "", StringComparison.Ordinal);
    public bool IsBool => Kind == "bool";
    public bool BoolValue
    {
        get => Value is "1" or "true" or "TRUE" or "True";
        set => Value = value ? "1" : "0";
    }
    public bool IsChoice => Kind == "choice" && Choices.Count > 0;
    public string ChoiceLabel => Choices.FirstOrDefault(c => c.Value == Value)?.Label ?? Value;
    public string Info
    {
        get
        {
            if (IsOff) return "先打开它依赖的总开关后才能改这一项（" + WhenText + "）。";
            var when = WhenLabel;
            if (string.IsNullOrEmpty(when)) when = When switch { "restart" => "在服务器下次启动时生效", "reload" => "在下次启动或执行 .reload config 后生效", "new-bots" => "对此后创建的机器人生效", _ => "重启世界服后生效" };
            return string.IsNullOrEmpty(Help) ? when : $"{Help}（{when}）";
        }
    }
    private string WhenText => string.IsNullOrEmpty(WhenLabel) ? "总开关关闭时不生效" : WhenLabel;
    public bool IsText => !IsBool && !IsChoice;
    public bool IsEnabled => !Locked && !IsOff;
    public bool IsOffRowVisible => !(IsOff && HideOff);
    public string OriginalDisplay => string.IsNullOrEmpty(Original) ? "（未写入）" : Original;
    public string IsOffHint => IsOff ? "（依赖的总开关未开启）" : string.Empty;
    public void RefreshDerived()
    {
        OnPropertyChanged(nameof(IsOff));
        OnPropertyChanged(nameof(IsOffRowVisible));
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(IsEnabledHint));
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Changed));
    }
    public string IsEnabledHint => IsOff && HideOff ? "（已折叠）" : string.Empty;

    // 按国度分设置：coa 沿用主服 / own 仅此国度 / mode 游戏模式强制 / managed 启动器或整合包每次启动改写
    public string CoaValue { get; set; } = "";
    public string Origin { get; set; } = "coa";
    //By leewheel 20261224 搜索命中时显示所属组名
    public string GroupLabel { get; set; } = "";
    public bool Locked => Origin is "mode" or "managed";
    public string OriginText => Origin switch
    {
        "mode" => "由游戏模式决定",
        "managed" => "启动时由整合包改写",
        "own" => "仅此国度",
        //By leewheel 20261224 玩家口径「基础」不称「主服/CoA」（对齐原版 20261208 bug_192）
        _ => "沿用基础",
    };
    public bool IsOwn => Origin == "own";
    public string ValueWithOrigin => string.IsNullOrEmpty(Value) ? "（未写入）" : Value;

    public ConfSetting Clone() => new()
    {
        Key = Key, File = File, Group = Group, Kind = Kind, When = When, WhenLabel = WhenLabel,
        Label = Label, Help = Help, Default = Default, Living = Living, NotClassic = NotClassic,
        OffKey = OffKey, OffValues = new List<string>(OffValues), HideOff = HideOff, LockReason = LockReason,
        Choices = Choices.Select(c => new ConfChoice { Value = c.Value, Label = c.Label }).ToList(),
        Value = Value, Original = Original, CoaValue = CoaValue, Origin = Origin, Missing = Missing,
    };
}
//End By leewheel

public sealed class ConfGroup
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Section { get; set; } = "";
    public List<ConfSetting> Settings { get; set; } = new();
}

//By leewheel 20261224 配方与全部参数/备份/配置档的数据结构
public sealed class ConfRecipeChange
{
    public string File { get; set; } = "";
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class ConfRecipe
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public bool Fresh { get; set; }
    public bool Soon { get; set; }
    public List<ConfRecipeChange> Changes { get; set; } = new();
}

public sealed class AllKeyEntry
{
    public string File { get; set; } = "";
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Default { get; set; } = "";
    public string Kind { get; set; } = "text";
    public string Section { get; set; } = "";
    public string Description { get; set; } = "";
    public string LockedReason { get; set; } = "";
    public bool Curated { get; set; }
    public string Label => string.IsNullOrEmpty(Section) ? Key : Section + " · " + Key;
    public bool IsLocked => !string.IsNullOrEmpty(LockedReason);
}

public sealed class ConfBackupInfo
{
    public string Stamp { get; set; } = "";
    public string WhenText { get; set; } = "";
    public int FileCount { get; set; }
    public long SizeBytes { get; set; }
    public string Folder { get; set; } = "";
    public string Title => $"{WhenText}（{FileCount} 个文件）";
}

public sealed class ProfileDiffItem
{
    public string File { get; set; } = "";
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public bool Accepted { get; set; } = true;
    public bool Skip { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class ProfileReadResult
{
    public string Format { get; set; } = "squidbots-profile";
    public string Name { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string Bots { get; set; } = "";
    public List<ProfileDiffItem> Items { get; set; } = new();
    public JsonObject Network { get; set; }
    public int ValidCount => Items.Count(i => !i.Skip);
}
//End By leewheel

public sealed class RealmModuleState
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hint { get; set; } = "";
    public string File { get; set; } = "";
    public string Key { get; set; } = "";
    public bool On { get; set; }
    public bool CoaOn { get; set; }
    public string Origin { get; set; } = "coa";
    public bool Locked => Origin == "mode";
    public string OriginText => Origin switch { "mode" => "由游戏模式决定", "own" => "仅此国度", _ => "沿用主服" };
}

//By leewheel 20261224 服务端设置与国度三层配置：对齐原版 catalog.cjs + server-config.cjs + realms.cjs
//  layer1 主服 configs 当前值；layer2 国度 settings.json 差异（quoted 存带引号文本）；layer3 模式/端口/库名强制项
public sealed class ServerConfigService
{
    private static readonly Regex KeyName = new("^[A-Za-z][A-Za-z0-9_.-]{0,99}$");
    private static readonly Regex SecretKey = new("(DatabaseInfo|Password|Secret|Token|ApiKey)$", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> NumericKinds = new(StringComparer.Ordinal) { "bool", "int", "float", "ids", "time" };
    private static readonly HashSet<string> SkipConfNames = new(StringComparer.OrdinalIgnoreCase) { "coa_bugreport.conf" };
    private static readonly Dictionary<string, string> TypeMap = new(StringComparer.Ordinal)
    {
        ["bool"] = "bool", ["int"] = "int", ["float"] = "float", ["choice"] = "choice", ["text"] = "quoted", ["ids"] = "ids",
    };
    private static readonly HashSet<string> ForceShow = new(StringComparer.Ordinal) { "AiPlayerbot.CoaMind.Enable" };

    private readonly AppPaths _paths;
    private readonly RealmService _realms;
    private readonly AppLog _log;
    private List<ConfGroup> _catalog;
    private List<ConfSetting> _allSettings;
    private List<ConfRecipe> _recipes = new();
    private List<(string File, string When, List<string> Keys, string Reason)> _managed = new();
    private JsonArray _overrides;
    private Dictionary<string, string> _whenLabels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _parseCache = new(StringComparer.OrdinalIgnoreCase);

    public ServerConfigService(AppPaths paths, RealmService realms, AppLog log)
    {
        _paths = paths;
        _realms = realms;
        _log = log;
    }

    public IReadOnlyList<ConfGroup> Catalog => _catalog ??= LoadCatalog();
    //By leewheel 20261224 原版 conf.sections：侧栏分节标题与组 id 顺序
    private List<(string Label, List<string> GroupIds)> _sections = new();
    public IReadOnlyList<(string Label, List<string> GroupIds)> Sections { get { _ = Catalog; return _sections; } }
    //End By leewheel
    public IReadOnlyList<ConfSetting> AllSettings { get { _ = Catalog; return _allSettings ?? new List<ConfSetting>(); } }
    public IReadOnlyList<ConfRecipe> Recipes { get { _ = Catalog; return _recipes; } }
    public JsonArray Overrides { get { _ = Catalog; return _overrides ?? new JsonArray(); } }
    public Dictionary<string, string> WhenLabels { get { _ = Catalog; return _whenLabels; } }
    public int TotalSettingCount => AllSettings.Count;

    public string ServerRoot => _paths.ServerDir ?? "";
    public string BackupsRoot => Path.Combine(ServerRoot, ".coa-launcher", "config-backups");
    private string ChangesFile => Path.Combine(ServerRoot, ".coa-launcher", "config-changes.json");
    public string ProfileDir => Path.Combine(_paths.ServerDir ?? "", "configs");

    public string ConfigDir(string realmKey) =>
        string.IsNullOrEmpty(realmKey) ? Path.Combine(ServerRoot, "configs") : Path.Combine(ServerRoot, "Royaumes", realmKey, "configs");

    //By leewheel 20261224 原版 files()：主服文件含 configs 根两份、configs/modules、以及 CoA-Bots/Core/configs/modules 独有的模块 conf（如 mod_bot_minds.conf）
    private sealed class FileSlot
    {
        public string Id = "";
        public string FullPath = "";
        public string DistPath = "";
        public string Relative = "";
        public string Scope = "server";
        public string File => FullPath;
        public bool Exists => System.IO.File.Exists(FullPath);
    }

    private List<FileSlot> MainSlots()
    {
        var list = new List<FileSlot>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configDir = Path.Combine(ServerRoot, "configs");
        var modulesDir = Path.Combine(configDir, "modules");

        void Add(string id, string full, string scope)
        {
            if (ids.Contains(id)) return;
            if (!File.Exists(full)) return;
            var dist = full + ".dist";
            list.Add(new FileSlot
            {
                Id = id, FullPath = full, DistPath = File.Exists(dist) ? dist : "",
                Relative = Path.GetRelativePath(ServerRoot, full), Scope = scope,
            });
            ids.Add(id);
        }

        foreach (var name in new[] { "worldserver.conf", "authserver.conf" }) Add(name, Path.Combine(configDir, name), "server");
        foreach (var dir in new[] { "Settings" })
        {
            // 官方整合包模板存在时优先编辑模板（与原版 files() 一致）
            var tWorld = Path.Combine(ServerRoot, dir, "worldserver.conf.template");
            var tAuth = Path.Combine(ServerRoot, dir, "authserver.conf.template");
            if (File.Exists(tWorld)) { list.RemoveAll(x => x.Id == "worldserver.conf"); ids.Remove("worldserver.conf"); Add("worldserver.conf", tWorld, "server"); }
            if (File.Exists(tAuth)) { list.RemoveAll(x => x.Id == "authserver.conf"); ids.Remove("authserver.conf"); Add("authserver.conf", tAuth, "server"); }
        }

        if (Directory.Exists(modulesDir))
        {
            foreach (var f in Directory.GetFiles(modulesDir, "*.conf").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(f);
                if (SkipConfNames.Contains(name)) continue;
                if (name.Equals("worldserver.conf", StringComparison.OrdinalIgnoreCase) || name.Equals("authserver.conf", StringComparison.OrdinalIgnoreCase)) continue;
                Add(name, f, "server");
            }
        }

        var botsModules = Path.Combine(ServerRoot, "CoA-Bots", "Core", "configs", "modules");
        if (Directory.Exists(botsModules))
        {
            foreach (var f in Directory.GetFiles(botsModules, "*.conf").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(f);
                if (SkipConfNames.Contains(name)) continue;
                if (name.Equals("coa.conf", StringComparison.OrdinalIgnoreCase) || name.Equals("worldserver.conf", StringComparison.OrdinalIgnoreCase) || name.Equals("authserver.conf", StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(modulesDir) && File.Exists(Path.Combine(modulesDir, name)) && !name.Equals("playerbots.conf", StringComparison.OrdinalIgnoreCase)) continue;
                Add(name, f, "bots");
            }
        }
        return list;
    }

    public string FilePath(string realmKey, string file)
    {
        if (string.IsNullOrEmpty(realmKey))
        {
            var slot = MainSlots().FirstOrDefault(s => s.Id.Equals(file, StringComparison.OrdinalIgnoreCase));
            if (slot != null) return slot.FullPath;
        }
        return Regex.IsMatch(file, "^(worldserver|authserver)\\.conf$", RegexOptions.IgnoreCase)
            ? Path.Combine(ConfigDir(realmKey), file)
            : Path.Combine(ConfigDir(realmKey), "modules", file);
    }

    public List<string> MainFiles() => MainSlots().Select(s => s.Id).ToList();
    //End By leewheel

    // ---------------------------------------------------------------- 目录合并（catalog.cjs）
    private static string Zh(JsonNode label)
    {
        if (label == null) return "";
        if (label is JsonObject obj) return obj["zh"]?.GetValue<string>() ?? obj["en"]?.GetValue<string>() ?? "";
        return label.ToString();
    }

    private static string RawText(JsonNode node)
    {
        if (node == null) return "";
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s ?? "";
        return node.ToString();
    }

    private static string NormalizeNumber(string value)
    {
        var sb = new StringBuilder(value ?? "");
        for (var i = 0; i < sb.Length; i++)
        {
            var ch = sb[i];
            if (ch >= '\uFF10' && ch <= '\uFF19') sb[i] = (char)(ch - 0xFEE0);
            else if (ch == '\uFF0E' || ch == '\u3002') sb[i] = '.';
            else if (ch == '\uFF0D' || ch == '\u2013' || ch == '\u2014' || ch == '\u2212') sb[i] = '-';
            else if (ch == '\uFF0C' || ch == '\u3001') sb[i] = ',';
            else if (ch == '\uFF1A') sb[i] = ':';
        }
        return sb.ToString().Trim();
    }

    public static string Validate(string kind, string value, List<ConfChoice> choices)
    {
        kind ??= "text";
        var text = NumericKinds.Contains(kind) ? NormalizeNumber(value) : (value ?? "").Trim();
        if (text.Contains('\r') || text.Contains('\n')) return "一个值不能跨多行。";
        if (text.Length > 400) return "这个值太长了。";
        switch (kind)
        {
            case "bool": return text is "0" or "1" ? null : "只能是 0 或 1。";
            case "int": return Regex.IsMatch(text, @"^-?\d{1,12}$") ? null : "应为整数。";
            case "float": return Regex.IsMatch(text, @"^-?\d{1,12}(\.\d{1,10})?$") ? null : "应为一个数字。";
            case "ids": return Regex.IsMatch(text, @"^(\d+(\s*,\s*\d+)*)?$") ? null : "应为逗号分隔的数字。";
            case "time": return Regex.IsMatch(text, @"^([01]?\d|2[0-3]):[0-5]\d$") ? null : "应为 24 小时制时间，例如 06:00。";
            case "quoted": return text.Contains('"') ? "引号会自动加上：只填内容即可。" : null;
            case "choice": return (choices ?? new List<ConfChoice>()).Any(c => string.Equals(c.Value, text, StringComparison.Ordinal)) ? null : "请从列出的值里选一个。";
            default: return text.Contains('"') && !Regex.IsMatch(text, "^\".*\"$") ? "引号不配对。" : null;
        }
    }

    private List<ConfGroup> LoadCatalog()
    {
        var groups = new List<ConfGroup>();
        var all = new List<ConfSetting>();
        var keysSeen = new HashSet<string>(StringComparer.Ordinal);
        var livingGroupSection = new Dictionary<string, string>(StringComparer.Ordinal);
        _recipes = new List<ConfRecipe>();
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            JsonNode ReadEmbedded(string name)
            {
                using var stream = asm.GetManifestResourceStream("COALauncher.Assets." + name);
                if (stream == null) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return JsonNode.Parse(reader.ReadToEnd());
            }

            var root = ReadEmbedded("server-settings.json");
            if (root == null) return groups;

            foreach (var pair in root["when"]?.AsObject() ?? new JsonObject())
                _whenLabels[pair.Key] = Zh(pair.Value);

            var baseGroupIds = new HashSet<string>(StringComparer.Ordinal);
            //By leewheel 20261224 解析原版 sections（开始/机器人/世界/工具）顺序
            foreach (var sec in root["sections"]?.AsArray() ?? new JsonArray())
            {
                if (sec == null) continue;
                var label = Zh(sec["label"]);
                var gids = new List<string>();
                foreach (var g in sec["groups"]?.AsArray() ?? new JsonArray()) gids.Add(g?.GetValue<string>() ?? "");
                _sections.Add((label, gids));
            }
            //End By leewheel
            foreach (var group in root["groups"]?.AsArray() ?? new JsonArray())
            {
                var id = group?["id"]?.GetValue<string>() ?? "";
                baseGroupIds.Add(id);
                groups.Add(new ConfGroup { Id = id, Label = Zh(group?["label"]), Icon = group?["icon"]?.ToString() ?? "" });
            }

            foreach (var item in root["settings"]?.AsArray() ?? new JsonArray())
            {
                if (item == null) continue;
                var setting = ReadSetting(item, false, groups, _whenLabels);
                if (setting == null) continue;
                keysSeen.Add(setting.File + "\u0000" + setting.Key);
                all.Add(setting);
            }

            _managed = new List<(string, string, List<string>, string)>();
            foreach (var rule in root["managed"]?.AsArray() ?? new JsonArray())
            {
                var keys = new List<string>();
                foreach (var k in rule?["keys"]?.AsArray() ?? new JsonArray()) keys.Add(RawText(k));
                _managed.Add((rule?["file"]?.GetValue<string>() ?? "", rule?["when"]?.GetValue<string>() ?? "", keys, rule?["reason"]?.GetValue<string>() ?? ""));
            }
            _overrides = root["overrides"] as JsonArray ?? new JsonArray();

            //By leewheel 20261224 合并 living-world.json：完全按原版 catalog.cjs 的 problem()/onlyWhen/idleWhen/packsOf 规则
            var living = ReadEmbedded("living-world.json");
            if (living != null)
            {
                var lwIds = new HashSet<string>(StringComparer.Ordinal);
                var sectionOf = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var group in living["groups"]?.AsArray() ?? new JsonArray())
                {
                    var id = group?["id"]?.GetValue<string>() ?? "";
                    if (id.Length == 0 || baseGroupIds.Contains(id)) continue;
                    var sec = group?["section"]?.ToString();
                    if (sec != null && sec != "living" && sec != "bots") continue;
                    sectionOf[id] = sec ?? "living";
                    lwIds.Add(id);
                    groups.Add(new ConfGroup { Id = id, Label = Zh(group?["label"]), Icon = group?["icon"]?.ToString() ?? "globe", Section = sectionOf[id] });
                }

                var onByDefault = new HashSet<string>((living["onByDefault"] as JsonArray ?? new JsonArray()).Select(RawText), StringComparer.Ordinal);
                var onInCore = new HashSet<string>((living["onInCore"] as JsonArray ?? new JsonArray()).Select(RawText), StringComparer.Ordinal);
                var candidates = new List<ConfSetting>();
                var hiddenCandidates = new List<ConfSetting>();
                foreach (var option in living["options"]?.AsArray() ?? new JsonArray())
                {
                    var s = ValidateLivingOption(option, lwIds, keysSeen, onByDefault, onInCore, out var hidden);
                    if (s == null) continue;
                    keysSeen.Add(s.File + "\u0000" + s.Key);
                    //By leewheel 20261228 hidden 主开关不对玩家展示，但参与 OffKey/主开关存在性查找（对齐原版 hiddenSettings）
                    if (hidden && !ForceShow.Contains(s.Key)) { hiddenCandidates.Add(s); continue; }
                    candidates.Add(s);
                }

                var accepted = new List<ConfSetting>();
                foreach (var s in candidates)
                {
                    if (s.OffKey.Length > 0)
                    {
                        // catalog.cjs 校验 offWhen 规则合法性（此处只保留合法规则）
                        var other = all.Concat(candidates).Concat(hiddenCandidates).FirstOrDefault(x => x.Key == s.OffKey);
                        if (other == null || (other.Kind != "bool" && other.Kind != "choice")) continue;
                    }
                    accepted.Add(s);
                }

                //By leewheel 20261228 对齐原版 catalog.cjs：仅 onByDefault 需要做“主开关默认关”门控；
                // onInCore 是核心自身默认开启的开关（不做主开关门控），非开关或默认 0 也跳过该检查（原版原先混入 onInCore 会把核心默认开启项误滤掉）。
                accepted = accepted.Where(s =>
                {
                    if (!onByDefault.Contains(s.Key)) return true;
                    if (!Regex.IsMatch(s.Key, "(^|.)Enabled?$", RegexOptions.IgnoreCase) || s.Default == "0") return true;
                    var master = all.Concat(accepted).Concat(hiddenCandidates).FirstOrDefault(x => x.Key == s.OffKey);
                    return master != null && master.Default == "0" && s.OffValues.Contains("0") && s.HideOff == false;
                }).ToList();

                foreach (var s in accepted)
                {
                    all.Add(s);
                    groups.FirstOrDefault(g => g.Id == s.Group)?.Settings.Add(s);
                }

                // packs：内置「经典」包（非 notClassic 的 living 项全回默认）+ living.packs 清单包
                var packsOut = new List<ConfRecipe>();
                var classicChanges = accepted.Where(s => !s.NotClassic).Select(s => new ConfRecipeChange { File = s.File, Key = s.Key, Value = s.Default }).ToList();
                if (classicChanges.Count > 0)
                    packsOut.Add(new ConfRecipe { Id = "classic", Title = "经典", Summary = "你熟悉的机器人：所有鲜活世界功能关闭（恢复默认值）。", Changes = classicChanges });

                foreach (var pack in living["packs"]?.AsArray() ?? new JsonArray())
                {
                    var id = pack?["id"]?.GetValue<string>() ?? "";
                    if (!Regex.IsMatch(id, "^[a-z0-9-]+$") || packsOut.Any(p => p.Id == id)) continue;
                    var soon = pack["soon"]?.GetValue<bool>() ?? false;
                    var changes = new List<ConfRecipeChange>();
                    var ok = true;
                    foreach (var kv in pack["changes"] as JsonObject ?? new JsonObject())
                    {
                        var st = all.FirstOrDefault(x => x.Key == kv.Key);
                        var raw = RawText(kv.Value);
                        if (st == null) { ok = false; break; }
                        if (st.Kind is "bool" or "choice" or "int" or "float")
                        {
                            var problem = Validate(st.Kind, raw, st.Choices);
                            if (problem != null) { ok = false; break; }
                        }
                        changes.Add(new ConfRecipeChange { File = st.File, Key = st.Key, Value = raw });
                    }
                    if (!ok || (changes.Count == 0 && !soon)) continue;
                    packsOut.Add(new ConfRecipe { Id = id, Title = Zh(pack["title"]), Summary = Zh(pack["summary"]), Soon = soon, Changes = changes });
                }
                _livingPacks = packsOut;
            }
            //End By leewheel

            foreach (var item in root["recipes"]?.AsArray() ?? new JsonArray())
            {
                var r = new ConfRecipe
                {
                    Id = item?["id"]?.GetValue<string>() ?? "",
                    Title = Zh(item?["title"]),
                    Summary = Zh(item?["summary"]),
                    Fresh = item?["fresh"]?.GetValue<bool>() ?? false,
                    Soon = item?["soon"]?.GetValue<bool>() ?? false,
                };
                foreach (var kv in item?["changes"] as JsonObject ?? new JsonObject())
                {
                    var st = all.FirstOrDefault(x => x.Key == kv.Key);
                    r.Changes.Add(new ConfRecipeChange { File = st?.File ?? "", Key = kv.Key, Value = RawText(kv.Value) });
                }
                r.Changes.RemoveAll(c => c.File.Length == 0);
                _recipes.Add(r);
            }
            foreach (var pack in _livingPacks) _recipes.Add(pack);

            _allSettings = all;
        }
        catch (Exception ex)
        {
            _log.Error("读取服务端设置目录失败：" + ex.Message);
        }
        return groups;
    }

    private List<ConfRecipe> _livingPacks = new();

    private static ConfSetting ReadSetting(JsonNode item, bool living, List<ConfGroup> groups, Dictionary<string, string> whenLabels)
    {
        var setting = new ConfSetting
        {
            Key = item["key"]?.GetValue<string>() ?? "",
            File = item["file"]?.GetValue<string>() ?? "",
            Group = item["group"]?.GetValue<string>() ?? "",
            Kind = item["kind"]?.GetValue<string>() ?? (living ? (TypeMap.TryGetValue(item["type"]?.ToString() ?? "", out var k) ? k : "text") : "text"),
            When = item["when"]?.ToString() ?? "restart",
            Label = Zh(item["label"]),
            Help = Zh(item["help"]),
            Default = RawText(item["default"]),
            Living = living,
            NotClassic = item["classic"] != null && item["classic"].GetValue<bool>() == false,
        };
        if (setting.Key.Length == 0 || setting.File.Length == 0) return null;
        if (whenLabels.TryGetValue(setting.When, out var wl)) setting.WhenLabel = wl;
        foreach (var choice in item["choices"]?.AsArray() ?? new JsonArray())
            setting.Choices.Add(new ConfChoice { Value = choice?["value"]?.ToString() ?? "", Label = Zh(choice?["label"]) });

        // offWhen / hideOff（基础目录自带 offWhen 与鲜活世界 onlyWhen/idleWhen 转换后的规则）
        var offWhen = item["offWhen"] as JsonObject;
        if (offWhen != null)
        {
            setting.OffKey = offWhen["key"]?.ToString() ?? "";
            setting.OffValues = (offWhen["values"] as JsonArray ?? new JsonArray()).Select(RawText).ToList();
            setting.HideOff = item["hideOff"]?.GetValue<bool>() ?? false;
        }

        var g = groups.FirstOrDefault(x => x.Id == setting.Group);
        if (g != null && !living) g.Settings.Add(setting);
        return setting;
    }

    private static ConfSetting ValidateLivingOption(JsonNode option, HashSet<string> lwIds, HashSet<string> keys, HashSet<string> onByDefault, HashSet<string> onInCore, out bool hidden)
    {
        hidden = false;
        if (option == null) return null;
        var key = option["key"]?.GetValue<string>() ?? "";
        var file = option["file"]?.GetValue<string>() ?? "";
        var group = option["group"]?.GetValue<string>() ?? "";
        var type = option["type"]?.GetValue<string>() ?? "";
        if (!Regex.IsMatch(key, "^[A-Za-z0-9_.]+$") || !Regex.IsMatch(file, "^[A-Za-z0-9_.-]+\\.conf$") || !lwIds.Contains(group)) return null;
        if (!TypeMap.TryGetValue(type, out var kind)) return null;
        if (keys.Contains(file + "\u0000" + key)) return null;
        var value = RawText(option["default"]);
        if (value.Length == 0 && type is not ("text" or "ids")) return null;
        if (kind == "bool" && value is not ("0" or "1")) return null;
        if (kind is "int" or "float")
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) return null;
            if (kind == "int" && num % 1 != 0) return null;
        }
        var choicesNode = option["choices"] as JsonArray;
        var choices = new List<ConfChoice>();
        foreach (var c in choicesNode ?? new JsonArray())
            choices.Add(new ConfChoice { Value = RawText(c?["value"]), Label = Zh(c?["label"]) });
        if (kind == "choice" && (choices.Count == 0 || !choices.Any(c => c.Value == value))) return null;

        var switchKey = Regex.IsMatch(key, "(^|.)Enabled?$", RegexOptions.IgnoreCase);
        var allowed = new HashSet<string>(onByDefault, StringComparer.Ordinal);
        foreach (var x in onInCore) allowed.Add(x);
        if (switchKey && value.ToLowerInvariant() is not ("0" or "false") && !allowed.Contains(key)) return null;

        var s = new ConfSetting { Key = key, File = file, Group = group, Kind = kind, Label = Zh(option["label"]), Help = Zh(option["help"]), Default = value, Living = true };
        s.When = option["when"]?.ToString() ?? "restart";
        s.Choices = choices;

        // onlyWhen（不满足时直接隐藏 hideOff=true）与 idleWhen（不满足时灰掉）→ offWhen
        var only = option["onlyWhen"] as JsonObject;
        var idle = option["idleWhen"] as JsonObject;
        var rule = only ?? idle;
        if (rule != null)
        {
            var otherKey = rule["key"]?.ToString() ?? "";
            var vals = (rule["values"] as JsonArray ?? new JsonArray()).Select(RawText).ToList();
            if (otherKey.Length > 0 && vals.Count > 0)
            {
                s.OffKey = otherKey;
                s.OffValues = vals;
                s.HideOff = only != null;
                s.Default = value;
            }
        }
        hidden = option["hidden"]?.GetValue<bool>() ?? false;
        return s;
    }
    //End By leewheel

    // ---------------------------------------------------------------- 文本解析与格式化
    private static Dictionary<string, string> ParseValues(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text)) return map;
        foreach (var raw in Regex.Split(text, "\r?\n"))
        {
            var line = raw.TrimStart();
            if (line.StartsWith('#') || line.Length == 0) continue;
            var m = Regex.Match(raw, @"^([ \t]*)([A-Za-z][A-Za-z0-9_.-]*)([ \t]*=[ \t]*)([^\r\n]*?)([ \t]*)(?=\r?$)");
            if (!m.Success) continue;
            var val = StripInlineComment(m.Groups[4].Value);
            map[m.Groups[2].Value] = val.Trim();
        }
        return map;
    }

    private static string StripInlineComment(string value)
    {
        // 引号内的 # 不算注释；原版 parseValues 按空格 + # 分割注释
        var inQuote = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '"') inQuote = !inQuote;
            else if (!inQuote && value[i] == '#' && (i == 0 || char.IsWhiteSpace(value[i - 1])))
                return value[..i].TrimEnd();
        }
        return value;
    }

    private Dictionary<string, string> ReadParsedFile(string path)
    {
        var key = path.ToLowerInvariant();
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        if (_parseCache.TryGetValue(key + "|" + stamp, out var cached)) return cached;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(path))
        {
            try { map = ParseValues(File.ReadAllText(path, Encoding.UTF8)); } catch { }
        }
        _parseCache[key + "|" + stamp] = map;
        return map;
    }

    private static string Unquote(string value)
    {
        var s = value ?? "";
        return s.Length >= 2 && s.StartsWith('"') && s.EndsWith('"') ? s[1..^1] : s;
    }

    //By leewheel 20261226 IsManaged 的 rule.When 文件存在性加 30 秒缓存：
    // 原实现对每个参数行（几千项）都重做 File.Exists，单次 Overview 就是几万次磁盘系统调用，UI 线程调用直接卡死。
    private readonly Dictionary<string, (bool exists, DateTime at)> _whenFileCache = new(StringComparer.OrdinalIgnoreCase);

    private bool WhenFileExists(string relative)
    {
        if (string.IsNullOrEmpty(relative)) return true;
        if (_whenFileCache.TryGetValue(relative, out var cached) && DateTime.UtcNow - cached.at < TimeSpan.FromSeconds(30))
            return cached.exists;
        var exists = File.Exists(Path.Combine(ServerRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (_whenFileCache.Count > 512) _whenFileCache.Clear();
        _whenFileCache[relative] = (exists, DateTime.UtcNow);
        return exists;
    }

    private bool IsManaged(string fileId, string key, out string reason)
    {
        _ = Catalog;
        foreach (var rule in _managed)
        {
            if (!rule.File.Equals(fileId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!WhenFileExists(rule.When)) continue;
            if (rule.Keys.Contains(key, StringComparer.Ordinal)) { reason = rule.Reason; return true; }
        }
        reason = null;
        return false;
    }
    //End By leewheel

    // ---------------------------------------------------------------- Overview（三层叠加）
    public IReadOnlyList<ConfGroup> Overview(string realmKey = "")
    {
        _ = Catalog;
        var mainSlots = MainSlots();
        var slotById = mainSlots.ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        var valuesCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        Dictionary<string, string> ValuesOf(string fileId)
        {
            if (valuesCache.TryGetValue(fileId, out var v)) return v;
            v = slotById.TryGetValue(fileId, out var slot) && slot.Exists ? ReadParsedFile(slot.FullPath) : null;
            valuesCache[fileId] = v;
            return v;
        }

        // 国度的原始配置可能含主服目录没有的模块文件，仍按原版：以主服 overview 的条目为准叠加三层
        var imposed = string.IsNullOrEmpty(realmKey) ? new Dictionary<string, Dictionary<string, string>>() : Imposed(realmKey);
        var own = string.IsNullOrEmpty(realmKey) ? new Dictionary<string, Dictionary<string, string>>() : ReadOwn(realmKey);
        var ownPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in own)
        {
            // own 里存的相对路径可能是 configs\modules\x.conf 或 x.conf，统一按 file 名匹配
            ownPathCache[Path.GetFileName(kv.Key)] = kv.Key;
        }

        var result = new List<ConfGroup>();
        foreach (var g in Catalog)
        {
            var group = new ConfGroup { Id = g.Id, Label = g.Label, Icon = g.Icon, Section = g.Section, Settings = new List<ConfSetting>() };
            foreach (var template in g.Settings)
            {
                var values = ValuesOf(template.File);
                string value;
                bool missing = false;
                if (values != null && values.TryGetValue(template.Key, out var rawVal)) value = template.Kind == "quoted" ? Unquote(rawVal) : rawVal;
                //By leewheel 20261229 配置文件里缺这个键时按目录默认值显示（原来只有鲜活世界项有兜底，主目录项直接整项跳过，
                //于是 worldserver.conf 里没有的键在面板上就消失了；补了 default 的项现在照常显示默认值）
                else if (!string.IsNullOrEmpty(template.Default) && slotById.ContainsKey(template.File)) { value = template.Default; missing = true; }
                else continue;

                var clone = template.Clone();
                clone.CoaValue = value;
                clone.Missing = missing;
                clone.Value = value;
                clone.Original = value;
                clone.Origin = "coa";

                if (!string.IsNullOrEmpty(realmKey))
                {
                    if (imposed.TryGetValue(template.File, out var fileLock) && fileLock.TryGetValue(template.Key, out var lockVal))
                    {
                        clone.Value = template.Kind == "quoted" ? Unquote(lockVal) : lockVal;
                        clone.Original = clone.Value;
                        clone.Origin = "mode";
                    }
                    else
                    {
                        Dictionary<string, string> mine = null;
                        if (own.TryGetValue(template.File, out var direct)) mine = direct;
                        else
                        {
                            foreach (var kvp in own) if (Path.GetFileName(kvp.Key).Equals(template.File, StringComparison.OrdinalIgnoreCase)) { mine = kvp.Value; break; }
                        }
                        if (mine != null && mine.TryGetValue(template.Key, out var mineVal))
                        {
                            clone.Value = template.Kind == "quoted" ? Unquote(mineVal) : mineVal;
                            clone.Original = clone.Value;
                            clone.Origin = "own";
                        }
                    }
                }
                else if (IsManaged(template.File, template.Key, out var managedReason))
                {
                    clone.Origin = "managed";
                    clone.LockReason = managedReason;
                }

                // choice 值归一化（conf 里写 1.0 而 choices 是 1 时选中对应项）
                if (clone.Kind == "choice" && !clone.Choices.Any(c => c.Value == clone.Value))
                {
                    var trimmed = Regex.Replace(clone.Value, @"\.0+$", "");
                    if (clone.Choices.Any(c => c.Value == trimmed)) clone.Value = clone.Original = trimmed;
                }
                group.Settings.Add(clone);
            }
            //By leewheel 20261224 presets 组承载配方卡/配置档/向导卡，即使组内参数为 0 也必须保留（原版一致）
            if (group.Settings.Count > 0 || g.Id == "presets") result.Add(group);
        }
        UpdateOffStates(result);
        return result;
    }

    //By leewheel 20261224 按当前值实时重算 offWhen 联动（原版 settingOff：依赖开关当前值命中 OffValues 即视为关闭）
    public void UpdateOffStates(List<ConfGroup> groups)
    {
        var flat = (groups ?? new List<ConfGroup>()).SelectMany(g => g.Settings).ToList();
        static string Norm(string v)
        {
            var t = (v ?? "").Trim();
            if (t.Equals("true", StringComparison.OrdinalIgnoreCase)) return "1";
            if (t.Equals("false", StringComparison.OrdinalIgnoreCase)) return "0";
            return t;
        }
        foreach (var s in flat)
        {
            var off = false;
            if (!string.IsNullOrWhiteSpace(s.OffKey))
            {
                var master = flat.FirstOrDefault(x => x.Key == s.OffKey && x.File == s.File) ?? flat.FirstOrDefault(x => x.Key == s.OffKey);
                if (master != null && s.OffValues != null && s.OffValues.Count > 0)
                    off = s.OffValues.Contains(Norm(master.Value), StringComparer.OrdinalIgnoreCase);
            }
            s.IsOff = off;
        }
    }
    //End By leewheel

    public string OwnFile(string realmKey) => Path.Combine(_paths.ServerDir, "Royaumes", realmKey, "settings.json");

    public Dictionary<string, Dictionary<string, string>> ReadOwn(string realmKey)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(realmKey)) return result;
        var node = JsonUtil.ReadNode(OwnFile(realmKey)) as JsonObject;
        if (node == null) return result;
        foreach (var fileProp in node)
        {
            if (fileProp.Value is not JsonObject bag) continue;
            var inner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in bag) inner[kv.Key] = kv.Value?.GetValue<string>() ?? kv.Value?.ToString() ?? "";
            result[fileProp.Key] = inner;
        }
        return result;
    }

    //By leewheel 20261224 写 settings.json 差异（原子写 + 留 .bak），供时钟/模块/拍卖行/配置保存共用
    public void WriteOwn(string realmKey, Dictionary<string, Dictionary<string, string>> own)
    {
        var file = OwnFile(realmKey);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        if (File.Exists(file))
        {
            try { File.Copy(file, file + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
        }
        var node = new JsonObject();
        foreach (var filePair in own.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (filePair.Value == null || filePair.Value.Count == 0) continue;
            var bag = new JsonObject();
            foreach (var kv in filePair.Value.OrderBy(k => k.Key, StringComparer.Ordinal)) bag[kv.Key] = kv.Value;
            node[filePair.Key] = bag;
        }
        JsonUtil.WriteNode(file, node);
    }

    public Dictionary<string, string> ImposedFlat(string realmKey)
    {
        var flat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bag in Imposed(realmKey)) foreach (var kv in bag.Value) flat[bag.Key + "|" + kv.Key] = kv.Value;
        return flat;
    }

    // 三层模型第 3 层：直接复用 RealmService.BuildBaseLayer3（与 WriteConfigs 写盘完全同一份实现）
    public Dictionary<string, Dictionary<string, string>> Imposed(string realmKey) => _realms.BuildBaseLayer3(realmKey);

    // 写盘时用的完整强制字典（含库名/LogsDir/DataDir 等，供 RealmService.WriteConfigsAsync 共用，界面锁定值与实际写盘一致）
    public static Dictionary<string, Dictionary<string, string>> BuildWriteLayer3(
        Dictionary<string, Dictionary<string, string>> baseImposed, string key, string worldConfText,
        string rootDir, string realmDir, string dbInfoPrefixFallback)
    {
        var layer3 = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in baseImposed) layer3[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase);

        void Add(string file, string k, string v)
        {
            if (!layer3.TryGetValue(file, out var bag)) layer3[file] = bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bag[k] = v;
        }

        var wsText = worldConfText ?? "";
        var charDb = Regex.Match(wsText, @"^[ \t]*CharacterDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
        if (charDb.Success)
        {
            var fields = charDb.Groups[1].Value.Split(';');
            if (fields.Length >= 5) Add("worldserver.conf", "CharacterDatabaseInfo", $"\"{string.Join(";", fields.Take(4))};acore_characters_{key}\"");
        }
        var dataDir = Regex.Match(wsText, @"^[ \t]*DataDir[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline)?.Groups[1].Value ?? "ClientData";
        var dataAbs = Path.IsPathRooted(dataDir) ? dataDir : Path.GetFullPath(Path.Combine(rootDir, dataDir.Replace('/', Path.DirectorySeparatorChar)));
        var relData = Path.GetRelativePath(realmDir, dataAbs).Replace('\\', '/');
        Add("worldserver.conf", "LogsDir", "\"Logs\"");
        Add("worldserver.conf", "DataDir", $"\"{relData}\"");

        string prefix = !string.IsNullOrEmpty(dbInfoPrefixFallback) ? dbInfoPrefixFallback : null;
        if (charDb.Success)
        {
            var f2 = charDb.Groups[1].Value.Split(';');
            if (f2.Length >= 4) prefix = string.Join(";", f2.Take(4));
        }
        if (!string.IsNullOrEmpty(prefix)) Add("playerbots.conf", "PlayerbotsDatabaseInfo", $"\"{prefix};acore_playerbots_{key}\"");
        return layer3;
    }

    public static string ReadValue(string text, string key, string kind)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var map = ParseValues(text);
        if (!map.TryGetValue(key, out var value))
        {
            var pair = map.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            value = pair.Value ?? "";
        }
        return kind == "quoted" ? Unquote(value) : value;
    }

    // ---------------------------------------------------------------- 写 conf（保留格式/原子替换）
    //By leewheel 20261224 原版 setKey 口径：保留原行缩进、键名大小写、等号两侧空格与行尾注释；无同名行才追加；原子替换
    public static string WriteValue(string text, string key, string value, string kind)
    {
        text ??= "";
        var stored = kind == "quoted" ? $"\"{value.Replace("\"", "")}\"" : value;
        var pattern = new Regex(@"^([ \t]*)([A-Za-z][A-Za-z0-9_.-]*)([ \t]*=[ \t]*)([^\r\n]*?)([ \t]*)(?=\r?$)", RegexOptions.Multiline);
        var foundExact = false;
        var hasOtherCase = false;
        string body;
        if (pattern.IsMatch(text))
        {
            body = pattern.Replace(text, m =>
            {
                var k = m.Groups[2].Value;
                if (!k.Equals(key, StringComparison.Ordinal))
                {
                    if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) hasOtherCase = true;
                    return m.Value;
                }
                foundExact = true;
                var tail = m.Groups[4].Value;
                var suffix = "";
                var inQ = false;
                for (var i = 0; i < tail.Length; i++)
                {
                    if (tail[i] == '"') inQ = !inQ;
                    else if (!inQ && tail[i] == '#' && (i == 0 || char.IsWhiteSpace(tail[i - 1]))) { suffix = tail[i..]; break; }
                }
                var pad = suffix.Length > 0 ? "  " : "";
                return $"{m.Groups[1].Value}{m.Groups[2].Value}{m.Groups[3].Value}{stored}{pad}{suffix}";
            });
        }
        else body = text;

        if (foundExact || hasOtherCase) return body;
        var trimmed = text.TrimEnd();
        var eol = text.Contains("\r\n") ? "\r\n" : "\n";
        return (trimmed.Length > 0 ? trimmed + eol : "") + $"{key} = {stored}" + eol;
    }

    private void AtomicWriteConf(string path, string body)
    {
        var rawOld = File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
        var hadBom = rawOld.Length >= 3 && rawOld[0] == 0xEF && rawOld[1] == 0xBB && rawOld[2] == 0xBF;
        var tmp = path + ".coa-tmp";
        File.WriteAllBytes(tmp, new UTF8Encoding(hadBom).GetBytes(body));
        if (File.Exists(path)) File.Move(tmp, path, true);
        else File.Move(tmp, path);
    }

    // 公开给主服模块页等写入模块 conf（自动留配置备份、记录 config-changes）
    public void WriteConfValues(string fileId, IDictionary<string, string> values, string kindForAll = null)
    {
        if (string.IsNullOrEmpty(ServerRoot)) throw new InvalidOperationException("还没有设置服务端目录。");
        var full = FilePath("", fileId);
        if (!File.Exists(full) && !File.Exists(full + ".dist"))
            throw new InvalidOperationException($"找不到 {fileId}（也不存在 .dist 模板）。");
        if (!File.Exists(full)) full = full + ".dist";

        var text = File.ReadAllText(full, Encoding.UTF8);
        var relative = Path.GetRelativePath(ServerRoot, full);
        if (relative.StartsWith(".coa-tmp")) relative = relative.Substring(0, relative.Length - 7);
        var stamp = NewStamp();
        foreach (var kv in values)
        {
            if (SecretKey.IsMatch(kv.Key)) throw new InvalidOperationException($"「{kv.Key}」属于账号密码/密钥类配置，不在启动器里改写。");
            if (IsManaged(fileId, kv.Key, out _)) throw new InvalidOperationException($"「{kv.Key}」每次启动都会被整合包改写，改这里无效。");
            text = WriteValue(text, kv.Key, kv.Value, kindForAll ?? "");
        }
        BackupFiles(stamp, new List<(string Full, string Rel)> { (full, relative) });
        AtomicWriteConf(full, text);
        RecordChanges(values.Keys.Select(k => (fileId, k, values[k])));
    }

    private static string NewStamp()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        if (stamp == _lastStamp)
        {
            var next = DateTime.Now.AddMilliseconds(1).ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            _lastStamp = next;
            return next;
        }
        _lastStamp = stamp;
        return stamp;
    }
    private static string _lastStamp = "";

    private void BackupFiles(string stamp, List<(string Full, string Rel)> files)
    {
        var dir = Path.Combine(BackupsRoot, stamp);
        foreach (var (full, rel) in files)
        {
            if (!File.Exists(full)) continue;
            var target = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(full, target, true);
        }
    }

    private void RecordChanges(IEnumerable<(string File, string Key, string Value)> changes)
    {
        var map = JsonUtil.ReadNode(ChangesFile) as JsonObject ?? new JsonObject();
        foreach (var (file, key, value) in changes) map[$"{file}|{key}"] = value;
        JsonUtil.WriteNode(ChangesFile, map);
    }

    public List<ConfBackupInfo> ConfigBackups()
    {
        var list = new List<ConfBackupInfo>();
        if (!Directory.Exists(BackupsRoot)) return list;
        foreach (var dir in Directory.GetDirectories(BackupsRoot).OrderByDescending(d => d, StringComparer.Ordinal).Take(50))
        {
            var stamp = Path.GetFileName(dir);
            if (!Regex.IsMatch(stamp, @"^\d{8}-\d{6}-\d{3}$")) continue;
            var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToList();
            var nice = stamp.Length >= 15
                ? $"{stamp[..4]}-{stamp[4..6]}-{stamp[6..8]} {stamp[9..11]}:{stamp[11..13]}:{stamp[13..15]}"
                : stamp;
            list.Add(new ConfBackupInfo
            {
                Stamp = stamp, WhenText = nice, FileCount = files.Count,
                SizeBytes = files.Sum(f => new FileInfo(f).Length), Folder = dir,
            });
        }
        return list;
    }

    public async Task RestoreConfigBackupAsync(string stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp) || !Regex.IsMatch(stamp, @"^\d{8}-\d{6}-\d{3}$"))
            throw new InvalidOperationException("备份编号不合法。");
        var srcDir = Path.Combine(BackupsRoot, stamp);
        if (!Directory.Exists(srcDir)) throw new InvalidOperationException("找不到这份备份。");

        var toRestore = new List<(string Src, string Dst, string Rel)>();
        foreach (var file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcDir, file);
            var dst = Path.Combine(ServerRoot, rel);
            toRestore.Add((file, dst, rel));
        }
        // 还原前先把当前文件备份一份，误还原还能再回来
        var undoStamp = NewStamp();
        BackupFiles(undoStamp, toRestore.Where(t => File.Exists(t.Dst)).Select(t => (t.Dst, t.Rel)).ToList());

        foreach (var (src, dst, _) in toRestore)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            var content = File.ReadAllText(src, Encoding.UTF8);
            await Task.Run(() => AtomicWriteConf(dst, content));
        }
        _parseCache.Clear();
    }

    // ---------------------------------------------------------------- 保存（主服 / 国度分流）
    //By leewheel 20261224 原版 srvconf:recipe：应用现成配方（只应用目标尚未等于配方值的项，走正常备份/差异通道）
    public List<(string File, string Key, string Before, string After)> PreviewRecipe(string recipeId, string realmKey = "")
    {
        var recipe = Recipes.FirstOrDefault(r => r.Id == recipeId);
        var result = new List<(string, string, string, string)>();
        if (recipe == null) return result;
        var live = Overview(realmKey).SelectMany(g => g.Settings).ToDictionary(s => s.File + "|" + s.Key, s => s, StringComparer.OrdinalIgnoreCase);
        foreach (var ch in recipe.Changes)
        {
            var key = ch.File + "|" + ch.Key;
            if (live.TryGetValue(key, out var s))
            {
                if (s.Locked || SecretKey.IsMatch(s.Key) || IsManaged(s.File, s.Key, out _)) continue;
                if (!string.Equals((s.Value ?? "").Trim(), ch.Value.Trim(), StringComparison.Ordinal))
                    result.Add((ch.File, ch.Key, s.Value ?? "", ch.Value));
            }
            else if (string.IsNullOrEmpty(realmKey))
            {
                result.Add((ch.File, ch.Key, "（文件原值）", ch.Value));
            }
        }
        return result;
    }

    public async Task<int> ApplyRecipeAsync(string recipeId, string realmKey = "", IProgress<string> progress = null)
    {
        var recipe = Recipes.FirstOrDefault(r => r.Id == recipeId);
        if (recipe == null || recipe.Soon) throw new InvalidOperationException("这个方案暂不可用。");
        var live = Overview(realmKey).SelectMany(g => g.Settings).ToDictionary(s => s.File + "|" + s.Key, s => s, StringComparer.OrdinalIgnoreCase);
        var targets = new List<ConfSetting>();
        var realmValues = new List<(string File, string Key, string Value, string Kind, bool Reset)>();
        foreach (var ch in recipe.Changes)
        {
            if (!live.TryGetValue(ch.File + "|" + ch.Key, out var proto) || proto.Locked) continue;
            var kind = proto.Kind ?? "text";
            var val = kind is "int" or "number" ? ch.Value.Trim().Trim('"') : ch.Value.Trim();
            if (string.IsNullOrEmpty(realmKey))
            {
                if (!string.Equals((proto.Value ?? "").Trim(), val, StringComparison.Ordinal))
                    targets.Add(new ConfSetting { File = ch.File, Key = ch.Key, Kind = kind, Value = val, Original = proto.Value ?? "" });
            }
            else
            {
                realmValues.Add((ch.File, ch.Key, val, kind, string.Equals(val, proto.CoaValue, StringComparison.Ordinal)));
            }
        }
        if (string.IsNullOrEmpty(realmKey))
            return targets.Count == 0 ? 0 : await SaveAsync(targets, "", progress);
        if (realmValues.Count == 0) return 0;
        return await SaveRealmValuesAsync(realmKey, realmValues, progress);
    }
    //End By leewheel

    public async Task<int> SaveAsync(IEnumerable<ConfSetting> settings, string realmKey = "", IProgress<string> progress = null)
    {
        var changed = (settings ?? Enumerable.Empty<ConfSetting>()).Where(s => s.Changed).ToList();
        if (changed.Count == 0) return 0;

        if (!string.IsNullOrEmpty(realmKey))
            return await SaveRealmAsync(realmKey, changed.Select(s => (s.File, s.Key, s.Value, s.Kind, s.Original, s.CoaValue, reset: false, s.Origin == "mode")), progress);

        if (changed.Count > 500) throw new InvalidOperationException("一次最多保存 500 项，请分几次改。");
        var errors = new List<string>();
        var plans = new List<(string Full, string Rel, List<ConfSetting> Items)>();
        foreach (var fileGroup in changed.GroupBy(s => s.File))
        {
            var full = FilePath("", fileGroup.Key);
            if (!File.Exists(full))
            {
                errors.Add($"{fileGroup.Key}：找不到文件 {full}");
                continue;
            }
            var items = fileGroup.ToList();
            foreach (var s in items)
            {
                if (!KeyName.IsMatch(s.Key)) { errors.Add($"{s.Key}：键名不合法"); continue; }
                if (SecretKey.IsMatch(s.Key)) { errors.Add($"{s.Key}：账号密码/密钥类不允许在此修改"); continue; }
                if (IsManaged(s.File, s.Key, out _)) { errors.Add($"{s.Key}：每次启动都会被整合包改写，不允许修改"); continue; }
                if (s.Locked) { errors.Add($"{s.Key}：已锁定（{s.OriginText}）"); continue; }
                var value = NumericKinds.Contains(s.Kind) ? NormalizeNumber(s.Value) : (s.Value ?? "").Trim();
                s.Value = value;
                var problem = Validate(s.Kind, value, s.Choices);
                if (problem != null) errors.Add($"{s.Key}：{problem}");
            }
            plans.Add((full, Path.GetRelativePath(ServerRoot, full), items));
        }
        if (errors.Count > 0) throw new InvalidOperationException("有配置项没通过检查，没有写入任何文件：\n" + string.Join("\n", errors.Take(12)));

        var stamp = NewStamp();
        BackupFiles(stamp, plans.Select(p => (p.Full, p.Rel)).ToList());
        var count = 0;
        foreach (var (full, _, items) in plans)
        {
            var text = File.ReadAllText(full, Encoding.UTF8);
            foreach (var s in items)
            {
                text = WriteValue(text, s.Key, s.Value.Trim(), s.Kind);
                count++;
            }
            AtomicWriteConf(full, text);
            progress?.Report($"已写入 {Path.GetFileName(full)}");
        }
        RecordChanges(changed.Select(s => (s.File, s.Key, s.Kind == "quoted" ? $"\"{s.Value.Trim().Replace("\"", "")}\"" : s.Value.Trim())));
        _parseCache.Clear();
        return count;
    }

    // 国度的差异保存：严格对齐原版 saveSettings（只认 catalog、锁拒绝、validate、quoted 加引号、最多 200 条）
    public async Task<int> SaveRealmValuesAsync(string realmKey, List<(string File, string Key, string Value, string Kind, bool Reset)> changes, IProgress<string> progress = null)
    {
        if (string.IsNullOrEmpty(realmKey)) throw new InvalidOperationException("主服请走 SaveAsync。");
        if (changes == null || changes.Count == 0 || changes.Count > 200) throw new InvalidOperationException("一次要保存 1~200 项改动。");
        _ = Catalog;
        var lockMap = Imposed(realmKey);
        var own = ReadOwn(realmKey);
        var catalogList = AllSettings;
        var errors = new List<string>();
        var count = 0;

        foreach (var change in changes)
        {
            if (lockMap.TryGetValue(change.File, out var fl) && fl.ContainsKey(change.Key))
            { errors.Add($"{change.Key}：由这个游戏国度的模式强制设定"); continue; }
            if (SecretKey.IsMatch(change.Key)) { errors.Add($"{change.Key}：账号密码/密钥类不允许在此修改"); continue; }

            // 支持全部参数？原版国度只认 catalog；非 catalog 键允许通过全部参数写入吗？与原版一致只认 catalog
            var setting = catalogList.FirstOrDefault(item => item.File.Equals(change.File, StringComparison.OrdinalIgnoreCase) && item.Key == change.Key);
            if (setting == null) { errors.Add($"{change.Key}：不在可改目录里（国度请只改精选设置项）"); continue; }

            string bagKey = own.Keys.FirstOrDefault(k => k.Equals(setting.File, StringComparison.OrdinalIgnoreCase)) ?? setting.File;
            if (change.Reset)
            {
                if (own.TryGetValue(bagKey, out var bag)) { bag.Remove(change.Key); if (bag.Count == 0) own.Remove(bagKey); }
                count++;
                continue;
            }
            var text = NumericKinds.Contains(setting.Kind) ? NormalizeNumber(change.Value) : (change.Value ?? "").Trim();
            var problem = Validate(setting.Kind, text, setting.Choices);
            if (problem != null) { errors.Add($"{change.Key}：{problem}"); continue; }
            if (!own.TryGetValue(bagKey, out var targetBag)) own[bagKey] = targetBag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            targetBag[setting.Key] = setting.Kind == "quoted" ? $"\"{text}\"" : text;
            count++;
        }
        if (errors.Count > 0) throw new InvalidOperationException("有设置被拒绝，没有写入：\n" + string.Join("\n", errors.Take(12)));
        if (count > 0)
        {
            WriteOwn(realmKey, own);
            _parseCache.Clear();
            await Task.CompletedTask;
            progress?.Report($"已保存 {count} 项到国度的 settings.json");
        }
        return count;
    }

    private Task<int> SaveRealmAsync(string realmKey, IEnumerable<(string File, string Key, string Value, string Kind, string Original, string CoaValue, bool reset, bool modeLock)> items, IProgress<string> progress)
    {
        var list = items.ToList();
        var payload = new List<(string File, string Key, string Value, string Kind, bool Reset)>();
        foreach (var it in list)
        {
            if (it.modeLock) { payload.Add((it.File, it.Key, it.Value, it.Kind, false)); continue; }
            // 改回与主服一致或原本就是 own 且改回主服值时，删除差异沿用主服
            var reset = it.reset || string.Equals(it.Value ?? "", it.CoaValue ?? "", StringComparison.Ordinal);
            payload.Add((it.File, it.Key, it.Value, it.Kind, reset));
        }
        return SaveRealmValuesAsync(realmKey, payload, progress);
    }
    //End By leewheel

    // ---------------------------------------------------------------- 配置档导出 / 差异预览 / 导入（与原版互通）
    public JsonObject ExportProfile(string realmKey = "")
    {
        _ = Catalog;
        if (!string.IsNullOrEmpty(realmKey))
        {
            var own = ReadOwn(realmKey);
            var arr = new JsonArray();
            foreach (var bag in own.OrderBy(b => b.Key, StringComparer.Ordinal))
                foreach (var kv in bag.Value.OrderBy(k => k.Key, StringComparer.Ordinal))
                    if (!SecretKey.IsMatch(kv.Key))
                        arr.Add(new JsonObject { ["file"] = bag.Key, ["key"] = kv.Key, ["value"] = kv.Value });
            return new JsonObject
            {
                ["format"] = "coa-realm-profile", ["version"] = 1, ["createdAt"] = DateTime.UtcNow.ToString("o"),
                ["realmKey"] = realmKey, ["settings"] = arr,
            };
        }

        // 主服严格按原版 profile()：与 .dist 不同的项 + config-changes.json 记录项；排除 SECRET、含本机路径的值、managed 键
        var folder = ServerRoot.ToLowerInvariant().Replace('\\', '/');
        var map = new Dictionary<string, (string File, string Key, string Value)>(StringComparer.Ordinal);
        void Keep(string file, string key, string value)
        {
            var text = (value ?? "").Trim();
            if (SecretKey.IsMatch(key) || text.ToLowerInvariant().Replace('\\', '/').Contains(folder)) return;
            if (IsManaged(file, key, out _)) return;
            map[$"{file}|{key}"] = (file, key, text);
        }

        foreach (var slot in MainSlots())
        {
            if (string.IsNullOrEmpty(slot.DistPath) || slot.FullPath.Contains(".template")) continue;
            var mine = ReadParsedFile(slot.FullPath);
            var shipped = ReadParsedFile(slot.DistPath);
            foreach (var kv in mine)
                if (shipped.TryGetValue(kv.Key, out var dv) && !string.Equals(dv.Trim(), kv.Value.Trim(), StringComparison.Ordinal))
                    Keep(slot.Id, kv.Key, kv.Value);
        }
        var changes = JsonUtil.ReadNode(ChangesFile) as JsonObject;
        if (changes != null)
            foreach (var kv in changes)
            {
                var idx = kv.Key.IndexOf('|');
                if (idx > 0) Keep(kv.Key[..idx], kv.Key[(idx + 1)..], kv.Value?.ToString() ?? "");
            }

        var settings = new JsonArray();
        foreach (var item in map.Values.OrderBy(v => v.File, StringComparer.Ordinal).ThenBy(v => v.Key, StringComparer.Ordinal))
            settings.Add(new JsonObject { ["file"] = item.File, ["key"] = item.Key, ["value"] = item.Value });

        return new JsonObject
        {
            ["format"] = "squidbots-profile",
            ["version"] = 1,
            ["createdAt"] = DateTime.UtcNow.ToString("o"),
            ["launcher"] = typeof(UpdateViewModelMarker).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            ["bots"] = "",
            ["settings"] = settings,
        };
    }
    private sealed class UpdateViewModelMarker { }

    // 读取配置档并计算与当前选中对象（主服或国度）的差异预览，绝不直接落盘
    public ProfileReadResult ReadProfileForPreview(JsonObject data, string fileName, string targetRealmKey)
    {
        if (data == null) throw new InvalidOperationException("这个文件不是 JSON 配置档。");
        var format = data["format"]?.GetValue<string>() ?? "";
        var arr = data["settings"] as JsonArray ?? throw new InvalidOperationException("这个文件不是配置档（缺少 settings 列表）。");

        string srcRealm = "";
        if (format == "coa-realm-profile") srcRealm = data["realmKey"]?.GetValue<string>() ?? "";
        else if (format != "squidbots-profile") throw new InvalidOperationException("这不是 SquidBots 配置档（format 不是 squidbots-profile）。");

        var currentGroups = Overview(targetRealmKey);
        var currentMap = new Dictionary<string, ConfSetting>(StringComparer.Ordinal);
        foreach (var g in currentGroups) foreach (var s in g.Settings) currentMap[s.File + "|" + s.Key] = s;
        var imposed = string.IsNullOrEmpty(targetRealmKey) ? new Dictionary<string, Dictionary<string, string>>() : Imposed(targetRealmKey);

        var result = new ProfileReadResult
        {
            Format = format, Name = fileName,
            CreatedAt = data["createdAt"]?.GetValue<string>() ?? "",
            Bots = data["bots"]?.GetValue<string>() ?? "",
            Network = data["network"] as JsonObject,
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in arr.Take(3000))
        {
            if (item == null) continue;
            var file = (item["file"]?.GetValue<string>() ?? "").Trim();
            var key = (item["key"]?.GetValue<string>() ?? "").Trim();
            var value = item["value"]?.GetValue<string>() ?? item["value"]?.ToString() ?? "";
            if (file.Length == 0 || key.Length == 0) continue;
            var mapKey = file + "|" + key;
            if (!seen.Add(mapKey)) continue;

            var diff = new ProfileDiffItem { File = file, Key = key, Label = key, NewValue = Unquote(value) };
            if (SecretKey.IsMatch(key)) { diff.Skip = true; diff.Reason = "账号密码/密钥类跳过"; result.Items.Add(diff); continue; }
            if (string.IsNullOrEmpty(targetRealmKey))
            {
                var full = FilePath("", file);
                if (!File.Exists(full)) { diff.Skip = true; diff.Reason = "本机没有这份配置文件"; result.Items.Add(diff); continue; }
                var now = ReadValue(File.ReadAllText(full, Encoding.UTF8), key, "text");
                diff.OldValue = now;
                if (string.Equals(Unquote(now), diff.NewValue, StringComparison.Ordinal)) { diff.Skip = true; diff.Reason = "与当前值相同"; }
                else if (IsManaged(file, key, out _)) { diff.Skip = true; diff.Reason = "启动时由整合包改写"; }
                else if (!KeyName.IsMatch(key)) { diff.Skip = true; diff.Reason = "键名不合法"; }
            }
            else
            {
                if (imposed.TryGetValue(file, out var fl) && fl.ContainsKey(key)) { diff.Skip = true; diff.Reason = "由游戏模式强制决定"; result.Items.Add(diff); continue; }
                if (!string.IsNullOrEmpty(srcRealm) && srcRealm == targetRealmKey && format == "coa-realm-profile") { /* 同一国度差异也允许导入覆盖 */ }
                if (currentMap.TryGetValue(mapKey, out var cs))
                {
                    diff.Label = cs.Label;
                    diff.OldValue = cs.Value;
                    diff.NewValue = Unquote(value);
                    if (string.Equals(cs.Value, diff.NewValue, StringComparison.Ordinal)) { diff.Skip = true; diff.Reason = "与当前值相同"; }
                    else if (Validate(cs.Kind, diff.NewValue, cs.Choices) is { } prob) { diff.Skip = true; diff.Reason = prob; }
                }
                else
                {
                    // 不在 catalog 的键（例如从主服配置档导进国度）：国度只允许 catalog 项，跳过并说明
                    diff.Skip = true;
                    diff.Reason = "该键不在国度可改目录（或未在 .conf 中出现）";
                }
            }
            result.Items.Add(diff);
        }
        return result;
    }

    public async Task<int> ApplyProfileAsync(ProfileReadResult preview, string targetRealmKey, bool includeNetwork, IProgress<string> progress = null)
    {
        var accepted = preview.Items.Where(i => !i.Skip && i.Accepted).ToList();
        if (string.IsNullOrEmpty(targetRealmKey))
        {
            var list = new List<ConfSetting>();
            foreach (var item in accepted)
            {
                var kind = AllSettings.FirstOrDefault(s => s.File == item.File && s.Key == item.Key)?.Kind ?? InferKind(item.NewValue);
                if (string.IsNullOrEmpty(kind)) kind = "text";
                list.Add(new ConfSetting { File = item.File, Key = item.Key, Kind = kind, Value = item.NewValue, Original = item.OldValue ?? "" });
            }
            var written = await SaveAsync(list, "", progress);
            if (includeNetwork && preview.Network != null)
            {
                // 网络部分由 NetworkService 负责应用（在 ViewModel 层处理，避免这里耦合网络模块）
            }
            return written;
        }
        else
        {
            var changes = accepted.Select(i =>
            {
                var st = AllSettings.FirstOrDefault(s => s.File.Equals(i.File, StringComparison.OrdinalIgnoreCase) && s.Key == i.Key);
                var kind = st?.Kind ?? "text";
                // reset 语义：若导入的目标值等于主服值则沿用主服
                return (i.File, i.Key, Unquote(i.NewValue), kind, false);
            }).ToList();
            return await SaveRealmValuesAsync(targetRealmKey, changes.Take(200).ToList(), progress);
        }
    }

    private static string InferKind(string value)
    {
        var text = (value ?? "").Trim();
        if (Regex.IsMatch(text, "^\".*\"$")) return "quoted";
        if (Regex.IsMatch(text, @"^-?\d+$")) return "int";
        if (Regex.IsMatch(text, @"^-?\d*\.\d+$")) return "float";
        if (text is "0" or "1") return "int";
        return "text";
    }

    // 旧签名兼容（直接解析并写入主服，VM 新流程走 ReadProfileForPreview + ApplyProfileAsync）
    public async Task<int> ImportProfileAsync(JsonObject profile, string realmKey = "")
    {
        var preview = ReadProfileForPreview(profile, "配置档", realmKey);
        return await ApplyProfileAsync(preview, realmKey, false);
    }

    // ---------------------------------------------------------------- 「全部参数」（原版 srvconf:index，只限主服）
    public List<AllKeyEntry> Index()
    {
        _ = Catalog;
        var curated = new Dictionary<string, ConfSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in AllSettings) curated[s.File + "|" + s.Key] = s;

        var list = new List<AllKeyEntry>();
        foreach (var slot in MainSlots())
        {
            var values = ReadParsedFile(slot.FullPath);
            //By leewheel 20261224 原版 parseValues：按 ########## 横幅下的大写标题小节归类
            var sections = ParseSections(slot.FullPath);
            var defaults = !string.IsNullOrEmpty(slot.DistPath) ? ReadParsedFile(slot.DistPath) : new Dictionary<string, string>();
            var docs = ParseDocs(!string.IsNullOrEmpty(slot.DistPath) ? File.ReadAllText(slot.DistPath, Encoding.UTF8) : "");
            foreach (var kv in values)
            {
                var key = kv.Key;
                var secret = SecretKey.IsMatch(key);
                var value = kv.Value;
                defaults.TryGetValue(key, out var fallback);
                docs.TryGetValue(key, out var desc);
                sections.TryGetValue(key, out var secName);
                string kind = curated.TryGetValue(slot.Id + "|" + key, out var cs) ? cs.Kind
                    : (value.Trim() is "0" or "1" && (fallback == null || fallback.Trim() is "0" or "1") && Regex.IsMatch(key + " " + desc, "enable|allow|disable|use|show|only|ignore|auto", RegexOptions.IgnoreCase) ? "bool" : InferKind(value));
                string lockReason = "";
                if (secret) lockReason = "账号密码/密钥类不在启动器里修改";
                else if (IsManaged(slot.Id, key, out var mReason)) lockReason = mReason;
                list.Add(new AllKeyEntry
                {
                    File = slot.Id, Key = key,
                    Value = secret ? "" : (kind == "quoted" ? Unquote(value) : value),
                    Default = secret || fallback == null ? "" : (kind == "quoted" ? Unquote(fallback) : fallback),
                    Kind = kind, Section = secName ?? "", Description = (desc ?? "").Length > 600 ? desc[..600] : (desc ?? ""),
                    LockedReason = lockReason, Curated = cs != null,
                });
            }
        }
        return list;
    }

    //By leewheel 20261224 原版 parseValues 小节名提取：####... 横幅后 2 行内的 # 大写标题
    private static Dictionary<string, string> ParseSections(string filePath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(filePath)) return map;
        string section = "";
        var banner = -10;
        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (Regex.IsMatch(line, @"^\s*#{10,}\s*$")) { banner = index; continue; }
            var header = index - banner <= 2 ? Regex.Match(line, @"^\s*#\s{0,6}([A-Z][A-Z0-9 &/()-]{2,}?)\s*#*\s*$") : Match.Empty;
            if (header.Success && header.Groups[1].Value.Trim() != "SECTION INDEX") section = header.Groups[1].Value.Trim();
            var m = Regex.Match(line, @"^\s*([A-Za-z][A-Za-z0-9_.-]*)\s*=");
            if (m.Success && !map.ContainsKey(m.Groups[1].Value)) map[m.Groups[1].Value] = section;
        }
        return map;
    }
    //End By leewheel

    private static Dictionary<string, string> ParseDocs(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text)) return result;
        var commentLines = new List<string>();
        foreach (var raw in Regex.Split(text, "\r?\n"))
        {
            var line = raw.Trim();
            if (line.StartsWith('#'))
            {
                var content = line.TrimStart('#').Trim();
                if (content.StartsWith("Description:", StringComparison.OrdinalIgnoreCase)) content = content[12..].Trim();
                if (!content.StartsWith("Default:", StringComparison.OrdinalIgnoreCase) && content.Length > 0) commentLines.Add(content);
                continue;
            }
            var m = Regex.Match(line, @"^([A-Za-z][A-Za-z0-9_.-]*)\s*=");
            if (m.Success)
            {
                if (!result.ContainsKey(m.Groups[1].Value) && commentLines.Count > 0)
                    result[m.Groups[1].Value] = string.Join(" ", commentLines.TakeLast(4));
                commentLines.Clear();
            }
            else if (line.Length == 0) commentLines.Clear();
        }
        return result;
    }

    // 保存全部参数里的单项/多项（主服专用，按实际 kind 写 conf）
    public Task<int> SaveAllKeysAsync(IEnumerable<(AllKeyEntry Entry, string NewValue)> edits, IProgress<string> progress = null)
    {
        var list = new List<ConfSetting>();
        foreach (var pair in edits)
        {
            var entry = pair.Entry;
            var value = pair.NewValue;
            if (entry.IsLocked) throw new InvalidOperationException($"「{entry.Key}」被锁定：{entry.LockedReason}");
            var kind = entry.Kind;
            if (kind == "quoted") value = value ?? "";
            list.Add(new ConfSetting { File = entry.File, Key = entry.Key, Kind = kind, Value = value, Original = entry.Value, Choices = new List<ConfChoice>() });
        }
        return SaveAsync(list, "", progress);
    }

    // ---------------------------------------------------------------- 旧的「配置备份/恢复」兼容包装（指向原 .bak 逻辑已升级为 config-backups）
    public List<BackupEntry> Backups(string realmKey = "")
    {
        var list = new List<BackupEntry>();
        if (!string.IsNullOrEmpty(realmKey))
        {
            var dir = Path.Combine(ServerRoot, "Royaumes", realmKey);
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "settings.json.bak-*").OrderByDescending(f => f))
                    list.Add(new BackupEntry { Name = Path.GetFileName(f), Path = f, CreatedAt = File.GetLastWriteTime(f), Size = new FileInfo(f).Length });
        }
        return list;
    }

    public void RestoreBackup(string realmKey, BackupEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.Path) || !File.Exists(entry.Path)) throw new InvalidOperationException("备份文件不存在。");
        if (!string.IsNullOrEmpty(realmKey)) File.Copy(entry.Path, OwnFile(realmKey), true);
        else File.Copy(entry.Path, FilePath("", entry.Name.Split('.').First() + ".conf"), true);
        _parseCache.Clear();
    }

    // ---------------------------------------------------------------- 国度的模块开关（modulesOf / setModule）
    public static readonly Dictionary<string, (string Label, string File, string Key, string Hint, Dictionary<string, string> On, Dictionary<string, string> Off)> ModuleKeys =
        new(StringComparer.Ordinal)
        {
            ["bots"] = ("SquidBots 机器人", "playerbots.conf", "AiPlayerbot.Enabled", "这个国度开服时带随机机器人",
                new() { ["AiPlayerbot.Enabled"] = "1" }, new() { ["AiPlayerbot.Enabled"] = "0" }),
            ["ahbot"] = ("拍卖行机器人", "mod_ahbot.conf", "AuctionHouseBot.Enable", "Gavelgrin 拍卖行铺货",
                new() { ["AuctionHouseBot.Enable"] = "true" }, new() { ["AuctionHouseBot.Enable"] = "false" }),
            ["manastorm"] = ("无限法力风暴", "manastorm-endless.conf", "Manastorm.Enable", "法力风暴无尽挑战玩法",
                new() { ["Manastorm.Enable"] = "1", ["Manastorm.ClientMode"] = "2" }, new() { ["Manastorm.Enable"] = "0" }),
            ["rotation"] = ("输出循环助手", "coa.conf", "CoA.RotationAssist.Enable", "非 CoA 模式的国度通常由模式关闭",
                new() { ["CoA.RotationAssist.Enable"] = "1" }, new() { ["CoA.RotationAssist.Enable"] = "0" }),
            ["multirace"] = ("多种族", "coa_custom_races.conf", "CoACustomRaces.Enable", "额外可选种族（需客户端补丁）",
                new() { ["CoACustomRaces.Enable"] = "1" }, new() { ["CoACustomRaces.Enable"] = "0", ["CoACustomRaces.BotsEnable"] = "0" }),
        };

    private string CoaModuleText(string file)
    {
        //By leewheel 20261224 修复缓存只含 catalog 9 个文件导致 manastorm 主服值读不到（显示与实际相反）的 bug：直接读文件原文与 .dist
        var candidates = new[]
        {
            Path.Combine(ServerRoot, "configs", "modules", file),
            Path.Combine(ServerRoot, "CoA-Bots", "Core", "configs", "modules", file),
        };
        foreach (var p in candidates)
            if (File.Exists(p)) { try { return File.ReadAllText(p, Encoding.UTF8); } catch { } }
        foreach (var p in candidates)
            if (File.Exists(p + ".dist")) { try { return File.ReadAllText(p + ".dist", Encoding.UTF8); } catch { } }
        return null;
        //End By leewheel
    }

    public List<RealmModuleState> ModulesOf(string realmKey)
    {
        var own = ReadOwn(realmKey);
        var lockMap = Imposed(realmKey);
        var list = new List<RealmModuleState>();
        foreach (var pair in ModuleKeys)
        {
            var module = pair.Value;
            var text = CoaModuleText(module.File);
            if (text == null) continue;
            var coaOn = IsOn(ReadValue(text, module.Key, "text"));
            list.Add(new RealmModuleState { Id = pair.Key, Label = module.Label, File = module.File, Key = module.Key, Hint = module.Hint, CoaOn = coaOn, On = coaOn, Origin = "coa" });

            var item = list[list.Count - 1];
            if (lockMap.TryGetValue(module.File, out var fl) && fl.TryGetValue(module.Key, out var lockVal))
            {
                item.Origin = "mode"; item.On = IsOn(lockVal);
            }
            else if (own.TryGetValue(module.File, out var ob) && ob.TryGetValue(module.Key, out var mineVal))
            {
                item.Origin = "own"; item.On = IsOn(mineVal);
            }
            else
            {
                item.Origin = "coa"; item.On = coaOn;
            }
        }
        return list;
    }

    private static bool IsOn(string value) => Regex.IsMatch((value ?? "").Replace("\"", "").Trim(), "^(1|true)$", RegexOptions.IgnoreCase);

    public async Task<List<RealmModuleState>> SetModuleAsync(string realmKey, string id, string state)
    {
        if (!ModuleKeys.TryGetValue(id, out var module) || state is not ("on" or "off" or "coa"))
            throw new InvalidOperationException("未知的模块或开关状态。");
        var realmInfo = await _realms.ReadRealmSafeAsync(realmKey);
        if (realmInfo == null) throw new InvalidOperationException("先创建这个国度。");
        var lockMap = Imposed(realmKey);
        if (lockMap.TryGetValue(module.File, out var fl) && fl.ContainsKey(module.Key))
            throw new InvalidOperationException($"「{module.Label}」由这个游戏国度的模式决定，改不了。");
        if (await _realms.IsRealmRunningSafeAsync(realmKey))
            throw new InvalidOperationException("先停掉这个国度再改模块开关：模块只在开服时读取。");

        var own = ReadOwn(realmKey);
        if (!own.TryGetValue(module.File, out var bag)) own[module.File] = bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var allKeys = module.On.Keys.Union(module.Off.Keys).ToList();
        foreach (var k in allKeys) bag.Remove(k);
        if (state == "on") foreach (var kv in module.On) bag[kv.Key] = kv.Value;
        else if (state == "off") foreach (var kv in module.Off) bag[kv.Key] = kv.Value;
        if (bag.Count == 0) own.Remove(module.File);

        // 原版 setModule：只写 settings.json，不立即 WriteConfigs（下次启动或写拍卖行参数时统一生成）
        WriteOwn(realmKey, own);
        return await Task.Run(() => ModulesOf(realmKey));
    }
}

//By leewheel 20261224 RealmService 安全包装（避免配置服务直接依赖运行锁与私有方法）
public static class RealmServiceConfigExtensions
{
    public static async Task<RealmInfo> ReadRealmSafeAsync(this RealmService service, string realmKey) => await Task.Run(() =>
    {
        try { return service.ReadRealm(realmKey); } catch { return null; }
    });

    public static async Task<bool> IsRealmRunningSafeAsync(this RealmService service, string realmKey)
    {
        try
        {
            var list = await service.ListAsync();
            var r = list?.FirstOrDefault(x => x.Key == realmKey);
            return r != null && (r.State is "running" or "starting" or "stopping" or "foreign");
        }
        catch { return false; }
    }
}
//End By leewheel
