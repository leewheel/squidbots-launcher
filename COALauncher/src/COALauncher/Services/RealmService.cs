using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class RealmMode
{
    public string Key { get; init; } = "";
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Prefix { get; init; } = "";
    public int Step { get; init; }
    public int DefaultBots { get; init; } = 150;
    public string Description { get; init; } = "";
    public Dictionary<string, Dictionary<string, string>> Keys { get; init; } = new();
}

public sealed class RealmInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Id { get; set; }
    public int WorldPort { get; set; }
    public int RaPort { get; set; }
    public bool Autostart { get; set; }
    public bool Disabled { get; set; }
    public string Created { get; set; } = "";
    public string State { get; set; } = "stopped";
    public int Pid { get; set; }
    public long MemoryBytes { get; set; }
    public int Bots { get; set; }
    public bool Created2 => Id > 0;
    public string Dir { get; set; } = "";
    public string ModeName { get; set; } = "";
}

public sealed class BackupEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long Size { get; set; }
    public string Databases { get; set; } = "";
    public string Label { get; set; } = "";
}

//By leewheel 20261214 国度（多世界服）：配置隔离、数据库隔离、端口隔离，规则与原版 realms.cjs 对齐
public sealed class RealmService
{
    private static readonly Regex KeyRule = new("^[a-z]{3,12}$");
    private static readonly Regex WorldReady = new(@"(?:worldserver-daemon\)\s*ready|WORLD:\s*World Initialized In\s+\d+\s*Minutes?)", RegexOptions.IgnoreCase);

    public static readonly RealmMode[] Modes =
    {
        new()
        {
            Key = "wildcard", Id = 2, Name = "Darkmoon (Wildcard)", Prefix = "rndwc", Step = 1, DefaultBots = 150,
            Description = "Wildcard 玩法：英雄职业 + 抽卡式技能池，副本清扫关闭。",
            Keys = new()
            {
                ["mod-coa-challenges.conf"] = new() { ["CoAChallenges.GameModes.Realm"] = "WildCard" },
                ["mod_dungeon_clear.conf"] = new() { ["DungeonClear.Enable"] = "0" },
                ["coa.conf"] = new()
                {
                    ["CoA.GameModeMask"] = "64", ["CoA.ClassModel"] = "\"hero\"", ["CoA.RealmType"] = "\"live seasonal\"",
                    ["CoA.MapClass10ToWarrior"] = "0", ["CoA.ClientBooleanConfigs"] = "\"CONFIG_LEGACY_CHARACTER_ADVANCEMENT_ENABLED=0\"",
                },
                ["worldserver.conf"] = new() { ["PlayerStart.CustomSpells"] = "1", ["AlwaysMaxSkillForLevel"] = "1", ["CharacterCreating.Disabled.ClassMask"] = "4294966783" },
            },
        },
        new()
        {
            Key = "reborn", Id = 3, Name = "WCR", Prefix = "rndwr", Step = 2, DefaultBots = 150,
            Description = "Warcraft Reborn：原始十职业，关闭英雄职业与 Manastorm。",
            Keys = new()
            {
                ["mod_dungeon_clear.conf"] = new() { ["DungeonClear.Enable"] = "0" },
                ["coa.conf"] = new() { ["CoA.ClassModel"] = "\"wcr\"" },
                ["playerbots.conf"] = new() { ["AiPlayerbot.CoaClassesOnly"] = "0" },
                ["worldserver.conf"] = new() { ["CharacterCreating.Disabled.ClassMask"] = "4294965760" },
            },
        },
        new()
        {
            Key = "dawnrise", Id = 4, Name = "Dawnrise (Free Pick)", Prefix = "rndfp", Step = 3, DefaultBots = 150,
            Description = "赛季自由点选：英雄职业但不开 Wildcard，全部技能天赋自选。",
            Keys = new()
            {
                ["mod-coa-challenges.conf"] = new() { ["CoAChallenges.GameModes.Realm"] = "" },
                ["mod_dungeon_clear.conf"] = new() { ["DungeonClear.Enable"] = "0" },
                ["coa.conf"] = new()
                {
                    ["CoA.GameModeMask"] = "0", ["CoA.ClassModel"] = "\"hero\"", ["CoA.RealmType"] = "\"live seasonal\"",
                    ["CoA.MapClass10ToWarrior"] = "0", ["CoA.ClientBooleanConfigs"] = "\"CONFIG_LEGACY_CHARACTER_ADVANCEMENT_ENABLED=0\"",
                },
                ["worldserver.conf"] = new() { ["PlayerStart.CustomSpells"] = "1", ["AlwaysMaxSkillForLevel"] = "1", ["CharacterCreating.Disabled.ClassMask"] = "4294966783" },
            },
        },
        new()
        {
            //By leewheel 20261230 按老大指定的机器人配置模板恢复鲜活初始人数。
            Key = "living", Id = 5, Name = "Malfurion", Prefix = "rndlv", Step = 4, DefaultBots = 500,
            Description = "鲜活世界服：空角色库开局，自营经济与拍卖行曲线，默认 500 机器人。",
            //End By leewheel
            Keys = new()
            {
                ["playerbots.conf"] = new() { ["AiPlayerbot.CoaFreshStart.Enable"] = "1", ["AiPlayerbot.CoaEconomy.LaunchCurve.Enable"] = "1" },
            },
        },
    };

    private static readonly string[] SeedTables =
    {
        "updates", "updates_include", "worldstates", "active_arena_season", "playerbots_names", "playerbots_guild_names",
        "playerbots_arena_team_names", "coa_build_creator", "coa_build_creator_enchant", "coa_build_creator_item_type",
        "coa_build_creator_spell", "instance_reset", "pool_quest_save",
    };

    private readonly AppPaths _paths;
    private readonly LauncherConfig _config;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;

    public RealmService(AppPaths paths, LauncherConfig config, RepackSettings repack, AppLog log)
    {
        _paths = paths;
        _config = config;
        _repack = repack;
        _log = log;
    }

    public string Root => _paths.ServerDir;
    public string RealmsDir => Path.Combine(Root, "Royaumes");
    public MySqlClient Db => new(Root, _repack.MysqlPort);
    //By leewheel 20261214 转服恢复时要用端口拼连接参数，单独暴露出来
    public int DbPort => _repack.MysqlPort > 0 ? _repack.MysqlPort : 3396;
    //End By leewheel
    public static RealmMode ModeOf(string key) => Modes.FirstOrDefault(m => m.Key == key);

    public string WorldExe => new[] { Path.Combine(Root, "worldserver.exe"), Path.Combine(Root, "Core", "worldserver.exe") }.FirstOrDefault(File.Exists) ?? Path.Combine(Root, "worldserver.exe");

    public static int MemoryNeededMb(int bots) => (int)Math.Round(4500.0 + 7.0 * Math.Max(0, bots));

    // ---------------------------------------------------------------- 读取
    public RealmInfo ReadRealm(string key)
    {
        if (!KeyRule.IsMatch(key ?? "")) return null;
        var dir = Path.Combine(RealmsDir, key);
        var node = JsonUtil.ReadNode(Path.Combine(dir, "realm.json"));
        if (node == null) return null;
        var mode = ModeOf(key);
        var realm = new RealmInfo
        {
            Key = key,
            Dir = dir,
            Id = Int(node["id"], mode?.Id ?? 0),
            Name = Str(node["name"], mode?.Name ?? key),
            WorldPort = Int(node["worldPort"], 0),
            RaPort = Int(node["raPort"], 0),
            Autostart = Bool(node["autostart"], true),
            Disabled = Bool(node["disabled"], false),
            Created = Str(node["created"], ""),
            ModeName = mode?.Name ?? key,
        };
        if (realm.WorldPort <= 0) realm.WorldPort = (_repack.WorldPort > 0 ? _repack.WorldPort : 8085) + (mode?.Step ?? 1) * 100;
        if (realm.RaPort <= 0) realm.RaPort = (_repack.RaPort > 0 ? _repack.RaPort : 3443) + (mode?.Step ?? 1) * 100;
        realm.Bots = ReadBots(key);
        return realm;
    }

    public int ReadBots(string key)
    {
        try
        {
            var own = JsonUtil.ReadNode(Path.Combine(RealmsDir, key, "settings.json"));
            var value = own?["playerbots.conf"]?["AiPlayerbot.MaxRandomBots"];
            if (value != null && int.TryParse(value.ToString().Trim('"'), out var n)) return n;
            var realm = JsonUtil.ReadNode(Path.Combine(RealmsDir, key, "realm.json"));
            if (realm?["bots"] != null && int.TryParse(realm["bots"].ToString(), out var b)) return b;
            var conf = Path.Combine(RealmsDir, key, "configs", "modules", "playerbots.conf");
            if (File.Exists(conf))
            {
                var text = File.ReadAllText(conf);
                var match = Regex.Match(text, @"^[ \t]*AiPlayerbot\.MaxRandomBots[ \t]*=[ \t]*""?(\d+)", RegexOptions.Multiline);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var c)) return c;
            }
        }
        catch { }
        return 0;
    }

    //By leewheel 20261226 对齐原版 realms.cjs coaAutostart / setCoaAutostart / skipCoaAtStart / startMarked：
    // 主服（CoA）也有自己的「跟随启动」开关，存 Royaumes\coa.json {"autostart":bool}，默认 true；
    // 关掉之后只要还有国度勾了跟随启动，一键开服就不起主服 worldserver（否则会同时拉起两个 worldserver，老大 20261226 实弹）。
    public bool CoaAutostart()
    {
        var node = JsonUtil.ReadNode(Path.Combine(RealmsDir, "coa.json"));
        return node == null || Bool(node["autostart"], true);
    }

    public void SetCoaAutostart(bool on)
    {
        Directory.CreateDirectory(RealmsDir);
        JsonUtil.WriteNode(Path.Combine(RealmsDir, "coa.json"), new JsonObject { ["autostart"] = on });
    }

    /// <summary>原版 skipCoaAtStart：主服关了跟随启动，且至少有一个国度勾了跟随启动且没被关闭 → 一键开服跳过主服世界服。</summary>
    public async Task<bool> SkipCoaAtStartAsync()
    {
        if (CoaAutostart()) return false;
        var list = await ListAsync().ConfigureAwait(false);
        return list.Any(r => r.Autostart && !r.Disabled);
    }

    /// <summary>原版 startMarked：逐个启动勾了跟随启动且未关闭、当前停止的国度；内存明显不够时跳过并记失败原因。</summary>
    public async Task<List<(string Key, string Error)>> StartMarkedAsync(IProgress<string> progress = null)
    {
        var failed = new List<(string Key, string Error)>();
        List<RealmInfo> list;
        try { list = await ListAsync().ConfigureAwait(false); }
        catch (Exception ex) { failed.Add(("", ex.Message)); return failed; }
        foreach (var realm in list.Where(r => r.Autostart && !r.Disabled && string.Equals(r.State, "stopped", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var needMb = MemoryNeededMb(realm.Bots);
            var freeMb = FreeMemoryMb();
            if (freeMb > 0 && freeMb < needMb)
            {
                _log.Warn($"国度「{realm.Name}」需要约 {needMb} MB 内存，当前只剩 {freeMb} MB，跳过启动（防整机爆内存换页）。");
                failed.Add((realm.Key, $"内存不足：需要约 {needMb} MB，当前空闲 {freeMb} MB"));
                continue;
            }
            try
            {
                progress?.Report($"正在启动跟随国度 {realm.Name}（世界端口 {realm.WorldPort}）…");
                await StartAsync(realm.Key, progress).ConfigureAwait(false);
                _log.Info($"跟随国度「{realm.Name}」已启动（世界端口 {realm.WorldPort}）。");
            }
            catch (Exception ex)
            {
                _log.Warn($"跟随国度「{realm.Name}」启动失败：{ex.Message}");
                failed.Add((realm.Key, ex.Message));
            }
        }
        return failed;
    }

    // 当前系统空闲物理内存（MB）；读不到返回 -1（不做内存跳过）
    private static int FreeMemoryMb()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref mem)) return -1;
            return (int)Math.Min(int.MaxValue, mem.ullAvailPhys / 1048576UL);
        }
        catch { return -1; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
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

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    //End By leewheel

    public async Task<List<RealmInfo>> ListAsync()
    {
        var list = new List<RealmInfo>();
        if (!Directory.Exists(RealmsDir)) return list;
        //By leewheel 20261226 全链路 ConfigureAwait(false)：服务层方法绝不捕获 UI SynchronizationContext，杜绝被同步等待时投递回 UI 队列死锁
        var rows = await ProcessTable.RowsAsync().ConfigureAwait(false);
        var map = await PortUtil.ListeningMapAsync().ConfigureAwait(false);
        //By leewheel 20261226 各国度端口探测并行执行（旧版 foreach 串行 await，多国未启动时每次 ListAsync 累加超时延迟）
        var tasks = new List<Task<RealmInfo>>();
        foreach (var dir in Directory.EnumerateDirectories(RealmsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var key = Path.GetFileName(dir);
            var realm = ReadRealm(key);
            if (realm == null) continue;
            tasks.Add(ProbeOneAsync(realm, rows, map));
        }
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        list.AddRange(results);
        return list;
    }

    private async Task<RealmInfo> ProbeOneAsync(RealmInfo realm, List<ProcRow> rows, Dictionary<int, int> map)
    {
        // 每个 realm 实例只由一个任务写入自己的 State，无共享可变状态竞争
        realm.State = await StateOfAsync(realm, rows, map).ConfigureAwait(false);
        return realm;
    }

    private async Task<string> StateOfAsync(RealmInfo realm, List<ProcRow> rows, Dictionary<int, int> map)
    {
        if (!await PortUtil.IsOpenAsync(realm.WorldPort, 350).ConfigureAwait(false)) return "stopped";
        if (!map.TryGetValue(realm.WorldPort, out var pid) || pid <= 0) return "starting";
        var file = ProcessTable.PathOf(pid);
        if (string.IsNullOrEmpty(file))
        {
            // 读不到路径时看 .state.json 里的 pid
            var state = JsonUtil.ReadNode(Path.Combine(realm.Dir, ".state.json"));
            if (state?["pid"] != null && Int(state["pid"], 0) == pid) { realm.Pid = pid; realm.MemoryBytes = ProcessTable.WorkingSetOf(pid); return "running"; }
            return "foreign";
        }
        if (!file.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "foreign";
        realm.Pid = pid;
        var row = rows.FirstOrDefault(r => r.Pid == pid);
        realm.MemoryBytes = row?.MemoryBytes ?? ProcessTable.WorkingSetOf(pid);
        return "running";
    }

    // ---------------------------------------------------------------- 建国度
    public async Task<RealmInfo> CreateAsync(string key, string name, int bots, IProgress<string> progress = null)
    {
        var mode = ModeOf(key) ?? throw new InvalidOperationException("未知国度类型：" + key);
        if (!File.Exists(WorldExe)) throw new InvalidOperationException("这个服务端里没有 worldserver.exe，先装好 CoA Bots 再建国度。");
        var realmName = key == "living" && Regex.IsMatch(name ?? "", @"^[\p{L}\p{N} '\-]{2,32}$") ? name.Trim() : mode.Name;
        var dir = Path.Combine(RealmsDir, key);
        Directory.CreateDirectory(Path.Combine(dir, "Logs"));

        var ports = await PortsForAsync(key);
        if (await PortUtil.IsOpenAsync(ports.world)) throw new InvalidOperationException($"端口 {ports.world} 已被占用，先停掉占用的程序。");
        if (await PortUtil.IsOpenAsync(ports.ra)) throw new InvalidOperationException($"端口 {ports.ra} 已被占用，先停掉占用的程序。");

        var db = Db;
        var chars = $"acore_characters_{key}";
        var botsDb = $"acore_playerbots_{key}";

        var rows = await db.QueryRowsAsync("SELECT id, name FROM acore_auth.realmlist").ConfigureAwait(false);
        var id = mode.Id;
        var same = rows.FirstOrDefault(r => r.Count > 1 && r[1] == realmName);
        if (same != null) id = int.Parse(same[0]);
        else if (rows.Any(r => int.TryParse(r[0], out var rid) && rid == id)) id = rows.Max(r => int.TryParse(r[0], out var v) ? v : 0) + 1;

        progress?.Report($"准备角色库 {chars}…");
        if (await db.DatabaseExistsAsync(chars) && await db.TableCountAsync(chars) == 0)
        {
            progress?.Report($"清理没建完的 {chars}，重新来一次…");
            await db.ExecAsync($"DROP DATABASE `{chars}`");
        }
        if (!await db.DatabaseExistsAsync(chars))
        {
            await db.ExecAsync($"CREATE DATABASE `{chars}` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            progress?.Report($"复制角色库结构 → {chars}…");
            await CopyTablesAsync(db, "acore_characters", chars, SeedTables);
            if (await db.TableCountAsync(chars) == 0)
                throw new InvalidOperationException($"国度角色库 {chars} 没建出任何表（请检查 MySQL 是否正常、是否有别的程序锁着 acore_characters）。");
            progress?.Report($"{chars}：{await db.TableCountAsync(chars)} 张表");
        }

        progress?.Report($"准备机器人库 {botsDb}…");
        if (await db.DatabaseExistsAsync(botsDb) && await db.TableCountAsync(botsDb) == 0)
            await db.ExecAsync($"DROP DATABASE `{botsDb}`");
        if (!await db.DatabaseExistsAsync(botsDb))
        {
            await db.ExecAsync($"CREATE DATABASE `{botsDb}` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            await CopyTablesAsync(db, "acore_playerbots", botsDb, Array.Empty<string>());
            foreach (var table in new[] { "playerbots_random_bots", "playerbots_coa_brain_usage", "playerbots_account_type" })
            {
                try { await db.ExecAsync($"TRUNCATE `{botsDb}`.`{table}`"); } catch { }
            }
        }

        // 给世界服使用的数据库账号授权（账号取自 worldserver.conf 的 CharacterDatabaseInfo）
        try
        {
            var ws = Path.Combine(Root, "configs", "worldserver.conf");
            var user = "acore";
            if (File.Exists(ws))
            {
                var match = Regex.Match(File.ReadAllText(ws), @"^[ \t]*CharacterDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
                if (match.Success)
                {
                    var fields = match.Groups[1].Value.Split(';');
                    if (fields.Length > 2) user = fields[2].Trim();
                }
            }
            var hosts = await db.QueryRowsAsync($"SELECT host FROM mysql.user WHERE user = '{user}'");
            foreach (var host in hosts.Where(h => h.Count > 0))
            {
                var clean = host[0].Replace("'", "");
                foreach (var target in new[] { chars, botsDb })
                    await db.ExecAsync($"GRANT ALL PRIVILEGES ON `{target}`.* TO '{user}'@'{clean}'");
            }
        }
        catch (Exception ex) { _log.Warn("国度数据库授权失败（世界服可能连不上库）：" + ex.Message); }

        await ListRealmAsync(id, realmName, ports.world);

        var saved = new JsonObject
        {
            ["key"] = key,
            ["id"] = id,
            ["name"] = realmName,
            ["worldPort"] = ports.world,
            ["raPort"] = ports.ra,
            ["autostart"] = true,
            ["created"] = DateTime.UtcNow.ToString("o"),
        };
        JsonUtil.WriteNode(Path.Combine(dir, "realm.json"), saved);

        var own = JsonUtil.ReadNode(Path.Combine(dir, "settings.json")) as JsonObject ?? new JsonObject();
        var count = Math.Max(0, Math.Min(2000, bots > 0 ? bots : mode.DefaultBots));
        var botsNode = own["playerbots.conf"] as JsonObject ?? new JsonObject();
        botsNode["AiPlayerbot.MinRandomBots"] = count.ToString();
        botsNode["AiPlayerbot.MaxRandomBots"] = count.ToString();
        own["playerbots.conf"] = botsNode;
        if (key == "living")
        {
            foreach (var (file, keys) in LivingOwn())
            {
                var target = own[file] as JsonObject ?? new JsonObject();
                foreach (var (k, v) in keys) if (target[k] == null) target[k] = v;
                own[file] = target;
            }
        }
        JsonUtil.WriteNode(Path.Combine(dir, "settings.json"), own);

        await WriteConfigsAsync(key);
        _log.Info($"国度 {realmName}（{key}）创建完成：世界端口 {ports.world}，RA {ports.ra}，{count} 机器人。");
        return ReadRealm(key);
    }

    private static Dictionary<string, Dictionary<string, string>> LivingOwn() => new()
    {
        ["playerbots.conf"] = new()
        {
            ["AiPlayerbot.CoaEconomy.AHBot.Enable"] = "1",
            ["AiPlayerbot.CoaEconomy.Enable"] = "1",
            ["AiPlayerbot.CoaFreshStart.Enable"] = "1",
        },
        ["mod_dungeon_clear.conf"] = new()
        {
            ["DungeonClear.SelfFound.Enable"] = "1",
        },
    };

    private async Task CopyTablesAsync(MySqlClient db, string source, string target, string[] seedTables)
    {
        var tables = await db.QueryRowsAsync(
            $"SELECT table_name FROM information_schema.tables WHERE table_schema = '{source}' AND table_type = 'BASE TABLE'");
        var names = tables.Where(r => r.Count > 0).Select(r => r[0]).ToList();
        if (names.Count == 0) throw new InvalidOperationException($"源库 {source} 里没有任何表，整合包的数据库不完整。");
        var script = new StringBuilder();
        foreach (var name in names) script.AppendLine($"CREATE TABLE `{target}`.`{name}` LIKE `{source}`.`{name}`;");
        await db.ExecAsync(script.ToString(), 900000);
        if (seedTables.Length == 0)
        {
            var copy = new StringBuilder();
            foreach (var name in names) copy.AppendLine($"INSERT INTO `{target}`.`{name}` SELECT * FROM `{source}`.`{name}`;");
            await db.ExecAsync(copy.ToString(), 1800000);
        }
        else
        {
            var insert = new StringBuilder();
            foreach (var name in seedTables.Where(names.Contains))
                insert.AppendLine($"INSERT INTO `{target}`.`{name}` SELECT * FROM `{source}`.`{name}`;");
            if (insert.Length > 0) await db.ExecAsync(insert.ToString(), 600000);
        }
    }

    private async Task ListRealmAsync(int id, string name, int worldPort)
    {
        var safeName = (name ?? "").Replace("'", "");
        await Db.ExecAsync($@"REPLACE INTO acore_auth.realmlist (id,name,address,localAddress,localSubnetMask,port,icon,flag,timezone,allowedSecurityLevel,population,gamebuild)
SELECT {id},'{safeName}',address,localAddress,localSubnetMask,{worldPort},icon,flag,timezone,allowedSecurityLevel,0,gamebuild FROM acore_auth.realmlist WHERE id=1");
    }

    public async Task<(int world, int ra)> PortsForAsync(string key)
    {
        var node = JsonUtil.ReadNode(Path.Combine(RealmsDir, key, "realm.json"));
        var mode = ModeOf(key);
        var world = Int(node?["worldPort"], 0);
        var ra = Int(node?["raPort"], 0);
        var step = (mode?.Step ?? 1) * 100;
        if (world <= 0) world = (_repack.WorldPort > 0 ? _repack.WorldPort : 8085) + step;
        if (ra <= 0) ra = (_repack.RaPort > 0 ? _repack.RaPort : 3443) + step;
        await Task.CompletedTask;
        return (world, ra);
    }

    // ---------------------------------------------------------------- 配置落盘
    public async Task WriteConfigsAsync(string key)
    {
        var mode = ModeOf(key);
        var realm = ReadRealm(key);
        var dir = Path.Combine(RealmsDir, key);
        var target = Path.Combine(dir, "configs");
        var source = Path.Combine(Root, "configs");
        //By leewheel 20261224 原版 writeConfigs：整目录复制带 6 次重试（每次隔 1.5 秒），防止杀软/世界服短暂占用导致失败
        Exception copyError = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, true);
                CopyDirectory(source, target);
                copyError = null;
                break;
            }
            catch (Exception ex)
            {
                copyError = ex;
                await Task.Delay(1500);
            }
        }
        if (copyError != null)
            throw new InvalidOperationException($"复制主服配置到 {key} 失败：{copyError.Message}（主服可能正在启动，稍后再试）");

        var edits = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string file, Dictionary<string, string> keys)
        {
            if (!edits.TryGetValue(file, out var existing)) edits[file] = existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in keys) existing[k] = v;
        }

        var own = JsonUtil.ReadNode(Path.Combine(dir, "settings.json")) as JsonObject;
        if (own != null)
            foreach (var (file, value) in own)
                if (value is JsonObject obj)
                    // 修复 JsonValue.ToString() 对字符串多套一层 JSON 引号的问题：字符串统一取裸文本（quoted 本身存的带引号字符串）
                    Add(file, obj.ToDictionary(kv => kv.Key, kv => kv.Value is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : kv.Value?.ToString() ?? ""));

        var ws = Path.Combine(target, "worldserver.conf");
        var wsText = File.Exists(ws) ? await File.ReadAllTextAsync(ws) : "";
        var baseImposed = BuildBaseLayer3(key);
        var layer3 = ServerConfigService.BuildWriteLayer3(baseImposed, key, wsText, Root, dir, DbInfoPrefix(ws));
        foreach (var (file, keys) in layer3) Add(file, keys);

        foreach (var (file, keys) in edits)
        {
            if (!Regex.IsMatch(file, @"^[A-Za-z0-9_.\-]{1,60}\.conf$")) continue;
            var path = Regex.IsMatch(file, @"^(worldserver|authserver)\.conf$", RegexOptions.IgnoreCase)
                ? Path.Combine(target, file)
                : Path.Combine(target, "modules", file);
            var text = File.Exists(path) ? await File.ReadAllTextAsync(path)
                : File.Exists(path + ".dist") ? await File.ReadAllTextAsync(path + ".dist") : "";
            foreach (var (k, v) in keys)
            {
                if (!Regex.IsMatch(k, @"^[A-Za-z][A-Za-z0-9_.\-]{0,99}$")) continue;
                text = ServerConfigService.WriteValue(text, k, v, "");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
        }
        //End By leewheel
        //By leewheel 20261228 兜底路径守卫：LogsDir/DataDir/CoaBots.TalentBuildsPath 一律相对路径，绝不写死绝对目录
        ConfigPathGuard.NormalizeRealm(Root, key);
    }

    //By leewheel 20261224 唯一一份 layer3 强制字典（界面锁定显示与 WriteConfigsAsync 写盘共用，杜绝两边漂移）
    public Dictionary<string, Dictionary<string, string>> BuildBaseLayer3(string key)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var mode = ModeOf(key);
        if (mode != null)
            foreach (var pair in mode.Keys)
                result[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase);

        var realmFile = JsonUtil.ReadNode(Path.Combine(RealmsDir, key, "realm.json"));
        var ports = PortsForAsync(key).GetAwaiter().GetResult();
        var id = realmFile?["id"]?.ToString() ?? (mode?.Id.ToString() ?? "");

        void Put(string file, string k, string v)
        {
            if (!result.TryGetValue(file, out var bag)) result[file] = bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bag[k] = v;
        }

        Put("worldserver.conf", "RealmID", id);
        Put("worldserver.conf", "WorldServerPort", ports.world.ToString());
        Put("worldserver.conf", "Ra.Enable", "1");
        Put("worldserver.conf", "Ra.Port", ports.ra.ToString());
        Put("worldserver.conf", "Ra.IP", "127.0.0.1");
        Put("worldserver.conf", "SOAP.Enabled", "0");
        Put("coa.conf", "CoA.RotationAssist.Enable", "0");
        Put("coa.conf", "CoA.RandomBotAccountPrefix", $"\"{mode?.Prefix ?? "rnd"}\"");
        if (key == "reborn") { Put("coa.conf", "Ascension.Manastorm.Enable", "0"); Put("manastorm-endless.conf", "Manastorm.Enable", "0"); }
        Put("coa_custom_races.conf", "CoACustomRaces.Enable", "0");
        Put("coa_custom_races.conf", "CoACustomRaces.BotsEnable", "0");
        if (key == "living") Put("mod_ahbot.conf", "AuctionHouseBot.Enable", "0");
        Put("playerbots.conf", "AiPlayerbot.RandomBotAccountPrefix", $"\"{mode?.Prefix ?? "rnd"}\"");
        Put("playerbots.conf", "AiPlayerbot.CoaStatusFile", "\"Logs/bot-status.json\"");
        Put("playerbots.conf", "AiPlayerbot.CommandServerPort", "0");
        return result;
    }
    //End By leewheel

    private string DbInfoPrefix(string worldserverConf)
    {
        try
        {
            var text = File.ReadAllText(worldserverConf);
            var match = Regex.Match(text, @"^[ \t]*CharacterDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
            if (match.Success)
            {
                var fields = match.Groups[1].Value.Split(';');
                if (fields.Length >= 4) return string.Join(";", fields.Take(4));
            }
        }
        catch { }
        var port = _repack.MysqlPort > 0 ? _repack.MysqlPort : 3396;
        return $"127.0.0.1;{port};acore;acore";
    }

    private static string SetKey(string text, string key, string value)
    {
        var pattern = new Regex($@"^[ \t]*{Regex.Escape(key)}[ \t]*=.*$", RegexOptions.Multiline);
        if (pattern.IsMatch(text)) return pattern.Replace(text, $"{key} = {value}");
        var eol = text.Contains("\r\n") ? "\r\n" : "\n";
        return text.TrimEnd() + eol + $"{key} = {value}" + eol;
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, target));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, target), true);
    }

    // ---------------------------------------------------------------- 启停
    public async Task<RealmInfo> StartAsync(string key, IProgress<string> progress = null)
    {
        var realm = ReadRealm(key) ?? throw new InvalidOperationException("国度还没创建。");
        if (realm.Disabled) throw new InvalidOperationException("这个国度已被关闭，先打开再启动。");
        if (await PortUtil.IsOpenAsync(realm.WorldPort))
        {
            var pid = await PortUtil.OwnerPidAsync(realm.WorldPort, true);
            var file = pid > 0 ? ProcessTable.PathOf(pid, true) : "";
            if (!string.IsNullOrEmpty(file) && file.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) return realm;
            throw new InvalidOperationException($"端口 {realm.WorldPort} 已被别的程序占用（{file}），先关掉它。");
        }
        if (await PortUtil.IsOpenAsync(realm.RaPort))
            throw new InvalidOperationException($"RA 端口 {realm.RaPort} 已被占用。");

        progress?.Report($"同步国度 {realm.Name} 的配置…");
        await WriteConfigsAsync(key);
        //By leewheel 20261225 国度世界服启动前建表兜底（配置写完之后、启动进程之前）：国度角色库缺 realid_friend/realid_invite/coa_ptr_character_copy 等表会直接退出
        try { await EnsureRealmSchemaAsync(key, realm.Name).ConfigureAwait(false); }
        catch (Exception ex) { _log.Warn($"国度 {realm.Name} 建表兜底异常（继续启动）：{ex.Message}"); }
        //End By leewheel
        //By leewheel 20261224 对齐原版：开服前先应用卡片配置并还原省电值；realmlist 先 REPLACE 回填再 UPDATE（停用删行后启用也能回来）
        try { await new EcoService(_paths, _repack, new ServerControl(_paths, _config, _repack, _log), _log).WakeStoppedAsync(key); } catch (Exception ex) { _log.Warn("开服前还原省电值跳过：" + ex.Message); }
        try { await new RealmCardsService(_paths, _log).ApplyAsync(); } catch (Exception ex) { _log.Warn("应用国度卡片配置跳过：" + ex.Message); }
        try
        {
            var displayName = new RealmCardsService(_paths, _log).CardListName(key, realm.Name);
            await ListRealmAsync(realm.Id, displayName, realm.WorldPort);
            await Db.ExecAsync($"UPDATE acore_auth.realmlist r JOIN acore_auth.realmlist c ON c.id = 1 SET r.name = '{(displayName ?? "").Replace("'", "")}', r.port = {realm.WorldPort}, r.address = c.address, r.localAddress = c.localAddress WHERE r.id = {realm.Id}");
        }
        catch (Exception ex) { _log.Warn("更新国度 realmlist 失败：" + ex.Message); }
        //End By leewheel

        var dir = Path.Combine(RealmsDir, key);
        Directory.CreateDirectory(Path.Combine(dir, "Logs"));
        var consoleLog = Path.Combine(dir, "Logs", "world-console.log");
        try
        {
            if (File.Exists(consoleLog) && new FileInfo(consoleLog).Length > 0) File.Move(consoleLog, consoleLog + ".1", true);
        }
        catch { }
        //By leewheel 20261225 国度世界服控制台日志同样改为原始字节落盘（与主服一致，GBK 字节不再被 UTF-8 解码毁成乱码）
        var consoleLogStream = new FileStream(consoleLog, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        var consoleHeader = new UTF8Encoding(false).GetBytes($"\n==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 由启动器启动国度 ====\n");
        consoleLogStream.Write(consoleHeader, 0, consoleHeader.Length);
        consoleLogStream.Flush();

        var psi = new ProcessStartInfo(WorldExe)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(@"configs\worldserver.conf");
        var process = Process.Start(psi) ?? throw new InvalidOperationException("国度世界服没有启动起来。");

        //By leewheel 20261214 stdin 必须是管道并保持打开：读到 EOF 世界服会打印 Halting process 自己退出
        //By leewheel 20261225 读原始字节流原样写盘，stdout/stderr 串行写同一个文件
        var consoleGate = new object();
        async Task PumpConsoleAsync(Stream source)
        {
            var buf = new byte[8192];
            try
            {
                while (true)
                {
                    var n = await source.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (n <= 0) break;
                    lock (consoleGate)
                    {
                        consoleLogStream.Write(buf, 0, n);
                        consoleLogStream.Flush();
                    }
                }
            }
            catch { }
        }
        var pumpOut = Task.Run(() => PumpConsoleAsync(process.StandardOutput.BaseStream));
        var pumpErr = Task.Run(() => PumpConsoleAsync(process.StandardError.BaseStream));
        _ = Task.WhenAll(pumpOut, pumpErr).ContinueWith(_ => { try { consoleLogStream.Dispose(); } catch { } }, TaskScheduler.Default);
        //End By leewheel
        try { await process.StandardInput.WriteLineAsync(""); await process.StandardInput.FlushAsync(); } catch { }

        JsonUtil.WriteNode(Path.Combine(dir, ".state.json"), new JsonObject
        {
            ["pid"] = process.Id,
            ["exe"] = WorldExe,
            ["started"] = DateTime.UtcNow.ToString("o"),
        });

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(1200);
        DateTime portAt = DateTime.MinValue;
        while (DateTime.UtcNow < deadline)
        {
            if (await PortUtil.IsOpenAsync(realm.WorldPort))
            {
                var pid = await PortUtil.OwnerPidAsync(realm.WorldPort, true);
                var file = pid > 0 ? ProcessTable.PathOf(pid, true) : "";
                var mine = pid == process.Id || (!string.IsNullOrEmpty(file) && file.StartsWith(Root, StringComparison.OrdinalIgnoreCase));
                if (mine)
                {
                    if (portAt == DateTime.MinValue) portAt = DateTime.UtcNow;
                    if (ShowsReady(consoleLog) || DateTime.UtcNow - portAt >= TimeSpan.FromMinutes(5))
                    {
                        realm.State = "running";
                        realm.Pid = pid;
                        _log.Info($"国度 {realm.Name} 已启动（端口 {realm.WorldPort}）。");
                        return realm;
                    }
                }
            }
            if (process.HasExited) throw new InvalidOperationException($"{realm.Name} 启动过程中退出了。日志：{Path.Combine(dir, "Logs")}");
            await Task.Delay(2000);
        }
        throw new InvalidOperationException($"{realm.Name} 没有在限定时间内打开端口 {realm.WorldPort}。");
    }

    private static bool ShowsReady(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0) return false;
            //By leewheel 20261225 控制台日志是 GBK 原始字节，统一走 DecodeLog 解码后再匹配就绪行
            var take = (int)Math.Min(info.Length, 512 * 1024);
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(-take, SeekOrigin.End);
            var buffer = new byte[take];
            var read = 0;
            while (read < take)
            {
                var n = fs.Read(buffer, read, take - read);
                if (n <= 0) break;
                read += n;
            }
            var text = ServerControl.DecodeLog(read == take ? buffer : buffer.Take(read).ToArray());
            return WorldReady.IsMatch(text);
        }
        catch { return false; }
    }

    //By leewheel 20261225 国度分库建表兜底：按该国度 worldserver.conf 的数据库连接串（端口/账号）执行 StartupMaintenance.EnsureSchemaAsync，
    // 补齐国度角色库（acore_characters_<国度>）和世界库缺失表；MySQL 没开时跳过（交给主服开服流程）
    private async Task EnsureRealmSchemaAsync(string key, string realmName)
    {
        var conf = Path.Combine(RealmsDir, key, "configs", "worldserver.conf");
        if (!File.Exists(conf)) conf = Path.Combine(Root, "configs", "worldserver.conf");
        int port = DbPort;
        string user = "", pass = "";
        try
        {
            var m = Regex.Match(await File.ReadAllTextAsync(conf).ConfigureAwait(false),
                @"^[ \t]*CharacterDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
            if (m.Success)
            {
                var f = m.Groups[1].Value.Split(';');
                if (f.Length >= 4)
                {
                    if (int.TryParse(f[1].Trim(), out var p) && p > 0) port = p;
                    user = f[2].Trim();
                    pass = f[3].Trim();
                }
            }
        }
        catch { }
        if (string.IsNullOrWhiteSpace(user)) return;
        if (!await PortUtil.IsOpenAsync(port, 500).ConfigureAwait(false))
        {
            _log.Warn($"国度 {realmName} 建表兜底跳过：MySQL 端口 {port} 尚未启动。");
            return;
        }
        var mysqlExe = Path.Combine(Root, "mysql", "bin", "mysql.exe");
        if (!File.Exists(mysqlExe))
        {
            var alt = Path.Combine(Root, "mysql", "mysql.exe");
            if (File.Exists(alt)) mysqlExe = alt;
        }
        _log.Info($"国度 {realmName} 启动前：检查并补齐角色库/世界库缺失表（仅建表 IF NOT EXISTS，不动已有数据）…");
        await StartupMaintenance.EnsureSchemaAsync(Root, mysqlExe, port, user, pass,
            msg => _log.Info(msg), msg => _log.Warn(msg)).ConfigureAwait(false);
    }
    //End By leewheel

    //By leewheel 20261225 对齐原版 main.cjs stopAllServices()：停服/退出启动器时先停掉所有运行中的国度世界服，
    // 再停主世界服 → authserver → MySQL（原来首页「停止服务器」和关闭启动器都漏了国度，国度的世界服会被突然断掉的 MySQL 拖死在后台）
    public async Task StopAllRunningAsync()
    {
        try
        {
            var realms = await ListAsync().ConfigureAwait(false);
            foreach (var realm in realms)
            {
                if (realm.State is not ("running" or "starting")) continue;
                _log.Info($"停止服务器：先停止国度「{realm.Name}」的世界服…");
                await StopAsync(realm.Key).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { _log.Warn("停止国度世界服时异常：" + ex.Message); }
    }
    //End By leewheel

    public async Task StopAsync(string key)
    {
        var realm = ReadRealm(key);
        if (realm == null) return;
        var dir = Path.Combine(RealmsDir, key);
        if (!await PortUtil.IsOpenAsync(realm.WorldPort))
        {
            try { File.Delete(Path.Combine(dir, ".state.json")); } catch { }
            return;
        }
        var pid = await PortUtil.OwnerPidAsync(realm.WorldPort, true);
        var file = pid > 0 ? ProcessTable.PathOf(pid, true) : "";
        var ours = !string.IsNullOrEmpty(file) && file.StartsWith(Root, StringComparison.OrdinalIgnoreCase);
        //By leewheel 20261225 优雅停机成功才给世界服 5 分钟存档时间；RA 连不上/登录失败（没发出停机命令）就只等 15 秒再结束进程，
        // 不再像以前那样白等 5 分钟（老大实弹：停服干等 5 分钟）
        var graceful = false;
        if (ours)
        {
            try { await new ServerControl(_paths, _config, _repack, _log).RaCommandAsync(realm.RaPort, "server shutdown 1s 0", 30000); graceful = true; }
            catch (Exception ex) { _log.Warn($"国度 {realm.Name} 优雅停机失败：{ex.Message}（改为结束进程）"); }
        }
        var wait = graceful ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(15);
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            if (!await PortUtil.IsOpenAsync(realm.WorldPort)) break;
            await Task.Delay(1000);
        }
        //End By leewheel
        if (await PortUtil.IsOpenAsync(realm.WorldPort) && pid > 0) await ProcessTable.KillTreeAsync(pid, true);
        try { File.Delete(Path.Combine(dir, ".state.json")); } catch { }
        _log.Info($"国度 {realm.Name} 已停止。");
    }

    public async Task SetOptionsAsync(string key, bool? autostart = null, bool? disabled = null)
    {
        var file = Path.Combine(RealmsDir, key, "realm.json");
        var node = JsonUtil.ReadNode(file) as JsonObject ?? throw new InvalidOperationException("国度还没创建。");
        if (autostart.HasValue) node["autostart"] = autostart.Value;
        if (disabled.HasValue) node["disabled"] = disabled.Value;
        JsonUtil.WriteNode(file, node);
        await Task.CompletedTask;
    }

    //By leewheel 20261224 原版 realms.setDisabled：关闭=停服并从游戏服务器列表移除（不删任何角色/机器人/设置），启用=放回列表
    public async Task<string> SetDisabledAsync(string key, bool off)
    {
        var realm = ReadRealm(key) ?? throw new InvalidOperationException("国度还没创建。");
        if (off)
        {
            if (await PortUtil.IsOpenAsync(realm.WorldPort, 300) || realm.State is "running" or "starting")
            {
                await StopAsync(key);
                for (int i = 0; i < 20 && await PortUtil.IsOpenAsync(realm.WorldPort, 300); i++) await Task.Delay(400);
            }
            if (await PortUtil.IsOpenAsync(realm.WorldPort, 300))
                throw new InvalidOperationException($"「{realm.Name}」的世界服还在运行，请稍等或先点「停止」再关闭国度。");
            await SetOptionsAsync(key, autostart: false, disabled: true);
            if (realm.Id != 1 && _repack.MysqlPort != 3396 && await PortUtil.IsOpenAsync(_repack.MysqlPort, 400))
            {
                try { await Db.ExecAsync($"DELETE FROM acore_auth.realmlist WHERE id = {realm.Id}"); }
                catch (Exception ex) { _log.Warn("从服务器列表移除已关闭国度失败：" + ex.Message); }
            }
            _log.Info($"国度「{realm.Name}」已关闭（角色、机器人与设置全部保留）。");
            return "已关闭国度：已移出游戏服务器列表，角色、机器人和设置全部保留，随时可重新启用。";
        }

        await SetOptionsAsync(key, disabled: false);
        var displayName = new RealmCardsService(_paths, _log).CardListName(key, realm.Name);
        if (_repack.MysqlPort != 3396 && await PortUtil.IsOpenAsync(_repack.MysqlPort, 400))
        {
            try { await ListRealmAsync(realm.Id, displayName, realm.WorldPort); }
            catch (Exception ex) { _log.Warn("启用国度写回服务器列表失败（开服时会自动再写）：" + ex.Message); }
        }
        _log.Info($"国度「{realm.Name}」已重新启用。");
        return "已启用国度：已放回游戏服务器列表，点「启动」即可开服。";
    }

    // 防复活清理：整合包管理脚本重灌 realmlist 后，被明确关闭的国度不得再次出现在列表里（严格不写 3396）
    public async Task SyncDisabledRealmlistAsync()
    {
        if (_repack.MysqlPort <= 0 || _repack.MysqlPort == 3396) return;
        if (!await PortUtil.IsOpenAsync(_repack.MysqlPort, 300)) return;
        if (!Directory.Exists(RealmsDir)) return;
        foreach (var dir in Directory.EnumerateDirectories(RealmsDir))
        {
            var realm = ReadRealm(Path.GetFileName(dir));
            if (realm == null || !realm.Disabled || realm.Id == 1) continue;
            try { await Db.ExecAsync($"DELETE FROM acore_auth.realmlist WHERE id = {realm.Id}"); } catch { }
        }
    }
    //End By leewheel

    // ---------------------------------------------------------------- 备份
    public string BackupDir(string key) => Path.Combine(RealmsDir, key, "Backups");

    public List<BackupEntry> ListBackups(string key)
    {
        var dir = BackupDir(key);
        var list = new List<BackupEntry>();
        if (!Directory.Exists(dir)) return list;
        foreach (var file in Directory.EnumerateFiles(dir, "*.sql.gz"))
        {
            var info = new FileInfo(file);
            list.Add(new BackupEntry { Name = info.Name, Path = file, CreatedAt = info.LastWriteTime, Size = info.Length });
        }
        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public async Task<BackupEntry> BackupAsync(string key, IProgress<string> progress = null)
    {
        var realm = ReadRealm(key) ?? throw new InvalidOperationException("国度还没创建。");
        var running = await PortUtil.IsOpenAsync(_repack.MysqlPort > 0 ? _repack.MysqlPort : 3396);
        if (!running) throw new InvalidOperationException("先启动 MySQL：备份从正在运行的数据库导出。");
        var db = Db;
        var databases = new List<string>();
        foreach (var candidate in new[] { $"acore_characters_{key}", $"acore_playerbots_{key}" })
            if (await db.DatabaseExistsAsync(candidate)) databases.Add(candidate);
        if (databases.Count == 0) throw new InvalidOperationException("这个国度还没有数据库。");
        var dir = BackupDir(key);
        Directory.CreateDirectory(dir);
        var name = $"{DateTime.Now:yyyyMMdd-HHmmss}-{key}.sql.gz";
        var target = Path.Combine(dir, name);
        progress?.Report($"导出 {string.Join(", ", databases)} …");
        await DumpAsync(databases, target, progress);
        _log.Info($"国度 {realm.Name} 已备份：{name}");
        return new BackupEntry { Name = name, Path = target, CreatedAt = DateTime.Now, Size = new FileInfo(target).Length, Databases = string.Join(",", databases) };
    }

    private async Task DumpAsync(List<string> databases, string target, IProgress<string> progress)
    {
        var exe = Db.Bin("mysqldump.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("整合包里缺少 mysqldump.exe。");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in Db.Args()) psi.ArgumentList.Add(a);
        foreach (var flag in new[] { "--single-transaction", "--quick", "--no-tablespaces", "--skip-lock-tables", "--routines", "--events", "--set-gtid-purged=OFF", "--default-character-set=utf8mb4", "--databases" })
            psi.ArgumentList.Add(flag);
        foreach (var d in databases) psi.ArgumentList.Add(d);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("mysqldump 启动失败。");
        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true) { var n = await p.StandardError.ReadAsync(buffer, 0, buffer.Length); if (n <= 0) break; err.Append(new string(buffer, 0, n)); }
        });
        var part = target + ".part";
        using (var gz = new System.IO.Compression.GZipStream(new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None), System.IO.Compression.CompressionLevel.Fastest))
        {
            await p.StandardOutput.BaseStream.CopyToAsync(gz);
        }
        var exit = p.WaitForExitAsync();
        if (await Task.WhenAny(exit, Task.Delay(1800000)) != exit)
        {
            try { p.Kill(true); } catch { }
            try { File.Delete(part); } catch { }
            throw new TimeoutException("mysqldump 超时。");
        }
        await errTask;
        if (p.ExitCode != 0)
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException(err.ToString().Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "mysqldump 失败。");
        }
        File.Move(part, target, true);
    }

    public async Task RestoreAsync(string key, string file)
    {
        if (!File.Exists(file)) throw new InvalidOperationException("备份文件不存在：" + file);
        if (await PortUtil.IsOpenAsync(await WorldPortForAsync(key)))
            throw new InvalidOperationException("先停掉这个国度的世界服，再恢复备份。");
        var exe = Db.Bin("mysql.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("整合包里缺少 mysql.exe。");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };
        foreach (var a in Db.Args()) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("mysql 启动失败。");
        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true) { var n = await p.StandardError.ReadAsync(buffer, 0, buffer.Length); if (n <= 0) break; err.Append(new string(buffer, 0, n)); }
        });
        using (var gz = new System.IO.Compression.GZipStream(File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress))
        {
            await gz.CopyToAsync(p.StandardInput.BaseStream);
        }
        p.StandardInput.Close();
        var exit = p.WaitForExitAsync();
        if (await Task.WhenAny(exit, Task.Delay(3600000)) != exit)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException("恢复超时。");
        }
        await errTask;
        if (p.ExitCode != 0) throw new InvalidOperationException(err.ToString().Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "恢复失败。");
        _log.Info($"国度 {key} 已从 {Path.GetFileName(file)} 恢复。");
    }

    private async Task<int> WorldPortForAsync(string key) => (await PortsForAsync(key)).world;

    public async Task ResetAsync(string key, string typedName)
    {
        var realm = ReadRealm(key) ?? throw new InvalidOperationException("国度还没创建。");
        if (!string.Equals((typedName ?? "").Trim(), realm.Name, StringComparison.Ordinal))
            throw new InvalidOperationException($"要重置 {realm.Name}，请在确认框里一字不差地输入国度名字。");
        if (await PortUtil.IsOpenAsync(realm.WorldPort)) throw new InvalidOperationException("先停掉这个国度的世界服。");
        var db = Db;
        var chars = $"acore_characters_{key}";
        var botsDb = $"acore_playerbots_{key}";
        await db.ExecAsync($"DROP DATABASE IF EXISTS `{chars}`");
        await db.ExecAsync($"DROP DATABASE IF EXISTS `{botsDb}`");
        await db.ExecAsync($"CREATE DATABASE `{chars}` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        await CopyTablesAsync(db, "acore_characters", chars, SeedTables);
        await db.ExecAsync($"CREATE DATABASE `{botsDb}` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        await CopyTablesAsync(db, "acore_playerbots", botsDb, Array.Empty<string>());
        _log.Info($"国度 {realm.Name} 已重置世界（角色库从空开始）。");
    }

    // ---------------------------------------------------------------- 模块开关
    public async Task<Dictionary<string, bool>> ReadModulesAsync(string key)
    {
        var result = new Dictionary<string, bool>();
        var map = new (string id, string file, string key, bool invert)[]
        {
            ("squidbots", "playerbots.conf", "AiPlayerbot.Enabled", false),
            ("ahbot", "mod_ahbot.conf", "AuctionHouseBot.Enable", false),
            ("dungeonclear", "mod_dungeon_clear.conf", "DungeonClear.Enable", false),
            ("manastorm", "manastorm-endless.conf", "Manastorm.Enable", false),
            ("rotation", "coa.conf", "CoA.RotationAssist.Enable", false),
        };
        foreach (var (id, file, confKey, _) in map)
        {
            var path = Path.Combine(RealmsDir, key, "configs", "modules", file);
            var text = File.Exists(path) ? await File.ReadAllTextAsync(path) : "";
            var match = Regex.Match(text, $@"^[ \t]*{Regex.Escape(confKey)}[ \t]*=[ \t]*""?([^""\r\n#]*)", RegexOptions.Multiline);
            var value = match.Success ? match.Groups[1].Value.Trim() : "1";
            result[id] = value is "1" or "true" or "TRUE";
        }
        return result;
    }

    public async Task SetModuleAsync(string key, string id, bool on)
    {
        var map = new Dictionary<string, (string file, string confKey)>
        {
            ["squidbots"] = ("playerbots.conf", "AiPlayerbot.Enabled"),
            ["ahbot"] = ("mod_ahbot.conf", "AuctionHouseBot.Enable"),
            ["dungeonclear"] = ("mod_dungeon_clear.conf", "DungeonClear.Enable"),
            ["manastorm"] = ("manastorm-endless.conf", "Manastorm.Enable"),
            ["rotation"] = ("coa.conf", "CoA.RotationAssist.Enable"),
        };
        //By leewheel 20261224 与统一口径一致：ahbot 存 true/false、manastorm 附带 ClientMode，写 settings.json 不立即重建目录（下次启动生效）
        if (!map.TryGetValue(id, out var target)) throw new InvalidOperationException("未知模块：" + id);
        if (id == "squidbots") target = ("playerbots.conf", "AiPlayerbot.Enabled");
        if (id == "dungeonclear") target = ("mod_dungeon_clear.conf", "DungeonClear.Enable");
        var settingsFile = Path.Combine(RealmsDir, key, "settings.json");
        var own = JsonUtil.ReadNode(settingsFile) as JsonObject ?? new JsonObject();
        var fileNode = own[target.file] as JsonObject ?? new JsonObject();
        var yes = target.confKey.Contains("AuctionHouseBot") ? "true" : "1";
        var no = target.confKey.Contains("AuctionHouseBot") ? "false" : "0";
        fileNode[target.confKey] = on ? yes : no;
        if (id == "manastorm") fileNode["Manastorm.ClientMode"] = on ? "2" : "0";
        own[target.file] = fileNode;
        JsonUtil.WriteNode(settingsFile, own);
        await Task.CompletedTask;
        //End By leewheel
    }

    private static string Str(JsonNode node, string fallback)
    {
        try { return node?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    private static int Int(JsonNode node, int fallback)
    {
        try { return node == null ? fallback : node.GetValue<int>(); } catch { return fallback; }
    }

    private static bool Bool(JsonNode node, bool fallback)
    {
        try { return node == null ? fallback : node.GetValue<bool>(); } catch { return fallback; }
    }
}