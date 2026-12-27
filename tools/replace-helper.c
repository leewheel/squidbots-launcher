//By leewheel 2026年11月6日 启动器替换助手（替代“边跑边换”的错误做法）：
// 正在运行的 exe 既不能改名也不能覆盖；但**进程退出后**改名是可以的。
// 所以更新时把新 exe + 本助手放到根目录，由助手等旧进程退出后：
//   旧 CoA启动器.exe 改名 CoA启动器.old.exe → 新 exe 改名 CoA启动器.exe → 需要时重启它。
// 用法：launcher-replace.exe <旧PID> <新exe> <目标exe> [restart]
// 中文路径靠 wmain + 命令行 UTF-16 自然支持；日志写到 launcher-replace.log 便于排查。
//End By leewheel
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>

static void logLine(const wchar_t* format, ...) {
    FILE* file = NULL;
    if (_wfopen_s(&file, L"launcher-replace.log", L"a, ccs=UTF-8") != 0 || !file) return;
    va_list args;
    va_start(args, format);
    vfwprintf(file, format, args);
    va_end(args);
    fwprintf(file, L"\n");
    fclose(file);
}

static BOOL isRunning(DWORD pid) {
    if (!pid) return FALSE;
    HANDLE handle = OpenProcess(SYNCHRONIZE, FALSE, pid);
    if (!handle) return FALSE;
    DWORD waited = WaitForSingleObject(handle, 0);
    CloseHandle(handle);
    return waited == WAIT_TIMEOUT;
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 4) {
        logLine(L"[replace] 参数不足：需要 <旧PID> <新exe> <目标exe> [restart]");
        return 2;
    }
    DWORD oldPid = (DWORD)_wtoi(argv[1]);
    const wchar_t* newExe = argv[2];
    const wchar_t* target = argv[3];
    BOOL restart = argc > 4 && _wtoi(argv[4]) != 0;

    logLine(L"[replace] 开始：旧PID=%lu 新=%ls 目标=%ls 重启=%d", oldPid, newExe, target, restart ? 1 : 0);

    // 等旧启动器退出（最多 10 分钟）
    for (int i = 0; i < 1200 && isRunning(oldPid); i++) Sleep(500);
    Sleep(300);

    wchar_t legacy[MAX_PATH];
    // 备份名统一成 “CoA启动器.old.exe”：去掉 .exe 再拼，别产生 CoA启动器.exe.old.exe 这种别扭名字
    wcscpy_s(legacy, MAX_PATH, target);
    size_t length = wcslen(legacy);
    if (length > 4 && _wcsicmp(legacy + length - 4, L".exe") == 0) legacy[length - 4] = L'\0';
    wcscat_s(legacy, MAX_PATH, L".old.exe");

    // 上一轮的备份先删掉；删不掉就换个名字，避免挡住这次替换
    if (!DeleteFileW(legacy)) {
        wchar_t alt[MAX_PATH];
        _snwprintf_s(alt, MAX_PATH, _TRUNCATE, L"%ls.%lu.old.exe", target, GetTickCount());
        MoveFileExW(legacy, alt, MOVEFILE_REPLACE_EXISTING);
    }

    //By leewheel 2026年11月12日 改名失败不再一次放弃：玩家可能刚把旧启动器重新打开（目标被占用），
    // 或杀软短暂握住句柄——每 0.5 秒重试一次、最多 10 分钟，文件一空闲就换上。
    // 一直占着就放弃并保留 .new.exe，下次退出再换（绝不让玩家没有启动器）。
    BOOL renamedOld = FALSE;
    for (int i = 0; i < 1200 && !renamedOld; i++) {
        renamedOld = MoveFileExW(target, legacy, MOVEFILE_REPLACE_EXISTING);
        if (!renamedOld) {
            if (i == 0) logLine(L"[replace] 旧 exe 改名失败（可能启动器被重新打开），错误码 %lu，每 0.5 秒重试最多 10 分钟", GetLastError());
            Sleep(500);
        }
    }
    if (!renamedOld) {
        logLine(L"[replace] 旧 exe 改名重试超时，放弃（保留 .new.exe，下次退出再换）");
        return 3;
    }

    //By leewheel 2026年11月12日 新 exe 改名同样重试（.new.exe 可能正被杀软扫描占用），失败回滚旧 exe
    BOOL renamedNew = FALSE;
    for (int i = 0; i < 1200 && !renamedNew; i++) {
        renamedNew = MoveFileExW(newExe, target, MOVEFILE_REPLACE_EXISTING);
        if (!renamedNew) {
            if (i == 0) logLine(L"[replace] 新 exe 改名失败，错误码 %lu，每 0.5 秒重试最多 10 分钟", GetLastError());
            Sleep(500);
        }
    }
    if (!renamedNew) {
        // 新 exe 改名重试超时就先把旧的挪回去，别让玩家没启动器
        MoveFileExW(legacy, target, MOVEFILE_REPLACE_EXISTING);
        logLine(L"[replace] 新 exe 改名重试超时，错误码 %lu（已回滚）", GetLastError());
        return 4;
    }

    logLine(L"[replace] 替换完成");
    if (restart) {
        STARTUPINFOW si = { sizeof(si) };
        PROCESS_INFORMATION pi = { 0 };
        if (CreateProcessW(target, NULL, NULL, NULL, FALSE, 0, NULL, NULL, &si, &pi)) {
            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
            logLine(L"[replace] 已重启启动器");
        }
    }
    return 0;
}
