// ============================================================================
// mpqtool.cpp —— StormLib 命令行封装
//
// 用途：给启动器（以及人工排障）提供的 MPQ 体检 / 修复 / 读取 / 注入工具。
//       把 MPQ 的读写、压缩、索引维护全部交给 StormLib（Blizzard 官方格式的
//       事实实现），启动器侧不再自己拼 hash 表 / block 表 / 扇区偏移。
//
// 设计：单文件 exe，静态链接 StormLib 与 CRT（/MT），零运行库依赖，
//       可直接塞进启动器的 resources 目录随包分发。
//
// 输出：每个命令都往 stdout 打一行 JSON，退出码 0 成功、非 0 失败。
//       启动器只解析 JSON，不解析人类可读文本。
//
// By leewheel 20261212
// End By leewheel
// ============================================================================

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX

#include <windows.h>
#include <cstdio>
#include <cstring>
#include <set>
#include <string>
#include <vector>

#include "StormLib.h"

// ---------------------------------------------------------------------------
// 编码转换：命令行给的是宽字符（wmain），StormLib 的 ANSI 构建要窄字符。
// 输出给启动器的一律 UTF-8。
// ---------------------------------------------------------------------------

static std::string ToAcp(const wchar_t* w)
{
    if (w == nullptr)
        return std::string();
    int n = WideCharToMultiByte(CP_ACP, 0, w, -1, nullptr, 0, nullptr, nullptr);
    if (n <= 0)
        return std::string();
    std::vector<char> buf(static_cast<size_t>(n), '\0');
    WideCharToMultiByte(CP_ACP, 0, w, -1, buf.data(), n, nullptr, nullptr);
    return std::string(buf.data());
}

static std::string ToUtf8(const wchar_t* w)
{
    if (w == nullptr)
        return std::string();
    int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, nullptr, 0, nullptr, nullptr);
    if (n <= 0)
        return std::string();
    std::vector<char> buf(static_cast<size_t>(n), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w, -1, buf.data(), n, nullptr, nullptr);
    return std::string(buf.data());
}

// 档名由 StormLib 以本地码页返回（ANSI），转成 UTF-8 再出去
static std::string AcpToUtf8(const char* s)
{
    if (s == nullptr)
        return std::string();
    int n = MultiByteToWideChar(CP_ACP, 0, s, -1, nullptr, 0);
    if (n <= 0)
        return std::string();
    std::vector<wchar_t> w(static_cast<size_t>(n), L'\0');
    MultiByteToWideChar(CP_ACP, 0, s, -1, w.data(), n);
    return ToUtf8(w.data());
}

// UTF-8 转宽字符：命令行与 JSON 里的档内路径都是 UTF-8，交给 StormLib 前要落地
static std::wstring ToWide(const char* utf8)
{
    if (utf8 == nullptr)
        return std::wstring();
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, nullptr, 0);
    if (n <= 0)
        return std::wstring();
    std::vector<wchar_t> buf(static_cast<size_t>(n), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8, -1, buf.data(), n);
    return std::wstring(buf.data());
}

static std::string ToLowerAscii(std::string s){
    for (char& c : s)
        if (c >= 'A' && c <= 'Z')
            c = static_cast<char>(c - 'A' + 'a');
    return s;
}

static std::string JsonEscape(const std::string& in)
{
    std::string out;
    out.reserve(in.size() + 16);
    for (unsigned char c : in)
    {
        switch (c)
        {
        case '"':  out += "\\\""; break;
        case '\\': out += "\\\\"; break;
        case '\n': out += "\\n";  break;
        case '\r': out += "\\r";  break;
        case '\t': out += "\\t";  break;
        default:
            if (c < 0x20)
            {
                char t[8];
                std::snprintf(t, sizeof(t), "\\u%04x", c);
                out += t;
            }
            else
            {
                out += static_cast<char>(c);
            }
            break;
        }
    }
    return out;
}

// 系统错误码转文本（中文系统取中文，英文系统取英文），统一出 UTF-8
static std::string SysMessage(DWORD code)
{
    wchar_t* p = nullptr;
    DWORD n = FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM |
                                 FORMAT_MESSAGE_IGNORE_INSERTS,
                             nullptr, code, 0, reinterpret_cast<LPWSTR>(&p), 0, nullptr);
    std::string s;
    if (n != 0 && p != nullptr)
    {
        s = ToUtf8(p);
        LocalFree(p);
        while (!s.empty() && (s.back() == '\r' || s.back() == '\n' || s.back() == ' ' || s.back() == '.'))
            s.pop_back();
    }
    if (s.empty())
    {
        char t[32];
        std::snprintf(t, sizeof(t), "error %lu", static_cast<unsigned long>(code));
        s = t;
    }
    return s;
}

static std::string StormError()
{
    DWORD code = SErrGetLastError();
    if (code == ERROR_SUCCESS)
        code = GetLastError();
    return SysMessage(code);
}

static DWORD StormErrorCode()
{
    DWORD code = SErrGetLastError();
    if (code == ERROR_SUCCESS)
        code = GetLastError();
    return code;
}

// ---------------------------------------------------------------------------
// 输出
// ---------------------------------------------------------------------------

static void Emit(const std::string& json)
{
    std::fwrite(json.data(), 1, json.size(), stdout);
    std::fputc('\n', stdout);
    std::fflush(stdout);
}

static int EmitFailure(const char* command, const std::string& message, DWORD code)
{
    char head[64];
    std::snprintf(head, sizeof(head), "{\"ok\":false,\"command\":\"%s\",", command);
    std::string out = head;
    out += "\"error\":\"" + JsonEscape(message) + "\",";
    out += "\"code\":" + std::to_string(static_cast<unsigned long>(code)) + "}";
    Emit(out);
    return 1;
}

static int EmitSuccess(const char* command, const std::string& body)
{
    char head[64];
    std::snprintf(head, sizeof(head), "{\"ok\":true,\"command\":\"%s\"", command);
    std::string out = head;
    if (!body.empty())
        out += "," + body;
    out += "}";
    Emit(out);
    return 0;
}

static bool FileExists(const std::string& path)
{
    DWORD attr = GetFileAttributesA(path.c_str());
    return attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

// 写操作前把只读属性清掉：修复工具必须能改档，改完不再恢复
static bool ClearReadOnly(const std::string& path)
{
    DWORD attr = GetFileAttributesA(path.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES)
        return false;
    if ((attr & FILE_ATTRIBUTE_READONLY) == 0)
        return true;
    return SetFileAttributesA(path.c_str(), attr & ~FILE_ATTRIBUTE_READONLY) != FALSE;
}

// ---------------------------------------------------------------------------
// 归档打开封装
// ---------------------------------------------------------------------------

// 档头的关键字段（本项目补丁档都是 v1/v2 布局，头部 32~44 字节）
struct HeaderInfo
{
    bool valid = false;
    DWORD headerSize = 0;
    ULONGLONG archiveSize = 0;
    DWORD hashPos = 0;
    DWORD blockPos = 0;
    DWORD blockCount = 0;
    ULONGLONG hiBlockPos = 0;
};

static HeaderInfo ReadHeaderInfo(const std::string& path)
{
    HeaderInfo info;
    HANDLE h = CreateFileA(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE)
        return info;

    unsigned char buffer[64] = {0};
    DWORD got = 0;
    ReadFile(h, buffer, sizeof(buffer), &got, nullptr);
    CloseHandle(h);

    if (got < 32 || buffer[0] != 'M' || buffer[1] != 'P' || buffer[2] != 'Q' || buffer[3] != 0x1A)
        return info;

    std::memcpy(&info.headerSize, buffer + 4, 4);
    DWORD low = 0;
    std::memcpy(&low, buffer + 8, 4);
    info.archiveSize = low;
    std::memcpy(&info.hashPos, buffer + 16, 4);
    std::memcpy(&info.blockPos, buffer + 20, 4);
    std::memcpy(&info.blockCount, buffer + 28, 4);
    // 只有 v2 及以上的头部（>= 44 字节）才有 hi-block 字段，v1 那 8 个字节是文件数据，绝不能碰
    if (got >= 40 && info.headerSize >= 40)
        std::memcpy(&info.hiBlockPos, buffer + 32, 8);

    info.valid = true;
    return info;
}

//By leewheel 20261212 StormLib 9.41 的 SaveMPQTables 在"归档不到 4GB 且文件都不超过 4GB"时
// 不会重写 HiBlockTablePos64，重建表后该字段仍指着旧位置（常已超出文件末尾），
// 结果下次 SFileOpenArchive 直接 ERROR_FILE_CORRUPT（10003/1392 实弹）。
// 这里只在"明确越界 + 归档小于 4GB + 头部确实带该字段"时把它归零 ——
// 0 的语义正是"本档没有高位块表"，与原档 hi 表全 0 的事实一致。
static bool FixStaleHiBlockTable(const std::string& path, std::string& note)
{
    HeaderInfo info = ReadHeaderInfo(path);
    if (!info.valid || info.headerSize < 40)
        return false;

    HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE)
        return false;

    LARGE_INTEGER size;
    GetFileSizeEx(h, &size);
    const ULONGLONG fileSize = static_cast<ULONGLONG>(size.QuadPart);

    //By leewheel 20261212 判据要精确：hi-block 表如果存在，必须紧跟 block 表之后，
    // 所以 HiBlockTablePos64 只能等于 blockPos + blockCount*16（或者 0 表示没有）。
    // 之前只判"越界"，漏掉了"指向档中间"这种情况 —— add 一个条目后旧值落在 block 表区域内，
    // 文件并没变小，越界判据完全不触发，但 StormLib 打开时照样 ERROR_FILE_CORRUPT（实弹）。
    const ULONGLONG expectedHi = static_cast<ULONGLONG>(info.blockPos)
                               + static_cast<ULONGLONG>(info.blockCount) * 16ULL;

    bool fixed = false;
    if (info.hiBlockPos != 0 && fileSize < (4ULL << 30) && info.hiBlockPos != expectedHi)
    {
        ULONGLONG zero = 0;
        DWORD wrote = 0;
        SetFilePointer(h, 32, nullptr, FILE_BEGIN);
        if (WriteFile(h, &zero, sizeof(zero), &wrote, nullptr) && wrote == sizeof(zero))
        {
            fixed = true;
            note = "已归零高位块表偏移（原值 " + std::to_string(info.hiBlockPos) + " 越界）";
        }
    }
    CloseHandle(h);
    return fixed;
}

struct ArchiveOpener
{
    HANDLE hMpq = nullptr;
    bool open(const std::string& path, bool readOnly)
    {
        DWORD flags = readOnly ? MPQ_OPEN_READ_ONLY : 0;
        if (SFileOpenArchive(path.c_str(), 0, flags, &hMpq) != FALSE)
            return true;

        // 只读属性挡住的写操作：清掉属性再试一次
        if (!readOnly && ClearReadOnly(path))
            return SFileOpenArchive(path.c_str(), 0, 0, &hMpq) != FALSE;
        return false;
    }
    ~ArchiveOpener()
    {
        if (hMpq != nullptr)
            SFileCloseArchive(hMpq);
    }
};

//By leewheel 20261212 所有写操作的统一收尾：先关句柄，再修正高位块表偏移。
// 档被写入后长度会变，而 StormLib 对 <4GB 的档不更新 HiBlockTablePos64，
// 残留旧值越过文件末尾时，下次 SFileOpenArchive 就是 ERROR_FILE_CORRUPT（1392 实弹，add/rescue 都踩过）。
static bool FinalizeArchive(ArchiveOpener& op, const std::string& archive, std::string& note)
{
    if (op.hMpq != nullptr)
    {
        SFileCloseArchive(op.hMpq);
        op.hMpq = nullptr;
    }
    return FixStaleHiBlockTable(archive, note);
}

// 枚举归档内全部文件名（依赖档内 (listfile)）
static bool EnumerateNames(HANDLE hMpq, std::vector<std::string>& out, std::string& error)
{
    SFILE_FIND_DATA fd;
    std::memset(&fd, 0, sizeof(fd));
    HANDLE hFind = SFileFindFirstFile(hMpq, "*", &fd, nullptr);
    if (hFind == nullptr)
    {
        DWORD code = SErrGetLastError();
        if (code == ERROR_NO_MORE_FILES)
            error = "归档里没有 (listfile)，无法枚举文件名";
        else
            error = SysMessage(code);
        return false;
    }
    do
    {
        out.push_back(AcpToUtf8(fd.cFileName));
    } while (SFileFindNextFile(hFind, &fd) != FALSE);
    SFileFindClose(hFind);
    return true;
}

// ---------------------------------------------------------------------------
// info：档级概要
// ---------------------------------------------------------------------------

static int CmdInfo(const std::string& file)
{
    if (!FileExists(file))
        return EmitFailure("info", "文件不存在", 2);

    ArchiveOpener op;
    if (!op.open(file, true))
        return EmitFailure("info", StormError(), StormErrorCode());

    DWORD numberOfFiles = 0;
    DWORD maxFileCount = 0;
    ULONGLONG archiveSize = 0;
    ULONGLONG archiveSizeActual = 0;

    SFileGetFileInfo(op.hMpq, SFileMpqNumberOfFiles, &numberOfFiles, sizeof(numberOfFiles), nullptr);
    SFileGetFileInfo(op.hMpq, SFileMpqMaxFileCount, &maxFileCount, sizeof(maxFileCount), nullptr);
    SFileGetFileInfo(op.hMpq, SFileMpqArchiveSize64, &archiveSize, sizeof(archiveSize), nullptr);

    // 磁盘实际字节数（头部记录的 archiveSize 有时不含尾部追加区）
    HANDLE hDisk = CreateFileA(file.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                               nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hDisk != INVALID_HANDLE_VALUE)
    {
        LARGE_INTEGER size;
        if (GetFileSizeEx(hDisk, &size) != FALSE)
            archiveSizeActual = static_cast<ULONGLONG>(size.QuadPart);
        CloseHandle(hDisk);
    }

    std::vector<std::string> names;
    std::string enumError;
    bool hasListfile = EnumerateNames(op.hMpq, names, enumError);

    std::string body;
    body += "\"files\":" + std::to_string(static_cast<unsigned long>(numberOfFiles));
    body += ",\"maxFiles\":" + std::to_string(static_cast<unsigned long>(maxFileCount));
    body += ",\"archiveSize\":" + std::to_string(archiveSize);
    body += ",\"diskSize\":" + std::to_string(archiveSizeActual);
    body += ",\"listed\":" + std::to_string(static_cast<unsigned long>(names.size()));
    body += ",\"hasListfile\":";
    body += hasListfile ? "true" : "false";
    if (!hasListfile)
        body += ",\"listfileError\":\"" + JsonEscape(enumError) + "\"";
    return EmitSuccess("info", body);
}

// ---------------------------------------------------------------------------
// list：逐条名字（每行一个，便于 grep / diff）
// ---------------------------------------------------------------------------

static int CmdList(const std::string& file)
{
    if (!FileExists(file))
        return EmitFailure("list", "文件不存在", 2);

    ArchiveOpener op;
    if (!op.open(file, true))
        return EmitFailure("list", StormError(), StormErrorCode());

    std::vector<std::string> names;
    std::string enumError;
    if (!EnumerateNames(op.hMpq, names, enumError))
        return EmitFailure("list", enumError, StormErrorCode());

    for (const std::string& name : names)
    {
        std::fwrite(name.data(), 1, name.size(), stdout);
        std::fputc('\n', stdout);
    }
    std::fflush(stdout);
    return 0;
}

// ---------------------------------------------------------------------------
// has：条目是否存在（退出码 0 存在 / 1 不存在）
// ---------------------------------------------------------------------------

static int CmdHas(const std::string& file, const std::string& name)
{
    if (!FileExists(file))
        return EmitFailure("has", "文件不存在", 2);

    ArchiveOpener op;
    if (!op.open(file, true))
        return EmitFailure("has", StormError(), StormErrorCode());

    HANDLE hFile = nullptr;
    bool found = SFileOpenFileEx(op.hMpq, name.c_str(), SFILE_OPEN_FROM_MPQ, &hFile) != FALSE;
    DWORD size = 0;
    if (found && hFile != nullptr)
    {
        size = SFileGetFileSize(hFile, nullptr);
        SFileCloseFile(hFile);
    }

    std::string body = "\"name\":\"" + JsonEscape(name) + "\",\"found\":";
    body += found ? "true" : "false";
    body += ",\"size\":" + std::to_string(static_cast<unsigned long>(size));
    return EmitSuccess("has", body);
}

// ---------------------------------------------------------------------------
// read：导出单个条目到磁盘
// ---------------------------------------------------------------------------

static int CmdRead(const std::string& file, const std::string& name, const std::string& outPath, bool verbose)
{
    if (!FileExists(file))
        return EmitFailure("read", "文件不存在", 2);

    ArchiveOpener op;
    if (!op.open(file, true))
        return EmitFailure("read", StormError(), StormErrorCode());

    HANDLE hFile = nullptr;
    if (SFileOpenFileEx(op.hMpq, name.c_str(), SFILE_OPEN_FROM_MPQ, &hFile) == FALSE || hFile == nullptr)
    {
        std::string msg = "归档内没有该条目：" + name + "（" + StormError() + "）";
        return EmitFailure("read", msg, StormErrorCode());
    }

    DWORD high = 0;
    DWORD size = SFileGetFileSize(hFile, &high);
    ULONGLONG total = (static_cast<ULONGLONG>(high) << 32) | size;

    HANDLE hOut = CreateFileA(outPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hOut == INVALID_HANDLE_VALUE)
    {
        SFileCloseFile(hFile);
        return EmitFailure("read", "无法创建输出文件：" + outPath, GetLastError());
    }

    std::vector<char> buffer(256 * 1024);
    ULONGLONG left = total;
    bool ok = true;
    while (left > 0)
    {
        DWORD want = static_cast<DWORD>(left > buffer.size() ? buffer.size() : left);
        DWORD got = 0;
        if (SFileReadFile(hFile, buffer.data(), want, &got, nullptr) == FALSE || got == 0)
        {
            ok = false;
            break;
        }
        DWORD wrote = 0;
        if (WriteFile(hOut, buffer.data(), got, &wrote, nullptr) == FALSE || wrote != got)
        {
            ok = false;
            break;
        }
        left -= got;
    }

    SFileCloseFile(hFile);
    CloseHandle(hOut);

    if (!ok)
    {
        DeleteFileA(outPath.c_str());
        return EmitFailure("read", "读取条目数据失败（" + StormError() + "）", StormErrorCode());
    }

    std::string body = "\"name\":\"" + JsonEscape(name) + "\",\"out\":\"" + JsonEscape(outPath);
    body += "\",\"bytes\":" + std::to_string(total);
    if (verbose)
        std::fprintf(stderr, "已导出 %s (%llu 字节)\n", outPath.c_str(), total);
    return EmitSuccess("read", body);
}

// ---------------------------------------------------------------------------
// 注入：内部登记，不 flush
// ---------------------------------------------------------------------------

struct AddStats
{
    int added = 0;
    int replaced = 0;
    int failed = 0;
    int registered = 0;
    std::vector<std::string> failures;
};

static bool AddOne(HANDLE hMpq, const std::string& diskPath, const std::string& archivedName,
                   bool raw, AddStats& stats, std::string& why)
{
    // 归档里是否已有同名条目：用于统计，同时也决定 REPLACEEXISTING 是否生效
    bool existed = false;
    HANDLE probe = nullptr;
    if (SFileOpenFileEx(hMpq, archivedName.c_str(), SFILE_OPEN_FROM_MPQ, &probe) != FALSE && probe != nullptr)
    {
        existed = true;
        SFileCloseFile(probe);
    }

    DWORD flags = MPQ_FILE_REPLACEEXISTING;
    DWORD compression = MPQ_COMPRESSION_NEXT_SAME;
    if (!raw)
    {
        flags |= MPQ_FILE_COMPRESS;
        compression = MPQ_COMPRESSION_ZLIB;
    }

    if (SFileAddFileEx(hMpq, diskPath.c_str(), archivedName.c_str(), flags, compression,
                       MPQ_COMPRESSION_NEXT_SAME) == FALSE)
    {
        why = StormError();
        stats.failed++;
        stats.failures.push_back(archivedName + "：" + why);
        return false;
    }

    // StormLib 的 SFileAddFileEx 不会自己把名字写进 (listfile)，必须显式登记。
    // 这一步正是以前手写实现里反复出问题的地方，交给库来维护。
    const char* single[1] = {archivedName.c_str()};
    if (SFileAddListFileEntries(hMpq, single, 1) != ERROR_SUCCESS)
    {
        // 登记失败不能让文件白加：记下来，让上层知道名单可能不全
        stats.failures.push_back(archivedName + "：名字未能登记进 (listfile)");
    }
    else
    {
        stats.registered++;
    }

    if (existed)
        stats.replaced++;
    else
        stats.added++;
    return true;
}

static std::string AddStatsJson(const AddStats& stats)
{
    std::string body;
    body += "\"added\":" + std::to_string(stats.added);
    body += ",\"replaced\":" + std::to_string(stats.replaced);
    body += ",\"failed\":" + std::to_string(stats.failed);
    body += ",\"registered\":" + std::to_string(stats.registered);
    body += ",\"failures\":[";
    for (size_t i = 0; i < stats.failures.size(); ++i)
    {
        if (i != 0)
            body += ",";
        body += "\"" + JsonEscape(stats.failures[i]) + "\"";
    }
    body += "]";
    return body;
}

// ---------------------------------------------------------------------------
// add：加/替换单个文件
// ---------------------------------------------------------------------------

static int CmdAdd(const std::string& archive, const std::string& diskPath, const std::string& archivedName,
                  bool raw, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("add", "归档不存在", 2);
    if (!FileExists(diskPath))
        return EmitFailure("add", "源文件不存在：" + diskPath, 2);
    if (archivedName.empty())
        return EmitFailure("add", "归档内路径为空", 2);

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("add", "备份失败：" + backupPath, GetLastError());
    }

    ArchiveOpener op;
    if (!op.open(archive, false))
        return EmitFailure("add", StormError(), StormErrorCode());

    AddStats stats;
    std::string why;
    AddOne(op.hMpq, diskPath, archivedName, raw, stats, why);

    if (SFileFlushArchive(op.hMpq) == FALSE)
        return EmitFailure("add", "写盘失败（flush）：" + StormError(), StormErrorCode());

    if (stats.added + stats.replaced == 0)
        return EmitFailure("add", "注入失败：" + (why.empty() ? StormError() : why), StormErrorCode());

    std::string headerNote;
    const bool headerFixed = FinalizeArchive(op, archive, headerNote);
    bool readable = false;
    {
        ArchiveOpener check;
        readable = check.open(archive, true);
    }

    std::string body = AddStatsJson(stats);
    body += ",\"readable\":";
    body += readable ? "true" : "false";
    body += ",\"headerFixed\":";
    body += headerFixed ? "true" : "false";
    if (!headerNote.empty())
        body += ",\"headerNote\":\"" + JsonEscape(headerNote) + "\"";
    return EmitSuccess("add", body);
}

// ---------------------------------------------------------------------------
// adddir：批量注入目录，归档内路径 = 前缀 + 相对路径
// ---------------------------------------------------------------------------

static void WalkFiles(const std::wstring& dirAbs, const std::wstring& dirRoot, std::vector<std::wstring>& out)
{
    std::wstring pattern = dirAbs + L"\\*";
    WIN32_FIND_DATAW fd;
    HANDLE hFind = FindFirstFileW(pattern.c_str(), &fd);
    if (hFind == INVALID_HANDLE_VALUE)
        return;
    do
    {
        if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0)
            continue;
        std::wstring full = dirAbs + L"\\" + fd.cFileName;
        if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            WalkFiles(full, dirRoot, out);
        else
            out.push_back(full);
    } while (FindNextFileW(hFind, &fd) != FALSE);
    FindClose(hFind);
}

static std::string RelativeArchivedName(const std::wstring& root, const std::wstring& full,
                                        const std::string& prefix)
{
    std::wstring rel = full.substr(root.size());
    while (!rel.empty() && (rel.front() == L'\\' || rel.front() == L'/'))
        rel.erase(rel.begin());
    for (wchar_t& c : rel)
        if (c == L'/')
            c = L'\\';

    std::string tail = ToAcp(rel.c_str());
    if (prefix.empty())
        return tail;
    std::string head = prefix;
    for (char& c : head)
        if (c == '/')
            c = '\\';
    if (!head.empty() && head.back() != '\\')
        head += '\\';
    return head + tail;
}

static int CmdAddDir(const std::string& archive, const std::string& diskDir, const std::string& prefix,
                     bool raw, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("adddir", "归档不存在", 2);

    DWORD attr = GetFileAttributesA(diskDir.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES || (attr & FILE_ATTRIBUTE_DIRECTORY) == 0)
        return EmitFailure("adddir", "源目录不存在：" + diskDir, 2);

    std::wstring root = ToWide(diskDir.c_str());
    std::vector<std::wstring> files;
    WalkFiles(root, root, files);
    if (files.empty())
        return EmitFailure("adddir", "源目录里没有文件：" + diskDir, 2);

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("adddir", "备份失败：" + backupPath, GetLastError());
    }

    ArchiveOpener op;
    if (!op.open(archive, false))
        return EmitFailure("adddir", StormError(), StormErrorCode());

    AddStats stats;
    for (const std::wstring& full : files)
    {
        std::string disk = ToAcp(full.c_str());
        std::string archived = RelativeArchivedName(root, full, prefix);
        if (archived.empty())
            continue;
        std::string why;
        AddOne(op.hMpq, disk, archived, raw, stats, why);
    }

    if (SFileFlushArchive(op.hMpq) == FALSE)
        return EmitFailure("adddir", "写盘失败（flush）：" + StormError(), StormErrorCode());

    std::string headerNote;
    const bool headerFixed = FinalizeArchive(op, archive, headerNote);
    bool readable = false;
    {
        ArchiveOpener check;
        readable = check.open(archive, true);
    }

    std::string body = AddStatsJson(stats);
    body += ",\"readable\":";
    body += readable ? "true" : "false";
    body += ",\"headerFixed\":";
    body += headerFixed ? "true" : "false";
    if (!headerNote.empty())
        body += ",\"headerNote\":\"" + JsonEscape(headerNote) + "\"";
    return EmitSuccess("adddir", body);
}

// ---------------------------------------------------------------------------
// register：把外部清单里的名字登记进 (listfile)
// ---------------------------------------------------------------------------

static int CmdRegister(const std::string& archive, const std::string& namesFile, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("register", "归档不存在", 2);
    if (!FileExists(namesFile))
        return EmitFailure("register", "清单文件不存在：" + namesFile, 2);

    HANDLE hIn = CreateFileA(namesFile.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                             OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hIn == INVALID_HANDLE_VALUE)
        return EmitFailure("register", "无法读取清单文件", GetLastError());

    LARGE_INTEGER size;
    GetFileSizeEx(hIn, &size);
    std::string raw;
    raw.resize(static_cast<size_t>(size.QuadPart));
    DWORD got = 0;
    if (!raw.empty() && ReadFile(hIn, &raw[0], static_cast<DWORD>(raw.size()), &got, nullptr) == FALSE)
    {
        CloseHandle(hIn);
        return EmitFailure("register", "读清单文件失败", GetLastError());
    }
    raw.resize(got);
    CloseHandle(hIn);

    // 去掉 UTF-8 BOM
    if (raw.size() >= 3 && static_cast<unsigned char>(raw[0]) == 0xEF &&
        static_cast<unsigned char>(raw[1]) == 0xBB && static_cast<unsigned char>(raw[2]) == 0xBF)
        raw.erase(0, 3);

    std::vector<std::string> acpNames;
    size_t pos = 0;
    while (pos <= raw.size())
    {
        size_t next = raw.find('\n', pos);
        if (next == std::string::npos)
            next = raw.size();
        std::string line = raw.substr(pos, next - pos);
        pos = next + 1;
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t'))
            line.pop_back();
        while (!line.empty() && (line.front() == ' ' || line.front() == '\t'))
            line.erase(line.begin());
        if (line.empty())
            continue;
        std::wstring wide = ToWide(line.c_str());
        acpNames.push_back(ToAcp(wide.c_str()));
    }

    if (acpNames.empty())
        return EmitFailure("register", "清单里没有可用名字", 2);

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("register", "备份失败：" + backupPath, GetLastError());
    }

    ArchiveOpener op;
    if (!op.open(archive, false))
        return EmitFailure("register", StormError(), StormErrorCode());

    std::vector<const char*> pointers;
    pointers.reserve(acpNames.size());
    for (const std::string& s : acpNames)
        pointers.push_back(s.c_str());

    DWORD added = SFileAddListFileEntries(op.hMpq, pointers.data(), static_cast<DWORD>(pointers.size()));
    if (SFileFlushArchive(op.hMpq) == FALSE)
        return EmitFailure("register", "写盘失败（flush）：" + StormError(), StormErrorCode());

    std::string headerNote;
    const bool headerFixed = FinalizeArchive(op, archive, headerNote);

    std::string body = "\"requested\":" + std::to_string(static_cast<unsigned long>(acpNames.size()));
    body += ",\"added\":" + std::to_string(static_cast<unsigned long>(added));
    body += ",\"headerFixed\":";
    body += headerFixed ? "true" : "false";
    if (!headerNote.empty())
        body += ",\"headerNote\":\"" + JsonEscape(headerNote) + "\"";
    return EmitSuccess("register", body);
}

// ---------------------------------------------------------------------------
// rescues：补齐"有块没名字"的历史遗留条目
//
// 场景：注入工具曾经只写数据、忘了把名字登记进 (listfile)，于是块还在、名字没了，
// Ladik 之类按清单枚举的工具只能显示 File0000001.xxx。
// 做法：拿一份候选名字清单，逐个用 SFileOpenFileEx 去试。
//   能打开 = 这个名字的哈希槽确实指向一个真实块 → 才登记；
//   打不开 = 归档里没有这个东西 → 绝不写进去。
// 因此本命令只补清单，一个字节的数据都不碰，也不可能凭空造出条目。
// By leewheel 20261212
// ---------------------------------------------------------------------------

static bool ReadListfileNames(HANDLE hMpq, std::vector<std::string>& out)
{
    HANDLE hFile = nullptr;
    if (SFileOpenFileEx(hMpq, "(listfile)", SFILE_OPEN_FROM_MPQ, &hFile) == FALSE || hFile == nullptr)
        return false;

    DWORD high = 0;
    DWORD size = SFileGetFileSize(hFile, &high);
    std::string raw(size, '\0');
    DWORD got = 0;
    if (size > 0)
        SFileReadFile(hFile, &raw[0], size, &got, nullptr);
    raw.resize(got);
    SFileCloseFile(hFile);

    size_t pos = 0;
    while (pos <= raw.size())
    {
        size_t next = raw.find('\n', pos);
        if (next == std::string::npos)
            next = raw.size();
        std::string line = raw.substr(pos, next - pos);
        pos = next + 1;
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t'))
            line.pop_back();
        if (!line.empty())
            out.push_back(line);
    }
    return true;
}

static int CmdRescue(const std::string& archive, const std::string& namesFile, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("rescue", "归档不存在", 2);
    if (!FileExists(namesFile))
        return EmitFailure("rescue", "候选名字清单不存在：" + namesFile, 2);

    HANDLE hIn = CreateFileA(namesFile.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                             OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hIn == INVALID_HANDLE_VALUE)
        return EmitFailure("rescue", "无法读取候选清单", GetLastError());

    LARGE_INTEGER fileSize;
    GetFileSizeEx(hIn, &fileSize);
    std::string raw;
    raw.resize(static_cast<size_t>(fileSize.QuadPart));
    DWORD got = 0;
    if (!raw.empty() && ReadFile(hIn, &raw[0], static_cast<DWORD>(raw.size()), &got, nullptr) == FALSE)
    {
        CloseHandle(hIn);
        return EmitFailure("rescue", "读候选清单失败", GetLastError());
    }
    raw.resize(got);
    CloseHandle(hIn);

    if (raw.size() >= 3 && static_cast<unsigned char>(raw[0]) == 0xEF &&
        static_cast<unsigned char>(raw[1]) == 0xBB && static_cast<unsigned char>(raw[2]) == 0xBF)
        raw.erase(0, 3);

    std::vector<std::string> candidates;
    size_t pos = 0;
    while (pos <= raw.size())
    {
        size_t next = raw.find('\n', pos);
        if (next == std::string::npos)
            next = raw.size();
        std::string line = raw.substr(pos, next - pos);
        pos = next + 1;
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t'))
            line.pop_back();
        while (!line.empty() && (line.front() == ' ' || line.front() == '\t'))
            line.erase(line.begin());
        if (!line.empty())
            candidates.push_back(line);
    }
    if (candidates.empty())
        return EmitFailure("rescue", "候选清单里没有可用名字", 2);

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("rescue", "备份失败：" + backupPath, GetLastError());
    }

    ArchiveOpener op;
    if (!op.open(archive, false))
        return EmitFailure("rescue", StormError(), StormErrorCode());

    std::vector<std::string> existing;
    ReadListfileNames(op.hMpq, existing);
    std::set<std::string> known;
    for (const std::string& s : existing)
        known.insert(ToLowerAscii(s));

    int probed = 0;
    int resolvable = 0;
    int added = 0;
    std::vector<std::string> toRegister;   // 本地码页
    std::vector<std::string> registeredUtf;
    std::vector<std::string> unresolvedSample;

    for (const std::string& utf8Name : candidates)
    {
        const std::string lower = ToLowerAscii(utf8Name);
        if (known.count(lower) != 0)
            continue;   // 清单里已经有的名字不用再试

        std::wstring wide = ToWide(utf8Name.c_str());
        std::string acpName = ToAcp(wide.c_str());
        probed++;

        HANDLE hFile = nullptr;
        if (SFileOpenFileEx(op.hMpq, acpName.c_str(), SFILE_OPEN_FROM_MPQ, &hFile) == FALSE || hFile == nullptr)
        {
            if (unresolvedSample.size() < 10)
                unresolvedSample.push_back(utf8Name);
            continue;
        }
        SFileCloseFile(hFile);
        resolvable++;
        toRegister.push_back(acpName);
        registeredUtf.push_back(utf8Name);
        known.insert(lower);
    }

    if (!toRegister.empty())
    {
        std::vector<const char*> pointers;
        pointers.reserve(toRegister.size());
        for (const std::string& s : toRegister)
            pointers.push_back(s.c_str());

        DWORD rc = SFileAddListFileEntries(op.hMpq, pointers.data(),
                                          static_cast<DWORD>(pointers.size()));
        if (rc != ERROR_SUCCESS)
            return EmitFailure("rescue", "登记名字失败：" + SysMessage(rc), rc);

        //By leewheel 20261212 关键一步：SFileAddListFileEntries 只是给条目挂上名字，
        // 它不会把 (listfile) 标记成"待重写"，于是 SFileFlushArchive 直接跳过，
        // 档一个字节都不变（实测 303,070,040 B 前后完全一致，改动根本没落盘）。
        // 直接 SFileAddFileEx 写 (listfile) 也不行：库对内部文件名是硬拒绝（ERROR_INTERNAL_FILE）。
        // 可靠办法是走 SFileSetMaxFileCount —— 它内部会 CheckIfAllFilesKnown → RebuildFileTable
        // → InvalidateInternalFiles，把 (listfile) 置为新，flush 时按整张 file table 重新生成清单。
        // 只重写两张表，不搬运任何文件数据，秒级完成。
        DWORD currentMax = SFileGetMaxFileCount(op.hMpq);
        if (currentMax == 0)
            currentMax = 4096;   // 极端情况兜底：和档头里的哈希表容量一致
        if (SFileSetMaxFileCount(op.hMpq, currentMax) == FALSE)
        {
            DWORD code = StormErrorCode();
            return EmitFailure("rescue", "重排索引表失败：" + SysMessage(code), code);
        }

        added = static_cast<int>(toRegister.size());
    }

    if (SFileFlushArchive(op.hMpq) == FALSE)
        return EmitFailure("rescue", "写盘失败（flush）：" + StormError(), StormErrorCode());

    // 句柄必须关掉再动头部：StormLib 重建表后 hi-block 偏移可能还是旧值
    SFileCloseArchive(op.hMpq);
    op.hMpq = nullptr;

    std::string headerNote;
    const bool headerFixed = FixStaleHiBlockTable(archive, headerNote);

    // 重新打开做终检：档必须能读、清单必须认得出来
    bool readable = false;
    DWORD listedAfter = 0;
    {
        ArchiveOpener check;
        if (check.open(archive, true))
        {
            readable = true;
            std::vector<std::string> after;
            if (ReadListfileNames(check.hMpq, after))
                listedAfter = static_cast<DWORD>(after.size());
        }
    }

    std::string body = "\"existing\":" + std::to_string(static_cast<unsigned long>(existing.size()));
    body += ",\"candidates\":" + std::to_string(static_cast<unsigned long>(candidates.size()));
    body += ",\"probed\":" + std::to_string(probed);
    body += ",\"resolvable\":" + std::to_string(resolvable);
    body += ",\"added\":" + std::to_string(added);
    body += ",\"listedAfter\":" + std::to_string(static_cast<unsigned long>(listedAfter));
    body += ",\"readable\":";
    body += readable ? "true" : "false";
    body += ",\"headerFixed\":";
    body += headerFixed ? "true" : "false";
    if (!headerNote.empty())
        body += ",\"headerNote\":\"" + JsonEscape(headerNote) + "\"";
    body += ",\"addedNames\":[";
    for (size_t i = 0; i < registeredUtf.size() && i < 20; ++i)
    {
        if (i != 0)
            body += ",";
        body += "\"" + JsonEscape(registeredUtf[i]) + "\"";
    }
    body += "],\"unresolvedSample\":[";
    for (size_t i = 0; i < unresolvedSample.size(); ++i)
    {
        if (i != 0)
            body += ",";
        body += "\"" + JsonEscape(unresolvedSample[i]) + "\"";
    }
    body += "]";
    return EmitSuccess("rescue", body);
}

// ---------------------------------------------------------------------------
// repair-header：只修头部高位块表偏移，一个文件字节都不动
//
// 这是"救援"命令：档其实完好，只是 HiBlockTablePos64 还指着写入前的位置，
// 客户端/StormLib 打开时判成 FILE_CORRUPT（1392），游戏直接起不来。
// 本命令只把那个 8 字节字段归零，秒级完成、可反复执行，不改任何条目内容。
// By leewheel 20261212
// ---------------------------------------------------------------------------

static int CmdRepairHeader(const std::string& archive, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("repair-header", "归档不存在", 2);

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("repair-header", "备份失败：" + backupPath, GetLastError());
    }

    HeaderInfo before = ReadHeaderInfo(archive);
    std::string note;
    const bool fixed = FixStaleHiBlockTable(archive, note);

    bool readable = false;
    DWORD listed = 0;
    DWORD files = 0;
    {
        ArchiveOpener check;
        if (check.open(archive, true))
        {
            readable = true;
            SFileGetFileInfo(check.hMpq, SFileMpqNumberOfFiles, &files, sizeof(files), nullptr);
            std::vector<std::string> names;
            std::string enumError;
            if (EnumerateNames(check.hMpq, names, enumError))
                listed = static_cast<DWORD>(names.size());
        }
    }

    std::string body = "\"fixed\":";
    body += fixed ? "true" : "false";
    body += ",\"hiBefore\":" + std::to_string(before.hiBlockPos);
    if (!note.empty())
        body += ",\"note\":\"" + JsonEscape(note) + "\"";
    body += ",\"readable\":";
    body += readable ? "true" : "false";
    body += ",\"files\":" + std::to_string(static_cast<unsigned long>(files));
    body += ",\"listed\":" + std::to_string(static_cast<unsigned long>(listed));
    return EmitSuccess("repair-header", body);
}

// ---------------------------------------------------------------------------
// compact：交给 StormLib 重写整档（去碎片、重建 hash/block 表、刷新 listfile）
// ---------------------------------------------------------------------------

static int CmdCompact(const std::string& archive, bool backup)
{
    if (!FileExists(archive))
        return EmitFailure("compact", "归档不存在", 2);

    // 重写需要等量临时空间，先确认
    ULONGLONG required = 0;
    HANDLE hDisk = CreateFileA(archive.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                               nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hDisk != INVALID_HANDLE_VALUE)
    {
        LARGE_INTEGER size;
        if (GetFileSizeEx(hDisk, &size) != FALSE)
            required = static_cast<ULONGLONG>(size.QuadPart);
        CloseHandle(hDisk);
    }
    ULONGLONG freeBytes = 0;
    std::string dir = archive;
    size_t slash = dir.find_last_of("\\/");
    if (slash != std::string::npos)
        dir = dir.substr(0, slash);
    if (!dir.empty() && GetDiskFreeSpaceExA(dir.c_str(), reinterpret_cast<PULARGE_INTEGER>(&freeBytes), nullptr, nullptr) &&
        freeBytes != 0 && freeBytes < required + (64ULL << 20))
    {
        return EmitFailure("compact", "磁盘剩余空间不足，需要约 " + std::to_string(required + (64ULL << 20)) + " 字节", 2);
    }

    if (backup)
    {
        std::string backupPath = archive + ".bak";
        if (CopyFileA(archive.c_str(), backupPath.c_str(), FALSE) == FALSE)
            return EmitFailure("compact", "备份失败：" + backupPath, GetLastError());
    }

    ArchiveOpener op;
    if (!op.open(archive, false))
        return EmitFailure("compact", StormError(), StormErrorCode());

    DWORD beforeFiles = 0;
    SFileGetFileInfo(op.hMpq, SFileMpqNumberOfFiles, &beforeFiles, sizeof(beforeFiles), nullptr);

    if (SFileCompactArchive(op.hMpq, nullptr, false) == FALSE)
    {
        DWORD code = StormErrorCode();
        // 常见的几种拒绝原因给出可读解释
        std::string msg = "compact 被拒绝：" + SysMessage(code);
        if (code == ERROR_NOT_SUPPORTED)
            msg += "（该档格式不支持重写）";
        else if (code == ERROR_ACCESS_DENIED)
            msg += "（档正被占用或只读）";
        return EmitFailure("compact", msg, code);
    }

    DWORD afterFiles = 0;
    SFileGetFileInfo(op.hMpq, SFileMpqNumberOfFiles, &afterFiles, sizeof(afterFiles), nullptr);

    ULONGLONG afterSize = 0;
    SFileGetFileInfo(op.hMpq, SFileMpqArchiveSize64, &afterSize, sizeof(afterSize), nullptr);

    // 关闭句柄后修正头部：StormLib 对 <4GB 的档不会重写高位块表偏移，
    // 残留的旧值一旦越过文件末尾，下一次打开就是 ERROR_FILE_CORRUPT。
    SFileCloseArchive(op.hMpq);
    op.hMpq = nullptr;
    std::string headerNote;
    const bool headerFixed = FixStaleHiBlockTable(archive, headerNote);

    ArchiveOpener verify;
    std::vector<std::string> names;
    std::string enumError;
    bool readable = false;
    if (verify.open(archive, true))
    {
        readable = true;
        EnumerateNames(verify.hMpq, names, enumError);
    }

    std::string body = "\"filesBefore\":" + std::to_string(static_cast<unsigned long>(beforeFiles));
    body += ",\"filesAfter\":" + std::to_string(static_cast<unsigned long>(afterFiles));
    body += ",\"archiveSize\":" + std::to_string(afterSize);
    body += ",\"listed\":" + std::to_string(static_cast<unsigned long>(names.size()));
    body += ",\"readable\":";
    body += readable ? "true" : "false";
    body += ",\"headerFixed\":";
    body += headerFixed ? "true" : "false";
    if (!headerNote.empty())
        body += ",\"headerNote\":\"" + JsonEscape(headerNote) + "\"";
    return EmitSuccess("compact", body);
}

// ---------------------------------------------------------------------------
// verify：逐条检查可读性（默认只定位 + 取大小，--deep 时把数据读一遍）
// ---------------------------------------------------------------------------

static int CmdVerify(const std::string& archive, bool deep)
{
    if (!FileExists(archive))
        return EmitFailure("verify", "归档不存在", 2);

    ArchiveOpener op;
    if (!op.open(archive, true))
        return EmitFailure("verify", StormError(), StormErrorCode());

    std::vector<std::string> names;
    std::string enumError;
    if (!EnumerateNames(op.hMpq, names, enumError))
        return EmitFailure("verify", enumError, StormErrorCode());

    int openFail = 0;
    int readFail = 0;
    int zeroSize = 0;
    ULONGLONG totalBytes = 0;
    std::vector<std::string> failures;

    std::vector<char> buffer(256 * 1024);
    for (const std::string& utf8Name : names)
    {
        // 名字在归档里是本地码页，转回去查
        std::wstring wide = ToWide(utf8Name.c_str());
        std::string acpName = ToAcp(wide.c_str());

        HANDLE hFile = nullptr;
        if (SFileOpenFileEx(op.hMpq, acpName.c_str(), SFILE_OPEN_FROM_MPQ, &hFile) == FALSE || hFile == nullptr)
        {
            openFail++;
            if (failures.size() < 20)
                failures.push_back(utf8Name + "：打不开（" + StormError() + "）");
            continue;
        }

        DWORD high = 0;
        DWORD size = SFileGetFileSize(hFile, &high);
        ULONGLONG total = (static_cast<ULONGLONG>(high) << 32) | size;
        if (total == 0)
            zeroSize++;
        totalBytes += total;

        if (deep && total > 0)
        {
            ULONGLONG left = total;
            bool ok = true;
            while (left > 0)
            {
                DWORD want = static_cast<DWORD>(left > buffer.size() ? buffer.size() : left);
                DWORD got = 0;
                if (SFileReadFile(hFile, buffer.data(), want, &got, nullptr) == FALSE || got == 0)
                {
                    ok = false;
                    break;
                }
                left -= got;
            }
            if (!ok)
            {
                readFail++;
                if (failures.size() < 20)
                    failures.push_back(utf8Name + "：数据读不出（" + StormError() + "）");
            }
        }

        SFileCloseFile(hFile);
    }

    std::string body = "\"listed\":" + std::to_string(static_cast<unsigned long>(names.size()));
    body += ",\"openFail\":" + std::to_string(openFail);
    body += ",\"readFail\":" + std::to_string(readFail);
    body += ",\"zeroSize\":" + std::to_string(zeroSize);
    body += ",\"totalBytes\":" + std::to_string(totalBytes);
    body += ",\"intact\":";
    body += (openFail == 0 && readFail == 0) ? "true" : "false";
    body += ",\"failures\":[";
    for (size_t i = 0; i < failures.size(); ++i)
    {
        if (i != 0)
            body += ",";
        body += "\"" + JsonEscape(failures[i]) + "\"";
    }
    body += "]";

    int rc = (openFail == 0 && readFail == 0) ? 0 : 1;
    EmitSuccess("verify", body);
    return rc;
}

// ---------------------------------------------------------------------------
// extractall：按档内路径整档导出
// ---------------------------------------------------------------------------

static bool MakeDirsFor(const std::string& path)
{
    size_t slash = path.find_last_of("\\/");
    if (slash == std::string::npos)
        return true;
    std::string dir = path.substr(0, slash);
    if (dir.empty())
        return true;
    std::wstring wide = ToWide(dir.c_str());
    // 逐级创建（CreateDirectoryW 遇到已存在会失败，属正常）
    for (size_t i = 1; i <= wide.size(); ++i)
    {
        if (i == wide.size() || wide[i] == L'\\' || wide[i] == L'/')
        {
            std::wstring part = wide.substr(0, i);
            CreateDirectoryW(part.c_str(), nullptr);
        }
    }
    return true;
}

static int CmdExtractAll(const std::string& archive, const std::string& outDir)
{
    if (!FileExists(archive))
        return EmitFailure("extractall", "归档不存在", 2);
    CreateDirectoryW(ToWide(outDir.c_str()).c_str(), nullptr);

    ArchiveOpener op;
    if (!op.open(archive, true))
        return EmitFailure("extractall", StormError(), StormErrorCode());

    std::vector<std::string> names;
    std::string enumError;
    if (!EnumerateNames(op.hMpq, names, enumError))
        return EmitFailure("extractall", enumError, StormErrorCode());

    int written = 0;
    int failed = 0;
    std::vector<char> buffer(256 * 1024);
    for (const std::string& utf8Name : names)
    {
        std::wstring wide = ToWide(utf8Name.c_str());
        std::string acpName = ToAcp(wide.c_str());

        HANDLE hFile = nullptr;
        if (SFileOpenFileEx(op.hMpq, acpName.c_str(), SFILE_OPEN_FROM_MPQ, &hFile) == FALSE || hFile == nullptr)
        {
            failed++;
            continue;
        }

        std::string target = outDir + "\\" + utf8Name;
        for (char& c : target)
            if (c == '/')
                c = '\\';
        MakeDirsFor(target);

        DWORD high = 0;
        DWORD size = SFileGetFileSize(hFile, &high);
        ULONGLONG total = (static_cast<ULONGLONG>(high) << 32) | size;

        HANDLE hOut = CreateFileA(target.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                                  FILE_ATTRIBUTE_NORMAL, nullptr);
        if (hOut == INVALID_HANDLE_VALUE)
        {
            SFileCloseFile(hFile);
            failed++;
            continue;
        }

        ULONGLONG left = total;
        bool ok = true;
        while (left > 0)
        {
            DWORD want = static_cast<DWORD>(left > buffer.size() ? buffer.size() : left);
            DWORD got = 0;
            if (SFileReadFile(hFile, buffer.data(), want, &got, nullptr) == FALSE || got == 0)
            {
                ok = false;
                break;
            }
            DWORD wrote = 0;
            if (WriteFile(hOut, buffer.data(), got, &wrote, nullptr) == FALSE || wrote != got)
            {
                ok = false;
                break;
            }
            left -= got;
        }

        SFileCloseFile(hFile);
        CloseHandle(hOut);

        if (ok)
            written++;
        else
            failed++;
    }

    std::string body = "\"written\":" + std::to_string(written);
    body += ",\"failed\":" + std::to_string(failed);
    body += ",\"outDir\":\"" + JsonEscape(outDir) + "\"";
    return EmitSuccess("extractall", body);
}

// ---------------------------------------------------------------------------
// 用法
// ---------------------------------------------------------------------------

static int PrintHelp()
{
    std::fputs(
        "mpqtool —— StormLib 命令行封装（By leewheel 20261212）\n"
        "\n"
        "用法：\n"
        "  mpqtool info      <归档>\n"
        "  mpqtool list      <归档>\n"
        "  mpqtool has       <归档> <档内路径>\n"
        "  mpqtool read      <归档> <档内路径> <输出文件>\n"
        "  mpqtool add       <归档> <磁盘文件> <档内路径> [--raw] [--backup]\n"
        "  mpqtool adddir    <归档> <磁盘目录> [档内前缀] [--raw] [--backup]\n"
        "  mpqtool register  <归档> <名字清单.txt> [--backup]\n"
        "  mpqtool rescue    <归档> <候选名字清单.txt> [--backup]\n"
        "  mpqtool repair-header <归档> [--backup]\n"
        "  mpqtool compact   <归档> [--backup]\n"
        "  mpqtool verify    <归档> [--deep]\n"
        "  mpqtool extractall <归档> <输出目录>\n"
        "\n"
        "说明：\n"
        "  --raw     不压缩直接存（默认 zlib 压缩）\n"
        "  --deep    verify 时连数据一起读一遍（慢，但能查出损坏扇区）\n"
        "  --backup  写操作前先复制一份 <归档>.bak\n",
        stdout);
    return 2;
}

// ---------------------------------------------------------------------------
// 入口
// ---------------------------------------------------------------------------

int wmain(int argc, wchar_t** argv)
{
    if (argc < 2)
        return PrintHelp();

    std::vector<std::string> args;   // 本地码页，给 StormLib 用
    std::vector<std::string> argsUtf; // UTF-8，给 JSON 输出用
    for (int i = 1; i < argc; ++i)
    {
        args.push_back(ToAcp(argv[i]));
        argsUtf.push_back(ToUtf8(argv[i]));
    }

    std::string command = ToLowerAscii(args[0]);
    if (command == "-h" || command == "--help" || command == "help")
        return PrintHelp();
    if (command == "/?" || command == "-?")
        return PrintHelp();

    // 收集开关
    bool raw = false;
    bool backup = false;
    bool deep = false;
    std::vector<std::string> positional;   // 本地码页
    std::vector<std::string> positionalU;  // UTF-8
    for (size_t i = 1; i < args.size(); ++i)
    {
        std::string lower = ToLowerAscii(args[i]);
        if (lower == "--raw")
            raw = true;
        else if (lower == "--backup")
            backup = true;
        else if (lower == "--deep")
            deep = true;
        else
        {
            positional.push_back(args[i]);
            positionalU.push_back(argsUtf[i]);
        }
    }

    if (command == "info")
    {
        if (positional.size() < 1)
            return EmitFailure("info", "缺少归档路径", 2);
        return CmdInfo(positional[0]);
    }
    if (command == "list")
    {
        if (positional.size() < 1)
            return EmitFailure("list", "缺少归档路径", 2);
        return CmdList(positional[0]);
    }
    if (command == "has")
    {
        if (positional.size() < 2)
            return EmitFailure("has", "需要：归档 + 档内路径", 2);
        return CmdHas(positional[0], positional[1]);
    }
    if (command == "read")
    {
        if (positional.size() < 3)
            return EmitFailure("read", "需要：归档 + 档内路径 + 输出文件", 2);
        return CmdRead(positional[0], positional[1], positional[2], true);
    }
    if (command == "add")
    {
        if (positional.size() < 3)
            return EmitFailure("add", "需要：归档 + 磁盘文件 + 档内路径", 2);
        return CmdAdd(positional[0], positional[1], positional[2], raw, backup);
    }
    if (command == "adddir")
    {
        if (positional.size() < 2)
            return EmitFailure("adddir", "需要：归档 + 磁盘目录（可选档内前缀）", 2);
        std::string prefix = positional.size() >= 3 ? positional[2] : std::string();
        return CmdAddDir(positional[0], positional[1], prefix, raw, backup);
    }
    if (command == "register")
    {
        if (positional.size() < 2)
            return EmitFailure("register", "需要：归档 + 名字清单", 2);
        return CmdRegister(positional[0], positional[1], backup);
    }
    if (command == "rescue")
    {
        if (positional.size() < 2)
            return EmitFailure("rescue", "需要：归档 + 候选名字清单", 2);
        return CmdRescue(positional[0], positional[1], backup);
    }
    if (command == "repair-header")
    {
        if (positional.size() < 1)
            return EmitFailure("repair-header", "缺少归档路径", 2);
        return CmdRepairHeader(positional[0], backup);
    }
    if (command == "compact")
    {
        if (positional.size() < 1)
            return EmitFailure("compact", "缺少归档路径", 2);
        return CmdCompact(positional[0], backup);
    }
    if (command == "verify")
    {
        if (positional.size() < 1)
            return EmitFailure("verify", "缺少归档路径", 2);
        return CmdVerify(positional[0], deep);
    }
    if (command == "extractall")
    {
        if (positional.size() < 2)
            return EmitFailure("extractall", "需要：归档 + 输出目录", 2);
        return CmdExtractAll(positional[0], positional[1]);
    }

    std::string message = "未知命令：" + command;
    return EmitFailure(command.c_str(), message, 2);
}
