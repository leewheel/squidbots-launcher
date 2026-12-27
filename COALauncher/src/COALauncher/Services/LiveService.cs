using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261215 首页「在线情况」：原版 live:stats 的三个数（在线玩家、机器人在线、世界服占用）
// ① 在线玩家：直接问本库 acore_characters.characters 里 online=1 的人数，比拉 remote console 稳（省一套 RA 会话）
// ② 机器人在线：读 logs\bot-status.json（playerbots 每 5 秒写一次，超过 60 秒就当世界服已经停了）
// ③ 世界服占用：WMI 读进程的工作集内存与累计 CPU
public sealed class LiveSnapshot
{
    public bool ServerRunning { get; set; }
    public int Players { get; set; } = -1;          // -1 = 没读到（库没开）
    public int Bots { get; set; } = -1;
    public int BotsInCombat { get; set; }
    public long MemoryBytes { get; set; }
    public TimeSpan Cpu { get; set; }
    public bool Heartbeat { get; set; }
    public string Error { get; set; } = "";

    public string PlayersText => Players < 0 ? "—" : Players.ToString();
    public string BotsText => Bots < 0 ? "—" : Bots.ToString();
    public string MemoryText => MemoryBytes <= 0 ? "—" : (MemoryBytes / 1048576.0).ToString("0") + " MB";
    public string CpuText => Cpu <= TimeSpan.Zero ? "—" : Cpu.TotalSeconds.ToString("0") + " 秒";
    //By leewheel 20261225 世界服没在跑时一律显示「没开服」（原来只看日志心跳，停服后旧日志时间还新鲜会误报「世界服在推进」）
    public string HeartbeatText => !ServerRunning ? "没开服" : (Heartbeat ? "世界服在推进" : "日志停刷");
}

public sealed class LiveService
{
    private readonly AppPaths _paths;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;

    public LiveService(AppPaths paths, RepackSettings repack, AppLog log)
    {
        _paths = paths;
        _repack = repack;
        _log = log;
    }

    //By leewheel 20261226 重写在线读数的世界服归属判定：
    // 旧版只要发现本包目录下任意一个 worldserver 进程，内存从进程读，但 bot-status / Server.log 心跳 / 在线人数却写死读主服目录和主服库；
    // 一键开服「跳过主服、只起跟随国度」时：玩家其实在 Malfurion(living) 的 acore_characters_living 库、机器人在 living\Logs\bot-status.json，
    // 于是界面出现「在线 1（主服库残留）、机器人 0、日志停刷」。现在按监听端口找到实际在跑的世界服，所有数据统一取自那一份世界服。
    private DateTime _lastLiveErrLogAt = DateTime.MinValue;

    private sealed class WorldProcInfo
    {
        public int Pid;
        public long Memory;
        public TimeSpan Cpu;
    }

    public async Task<LiveSnapshot> SnapshotAsync(bool queryDatabase = true)
    {
        var snap = new LiveSnapshot();
        var root = _paths.ServerDir;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return snap;

        var worlds = FindWorldProcesses(root);
        var map = await PortUtil.ListeningMapAsync().ConfigureAwait(false);
        snap.ServerRunning = worlds.Count > 0;

        string logsDir = null, botFile = null, charDb = null;
        long mem = 0;
        TimeSpan cpu = TimeSpan.Zero;

        void UseWorld(int pid, string worldDir, string charsFallback)
        {
            var w = worlds.FirstOrDefault(x => x.Pid == pid);
            if (w != null) { mem = w.Memory; cpu = w.Cpu; }
            logsDir = PickDir(worldDir, "Logs", "logs") ?? worldDir;
            botFile = PickFile(logsDir, "bot-status.json") ?? PickFile(worldDir, "bot-status.json");
            charDb = ReadCharacterDb(Path.Combine(worldDir, "configs", "worldserver.conf")) ?? charsFallback;
        }

        var mainPort = _repack.WorldPort > 0 ? _repack.WorldPort : 8085;
        if (map.TryGetValue(mainPort, out var mainPid) && worlds.Any(w => w.Pid == mainPid))
        {
            // 主服世界服在监听：读主服
            UseWorld(mainPid, root, "acore_characters");
        }
        else
        {
            // 主服没监听：找在监听端口的国度世界服（Royaumes\<key>\realm.json 里的 worldPort）
            var realmsRoot = Path.Combine(root, "Royaumes");
            if (Directory.Exists(realmsRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(realmsRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var node = JsonUtil.ReadNode(Path.Combine(dir, "realm.json"));
                    var port = 0;
                    int.TryParse(node?["worldPort"]?.ToString(), out port);
                    if (port <= 0) continue;
                    if (map.TryGetValue(port, out var rpid) && worlds.Any(w => w.Pid == rpid))
                    {
                        var key = Path.GetFileName(dir);
                        UseWorld(rpid, dir, $"acore_characters_{key}");
                        break;
                    }
                }
            }
            // 世界服还在初始化（端口未监听）时退而取本包任一 worldserver 进程显示内存
            if (logsDir == null && worlds.Count > 0)
                UseWorld(worlds[0].Pid, root, "acore_characters");
        }

        snap.MemoryBytes = mem;
        snap.Cpu = cpu;

        if (botFile != null && snap.ServerRunning)
        {
            var status = ReadBotStatus(botFile);
            snap.Bots = status?.count ?? 0;
            snap.BotsInCombat = status?.combat ?? 0;
        }
        else
        {
            snap.Bots = 0;
        }

        snap.Heartbeat = Heartbeat(logsDir, botFile, root, snap.ServerRunning);
        if (!queryDatabase || !snap.ServerRunning || string.IsNullOrEmpty(charDb)) return snap;
        //End By leewheel

        // 查库硬性上限 12 秒：mysql.exe 慢或卡住时绝不能把上层 _liveBusy 拖死，超时按「—」显示
        try
        {
            var queryTask = TryQueryPlayersAsync(root, charDb);
            var done = await Task.WhenAny(queryTask, Task.Delay(TimeSpan.FromSeconds(12))).ConfigureAwait(false);
            if (ReferenceEquals(done, queryTask))
            {
                var (count, err) = await queryTask.ConfigureAwait(false);
                if (count >= 0) snap.Players = count;
                else snap.Error = err ?? "";
            }
            else
            {
                snap.Error = "在线人数查询超时";
            }
        }
        catch (Exception ex)
        {
            snap.Error = ex.Message;
        }

        if (!string.IsNullOrEmpty(snap.Error) && DateTime.UtcNow - _lastLiveErrLogAt > TimeSpan.FromSeconds(60))
        {
            _lastLiveErrLogAt = DateTime.UtcNow;
            _log.Info("在线人数查询失败（下轮自动重试）：" + snap.Error);
        }
        return snap;
    }

    private async Task<(int count, string error)> TryQueryPlayersAsync(string root, string charDb)
    {
        try
        {
            var db = new MySqlClient(root, _repack.MysqlPort > 0 ? _repack.MysqlPort : 3396);
            var value = await db.QueryScalarAsync($"SELECT COUNT(*) FROM `{charDb}`.characters WHERE online = 1", 10000).ConfigureAwait(false);
            return int.TryParse(value?.Trim(), out var count) ? (count, "") : (-1, "返回非数字：" + value);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    private static string PickDir(string parent, params string[] names)
    {
        foreach (var name in names)
        {
            var p = Path.Combine(parent, name);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    private static string PickFile(string dir, string name)
    {
        if (string.IsNullOrEmpty(dir)) return null;
        var p = Path.Combine(dir, name);
        return File.Exists(p) ? p : null;
    }

    private static string ReadCharacterDb(string worldserverConf)
    {
        try
        {
            if (!File.Exists(worldserverConf)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(worldserverConf),
                @"^[ \t]*CharacterDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (m.Success)
            {
                var parts = m.Groups[1].Value.Split(';');
                if (parts.Length >= 5)
                {
                    var db = parts[4].Trim();
                    if (System.Text.RegularExpressions.Regex.IsMatch(db, @"^[A-Za-z0-9_]{1,64}$")) return db;
                }
            }
        }
        catch { }
        return null;
    }

    // 只收集 (pid, 内存, CPU) 后立即 Dispose Process 句柄，调用方不再持有 Process 实例
    private static List<WorldProcInfo> FindWorldProcesses(string root)
    {
        var result = new List<WorldProcInfo>();
        Process[] all;
        try { all = Process.GetProcessesByName("worldserver"); }
        catch { return result; }
        //By leewheel 20261226 路径统一反斜杠归一化并补尾分隔符边界：配置/JSON 存正斜杠 G:/... 时 StartsWith 也能正确匹配，
        // 且避免 Server2 目录被前缀误判成 Server
        var normRoot = string.IsNullOrEmpty(root) ? "" : root.Replace('/', '\\').TrimEnd('\\') + "\\";
        foreach (var process in all)
        {
            using (process)
            {
                try
                {
                    var path = (process.MainModule?.FileName ?? "").Replace('/', '\\');
                    if (normRoot.Length > 0 && !path.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new WorldProcInfo { Pid = process.Id, Memory = process.WorkingSet64, Cpu = process.TotalProcessorTime });
                }
                catch { }
            }
        }
        return result;
    }

    private static (int count, int combat)? ReadBotStatus(string file)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var node = doc.RootElement;
            if (!node.TryGetProperty("bots", out var bots) || bots.ValueKind != JsonValueKind.Array) return null;
            var at = node.TryGetProperty("at", out var atNode) && atNode.TryGetInt64(out var raw) ? raw : 0;
            var fresh = at <= 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - at < 60;
            if (!fresh) return (0, 0);
            var combat = 0;
            foreach (var bot in bots.EnumerateArray())
                if (bot.TryGetProperty("combat", out var c) && c.ValueKind == JsonValueKind.True) combat++;
            return (bots.GetArrayLength(), combat);
        }
        catch { return null; }
    }

    // 心跳：当前所选世界服的 Server.log 或 bot-status.json 最近 2 分钟内有写入即算在推进；文件都不存在时按进程存活兜底
    private static bool Heartbeat(string logsDir, string botFile, string root, bool running)
    {
        if (!running) return false;
        var foundAny = false;
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(logsDir)) candidates.Add(Path.Combine(logsDir, "Server.log"));
        candidates.Add(Path.Combine(root, "Server.log"));
        candidates.Add(Path.Combine(root, "logs", "Server.log"));
        if (!string.IsNullOrEmpty(botFile)) candidates.Add(botFile);
        foreach (var file in candidates)
        {
            try
            {
                if (!File.Exists(file)) continue;
                foundAny = true;
                if ((DateTime.UtcNow - new FileInfo(file).LastWriteTimeUtc).TotalMinutes < 2) return true;
            }
            catch { }
        }
        return !foundAny && running;
    }
}