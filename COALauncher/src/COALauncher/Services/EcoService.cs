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
    //By leewheel 20261230 将已保存的选择与核心确认的运行状态分开。
    public string Detail { get; set; } = "";
    //End By leewheel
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
    //By leewheel 20261230 鲜活使用独立开关文件，避免重建国度配置或更新包覆盖此选择。
    private static bool IsLiving(string key) => string.Equals(key, "living", StringComparison.OrdinalIgnoreCase);
    private string LivingPreference => Path.Combine(Root, "Royaumes", "living", "eco.enabled");
    private sealed record LivingStatus(DateTimeOffset At, bool Enabled, bool Asleep, bool HasPlayer, uint Base, bool BotsEnabled, string Error);
    private volatile LivingStatus _livingStatus;
    private readonly SemaphoreSlim _livingProbe = new(1, 1);

    public void ClearLivingRuntime() => _livingStatus = new(DateTimeOffset.UtcNow, false, false, false, 0, false, "世界服未运行；启动后按已保存的选择执行");

    public async Task RefreshLivingAsync(bool force = false)
    {
        if (!force && _livingStatus is { } last && DateTimeOffset.UtcNow - last.At < TimeSpan.FromSeconds(3)) return;
        if (!await _livingProbe.WaitAsync(force ? 5000 : 0).ConfigureAwait(false)) return;
        try
        {
            var (world, ra) = PortsOf("living");
            if (!await PortOpenAsync(world).ConfigureAwait(false))
            {
                _livingStatus = new(DateTimeOffset.UtcNow, false, false, false, 0, false, "世界服未运行；启动后按已保存的选择执行");
                return;
            }
            var ports = await PortUtil.ListeningMapAsync().ConfigureAwait(false);
            if (ra <= 0 || !ports.TryGetValue(world, out var worldPid) || !ports.TryGetValue(ra, out var raPid) || worldPid != raPid ||
                !string.Equals(ProcessTable.PathOf(worldPid, true), Path.Combine(Root, "worldserver.exe"), StringComparison.OrdinalIgnoreCase))
            {
                _livingStatus = new(DateTimeOffset.UtcNow, false, false, false, 0, false, "未能确认此国度的本机控制台，运行状态未知");
                return;
            }
            var answer = await _server.RaCommandAsync(ra, "playerbots eco-status", 3000).ConfigureAwait(false);
            var match = Regex.Match(answer, @"^COA_ECO_V1 1 ([01]) ([01]) ([01]) (\d+) ([01])\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            _livingStatus = match.Success && uint.TryParse(match.Groups[4].Value, out var activity)
                ? new(DateTimeOffset.UtcNow, match.Groups[1].Value == "1", match.Groups[2].Value == "1", match.Groups[3].Value == "1", activity, match.Groups[5].Value == "1", "")
                : new(DateTimeOffset.UtcNow, false, false, false, 0, false, "当前世界服未确认支持此开关；更新核心后仅重启鲜活世界");
        }
        catch (Exception ex)
        {
            _livingStatus = new(DateTimeOffset.UtcNow, false, false, false, 0, false, $"世界服未确认运行状态：{ex.Message}");
        }
        finally { _livingProbe.Release(); }
    }
    //End By leewheel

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
        //By leewheel 20261230 恢复记录不是生效回执；鲜活只显示刚从对应进程读回的状态。
        var rec = Records();
        bool on = IsEnabled(key);
        if (IsLiving(key))
        {
            if (rec[key] is JsonObject)
                return new() { On = on, Detail = "旧版机器人省电值待恢复；仅重启鲜活世界后再验证" };
            var actual = _livingStatus;
            if (actual == null || DateTimeOffset.UtcNow - actual.At > TimeSpan.FromSeconds(12))
                return new() { On = on, Detail = "已保存；等待世界服确认" };
            if (actual.Error.Length > 0) return new() { On = on, Detail = actual.Error };
            if (actual.Enabled != on) return new() { On = on, Asleep = actual.Asleep, Detail = "已保存；正在等待世界服切换" };
            return new()
            {
                On = on,
                Asleep = actual.Asleep,
                Detail = !on ? "自动省电已关闭（世界服已确认）" :
                    !actual.BotsEnabled || actual.Base <= 1 ? "自动省电已开启；当前机器人设定无需再降载" :
                    actual.Asleep ? "已生效：仅远处机器人的活跃比例降低" :
                    actual.HasPlayer ? "自动省电已开启；有真人，正常游玩" : "自动省电已开启；等待连续无人 10 分钟",
            };
        }
        return new EcoRealmStatus
        {
            On = on,
            Detail = rec[key] is JsonObject ? "旧版已请求机器人降载；核心未提供运行状态回执" : "",
            Since = (rec[key] as JsonObject)?["at"]?.ToString() ?? "",
        };
        //End By leewheel
    }

    public bool IsEnabled(string key)
    {
        //By leewheel 20261230 新格式有明确的关闭值；缺文件时保留旧启动器保存过的偏好。
        if (IsLiving(key) && File.Exists(LivingPreference))
        {
            try { return File.ReadAllText(LivingPreference, Encoding.ASCII) == "1\n"; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        //End By leewheel
        try { return JsonUtil.ReadNode(OptionsFile(key))?["eco"]?.GetValue<bool>() == true; }
        catch { return false; }
    }

    public async Task SetEnabledAsync(string key, bool on)
    {
        //By leewheel 20261230 原子提交一个开关，不修改任何 .conf 或重载整套配置。
        if (IsLiving(key))
        {
            if (!File.Exists(OptionsFile(key))) throw new InvalidOperationException("鲜活世界还没有创建。");
            WriteLivingPreference(on);
            _livingStatus = null;
            await RefreshLivingAsync(force: true).ConfigureAwait(false);
            return;
        }
        //End By leewheel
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

    //By leewheel 20261230 旧版只在显式开启时迁移偏好；新装和缺字段仍是关闭。
    private void WriteLivingPreference(bool on)
    {
        var tmp = LivingPreference + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, on ? "1\n" : "0\n", Encoding.ASCII);
        File.Move(tmp, LivingPreference, true);
    }

    private void PrepareLivingPreference()
    {
        if (!File.Exists(LivingPreference) && IsEnabled("living")) WriteLivingPreference(true);
    }
    //End By leewheel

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
        //By leewheel 20261230 兼容尚未保存端口的鲜活国度，与国度启动器默认偏移一致。
        else if (IsLiving(key) && node != null)
        {
            if (world <= 0) world = (_repack.WorldPort > 0 ? _repack.WorldPort : 8085) + 400;
            if (ra <= 0) ra = (_repack.RaPort > 0 ? _repack.RaPort : 3443) + 400;
        }
        //End By leewheel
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
        //By leewheel 20261230 旧核心没有生效回执，不把一次写盘或命令返回冒充运行状态。
        var ports = PortsOf(key);
        await _server.RaCommandAsync(ports.ra, "reload config", 30000).ConfigureAwait(false);
        _log.Info($"省电模式：已向 {key} 请求重载，旧核心无法验证机器人当前活跃比例。");
        return true;
        //End By leewheel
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
        //By leewheel 20261230 控制台失败时保留恢复记录，供下一轮重试或停机恢复。
        if (reload)
        {
            var ports = PortsOf(key);
            await _server.RaCommandAsync(ports.ra, "reload config", 30000).ConfigureAwait(false);
        }
        all.Remove(key);
        SaveRecords(all);
        _log.Info(reload ? $"省电模式：已请求 {key} 恢复原活跃值，旧核心未确认运行态。" : $"省电模式：{key} 已在停机时还原配置。");
        return true;
        //End By leewheel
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
            //By leewheel 20261230 鲜活的无人计时归世界服。旧记录只在停服时安全还原，不再向运行中的鲜活写配置。
            PrepareLivingPreference();
            //End By leewheel
            var supported = Supported;
            var all = Records();
            var knownKeys = new List<string> { "coa" };
            var realmsDir = Path.Combine(Root, "Royaumes");
            if (Directory.Exists(realmsDir)) knownKeys.AddRange(Directory.EnumerateDirectories(realmsDir).Select(Path.GetFileName));
            //By leewheel 20261230 不再对鲜活国度运行旧版轮询和文件重载。
            var enabledKeys = supported ? knownKeys.Where(k => !IsLiving(k) && IsEnabled(k)).ToList() : new List<string>();

            foreach (var recKey in all.Select(kv => kv.Key).ToList())
                if (!IsLiving(recKey) && !enabledKeys.Contains(recKey, StringComparer.OrdinalIgnoreCase))
                    await WakeAsync(recKey, reload: true).ConfigureAwait(false);
            //End By leewheel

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
        //By leewheel 20261230 巡检失败应明确报告，不能提示省电已经生效。
        catch (Exception ex) { _log.Warn("省电模式巡检未完成：" + ex.Message); }
        //End By leewheel
        finally { _tickGate.Release(); }
    }
}
//End By leewheel
