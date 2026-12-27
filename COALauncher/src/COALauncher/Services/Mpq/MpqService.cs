using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services.Mpq;

public sealed class ArchiveInfo
{
    public string Path { get; set; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public long Bytes { get; set; }
    public uint Files { get; set; }
    public uint MaxFiles { get; set; }
    public uint Sector { get; set; }
    public DateTime Modified { get; set; }
    public string Error { get; set; } = "";
    public string Relative { get; set; } = "";
}

public sealed class InjectItem
{
    public string DiskFile { get; set; } = "";
    public string ArchiveName { get; set; } = "";
}

public sealed class InjectReport
{
    public int Added { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int Listed { get; set; }
    public List<string> Messages { get; } = new();
    public bool Ok => Failed == 0;
}

//By leewheel 20261214 MPQ 注入服务：客户端补丁档的读写、清单登记、DBC 双发布（客户端注入 + 服务端落地）
public sealed class MpqService
{
    private static readonly Regex ArchiveOrder = new(@"patch-([0-9A-Za-z]+)\.mpq$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private readonly ClientService _client;

    public MpqService(AppPaths paths, AppLog log, ClientService client)
    {
        _paths = paths;
        _log = log;
        _client = client;
        StormLib.EnsureLoaded();
    }

    //By leewheel 20261214 客户端根目录可能选在包根（真正的客户端在 Game 下），这里统一走纠偏后的目录
    public string ClientRoot => _client.ActualRoot();
    public string DataDir => Path.Combine(ClientRoot, "Data");

    /// <summary>客户端 Data 下的所有 MPQ（含语言子目录），按加载顺序排序（patch-ZZN 最后生效）。</summary>
    public List<ArchiveInfo> FindArchives()
    {
        var list = new List<ArchiveInfo>();
        if (!Directory.Exists(DataDir)) return list;
        var files = new List<string>();
        files.AddRange(Directory.EnumerateFiles(DataDir, "*.mpq", SearchOption.TopDirectoryOnly));
        foreach (var dir in Directory.EnumerateDirectories(DataDir))
        {
            var name = Path.GetFileName(dir);
            if (!Regex.IsMatch(name, "^[a-z]{2}[A-Z]{2}$|^[a-zA-Z]{4}$")) continue;
            files.AddRange(Directory.EnumerateFiles(dir, "*.mpq", SearchOption.TopDirectoryOnly));
        }
        foreach (var file in files.OrderBy(LoadRank).ThenBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var info = new FileInfo(file);
            list.Add(new ArchiveInfo
            {
                Path = file,
                Bytes = info.Length,
                Modified = info.LastWriteTime,
                Relative = Path.GetRelativePath(ClientRoot, file),
            });
        }
        return list;
    }

    private static (int rank, string name) LoadRank(string file)
    {
        var name = Path.GetFileName(file);
        var match = ArchiveOrder.Match(name);
        if (!match.Success) return (0, name);
        var tag = match.Groups[1].Value.ToUpperInvariant();
        // 数字 → 单字母 → 双字母 → ZZN（最大）
        var rank = tag.Length switch
        {
            1 when char.IsDigit(tag[0]) => 10 + (tag[0] - '0'),
            1 => 100 + (tag[0] - 'A'),
            _ => 300 + tag[0] * 4 + tag[1],
        };
        if (string.Equals(name, "patch-ZZN.mpq", StringComparison.OrdinalIgnoreCase)) rank = 9999;
        return (rank, name);
    }

    /// <summary>打开一个档读它的统计信息（条目数、大小、扇区）。打不开时把原因写进 Error，不抛异常。</summary>
    /// <remarks>
    ///By leewheel 20261214 带缓存：某些补丁档（例如 patch-I.MPQ）SFileOpenArchive 要 30 秒以上，
    /// 资源页/诊断页每次刷新都全量打开会把界面拖成假死。缓存键是「路径 + 大小 + 修改时间」，
    /// 文件一变就自动失效。
    /// </remarks>
    public ArchiveInfo Inspect(string path)
    {
        var stamp = new FileInfo(path);
        var key = $"{path}|{stamp.Length}|{stamp.LastWriteTimeUtc.Ticks}";
        lock (InfoCache)
        {
            if (InfoCache.TryGetValue(key, out var cached)) return cached;
        }
        var info = new ArchiveInfo { Path = path, Bytes = stamp.Length, Modified = stamp.LastWriteTime };
        try
        {
            using var archive = MpqArchive.Open(path, true);
            var meta = archive.Info();
            info.Files = meta.files;
            info.MaxFiles = meta.maxFiles;
            info.Sector = meta.sector;
            info.Bytes = InfoBytes(archive);
        }
        catch (Exception ex)
        {
            info.Error = ex.Message;
        }
        lock (InfoCache)
        {
            // 只留最近 200 条，防止长时间运行后无界增长
            if (InfoCache.Count > 200) InfoCache.Clear();
            InfoCache[key] = info;
        }
        return info;
    }

    private static readonly Dictionary<string, ArchiveInfo> InfoCache = new(StringComparer.OrdinalIgnoreCase);

    private static long InfoBytes(MpqArchive archive)
    {
        StormLib.SFileGetFileInfo(archive.Handle, StormLib.SFileMpqArchiveSize64, out ulong size, 8, out _);
        return (long)size;
    }

    public List<MpqEntry> Entries(string path, string mask = "*")
    {
        using var archive = MpqArchive.Open(path, true);
        return archive.List(mask).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public string ReadText(string path, string entry)
    {
        using var archive = MpqArchive.Open(path, true);
        return System.Text.Encoding.UTF8.GetString(archive.Read(entry));
    }

    // ---------------------------------------------------------------- 注入
    public InjectReport InjectFiles(string archivePath, IEnumerable<InjectItem> items, bool compress, bool registerListfile,
        IProgress<(int done, int total, string message)> progress = null)
    {
        var report = new InjectReport();
        var list = items.Where(i => File.Exists(i.DiskFile)).ToList();
        var addedNames = new List<string>();
        using var archive = MpqArchive.Open(archivePath, false);
        var index = 0;
        foreach (var item in list)
        {
            index++;
            var arcName = Normalize(item.ArchiveName);
            progress?.Report((index, list.Count, arcName));
            try
            {
                if (archive.IsSameContent(arcName, item.DiskFile))
                {
                    report.Skipped++;
                    report.Messages.Add($"跳过（内容相同）{arcName}");
                    continue;
                }
                archive.AddFile(item.DiskFile, arcName, compress, compress);
                addedNames.Add(arcName);
                report.Added++;
            }
            catch (Exception ex)
            {
                report.Failed++;
                report.Messages.Add($"失败 {arcName}：{ex.Message}");
            }
        }
        if (addedNames.Count > 0) archive.Flush();
        if (registerListfile && addedNames.Count > 0)
        {
            try
            {
                report.Listed = archive.AppendListFile(addedNames, compress);
                archive.Flush();
            }
            catch (Exception ex)
            {
                report.Messages.Add("清单登记失败：" + ex.Message);
            }
        }
        _log.Info($"MPQ 注入 {Path.GetFileName(archivePath)}：新增 {report.Added}，跳过 {report.Skipped}，失败 {report.Failed}，登记 {report.Listed}");
        return report;
    }

    public List<InjectItem> CollectDirectory(string dir, string archivePrefix)
    {
        var root = Path.GetFullPath(dir);
        var prefix = (archivePrefix ?? "").Replace('/', '\\').Trim('\\');
        var items = new List<InjectItem>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '\\');
            items.Add(new InjectItem
            {
                DiskFile = file,
                ArchiveName = prefix.Length > 0 ? prefix + "\\" + rel : rel,
            });
        }
        return items;
    }

    public void Extract(string archivePath, string entry, string outFile)
    {
        using var archive = MpqArchive.Open(archivePath, true);
        archive.Extract(entry, outFile);
    }

    public void Remove(string archivePath, IEnumerable<string> entries)
    {
        using var archive = MpqArchive.Open(archivePath, false);
        foreach (var entry in entries) archive.Remove(entry);
        archive.Flush();
    }

    public void Rename(string archivePath, string oldName, string newName)
    {
        using var archive = MpqArchive.Open(archivePath, false);
        archive.Rename(oldName, newName);
        archive.Flush();
    }

    public void Compact(string archivePath, IProgress<string> progress = null)
    {
        var before = new FileInfo(archivePath).Length;
        progress?.Report("正在重排存档（compact）…");
        using var archive = MpqArchive.Open(archivePath, false);
        archive.Compact();
        var after = new FileInfo(archivePath).Length;
        progress?.Report($"重排完成：{before / 1048576.0:0.0} MB → {after / 1048576.0:0.0} MB");
    }

    public (uint code, string text) Verify(string archivePath)
    {
        using var archive = MpqArchive.Open(archivePath, true);
        var code = archive.Verify();
        return (code, MpqArchive.VerifyText(code));
    }

    public int RebuildListfile(string archivePath, bool compress = true)
    {
        using var archive = MpqArchive.Open(archivePath, false);
        var names = archive.List().Select(e => e.Name).Where(n => !n.StartsWith("(", StringComparison.Ordinal)).ToList();
        var count = archive.AppendListFile(names, compress);
        archive.Flush();
        return count;
    }

    public void CreateArchive(string path, uint maxFiles = 4096)
    {
        using var archive = MpqArchive.Create(path, maxFiles);
        archive.AppendListFile(new[] { "(listfile)" }, true);
    }

    // ---------------------------------------------------------------- DBC 双发布
    /// <summary>服务端 DBC 目录：按 worldserver.conf 的 DataDir 推导 &lt;服务端&gt;\&lt;DataDir&gt;\dbc。</summary>
    public string ServerDbcDir()
    {
        var dataDir = "ClientData";
        try
        {
            var conf = Path.Combine(_paths.ServerDir, "configs", "worldserver.conf");
            if (File.Exists(conf))
            {
                var match = Regex.Match(File.ReadAllText(conf), @"^[ \t]*DataDir[ \t]*=[ \t]*""([^""]+)""", RegexOptions.Multiline);
                if (match.Success && match.Groups[1].Value.Trim().Length > 0) dataDir = match.Groups[1].Value.Trim();
            }
        }
        catch { }
        var full = Path.GetFullPath(Path.Combine(_paths.ServerDir, dataDir.Replace('/', Path.DirectorySeparatorChar)));
        return Path.Combine(full, "dbc");
    }

    /// <summary>
    /// 把一张 DBC 同时发到客户端（注入指定补丁档，zlib 压缩、登记 listfile）与服务端（拷进 DataDir\dbc，校验字节数）。
    /// 与原版发布规则一致：改过的表一律进 patch-ZZN.mpq（最后加载，必然盖掉旧版）。
    /// </summary>
    public async Task<InjectReport> PublishDbcAsync(string dbcFile, string archivePath, bool compress, bool registerListfile,
        IProgress<(int done, int total, string message)> progress = null)
    {
        var table = Path.GetFileName(dbcFile);
        var arcName = "DBFilesClient\\" + table;
        progress?.Report((0, 2, $"注入客户端 {Path.GetFileName(archivePath)} …"));
        var report = InjectFiles(archivePath, new[] { new InjectItem { DiskFile = dbcFile, ArchiveName = arcName } }, compress, registerListfile, progress);

        progress?.Report((1, 2, "同步到服务端 dbc 目录 …"));
        var serverDir = ServerDbcDir();
        Directory.CreateDirectory(serverDir);
        var target = Path.Combine(serverDir, table);
        try
        {
            File.Copy(dbcFile, target, true);
            var a = new FileInfo(dbcFile).Length;
            var b = new FileInfo(target).Length;
            if (a != b) throw new InvalidOperationException($"服务端落盘大小不一致（{a} ≠ {b}）");
            report.Messages.Add($"服务端已落地：{target}");
        }
        catch (Exception ex)
        {
            report.Failed++;
            report.Messages.Add("服务端落地失败：" + ex.Message);
        }
        progress?.Report((2, 2, "完成"));
        _log.Info($"DBC 双发布 {table}：客户端 {Path.GetFileName(archivePath)}，服务端 {serverDir}");
        await Task.CompletedTask;
        return report;
    }

    public static string Normalize(string archiveName)
    {
        var name = (archiveName ?? "").Replace('/', '\\').Trim();
        while (name.StartsWith("\\")) name = name[1..];
        return name;
    }

    //By leewheel 20261225 读取 MPQ 头里的格式版本字段判断这个档是不是「暴雪原版 V1」：
    // 返回 0=V1（原版，32 位偏移，超过 4GB 会出问题）、1=V2（TBC 起，带高偏移表）、2=V3（WotLK 高偏移+高哈希）、3=V4（Cata 64 位大小）、-1=读不出/不是 MPQ。
    // 说明：V1 的问题在于哈希表/块表偏移与文件偏移只有 32 位，档涨到 4GB 附近必然踩坏；V2 起引入 64 位偏移表，不受这个上限约束，
    // 所以诊断只对 V1 的大档报警，非 V1 就算超过 4GB 也不该报错（老大 20261225 实弹：patch.MPQ 3.73GB formatVersion=1 被误报）。
    // 兼容两种头：标准头 "MPQ\x1A"；带 512 字节用户数据的 "MPQ\x1B"（真实头偏移放在头 +8 处）。
    public static int ReadMpqFormatVersion(string archivePath)
    {
        try
        {
            using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[16];
            if (fs.Read(buf, 0, 16) < 16) return -1;
            bool IsHeaderAt(byte[] b, int off) => b[off] == (byte)'M' && b[off + 1] == (byte)'P' && b[off + 2] == (byte)'Q' && b[off + 3] == 0x1A;
            if (IsHeaderAt(buf, 0)) return BitConverter.ToUInt16(buf, 12);
            if (buf[0] == (byte)'M' && buf[1] == (byte)'P' && buf[2] == (byte)'Q' && buf[3] == 0x1B)
            {
                long headerPos = BitConverter.ToUInt32(buf, 8);
                if (headerPos <= 0 || headerPos + 16 > fs.Length) return -1;
                fs.Seek(headerPos, SeekOrigin.Begin);
                if (fs.Read(buf, 0, 16) < 16 || !IsHeaderAt(buf, 0)) return -1;
                return BitConverter.ToUInt16(buf, 12);
            }
            return -1;
        }
        catch { return -1; }
    }

    /// <summary>是不是暴雪原版 MPQ V1（formatVersion=0，只有 32 位偏移）；只有它才有 4GB 上限问题。</summary>
    public static bool IsLegacyMpqV1(string archivePath) => ReadMpqFormatVersion(archivePath) == 0;
    //End By leewheel
}