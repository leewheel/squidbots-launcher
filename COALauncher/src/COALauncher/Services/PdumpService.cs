using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 角色存档导出/导入：走世界服自带的 pdump 命令（与原版 chars:export / chars:import 同一套语义）
//  导出：查 guid → 远程控制台发 `pdump write <临时文件> <guid>` → 世界服在自身目录写出 .sql → 挪到 Backups\pdump 归档
//  导入：把用户选的 .sql 拷进世界服目录 → `pdump load <临时文件> <账号>` → 成功后删掉临时文件
public sealed class PdumpService
{
    private readonly AppPaths _paths;
    private readonly ServerControl _server;
    private readonly RealmService _realms;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;

    public PdumpService(AppPaths paths, ServerControl server, RealmService realms, RepackSettings repack, AppLog log)
    {
        _paths = paths;
        _server = server;
        _realms = realms;
        _repack = repack;
        _log = log;
    }

    /// <summary>导出的存档放这里，和转服备份并列，用户好找。</summary>
    public string Folder => Path.Combine(_paths.ServerDir, "Backups", "pdump");

    private string WorldFolder => _paths.ServerDir;

    private int RaPort => _repack.RaPort > 0 ? _repack.RaPort : 3443;

    // ---------------------------------------------------------------- 导出
    public async Task<string> ExportAsync(string name, Action<string> notify = null)
    {
        var who = (name ?? "").Trim();
        if (who.Length < 2 || who.Length > 24)
            throw new InvalidOperationException("请填写要导出的角色名（2-24 个字符）。");

        notify?.Invoke("正在查角色编号…");
        var guidText = (await _realms.Db.QueryScalarAsync(
            $"SELECT guid FROM acore_characters.characters WHERE name = '{who.Replace("'", "''")}' LIMIT 1")).Trim();
        if (!int.TryParse(guidText, out var guid) || guid <= 0)
            throw new InvalidOperationException($"这个服务器上没有叫「{who}」的角色。");

        var bare = $"coa-export-{guid}-{DateTime.Now:yyyyMMddHHmmss}.sql";
        notify?.Invoke("正在让世界服写角色存档（世界服必须在运行）…");
        var answer = await _server.RaCommandAsync(RaPort, $"pdump write {bare} {guid}", 90000);

        var written = FindWritten(bare);
        if (written == null)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(answer)
                ? "世界服没有写出角色文件，请确认世界服正在运行。"
                : answer.Trim());

        Directory.CreateDirectory(Folder);
        var safe = Regex.Replace(who, @"[^\p{L}\p{N}\-_]+", "_");
        var target = Path.Combine(Folder, $"{safe}-{DateTime.Now:yyyy-MM-dd}-{guid}.sql");
        try
        {
            if (File.Exists(target)) File.Delete(target);
            File.Move(written, target);
        }
        catch (Exception ex)
        {
            _log.Error("角色存档归档失败：" + ex.Message);
            target = written;
        }
        notify?.Invoke($"已导出：{Path.GetFileName(target)}");
        return target;
    }

    // ---------------------------------------------------------------- 导入
    public async Task<string> ImportAsync(string account, string sourceFile)
    {
        var login = (account ?? "").Trim().ToUpperInvariant();
        if (login.Length < 2 || login.Length > 20 || !login.All(c => char.IsLetterOrDigit(c) && c < 128))
            throw new InvalidOperationException("请先在上面的账号框里填「角色要导入到哪个账号」（2-20 位字母或数字）。");
        if (string.IsNullOrEmpty(sourceFile) || !File.Exists(sourceFile))
            throw new InvalidOperationException("没选到角色文件。");

        var known = (await _realms.Db.QueryScalarAsync(
            $"SELECT id FROM acore_auth.account WHERE UPPER(username) = '{login}'")).Trim();
        if (!int.TryParse(known, out var id) || id <= 0)
            throw new InvalidOperationException($"这个服务器上没有账号 {login}。");

        var bare = $"coa-import-{DateTime.Now:yyyyMMddHHmmss}.sql";
        var copy = Path.Combine(WorldFolder, bare);
        File.Copy(sourceFile, copy, true);
        try
        {
            var answer = await _server.RaCommandAsync(RaPort, $"pdump load {bare} {login}", 90000);
            if (!Regex.IsMatch(answer ?? "", "success|loaded", RegexOptions.IgnoreCase))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(answer)
                    ? "世界服没有回应导入结果，请确认世界服正在运行。"
                    : answer.Trim());
            return login;
        }
        finally
        {
            try { if (File.Exists(copy)) File.Delete(copy); } catch { }
        }
    }

    /// <summary>世界服可能把文件写在自己的工作目录，也可能写在下级目录，两个地方都找一下。</summary>
    private string FindWritten(string bare)
    {
        for (var i = 0; i < 40; i++)
        {
            var direct = Path.Combine(WorldFolder, bare);
            if (File.Exists(direct)) return direct;
            try
            {
                var hit = Directory.EnumerateFiles(WorldFolder, bare, SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
            catch { }
            System.Threading.Thread.Sleep(250);
        }
        return null;
    }

    /// <summary>把目录里的存档列出来（新→旧），界面「打开目录」旁边显示个数。</summary>
    public int Count()
    {
        try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.sql").Length : 0; }
        catch { return 0; }
    }
}