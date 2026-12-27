using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261224 机器人维护（原版 bots:prefix / bots:purge / realms:purge / maintenance:achievements 业务移植）
//  红线保护：目标 MySQL 端口为 3396（发布库）时，一切写库 SQL / DDL / 临时表创建一律拒绝执行。
public sealed class BotMaintenanceService
{
    public const int MinPrefixChars = 2;
    public const int MaxPrefixChars = 12;
    public const string DefaultPrefix = "艾泽拉斯守护者";
    private const string PrefixKey = "name_prefix";
    private const int AchievementBatch = 50000;

    private readonly AppPaths _paths;
    private readonly RepackSettings _repack;
    private readonly ServerControl _server;
    private readonly RealmService _realms;
    private readonly ServerConfigService _conf;
    private readonly AppLog _log;

    public BotMaintenanceService(AppPaths paths, RepackSettings repack, ServerControl server, RealmService realms, ServerConfigService conf, AppLog log)
    {
        _paths = paths; _repack = repack; _server = server; _realms = realms; _conf = conf; _log = log;
    }

    public string Root => _paths.ServerDir ?? "";

    public int MainMysqlPort()
    {
        // 与原版 botPrefixTarget 一致：按 Server\my.ini 的 port 决定（回退主服 WorldDatabaseInfo 端口，再回退 repack.json）
        var ini = Path.Combine(Root, "mysql", "my.ini");
        if (!File.Exists(ini)) ini = Path.Combine(Root, "my.ini");
        if (File.Exists(ini))
        {
            var m = Regex.Match(File.ReadAllText(ini, Encoding.Default), @"^\s*port\s*=\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var p)) return p;
        }
        var ws = Path.Combine(Root, "configs", "worldserver.conf");
        if (File.Exists(ws))
        {
            var info = Regex.Match(File.ReadAllText(ws, Encoding.UTF8), @"^[ \t]*WorldDatabaseInfo[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
            if (info.Success)
            {
                var f = info.Groups[1].Value.Split(';');
                if (f.Length > 1 && int.TryParse(f[1], out var p)) return p;
            }
        }
        return _repack.MysqlPort > 0 ? _repack.MysqlPort : 3395;
    }

    private MySqlClient Db => new(Root, MainMysqlPort());

    private void EnsureWriteAllowed(string what)
    {
        var port = MainMysqlPort();
        if (port == 3396)
            throw new InvalidOperationException($"安全红线保护：当前服务端（{Root}）数据库端口为 3396 发布只读库，已拒绝执行「{what}」写入操作。若要操作生产库，请确认目标服务端是 3395 生产实例。");
    }

    private static string QuoteIdent(string db)
    {
        if (!Regex.IsMatch(db, "^[A-Za-z0-9_]{1,64}$")) throw new InvalidOperationException("数据库名不合法：" + db);
        return "`" + db + "`";
    }

    private async Task<string> QueryAsync(string sql, string database = null, int timeoutMs = 60000)
    {
        var db = Db;
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(database)) extra.Add("--database=" + database);
        extra.Add("--default-character-set=utf8mb4");
        extra.Add("-N");
        extra.Add("-B");
        extra.Add("-e");
        extra.Add(sql);
        var (code, stdout, stderr) = await db.RunAsync("mysql.exe", extra, timeoutMs);
        if (code != 0)
        {
            var line = stderr.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.Contains("Using a password")) ?? ("MySQL 返回 " + code);
            throw new InvalidOperationException(line);
        }
        return stdout.Trim();
    }

    private async Task<bool> IsMysqlUpAsync()
    {
        try { await QueryAsync("SELECT 1", null, 8000); return true; }
        catch { return false; }
    }

    // ---------------------------------------------------------------- 1. 机器人名字前缀（acore_world.coa_bot_settings.name_prefix）
    public async Task<(bool Ok, string Reason, string Prefix, string Message)> GetBotPrefixAsync()
    {
        if (string.IsNullOrWhiteSpace(Root) || !Directory.Exists(Root)) return (false, "no-server", DefaultPrefix, "还没设置服务器目录");
        try
        {
            var raw = await QueryAsync($"SELECT setting_value FROM acore_world.coa_bot_settings WHERE setting_key='{PrefixKey}'", null, 20000);
            var clean = CleanPrefix(raw);
            return (true, "", clean.Length > 0 ? clean : DefaultPrefix, "");
        }
        catch (Exception ex)
        {
            var msg = ex.Message;
            if (Regex.IsMatch(msg, "ERROR\\s*1146")) return (false, "no-table", DefaultPrefix, msg);
            if (Regex.IsMatch(msg, "ERROR\\s*(1045|2003|2005)")) return (false, "db-down", DefaultPrefix, msg);
            if (Regex.IsMatch(msg, "ERROR\\s*1049")) return (false, "no-database", DefaultPrefix, msg);
            return (false, "db-down", DefaultPrefix, msg);
        }
    }

    private static string CleanPrefix(string raw) => Regex.Replace(raw ?? "", @"\s+", "");

    public async Task<string> SetBotPrefixAsync(string input)
    {
        var clean = CleanPrefix(input);
        if (clean.Length == 0) throw new InvalidOperationException("前缀不能为空（只输入空格不算）。");
        var count = clean.EnumerateRunes().Count();
        if (count < MinPrefixChars) throw new InvalidOperationException($"前缀太短：至少要 {MinPrefixChars} 个字符（汉字算 1 个）。");
        if (count > MaxPrefixChars) throw new InvalidOperationException($"前缀太长：最多 {MaxPrefixChars} 个字符（汉字也算 1 个，当前 {count}）。");
        EnsureWriteAllowed("修改机器人名字前缀");
        if (!await IsMysqlUpAsync()) throw new InvalidOperationException("数据库没有启动 —— 先启动服务器（或 MySQL）后再改前缀。");
        var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(clean)).ToLowerInvariant();
        await QueryAsync($"INSERT INTO acore_world.coa_bot_settings (setting_key, setting_value) VALUES ('{PrefixKey}', CONVERT(UNHEX('{hex}') USING utf8mb4)) ON DUPLICATE KEY UPDATE setting_value = VALUES(setting_value)");
        _log.Info($"机器人名字前缀已修改（重启服务器后统一应用到现有机器人）。");
        return $"前缀已改为「{clean}」。重启服务器时会用新前缀把已有机器人名字统一改一遍。";
    }

    // ---------------------------------------------------------------- 2. 主服重建机器人（purgeBuiltInBots）
    public async Task<string> MainBotStatusSummaryAsync()
    {
        var conf = ReadPlayerbotsConfText();
        var prefix = BotAccountPrefixOf(conf);
        var safe = prefix.Replace("'", "''");
        try
        {
            var countStr = await QueryAsync($"SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE '{safe}%'", null, 15000);
            return Regex.IsMatch(countStr, @"^\d+$") ? countStr : "未知";
        }
        catch { return "未知（数据库未启动或不可达）"; }
    }

    private string PlayerbotsConfFile => Path.Combine(Root, "configs", "modules", "playerbots.conf");

    private string ReadPlayerbotsConfText()
    {
        var candidates = new[] { PlayerbotsConfFile, Path.Combine(Root, "CoA-Bots", "Core", "configs", "modules", "playerbots.conf") };
        foreach (var f in candidates) if (File.Exists(f)) return File.ReadAllText(f, Encoding.UTF8);
        return "";
    }

    private static string BotAccountPrefixOf(string confText)
    {
        var m = Regex.Match(confText ?? "", @"^\s*AiPlayerbot\.RandomBotAccountPrefix\s*=\s*""([^""]*)""", RegexOptions.Multiline);
        return (m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : "RNDBOT").ToUpperInvariant();
    }

    private void WriteDeleteBotsFlag(bool on, string realmKey = "")
    {
        var file = string.IsNullOrEmpty(realmKey) ? PlayerbotsConfFile : Path.Combine(Root, "Royaumes", realmKey, "configs", "modules", "playerbots.conf");
        if (!File.Exists(file)) return;
        var text = File.ReadAllText(file, Encoding.UTF8);
        text = ServerConfigService.WriteValue(text, "AiPlayerbot.DeleteRandomBotAccounts", on ? "1" : "0", "");
        File.WriteAllText(file, text, new UTF8Encoding(false));
    }

    public bool CanPurgeMainBots()
    {
        return File.Exists(PlayerbotsConfFile) || File.Exists(Path.Combine(Root, "CoA-Bots", "Core", "configs", "modules", "playerbots.conf"));
    }

    public async Task<string> PurgeMainBotsAsync(IProgress<string> progress = null)
    {
        EnsureWriteAllowed("重建主服随机机器人");
        if (!await IsMysqlUpAsync()) throw new InvalidOperationException("请先启动数据库（MySQL），再执行重建机器人。");
        var conf = ReadPlayerbotsConfText();
        var prefix = BotAccountPrefixOf(conf).Replace("'", "''");

        async Task<int> CountAsync()
        {
            try
            {
                var s = await QueryAsync($"SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE '{prefix}%'", null, 20000);
                return int.TryParse(s.Trim(), out var n) ? n : -1;
            }
            catch { return -1; }
        }

        var before = await CountAsync();
        progress?.Report($"正在检查主服随机机器人账号：当前约 {before} 个");
        if (before == 0)
        {
            WriteDeleteBotsFlag(false);
            return "当前没有随机机器人账号需要删除；重新启动服务器时会生成新的机器人。";
        }

        WriteDeleteBotsFlag(true);
        var after = before;
        try
        {
            progress?.Report("已写入 DeleteRandomBotAccounts = 1，正在启动主服世界服执行删号（世界服加载完毕后开始删除）…");
            await _server.StartAsync("world");
            var deadline = DateTime.UtcNow.AddMinutes(45);
            var last = before;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(5000);
                var now = await CountAsync();
                if (now >= 0 && now != last) { last = now; progress?.Report($"正在删除随机机器人账号：还剩 {now} 个…"); }
                if (now == 0) break;
                var st = await _server.StatusAsync();
                var w = st.FirstOrDefault(s => s.Id == "world");
                if (w == null || w.State == "stopped") break;
            }
            after = await CountAsync();
        }
        finally
        {
            try { await _server.StopAsync("world"); } catch (Exception ex) { _log.Warn("重建机器人后停止世界服异常：" + ex.Message); }
            WriteDeleteBotsFlag(false);
        }
        var msg = $"主服机器人删号流程已结束：原 {before} 个随机机器人账号，剩余 {after} 个；DeleteRandomBotAccounts 已恢复为 0。重新启动服务器后会生成全新的机器人。";
        if (after != 0) throw new InvalidOperationException($"世界服提前退出或未删干净（剩余 {after} 个），已恢复配置并停止世界服，请查看服务端日志。");
        return msg;
    }

    // ---------------------------------------------------------------- 3. 国度重建机器人（realms.purgeBots 原版 SQL + 环境变量单次运行）
    public static string AuctionPurgeSql(string realmKey, bool house = true)
    {
        string chars, prefix;
        if (string.IsNullOrEmpty(realmKey) || realmKey == "coa") { chars = "acore_characters"; prefix = "RNDBOT"; }
        else
        {
            var m = RealmService.ModeOf(realmKey) ?? throw new InvalidOperationException("未知的国度模式：" + realmKey);
            chars = "acore_characters_" + realmKey;
            prefix = (m.Prefix ?? "").ToUpperInvariant();
        }
        if (!Regex.IsMatch(chars, @"^acore_characters(_[a-z]+)?$") || !Regex.IsMatch(prefix, "^[A-Z0-9]+$"))
            throw new InvalidOperationException("国度的库名或机器人前缀不合法（已中止，什么都没改）。");

        var seller = $"o.guid IS NULL OR oa.id IS NULL OR oa.username LIKE '{prefix}%'" + (house ? " OR oa.username = 'AHBOT'" : "");
        var lines = new[]
        {
            $"USE {chars}",
            "START TRANSACTION",
            "DROP TEMPORARY TABLE IF EXISTS purge_ah",
            $"CREATE TEMPORARY TABLE purge_ah AS SELECT ah.id, ah.houseid, ah.itemguid, ah.itemowner, ah.buyguid, ah.lastbid, ah.buyoutprice, ah.deposit FROM {chars}.auctionhouse ah LEFT JOIN {chars}.characters o ON o.guid = ah.itemowner LEFT JOIN acore_auth.account oa ON oa.id = o.account WHERE {seller}",
            "DROP TEMPORARY TABLE IF EXISTS purge_refund",
            $"CREATE TEMPORARY TABLE purge_refund AS SELECT p.id, p.houseid, p.itemowner, p.buyguid, p.lastbid, p.buyoutprice, p.deposit, ii.itemEntry, ii.randomPropertyId, ii.count FROM purge_ah p JOIN {chars}.characters b ON b.guid = p.buyguid JOIN acore_auth.account ba ON ba.id = b.account LEFT JOIN {chars}.item_instance ii ON ii.guid = p.itemguid WHERE p.buyguid <> 0 AND p.lastbid > 0 AND ba.username NOT LIKE '{prefix}%' AND ba.username <> 'AHBOT'",
            $"SET @base = (SELECT COALESCE(MAX(id), 0) FROM {chars}.mail)",
            $"INSERT INTO {chars}.mail (id, messageType, stationery, mailTemplateId, sender, receiver, subject, body, has_items, expire_time, deliver_time, money, cod, checked) SELECT @base + ROW_NUMBER() OVER (ORDER BY id), 2, 62, 0, houseid, buyguid, CONCAT(COALESCE(itemEntry, 0), ':', COALESCE(randomPropertyId, 0), ':4:', id, ':', COALESCE(count, 1)), CONCAT(LPAD(HEX(itemowner), 16, '0'), ':', lastbid, ':', buyoutprice, ':', deposit, ':0'), 0, UNIX_TIMESTAMP() + 2592000, UNIX_TIMESTAMP(), lastbid, 0, 4 FROM purge_refund",
            $"DELETE ii FROM {chars}.item_instance ii JOIN purge_ah p ON p.itemguid = ii.guid",
            $"DELETE ah FROM {chars}.auctionhouse ah JOIN purge_ah p ON p.id = ah.id",
            "COMMIT",
            "SELECT (SELECT COUNT(*) FROM purge_ah) AS auctions, COUNT(*) AS refunds, COALESCE(SUM(lastbid), 0) AS refunded FROM purge_refund",
        };
        return string.Join(";\n", lines) + ";";
    }

    public async Task<string> PurgeRealmBotsAsync(string realmKey, IProgress<string> progress = null)
    {
        if (string.IsNullOrWhiteSpace(realmKey) || realmKey == "coa") return await PurgeMainBotsAsync(progress);
        EnsureWriteAllowed($"重建国度 {realmKey} 的随机机器人");
        var info = await _realms.ReadRealmSafeAsync(realmKey);
        if (info == null) throw new InvalidOperationException("请先创建这个国度。");
        var realms = await _realms.ListAsync();
        var cur = realms.FirstOrDefault(r => r.Key == realmKey);
        if (cur != null && (cur.State is "running" or "starting" || cur.Pid > 0 && IsPidAlive(cur.Pid)))
            throw new InvalidOperationException("请先停掉这个国度再重建它的机器人。");
        if (!await IsMysqlUpAsync()) throw new InvalidOperationException("请先启动数据库（MySQL），再执行重建机器人。");

        // 1. 先清拍卖（账号还在才能按前缀识别是谁的拍卖）
        progress?.Report("第 1/4 步：清理该国度机器人与无主拍卖，并把出价邮件退还给玩家…");
        var chars = "acore_characters_" + realmKey;
        var sqlText = AuctionPurgeSql(realmKey, true);
        var extra = new List<string> { "--database=" + chars, "-N", "-B", "--default-character-set=utf8mb4", "-e", sqlText };
        var (code, stdout, stderr) = await Db.RunAsync("mysql.exe", extra, 300000);
        if (code != 0)
            throw new InvalidOperationException("清理国度拍卖失败，已中止（未删号）：" + (stderr.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? code.ToString()).Trim());
        var statsLine = stdout.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
        var parts = Regex.Split(statsLine, @"\s+");
        var auctions = parts.Length > 0 ? parts[0] : "0";
        var refunds = parts.Length > 1 ? parts[1] : "0";

        // 2. 刷新并生成国度 configs
        progress?.Report("第 2/4 步：生成国度最新配置文件（settings.json + 模式强制项）…");
        await _realms.WriteConfigsAsync(realmKey);

        // 3. 带环境变量 AC_AI_PLAYERBOT_DELETE_RANDOM_BOT_ACCOUNTS=1 前台跑一次国度 worldserver 等它删完自己退出
        progress?.Report("第 3/4 步：启动国度世界服删除随机机器人（只跑一次，删完会自动退出，最长等待 1 小时）…");
        var realmDir = Path.Combine(Root, "Royaumes", realmKey);
        Directory.CreateDirectory(Path.Combine(realmDir, "Logs"));
        var worldExe = Path.Combine(Root, "worldserver.exe");
        if (!File.Exists(worldExe)) worldExe = Path.Combine(Root, "CoA-Bots", "Core", "worldserver.exe");
        if (!File.Exists(worldExe)) throw new InvalidOperationException("找不到 worldserver.exe，无法执行删号。");

        var psi = new ProcessStartInfo(worldExe)
        {
            WorkingDirectory = realmDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(@"configs\worldserver.conf");
        psi.Environment["AC_AI_PLAYERBOT_DELETE_RANDOM_BOT_ACCOUNTS"] = "1";

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("国度世界服启动失败。");
        JsonUtil.WriteNode(Path.Combine(realmDir, ".state.json"), new JsonObject { ["pid"] = proc.Id, ["started"] = DateTime.UtcNow.ToString("o"), ["purging"] = true });
        var logFile = Path.Combine(realmDir, "Logs", "purge-bots-run.log");
        var drainOut = Task.Run(async () =>
        {
            using var sw = new StreamWriter(logFile, false, new UTF8Encoding(false));
            char[] buf = new char[8192]; int n;
            try { while ((n = await proc.StandardOutput.ReadAsync(buf, 0, buf.Length)) > 0) { await sw.WriteAsync(buf, 0, n); await sw.FlushAsync(); } } catch { }
        });
        var drainErr = Task.Run(async () =>
        {
            using var sw = new StreamWriter(logFile + ".err", false, new UTF8Encoding(false));
            char[] buf = new char[8192]; int n;
            try { while ((n = await proc.StandardError.ReadAsync(buf, 0, buf.Length)) > 0) { await sw.WriteAsync(buf, 0, n); await sw.FlushAsync(); } } catch { }
        });
        try { await proc.StandardInput.WriteLineAsync(""); await proc.StandardInput.FlushAsync(); } catch { }

        var allTask = Task.WhenAll(drainOut, drainErr, proc.WaitForExitAsync());
        var timeoutTask = Task.Delay(TimeSpan.FromHours(1));
        var finished = await Task.WhenAny(allTask, timeoutTask);
        if (!ReferenceEquals(finished, allTask))
        {
            try { proc.Kill(true); } catch { }
            try { File.Delete(Path.Combine(realmDir, ".state.json")); } catch { }
            throw new TimeoutException("删号超过 1 小时仍未退出，已强制结束进程，请查看 " + logFile);
        }
        try { File.Delete(Path.Combine(realmDir, ".state.json")); } catch { }

        // 4. 检查残留账号
        var mode = RealmService.ModeOf(realmKey);
        var prefix = (mode?.Prefix ?? "rnd").ToUpperInvariant();
        var leftStr = await QueryAsync($"SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE '{prefix}%'");
        var left = int.TryParse(leftStr.Trim(), out var l) ? l : -1;
        if (left != 0) throw new InvalidOperationException($"删号进程已结束，但仍残留 {left} 个该国度机器人账号，请查看 {logFile}。");
        var okMsg = $"国度 {realmKey} 的机器人已重建：清理拍卖 {auctions} 笔、给玩家退款 {refunds} 笔；机器人账号已全部清除，下次启动该国度会按 settings.json 重新生成。";
        _log.Info(okMsg);
        return okMsg;
    }

    private static bool IsPidAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p != null && !p.HasExited; } catch { return false; }
    }

    // ---------------------------------------------------------------- 4. 成就进度表清理（原版 bot-achievements.cjs）
    public async Task<List<(string Database, long Mb)>> AchievementTableSizesAsync()
    {
        var result = new List<(string, long)>();
        var charsDbs = AchievementTargets().Select(t => t.Chars).Distinct().ToList();
        if (charsDbs.Count == 0) return result;
        var inList = string.Join(",", charsDbs.Select(d => $"'{d}'"));
        try
        {
            var raw = await QueryAsync($"SELECT TABLE_SCHEMA, ROUND((DATA_LENGTH + INDEX_LENGTH) / 1048576) FROM information_schema.TABLES WHERE TABLE_NAME = 'character_achievement_progress' AND TABLE_SCHEMA IN ({inList})");
            foreach (var line in raw.Replace("\r\n", "\n").Split('\n'))
            {
                var cols = line.Split('\t');
                if (cols.Length >= 2 && long.TryParse(cols[1].Trim(), out var mb)) result.Add((cols[0].Trim(), mb));
            }
        }
        catch (Exception ex) { _log.Warn("查询成就表大小失败：" + ex.Message); }
        return result;
    }

    private List<(string Chars, string Auth)> AchievementTargets()
    {
        var list = new List<(string, string)>();
        void ScanConf(string file)
        {
            if (!File.Exists(file)) return;
            var text = File.ReadAllText(file, Encoding.UTF8);
            string DbOf(string key)
            {
                var m = Regex.Match(text, $@"^[ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
                var parts = m.Success ? m.Groups[1].Value.Split(';') : Array.Empty<string>();
                return parts.Length > 4 ? parts[4].Trim() : "";
            }
            var chars = DbOf("CharacterDatabaseInfo");
            var auth = DbOf("LoginDatabaseInfo");
            if (Regex.IsMatch(chars, "^[A-Za-z0-9_]{1,64}$") && Regex.IsMatch(auth, "^[A-Za-z0-9_]{1,64}$") && !list.Any(x => x.Item1 == chars))
                list.Add((chars, auth));
        }
        ScanConf(Path.Combine(Root, "configs", "worldserver.conf"));
        var realmsDir = Path.Combine(Root, "Royaumes");
        if (Directory.Exists(realmsDir))
            foreach (var dir in Directory.GetDirectories(realmsDir).OrderBy(d => d, StringComparer.Ordinal))
                ScanConf(Path.Combine(dir, "configs", "worldserver.conf"));
        return list;
    }

    public async Task<string> PurgeBotAchievementsAsync(IProgress<string> progress = null)
    {
        EnsureWriteAllowed("清理机器人成就进度表");
        foreach (var w in await _server.StatusAsync())
            if (w.Id == "world" && w.State is "running" or "starting") throw new InvalidOperationException("请先停止主服世界服再清理成就表。");
        foreach (var r in await _realms.ListAsync())
            if (r.State is "running" or "starting") throw new InvalidOperationException("请先停止所有正在运行的国度再清理成就表。");

        var conf = ReadPlayerbotsConfText();
        var prefix = BotAccountPrefixOf(conf).Replace("'", "''");
        var targets = AchievementTargets();
        if (targets.Count == 0) throw new InvalidOperationException("没有找到任何 characters 库配置（worldserver.conf 里读不到 CharacterDatabaseInfo）。");

        var done = new List<string>();
        foreach (var (chars, auth) in targets)
        {
            progress?.Report($"{chars}：备份成就相关表（mysqldump + gzip）…");
            var backupFile = await DumpAchievementTablesGzAsync(chars);
            var existsRaw = await QueryAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{chars}' AND TABLE_NAME IN ('character_achievement_progress', 'characters')");
            if (existsRaw.Trim() != "2") { done.Add($"{chars}：缺少成就表或角色表，已跳过（备份仍在 {backupFile}）"); continue; }

            await QueryAsync($"DROP TABLE IF EXISTS {QuoteIdent(chars)}.zz_purge_bots; CREATE TABLE {QuoteIdent(chars)}.zz_purge_bots (guid INT UNSIGNED PRIMARY KEY) SELECT c.guid FROM {QuoteIdent(chars)}.characters c JOIN {QuoteIdent(auth)}.account a ON a.id = c.account WHERE a.username LIKE '{prefix}%'");
            var deleted = 0L;
            try
            {
                while (true)
                {
                    var raw = await QueryAsync($"DELETE FROM {QuoteIdent(chars)}.character_achievement_progress WHERE guid IN (SELECT guid FROM {QuoteIdent(chars)}.zz_purge_bots) LIMIT {AchievementBatch}; SELECT ROW_COUNT();", chars, 300000);
                    var lines = raw.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                    var lastLine = lines.LastOrDefault() ?? "0";
                    var count = long.TryParse(lastLine, out var c) ? c : 0;
                    deleted += count;
                    progress?.Report($"{chars}：已删除 {deleted:N0} 行机器人成就进度…");
                    if (count < AchievementBatch) break;
                }
            }
            finally
            {
                try { await QueryAsync($"DROP TABLE IF EXISTS {QuoteIdent(chars)}.zz_purge_bots"); } catch { }
            }
            if (deleted > 0)
            {
                progress?.Report($"{chars}：OPTIMIZE TABLE 回收磁盘空间…");
                await QueryAsync($"OPTIMIZE TABLE {QuoteIdent(chars)}.character_achievement_progress", null, 1800000);
            }
            done.Add($"{chars}：清理 {deleted:N0} 行（已先备份到 {Path.GetFileName(backupFile)}）");
        }
        return string.Join("\n", done);
    }

    private async Task<string> DumpAchievementTablesGzAsync(string database)
    {
        var folder = Path.Combine(Root, "Backups");
        Directory.CreateDirectory(folder);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var target = Path.Combine(folder, $"{stamp}-achievements-{database}.sql.gz");
        var part = target + ".part";

        var db = Db;
        var psi = new ProcessStartInfo(db.Bin("mysqldump.exe"))
        {
            WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in db.Args()) psi.ArgumentList.Add(a);
        foreach (var a in new[] { "--single-transaction", "--quick", "--databases", database, "--tables", "character_achievement_progress", "character_achievement" }) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("mysqldump 启动失败。");
        var stderrTask = proc.StandardError.ReadToEndAsync();
        using (var fileStream = new FileStream(part, FileMode.Create, FileAccess.Write))
        using (var gz = new GZipStream(fileStream, CompressionLevel.Optimal))
        {
            await proc.StandardOutput.BaseStream.CopyToAsync(gz);
        }
        await proc.WaitForExitAsync();
        var stderr = await stderrTask;
        if (proc.ExitCode != 0 || new FileInfo(part).Length < 1024)
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException($"备份 {database} 成就表失败，已中止清理：" + stderr.Trim());
        }
        if (File.Exists(target)) File.Delete(target);
        File.Move(part, target);
        return target;
    }
}
//End By leewheel
