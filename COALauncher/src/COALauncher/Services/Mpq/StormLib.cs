using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace COALauncher.Services.Mpq;

//By leewheel 20261214 StormLib 9.x（x64 / UNICODE 版）原生绑定
// 归档内部文件名一律 char*（UTF-8），磁盘路径按 TCHAR（wchar_t）传递 —— 中文路径安全
public static class StormLib
{
    private const string Lib = "StormLib";
    private static bool _loaded;
    private static readonly object Gate = new();

    public const uint MPQ_FILE_IMPLODE = 0x00000100;
    public const uint MPQ_FILE_COMPRESS = 0x00000200;
    public const uint MPQ_FILE_ENCRYPTED = 0x00010000;
    public const uint MPQ_FILE_SINGLE_UNIT = 0x01000000;
    public const uint MPQ_FILE_DELETE_MARKER = 0x02000000;
    public const uint MPQ_FILE_EXISTS = 0x80000000;
    public const uint MPQ_FILE_REPLACEEXISTING = 0x80000000;

    public const uint MPQ_COMPRESSION_ZLIB = 0x02;
    public const uint MPQ_COMPRESSION_BZIP2 = 0x10;
    public const uint MPQ_COMPRESSION_ADPCM_MONO = 0x40;
    public const uint MPQ_COMPRESSION_ADPCM_STEREO = 0x80;
    public const uint MPQ_COMPRESSION_LZMA = 0x12;

    public const uint MPQ_OPEN_READ_ONLY = 0x00000100;
    public const uint MPQ_OPEN_NO_LISTFILE = 0x00010000;
    public const uint MPQ_OPEN_FORCE_LISTFILE = 0x00400000;

    public const uint MPQ_CREATE_LISTFILE = 0x00100000;
    public const uint MPQ_CREATE_ATTRIBUTES = 0x00200000;
    public const uint MPQ_CREATE_ARCHIVE_V1 = 0x00000000;
    public const uint MPQ_CREATE_ARCHIVE_V2 = 0x01000000;

    public const uint SFILE_OPEN_FROM_MPQ = 0x00000000;
    public const uint SFILE_OPEN_LOCAL_FILE = 0xFFFFFFFF;

    //By leewheel 20261214 枚举文件的返回结构（SFILE_FIND_DATA，x64 共 308 字节）。
    // 不用 C# 结构体承接：托管布局与 C 端对齐差异（cFileName[260] 后面要补 4 字节）会让原生端越界写，
    // 表现为枚举永远不结束（2026-12-14 实弹），改成裸内存缓冲区 + 手工按偏移取值，绝对可靠
    public static class FindData
    {
        public const int Size = 308;
        public const int NameOffset = 0;
        public const int NameMax = 260;
        public const int PlainNameOffset = 264;
        public const int HashIndexOffset = 272;
        public const int BlockIndexOffset = 276;
        public const int FileSizeOffset = 280;
        public const int FileFlagsOffset = 284;
        public const int CompSizeOffset = 288;
        public const int FileTimeLoOffset = 292;
        public const int FileTimeHiOffset = 296;
        public const int LocaleOffset = 300;

        public static string Name(IntPtr buffer)
        {
            var length = 0;
            while (length < NameMax && Marshal.ReadByte(buffer, NameOffset + length) != 0) length++;
            if (length == 0) return "";
            var bytes = new byte[length];
            Marshal.Copy(buffer + NameOffset, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }
    }

    [DllImport(Lib, EntryPoint = "SFileFindFirstFile", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SFileFindFirstFileRaw(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string mask, IntPtr data, string listFile);

    [DllImport(Lib, EntryPoint = "SFileFindNextFile", SetLastError = true)]
    public static extern bool SFileFindNextFileRaw(IntPtr findHandle, IntPtr data);

    [DllImport(Lib, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SFileOpenArchive(string archive, uint priority, uint flags, out IntPtr handle);

    [DllImport(Lib, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SFileCreateArchive(string archive, uint createFlags, uint maxFileCount, out IntPtr handle);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileCloseArchive(IntPtr handle);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileFlushArchive(IntPtr handle);

    //By leewheel 20261227 原生登记 (listfile) 名字：StormLib 不允许用 SFileAddFileEx 写内部文件 (listfile)，
    // 必须走专用 API（返回 ERROR_SUCCESS=0）
    [DllImport(Lib, SetLastError = true)]
    public static extern uint SFileAddListFileEntries(IntPtr handle,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPUTF8Str)] string[] listFileNames, uint count);

    [DllImport(Lib, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SFileCompactArchive(IntPtr handle, string listFile, bool reserved);

    [DllImport(Lib, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SFileAddFileEx(IntPtr handle, string fileName, [MarshalAs(UnmanagedType.LPUTF8Str)] string archivedName,
        uint flags, uint compression, uint compressionNext);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileRemoveFile(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, uint searchScope);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileRenameFile(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldName, [MarshalAs(UnmanagedType.LPUTF8Str)] string newName);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileHasFile(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileOpenFileEx(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string fileName, uint searchScope, out IntPtr fileHandle);

    [DllImport(Lib, SetLastError = true)]
    public static extern uint SFileGetFileSize(IntPtr fileHandle, out uint fileSizeHigh);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileReadFile(IntPtr fileHandle, byte[] buffer, uint toRead, out uint read, IntPtr overlapped);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileCloseFile(IntPtr fileHandle);

    [DllImport(Lib, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SFileExtractFile(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string toExtract, string extracted, uint searchScope);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileFindClose(IntPtr findHandle);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileGetFileInfo(IntPtr handle, int infoClass, out uint value, uint size, out uint needed);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileGetFileInfo(IntPtr handle, int infoClass, out ulong value, uint size, out uint needed);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileGetFileInfo(IntPtr handle, int infoClass, byte[] value, uint size, out uint needed);

    [DllImport(Lib, SetLastError = true)]
    public static extern bool SFileSetMaxFileCount(IntPtr handle, uint maxFileCount);

    [DllImport(Lib, SetLastError = true)]
    public static extern uint SFileVerifyArchive(IntPtr handle);

    public const int SFileMpqArchiveSize64 = 31;
    public const int SFileMpqArchiveSize = 32;
    public const int SFileMpqMaxFileCount = 33;
    public const int SFileMpqFileTableSize = 34;
    public const int SFileMpqSectorSize = 35;
    public const int SFileMpqNumberOfFiles = 36;
    public const int SFileMpqFlags = 39;

    /// <summary>从嵌入资源释放 StormLib.dll 并注册解析器，保证单文件发布也能用。</summary>
    public static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            var asm = Assembly.GetExecutingAssembly();
            var resource = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("StormLib.dll", StringComparison.OrdinalIgnoreCase));
            if (resource == null)
                throw new InvalidOperationException("安装包损坏：缺少 StormLib.dll（MPQ 组件）。");
            using var stream = asm.GetManifestResourceStream(resource)!;
            using var sha = SHA256.Create();
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            var hash = Convert.ToHexString(sha.ComputeHash(data))[..16];
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "COALauncher", "native", $"{data.Length}-{hash}");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "StormLib.dll");
            if (!File.Exists(path) || new FileInfo(path).Length != data.Length)
                File.WriteAllBytes(path, data);
            NativeLibrary.SetDllImportResolver(asm, (name, assembly, searchPath) =>
            {
                if (name.Equals(Lib, StringComparison.OrdinalIgnoreCase)) return NativeLibrary.Load(path);
                if (name.Equals("mpq.dll", StringComparison.OrdinalIgnoreCase)) return LibMpqNative.EnsureLoaded();
                return IntPtr.Zero;
            });
            NativeLibrary.Load(path);
            _loaded = true;
            Version = $"9.x x64（{data.Length / 1024} KB）";
        }
    }

    public static string Version { get; private set; } = "";

    public static string LastError()
    {
        var code = Marshal.GetLastWin32Error();
        return code == 0 ? "" : $"{code} - {new System.ComponentModel.Win32Exception(code).Message}";
    }
}