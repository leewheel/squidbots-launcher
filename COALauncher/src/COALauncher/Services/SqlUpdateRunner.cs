//By leewheel 20261227 更新包数据库脚本（SQL）导入与表结构核对：
//  严格对齐原版 Electron 启动器 release-update.cjs 的 importSqlTree / importSqlFile 与 db-schema.cjs：
//   · server\SQL\<库名>\**\*.sql 按「数字优先自然排序」全部导入（78_ 必须在 100_ 之前），根目录散落 .sql 导进默认世界库；
//   · 包里有 acore_characters_<变体> 目录时只导同名库，不把主角色库目录重复灌到变体库；
//   · 主库（world/auth/characters）不存在不自动建库直接中止；未启用的变体/国度库不存在只跳过并记警告（12-28 玩家机器无 living 库实弹）；任何脚本失败立即停导；
//   · 用与原版同一张 acore_world.coa_launcher_sql_log（db_name + sql_file 相对库目录路径 + sha1）跳过已导入脚本，
//     内容改过哈希变了才重跑；每次结果写 <服务端>\configs\sql-import.dont-delete.log（所有旧位置自动迁移）；
//   · 包里有 dbcheck/*.json 清单时核对表与字段：本包 SQL 负责建的缺了算硬失败，其余缺失只记报告警告。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class SqlConnectionInfo
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";
    public string Db { get; set; } = "";
}

public sealed class SqlSession
{
    public string ServerRoot { get; set; } = "";
    public string MysqlExe { get; set; } = "";
    public int Port { get; set; }
    public SqlConnectionInfo World { get; set; }
    public SqlConnectionInfo Auth { get; set; }
    public SqlConnectionInfo Characters { get; set; }
    public SqlConnectionInfo Probe => World ?? Auth ?? Characters;

    public SqlConnectionInfo ForDatabase(string database)
    {
        if (Regex.IsMatch(database ?? "", "auth", RegexOptions.IgnoreCase))
            return Auth ?? World ?? Characters;
        if (Regex.IsMatch(database ?? "", "characters", RegexOptions.IgnoreCase))
            return Characters ?? World ?? Auth;
        return World ?? Auth ?? Characters;
    }
}

public sealed class SqlPlanItem
{
    public string Database { get; set; } = "";       // 目标库名；"" = 根目录散落脚本，走连接默认库
    public string RelFile { get; set; } = "";        // 相对该库目录的路径（/ 分隔），与原版 coa_launcher_sql_log 一致
    public string FullPath { get; set; } = "";
    public string Sha1 { get; set; } = "";
    public SqlConnectionInfo Conn { get; set; }
    public string Label => string.IsNullOrEmpty(Database) ? RelFile : Database + "/" + RelFile;
    public string LogKey => $"{(Database ?? "").ToLowerInvariant()}|{(RelFile ?? "").Replace('\\', '/').ToLowerInvariant()}|{(Sha1 ?? "").ToUpperInvariant()}";
}

public sealed class SqlImportResult
{
    public int PlannedTotal { get; set; }            // 包内计划脚本总数（含已导入跳过的）
    public int SkippedCount { get; set; }            // 已在 coa_launcher_sql_log 里、本次跳过的数量
    public int AppliedCount { get; set; }            // 本次实际执行成功的数量
    public string LogFile { get; set; } = "";
    public string DbCheckSummary { get; set; } = "";
    public List<string> Warnings { get; } = new();

    public string SummaryText
    {
        get
        {
            var parts = new List<string>();
            if (PlannedTotal > 0 || SkippedCount > 0)
                parts.Add(SkippedCount > 0
                    ? $"数据脚本：新导入 {AppliedCount} 个，跳过已导入 {SkippedCount} 个（共 {PlannedTotal} 个目标项）"
                    : $"数据脚本：已导入 {AppliedCount} 个（共 {PlannedTotal} 个目标项）");
            else if (AppliedCount > 0)
                parts.Add($"数据脚本：已导入 {AppliedCount} 个");
            if (!string.IsNullOrEmpty(DbCheckSummary)) parts.Add(DbCheckSummary);
            return parts.Count > 0 ? string.Join("；", parts) : "";
        }
    }
}

// 与原版 db-schema.cjs 的 createdTables 对应：按导入顺序记录本包最后动作是 CREATE 还是 DROP，以及 ADD COLUMN 清单
internal sealed class DbCreatedSpec
{
    public HashSet<string> CreatedTables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DroppedTables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<string>> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class SchemaReport
{
    public int Databases;
    public int Tables;
    public int Columns;
    public int MissingTables;
    public int MissingColumns;
    public List<string> Problems { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Details { get; } = new();
    public string ManifestName = "";
}

public sealed class SqlUpdateRunner
{
    private static readonly Regex DbNameRe = new("^[A-Za-z0-9_]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex OptionalTableRe = new("^(bak_|backup_|zz_|tmp_)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const string SqlLogTable = "coa_launcher_sql_log";
    private const int SqlLogBatch = 20;

    private static readonly Regex CreateTableRe = new(@"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?`?([A-Za-z0-9_]+)`?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DropTableRe = new(@"DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?`?([A-Za-z0-9_]+)`?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AddColumnRe = new(@"ALTER\s+TABLE\s+`?([A-Za-z0-9_]+)`?\s+ADD\s+(?:COLUMN\s+)?`?([A-Za-z0-9_]+)`?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string _serverRoot;
    private readonly string _launcherRoot;
    private readonly AppLog _log;
    private readonly ServerControl _serverControl;
    private readonly int _portHint;

    public SqlUpdateRunner(string serverRoot, string launcherRoot, AppLog log, ServerControl serverControl = null, int portHint = 0)
    {
        _serverRoot = serverRoot;
        _launcherRoot = launcherRoot;
        _log = log;
        _serverControl = serverControl;
        _portHint = portHint;
    }

    public string SqlLogFile => UpdateService.ResolveRecordFile(UpdateService.RecordDir(_launcherRoot, _serverRoot),
        UpdateService.SqlImportRecordName, "sql-import.log");

    // ---------------------------------------------------------------- 目录定位（大小写不敏感）

    public static string FindChildDir(string parent, params string[] names)
    {
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return null;
        foreach (var name in names)
        {
            var direct = Path.Combine(parent, name);
            if (Directory.Exists(direct)) return direct;
        }
        var lower = names.Select(n => n.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(parent))
            if (lower.Contains(Path.GetFileName(dir).ToLowerInvariant())) return dir;
        return null;
    }

    /// <summary>在更新包解压目录里定位 SQL 根：优先 server\SQL，其次顶层 SQL / 内容根下的 SQL。</summary>
    public static string LocatePackageSqlRoot(string tempRoot, string serverRootInPack)
    {
        if (serverRootInPack != null)
        {
            var inner = FindChildDir(serverRootInPack, "SQL");
            if (inner != null) return inner;
        }
        if (!string.IsNullOrEmpty(tempRoot))
        {
            var top = FindChildDir(tempRoot, "SQL");
            if (top != null) return top;
            foreach (var sub in Directory.EnumerateDirectories(tempRoot))
            {
                var subSql = FindChildDir(sub, "SQL") ?? FindChildDir(Path.Combine(sub, "server"), "SQL");
                if (subSql != null) return subSql;
            }
        }
        return null;
    }

    public static bool HasSqlScripts(string sqlRoot)
    {
        if (string.IsNullOrEmpty(sqlRoot) || !Directory.Exists(sqlRoot)) return false;
        try { return Directory.EnumerateFiles(sqlRoot, "*.sql", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }

    public static bool HasSchemaManifest(params string[] roots)
    {
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            foreach (var dirName in new[] { "dbcheck", "db-check", "db-schema", "schema" })
            {
                var dir = FindChildDir(root, dirName, dirName.ToUpperInvariant());
                if (dir == null) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    if (TryReadManifest(file) != null) return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- 端口与连接串

    public int ResolveMysqlPort()
    {
        try
        {
            var ini = Path.Combine(_serverRoot, "my.ini");
            if (File.Exists(ini))
            {
                var text = File.ReadAllText(ini, Encoding.UTF8);
                var sec = Regex.Match(text, @"\[mysqld\]([^\[]*)", RegexOptions.IgnoreCase);
                if (sec.Success)
                {
                    var m = Regex.Match(sec.Groups[1].Value, @"^[ \t]*port[ \t]*=[ \t]*(\d{1,5})", RegexOptions.Multiline);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var p) && p > 0 && p <= 65535) return p;
                }
            }
        }
        catch { }
        return _portHint > 0 ? _portHint : 3396;
    }

    private static SqlConnectionInfo ReadConfConn(string serverRoot, string key, string fallbackDb, int port)
    {
        var fallback = new SqlConnectionInfo { Host = "127.0.0.1", Port = port, User = "", Pass = "", Db = fallbackDb };
        try
        {
            var conf = Path.Combine(serverRoot, "configs", "worldserver.conf");
            if (!File.Exists(conf)) return fallback;
            foreach (var rawLine in File.ReadLines(conf, Encoding.UTF8))
            {
                var line = rawLine.TrimStart();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var m = Regex.Match(line, $@"^{Regex.Escape(key)}[ \t]*=[ \t]*(?:""([^""]+)""|([^\r\n#]+))", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                var parts = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim().Split(';');
                if (parts.Length < 5) return fallback;
                var db = parts[4].Trim();
                var host = parts[0].Trim();
                if (string.IsNullOrEmpty(host) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1";
                return new SqlConnectionInfo
                {
                    Host = host,
                    Port = port, // 端口一律以 Server\my.ini 为准（老大定规，与原版一致）
                    User = parts[2].Trim(),
                    Pass = parts[3].Trim(),
                    Db = DbNameRe.IsMatch(db) ? db : fallbackDb,
                };
            }
        }
        catch { }
        return fallback;
    }

    private (string user, string pass) ReadAdminCredentials()
    {
        try
        {
            var ini = Path.Combine(_serverRoot, "mysql", "admin-client.ini");
            if (!File.Exists(ini)) return ("", "");
            string user = "", pass = "";
            foreach (var raw in File.ReadLines(ini))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('[')) continue;
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var k = line[..idx].Trim().ToLowerInvariant();
                var v = line[(idx + 1)..].Trim();
                // ini 里含 # 的密码需用引号包住：优先取成对引号内容，无引号时剥掉行内 # 注释
                if (v.Length >= 2 && v.StartsWith('"') && v.EndsWith('"')) v = v[1..^1];
                else
                {
                    var hashIdx = v.IndexOf(" #", StringComparison.Ordinal);
                    if (hashIdx >= 0) v = v[..hashIdx].TrimEnd();
                    if (v.Length >= 2 && v.StartsWith('\'') && v.EndsWith('\'')) v = v[1..^1];
                }
                if (k == "user") user = v;
                else if (k == "password") pass = v;
            }
            return (user, pass);
        }
        catch { return ("", ""); }
    }

    // ---------------------------------------------------------------- 基础执行（mysql.exe 直连）

    private async Task<(bool ok, string stdout, string err)> QueryAsync(SqlConnectionInfo conn, string sql,
        int timeoutMs = 60000, bool useDatabase = true, CancellationToken token = default)
    {
        var mysqlExe = Path.Combine(_serverRoot, "mysql", "bin", "mysql.exe");
        if (!File.Exists(mysqlExe)) return (false, "", $"找不到 mysql 客户端：{mysqlExe}");
        var args = new List<string>
        {
            "--protocol=TCP", "-h", string.IsNullOrWhiteSpace(conn.Host) ? "127.0.0.1" : conn.Host,
            "-P", conn.Port.ToString(CultureInfo.InvariantCulture), "-u", conn.User, "--password=" + (conn.Pass ?? ""),
            "--connect-timeout=5", "--default-character-set=utf8mb4", "-N", "-B",
        };
        if (useDatabase && !string.IsNullOrEmpty(conn.Db) && DbNameRe.IsMatch(conn.Db))
            args.Add("--database=" + conn.Db);
        args.Add("-e");
        args.Add(sql);

        var psi = new ProcessStartInfo(mysqlExe)
        {
            WorkingDirectory = _serverRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return await RunProcessAsync(psi, null, TimeSpan.FromMilliseconds(timeoutMs), token).ConfigureAwait(false);
    }

    // stdinSql 传 null 表示不用 stdin；传文件路径表示把文件原始字节直接流进 mysql stdin（与原版 createReadStream().pipe 一致）
    private static async Task<(bool ok, string stdout, string err)> RunProcessAsync(ProcessStartInfo psi,
        string stdinFile, TimeSpan timeout, CancellationToken userToken)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(userToken, timeoutCts.Token);
        using var p = new Process { StartInfo = psi };
        p.Start();

        var stdoutTask = Task.Run(async () => await p.StandardOutput.ReadToEndAsync().ConfigureAwait(false), CancellationToken.None);
        var stderrTask = Task.Run(async () => await p.StandardError.ReadToEndAsync().ConfigureAwait(false), CancellationToken.None);
        var killRegistration = linkedCts.Token.Register(() =>
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
        });

        string writeErr = null;
        try
        {
            if (stdinFile != null)
            {
                try
                {
                    await using var fs = new FileStream(stdinFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, true);
                    await fs.CopyToAsync(p.StandardInput.BaseStream, 65536, linkedCts.Token).ConfigureAwait(false);
                    p.StandardInput.Close();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // mysql 遇错即停会提前关掉 stdin 触发管道断开，真实错误以退出码与 stderr 为准
                    writeErr = ex.Message;
                    try { p.StandardInput.Close(); } catch { }
                }
            }
            await p.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
            throw;
        }
        catch (OperationCanceledException)
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
            return (false, "", $"mysql 客户端执行超过 {timeout.TotalSeconds:0} 秒未完成，已终止进程");
        }
        finally
        {
            killRegistration.Dispose();
        }

        var outText = await stdoutTask.ConfigureAwait(false);
        var errText = await stderrTask.ConfigureAwait(false);
        var lines = (errText ?? "").Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.Contains("Using a password", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var errSummary = lines.Count > 0 ? string.Join(" | ", lines.TakeLast(2)) : "";
        if (errSummary.Length > 500) errSummary = errSummary[..500];
        if (p.ExitCode == 0) return (true, outText, "");
        return (false, outText, string.IsNullOrEmpty(errSummary) ? (writeErr ?? $"mysql exit {p.ExitCode}") : errSummary);
    }

    private async Task<(bool ok, string user, string pass, string err)> TryCredentialsAsync(IEnumerable<(string user, string pass)> candidates,
        int port, int timeoutMs, CancellationToken token)
    {
        string lastErr = "没有可用的数据库账号";
        foreach (var (user, pass) in candidates)
        {
            if (string.IsNullOrWhiteSpace(user)) continue;
            token.ThrowIfCancellationRequested();
            var probe = new SqlConnectionInfo { Host = "127.0.0.1", Port = port, User = user, Pass = pass, Db = "" };
            var r = await QueryAsync(probe, "SELECT 1", timeoutMs, false, token).ConfigureAwait(false);
            if (r.ok && r.stdout.Trim().StartsWith("1", StringComparison.Ordinal)) return (true, user, pass, "");
            lastErr = r.err;
        }
        return (false, "", "", lastErr);
    }

    // ---------------------------------------------------------------- 准备数据库（必要时自动拉起 MySQL）

    public async Task<SqlSession> PrepareDatabaseAsync(Action<string> report, CancellationToken token)
    {
        var port = ResolveMysqlPort();
        var mysqlExe = Path.Combine(_serverRoot, "mysql", "bin", "mysql.exe");
        if (!File.Exists(mysqlExe))
            throw new InvalidOperationException($"服务端目录里没有 mysql\\bin\\mysql.exe（{mysqlExe}），整合包不完整，无法导入数据脚本。更新中止。");

        var world = ReadConfConn(_serverRoot, "WorldDatabaseInfo", "acore_world", port);
        var auth = ReadConfConn(_serverRoot, "LoginDatabaseInfo", "acore_auth", port);
        var chars = ReadConfConn(_serverRoot, "CharacterDatabaseInfo", "acore_characters", port);
        var admin = ReadAdminCredentials();

        var creds = new List<(string user, string pass)>();
        void AddCred(string u, string p)
        {
            if (!string.IsNullOrWhiteSpace(u) && !creds.Any(c => c.user == u && c.pass == (p ?? ""))) creds.Add((u, p ?? ""));
        }
        AddCred(world.User, world.Pass);
        AddCred(auth.User, auth.Pass);
        AddCred(chars.User, chars.Pass);
        AddCred(admin.user, admin.pass);
        AddCred("acore", "acore");

        var probe = await TryCredentialsAsync(creds, port, 8000, token).ConfigureAwait(false);
        if (!probe.ok)
        {
            // 端口已被占用但连不上：可能是 MySQL 还在初始化，先等 30 秒；仍不行绝不重复起第二个 mysqld
            if (await PortUtil.IsOpenAsync(port, 500).ConfigureAwait(false))
            {
                report?.Invoke($"数据库端口 {port} 已监听但尚未应答 SELECT 1，等待其完成初始化…");
                var end = DateTime.UtcNow.AddSeconds(30);
                while (!probe.ok && DateTime.UtcNow < end)
                {
                    await Task.Delay(1500, token).ConfigureAwait(false);
                    probe = await TryCredentialsAsync(creds, port, 8000, token).ConfigureAwait(false);
                }
                if (!probe.ok)
                    throw new InvalidOperationException($"端口 {port} 已有程序监听，但用 worldserver.conf 与 mysql\\admin-client.ini 的账号都连不上（{probe.err}）。请确认这不是别的整合包占用了端口。更新中止（文件未改动）。");
            }
            else
            {
                report?.Invoke($"正在启动整合包自带 MySQL（{Path.Combine(_serverRoot, "mysql", "bin", "mysqld.exe")}，端口 {port}）…");
                string startError = "";
                try
                {
                    if (_serverControl != null) await _serverControl.StartAsync("mysql").ConfigureAwait(false);
                    else startError = "启动器未提供数据库控制对象";
                }
                catch (Exception ex) { startError = ex.Message; }

                var deadline = DateTime.UtcNow.AddSeconds(150);
                var lastReport = DateTime.MinValue;
                while (!probe.ok && DateTime.UtcNow < deadline)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(1500, token).ConfigureAwait(false);
                    probe = await TryCredentialsAsync(creds, port, 8000, token).ConfigureAwait(false);
                    if (!probe.ok && (DateTime.UtcNow - lastReport).TotalSeconds >= 10)
                    {
                        lastReport = DateTime.UtcNow;
                        report?.Invoke($"正在等待数据库就绪（端口 {port}）…");
                    }
                }
                if (!probe.ok)
                {
                    var detail = !string.IsNullOrWhiteSpace(startError) ? $"数据库启动失败：{startError}" : $"连不上数据库端口 {port}：{probe.err}";
                    throw new InvalidOperationException($"{detail}。可手动运行 Server\\1.MySQL.bat 起库后再更新。更新中止（文件未提交、数据库未写入）。");
                }
            }
        }

        // 每条连接先验证自己的账号密码能否登录（不指定默认库避免库不存在误判）；不能用才换成已验证通过的账号
        async Task<SqlConnectionInfo> EnsureCredAsync(SqlConnectionInfo source)
        {
            if (!string.IsNullOrWhiteSpace(source.User))
            {
                var test = await QueryAsync(new SqlConnectionInfo { Host = source.Host, Port = source.Port, User = source.User, Pass = source.Pass },
                    "SELECT 1", 10000, false, token).ConfigureAwait(false);
                if (test.ok) return source;
            }
            // 原账号登录失败：强制换成已验证通过的账号密码，只保留原来的库名与端口
            return new SqlConnectionInfo { Host = source.Host, Port = source.Port, User = probe.user, Pass = probe.pass, Db = source.Db };
        }

        var session = new SqlSession
        {
            ServerRoot = _serverRoot,
            MysqlExe = mysqlExe,
            Port = port,
            World = await EnsureCredAsync(world).ConfigureAwait(false),
            Auth = await EnsureCredAsync(auth).ConfigureAwait(false),
            Characters = await EnsureCredAsync(chars).ConfigureAwait(false),
        };

        // 校验这个 MySQL 确实是当前服务端自己的数据目录，避免把 SQL 灌进别的整合包
        var datadirRes = await QueryAsync(new SqlConnectionInfo { Port = port, User = probe.user, Pass = probe.pass, Host = "127.0.0.1" },
            "SELECT @@datadir", 15000, false, token).ConfigureAwait(false);
        if (datadirRes.ok && !string.IsNullOrWhiteSpace(datadirRes.stdout))
        {
            var actualDir = NormalizeDir(datadirRes.stdout.Trim());
            var mineIni = ReadDataDirFromIni(port);
            if (mineIni != null && !string.Equals(actualDir, mineIni, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"端口 {port} 上应答的 MySQL 数据目录是 {datadirRes.stdout.Trim()}，不属于当前服务端（本包目录应为 {mineIni}）。为防止把更新 SQL 灌进别的库，已中止更新。");
            }
        }

        report?.Invoke($"数据库已就绪（127.0.0.1:{port}，账号 {probe.user}）");
        _log.Info($"更新 SQL 阶段数据库就绪：端口 {port}，账号 {probe.user}");
        return session;
    }

    private static SqlConnectionInfo WithCredentials(SqlConnectionInfo source, string user, string pass) => new()
    {
        Host = source.Host, Port = source.Port, User = source.User.Length > 0 ? source.User : user,
        Pass = source.User.Length > 0 ? source.Pass : pass, Db = source.Db,
    };

    private string NormalizeDir(string path)
    {
        try { return Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar)).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return (path ?? "").Replace('/', '\\').TrimEnd('\\'); }
    }

    private string ReadDataDirFromIni(int port)
    {
        // my.ini 没写 datadir 时，mysqld 默认数据目录为 mysql\data
        try
        {
            var ini = Path.Combine(_serverRoot, "my.ini");
            if (File.Exists(ini))
            {
                var text = File.ReadAllText(ini, Encoding.UTF8);
                var sec = Regex.Match(text, @"\[mysqld\]([^\[]*)", RegexOptions.IgnoreCase);
                if (sec.Success)
                {
                    var m = Regex.Match(sec.Groups[1].Value, @"^[ \t]*datadir[ \t]*=[ \t]*(.+)$", RegexOptions.Multiline);
                    if (m.Success)
                    {
                        var raw = m.Groups[1].Value.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
                        if (!Path.IsPathRooted(raw)) raw = Path.Combine(_serverRoot, "mysql", raw);
                        return NormalizeDir(raw);
                    }
                }
            }
        }
        catch { }
        return NormalizeDir(Path.Combine(_serverRoot, "mysql", "data"));
    }

    // ---------------------------------------------------------------- 导入计划（与原版 importSqlTree 对齐）

    private sealed class PlanBundle
    {
        public List<SqlPlanItem> All = new();           // 全部目标计划项（含展开到变体库的项）
        public int PlannedDistinctCount;                // 过滤前条目数（展开后总数，与原版 plan.length 一致）
        public List<SqlPlanItem> Todo = new();
        public int SkippedCount;
        public bool LogReady;
        public SqlConnectionInfo LogConn;
    }

    private async Task<PlanBundle> BuildPlanAsync(SqlSession session, string sqlRoot, Action<string> report,
        List<string> warnings, CancellationToken token)
    {
        var bundle = new PlanBundle();
        var databaseDirs = Directory.EnumerateDirectories(sqlRoot).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
        var looseFiles = Directory.EnumerateFiles(sqlRoot, "*.sql", SearchOption.TopDirectoryOnly)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();

        var dbNames = databaseDirs.Select(Path.GetFileName).ToList();
        bool HasVariantDir(string name) => dbNames.Any(other => other.Length > name.Length
            && other.StartsWith(name, StringComparison.OrdinalIgnoreCase) && other[name.Length] == '_');

        var all = new List<SqlPlanItem>();
        //By leewheel 20261228 主库集合：只有主库不存在才中止；普通玩家机器没建 acore_characters_living 等国库库时必须跳过而不是整包失败
        var coreDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "acore_world", "acore_auth", "acore_characters" };
        foreach (var d in new[] { session.World?.Db, session.Auth?.Db, session.Characters?.Db })
            if (!string.IsNullOrWhiteSpace(d)) coreDbs.Add(d.Trim());
        var skippedMissingDbFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        //End By leewheel
        //By leewheel 20261227：一次性查出当前可见的全部库名缓存（失败重试 3 次，报真实错误），不再对每个目标库单独起 mysql 子进程；
        //  旧逻辑把子进程偶发失败/超时也误报成“目标数据库不存在”，让更新在跑完 20 分钟 MPQ 后才中止。
        HashSet<string> existingSchemas = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var schemaRes = await QueryAsync(session.Probe, "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA",
                60000, false, token).ConfigureAwait(false);
            if (schemaRes.ok)
            {
                existingSchemas = new HashSet<string>(
                    schemaRes.stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()),
                    StringComparer.OrdinalIgnoreCase);
                break;
            }
            if (attempt < 3)
            {
                warnings.Add($"第 {attempt} 次查询数据库列表失败（{schemaRes.err}），2 秒后重试");
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidOperationException($"查询数据库列表失败（已重试 3 次）：{schemaRes.err}。请检查 MySQL 连接状态后重试（这是查询失败，并非库不存在）。");
            }
        }
        //End By leewheel
        foreach (var dir in databaseDirs)
        {
            var database = Path.GetFileName(dir);
            if (!DbNameRe.IsMatch(database))
                throw new InvalidOperationException($"SQL 目录名不是合法库名：{database}（补丁包结构错误，更新中止）。");
            var conn = session.ForDatabase(database) ?? session.Probe;
            var targets = new List<string> { database };

            if (!HasVariantDir(database))
            {
                var family = Regex.Replace(database, @"_(auth|characters|world)$", "", RegexOptions.IgnoreCase);
                if (!string.IsNullOrEmpty(family))
                {
                    var safeFamily = family.Replace("\\", "\\\\").Replace("_", "\\_").Replace("'", "''");
                    var siblingsRes = await QueryAsync(conn, $"SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME LIKE '{safeFamily}\\_%'", 60000, false, token).ConfigureAwait(false);
                    if (siblingsRes.ok)
                    {
                        foreach (var sib in siblingsRes.stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                                     .Select(s => s.Trim()).Where(s => s.Length > 0).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                        {
                            if (!sib.StartsWith(database, StringComparison.OrdinalIgnoreCase)) continue;
                            if (sib.Equals(database, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!targets.Any(t => t.Equals(sib, StringComparison.OrdinalIgnoreCase))) targets.Add(sib);
                        }
                    }
                }
            }

            var files = Directory.EnumerateFiles(dir, "*.sql", SearchOption.AllDirectories)
                .Select(f => new { Full = f, Rel = Path.GetRelativePath(dir, f).Replace('\\', '/') })
                .OrderBy(x => x.Rel, NaturalComparer.Instance).ToList();

            foreach (var target in targets)
            {
                //By leewheel 20261227：用缓存的全量库名集合判断存在性；兄弟库若已不在列表中只跳过并记提示，不再误报中止整包
                if (!existingSchemas.Contains(target))
                {
                    //By leewheel 20261228 仅主库缺失才中止（不自动建库防导错地方）；显式目录或兄弟变体库缺失一律跳过，并把文件记入跳过集，避免下面“漏排脚本”核对误杀
                    if (coreDbs.Contains(target))
                        throw new InvalidOperationException($"主数据库 {target} 不存在（SQL 目录 {database}），不自动建库以免导错地方。请先确认数据库已正确初始化，再重新更新。");
                    warnings.Add($"目标库 {target} 在本机不存在（未启用该国度/变体），本次自动跳过其 {files.Count} 个数据脚本（SQL 目录 {database}）");
                    foreach (var sf in files) skippedMissingDbFiles.Add(Path.GetFullPath(sf.Full));
                    continue;
                    //End By leewheel
                }
                //End By leewheel

                foreach (var file in files)
                    all.Add(new SqlPlanItem { Database = target, RelFile = file.Rel, FullPath = file.Full, Conn = conn });
            }
        }

        foreach (var loose in looseFiles)
        {
            var worldConn = session.World ?? session.Probe;
            all.Add(new SqlPlanItem { Database = "", RelFile = Path.GetFileName(loose), FullPath = loose, Conn = worldConn });
        }

        // 完整性核对：SQL 目录下每一个 .sql 都必须进计划（或已明确因目标库未启用而跳过），一个都不许漏
        var plannedSet = new HashSet<string>(all.Select(i => Path.GetFullPath(i.FullPath)), StringComparer.OrdinalIgnoreCase);
        foreach (var diskFile in Directory.EnumerateFiles(sqlRoot, "*.sql", SearchOption.AllDirectories))
        {
            if (!plannedSet.Contains(Path.GetFullPath(diskFile)) && !skippedMissingDbFiles.Contains(Path.GetFullPath(diskFile)))
                throw new InvalidOperationException($"更新包里的数据脚本没被排进导入计划：{Path.GetRelativePath(sqlRoot, diskFile)}。更新中止。");
        }

        bundle.All = all;
        bundle.PlannedDistinctCount = all.Count;

        // 已导入过滤（coa_launcher_sql_log 建在默认世界库里）
        bundle.LogConn = session.World ?? session.Probe;
        var logReady = false;
        var appliedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var createSql = $"CREATE TABLE IF NOT EXISTS `{SqlLogTable}` (" +
                "`db_name` VARCHAR(64) NOT NULL," +
                "`sql_file` VARCHAR(255) NOT NULL," +
                "`sha1` CHAR(40) NOT NULL," +
                "`applied_on` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                "PRIMARY KEY (`db_name`, `sql_file`, `sha1`)" +
                ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='启动器更新包 SQL 导入记录（内容改了哈希就变，会重新导）'";
            var (okCreate, _, errCreate) = await QueryAsync(bundle.LogConn, createSql, 60000, true, token).ConfigureAwait(false);
            if (!okCreate) throw new InvalidOperationException(errCreate);
            var (okRead, outRead, errRead) = await QueryAsync(bundle.LogConn, $"SELECT db_name, sql_file, sha1 FROM `{SqlLogTable}`", 120000, true, token).ConfigureAwait(false);
            if (!okRead) throw new InvalidOperationException(errRead);
            logReady = true;
            foreach (var line in outRead.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.Split('\t');
                if (p.Length >= 3) appliedSet.Add($"{p[0].Trim().ToLowerInvariant()}|{p[1].Trim().Replace('\\', '/').ToLowerInvariant()}|{p[2].Trim().ToUpperInvariant()}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var reason = ex.Message.Split('\n')[0];
            warnings.Add($"导入记录表不可用（{reason}），本次把脚本全量跑一遍");
            report?.Invoke($"注意：导入记录表不可用（{reason}），本次全量执行脚本");
        }
        bundle.LogReady = logReady;

        var shaCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in all)
        {
            token.ThrowIfCancellationRequested();
            if (!shaCache.TryGetValue(item.FullPath, out var sha))
            {
                await using var stream = File.OpenRead(item.FullPath);
                sha = Convert.ToHexString(await SHA1.HashDataAsync(stream, token).ConfigureAwait(false)).ToUpperInvariant();
                shaCache[item.FullPath] = sha;
            }
            item.Sha1 = sha;
            if (logReady && appliedSet.Contains(item.LogKey)) bundle.SkippedCount++;
            else bundle.Todo.Add(item);
        }
        return bundle;
    }

    // ---------------------------------------------------------------- 逐条导入 + 日志

    private sealed class LogRow
    {
        public string Db, File, Sha;
    }

    private async Task FlushLogQueueAsync(SqlSession session, SqlConnectionInfo logConn, List<LogRow> queue, List<string> warnings, CancellationToken token)
    {
        if (queue.Count == 0) return;
        var batch = queue.Take(SqlLogBatch).ToList();
        queue.RemoveRange(0, batch.Count);
        static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        var values = string.Join(",", batch.Select(r => $"('{Esc(r.Db)}','{Esc(r.File)}','{Esc(r.Sha)}')"));
        var r = await QueryAsync(logConn, $"INSERT IGNORE INTO `{SqlLogTable}` (db_name, sql_file, sha1) VALUES {values}", 60000, true, token).ConfigureAwait(false);
        if (!r.ok) warnings.Add("导入记录写入失败（下次会重导这几个）：" + r.err);
    }

    private void AppendLog(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SqlLogFile));
            File.AppendAllText(SqlLogFile, text.EndsWith('\n') ? text : text + "\n", new UTF8Encoding(false));
        }
        catch { }
    }

    //By leewheel 20261228 数据库瞬时断连自愈：部分玩家装过半截 12.28 增量后 MySQL 停在异常状态，
    // 大包 2093 份脚本第一份就报 ERROR 2003 / (10048) 导致「12.27 怎样都装不上」。
    // 遇连接类错误先 SELECT 1 探活，必要时停/起本包 MySQL 后原脚本重试（幂等日志去重保证不会重复导入）。
    private static bool IsTransientMysqlConnectionError(string err) =>
        !string.IsNullOrEmpty(err) &&
        (err.IndexOf("ERROR 2003", StringComparison.OrdinalIgnoreCase) >= 0
         || err.IndexOf("ERROR 2006", StringComparison.OrdinalIgnoreCase) >= 0
         || err.IndexOf("Can't connect to MySQL", StringComparison.OrdinalIgnoreCase) >= 0
         || err.IndexOf("Lost connection to MySQL", StringComparison.OrdinalIgnoreCase) >= 0
         || err.IndexOf("(10048)", StringComparison.OrdinalIgnoreCase) >= 0
         || err.IndexOf("(10061)", StringComparison.OrdinalIgnoreCase) >= 0);

    private static string ShortError(string err) =>
        string.IsNullOrEmpty(err) ? "无详细信息" : (err.Length > 180 ? err[..180] : err);

    private async Task<bool> TryRecoverMysqlAsync(SqlSession session, Action<string> report, CancellationToken token)
    {
        var probe = await QueryAsync(session.Probe, "SELECT 1", 8000, false, token).ConfigureAwait(false);
        if (probe.ok) return true;
        if (_serverControl == null) return false;
        report?.Invoke($"数据库连接中断（{ShortError(probe.err)}），正在重启本包 MySQL 并从当前脚本续导…");
        try
        {
            await _serverControl.StopAsync("mysql").ConfigureAwait(false);
            await _serverControl.StartAsync("mysql").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"SQL 导入期间自动重启 MySQL 失败：{ex.Message}");
            return false;
        }
        for (var i = 0; i < 8; i++)
        {
            probe = await QueryAsync(session.Probe, "SELECT 1", 8000, false, token).ConfigureAwait(false);
            if (probe.ok) return true;
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
        return false;
    }

    /// <summary>执行 SQL 导入（全部成功才返回，任何失败/取消抛异常）。返回本次结果摘要。</summary>
    public async Task<SqlImportResult> ImportSqlTreeAsync(SqlSession session, string sqlRoot, string versionLabel, string originLabel,
        IProgress<(string message, double percent)> progress, double fromPct, double toPct, CancellationToken token)
    {
        if (!HasSqlScripts(sqlRoot)) return new SqlImportResult { LogFile = SqlLogFile };

        var result = new SqlImportResult { LogFile = SqlLogFile };
        progress?.Report(("正在生成数据库导入清单并检查目标库…", fromPct));
        PlanBundle bundle;
        using (var buildCts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            bundle = await BuildPlanAsync(session, sqlRoot, msg => progress?.Report((msg, fromPct)), result.Warnings, buildCts.Token).ConfigureAwait(false);
        }

        result.PlannedTotal = bundle.All.Count;
        result.SkippedCount = bundle.SkippedCount;
        result.AppliedCount = 0;

        var span = toPct - fromPct;
        if (bundle.Todo.Count == 0)
        {
            progress?.Report(($"数据脚本已是最新：跳过 {bundle.SkippedCount} 个已导入过的", toPct));
            AppendLog($"\n===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {originLabel} {versionLabel}（共 {bundle.Todo.Count} 个脚本，跳过已导入 {bundle.SkippedCount} 个） =====");
            AppendLog($"小计：0 成功 / 0 失败（本次跳过 {bundle.SkippedCount} 个已导入过的）");
            _log.Info($"数据脚本全部已导入过（跳过 {bundle.SkippedCount} 个），无需重跑。");
            return result;
        }

        var headerSb = new StringBuilder();
        headerSb.Append($"\n===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {originLabel} {versionLabel}（共 {bundle.Todo.Count} 个脚本） =====\n计划清单：");
        for (var i = 0; i < bundle.Todo.Count; i++)
            headerSb.Append($"\n  {i + 1,2}. {bundle.Todo[i].Label}");
        AppendLog(headerSb.ToString());

        progress?.Report((bundle.SkippedCount > 0
            ? $"准备导入 {bundle.Todo.Count} 个数据脚本（跳过已导入 {bundle.SkippedCount} 个）"
            : $"准备导入 {bundle.Todo.Count} 个数据脚本", fromPct + span * 0.02));

        var total = bundle.Todo.Count;
        var logQueue = new List<LogRow>();
        var startedAll = Stopwatch.StartNew();
        var done = 0;
        string failLabel = null, failReason = null;
        long failMs = 0;
        var lastProgress = DateTime.MinValue;
        var recoveries = 0;

        try
        {
            // 导入前再做一次探活：PrepareDatabaseAsync 与 BuildPlanAsync 之间若 MySQL 被外部停掉/崩溃，先自愈再开跑
            if (!await TryRecoverMysqlAsync(session, msg => progress?.Report((msg, fromPct)), token).ConfigureAwait(false))
                throw new InvalidOperationException($"数据库端口 {session.Port}（Server\\my.ini）在导入前已无法连接。请到「服务」页启动 MySQL 或运行 Server\\1.MySQL.bat，并确认该端口未被其它整合包占用后重试。");

            for (var index = 0; index < total; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = bundle.Todo[index];
                var started = Stopwatch.GetTimestamp();
                var pctStart = fromPct + span * (0.03 + 0.95 * index / total);

                if (index % 5 == 0 || (DateTime.UtcNow - lastProgress).TotalMilliseconds >= 150)
                {
                    lastProgress = DateTime.UtcNow;
                    progress?.Report(($"正在导入数据脚本 {index + 1}/{total}：{item.Label}", pctStart));
                }

                var r = await ImportSingleFileAsync(session, item, token).ConfigureAwait(false);
                if (!r.ok && IsTransientMysqlConnectionError(r.err) && recoveries < 2)
                {
                    if (await TryRecoverMysqlAsync(session, msg => progress?.Report((msg, pctStart)), token).ConfigureAwait(false))
                    {
                        recoveries++;
                        AppendLog($"  RETRY {item.Label}：数据库连接中断，已重启本包 MySQL 后重试当前脚本");
                        r = await ImportSingleFileAsync(session, item, token).ConfigureAwait(false);
                    }
                }
                var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (!r.ok)
                {
                    failLabel = item.Label;
                    failReason = r.err;
                    failMs = ms;
                    AppendLog($"  FAIL {item.Label}：{r.err}（{ms}ms）");
                    progress?.Report(($"数据脚本导入失败 {index + 1}/{total}：{item.Label}", pctStart));
                    break;
                }

                done++;
                if (bundle.LogReady)
                {
                    logQueue.Add(new LogRow { Db = item.Database ?? "", File = item.RelFile.Replace('\\', '/'), Sha = item.Sha1 });
                    if (logQueue.Count >= SqlLogBatch)
                        await FlushLogQueueAsync(session, bundle.LogConn, logQueue, result.Warnings, CancellationToken.None).ConfigureAwait(false);
                }
                AppendLog($"  OK   {item.Label}（{ms}ms）");

                if ((DateTime.UtcNow - lastProgress).TotalMilliseconds >= 120 || done == total)
                {
                    lastProgress = DateTime.UtcNow;
                    progress?.Report(($"已导入 {done}/{total}：{item.RelFile}（累计跳过 {bundle.SkippedCount} 个）",
                        fromPct + span * (0.03 + 0.95 * done / total)));
                }
            }
        }
        finally
        {
            try
            {
                while (logQueue.Count > 0)
                    await FlushLogQueueAsync(session, bundle.LogConn, logQueue, result.Warnings, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) { _log.Warn("收尾写入 SQL 导入记录失败：" + ex.Message); }
        }

        var seconds = startedAll.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        if (failLabel != null)
        {
            AppendLog($"小计：{done} 成功 / 1 失败（用时 {seconds}s）\n失败脚本：{failLabel} —— {failReason}");
            _log.Error($"数据脚本导入失败：{failLabel} —— {failReason}（已成功 {done}/{total}）");
            var hint = IsTransientMysqlConnectionError(failReason)
                ? $"\n\n数据库端口：{session.Port}（以 Server\\my.ini 为准）。若反复出现 ERROR 2003 / (10048)，请先到「服务」页停止并重启 MySQL（或运行 Server\\1.MySQL.bat），确认端口未被其它整合包/程序占用后再重试；已导入脚本会自动跳过，从失败处继续。"
                : "";
            throw new InvalidOperationException(
                $"数据脚本导入失败：{failLabel}\n原因：{failReason}\n\n本次已成功导入 {done}/{total} 份后中止，未写入「更新完成」记录。\n" +
                $"已成功的脚本已记入 {Path.GetFileName(SqlLogFile)} 对应的数据库记录表，重新安装本包或点「补导数据库 SQL」会自动跳过它们、从失败处继续。{hint}");
        }

        AppendLog($"小计：{done} 成功 / 0 失败（用时 {seconds}s）" + (bundle.SkippedCount > 0 ? $"（另跳过已导入 {bundle.SkippedCount} 个）" : ""));
        result.AppliedCount = done;
        _log.Info($"数据脚本导入完成：本次导入 {done} 个，跳过已导入 {bundle.SkippedCount} 个（用时 {seconds} 秒）。");
        foreach (var w in result.Warnings) _log.Warn("SQL 阶段提示：" + w);
        progress?.Report(($"数据脚本导入完成（本次 {done} 个" + (bundle.SkippedCount > 0 ? $"，跳过 {bundle.SkippedCount} 个" : "") + "）", toPct));
        return result;
    }

    private async Task<(bool ok, string err)> ImportSingleFileAsync(SqlSession session, SqlPlanItem item, CancellationToken token)
    {
        var psi = new ProcessStartInfo(session.MysqlExe)
        {
            WorkingDirectory = _serverRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--protocol=TCP");
        psi.ArgumentList.Add("-h"); psi.ArgumentList.Add(string.IsNullOrWhiteSpace(item.Conn.Host) ? "127.0.0.1" : item.Conn.Host);
        psi.ArgumentList.Add("-P"); psi.ArgumentList.Add(item.Conn.Port.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-u"); psi.ArgumentList.Add(item.Conn.User);
        psi.ArgumentList.Add("--password=" + (item.Conn.Pass ?? ""));
        psi.ArgumentList.Add("--connect-timeout=10");
        psi.ArgumentList.Add("--default-character-set=utf8mb4");
        psi.ArgumentList.Add("--max_allowed_packet=1024M");
        psi.ArgumentList.Add("--batch");

        var dbToUse = !string.IsNullOrEmpty(item.Database) ? item.Database : item.Conn.Db;
        if (!string.IsNullOrEmpty(dbToUse) && DbNameRe.IsMatch(dbToUse)) psi.ArgumentList.Add("--database=" + dbToUse);

        // 单个脚本最长给 30 分钟（大表 ALTER 在普通玩家电脑上较慢）；超时或取消都会杀掉 mysql.exe
        var r = await RunProcessAsync(psi, item.FullPath, TimeSpan.FromMinutes(30), token).ConfigureAwait(false);
        return (r.ok, r.err);
    }

    public void ClearPendingSqlMarkers()
    {
        foreach (var file in new[]
        {
            Path.Combine(UpdateService.RecordDir(_launcherRoot, _serverRoot), UpdateService.PendingSqlRecordName),
            Path.Combine(UpdateService.RecordDir(_launcherRoot, _serverRoot), "pending-sql.json"),
            Path.Combine(_launcherRoot, ".coa-launcher", "pending-sql.dont-delete.json"),
            Path.Combine(_launcherRoot, ".coa-launcher", "pending-sql.json"),
            Path.Combine(_serverRoot, ".coa-launcher", "pending-sql.dont-delete.json"),
            Path.Combine(_serverRoot, ".coa-launcher", "pending-sql.json"),
        })
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    // ---------------------------------------------------------------- dbcheck 表结构核对（对齐 db-schema.cjs）

    private static JsonObject TryReadManifest(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            return JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) as JsonObject;
        }
        catch { return null; }
    }

    private static (string Name, JsonObject Data, string File)? ReadManifestFrom(params string[] roots)
    {
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            foreach (var dirName in new[] { "dbcheck", "db-check", "db-schema", "schema" })
            {
                var dir = FindChildDir(root, dirName, dirName.ToUpperInvariant());
                if (dir == null) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var data = TryReadManifest(file);
                    if (data?["databases"] is JsonObject) return (Path.GetFileName(file), data, file);
                }
            }
        }
        return null;
    }

    private static Dictionary<string, DbCreatedSpec> CollectCreatedTables(string sqlRoot)
    {
        var result = new Dictionary<string, DbCreatedSpec>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(sqlRoot) || !Directory.Exists(sqlRoot)) return result;

        foreach (var dir in Directory.EnumerateDirectories(sqlRoot).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
        {
            var db = Path.GetFileName(dir);
            if (!DbNameRe.IsMatch(db)) continue;
            var spec = new DbCreatedSpec();
            var state = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // true=create, false=drop
            var files = Directory.EnumerateFiles(dir, "*.sql", SearchOption.AllDirectories)
                .Select(f => (Full: f, Rel: Path.GetRelativePath(dir, f).Replace('\\', '/')))
                .OrderBy(x => x.Rel, NaturalComparer.Instance).ToList();
            foreach (var (full, _) in files)
            {
                try
                {
                    if (new FileInfo(full).Length > 64L * 1024 * 1024) continue;
                    var text = File.ReadAllText(full, Encoding.UTF8);
                    foreach (Match m in CreateTableRe.Matches(text)) state[m.Groups[1].Value] = true;
                    foreach (Match m in DropTableRe.Matches(text)) state[m.Groups[1].Value] = false;
                    foreach (Match m in AddColumnRe.Matches(text))
                    {
                        var table = m.Groups[1].Value.ToLowerInvariant();
                        if (!spec.Columns.TryGetValue(table, out var set)) spec.Columns[table] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        set.Add(m.Groups[2].Value.ToLowerInvariant());
                    }
                }
                catch { }
            }
            foreach (var kv in state)
            {
                if (kv.Value) spec.CreatedTables.Add(kv.Key);
                else spec.DroppedTables.Add(kv.Key);
            }
            result[db] = spec;
        }
        return result;
    }

    public async Task<bool> RunDbCheckAsync(SqlSession session, string packageRoot, string sqlRoot,
        SqlImportResult importResult, IProgress<(string message, double percent)> progress, double fromPct, double toPct, CancellationToken token)
    {
        var manifest = ReadManifestFrom(packageRoot ?? "");
        if (manifest == null) return true;

        var (manifestName, data, _) = manifest.Value;
        var created = CollectCreatedTables(sqlRoot);
        var report = new SchemaReport { ManifestName = manifestName };
        var dbList = ((JsonObject)data["databases"]).ToList().OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();

        foreach (var kv in dbList)
        {
            token.ThrowIfCancellationRequested();
            var database = kv.Key;
            if (!DbNameRe.IsMatch(database)) { report.Warnings.Add($"清单里的库名不合法，已跳过：{database}"); continue; }
            if (kv.Value is not JsonObject spec || spec["tables"] is not JsonObject tablesObj) continue;
            var tableNames = tablesObj.Select(t => t.Key).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (tableNames.Count == 0) continue;
            report.Databases++;
            progress?.Report(($"正在核对数据表结构：{database}（{tableNames.Count} 张表）",
                fromPct + (toPct - fromPct) * report.Databases / Math.Max(1, dbList.Count)));

            var conn = session.ForDatabase(database) ?? session.Probe;
            var tablesRes = await QueryAsync(conn, $"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{database.Replace("'", "''")}'", 60000, false, token).ConfigureAwait(false);
            var colsRes = await QueryAsync(conn, $"SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{database.Replace("'", "''")}'", 120000, false, token).ConfigureAwait(false);
            if (!tablesRes.ok || !colsRes.ok)
            {
                report.Warnings.Add($"读不到 {database} 的表结构：{(tablesRes.ok ? colsRes.err : tablesRes.err)}");
                continue;
            }

            var actual = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in tablesRes.stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (line.Trim().Length > 0) actual[line.Trim()] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in colsRes.stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t');
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0])) continue;
                var t = parts[0].Trim();
                if (!actual.TryGetValue(t, out var set)) actual[t] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(parts[1].Trim());
            }

            created.TryGetValue(database, out var specForDb);
            var actualDbMissing = actual.Count == 0;
            if (actualDbMissing)
            {
                var hard = specForDb != null && tableNames.Any(n => specForDb.CreatedTables.Contains(n));
                var lineMsg = $"库 {database} 不存在（清单里有 {tableNames.Count} 张表）";
                if (hard) report.Problems.Add($"{lineMsg}，而本包 SQL 就是往这个库建表的");
                else report.Warnings.Add(lineMsg);
                report.MissingTables += tableNames.Count;
                continue;
            }

            foreach (var tableName in tableNames)
            {
                var spec2 = tablesObj[tableName] as JsonObject;
                var optional = false;
                try { optional = spec2?["optional"]?.GetValue<bool>() == true; } catch { }
                optional = optional || OptionalTableRe.IsMatch(tableName);
                var columns = (spec2?["columns"] as JsonArray)?.Select(c => c?.GetValue<string>() ?? "").Where(c => c.Length > 0).ToList()
                              ?? new List<string>();
                report.Tables++;

                if (!actual.TryGetValue(tableName, out var liveCols))
                {
                    if (optional) continue;
                    report.MissingTables++;
                    var byPackage = specForDb?.CreatedTables.Contains(tableName) == true;
                    var dropped = specForDb?.DroppedTables.Contains(tableName) == true;
                    var msg = $"{database}.{tableName}：表不存在" + (byPackage ? "（本包 SQL 里就有 CREATE TABLE，说明脚本没生效）" : dropped ? "（本包 SQL 按设计 DROP TABLE，不是漏导）" : "");
                    if (byPackage) report.Problems.Add(msg); else report.Warnings.Add(msg);
                    report.Details.Add(msg);
                    continue;
                }

                foreach (var col in columns)
                {
                    report.Columns++;
                    if (liveCols.Contains(col) || optional) continue;
                    report.MissingColumns++;
                    var byPackage = specForDb != null && specForDb.Columns.TryGetValue(tableName, out var cols) && cols.Contains(col.ToLowerInvariant());
                    var msg = $"{database}.{tableName}.{col}：字段不存在" + (byPackage ? "（本包 SQL 里有 ALTER TABLE ... ADD）" : "");
                    if (byPackage) report.Problems.Add(msg); else report.Warnings.Add(msg);
                    report.Details.Add(msg);
                }
            }
        }

        string reportPath = "";
        try
        {
            var dir = Path.Combine(UpdateService.RecordDir(_launcherRoot, _serverRoot), "dbcheck.dont-delete");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            reportPath = Path.Combine(dir, $"dbcheck-{stamp}.md");
            var md = new StringBuilder()
                .AppendLine("# 数据表核对报告")
                .AppendLine().AppendLine($"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}")
                .AppendLine($"清单文件：{manifestName}")
                .AppendLine($"核对范围：{report.Databases} 个库 / {report.Tables} 张表 / {report.Columns} 个字段")
                .AppendLine($"结果：缺表 {report.MissingTables} 张，缺字段 {report.MissingColumns} 个").AppendLine();
            if (report.Problems.Count > 0)
            {
                md.AppendLine($"## 必须修的（{report.Problems.Count}）").AppendLine();
                foreach (var p in report.Problems) md.AppendLine("- " + p);
                md.AppendLine();
            }
            if (report.Warnings.Count > 0)
            {
                md.AppendLine($"## 只做提示的（{report.Warnings.Count}）").AppendLine();
                foreach (var w in report.Warnings.Take(500)) md.AppendLine("- " + w);
                md.AppendLine();
            }
            if (report.Problems.Count == 0 && report.Warnings.Count == 0)
                md.AppendLine("## 结论").AppendLine().AppendLine("清单里的表与字段全部齐全，没有任何缺失。");
            await File.WriteAllTextAsync(reportPath, md.ToString(), new UTF8Encoding(false), token).ConfigureAwait(false);
        }
        catch (Exception ex) { _log.Warn("写数据表核对报告失败：" + ex.Message); }

        _log.Info($"数据表核对：{report.Databases} 个库 / {report.Tables} 张表 / {report.Columns} 个字段，缺表 {report.MissingTables}、缺字段 {report.MissingColumns}，硬问题 {report.Problems.Count}");
        if (report.Problems.Count > 0)
        {
            var list = string.Join("；", report.Problems.Take(4));
            throw new InvalidOperationException($"数据表核对没通过（本包 SQL 该建的表/字段没生效，共 {report.Problems.Count} 项）：{list}。详见 {reportPath}。更新中止");
        }

        importResult.DbCheckSummary = report.MissingTables > 0 || report.MissingColumns > 0
            ? $"数据表核对已跑（另提示缺 {report.MissingTables} 表/{report.MissingColumns} 字段，非本包所建，报告 {reportPath}）"
            : $"数据表核对通过（{report.Tables} 张表 / {report.Columns} 个字段齐全）";
        progress?.Report((importResult.DbCheckSummary, toPct));
        return true;
    }

    // 导入后修正数据库端口与关闭核心自动更新（ServerControl 可用时直接走它的完整实现）
    public async Task EnforceDbConfigAfterImportAsync()
    {
        if (_serverControl != null)
            await _serverControl.EnsureDatabaseConfigAsync().ConfigureAwait(false);
    }

    // 数字优先自然排序（与原版 naturalCompare 一致：78_ 在 100_ 前，数字段按数值比较）
    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();
        private static readonly Regex Chunks = new(@"\d+|\D+", RegexOptions.Compiled);

        public int Compare(string x, string y)
        {
            var a = Chunks.Matches(x ?? "").Select(m => m.Value).ToArray();
            var b = Chunks.Matches(y ?? "").Select(m => m.Value).ToArray();
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] == b[i]) continue;
                var xa = long.TryParse(a[i], out var na);
                var xb = long.TryParse(b[i], out var nb);
                if (xa && xb)
                {
                    if (na != nb) return na.CompareTo(nb);
                    continue;
                }
                var diff = string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
                if (diff != 0) return diff;
            }
            return a.Length.CompareTo(b.Length);
        }
    }
}
