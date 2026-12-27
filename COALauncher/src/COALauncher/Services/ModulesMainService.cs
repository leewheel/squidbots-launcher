using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261224 模块页业务（主服 8 张卡 + 国度三层开关 + 拍卖行/语言模型设置弹窗）
public sealed class AhbotValues
{
    public bool Buyer { get; set; } = true;
    public string Pace { get; set; } = "normal";     // slow / normal / fast / custom
    public int Price { get; set; } = 65;             // 50..100
    public bool CoaPrices { get; set; } = true;
    public int PerSeller { get; set; } = 20;         // 0..50
    public bool? Instant { get; set; } = true;
    public string Size { get; set; } = "normal";     // small / normal / large / custom
    public bool InstantKnown { get; set; }

    public string PaceLabel => Pace switch { "slow" => "慢（5~15 分钟一轮，每轮 1 件）", "normal" => "标准（1~3 分钟一轮，每轮 3 件）", "fast" => "快（1 分钟一轮，每轮 5 件）", _ => "自定义（conf 里手改过的值，不改动此项）" };
    public string SizeLabel => Size switch { "small" => "小（联盟/部落 700，中立 100）", "normal" => "标准（1400 / 200）", "large" => "大（2800 / 400）", _ => "自定义（conf 里手改过的值，不改动此项）" };
}

public sealed class MindValues
{
    public bool Enable { get; set; }
    public string Url { get; set; } = "http://127.0.0.1:11434";
    public string Model { get; set; } = "gemma3n:e4b";
    public int KeepAlive { get; set; } = 10;
    public int Timeout { get; set; } = 6000;
}

public sealed class DifficultyItem
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Checked { get; set; }
}

public sealed class MainModulesStatus
{
    public bool WorldRunning { get; set; }
    // SquidBots
    public bool SquidInstalled { get; set; }
    public bool SquidEnabled { get; set; } = true;
    // Multirace
    public bool MultiraceCore { get; set; }
    public int DbcCount { get; set; }
    public int DbcNeeded { get; } = 23;
    public string ClientPatchState { get; set; } = "unknown";
    public string ClientPatchText { get; set; } = "";
    public bool MultiraceEnabled { get; set; }
    public bool MultiraceBots { get; set; }
    public bool MultiraceScript { get; set; }
    // Ahbot
    public bool AhbotAvailable { get; set; }
    public bool AhbotEnabled { get; set; }
    // Dungeon Clear
    public bool DungeonAvailable { get; set; }
    public bool DungeonEnabled { get; set; }
    public bool DungeonDifficultyKnown { get; set; }
    public List<DifficultyItem> Difficulties { get; set; } = new();
    // Enchanter
    public bool EnchanterAvailable { get; set; }
    public bool EnchanterEnabled { get; set; }
    public bool EnchanterTier60 { get; set; } = true;
    public bool EnchanterTier70 { get; set; }
    public bool EnchanterTier80 { get; set; }
    public int EnchanterCost60 { get; set; } = 1;
    public int EnchanterCost70 { get; set; } = 5;
    public int EnchanterCost80 { get; set; } = 10;
    // Mind
    public bool MindAvailable { get; set; }
    public MindValues Mind { get; set; } = new();
    // Rotation
    public bool RotationAvailable { get; set; }
    public bool RotationEnabled { get; set; }
    public string RotationFile { get; set; } = "";
    // Manastorm
    public bool ManastormAvailable { get; set; }
    public bool ManastormEnabled { get; set; }
}

public sealed class ModulesMainService
{
    private static readonly string[] RacesIds = { "ZE1", "ZE2", "ZE3", "ZE5", "ZE6", "ZE7", "ZE8", "ZE9", "ZEA", "ZG", "ZH", "ZHA", "ZHM", "ZM", "ZVU", "ZES", "ZJ", "ZZE", "ZZR", "ZZS", "ZZT", "ZZU", "ZZV", "ZZW" };
    private static readonly string[] Tiers = { "60", "70", "80" };
    private static readonly string[] DiffIds = { "normal", "heroic", "mythic" };
    private static readonly Dictionary<string, string[]> Paces = new(StringComparer.Ordinal)
    {
        ["slow"] = new[] { "5:15", "1" }, ["normal"] = new[] { "1:3", "3" }, ["fast"] = new[] { "1", "5" },
    };
    private static readonly Dictionary<string, string[]> Sizes = new(StringComparer.Ordinal)
    {
        ["small"] = new[] { "700", "700", "100" }, ["normal"] = new[] { "1400", "1400", "200" }, ["large"] = new[] { "2800", "2800", "400" },
    };
    private static readonly HashSet<string> AhbotAllKeys = new(StringComparer.Ordinal)
    {
        "AuctionHouseBot.Buyer.Enabled", "AuctionHouseBot.MinutesBetweenBuyCycle", "AuctionHouseBot.Buyer.BuyCandidatesPerBuyCycle",
        "AuctionHouseBot.Buyer.AcceptablePriceModifier", "AuctionHouseBot.CompleteItemValueOverride.Enabled",
        "AuctionHouseBot.Buyer.MaxPurchasesPerSellerPerDay", "AuctionHouseBot.Buyer.InstantBids",
        "AuctionHouseBot.Alliance.MaxItems", "AuctionHouseBot.Horde.MaxItems", "AuctionHouseBot.Neutral.MaxItems",
    };

    private readonly AppPaths _paths;
    private readonly LauncherSettings _settings;
    private readonly ServerConfigService _conf;
    private readonly ServerControl _server;
    private readonly AppLog _log;
    private readonly RealmService _realms;
    private readonly Action<LauncherSettings> _saveSettings;

    public ModulesMainService(AppPaths paths, LauncherSettings settings, ServerConfigService conf, ServerControl server, AppLog log, RealmService realms, Action<LauncherSettings> saveSettings)
    {
        _paths = paths; _settings = settings; _conf = conf; _server = server; _log = log; _realms = realms; _saveSettings = saveSettings;
    }

    public string Root => _paths.ServerDir ?? "";
    private string ClientDir => _paths.ClientDir ?? "";
    private string ExePath => Path.Combine(Root, "worldserver.exe");
    private string RuntimePython => Path.Combine(Root, "Runtime", "python", "python.exe");
    private string MultiraceScript => Path.Combine(Root, "CoA-Bots", "coa_multirace.py");

    // 与原版 layout.botsConfigs/modules 对齐的候选目录顺序（主服）
    private IEnumerable<string> ModuleDirs()
    {
        yield return Path.Combine(Root, "CoA-Bots", "Core", "configs", "modules");
        yield return Path.Combine(Root, "configs", "modules");
        yield return Path.Combine(Root, "Core", "configs", "modules");
    }

    private string FindModuleConf(string name)
    {
        // 主服界面显示的开关：官方模板在 Settings 时优先模板（manage.py 每次启动从模板生成），否则用存在的 .conf
        foreach (var dir in ModuleDirs())
        {
            var f = Path.Combine(dir, name);
            if (File.Exists(f)) return f;
        }
        foreach (var dir in ModuleDirs())
        {
            var f = Path.Combine(dir, name) + ".dist";
            if (File.Exists(f)) return f[..^5];
        }
        return null;
    }

    private string ReadModuleText(string name)
    {
        foreach (var dir in ModuleDirs())
        {
            var f = Path.Combine(dir, name);
            if (File.Exists(f)) { try { return File.ReadAllText(f, Encoding.UTF8); } catch { } }
        }
        foreach (var dir in ModuleDirs())
        {
            var f = Path.Combine(dir, name) + ".dist";
            if (File.Exists(f)) { try { return File.ReadAllText(f, Encoding.UTF8); } catch { } }
        }
        return null;
    }

    private static string RawConf(string text, string key)
    {
        var m = Regex.Match(text ?? "", $@"^[ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*""?([^""\r\n#]*)""?", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static bool BoolOf(string v) => Regex.IsMatch((v ?? "").Replace("\"", "").Trim(), "^(1|true)$", RegexOptions.IgnoreCase);

    private static bool CoreSupports(string exe, string mark)
    {
        try
        {
            if (!File.Exists(exe)) return false;
            var needle = Encoding.ASCII.GetBytes(mark);
            var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4 << 20);
            using (fs)
            {
                var buffer = new byte[(4 << 20) + needle.Length];
                var tailLen = 0;
                int read;
                while ((read = fs.Read(buffer, tailLen, 4 << 20)) > 0)
                {
                    var span = buffer.AsSpan(0, tailLen + read);
                    if (span.IndexOf(needle) >= 0) return true;
                    tailLen = Math.Min(needle.Length - 1, tailLen + read);
                    if (tailLen > 0) Buffer.BlockCopy(buffer, (4 << 20) + read - tailLen, buffer, 0, tailLen);
                }
            }
            return false;
        }
        catch { return false; }
    }

    public bool IsWorldRunning()
    {
        try
        {
            //By leewheel 20261226 Task.Run 隔离同步等待：StatusAsync 内部续体不捕获 UI 上下文，杜绝主线程死锁
            var st = System.Threading.Tasks.Task.Run(() => _server.StatusAsync()).GetAwaiter().GetResult();
            var w = st.FirstOrDefault(s => s.Id == "world");
            return w != null && w.State is "running" or "starting" or "stopping" or "foreign";
        }
        catch
        {
            return Process.GetProcessesByName("worldserver").Length > 0;
        }
    }

    public bool IsGameRunning()
    {
        try
        {
            foreach (var name in new[] { "Wow", "WowClassic", "WowB" })
                if (Process.GetProcessesByName(name).Length > 0) return true;
        }
        catch { }
        return false;
    }

    // ---------------------------------------------------------------- 主服 8 卡状态汇总
    public async Task<MainModulesStatus> StatusAsync()
    {
        return await Task.Run(() =>
        {
            var s = new MainModulesStatus { WorldRunning = IsWorldRunning() };
            var playerbots = ReadModuleText("playerbots.conf");
            s.SquidInstalled = File.Exists(Path.Combine(Root, "CoA-Bots", "coa_bots.py")) || playerbots != null;
            s.SquidEnabled = !_settings.Modules.TryGetValue("squidbots", out var sq) || sq;

            s.MultiraceCore = CoreSupports(ExePath, "CoACustomRaces.Enable");
            var dbcDir = Path.Combine(ClientDir, "Data", "dbc_races");
            s.DbcCount = Directory.Exists(dbcDir) ? Directory.GetFiles(dbcDir, "*.dbc").Length : 0;
            var racesText = ReadModuleText("coa_custom_races.conf") ?? "";
            s.MultiraceEnabled = BoolOf(RawConf(racesText, "CoACustomRaces.Enable"));
            s.MultiraceBots = BoolOf(RawConf(racesText, "CoACustomRaces.BotsEnable"));
            s.MultiraceScript = File.Exists(MultiraceScript);
            ComputeClientPatch(s);

            var ah = ReadModuleText("mod_ahbot.conf");
            s.AhbotAvailable = ah != null;
            s.AhbotEnabled = BoolOf(RawConf(ah, "AuctionHouseBot.Enable"));

            var dc = ReadModuleText("mod_dungeon_clear.conf");
            s.DungeonAvailable = dc != null;
            s.DungeonEnabled = BoolOf(RawConf(dc, "DungeonClear.Enable"));
            s.DungeonDifficultyKnown = IsKnownInDist("mod_dungeon_clear.conf", "DungeonClear.AllowedDifficulties");
            var allowed = (RawConf(dc, "DungeonClear.AllowedDifficulties") ?? "normal,heroic,mythic").ToLowerInvariant().Split(',')
                .Select(x => x.Trim()).Where(x => DiffIds.Contains(x)).ToHashSet(StringComparer.Ordinal);
            if (allowed.Count == 0) allowed = DiffIds.ToHashSet(StringComparer.Ordinal);
            s.Difficulties = DiffIds.Select(d => new DifficultyItem { Id = d, Label = d switch { "normal" => "普通", "heroic" => "英雄", _ => "史诗" }, Checked = allowed.Contains(d) }).ToList();

            var en = ReadModuleText("npc_enchanter.conf") ?? ReadModuleText("mod_enchanter.conf") ?? ReadModuleText("enchanter_npc.conf");
            s.EnchanterAvailable = en != null;
            s.EnchanterEnabled = BoolOf(RawConf(en, "EnchanterNpc.Enable"));
            var tiers = (RawConf(en, "EnchanterNpc.AllowedTiers") ?? "60").Split(',').Select(t => t.Trim()).Where(t => Tiers.Contains(t)).ToList();
            if (!tiers.Contains("60")) tiers.Insert(0, "60");
            s.EnchanterTier60 = true;
            s.EnchanterTier70 = tiers.Contains("70");
            s.EnchanterTier80 = tiers.Contains("80");
            s.EnchanterCost60 = ReadGold(en, "EnchanterNpc.CostGold60", 1);
            s.EnchanterCost70 = ReadGold(en, "EnchanterNpc.CostGold70", 5);
            s.EnchanterCost80 = ReadGold(en, "EnchanterNpc.CostGold80", 10);

            s.MindAvailable = playerbots != null && playerbots.Contains("AiPlayerbot.CoaMind.");
            s.Mind = ReadMind(playerbots);

            var rotFiles = RotationCandidates();
            foreach (var rf in rotFiles)
            {
                if (!File.Exists(rf)) continue;
                var rt = File.ReadAllText(rf, Encoding.UTF8);
                s.RotationFile = rf;
                var val = RawConf(rt, "CoA.RotationAssist.Enable");
                var known = CoreSupports(ExePath, "CoA.RotationAssist.Enable");
                s.RotationAvailable = known;
                s.RotationEnabled = val == null ? known : BoolOf(val);
                break;
            }

            var ms = ReadModuleText("manastorm-endless.conf");
            s.ManastormAvailable = ms != null;
            s.ManastormEnabled = BoolOf(RawConf(ms, "Manastorm.Enable"));
            return s;
        });
    }

    private static int ReadGold(string text, string key, int def)
    {
        var raw = RawConf(text, key);
        return int.TryParse(raw, out var n) && n >= 0 ? n : def;
    }

    private bool IsKnownInDist(string name, string key)
    {
        foreach (var dir in ModuleDirs())
        {
            var d = Path.Combine(dir, name) + ".dist";
            if (File.Exists(d) && Regex.IsMatch(File.ReadAllText(d, Encoding.UTF8), $@"^[ \t]*{Regex.Escape(key)}[ \t]*=", RegexOptions.Multiline)) return true;
        }
        return false;
    }

    private List<string> RotationCandidates() => new()
    {
        Path.Combine(Root, "Settings", "coa.conf.template"),
        Path.Combine(Root, "CoA-Bots", "Core", "configs", "modules", "coa.conf"),
        Path.Combine(Root, "configs", "modules", "coa.conf"),
        Path.Combine(Root, "Core", "configs", "modules", "coa.conf"),
    };

    private void ComputeClientPatch(MainModulesStatus s)
    {
        if (string.IsNullOrWhiteSpace(ClientDir) || !Directory.Exists(ClientDir))
        {
            s.ClientPatchState = "unknown";
            s.ClientPatchText = "还没选择游戏客户端目录。";
            return;
        }
        var files = RacesIds.Select(id => $"Data/patch-{id}.MPQ").Concat(new[] { "EsteriaAppearance.dll" }).ToList();
        var active = files.Count(rel => File.Exists(Path.Combine(ClientDir, rel.Replace('/', Path.DirectorySeparatorChar))));
        var disabled = files.Count(rel => !File.Exists(Path.Combine(ClientDir, rel.Replace('/', Path.DirectorySeparatorChar))) && File.Exists(Path.Combine(ClientDir, rel.Replace('/', Path.DirectorySeparatorChar) + ".disabled")));
        var mpqActive = RacesIds.Count(id => File.Exists(Path.Combine(ClientDir, "Data", $"patch-{id}.MPQ")));
        var dllActive = File.Exists(Path.Combine(ClientDir, "EsteriaAppearance.dll"));
        s.ClientPatchState = mpqActive == 0 ? (disabled > 0 ? "disabled" : "no") : (mpqActive == RacesIds.Length && dllActive ? "yes" : "partial");
        s.ClientPatchText = s.ClientPatchState switch
        {
            "yes" => "游戏客户端已装好种族补丁（24 个 MPQ 与外观 DLL 齐全）。",
            "partial" => $"游戏客户端只装了一部分种族补丁（MPQ {mpqActive}/24）——没打补丁的客户端遇到新种族角色会崩溃。",
            "disabled" => "游戏里的种族补丁已被关闭（文件改名为 .disabled）。",
            _ => "游戏客户端里没有种族补丁（没打补丁的客户端不要遇到新种族角色）。",
        };
    }

    // ---------------------------------------------------------------- 主服各 setter
    private void EnsureWorldStopped()
    {
        if (IsWorldRunning()) throw new InvalidOperationException("先停止世界服再改模块开关：模块只在服务器启动时读取。");
    }

    // 原版 setModuleKeys：把目录里所有存在的同名模块 conf 一起更新（不存在但有 .dist 则从 .dist 生成），并留 .bak 备份
    private void WriteModuleAllDirs(string name, IDictionary<string, string> values)
    {
        var written = 0;
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH-mm-ss-fffZ");
        foreach (var dir in ModuleDirs())
        {
            var file = Path.Combine(dir, name);
            string text;
            if (File.Exists(file))
            {
                text = File.ReadAllText(file, Encoding.UTF8);
                try { File.Copy(file, file + ".bak-" + stamp, true); } catch { }
            }
            else if (File.Exists(file + ".dist"))
                text = File.ReadAllText(file + ".dist", Encoding.UTF8);
            else continue;

            foreach (var kv in values) text = ServerConfigService.WriteValue(text, kv.Key, kv.Value, "");
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            written++;
        }
        if (written == 0) throw new InvalidOperationException($"服务端里没有找到 {name}（连 .dist 也没有）。");
    }

    public Action<bool> SquidBotsChanged { get; set; }

    public void SetSquidBots(bool on)
    {
        EnsureWorldStopped();
        _settings.Modules["squidbots"] = on;
        _saveSettings?.Invoke(_settings);
        SquidBotsChanged?.Invoke(on);
    }
    //End By leewheel

    public void SetAhbot(bool on)
    {
        EnsureWorldStopped();
        WriteModuleAllDirs("mod_ahbot.conf", new Dictionary<string, string> { ["AuctionHouseBot.Enable"] = on ? "true" : "false" });
    }

    public void SetDungeon(bool on)
    {
        EnsureWorldStopped();
        WriteModuleAllDirs("mod_dungeon_clear.conf", new Dictionary<string, string> { ["DungeonClear.Enable"] = on ? "1" : "0" });
    }

    public void SetDungeonDifficulties(IEnumerable<string> list)
    {
        EnsureWorldStopped();
        var wanted = DiffIds.Where(d => list.Contains(d, StringComparer.Ordinal)).ToList();
        if (wanted.Count == 0) throw new InvalidOperationException("至少要保留一种难度。");
        WriteModuleAllDirs("mod_dungeon_clear.conf", new Dictionary<string, string> { ["DungeonClear.AllowedDifficulties"] = $"\"{string.Join(",", wanted)}\"" });
    }

    public void SetEnchanter(bool on)
    {
        EnsureWorldStopped();
        WriteEnchanter(new Dictionary<string, string> { ["EnchanterNpc.Enable"] = on ? "1" : "0" });
    }

    private void WriteEnchanter(Dictionary<string, string> values)
    {
        foreach (var name in new[] { "npc_enchanter.conf", "mod_enchanter.conf", "enchanter_npc.conf" })
        {
            if (ModuleDirs().Any(d => File.Exists(Path.Combine(d, name)) || File.Exists(Path.Combine(d, name) + ".dist")))
            {
                WriteModuleAllDirs(name, values);
                return;
            }
        }
        throw new InvalidOperationException("服务端里没有安装附魔 NPC 模块（找不到 enchanter 的 .conf/.dist）。");
    }

    public void SetEnchanterTiers(IEnumerable<string> list)
    {
        EnsureWorldStopped();
        var wanted = Tiers.Where(t => t == "60" || list.Contains(t, StringComparer.Ordinal)).ToList();
        WriteEnchanter(new Dictionary<string, string> { ["EnchanterNpc.AllowedTiers"] = $"\"{string.Join(",", wanted)}\"" });
    }

    public void SetEnchanterCost(string tier, int gold)
    {
        EnsureWorldStopped();
        if (!Tiers.Contains(tier)) throw new InvalidOperationException("未知的附魔档位。");
        if (gold < 0 || gold > 100000) throw new InvalidOperationException("金币价格要在 0 到 100000 之间。");
        WriteEnchanter(new Dictionary<string, string> { [$"EnchanterNpc.CostGold{tier}"] = gold.ToString() });
    }

    public void SetManastorm(bool on)
    {
        EnsureWorldStopped();
        WriteModuleAllDirs("manastorm-endless.conf", new Dictionary<string, string> { ["Manastorm.Enable"] = on ? "1" : "0", ["Manastorm.ClientMode"] = "2" });
    }

    public void SetRotation(bool on)
    {
        EnsureWorldStopped();
        if (!CoreSupports(ExePath, "CoA.RotationAssist.Enable")) throw new InvalidOperationException("当前服务端核心不支持输出循环助手（找不到 CoA.RotationAssist.Enable）。");
        var written = 0;
        foreach (var f in RotationCandidates())
        {
            if (!File.Exists(f)) continue;
            var text = File.ReadAllText(f, Encoding.UTF8);
            text = ServerConfigService.WriteValue(text, "CoA.RotationAssist.Enable", on ? "1" : "0", "");
            File.WriteAllText(f, text, new UTF8Encoding(false));
            written++;
        }
        if (written == 0) throw new InvalidOperationException("找不到 coa.conf（或模板 Settings/coa.conf.template）。");
    }

    public void SetMultiraceConf(bool on, bool bots = true)
    {
        EnsureWorldStopped();
        if (on)
        {
            if (!CoreSupports(ExePath, "CoACustomRaces.Enable")) throw new InvalidOperationException("当前 worldserver.exe 不支持新增种族。");
            if (ClientDir.Length > 0)
            {
                var cnt = RacesIds.Count(id => File.Exists(Path.Combine(ClientDir, "Data", $"patch-{id}.MPQ")));
                if (cnt < RacesIds.Length) throw new InvalidOperationException($"游戏客户端种族补丁不全（{cnt}/24 个 MPQ）。请先补齐客户端补丁。");
            }
        }
        var values = new Dictionary<string, string> { ["CoACustomRaces.Enable"] = on ? "1" : "0", ["CoACustomRaces.BotsEnable"] = (on && bots) ? "1" : "0" };
        // 原版 RACES_CONF 在 botsConfigs/modules/coa_custom_races.conf；两边都存在时以 bots 目录为官方脚本管理的那份，同时同步 configs/modules
        WriteModuleAllDirs("coa_custom_races.conf", values);
    }

    public async Task<string> RunMultiraceScriptAsync(bool on, bool apply)
    {
        EnsureWorldStopped();
        if (!File.Exists(MultiraceScript)) return null;
        if (!File.Exists(RuntimePython)) throw new InvalidOperationException("找不到整合包自带的 Python：Runtime\\python\\python.exe");
        var psi = new ProcessStartInfo(RuntimePython)
        {
            WorkingDirectory = Path.Combine(Root, "CoA-Bots"),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-X"); psi.ArgumentList.Add("utf8");
        psi.ArgumentList.Add(MultiraceScript); psi.ArgumentList.Add(on ? "on" : "off");
        psi.ArgumentList.Add("--json"); psi.ArgumentList.Add("--repack"); psi.ArgumentList.Add(Root);
        if (apply) psi.ArgumentList.Add("--apply");
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动多种族切换脚本。");
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        var allTask = Task.WhenAll(outTask, errTask);
        var timeoutTask = Task.Delay(TimeSpan.FromMinutes(30));
        var done = await Task.WhenAny(allTask, timeoutTask);
        if (!ReferenceEquals(done, allTask)) { try { p.Kill(true); } catch { } throw new TimeoutException("多种族脚本执行超时。"); }
        await Task.WhenAll(outTask, errTask);
        await p.WaitForExitAsync();
        var stdout = await outTask;
        var stderr = await errTask;
        var lastJson = stdout.Replace("\r\n", "\n").Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
        if (!string.IsNullOrEmpty(lastJson))
        {
            try
            {
                var node = JsonNode.Parse(lastJson);
                var errNode = node?["error"];
                if (errNode != null) throw new InvalidOperationException(errNode["text"]?.GetValue<string>() ?? errNode.ToString());
            }
            catch (System.Text.Json.JsonException) { }
        }
        if (p.ExitCode != 0) throw new InvalidOperationException("多种族切换脚本失败：" + (string.IsNullOrWhiteSpace(stderr) ? $"退出码 {p.ExitCode}" : string.Join(" / ", stderr.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(3)).Trim()));
        return lastJson ?? stdout;
    }

    public async Task<string> RunClientPatchAndConfAsync(bool on)
    {
        await Task.Run(() => SetClientPatch(on));
        return on
            ? "多种族客户端补丁已启用（已改名恢复 patch-*.MPQ 与 EsteriaAppearance.dll）。请确认服务端种族 DBC 与多种族开关也已同步开启。"
            : "多种族客户端补丁已停用（对应文件已改名为 .disabled，未删除）。patch-T.MPQ、patch-Z.MPQ、dinput8.dll 未受影响。";
    }

    public void SetClientPatch(bool on)
    {
        if (string.IsNullOrWhiteSpace(ClientDir) || !Directory.Exists(ClientDir)) throw new InvalidOperationException("还没有选择游戏客户端目录。");
        if (IsGameRunning()) throw new InvalidOperationException("先关闭游戏客户端再切换客户端种族补丁。");
        // 只改 24 个种族 MPQ 和 EsteriaAppearance.dll；patch-T.MPQ/patch-Z.MPQ 与 dinput8.dll 绝不碰（与原版一致）
        foreach (var id in RacesIds)
        {
            var mpq = Path.Combine(ClientDir, "Data", $"patch-{id}.MPQ");
            RenamePatch(mpq, on);
        }
        RenamePatch(Path.Combine(ClientDir, "EsteriaAppearance.dll"), on);
    }

    private static void RenamePatch(string path, bool enable)
    {
        if (enable)
        {
            if (!File.Exists(path) && File.Exists(path + ".disabled")) File.Move(path + ".disabled", path);
        }
        else
        {
            if (File.Exists(path) && !File.Exists(path + ".disabled")) File.Move(path, path + ".disabled");
        }
    }

    // ---------------------------------------------------------------- 拍卖行设置（主服与国度共用逻辑）
    public bool AhbotInstantKnown()
    {
        foreach (var dir in ModuleDirs())
        {
            var d = Path.Combine(dir, "mod_ahbot.conf.dist");
            if (File.Exists(d) && Regex.IsMatch(File.ReadAllText(d, Encoding.UTF8), @"^[ \t]*AuctionHouseBot\.Buyer\.InstantBids[ \t]*=", RegexOptions.Multiline)) return true;
        }
        return false;
    }

    public AhbotValues ReadAhbot(string realmKey = "")
    {
        var text = ReadModuleText("mod_ahbot.conf");
        if (text == null) throw new InvalidOperationException("找不到拍卖行模块（mod_ahbot.conf），拍卖行设置来自 CoA Bots 2.5 及以上版本。");
        var ownBag = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(realmKey))
        {
            var own = _conf.ReadOwn(realmKey);
            if (own.TryGetValue("mod_ahbot.conf", out var b)) ownBag = b;
        }
        string Get(string key)
        {
            if (ownBag.TryGetValue(key, out var ov)) return ov.Trim('"');
            return RawConf(text, key)?.Trim('"');
        }
        var priceRaw = double.TryParse(Get("AuctionHouseBot.Buyer.AcceptablePriceModifier"), out var pv) ? pv : 0.65;
        var perSellerRaw = int.TryParse(Get("AuctionHouseBot.Buyer.MaxPurchasesPerSellerPerDay"), out var ps) ? ps : 20;
        return new AhbotValues
        {
            Buyer = ownBag.ContainsKey("AuctionHouseBot.Buyer.Enabled") || RawConf(text, "AuctionHouseBot.Buyer.Enabled") != null ? BoolOf(Get("AuctionHouseBot.Buyer.Enabled")) : true,
            Pace = MatchPace(Get),
            Price = Math.Clamp((int)Math.Round(priceRaw * 100), 50, 100),
            CoaPrices = Get("AuctionHouseBot.CompleteItemValueOverride.Enabled") == null || BoolOf(Get("AuctionHouseBot.CompleteItemValueOverride.Enabled")),
            PerSeller = Math.Clamp(perSellerRaw, 0, 50),
            Instant = Get("AuctionHouseBot.Buyer.InstantBids") == null ? (bool?)null : BoolOf(Get("AuctionHouseBot.Buyer.InstantBids")),
            Size = MatchSize(Get),
            InstantKnown = AhbotInstantKnown(),
        };
    }

    private static string MatchPace(Func<string, string> get)
    {
        foreach (var kv in Paces)
            if (RawString(get("AuctionHouseBot.MinutesBetweenBuyCycle")) == kv.Value[0] && RawString(get("AuctionHouseBot.Buyer.BuyCandidatesPerBuyCycle")) == kv.Value[1]) return kv.Key;
        return "custom";
    }
    private static string MatchSize(Func<string, string> get)
    {
        foreach (var kv in Sizes)
            if (RawString(get("AuctionHouseBot.Alliance.MaxItems")) == kv.Value[0] && RawString(get("AuctionHouseBot.Horde.MaxItems")) == kv.Value[1] && RawString(get("AuctionHouseBot.Neutral.MaxItems")) == kv.Value[2]) return kv.Key;
        return "custom";
    }
    private static string RawString(string v) => (v ?? "").Replace("\"", "").Trim();

    public async Task<string> SaveAhbotAsync(AhbotValues values, string realmKey = "")
    {
        if (values == null) throw new InvalidOperationException("缺少设置内容。");
        var instantKnown = AhbotInstantKnown();
        var kv = new Dictionary<string, string>(StringComparer.Ordinal);
        kv["AuctionHouseBot.Buyer.Enabled"] = values.Buyer ? "true" : "false";
        if (Paces.TryGetValue(values.Pace, out var pace))
        {
            kv["AuctionHouseBot.MinutesBetweenBuyCycle"] = pace[0];
            kv["AuctionHouseBot.Buyer.BuyCandidatesPerBuyCycle"] = pace[1];
        }
        kv["AuctionHouseBot.Buyer.AcceptablePriceModifier"] = (Math.Clamp(values.Price, 50, 100) / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        kv["AuctionHouseBot.CompleteItemValueOverride.Enabled"] = values.CoaPrices ? "true" : "false";
        kv["AuctionHouseBot.Buyer.MaxPurchasesPerSellerPerDay"] = Math.Clamp(values.PerSeller, 0, 50).ToString();
        if (instantKnown) kv["AuctionHouseBot.Buyer.InstantBids"] = values.Instant == true ? "true" : "false";
        if (Sizes.TryGetValue(values.Size, out var size))
        {
            kv["AuctionHouseBot.Alliance.MaxItems"] = size[0];
            kv["AuctionHouseBot.Horde.MaxItems"] = size[1];
            kv["AuctionHouseBot.Neutral.MaxItems"] = size[2];
        }

        bool running;
        int raPort = 0;
        if (string.IsNullOrEmpty(realmKey))
        {
            WriteModuleAllDirs("mod_ahbot.conf", kv);
            running = IsWorldRunning();
            raPort = MainRaPort();
        }
        else
        {
            var own = _conf.ReadOwn(realmKey);
            if (!own.TryGetValue("mod_ahbot.conf", out var bag)) own["mod_ahbot.conf"] = bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var oldKey in bag.Keys.ToList()) if (!AhbotAllKeys.Contains(oldKey)) bag.Remove(oldKey);
            foreach (var pair in kv) bag[pair.Key] = pair.Value;
            _conf.WriteOwn(realmKey, own);

            var list = await _realms.ListAsync();
            var info = list.FirstOrDefault(r => r.Key == realmKey);
            running = info != null && (info.State == "running" || info.State == "starting");
            raPort = info?.RaPort ?? 0;
            if (raPort <= 0) raPort = (await _realms.PortsForAsync(realmKey)).ra;
            if (running)
                await _realms.WriteConfigsAsync(realmKey);
        }

        var reloaded = false;
        if (running && raPort > 0)
        {
            try
            {
                await _server.RaCommandAsync(raPort, "ahbot reload", 30000);
                reloaded = true;
            }
            catch (Exception ex) { _log.Warn("ahbot reload 指令失败：" + ex.Message); }
        }
        return running ? (reloaded ? "拍卖行设置已保存，并已向正在运行的世界服发送 ahbot reload 立即生效。" : "拍卖行设置已保存（世界服正在运行，RA 热加载未成功，重启该服后生效）。")
                       : "拍卖行设置已保存，下次启动世界服时生效。";
    }

    // 主服 RA 端口：优先读 configs\worldserver.conf（或模板）的 Ra.Port，回退 3443
    public int MainRaPort()
    {
        var candidates = new[]
        {
            Path.Combine(Root, "configs", "worldserver.conf"),
            Path.Combine(Root, "Settings", "worldserver.conf.template"),
        };
        foreach (var f in candidates)
        {
            if (!File.Exists(f)) continue;
            var v = RawConf(File.ReadAllText(f, Encoding.UTF8), "Ra.Port");
            if (int.TryParse(v, out var p) && p > 0) return p;
        }
        return 3443;
    }

    public async Task<string> EmptyAuctionAsync()
    {
        if (!IsWorldRunning()) throw new InvalidOperationException("先启动主服世界服，才能清空拍卖行。");
        await _server.RaCommandAsync(MainRaPort(), "ahbot empty", 120000);
        return "已向主服世界服发送「ahbot empty」清空拍卖行指令（请留意服务端日志确认执行完成）。";
    }

    // ---------------------------------------------------------------- 语言模型设置
    private MindValues ReadMind(string text)
    {
        var v = new MindValues();
        if (text == null) return v;
        string Get(string k) => RawConf(text, k)?.Trim('"');
        v.Enable = BoolOf(Get("AiPlayerbot.CoaMind.Enable"));
        if (!string.IsNullOrEmpty(Get("AiPlayerbot.CoaMind.Url"))) v.Url = Get("AiPlayerbot.CoaMind.Url");
        if (!string.IsNullOrEmpty(Get("AiPlayerbot.CoaMind.Model"))) v.Model = Get("AiPlayerbot.CoaMind.Model");
        if (double.TryParse(Get("AiPlayerbot.CoaMind.KeepAliveMinutes"), out var ka) && ka >= 1) v.KeepAlive = (int)Math.Clamp(Math.Round(ka), 1, 60);
        if (double.TryParse(Get("AiPlayerbot.CoaMind.TimeoutMs"), out var to) && to >= 1000) v.Timeout = (int)Math.Clamp(Math.Round(to), 1000, 30000);
        return v;
    }

    public MindValues ReadMindSettings()
    {
        var conf = FindModuleConf("playerbots.conf") ?? FindModuleConf("playerbots.conf.dist");
        var text = conf != null && File.Exists(conf) ? File.ReadAllText(conf, Encoding.UTF8) : "";
        if (!text.Contains("AiPlayerbot.CoaMind.")) throw new InvalidOperationException("playerbots.conf 里没有 AiPlayerbot.CoaMind 设置项，当前版本机器人模块不支持语言模型。");
        return ReadMind(text);
    }

    public async Task<string> SaveMindAsync(MindValues input)
    {
        if (input == null) throw new InvalidOperationException("缺少语言模型设置。");
        var url = (input.Url ?? "").Trim();
        if (url.Length > 0 && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("语言模型地址必须以 http:// 开头（该功能不支持 https）。");
        if (url.Length == 0) url = "http://127.0.0.1:11434";
        var model = (input.Model ?? "").Trim();
        if (model.Length == 0) model = "gemma3n:e4b";
        var keep = Math.Clamp(input.KeepAlive, 1, 60);
        var timeout = Math.Clamp(input.Timeout, 1000, 30000);
        var wasRunning = IsWorldRunning();

        var values = new Dictionary<string, string>
        {
            ["AiPlayerbot.CoaMind.Enable"] = input.Enable ? "1" : "0",
            ["AiPlayerbot.CoaMind.Url"] = $"\"{url}\"",
            ["AiPlayerbot.CoaMind.Model"] = $"\"{model}\"",
            ["AiPlayerbot.CoaMind.KeepAliveMinutes"] = keep.ToString(),
            ["AiPlayerbot.CoaMind.TimeoutMs"] = timeout.ToString(),
        };
        WriteModuleAllDirs("playerbots.conf", values);
        await Task.CompletedTask;
        return wasRunning ? "语言模型设置已保存。服务器正在运行，重启世界服后新设置才会生效。" : "语言模型设置已保存，下次启动世界服时生效。";
    }
}
//End By leewheel
