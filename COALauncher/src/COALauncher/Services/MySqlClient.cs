using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 调用整合包自带的 mysql.exe / mysqldump.exe：数据库一律走本包客户端，绝不碰系统 MySQL
public sealed class MySqlClient
{
    private readonly string _root;
    private readonly int _port;

    public MySqlClient(string serverRoot, int port)
    {
        _root = serverRoot;
        _port = port > 0 ? port : 3396;
    }

    public string Bin(string tool) => Path.Combine(_root, "mysql", "bin", tool);

    //By leewheel 20261224 显式指定的端口必须生效：--defaults-file 要放第一个，随后的 --port 覆盖 ini 端口，避免误连 3396 发布库
    public int Port => _port;

    public List<string> Args()
    {
        var ini = Path.Combine(_root, "mysql", "admin-client.ini");
        if (File.Exists(ini)) return new List<string> { $"--defaults-file={ini}", $"--port={_port}" };
        return new List<string> { "--host=127.0.0.1", $"--port={_port}", "--user=acore", "--password=acore", "--default-character-set=utf8mb4" };
    }
    //End By leewheel

    public async Task<(int code, string stdout, string stderr)> RunAsync(string tool, IEnumerable<string> extra, int timeoutMs = 120000, Action<string> onStdout = null)
    {
        var exe = Bin(tool);
        if (!File.Exists(exe)) throw new InvalidOperationException($"整合包里缺少 {tool}：{exe}");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = _root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Args()) psi.ArgumentList.Add(a);
        foreach (var a in extra) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{tool} 启动失败。");
        var sb = new StringBuilder();
        var err = new StringBuilder();
        var outTask = Task.Run(async () =>
        {
            var buffer = new char[8192];
            while (true)
            {
                var read = await p.StandardOutput.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                var chunk = new string(buffer, 0, read);
                sb.Append(chunk);
                onStdout?.Invoke(chunk);
            }
        });
        var errTask = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true)
            {
                var read = await p.StandardError.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                err.Append(new string(buffer, 0, read));
            }
        });
        var exitTask = p.WaitForExitAsync();
        //By leewheel 20261226 ConfigureAwait(false)：MySQL 客户端子进程等待不捕获 UI 上下文，杜绝续体挤回 UI 队列
        var finished = await Task.WhenAny(exitTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (finished != exitTask)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"{tool} 超过 {timeoutMs / 1000} 秒没有结束。");
        }
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        return (p.ExitCode, sb.ToString(), err.ToString());
    }

    public async Task<List<List<string>>> QueryRowsAsync(string sql, int timeoutMs = 60000)
    {
        var (code, stdout, stderr) = await RunAsync("mysql.exe", new[] { "-N", "-B", "-e", sql }, timeoutMs).ConfigureAwait(false);
        if (code != 0) throw new InvalidOperationException(LastLine(stderr) ?? "MySQL 拒绝了这条查询。");
        var rows = new List<List<string>>();
        foreach (var line in stdout.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            rows.Add(line.Split('\t').ToList());
        }
        return rows;
    }

    public async Task<string> QueryScalarAsync(string sql, int timeoutMs = 60000)
    {
        var rows = await QueryRowsAsync(sql, timeoutMs).ConfigureAwait(false);
        return rows.Count > 0 && rows[0].Count > 0 ? rows[0][0] : "";
    }

    public async Task<string> ExecAsync(string sql, int timeoutMs = 600000)
    {
        var (code, stdout, stderr) = await RunAsync("mysql.exe", new[] { "-N", "-B", "-e", sql }, timeoutMs);
        if (code != 0) throw new InvalidOperationException(LastLine(stderr) ?? "MySQL 执行失败。");
        return stdout.Trim();
    }

    public async Task<bool> DatabaseExistsAsync(string name)
    {
        var value = await QueryScalarAsync($"SHOW DATABASES LIKE '{name}'").ConfigureAwait(false);
        return value == name;
    }

    //By leewheel 20261216 控制台 SQL 模式用：按库执行一条 SQL，结果按 TSV 返回到前 200 行
    public async Task<string> RunSqlAsync(string database, string sql, int timeoutMs = 300000)
    {
        //By leewheel 20261216 注意：RunAsync 自己会带上 Args()（--defaults-file 必须是第一个参数），
        // 这里只加本语句需要的开关，不能再塞一遍，否则 mysql 会把第二次出现的 defaults-file 当成未知变量。
        var args = new List<string>();
        args.Add("--database=" + database);
        args.Add("-N");
        args.Add("-B");
        args.Add("-e");
        args.Add(sql);
        var (code, stdout, stderr) = await RunAsync("mysql.exe", args, timeoutMs);
        if (code != 0) throw new InvalidOperationException(LastLine(stderr) ?? "MySQL 拒绝了这条语句。");
        var text = stdout.Trim();
        if (text.Length == 0) return "（执行成功，没有返回结果）";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var shown = lines.Take(200).ToList();
        var body = string.Join("\n", shown);
        return lines.Length > 200 ? body + $"\n…（共 {lines.Length} 行，只显示前 200 行）" : body;
    }

    //By leewheel 20261216 允许修改前的兜底：把整个库导出到 Server\Backups\sql\<库>.<时间>.sql
    //  mysqldump 的输出直接写文件（不做编码转换：它本来就是 UTF-8）
    public async Task<string> DumpDatabaseAsync(string database, int timeoutMs = 1800000)
    {
        var dir = Path.Combine(_root, "Backups", "sql");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{database}.{DateTime.Now:yyyyMMdd-HHmmss}.sql");
        var exe = Bin("mysqldump.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("整合包里缺少 mysqldump.exe：" + exe);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = _root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in Args()) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--single-transaction");
        psi.ArgumentList.Add("--routines");
        psi.ArgumentList.Add("--databases");
        psi.ArgumentList.Add(database);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("mysqldump 启动失败。");
        await using (var output = File.Create(file))
            await process.StandardOutput.BaseStream.CopyToAsync(output);
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            try { File.Delete(file); } catch { }
            throw new InvalidOperationException("备份数据库失败：" + (LastLine(error) ?? "mysqldump 返回 " + process.ExitCode));
        }
        var info = new FileInfo(file);
        if (info.Length < 1024) throw new InvalidOperationException($"备份文件只有 {info.Length} 字节，已中止这次修改。");
        return file;
    }

    public async Task<int> TableCountAsync(string name)
    {
        try
        {
            var value = await QueryScalarAsync($"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{name}'");
            return int.TryParse(value, out var n) ? n : 0;
        }
        catch { return 0; }
    }

    /// <summary>正在应答的 MySQL 是不是本整合包自己的（按 datadir 判定），防止把别人的库当自己的。</summary>
    public async Task<bool> IsOwnServerAsync()
    {
        try
        {
            var datadir = await QueryScalarAsync("SELECT @@datadir");
            var served = Path.GetFullPath(datadir.Trim()).TrimEnd(Path.DirectorySeparatorChar);
            var mine = Path.GetFullPath(Path.Combine(_root, "mysql", "data")).TrimEnd(Path.DirectorySeparatorChar);
            return served.Equals(mine, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string LastLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).LastOrDefault()?.Trim();
    }
}