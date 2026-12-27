//By leewheel 20261224 国度列表卡片外观（与原版 realm-cards.cjs 同源业务逻辑）：
//  决定玩家在游戏「选择服务器」里看到的国度名称/副标题/背景卡面/简介文本/资料片图标。
//  铁律：GameMode 只能是 11（Conquest of Azeroth）——客户端把其它模式当官方付费模式，点选择会跳 ascension.gg 商店；
//  旧默认 Bronzebeard / Warcraft Reborn / CoaReborn 一律自动迁移到安全默认 Thrall1 / WCR，防止进不去服务器。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class RealmCardItem
{
    public int Mode { get; set; } = 11;
    public string Image { get; set; } = "Voljin";
    public long Description { get; set; } = 13977864;
    public string Name { get; set; } = "";
    public string Subtitle { get; set; } = "";

    public string ListName => string.IsNullOrWhiteSpace(Subtitle) ? (Name ?? "").Trim() : $"{(Name ?? "").Trim()} - {(Subtitle ?? "").Trim()}";
}

public sealed class RealmCardsData
{
    public int Version { get; set; } = 1;
    public int Expansion { get; set; }
    public Dictionary<string, RealmCardItem> Realms { get; set; } = new();
}

public sealed record CardImageOption(string Id, bool HasTitle)
{
    public string Label => HasTitle ? $"{Id} ★（自带大标题，会盖过服务器名）" : $"{Id}（背景图，显示文字服务器名）";
}

public sealed record CardDescOption(long Id, string Name)
{
    public string Label => Id == 0 ? "无简介文字" : $"{Name}（{Id}）";
}

public sealed record CardExpOption(int Id, string Label);

public sealed class RealmCardsService
{
    public const int ClientMode = 11;

    private static readonly Regex NameRule = new(@"^[\w '().]{0,24}$", RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<CardImageOption> Images = new[]
    {
        new CardImageOption("Voljin", true), new CardImageOption("Darkmoon", true), new CardImageOption("Bronzebeard", true),
        new CardImageOption("Rexxar", true), new CardImageOption("Area52", true), new CardImageOption("GrizzlyHills", true),
        new CardImageOption("Dawnrise", true), new CardImageOption("Elune", true), new CardImageOption("Malfurion", true),
        new CardImageOption("Default", false), new CardImageOption("Thrall1", false), new CardImageOption("Thrall2", false),
        new CardImageOption("Malganis", false), new CardImageOption("Archimonde", false), new CardImageOption("Alar", false),
        new CardImageOption("Daggerspine", false), new CardImageOption("Pilgrims", false), new CardImageOption("HallowsEnd", false),
    };

    public static readonly IReadOnlyList<CardDescOption> Descriptions = new[]
    {
        new CardDescOption(13977864, "Conquest of Azeroth 征服艾泽拉斯"),
        new CardDescOption(13977904, "Wildcard 百搭"),
        new CardDescOption(1397607, "Warcraft Reborn"),
        new CardDescOption(13977920, "Free-Pick 自由搭配（Theorycrafting）"),
        new CardDescOption(13977862, "Area 52"),
        new CardDescOption(13977866, "Thrall（第 8 赛季）"),
        new CardDescOption(1397605, "Elune（第 9 赛季）"),
        new CardDescOption(0, "无"),
    };

    public static readonly IReadOnlyList<CardExpOption> Expansions = new[]
    {
        new CardExpOption(0, "Vanilla（Progressive 经典旧世进度）"), new CardExpOption(1, "The Burning Crusade 燃烧的远征"), new CardExpOption(2, "Wrath of the Lich King 巫妖王之怒"),
    };

    private readonly AppPaths _paths;
    private readonly AppLog _log;

    public RealmCardsService(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    public string Root => _paths.ServerDir;
    private string FilePath => Path.Combine(Root, "Settings", "realm-cards.json");

    public static RealmCardsData Defaults()
    {
        return new RealmCardsData
        {
            Version = 1,
            Expansion = 0,
            Realms = new Dictionary<string, RealmCardItem>(StringComparer.OrdinalIgnoreCase)
            {
                ["coa"] = new() { Mode = 11, Image = "Voljin", Description = 13977864, Name = "", Subtitle = "" },
                ["wildcard"] = new() { Mode = 11, Image = "Darkmoon", Description = 13977904, Name = "Darkmoon", Subtitle = "" },
                ["reborn"] = new() { Mode = 11, Image = "Thrall1", Description = 1397607, Name = "WCR", Subtitle = "" },
                ["dawnrise"] = new() { Mode = 11, Image = "Dawnrise", Description = 13977920, Name = "Dawnrise", Subtitle = "Free Pick" },
                ["living"] = new() { Mode = 11, Image = "Malfurion", Description = 13977864, Name = "", Subtitle = "New server" },
            },
        };
    }

    public RealmCardItem DefaultFor(string key)
    {
        var d = Defaults().Realms;
        return d.TryGetValue(key ?? "", out var item) ? Clone(item) : new RealmCardItem { Mode = 11, Image = "Default", Description = 0, Name = "", Subtitle = "" };
    }

    private static RealmCardItem Clone(RealmCardItem item) => new() { Mode = item.Mode, Image = item.Image, Description = item.Description, Name = item.Name, Subtitle = item.Subtitle };

    public RealmCardsData Read()
    {
        try
        {
            if (!File.Exists(FilePath)) return CleanToData(new JsonObject { ["version"] = 0 }, withVersionZero: true);
            var text = File.ReadAllText(FilePath, Encoding.UTF8).TrimStart('﻿');
            var node = JsonNode.Parse(text) as JsonObject ?? new JsonObject();
            var version = Int(node["version"], 0);
            var cards = CleanToData(node, withVersionZero: version == 0);
            cards.Version = version == 0 ? 0 : 1;
            // 自动迁移磁盘残留的旧默认危险值（非 11 GameMode / 官方 Reborn 卡面名），迁移后立即写回
            if (MigrateInPlace(node, cards))
            {
                try { WriteAtomic(cards); } catch { }
            }
            return cards;
        }
        catch
        {
            return new RealmCardsData { Version = 0, Expansion = 0, Realms = DefaultRealmsDict() };
        }
    }

    private Dictionary<string, RealmCardItem> DefaultRealmsDict()
    {
        var dict = new Dictionary<string, RealmCardItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Defaults().Realms) dict[kv.Key] = Clone(kv.Value);
        return dict;
    }

    private RealmCardsData CleanToData(JsonObject node, bool withVersionZero)
    {
        var def = Defaults();
        var result = new RealmCardsData
        {
            Version = withVersionZero ? 0 : 1,
            Expansion = new[] { 0, 1, 2 }.Contains(Int(node["expansion"], 0)) ? Int(node["expansion"], 0) : 0,
            Realms = new Dictionary<string, RealmCardItem>(StringComparer.OrdinalIgnoreCase),
        };
        var realmsNode = node["realms"] as JsonObject;
        var keys = new HashSet<string>(def.Realms.Keys, StringComparer.OrdinalIgnoreCase);
        if (realmsNode != null) foreach (var kv in realmsNode) if (!string.IsNullOrWhiteSpace(kv.Key)) keys.Add(kv.Key);
        foreach (var key in keys)
        {
            var baseItem = def.Realms.TryGetValue(key, out var b) ? b : new RealmCardItem { Mode = 11, Image = "Default", Description = 0 };
            var itemNode = realmsNode?[key] as JsonObject;
            var image = Str(itemNode?["image"], baseItem.Image);
            if (!Images.Any(i => string.Equals(i.Id, image, StringComparison.Ordinal))) image = baseItem.Image;
            var desc = Long(itemNode?["description"], baseItem.Description);
            if (!Descriptions.Any(d => d.Id == desc)) desc = baseItem.Description;
            var name = Str(itemNode?["name"], baseItem.Name).Trim();
            if (!NameRule.IsMatch(name)) name = baseItem.Name;
            var sub = Str(itemNode?["subtitle"], baseItem.Subtitle).Trim();
            if (!NameRule.IsMatch(sub)) sub = baseItem.Subtitle;
            result.Realms[key] = new RealmCardItem { Mode = ClientMode, Image = image, Description = desc, Name = name, Subtitle = sub };
        }
        return result;
    }

    private bool MigrateInPlace(JsonObject raw, RealmCardsData cards)
    {
        var changed = false;
        var rawRealms = raw["realms"] as JsonObject;
        if (cards.Realms.TryGetValue("reborn", out var reborn))
        {
            var fixedItem = Clone(reborn);
            if (string.Equals(fixedItem.Image, "Bronzebeard", StringComparison.Ordinal)) fixedItem.Image = "Thrall1";
            if (string.Equals(fixedItem.Name, "Bronzebeard", StringComparison.Ordinal) || string.Equals(fixedItem.Name, "CoaReborn", StringComparison.Ordinal)) fixedItem.Name = "WCR";
            if (string.Equals(fixedItem.Subtitle, "Warcraft Reborn", StringComparison.Ordinal)) fixedItem.Subtitle = "";
            if (fixedItem.Image != reborn.Image || fixedItem.Name != reborn.Name || fixedItem.Subtitle != reborn.Subtitle)
            {
                cards.Realms["reborn"] = fixedItem;
                changed = true;
            }
        }
        if (rawRealms != null)
        {
            foreach (var kv in rawRealms)
            {
                if (kv.Value is not JsonObject obj) continue;
                if (obj["mode"] != null && Int(obj["mode"], 11) != ClientMode)
                {
                    if (cards.Realms.TryGetValue(kv.Key, out var it)) { it.Mode = ClientMode; changed = true; }
                }
            }
        }
        return changed;
    }

    public void Save(RealmCardsData data)
    {
        var json = new JsonObject
        {
            ["version"] = 1,
            ["expansion"] = data?.Expansion ?? 0,
        };
        var realms = new JsonObject();
        var source = data?.Realms ?? new Dictionary<string, RealmCardItem>();
        var allKeys = new HashSet<string>(Defaults().Realms.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in source.Keys) allKeys.Add(k);
        foreach (var key in allKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var baseItem = DefaultFor(key);
            var item = source.TryGetValue(key, out var found) ? found : baseItem;
            realms[key] = new JsonObject
            {
                ["mode"] = ClientMode,
                ["image"] = item.Image ?? baseItem.Image,
                ["description"] = item.Description,
                ["name"] = item.Name ?? "",
                ["subtitle"] = item.Subtitle ?? "",
            };
        }
        json["realms"] = realms;
        var cleaned = CleanToData(json, withVersionZero: false);
        WriteAtomic(cleaned);
    }

    private void WriteAtomic(RealmCardsData cards)
    {
        var dir = Path.Combine(Root, "Settings");
        Directory.CreateDirectory(dir);
        var json = new JsonObject
        {
            ["version"] = cards.Version <= 0 ? 1 : cards.Version,
            ["expansion"] = cards.Expansion,
        };
        var realms = new JsonObject();
        foreach (var kv in cards.Realms.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            realms[kv.Key] = new JsonObject
            {
                ["mode"] = ClientMode,
                ["image"] = kv.Value.Image,
                ["description"] = kv.Value.Description,
                ["name"] = kv.Value.Name ?? "",
                ["subtitle"] = kv.Value.Subtitle ?? "",
            };
        }
        json["realms"] = realms;
        var tmp = FilePath + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, json.ToJsonString(JsonUtil.WriteOptions), new UTF8Encoding(false));
        File.Move(tmp, FilePath, true);
    }

    public string CardListName(string key, string fallbackName)
    {
        var cards = Read();
        if (cards.Realms.TryGetValue(key, out var item))
        {
            if (!string.IsNullOrWhiteSpace(item.Name)) return item.ListName;
            if (string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(item.Subtitle))
            {
                var baseName = (fallbackName ?? "").Split(" - ")[0].Trim();
                return string.IsNullOrEmpty(baseName) ? item.Subtitle.Trim() : $"{baseName} - {item.Subtitle.Trim()}";
            }
        }
        return fallbackName ?? "";
    }

    //By leewheel 20261224 与原版 cards:save + applyCardNames + applyCards 同源：
    //  保存 JSON → 同步国度列表显示名（改 realm.json 与在线 MySQL realmlist，3396 只读不写库）→ 写 authserver 卡片配置 → 若配置有变且登录服在跑，只重启登录服
    public async Task<string> SaveAndApplyAsync(RealmCardsData data, NetworkService network, ServerControl server)
    {
        Save(data);
        var cards = Read();
        // 同步非主服国度的卡片名到 realm.json 和 realmlist（MySQL 不在线时下次开服自动写）
        var settingsPort = Int(JsonUtil.ReadNode(Path.Combine(Root, "Settings", "repack.json"))?["mysqlPort"], 0);
        var mysqlUp = settingsPort > 0 && settingsPort != 3396 && await PortUtil.IsOpenAsync(settingsPort, 300);
        foreach (var kv in cards.Realms)
        {
            if (string.Equals(kv.Key, "coa", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(kv.Value.Name)) continue;
            var realmFile = Path.Combine(Root, "Royaumes", kv.Key, "realm.json");
            var node = JsonUtil.ReadNode(realmFile) as JsonObject;
            if (node == null) continue;
            var listName = kv.Value.ListName;
            var id = Int(node["id"], 0);
            node["name"] = listName;
            JsonUtil.WriteNode(realmFile, node);
            if (mysqlUp && id > 0)
            {
                try { await new MySqlClient(Root, settingsPort).ExecAsync($"UPDATE acore_auth.realmlist SET name = '{listName.Replace("'", "")}' WHERE id = {id}"); } catch { }
            }
        }
        // 主服名字：卡片名留空则用「谁可以加入」里的名字（去掉旧副标题），副标题接在 " - " 后
        if (cards.Realms.TryGetValue("coa", out var coa))
        {
            var current = network.Read();
            var baseName = string.IsNullOrWhiteSpace(coa.Name) ? (current.Name ?? "").Split(" - ")[0].Trim() : coa.Name.Trim();
            var fullName = string.IsNullOrEmpty(coa.Subtitle?.Trim()) ? baseName : $"{baseName} - {coa.Subtitle.Trim()}";
            if (!string.IsNullOrWhiteSpace(fullName) && !string.Equals(current.Name, fullName, StringComparison.Ordinal))
            {
                try { await network.SaveAsync(current.Mode, current.Address, fullName); }
                catch
                {
                    try
                    {
                        var nf = Path.Combine(Root, "Settings", "network.json");
                        var nnode = JsonUtil.ReadNode(nf) as JsonObject ?? new JsonObject { ["mode"] = current.Mode, ["address"] = current.Address };
                        nnode["name"] = fullName;
                        JsonUtil.WriteNode(nf, nnode);
                    }
                    catch { }
                }
            }
        }

        var changed = await ApplyAsync();
        var touchedAuth = changed.Any(rel => rel.EndsWith("authserver.conf", StringComparison.OrdinalIgnoreCase));
        var authPort = Int(JsonUtil.ReadNode(Path.Combine(Root, "Settings", "repack.json"))?["authPort"], 3724);
        var authRunning = authPort > 0 && await PortUtil.IsOpenAsync(authPort, 300);
        if (!touchedAuth || !authRunning) return touchedAuth ? "later" : "";

        try
        {
            await server.StopAsync("auth");
            await server.StartAsync("auth");
            return "now";
        }
        catch (Exception ex)
        {
            _log.Warn("卡片保存后重启登录服失败（下次启动生效）：" + ex.Message);
            return "later";
        }
    }

    public bool PerRealmSupported()
    {
        foreach (var rel in new[] { Path.Combine("authserver.exe"), Path.Combine("Core", "authserver.exe") })
        {
            var file = Path.Combine(Root, rel);
            if (!File.Exists(file)) continue;
            try
            {
                var bytes = File.ReadAllBytes(file);
                var needle = Encoding.ASCII.GetBytes(".DescriptionSpell");
                return bytes.AsSpan().IndexOf(needle) >= 0;
            }
            catch { }
        }
        return false;
    }

    public async Task<Dictionary<string, int>> CardIdsAsync()
    {
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["coa"] = 1 };
        var realmsDir = Path.Combine(Root, "Royaumes");
        if (Directory.Exists(realmsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(realmsDir))
            {
                var key = Path.GetFileName(dir);
                var node = JsonUtil.ReadNode(Path.Combine(dir, "realm.json"));
                var id = Int(node?["id"], 0);
                if (id > 0) ids[key] = id;
            }
        }
        return await Task.FromResult(ids);
    }

    public async Task<List<string>> ApplyAsync()
    {
        var changed = new List<string>();
        var fileExists = File.Exists(FilePath);
        var cards = Read();
        if (!fileExists && cards.Version == 0)
        {
            cards = Defaults();
            WriteAtomic(cards);
        }
        var ids = await CardIdsAsync();
        var lines = new Dictionary<string, string>(StringComparer.Ordinal);
        lines["RealmCards.Expansion"] = cards.Expansion.ToString();
        lines["RealmCards.Image"] = "\"Default\"";
        var perRealm = PerRealmSupported();
        foreach (var kv in cards.Realms)
        {
            if (!ids.TryGetValue(kv.Key, out var id) || id <= 0) continue;
            lines[$"RealmCards.Realm.{id}.GameMode"] = ClientMode.ToString();
            if (perRealm)
            {
                lines[$"RealmCards.Realm.{id}.Image"] = $"\"{kv.Value.Image}\"";
                lines[$"RealmCards.Realm.{id}.DescriptionSpell"] = kv.Value.Description.ToString();
            }
        }

        foreach (var relative in new[] { Path.Combine("Settings", "authserver.conf.template"), Path.Combine("configs", "authserver.conf"), Path.Combine("Configs", "authserver.conf") })
        {
            var file = Path.Combine(Root, relative);
            if (!File.Exists(file)) continue;
            string text;
            try { text = File.ReadAllText(file, Encoding.UTF8); } catch { continue; }
            if (!Regex.IsMatch(text, "^RealmCards\\.Enable", RegexOptions.Multiline)) continue;
            var next = Rewrite(text, lines);
            if (string.Equals(next, text, StringComparison.Ordinal)) continue;
            try
            {
                var tmp = file + ".tmp-" + Environment.ProcessId;
                File.WriteAllText(tmp, next, new UTF8Encoding(false));
                File.Move(tmp, file, true);
                changed.Add(relative.Replace(Path.DirectorySeparatorChar, '/'));
            }
            catch (Exception ex) { _log.Warn("写入国度卡片配置失败（" + relative + "）：" + ex.Message); }
        }
        return changed;
    }

    // 把 Rewrite 需要写入的内容：先删全部旧 RealmCards.Realm.<id>.* 行，改/补全局键，再把每国度行插到 RealmCards.Image 后
    public string Rewrite(string text, Dictionary<string, string> lines)
    {
        var eol = text.Contains("\r\n") ? "\r\n" : "\n";
        var outText = Regex.Replace(text, @"^RealmCards\.Realm\.\d+\.\w+[ \t]*=.*(\r?\n|$)", "", RegexOptions.Multiline);
        var realmLines = new List<string>();
        foreach (var kv in lines)
        {
            if (kv.Key.StartsWith("RealmCards.Realm.", StringComparison.Ordinal))
            {
                realmLines.Add($"{kv.Key} = {kv.Value}");
                continue;
            }
            var pattern = new Regex($@"^({Regex.Escape(kv.Key)}[ \t]*=[ \t]*).*$", RegexOptions.Multiline);
            if (pattern.IsMatch(outText)) outText = pattern.Replace(outText, m => m.Groups[1].Value + kv.Value, 1);
            else outText = outText.TrimEnd() + eol + $"{kv.Key} = {kv.Value}" + eol;
        }
        if (realmLines.Count > 0)
        {
            outText = Regex.Replace(outText, @"^(RealmCards\.Image[ \t]*=.*)$", m => m.Groups[1].Value + eol + string.Join(eol, realmLines), RegexOptions.Multiline, TimeSpan.FromSeconds(2));
        }
        return outText;
    }

    private static string Str(JsonNode node, string fallback)
    {
        if (node == null) return fallback;
        try { return node.GetValue<string>(); } catch { return node.ToString(); }
    }

    private static int Int(JsonNode node, int fallback)
    {
        if (node == null) return fallback;
        try { return node.GetValue<int>(); } catch { return int.TryParse(node.ToString(), out var v) ? v : fallback; }
    }

    private static long Long(JsonNode node, long fallback)
    {
        if (node == null) return fallback;
        try { return node.GetValue<long>(); } catch { return long.TryParse(node.ToString(), out var v) ? v : fallback; }
    }
}
//End By leewheel
