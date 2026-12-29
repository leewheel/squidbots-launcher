using System;
using System.Diagnostics;
using System.IO;

namespace COALauncher.Services;

/// <summary>
/// COA小助手（第三方工具，作者：吃吃）集成：整合包内的 Tools\COAAssistant\COA小助手.exe 是 PySide6 独立程序，
/// 启动器只负责定位与起停进程（不嵌进 WebView2 —— 它是原生窗口，没有网页端口）。
/// 与 DashboardService 的差别：面板有 HTTP 端口可判活，小助手是纯桌面进程，只能按「启动器自己拉起的 PID 还在不在」判断。
/// </summary>
//By leewheel 20261229
public sealed class AssistantService
{
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private Process _child;
    private int _trackedPid;
    private readonly object _gate = new();

    public AssistantService(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    /// <summary>作者署名（老大要求 UI 上写清楚）。</summary>
    public const string AuthorText = "作者：吃吃　QQ：445919061";
    public const string Version = "1.0.0";

    /// <summary>小助手目录：整合包根\Tools\COAAssistant（exe 必须与 _internal 同目录，PySide6 onedir 的硬要求）。</summary>
    public string Folder
    {
        get
        {
            var root = _paths.PackRoot;
            var dir = Path.Combine(root, "Tools", "COAAssistant");
            if (File.Exists(Path.Combine(dir, "COA小助手.exe"))) return dir;
            // 兼容中文目录名变体，避免打包时改了名字就找不到
            foreach (var name in new[] { "COAAssistant", "CoAAssistant", "小助手" })
            {
                var alt = Path.Combine(root, "Tools", name);
                if (File.Exists(Path.Combine(alt, "COA小助手.exe"))) return alt;
            }
            return dir;
        }
    }

    public string Exe => Path.Combine(Folder, "COA小助手.exe");
    public string AddonDir => Path.Combine(Folder, "addon", "CoAAssistant");
    public string LogFile => Path.Combine(Folder, "COA小助手.log");
    public bool Available => File.Exists(Exe);

    /// <summary>启动器自己拉起的进程还活着才算运行中（玩家手动双击开的窗口不认，避免误停别人的）。</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                if (_child == null) return false;
                try { if (!_child.HasExited) return true; } catch { }
                _child = null;
                _trackedPid = 0;
                return false;
            }
        }
    }

    /// <summary>启动小助手。已在本机跑着（启动器拉起的）就直接返回，不重复开。</summary>
    public Process Start()
    {
        if (!Available) throw new InvalidOperationException("整合包里没有 COA小助手（" + Folder + "）。");
        if (IsRunning) return _child;

        var psi = new ProcessStartInfo
        {
            FileName = Exe,
            WorkingDirectory = Folder,   // PySide6 onedir：必须在这个目录里起，否则找不到 _internal
            UseShellExecute = true,      // 用 shell 启动，保证 exe 自己的版本图标/清单生效
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("小助手进程启动失败。");
        lock (_gate)
        {
            _child = p;
            _trackedPid = p.Id;
        }
        _log.Info($"已启动 COA小助手（PID {p.Id}）：{Exe}");
        return p;
    }

    /// <summary>停止小助手：只结束启动器自己拉起的那个 PID，不强杀同名进程。</summary>
    public void Stop()
    {
        Process child;
        int pid;
        lock (_gate)
        {
            child = _child;
            pid = _trackedPid;
            _child = null;
            _trackedPid = 0;
        }
        if (child == null) return;
        try
        {
            if (!child.HasExited) child.CloseMainWindow();   // 先请它正常关（它会保存设置）
            if (!child.WaitForExit(4000)) child.Kill();
            _log.Info("已停止 COA小助手（PID " + pid + "）。");
        }
        catch (Exception ex) { _log.Warn("停止 COA小助手失败：" + ex.Message); }
    }

}