using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 服务端整档备份：mysqldump 直写 gzip，备份放 <服务端>\Backups
// 规则与原版一致：必须连的是本整合包自己的 MySQL（按 datadir 判定），不碰别人同端口的库
public sealed class BackupService
{
    private static readonly string[] CoreDatabases = { "acore_auth", "acore_characters", "acore_playerbots" };
    private static readonly string[] DumpFlags =
    {
        "--single-transaction", "--quick", "--no-tablespaces", "--skip-lock-tables", "--routines", "--events",
        "--set-gtid-purged=OFF", "--default-character-set=utf8mb4",
    };

    private readonly AppPaths _paths;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;
    private bool _busy;

    public BackupService(AppPaths paths, RepackSettings repack, AppLog log)
    {
        _paths = paths;
        _repack = repack;
        _log = log;
    }

    public string Folder => Path.Combine(_paths.ServerDir, "Backups");
    private MySqlClient Db => new(_paths.ServerDir, _repack.MysqlPort);

    public List<BackupEntry> List()
    {
        var list = new List<BackupEntry>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.sql.gz"))
        {
            var info = new FileInfo(file);
            var meta = JsonUtil.ReadNode(file + ".json");
            list.Add(new BackupEntry
            {
                Name = info.Name,
                Path = file,
                CreatedAt = info.LastWriteTime,
                Size = info.Length,
                Databases = meta?["databases"]?.ToString() ?? "",
                Label = meta?["label"]?.GetValue<string>() ?? "",
            });
        }
        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public async Task<BackupEntry> CreateAsync(bool includeWorld, string label, IProgress<string> progress = null)
    {
        if (_busy) throw new InvalidOperationException("已经有备份或恢复在进行。");
        _busy = true;
        try
        {
            var port = _repack.MysqlPort > 0 ? _repack.MysqlPort : 3396;
            if (!await PortUtil.IsOpenAsync(port)) throw new InvalidOperationException("先启动 MySQL：备份从正在运行的数据库导出。");
            var db = Db;
            if (!await db.IsOwnServerAsync())
                throw new InvalidOperationException("这个端口上运行的 MySQL 属于别的服务端。先停掉它再做备份。");

            var present = (await db.QueryRowsAsync("SHOW DATABASES")).Select(r => r[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var databases = CoreDatabases.Where(present.Contains).ToList();
            databases.AddRange(present.Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, "^acore_(characters|playerbots)_[a-z]+$")).OrderBy(n => n));
            if (includeWorld && present.Contains("acore_world")) databases.Add("acore_world");
            if (databases.Count == 0) throw new InvalidOperationException("没有找到游戏数据库。");

            Directory.CreateDirectory(Folder);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var tag = new string((label ?? "").ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == '-').ToArray()).Trim('-');
            var name = $"{stamp}{(tag.Length > 0 ? "-" + tag[..Math.Min(40, tag.Length)] : "")}.sql.gz";
            var target = Path.Combine(Folder, name);

            progress?.Report($"导出 {string.Join(", ", databases)} …");
            await DumpAsync(databases, target, progress);

            var entry = new BackupEntry
            {
                Name = name,
                Path = target,
                CreatedAt = DateTime.Now,
                Size = new FileInfo(target).Length,
                Databases = string.Join(",", databases),
                Label = label ?? "",
            };
            JsonUtil.WriteNode(target + ".json", new JsonObject
            {
                ["name"] = name,
                ["createdAt"] = entry.CreatedAt.ToString("o"),
                ["databases"] = entry.Databases,
                ["label"] = entry.Label,
                ["size"] = entry.Size,
                ["reason"] = "manual",
            });
            _log.Info($"已创建备份：{name}（{entry.Size / 1048576.0:0.0} MB）");
            return entry;
        }
        finally { _busy = false; }
    }

    private async Task DumpAsync(List<string> databases, string target, IProgress<string> progress)
    {
        var db = Db;
        var exe = db.Bin("mysqldump.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("整合包里缺少 mysqldump.exe。");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = _paths.ServerDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in db.Args()) psi.ArgumentList.Add(a);
        foreach (var flag in DumpFlags) psi.ArgumentList.Add(flag);
        psi.ArgumentList.Add("--databases");
        foreach (var d in databases) psi.ArgumentList.Add(d);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("mysqldump 启动失败。");
        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            var buffer = new char[4096];
            while (true) { var n = await p.StandardError.ReadAsync(buffer, 0, buffer.Length); if (n <= 0) break; err.Append(new string(buffer, 0, n)); }
        });

        var part = target + ".part";
        long bytes = 0;
        using (var gz = new System.IO.Compression.GZipStream(new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None), System.IO.Compression.CompressionLevel.Fastest))
        {
            var buffer = new byte[81920];
            while (true)
            {
                var read = await p.StandardOutput.BaseStream.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                await gz.WriteAsync(buffer, 0, read);
                bytes += read;
                if (bytes % (16 * 1024 * 1024) < read) progress?.Report($"已导出 {bytes / 1048576.0:0} MB…");
            }
        }
        var exit = p.WaitForExitAsync();
        if (await Task.WhenAny(exit, Task.Delay(1800000)) != exit)
        {
            try { p.Kill(true); } catch { }
            try { File.Delete(part); } catch { }
            throw new TimeoutException("mysqldump 超时（30 分钟）。");
        }
        await errTask;
        if (p.ExitCode != 0)
        {
            try { File.Delete(part); } catch { }
            throw new InvalidOperationException(err.ToString().Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "mysqldump 失败。");
        }
        File.Move(part, target, true);
    }

    public async Task RestoreAsync(BackupEntry entry)
    {
        if (_busy) throw new InvalidOperationException("已经有备份或恢复在进行。");
        _busy = true;
        try
        {
            if (!File.Exists(entry.Path)) throw new InvalidOperationException("备份文件不存在。");
            var db = Db;
            var exe = db.Bin("mysql.exe");
            if (!File.Exists(exe)) throw new InvalidOperationException("整合包里缺少 mysql.exe。");
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = _paths.ServerDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
            };
            foreach (var a in db.Args()) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("mysql 启动失败。");
            var err = new StringBuilder();
            var errTask = Task.Run(async () =>
            {
                var buffer = new char[4096];
                while (true) { var n = await p.StandardError.ReadAsync(buffer, 0, buffer.Length); if (n <= 0) break; err.Append(new string(buffer, 0, n)); }
            });
            using (var gz = new System.IO.Compression.GZipStream(File.OpenRead(entry.Path), System.IO.Compression.CompressionMode.Decompress))
            {
                await gz.CopyToAsync(p.StandardInput.BaseStream);
            }
            p.StandardInput.Close();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(3600000)) != exit)
            {
                try { p.Kill(true); } catch { }
                throw new TimeoutException("恢复超时（60 分钟）。");
            }
            await errTask;
            if (p.ExitCode != 0)
                throw new InvalidOperationException(err.ToString().Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "恢复失败。");
            _log.Info($"已从备份恢复：{entry.Name}");
        }
        finally { _busy = false; }
    }

    public void Remove(BackupEntry entry)
    {
        try { File.Delete(entry.Path); } catch { }
        try { File.Delete(entry.Path + ".json"); } catch { }
        _log.Info($"已删除备份：{entry.Name}");
    }
}