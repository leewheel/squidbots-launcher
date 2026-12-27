//By leewheel 20261224 省电模式 eco（与原版 eco.cjs 同源业务逻辑）：
//  开启后，某世界连续 10 分钟没有真人玩家时，把 AiPlayerbot.BotActiveAlone 写为 1 并 RA reload config 让远处机器人休眠；
//  一旦有真人上线立刻还原玩家原值。原值先持久化到 Royaumes/eco-state.json：启动器崩溃/断电/强杀都不会弄丢，
//  开服前与启动器每次启动都会先把未运行世界里的 eco 值还原。
//  机器人版本 < 2.9.1（.reload config 不重读该键）不进入省电。只读 SELECT 查在线真人数，绝不向数据库写入任何内容。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class EcoRealmStatus
{
    public bool On { get; set; }
    public bool Asleep { get; set; }
    public string Since { get; set; } = "";
}

public sealed class EcoService
{
    public const string KeyName = "AiPlayerbot.BotActiveAlone";
    public const string EcoValue = "1";
    public static readonly TimeSpan EcoAfter = TimeSpan.FromMinutes(10);

    private readonly AppPaths _paths;
    private readonly RepackSettings _repack;
    private readonly ServerControl _server;
    private readonly AppLog _log;
    private readonly SemaphoreSlim _tickGate = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _lastSeen = new(StringComparer.OrdinalIgnoreCase);

    public EcoService(AppPaths paths, RepackSettings repack, ServerControl server, AppLog log)
    {
        _paths = paths;
        _repack = repack;
        _server = server;
        _log = log;
    }

    public string Root => _paths.ServerDir;
    private string StateFile => Path.Combine(Root, "Royaumes", "eco-state.json");
    private string OptionsFile(string key) => string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(Root, "Settings", "repack.json")
        : Path.Combine(Root, "Royaumes", key, "realm.json");
    private string ConfOf(string key) => string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(Root, "configs", "modules", "playerbots.conf")
        : Path.Combine(Root, "Royaumes", key, "configs", "modules", "playerbots.conf");
    private string WorldConfOf(string key) => string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(Root, "configs", "worldserver.conf")
        : Path.Combine(Root, "Royaumes", key, "configs", "worldserver.conf");

    public bool Supported
    {
        get
        {
            var raw = BotsVersion("coa");
            if (string.IsNullOrWhiteSpace(raw)) return true;
            var m = Regex.Match(raw, @"^(\d+)\.(\d+)(?:\.(\d+))?");
            if (!m.Success) return true;
            var parts = new[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0 };
            var since = new[] { 2, 9, 1 };
            for (int i = 0; i < 3; i++) if (parts[i] != since[i]) return parts[i] > since[i];
            return true;
        }
    }

    private string BotsVersion(string key)
    {
        try
        {
            var conf = ConfOf(key);
            if (File.Exists(conf))
            {
                var text = File.ReadAllText(conf, Encoding.UTF8);
                var m = Regex.Match(text, @"^[ \t]*#[ \t]*AiPlayerbot\.Version[ \t]*=[ \t]*([0-9][0-9.]*)", RegexOptions.Multiline);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch { }
        try
        {
            var rel = Path.Combine(Root, "CoA-Bots", "release.json");
            if (File.Exists(rel)) return JsonUtil.ReadNode(rel)?["version"]?.ToString() ?? "";
        }
        catch { }
        return "";
    }

    private JsonObject Records()
    {
        try { return JsonUtil.ReadNode(StateFile) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    private void SaveRecords(JsonObject all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        if (all.Count == 0) { try { File.Delete(StateFile); } catch { } return; }
        var tmp = StateFile + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, all.ToJsonString(JsonUtil.WriteOptions), new UTF8Encoding(false));
        File.Move(tmp, StateFile, true);
    }

    public EcoRealmStatus StatusOf(string key)
    {
        var rec = Records();
        return new EcoRealmStatus
        {
            On = IsEnabled(key),
            Asleep = rec[key] is JsonObject,
            Since = (rec[key] as JsonObject)?["at"]?.ToString() ?? "",
        };
    }

    public bool IsEnabled(string key)
    {
        try { return JsonUtil.ReadNode(OptionsFile(key))?["eco"]?.GetValue<bool>() == true; }
        catch { return false; }
    }

    public async Task SetEnabledAsync(string key, bool on)
    {
        var file = OptionsFile(key);
        var node = JsonUtil.ReadNode(file) as JsonObject;
        if (node == null) throw new InvalidOperationException("这个国度还没建好，先把它建出来。");
        node["eco"] = on;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, node.ToJsonString(JsonUtil.WriteOptions), new UTF8Encoding(false));
        File.Move(tmp, file, true);
        lock (_lastSeen) _lastSeen.Remove(key);
        if (!on) await WakeAsync(key, reload: true).ConfigureAwait(false);
    }

    private static string ValueOf(string text)
    {
        var m = Regex.Match(text ?? "", @"^[ \t]*AiPlayerbot\.BotActiveAlone[ \t]*=[ \t]*""?([^""\r\n#]*)""?", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string ReplaceEcoText(string text)
    {
        var pattern = @"^[ \t]*AiPlayerbot\.BotActiveAlone[ \t]*=.*(\r?\n)?";
        if (Regex.IsMatch(text, pattern, RegexOptions.Multiline))
            return Regex.Replace(text, pattern, m => $"{KeyName} = {EcoValue}" + (m.Groups[1].Success ? m.Groups[1].Value : ""), RegexOptions.Multiline);
        var eol = text.Contains("\r\n") ? "\r\n" : "\n";
        return text.TrimEnd() + eol + $"{KeyName} = {EcoValue}" + eol;
    }

    private static string RestoreEcoText(string text, string original)
    {
        var pattern = @"^[ \t]*AiPlayerbot\.BotActiveAlone[ \t]*=.*(\r?\n)?";
        if (original == null) return Regex.Replace(text, pattern, "", RegexOptions.Multiline);
        return Regex.Replace(text, pattern, m => $"{KeyName} = {original}" + (m.Groups[1].Success ? m.Groups[1].Value : Environment.NewLine), RegexOptions.Multiline);
    }

    private (int world, int ra) PortsOf(string key)
    {
        var file = string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Root, "Settings", "repack.json")
            : Path.Combine(Root, "Royaumes", key, "realm.json");
        var node = JsonUtil.ReadNode(file);
        int world = ReadInt(node?["worldPort"], 0), ra = ReadInt(node?["raPort"], 0);
        if (string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase))
        {
            if (world <= 0) world = _repack.WorldPort > 0 ? _repack.WorldPort : 8085;
            if (ra <= 0) ra = _repack.RaPort > 0 ? _repack.RaPort : 3443;
        }
        return (world, ra);
    }

    private static int ReadInt(JsonNode node, int fallback) => node != null && int.TryParse(node.ToString(), out var v) ? v : fallback;

    private static async Task<bool> PortOpenAsync(int port)
    {
        if (port <= 0) return false;
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(600);
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch { return false; }
    }

    // 只读统计在线真人：排除随机机器人账号前缀与副本/拍卖行机器人专用账号
    private async Task<int?> CountPlayersAsync(string key)
    {
        try
        {
            var wsText = File.Exists(WorldConfOf(key)) ? File.ReadAllText(WorldConfOf(key), Encoding.UTF8) : "";
            var auth = DbNameFromConf(wsText, "LoginDatabaseInfo") ?? "acore_auth";
            var chars = DbNameFromConf(wsText, "CharacterDatabaseInfo") ?? (string.Equals(key, "coa", StringComparison.OrdinalIgnoreCase) ? "acore_characters" : $"acore_characters_{key}");
            var botConf = File.Exists(ConfOf(key)) ? File.ReadAllText(ConfOf(key), Encoding.UTF8) : "";
            var prefixMatch = Regex.Match(botConf, @"^[ \t]*AiPlayerbot\.RandomBotAccountPrefix[ \t]*=[ \t]*""?([A-Za-z0-9_]*)", RegexOptions.Multiline);
            var prefix = prefixMatch.Success ? prefixMatch.Groups[1].Value : "rndbot";
            if (!Regex.IsMatch(auth, "^[A-Za-z0-9_]{1,64}$") || !Regex.IsMatch(chars, "^[A-Za-z0-9_]{1,64}$") || !Regex.IsMatch(prefix, "^[A-Za-z0-9_]{0,64}$")) return null;
            var query = $"SELECT COUNT(*) FROM `{chars}`.characters c JOIN `{auth}`.account a ON a.id = c.account " +
                        $"WHERE c.online = 1 AND a.username NOT LIKE '{prefix.ToUpperInvariant()}%' AND a.username NOT IN ('DCDRIVER','AHBOT')";
            var mysql = new MySqlClient(Root, _repack.MysqlPort);
            var rows = await mysql.QueryRowsAsync(query, 30000).ConfigureAwait(false);
            if (rows.Count > 0 && rows[0].Count > 0 && int.TryParse(rows[0][0], out var count)) return count;
            return null;
        }
        catch (Exception ex)
        {
            _log.Warn($"省电模式读取 {key} 在线人数失败（不影响游戏）：{ex.Message}");
            return null;
        }
    }

    private static string DbNameFromConf(string text, string option)
    {
        var m = Regex.Match(text ?? "", $@"^[ \t]*{Regex.Escape(option)}[ \t]*=[ \t]*""?([^""\r\n]*)", RegexOptions.Multiline);
        if (!m.Success) return null;
        var parts = m.Groups[1].Value.Split(';');
        return parts.Length >= 5 ? parts[4].Trim() : null;
    }

    private async Task<bool> SleepAsync(string key)
    {
        var file = ConfOf(key);
        if (!File.Exists(file)) return false;
        var text = await File.ReadAllTextAsync(file, Encoding.UTF8).ConfigureAwait(false);
        var original = ValueOf(text);
        if (original != null && double.TryParse(original, out var num) && num <= 1) return false; // 玩家本来就关得更省
        var all = Records();
        all[key] = new JsonObject { ["original"] = original, ["at"] = DateTimeOffset.Now.ToString("O") };
        SaveRecords(all);
        await File.WriteAllTextAsync(file, ReplaceEcoText(text), new UTF8Encoding(false)).ConfigureAwait(false);
        var ports = PortsOf(key);
        try { await _server.RaCommandAsync(ports.ra, "reload config", 30000).ConfigureAwait(false); } catch { }
        _log.Info($"省电模式：{key} 连续 10 分钟无真人玩家，远处机器人已休眠（原值 {original ?? "无"}）。");
        return true;
    }

    public async Task<bool> WakeAsync(string key, bool reload = false)
    {
        var all = Records();
        if (all[key] is not JsonObject record) return false;
        var original = record["original"]?.ToString();
        var file = ConfOf(key);
        if (File.Exists(file))
        {
            var text = await File.ReadAllTextAsync(file, Encoding.UTF8).ConfigureAwait(false);
            if (string.Equals(ValueOf(text), EcoValue, StringComparison.Ordinal))
                await File.WriteAllTextAsync(file, RestoreEcoText(text, original), new UTF8Encoding(false)).ConfigureAwait(false);
        }
        all.Remove(key);
        SaveRecords(all);
        if (reload)
        {
            var ports = PortsOf(key);
            try { await _server.RaCommandAsync(ports.ra, "reload config", 30000).ConfigureAwait(false); } catch { }
        }
        _log.Info($"省电模式：{key} 已还原机器人的原活跃值。");
        return true;
    }

    // 开服前与启动器启动时：把所有未在跑的世界从 eco 休眠值还原（原版 wakeStopped）
    public async Task WakeStoppedAsync(string onlyKey = null)
    {
        var keys = Records().Select(kv => kv.Key).ToList();
        foreach (var key in keys)
        {
            if (onlyKey != null && !string.Equals(key, onlyKey, StringComparison.OrdinalIgnoreCase)) continue;
            var ports = PortsOf(key);
            if (ports.world <= 0) continue;
            if (!await PortOpenAsync(ports.world).ConfigureAwait(false))
                await WakeAsync(key, reload: false).ConfigureAwait(false);
        }
    }

    public async Task TickAsync()
    {
        if (!await _tickGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            await WakeStoppedAsync().ConfigureAwait(false);
            var supported = Supported;
            var all = Records();
            var knownKeys = new List<string> { "coa" };
            var realmsDir = Path.Combine(Root, "Royaumes");
            if (Directory.Exists(realmsDir)) knownKeys.AddRange(Directory.EnumerateDirectories(realmsDir).Select(Path.GetFileName));
            var enabledKeys = supported ? knownKeys.Where(IsEnabled).ToList() : new List<string>();

            foreach (var recKey in all.Select(kv => kv.Key).ToList())
                if (!enabledKeys.Contains(recKey, StringComparer.OrdinalIgnoreCase))
                    await WakeAsync(recKey, reload: true).ConfigureAwait(false);

            foreach (var key in enabledKeys)
            {
                var ports = PortsOf(key);
                if (ports.world <= 0 || !await PortOpenAsync(ports.world).ConfigureAwait(false))
                {
                    lock (_lastSeen) _lastSeen.Remove(key);
                    continue;
                }
                var count = await CountPlayersAsync(key).ConfigureAwait(false);
                if (count == null) continue;
                var asleep = Records()[key] is JsonObject;
                if (count.Value > 0)
                {
                    lock (_lastSeen) _lastSeen[key] = DateTimeOffset.UtcNow;
                    if (asleep) await WakeAsync(key, reload: true).ConfigureAwait(false);
                }
                else
                {
                    DateTimeOffset last;
                    lock (_lastSeen)
                    {
                        if (!_lastSeen.TryGetValue(key, out last)) { last = DateTimeOffset.UtcNow; _lastSeen[key] = last; }
                    }
                    if (!asleep && DateTimeOffset.UtcNow - last >= EcoAfter)
                        await SleepAsync(key).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) { _log.Warn("省电模式巡检异常（不影响游戏）：" + ex.Message); }
        finally { _tickGate.Release(); }
    }
}
//End By leewheel
