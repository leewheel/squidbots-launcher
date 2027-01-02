using System;
using System.Collections.Generic;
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

    //By leewheel 20270103 bug_357 角色存档按国度定位：旧实现只查主服 acore_characters 且只向主服 RA 端口发 pdump，
    //  WCR / Darkmoon / Dawnrise / Malfurion 的角色永远查不到（提示「这个服务器上没有叫 XXX 的角色」）。
    //  现在每个国度各自用「acore_characters_<key>」角色库、各自的 RA 端口和世界服工作目录。
    private sealed class PdumpTarget
    {
        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string CharsDb { get; init; } = "acore_characters";
        public int RaPort { get; init; }
        public string WorkDir { get; init; } = "";
    }
    //End By leewheel

    private List<PdumpTarget> CandidateTargets()
    {
        var list = new List<PdumpTarget>();
        foreach (var realm in TransferService.RealmList)
        {
            // 主服（key=coa）没有 Royaumes\coa\realm.json，直接用启动配置里的主服端口与运行目录
            if (realm.Key == "coa")
            {
                list.Add(new PdumpTarget
                {
                    Key = realm.Key,
                    Title = realm.Title,
                    CharsDb = string.IsNullOrEmpty(realm.Characters) ? "acore_characters" : realm.Characters,
                    RaPort = RaPort,
                    WorkDir = WorldFolder,
                });
                continue;
            }

            var info = _realms.ReadRealm(realm.Key);
            if (info == null) continue;   // 国度还没创建，跳过
            list.Add(new PdumpTarget
            {
                Key = realm.Key,
                Title = string.IsNullOrWhiteSpace(info.Name) ? realm.Title : info.Name,
                CharsDb = string.IsNullOrEmpty(realm.Characters) ? $"acore_characters_{realm.Key}" : realm.Characters,
                RaPort = info.RaPort > 0 ? info.RaPort : RaPort + (RealmService.ModeOf(realm.Key)?.Step ?? 1) * 100,
                WorkDir = string.IsNullOrEmpty(info.Dir) ? Path.Combine(_realms.RealmsDir, realm.Key) : info.Dir,
            });
        }
        return list;
    }

    private PdumpTarget FindTarget(string realmKey)
    {
        var key = (realmKey ?? "").Trim();
        if (key.Length == 0) key = "coa";
        return CandidateTargets().FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> DatabaseExistsAsync(string db)
    {
        var count = (await _realms.Db.QueryScalarAsync(
            $"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{db.Replace("'", "''")}'")).Trim();
        return count.Length > 0 && count != "0";
    }

    //By leewheel 20270103 bug_357 按主服→国度顺序找角色，命中哪个国度的库就用那个国度的 RA 端口写档
    private async Task<(PdumpTarget Target, int Guid)> FindCharacterAsync(string who)
    {
        var escaped = who.Replace("'", "''");
        foreach (var target in CandidateTargets())
        {
            if (target.Key != "coa" && !await DatabaseExistsAsync(target.CharsDb))
                continue;
            var guidText = (await _realms.Db.QueryScalarAsync(
                $"SELECT guid FROM {target.CharsDb}.characters WHERE name = '{escaped}' LIMIT 1")).Trim();
            if (int.TryParse(guidText, out var guid) && guid > 0)
                return (target, guid);
        }
        return (null, 0);
    }
    //End By leewheel

    // ---------------------------------------------------------------- 导出
    public async Task<string> ExportAsync(string name, Action<string> notify = null)
    {
        var who = (name ?? "").Trim();
        if (who.Length < 2 || who.Length > 24)
            throw new InvalidOperationException("请填写要导出的角色名（2-24 个字符）。");

        notify?.Invoke("正在查角色编号…");
        var (target, guid) = await FindCharacterAsync(who);
        if (target == null || guid <= 0)
            throw new InvalidOperationException($"这个服务器（主服和各国度）上没有叫「{who}」的角色。");

        var bare = $"coa-export-{guid}-{DateTime.Now:yyyyMMddHHmmss}.sql";
        notify?.Invoke($"正在让{target.Title}的世界服写角色存档（该世界服必须在运行）…");
        var answer = await _server.RaCommandAsync(target.RaPort, $"pdump write {bare} {guid}", 90000);

        var written = FindWritten(bare, target.WorkDir);
        if (written == null)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(answer)
                ? $"{target.Title}的世界服没有写出角色文件，请确认它正在运行。"
                : answer.Trim());

        Directory.CreateDirectory(Folder);
        var safe = Regex.Replace(who, @"[^\p{L}\p{N}\-_]+", "_");
        var targetFile = Path.Combine(Folder, $"{safe}-{DateTime.Now:yyyy-MM-dd}-{guid}.sql");
        try
        {
            if (File.Exists(targetFile)) File.Delete(targetFile);
            File.Move(written, targetFile);
        }
        catch (Exception ex)
        {
            _log.Error("角色存档归档失败：" + ex.Message);
            targetFile = written;
        }
        notify?.Invoke($"已导出：{Path.GetFileName(targetFile)}");
        return targetFile;
    }

    // ---------------------------------------------------------------- 导入
    public async Task<string> ImportAsync(string account, string sourceFile, string realmKey = "")
    {
        var login = (account ?? "").Trim().ToUpperInvariant();
        if (login.Length < 2 || login.Length > 20 || !login.All(c => char.IsLetterOrDigit(c) && c < 128))
            throw new InvalidOperationException("请先在上面的账号框里填「角色要导入到哪个账号」（2-20 位字母或数字）。");
        if (string.IsNullOrEmpty(sourceFile) || !File.Exists(sourceFile))
            throw new InvalidOperationException("没选到角色文件。");

        var target = FindTarget(realmKey)
            ?? throw new InvalidOperationException("找不到要导入的国度，请确认国度已创建。");
        if (target.Key != "coa" && !await DatabaseExistsAsync(target.CharsDb))
            throw new InvalidOperationException($"国度「{target.Title}」的角色库还没建好，请先启动这个国度让它建库再导入。");

        var known = (await _realms.Db.QueryScalarAsync(
            $"SELECT id FROM acore_auth.account WHERE UPPER(username) = '{login}'")).Trim();
        if (!int.TryParse(known, out var id) || id <= 0)
            throw new InvalidOperationException($"这个服务器上没有账号 {login}。");

        var bare = $"coa-import-{DateTime.Now:yyyyMMddHHmmss}.sql";
        Directory.CreateDirectory(target.WorkDir);
        var copy = Path.Combine(target.WorkDir, bare);
        File.Copy(sourceFile, copy, true);
        try
        {
            var answer = await _server.RaCommandAsync(target.RaPort, $"pdump load {bare} {login}", 90000);
            if (!Regex.IsMatch(answer ?? "", "success|loaded", RegexOptions.IgnoreCase))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(answer)
                    ? $"{target.Title}的世界服没有回应导入结果，请确认它正在运行。"
                    : answer.Trim());
            return login;
        }
        finally
        {
            try { if (File.Exists(copy)) File.Delete(copy); } catch { }
        }
    }

    /// <summary>世界服可能把文件写在自己的工作目录，也可能写在下级目录，两个地方都找一下。</summary>
    //By leewheel 20270103 bug_357 按国度工作目录找文件（原来是固定找主服目录，国度写出的档找不到）
    private string FindWritten(string bare, string root)
    {
        for (var i = 0; i < 40; i++)
        {
            var direct = Path.Combine(root, bare);
            if (File.Exists(direct)) return direct;
            try
            {
                var hit = Directory.EnumerateFiles(root, bare, SearchOption.AllDirectories).FirstOrDefault();
                if (hit != null) return hit;
            }
            catch { }
            System.Threading.Thread.Sleep(250);
        }
        return null;
    }
    //End By leewheel

    /// <summary>把目录里的存档列出来（新→旧），界面「打开目录」旁边显示个数。</summary>
    public int Count()
    {
        try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.sql").Length : 0; }
        catch { return 0; }
    }
}
