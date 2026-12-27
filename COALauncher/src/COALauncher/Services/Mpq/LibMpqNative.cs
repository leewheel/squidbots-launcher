//By leewheel 20261227 移植自 G:\WOW-COA\MPQEditor\src\CoaMpqStudio\Interop\MpqNative.cs（老大指定：MPQ 注入/核验/修复参考 MPQEditor）
// libmpq 0.9.1（自编译 mpq.dll，内置 zlib/bzip2/liblzma）P/Invoke 声明；路径一律 UTF-8，Cdecl。
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace COALauncher.Services.Mpq;

public static class MpqResult
{
    public const int OK = 0;
    public const int ERROR_OPEN = -1;
    public const int ERROR_CLOSE = -2;
    public const int ERROR_SEEK = -3;
    public const int ERROR_READ = -4;
    public const int ERROR_WRITE = -5;
    public const int ERROR_MALLOC = -6;
    public const int ERROR_FORMAT = -7;
    public const int ERROR_NOT_INITIALIZED = -8;
    public const int ERROR_SIZE = -9;
    public const int ERROR_EXIST = -10;
    public const int ERROR_DECRYPT = -11;
    public const int ERROR_UNPACK = -12;
}

[Flags]
public enum MpqFileFlags : uint
{
    None = 0,
    Implode = 0x00000100,
    Compress = 0x00000200,
    Encrypted = 0x00000400,
    FixKey = 0x00010000,
    KeyAdjusted = 0x00020000,
    PatchFile = 0x00100000,
    SingleUnit = 0x01000000,
    DeleteMarker = 0x02000000,
    SectorCrc = 0x04000000,
    Exists = 0x80000000,
}

[Flags]
public enum MpqCompression : uint
{
    None = 0,
    Zlib = 0x02,
    Bzip2 = 0x10,
    Lzma = 0x00000100,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MpqArchiveCreateOptions
{
    public uint Version;      // 0=v1（3.3.5 兼容）, 1=v2, 2=v3, 3=v4
    public uint MaxFiles;
    public uint SectorSize;
    public uint Flags;
    public uint Attributes;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MpqFileOptions
{
    public uint Flags;
    public uint CompressionFirst;
    public uint CompressionNext;
    public ushort Locale;
    public ushort Platform;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct MpqFileAttributes
{
    public uint Flags;
    public uint Crc32;
    public ulong FileTime;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
    public byte[] Md5;
    public int PatchBit;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
    public byte[] Reserved;
}

public static class LibMpqNative
{
    private const string Dll = "mpq.dll";
    private const CallingConvention Cc = CallingConvention.Cdecl;
    private static readonly object Gate = new();
    private static IntPtr _module;

    public const uint VerifySectorCrc = 0x00000001;
    public const uint VerifyFileCrc32 = 0x00000002;
    public const uint VerifyFileMd5 = 0x00000004;
    public const uint VerifyRawMd5 = 0x00000008;
    public const uint VerifyAll = 0x0000000F;
    public const uint VerifyMetadataAll = 0x0000FF00;

    public const uint AttributeCrc32 = 0x1;
    public const uint AttributeFileTime = 0x2;
    public const uint AttributeMd5 = 0x4;

    public const uint CreateListfile = 0x1;
    public const uint CreateCompressionExtended = 0x2;

    public static IntPtr EnsureLoaded()
    {
        lock (Gate)
        {
            if (_module != IntPtr.Zero) return _module;
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("COALauncher.Native.mpq.dll")
                ?? throw new InvalidOperationException("启动器内置的 libmpq（mpq.dll）资源缺失。");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var data = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(data))[..16];
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "COALauncher", "native", $"libmpq-{data.Length}-{hash}");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "mpq.dll");
            if (!File.Exists(path) || new FileInfo(path).Length != data.Length)
                File.WriteAllBytes(path, data);
            _module = NativeLibrary.Load(path);
            _ = _module;
            // 触发集中式 DllImportResolver（StormLib.cs 里已把 "mpq.dll" 路由到本方法）；Monitor 可重入，无死锁
            StormLib.EnsureLoaded();
            return _module;
        }
    }

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_open(out IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, long archiveOffset);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_create(out IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, ref MpqArchiveCreateOptions options);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_close(IntPtr archive);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_version(IntPtr archive, out uint version);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_files(IntPtr archive, out uint files);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_number(IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out uint number);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_size_unpacked(IntPtr archive, uint fileNumber, out long size);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_size_packed(IntPtr archive, uint fileNumber, out long size);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_flags(IntPtr archive, uint fileNumber, out uint flags);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_offset(IntPtr archive, uint fileNumber, out long offset);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_blocks(IntPtr archive, uint fileNumber, out uint blocks);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_read(IntPtr archive, uint fileNumber, IntPtr buffer, long outSize, out long transferred);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__stream_open(IntPtr archive, uint fileNumber, out IntPtr stream);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__stream_read(IntPtr stream, IntPtr buffer, long size, out long transferred);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__stream_size(IntPtr stream, out long size);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__stream_close(IntPtr stream);

    // 事务式修改
    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_begin(out IntPtr update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_add_path(IntPtr update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sourcePath, ref MpqFileOptions options);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_replace_path(IntPtr update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sourcePath, ref MpqFileOptions options);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_remove(IntPtr update,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_compact(IntPtr update);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_commit(IntPtr update);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__update_abort(IntPtr update);

    // 直接写入（重建用）
    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_add_data(IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr data, long size, ref MpqFileOptions options);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_add_path(IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sourcePath, ref MpqFileOptions options);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__archive_verify_ex(IntPtr archive, uint verifyFlags,
        out uint checkedFlags, out uint unavailableFlags, out uint mismatchFlags);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__file_verify_ex(IntPtr archive, uint fileNumber,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, uint verifyFlags,
        out uint checkedFlags, out uint unavailableFlags, out uint mismatchFlags);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__writer_begin(IntPtr archive,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename, long unpackedSize,
        ref MpqFileOptions options, out IntPtr writer);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__writer_write(IntPtr writer, IntPtr buffer, long size);

    [DllImport(Dll, CallingConvention = Cc)]
    public static extern int libmpq__writer_finish(IntPtr writer);

    [DllImport(Dll, CallingConvention = Cc, CharSet = CharSet.Ansi)]
    public static extern IntPtr libmpq__strerror(int code);

    public static string Describe(int code)
    {
        if (code == 0) return "成功";
        string zh = code switch
        {
            MpqResult.ERROR_OPEN => "无法打开文件",
            MpqResult.ERROR_CLOSE => "关闭失败",
            MpqResult.ERROR_SEEK => "定位失败",
            MpqResult.ERROR_READ => "读取或校验失败",
            MpqResult.ERROR_WRITE => "写入失败",
            MpqResult.ERROR_MALLOC => "内存分配失败",
            MpqResult.ERROR_FORMAT => "归档格式或参数无效",
            MpqResult.ERROR_NOT_INITIALIZED => "句柄未就绪或模式不符",
            MpqResult.ERROR_SIZE => "缓冲区或长度不足",
            MpqResult.ERROR_EXIST => "条目不存在或已存在冲突",
            MpqResult.ERROR_DECRYPT => "解密种子未知",
            MpqResult.ERROR_UNPACK => "解压失败",
            _ => null,
        };
        if (zh != null) return $"{zh}（{code}）";
        IntPtr p = libmpq__strerror(code);
        string native = p == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(p);
        return native == null ? $"未知错误（{code}）" : $"{native}（{code}）";
    }

    public static void ThrowIfFailed(int code, string action)
    {
        if (code == 0) return;
        throw new InvalidOperationException($"{action}：{Describe(code)}");
    }

    /// <summary>与 MPQEditor BuildFileOptions 完全一致：显式置位 COMPRESS 扇区压缩 + zlib 掩码，不带 SINGLE_UNIT。</summary>
    public static MpqFileOptions BuildFileOptions(MpqCompression compression = MpqCompression.Zlib)
    {
        uint flags = 0, mask = (uint)compression;
        switch (compression)
        {
            case MpqCompression.None: flags = 0; mask = 0; break;
            default: flags = (uint)MpqFileFlags.Compress; break;
        }
        return new MpqFileOptions { Flags = flags, CompressionFirst = mask, CompressionNext = mask, Locale = 0, Platform = 0 };
    }
}
