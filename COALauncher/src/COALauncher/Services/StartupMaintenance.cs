using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261224 开服保障（逐条对照原版启动器 schema-guard.cjs / main.cjs 的 retryPendingSql / prepareStart / network.cjs / repack-tweaks.cjs）：
//  1) EnsureSchemaAsync：MySQL 完全就绪后导入 schema-world / schema-characters / schema-auth（仅 CREATE TABLE IF NOT EXISTS，幂等不改已有数据）；
//     原版资产漏了核心近期的 21 张新表（含 realid_invite），已在资产里补齐；20261225 再补 schema-world-coa-spec-loot.sql（coa_spec_loot_profile）
//     并按 Royaumes\<国度>\configs\worldserver.conf 把建表兜底覆盖到所有国度分库（实弹：国度 Malfurion 缺 realid_friend/realid_invite/coa_ptr_character_copy）。
//  2) RetryPendingSqlAsync：读取 <服务端>\configs\pending-sql.dont-delete.json（兼容旧命名），按原版 importSqlTree 规则补导更新遗留 SQL，
//     使用与原版同一张 coa_launcher_sql_log 表（db_name + sql_file + sha1）防重复执行非幂等脚本；失败立即停导并保留待办下次再试，全部成功才删除文件。
//  3) KeepRotationOff / QuietPlayerLogger：轮换助手仅在键缺失时写 0（绝不覆盖玩家已设置的值）；玩家日志降噪仅在缺失时插入 Logger.entities.player 行。
public static class StartupMaintenance
{
    private static readonly Regex DbNameRe = new(@"^[A-Za-z0-9_]{1,64}$", RegexOptions.Compiled);
    private const string SqlLogTable = "coa_launcher_sql_log";
    private const string RotationKey = "CoA.RotationAssist.Enable";

    private sealed record SqlTask(string Database, string RelPath, string FullPath, string Sha1);

    /// <summary>读取指定 conf 文件里数据库连接串第 5 段库名（缺省给默认库名）。</summary>
    public static string ReadConfDatabaseName(string confPath, string confKey, string fallbackDb)
    {
        try
        {
            if (string.IsNullOrEmpty(confPath) || !File.Exists(confPath)) return fallbackDb;
            var m = Regex.Match(File.ReadAllText(confPath, Encoding.UTF8),
                $@"^[ \t]*{Regex.Escape(confKey)}[ \t]*=[ \t]*""?([^""\r\n]+)""?[ \t]*$", RegexOptions.Multiline);
            if (!m.Success) return fallbackDb;
            var parts = m.Groups[1].Value.Trim().Split(';');
            return parts.Length >= 5 && DbNameRe.IsMatch(parts[4].Trim()) ? parts[4].Trim() : fallbackDb;
        }
        catch { return fallbackDb; }
    }

    /// <summary>读取主服 configs\worldserver.conf 里指定键的库名（缺省给默认库名）。</summary>
    public static string ReadDatabaseName(string serverRoot, string confKey, string fallbackDb) =>
        ReadConfDatabaseName(Path.Combine(serverRoot, "configs", "worldserver.conf"), confKey, fallbackDb);

    //By leewheel 20261225 主服开服保障扩展（老大实测：世界服启动到 AscensionSpecLoot::LoadProfiles 查 coa_spec_loot_profile 报 1146 直接 ABORT；
    // 跟随主服自动启动的国度 Malfurion 因 acore_characters_living 缺 realid_friend/realid_invite/coa_ptr_character_copy 起不来）：
    //  1) 世界库追加 schema-world-coa-spec-loot.sql（专精拾取属性权重表 + 70 条基础数据，仅 IF NOT EXISTS / INSERT IGNORE）；
    //  2) 按 Royaumes\<国度>\configs\worldserver.conf 的 CharacterDatabaseInfo / WorldDatabaseInfo 给每个国度分库也做同样建表兜底。
    // 同库同脚本只跑一次（国度的世界库与主服共用 acore_world 时自动去重）。
    public static async Task EnsureSchemaAsync(string serverRoot, string mysqlExe, int port, string user, string pass,
        Action<string> info, Action<string> warn)
    {
        var packs = new List<(string Label, string Db, string Resource)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string label, string db, string res)
        {
            if (!DbNameRe.IsMatch(db ?? "")) { warn($"建表兜底跳过 {label}：库名不合法（{db}）。"); return; }
            if (!seen.Add(db + "|" + res)) return;
            packs.Add((label, db, res));
        }

        var mainWorldDb = ReadDatabaseName(serverRoot, "WorldDatabaseInfo", "acore_world");
        Add("角色库", ReadDatabaseName(serverRoot, "CharacterDatabaseInfo", "acore_characters"), "COALauncher.Assets.schema-characters.sql");
        Add("世界库", mainWorldDb, "COALauncher.Assets.schema-world.sql");
        Add("世界库（专精拾取表）", mainWorldDb, "COALauncher.Assets.schema-world-coa-spec-loot.sql");
        Add("登录库", ReadDatabaseName(serverRoot, "LoginDatabaseInfo", "acore_auth"), "COALauncher.Assets.schema-auth.sql");

        // 国度分库：每个 Royaumes\<key>\configs\worldserver.conf 的角色库（按国度隔离）与世界库（通常与主服共用）
        try
        {
            var realmsDir = Path.Combine(serverRoot, "Royaumes");
            if (Directory.Exists(realmsDir))
            {
                foreach (var dir in Directory.GetDirectories(realmsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var key = Path.GetFileName(dir);
                    if (!DbNameRe.IsMatch(key)) continue;
                    var conf = Path.Combine(dir, "configs", "worldserver.conf");
                    if (!File.Exists(conf)) continue;
                    var realmCharsDb = ReadConfDatabaseName(conf, "CharacterDatabaseInfo", $"acore_characters_{key}");
                    var realmWorldDb = ReadConfDatabaseName(conf, "WorldDatabaseInfo", mainWorldDb);
                    Add($"国度「{key}」角色库", realmCharsDb, "COALauncher.Assets.schema-characters.sql");
                    Add($"国度「{key}」世界库", realmWorldDb, "COALauncher.Assets.schema-world.sql");
                    Add($"国度「{key}」世界库（专精拾取表）", realmWorldDb, "COALauncher.Assets.schema-world-coa-spec-loot.sql");
                }
            }
        }
        catch (Exception ex) { warn("建表兜底：扫描国度分库目录异常（继续执行主库兜底）：" + ShortErr(ex.Message)); }

        var asm = Assembly.GetExecutingAssembly();
        foreach (var (label, db, resName) in packs)
        {
            try
            {
                string sql;
                using (var stream = asm.GetManifestResourceStream(resName))
                {
                    if (stream == null) { warn($"建表兜底跳过 {label}：内嵌脚本 {resName} 不存在。"); continue; }
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    sql = await reader.ReadToEndAsync().ConfigureAwait(false);
                }
                var (ok, err) = await RunMysqlSqlAsync(mysqlExe, port, user, pass, db, sql, TimeSpan.FromSeconds(180)).ConfigureAwait(false);
                if (ok) info($"数据库表结构兜底检查完成：{label}（{db}）缺失表已补齐");
                else warn($"数据库表结构兜底 {label}（{db}）部分语句未执行（继续启动）：{ShortErr(err)}");
            }
            catch (Exception ex)
            {
                warn($"数据库表结构兜底 {label}（{db}）异常（继续启动）：{ShortErr(ex.Message)}");
            }
        }
    }
    //End By leewheel

    public static async Task RetryPendingSqlAsync(string serverRoot, string appDir, string mysqlExe, int port, string user, string pass,
        Action<string> info, Action<string> warn)
    {
        try
        {
            var candidates = new List<string>();
            //By leewheel 20261228 优先读取 Server\configs 中带 dont-delete 的待办记录，旧命名仅作迁移失败时的兼容回落。
            candidates.Add(Path.Combine(serverRoot, "configs", "pending-sql.dont-delete.json"));
            candidates.Add(Path.Combine(serverRoot, "configs", "pending-sql.json"));
            if (!string.IsNullOrWhiteSpace(appDir)) candidates.Add(Path.Combine(appDir, ".coa-launcher", "pending-sql.dont-delete.json"));
            if (!string.IsNullOrWhiteSpace(appDir)) candidates.Add(Path.Combine(appDir, ".coa-launcher", "pending-sql.json"));
            candidates.Add(Path.Combine(serverRoot, ".coa-launcher", "pending-sql.dont-delete.json"));
            candidates.Add(Path.Combine(serverRoot, ".coa-launcher", "pending-sql.json"));
            var pendingFile = candidates.FirstOrDefault(File.Exists);
            if (pendingFile == null) return;

            string sqlRoot;
            using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(pendingFile, Encoding.UTF8).ConfigureAwait(false)))
            {
                sqlRoot = doc.RootElement.TryGetProperty("sqlRoot", out var sr) ? sr.GetString() ?? "" : "";
            }
            if (string.IsNullOrWhiteSpace(sqlRoot)) { warn("待办 SQL 补导：pending-sql.dont-delete.json 未填写 sqlRoot，本次跳过。"); return; }
            if (!Path.IsPathRooted(sqlRoot))
            {
                var baseDir = Path.GetDirectoryName(Path.GetDirectoryName(pendingFile)) ?? appDir ?? serverRoot;
                sqlRoot = Path.GetFullPath(Path.Combine(baseDir, sqlRoot));
            }
            if (!Directory.Exists(sqlRoot)) { warn($"待办 SQL 补导：脚本目录不存在（{sqlRoot}），保留待办下次再试。"); return; }

            //By leewheel 20261227 修正：sql_file 必须与原版 importSqlTree 一样相对「库目录」而不是 SQL 根目录，
            // 否则补导记录的 key 多一层库名前缀，与更新/原版 coa_launcher_sql_log 对不上导致重复执行。
            var worldDb = ReadDatabaseName(serverRoot, "WorldDatabaseInfo", "acore_world");
            var plan = new List<SqlTask>();
            foreach (var dir in Directory.EnumerateDirectories(sqlRoot).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal))
            {
                var dbName = Path.GetFileName(dir);
                if (!DbNameRe.IsMatch(dbName)) continue;
                var files = Directory.EnumerateFiles(dir, "*.sql", SearchOption.AllDirectories)
                    .OrderBy(f => Path.GetRelativePath(dir, f), new NaturalPathComparer()).ToList();
                foreach (var f in files)
                {
                    var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                    plan.Add(new SqlTask(dbName, rel, f, FileSha1(f)));
                }
            }
            var loose = Directory.EnumerateFiles(sqlRoot, "*.sql", SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal);
            foreach (var f in loose)
            {
                var rel = Path.GetFileName(f).ToLowerInvariant();
                plan.Add(new SqlTask("", rel, f, FileSha1(f)));
            }
            if (plan.Count == 0) return;

            // 目标库存在性检查（原版：绝不自动建库，防导错地方）
            foreach (var db in plan.Select(p => p.Database).Where(d => d.Length > 0).Distinct())
            {
                var safeDb = db.Replace("'", "");
                var (ok, output) = await RunMysqlQueryAsync(mysqlExe, port, user, pass, "",
                    $"SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME='{safeDb}'").ConfigureAwait(false);
                if (!ok || string.IsNullOrWhiteSpace(output))
                {
                    warn($"待办 SQL 补导中止：目标数据库 {db} 不存在或无法连接查询（{ShortErr(output)}），已保留待办文件，下次开服继续重试。");
                    return;
                }
            }

            // 与原版一致使用 coa_launcher_sql_log 记录表过滤已导入脚本；记录表不可用时全量跑（安全兜底）
            var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var logReady = false;
            var createLogSql = $"CREATE TABLE IF NOT EXISTS `{SqlLogTable}` (" +
                "`db_name` VARCHAR(64) NOT NULL," +
                "`sql_file` VARCHAR(255) NOT NULL," +
                "`sha1` CHAR(40) NOT NULL," +
                "`applied_on` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                "PRIMARY KEY (`db_name`, `sql_file`, `sha1`)" +
                ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='启动器更新包 SQL 导入记录（内容改了哈希就变，会重新导）'";
            var logDb = DbNameRe.IsMatch(worldDb) ? worldDb : "acore_world";
            var (logTableOk, logOut) = await RunMysqlQueryAsync(mysqlExe, port, user, pass, logDb, createLogSql).ConfigureAwait(false);
            if (logTableOk)
            {
                var (readOk, rows) = await RunMysqlQueryAsync(mysqlExe, port, user, pass, logDb, $"SELECT db_name, sql_file, sha1 FROM `{SqlLogTable}`").ConfigureAwait(false);
                if (readOk)
                {
                    logReady = true;
                    foreach (var line in rows.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length >= 3) applied.Add($"{parts[0].ToLowerInvariant()}|{parts[1].Replace('\\', '/').ToLowerInvariant()}|{parts[2].ToUpperInvariant()}");
                    }
                }
            }
            if (!logReady) warn("待办 SQL 补导：导入记录表不可用，本次按全量执行（幂等脚本自动去重，非幂等脚本请留意）。");

            var todo = plan.Where(p => !logReady || !applied.Contains($"{p.Database}|{p.RelPath}|{p.Sha1}")).ToList();
            if (todo.Count == 0)
            {
                try { File.Delete(pendingFile); } catch { }
                info($"待办 SQL 补导完成：{plan.Count} 份数据脚本均已导入过，已清理待办标记。");
                return;
            }

            info($"发现更新遗留的待办数据脚本，开始补导（共 {todo.Count} 份，已跳过已导入 {plan.Count - todo.Count} 份）…");
            for (int i = 0; i < todo.Count; i++)
            {
                var item = todo[i];
                string sqlText;
                try { sqlText = await File.ReadAllTextAsync(item.FullPath, Encoding.UTF8).ConfigureAwait(false); }
                catch (Exception ex) { warn($"待办 SQL 读取失败 {item.RelPath}：{ShortErr(ex.Message)}，保留待办下次再试。"); return; }

                var targetDb = item.Database.Length > 0 ? item.Database : logDb;
                var (ok, err) = await RunMysqlSqlAsync(mysqlExe, port, user, pass, targetDb, sqlText, TimeSpan.FromSeconds(600)).ConfigureAwait(false);
                if (!ok)
                {
                    warn($"待办 SQL 补导在第 {i + 1}/{todo.Count} 份失败（{item.RelPath}）：{ShortErr(err)}。已停止后续导入并保留待办，修复后下次开服继续。");
                    return;
                }
                if (logReady)
                {
                    string Esc(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");
                    await RunMysqlQueryAsync(mysqlExe, port, user, pass, logDb,
                        $"INSERT IGNORE INTO `{SqlLogTable}` (`db_name`, `sql_file`, `sha1`) VALUES ('{Esc(item.Database)}','{Esc(item.RelPath.Replace('\\', '/'))}','{item.Sha1}')").ConfigureAwait(false);
                }
            }
            try { File.Delete(pendingFile); } catch { }
            info("待办 SQL 补导全部成功，已清除待办标记。");
        }
        catch (Exception ex)
        {
            warn("待办 SQL 补导异常（不阻断开服）：" + ShortErr(ex.Message));
        }
    }

    /// <summary>原版 modules.cjs keepRotationOff：仅对「存在但缺 CoA.RotationAssist.Enable 键」的配置文件补写 0，绝不改玩家已设的值。</summary>
    public static void KeepRotationOff(string serverRoot, string exePath, Action<string> info)
    {
        try
        {
            if (!FileContainsAscii(exePath, RotationKey)) return;
            var candidates = new[]
            {
                Path.Combine(serverRoot, "Settings", "coa.conf.template"),
                Path.Combine(serverRoot, "CoA-Bots", "Core", "configs", "modules", "coa.conf"),
                Path.Combine(serverRoot, "configs", "modules", "coa.conf"),
                Path.Combine(serverRoot, "Core", "configs", "modules", "coa.conf"),
            };
            var keyRe = new Regex(@"^[ \t]*" + Regex.Escape(RotationKey) + @"[ \t]*=", RegexOptions.Multiline);
            foreach (var file in candidates)
            {
                if (!File.Exists(file)) continue;
                var text = File.ReadAllText(file, Encoding.UTF8);
                if (keyRe.IsMatch(text)) continue;
                var addition = Environment.NewLine + "# 开服默认关闭轮换助手（与原版启动器一致，可手动改为 1 开启）" + Environment.NewLine + RotationKey + " = 0" + Environment.NewLine;
                File.WriteAllText(file, text.TrimEnd('\r', '\n') + addition, new UTF8Encoding(false));
                info("已在 " + Path.GetFileName(file) + " 补入默认关闭的 " + RotationKey + " = 0（未改动任何已设置的值）");
            }
        }
        catch (Exception ex) { info("轮换助手缺省检查跳过：" + ex.Message); }
    }

    /// <summary>原版 repack-tweaks.cjs quietPlayerLogger：缺少 Logger.entities.player 时插入 Logger.entities.player=1,Console Server。</summary>
    public static void QuietPlayerLogger(string serverRoot, Action<string> info)
    {
        try
        {
            var targets = new[]
            {
                Path.Combine(serverRoot, "Settings", "worldserver.conf.template"),
                Path.Combine(serverRoot, "configs", "worldserver.conf"),
            };
            var keyRe = new Regex(@"^[ \t]*Logger\.entities\.player[ \t]*=", RegexOptions.Multiline);
            const string line = "Logger.entities.player=1,Console Server";
            foreach (var file in targets)
            {
                if (!File.Exists(file)) continue;
                var text = File.ReadAllText(file, Encoding.UTF8);
                if (keyRe.IsMatch(text)) continue;
                var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
                var insertAt = lines.FindLastIndex(l => Regex.IsMatch(l, @"^[ \t]*Logger\.diff\b"));
                if (insertAt < 0) insertAt = lines.FindLastIndex(l => Regex.IsMatch(l, @"^[ \t]*Logger\."));
                lines.Insert(insertAt + 1, line);
                File.WriteAllText(file, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
            }
        }
        catch (Exception ex) { info("日志降噪检查跳过：" + ex.Message); }
    }

    private static bool FileContainsAscii(string path, string needle)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var target = Encoding.ASCII.GetBytes(needle);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
            var buf = new byte[(1 << 20) + target.Length];
            int tail = 0, read;
            while ((read = fs.Read(buf, tail, 1 << 20)) > 0)
            {
                if (buf.AsSpan(0, tail + read).IndexOf(target) >= 0) return true;
                tail = Math.Min(target.Length - 1, tail + read);
                if (tail > 0) Buffer.BlockCopy(buf, (1 << 20) + read - tail, buf, 0, tail);
            }
        }
        catch { }
        return false;
    }

    //By leewheel 20261227 改 ArgumentList 传参（密码含引号/空格也安全）并在超时时杀掉 mysql.exe 子进程，杜绝超时孤儿残留
    private static List<string> BaseMysqlArgs(int port, string user, string pass)
    {
        return new List<string>
        {
            "--protocol=TCP", "-h", "127.0.0.1", "-P", port.ToString(), "-u", user ?? "", "--password=" + (pass ?? ""),
            "--connect-timeout=10", "--default-character-set=utf8mb4",
        };
    }

    private static async Task<(bool ok, string err)> RunMysqlSqlAsync(string mysqlExe, int port, string user, string pass, string db, string sql, TimeSpan timeout)
    {
        var args = BaseMysqlArgs(port, user, pass);
        args.Add("--max_allowed_packet=1024M");
        args.Add("--batch");
        if (!string.IsNullOrEmpty(db)) args.Add("--database=" + db);
        return await RunMysqlProcessAsync(mysqlExe, args, sql, timeout).ConfigureAwait(false);
    }

    private static async Task<(bool ok, string output)> RunMysqlQueryAsync(string mysqlExe, int port, string user, string pass, string db, string query)
    {
        var args = BaseMysqlArgs(port, user, pass);
        args.Add("--batch"); args.Add("--raw"); args.Add("--skip-column-names");
        if (!string.IsNullOrEmpty(db)) args.Add("--database=" + db);
        args.Add("-e"); args.Add(query);
        var (ok, errOrOut) = await RunMysqlProcessAsync(mysqlExe, args, null, TimeSpan.FromSeconds(60), captureStdout: true).ConfigureAwait(false);
        return (ok, errOrOut);
    }

    private static async Task<(bool ok, string text)> RunMysqlProcessAsync(string exe, List<string> args, string stdinSql, TimeSpan timeout, bool captureStdout = false)
    {
        if (!File.Exists(exe)) return (false, $"找不到 mysql 客户端：{exe}");
        using var cts = new CancellationTokenSource(timeout);
        Process p = null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = stdinSql != null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (stdinSql != null) psi.StandardInputEncoding = new UTF8Encoding(false);
            p = new Process { StartInfo = psi };
            p.Start();
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            if (stdinSql != null)
            {
                try { await p.StandardInput.WriteAsync(stdinSql.AsMemory(), cts.Token).ConfigureAwait(false); }
                catch (Exception) { try { p.StandardInput.Close(); } catch { } }
                try { p.StandardInput.Close(); } catch { }
            }
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var outText = await stdoutTask.ConfigureAwait(false);
            var errText = await stderrTask.ConfigureAwait(false);
            return p.ExitCode == 0 ? (true, captureStdout ? outText : "") : (false, ShortErr(errText.Length > 0 ? errText : outText));
        }
        catch (OperationCanceledException)
        {
            try { if (p != null && !p.HasExited) p.Kill(true); } catch { }
            return (false, $"mysql 客户端执行超时（{timeout.TotalSeconds:F0} 秒）");
        }
        catch (Exception ex)
        {
            try { if (p != null && !p.HasExited) p.Kill(true); } catch { }
            return (false, ShortErr(ex.Message));
        }
        finally { try { p?.Dispose(); } catch { } }
    }
    //End By leewheel

    private static string FileSha1(string file)
    {
        using var sha1 = SHA1.Create();
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(sha1.ComputeHash(fs)).ToUpperInvariant();
    }

    private static string ShortErr(string err)
    {
        var firstLines = string.Join(" | ", (err ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Take(4));
        return firstLines.Length > 400 ? firstLines.Substring(0, 400) : firstLines;
    }

    //By leewheel 20261224 数字优先自然排序（与原版 naturalCompare 一致：rev_10 排在 rev_2 之后，2_xxx 排在 10_xxx 之前）
    private sealed class NaturalPathComparer : IComparer<string>
    {
        private static readonly Regex Chunks = new(@"(\d+)", RegexOptions.Compiled);
        public int Compare(string x, string y)
        {
            var a = Chunks.Split(x ?? "");
            var b = Chunks.Split(y ?? "");
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] == b[i]) continue;
                if (long.TryParse(a[i], out var na) && long.TryParse(b[i], out var nb))
                {
                    if (na != nb) return na.CompareTo(nb);
                    continue;
                }
                return string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
            }
            return a.Length.CompareTo(b.Length);
        }
    }
    //End By leewheel
}
