using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace COALauncher.Services.Mpq;

public sealed class MpqEntry
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public long CompSize { get; set; }
    public uint Flags { get; set; }
    public int HashIndex { get; set; }
    public DateTime Time { get; set; }

    public bool Compressed => (Flags & StormLib.MPQ_FILE_COMPRESS) != 0 || (Flags & StormLib.MPQ_FILE_IMPLODE) != 0;
    public bool Deleted => (Flags & StormLib.MPQ_FILE_DELETE_MARKER) != 0;
    public bool SingleUnit => (Flags & StormLib.MPQ_FILE_SINGLE_UNIT) != 0;
    public string FlagsText
    {
        get
        {
            var list = new List<string>();
            if (Compressed) list.Add("压缩");
            if (SingleUnit) list.Add("单块");
            if (Encrypted) list.Add("加密");
            if (Deleted) list.Add("已删除");
            return list.Count == 0 ? "原始" : string.Join(" / ", list);
        }
    }
    public bool Encrypted => (Flags & StormLib.MPQ_FILE_ENCRYPTED) != 0;
}

//By leewheel 20261214 单个 MPQ 档的完整操作封装：注入、提取、删除、改名、压缩、校验、清单
public sealed class MpqArchive : IDisposable
{
    public IntPtr Handle { get; private set; }
    public string Path { get; private set; }
    public bool ReadOnly { get; private set; }

    private MpqArchive(IntPtr handle, string path, bool readOnly)
    {
        Handle = handle;
        Path = path;
        ReadOnly = readOnly;
    }

    public static MpqArchive Open(string path, bool readOnly)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("MPQ 档不存在：" + path, path);
        // 只读打开时若档带了强签名等内部文件，StormLib 会自动读取；写模式不允许只读属性
        if (!readOnly)
        {
            var info = new FileInfo(path);
            if (info.IsReadOnly) info.IsReadOnly = false;
        }
        var flags = readOnly ? StormLib.MPQ_OPEN_READ_ONLY : 0u;
        if (!StormLib.SFileOpenArchive(path, 0, flags, out var handle))
            throw new InvalidOperationException($"打不开 {System.IO.Path.GetFileName(path)}：{StormLib.LastError()}");
        return new MpqArchive(handle, path, readOnly);
    }

    public static MpqArchive Create(string path, uint maxFiles = 4096)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? ".");
        if (File.Exists(path)) throw new InvalidOperationException("档已存在，不能覆盖创建：" + path);
        if (!StormLib.SFileCreateArchive(path, StormLib.MPQ_CREATE_ARCHIVE_V1 | StormLib.MPQ_CREATE_LISTFILE, maxFiles, out var handle))
            throw new InvalidOperationException($"创建存档失败：{StormLib.LastError()}");
        return new MpqArchive(handle, path, false);
    }

    public (uint maxFiles, uint files, ulong bytes, uint sector) Info()
    {
        StormLib.SFileGetFileInfo(Handle, StormLib.SFileMpqMaxFileCount, out uint max, 4, out _);
        StormLib.SFileGetFileInfo(Handle, StormLib.SFileMpqNumberOfFiles, out uint count, 4, out _);
        StormLib.SFileGetFileInfo(Handle, StormLib.SFileMpqArchiveSize64, out ulong size, 8, out _);
        StormLib.SFileGetFileInfo(Handle, StormLib.SFileMpqSectorSize, out uint sector, 4, out _);
        return (max, count, size, sector);
    }

    //By leewheel 20261214 枚举改用裸内存缓冲区（308 字节按 C 端偏移解析），不再用托管结构体承接：
    // 托管布局少 4 字节对齐填充时，原生端写越界，SFileFindNextFile 会永远返回 true（2026-12-14 实弹）
    public List<MpqEntry> List(string mask = "*")
    {
        var list = new List<MpqEntry>();
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(StormLib.FindData.Size);
        try
        {
            var find = StormLib.SFileFindFirstFileRaw(Handle, mask, buffer, null);
            if (find == IntPtr.Zero || find == new IntPtr(-1)) return list;
            try
            {
                string lastName = null;
                do
                {
                    var name = StormLib.FindData.Name(buffer);
                    if (string.IsNullOrEmpty(name)) break;
                    //By leewheel 20261214 同名条目说明原生搜索已经走到头还在返回 true（StormLib 文件表分支返回 0 的旧习惯），
                    // 这里判重即收手，否则界面会被死循环拖住
                    if (name == lastName) break;
                    lastName = name;
                    var lo = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.FileTimeLoOffset);
                    var hi = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.FileTimeHiOffset);
                    var time = lo == 0 && hi == 0
                        ? DateTime.MinValue
                        : DateTime.FromFileTimeUtc(((long)hi << 32) | lo);
                    list.Add(new MpqEntry
                    {
                        Name = name,
                        Size = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.FileSizeOffset),
                        CompSize = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.CompSizeOffset),
                        Flags = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.FileFlagsOffset),
                        HashIndex = System.Runtime.InteropServices.Marshal.ReadInt32(buffer, StormLib.FindData.HashIndexOffset),
                        Time = time,
                    });
                } while (StormLib.SFileFindNextFileRaw(find, buffer));
            }
            finally
            {
                StormLib.SFileFindClose(find);
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
        }
        return list;
    }

    public long GetSize(string name)
    {
        if (!StormLib.SFileOpenFileEx(Handle, name, StormLib.SFILE_OPEN_FROM_MPQ, out var file)) return -1;
        try
        {
            var low = StormLib.SFileGetFileSize(file, out var high);
            if (low == uint.MaxValue && high == uint.MaxValue) return -1;
            return ((long)high << 32) | low;
        }
        finally { StormLib.SFileCloseFile(file); }
    }

    public byte[] Read(string name)
    {
        if (!StormLib.SFileOpenFileEx(Handle, name, StormLib.SFILE_OPEN_FROM_MPQ, out var file))
            throw new InvalidOperationException($"档里没有 {name}（或读取失败：{StormLib.LastError()}）");
        try
        {
            var low = StormLib.SFileGetFileSize(file, out var high);
            var size = ((long)high << 32) | low;
            if (size > int.MaxValue) throw new InvalidOperationException("条目过大，不能一次性读入内存。");
            var buffer = new byte[size];
            var chunk = new byte[Math.Min(1 << 20, Math.Max(1, size))];
            var offset = 0;
            while (offset < size)
            {
                var toRead = (uint)Math.Min(chunk.Length, size - offset);
                if (!StormLib.SFileReadFile(file, chunk, toRead, out var read, IntPtr.Zero) && read == 0)
                    throw new InvalidOperationException($"读取 {name} 失败：{StormLib.LastError()}");
                if (read == 0) break;
                Array.Copy(chunk, 0, buffer, offset, (int)read);
                offset += (int)read;
            }
            if (offset < buffer.Length) Array.Resize(ref buffer, offset);
            return buffer;
        }
        finally { StormLib.SFileCloseFile(file); }
    }

    public void Extract(string name, string outFile)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(outFile) ?? ".");
        if (File.Exists(outFile)) File.Delete(outFile);
        if (!StormLib.SFileExtractFile(Handle, name, outFile, StormLib.SFILE_OPEN_FROM_MPQ))
            throw new InvalidOperationException($"提取 {name} 失败：{StormLib.LastError()}");
    }

    public bool Has(string name) => StormLib.SFileHasFile(Handle, name);

    public bool IsSameContent(string name, string diskFile)
    {
        var size = GetSize(name);
        if (size < 0) return false;
        var info = new FileInfo(diskFile);
        if (info.Length != size) return false;
        var a = Read(name);
        var b = File.ReadAllBytes(diskFile);
        return a.Length == b.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }

    public bool IsSameContent(string name, byte[] content)
    {
        var size = GetSize(name);
        if (size != content.Length) return false;
        var a = Read(name);
        return a.Length == content.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(content));
    }

    public void AddFile(string diskFile, string archiveName, bool compress, bool singleUnit = false)
    {
        EnsureWritable();
        var flags = StormLib.MPQ_FILE_REPLACEEXISTING;
        if (compress) flags |= StormLib.MPQ_FILE_COMPRESS;
        if (singleUnit) flags |= StormLib.MPQ_FILE_SINGLE_UNIT;
        var compression = compress ? StormLib.MPQ_COMPRESSION_ZLIB : 0u;
        if (!StormLib.SFileAddFileEx(Handle, diskFile, archiveName, flags, compression, compression))
            throw new InvalidOperationException($"写入 {archiveName} 失败：{StormLib.LastError()}");
    }

    public void AddBytes(string archiveName, byte[] content, bool compress, bool singleUnit = false)
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "coal-mpq-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, content);
            AddFile(temp, archiveName, compress, singleUnit);
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }

    public void Remove(string name)
    {
        EnsureWritable();
        if (!StormLib.SFileRemoveFile(Handle, name, StormLib.SFILE_OPEN_FROM_MPQ))
            throw new InvalidOperationException($"删除 {name} 失败：{StormLib.LastError()}");
    }

    public void Rename(string oldName, string newName)
    {
        EnsureWritable();
        if (!StormLib.SFileRenameFile(Handle, oldName, newName))
            throw new InvalidOperationException($"改名 {oldName} → {newName} 失败：{StormLib.LastError()}");
    }

    public void Compact()
    {
        EnsureWritable();
        Flush();
        if (!StormLib.SFileCompactArchive(Handle, null, false))
            throw new InvalidOperationException($"压缩（重排）存档失败：{StormLib.LastError()}");
    }

    public void Flush()
    {
        StormLib.SFileFlushArchive(Handle);
    }

    public uint Verify() => StormLib.SFileVerifyArchive(Handle);

    public static string VerifyText(uint code) => code switch
    {
        0 => "档里没有签名（普通补丁档的正常状态）",
        1 => "签名校验过程出错",
        2 => "弱签名校验通过",
        3 => "弱签名校验失败（档被改过）",
        4 => "强签名校验通过",
        5 => "强签名校验失败（档被改过）",
        _ => "未知结果 " + code,
    };

    //By leewheel 20261227 原生批量登记 (listfile)（不碰内部文件保护，合并由 StormLib 完成）
    public int RegisterListFileNames(IEnumerable<string> names)
    {
        EnsureWritable();
        var arr = names.Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Replace('/', '\\').Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (arr.Length == 0) return 0;
        var rc = StormLib.SFileAddListFileEntries(Handle, arr, (uint)arr.Length);
        if (rc != 0) throw new InvalidOperationException($"登记 (listfile) 失败（错误码 {rc}）");
        return arr.Length;
    }

    /// <summary>把一段名字补登记进 (listfile)：先读旧清单，合并去重后再写回。</summary>
    public int AppendListFile(IEnumerable<string> names, bool compress = true)
    {
        EnsureWritable();
        var wanted = names.Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Replace('/', '\\').Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (wanted.Count == 0) return 0;
        var existing = new List<string>();
        try { existing.AddRange(ReadListFile()); } catch { }
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var added = wanted.Where(n => set.Add(n)).ToList();
        if (added.Count == 0) return 0;
        var text = string.Join("\r\n", existing.Concat(added)) + "\r\n";
        AddBytes("(listfile)", Encoding.UTF8.GetBytes(text), compress);
        return added.Count;
    }

    public List<string> ReadListFile()
    {
        var bytes = Read("(listfile)");
        return Encoding.UTF8.GetString(bytes)
            .Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
    }

    private void EnsureWritable()
    {
        if (ReadOnly) throw new InvalidOperationException("这个档是以只读方式打开的，不能修改。");
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            StormLib.SFileCloseArchive(Handle);
            Handle = IntPtr.Zero;
        }
    }
}