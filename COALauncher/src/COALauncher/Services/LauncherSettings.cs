using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace COALauncher.Services;

//By leewheel 20261214 玩家设置：键名与原版 settings.json 保持一致，老配置可以直接沿用
public sealed class LauncherSettings
{
    public string Language { get; set; } = "zh";
    public string StartPage { get; set; } = "play";
    public string Channel { get; set; } = "stable";
    public string Realmlist { get; set; } = "";
    public bool MinimizeOnLaunch { get; set; } = true;
    public bool ReduceMotion { get; set; }
    //By leewheel 20261229 固定配色和两种自动模式的进度分开保存，旧配置缺少模式时保持原配色
    public string ThemeId { get; set; } = ThemeService.DefaultId;
    public string ThemeMode { get; set; } = ThemeService.FixedMode;
    public string ThemeLastRandomId { get; set; } = "";
    public int ThemeCycleIndex { get; set; } // 下次启动时在预设列表中的位置
    //End By leewheel
    //By leewheel 20270101 bug_350：说明类文本字号倍率（只影响说明/提示/标签，按钮/标题/导航不变）
    public double NoteFontScale { get; set; } = FontScaleService.DefaultScale;
    //End By leewheel
    //By leewheel 20261228 「开始游戏」启动的客户端位数：32 = Ascension.exe，64 = CoA64.exe（二选一）
    public string ClientBits { get; set; } = "32";
    //End By leewheel
    //By leewheel 20261230 小助手「选项设置」页参数（键名与原版 coa_qt.py cfg 保持一致，老配置可沿用）
    public string AssistantClientDir { get; set; } = "";
    public string AssistantShareUrl { get; set; } = "";
    public string AssistantShareToken { get; set; } = "";
    public int AssistantIntervalMs { get; set; } = 100;
    public int AssistantHoldMs { get; set; } = 60;
    public string AssistantToggleKey { get; set; } = "F9";
    public string AssistantSingleKey { get; set; } = "F8";
    public string AssistantStopKey { get; set; } = "F11";
    public string AssistantStartKey { get; set; } = "";
    public string AssistantPauseKey { get; set; } = "F10";
    public int AssistantPauseTime { get; set; } = 5;
    public int AssistantPressMode { get; set; } = 2;      // 1..3，原版默认 2（按住连发键自动连续施法）
    public bool AssistantStopOutOfCombat { get; set; } = true;
    public bool AssistantBackgroundMode { get; set; }
    //By leewheel 20261230 每个循环可单独绑定的单发/连发触发键（键 "TOKEN/循环名"，对齐原版 cycle_keys），留空用全局
    public Dictionary<string, CycleKeyPair> AssistantCycleKeys { get; set; } = new();
    //By leewheel 20261230 记住上次选择（对齐原版 active_class / active_cycle / author_name）
    public string AssistantActiveClass { get; set; } = "";
    public string AssistantActiveCycle { get; set; } = "";
    public string AssistantAuthorName { get; set; } = "";
    //By leewheel 20261231 官方 COA小助手 配置/我的循环是否已迁移（一次性）
    public bool AssistantMigrated { get; set; }
    //End By leewheel
    //By leewheel 20261230 网络代理（玩家可自填，绝不写死）：
    //  ProxyMode: auto=自动识别（系统代理/环境变量/常见端口）、manual=只用填写的地址、direct=强制直连
    //  ProxyUrl : 形如 127.0.0.1:7890 或 http://127.0.0.1:7890，玩家各自的梯子端口都不同，由他自己填
    public string ProxyMode { get; set; } = "auto";
    public string ProxyUrl { get; set; } = "";
    //End By leewheel
    public bool AutoCheckAddons { get; set; } = true;
    public bool BetaUpdates { get; set; }
    public bool HideCloseNotice { get; set; }
    public bool TrayOnClose { get; set; }
    public bool Notifications { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartServerOnOpen { get; set; }
    public bool RestartWorldOnCrash { get; set; }
    public bool DailyBackup { get; set; }
    public string LastSeenVersion { get; set; } = "";
    public string LauncherSkipVersion { get; set; } = "";
    //By leewheel 20261224 玩家点过「忽略」的更新包版本（对应原版 settings.ignoredReleases，最多保留 30 个）
    public List<string> IgnoredReleases { get; set; } = new();
    //End By leewheel
    public Dictionary<string, string> InstallPaths { get; set; } = new();
    public List<string> Instances { get; set; } = new();
    public Dictionary<string, bool> Modules { get; set; } = new() { ["squidbots"] = true };

    //By leewheel 20261214 新增：窗口尺寸与上次打开页，方便多显示器玩家
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool WindowMaximized { get; set; }

    //By leewheel 20261230 代理地址规范化：玩家可能填「127.0.0.1:7890」「http://127.0.0.1:7890」甚至带账号密码；
    //  统一补 http:// 前缀，非法则清空（宁可不走代理，也不要用坏地址把下载卡死）
    public static string NormalizeProxyUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        var s = url.Trim();
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return "";
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return "";
        if (string.IsNullOrWhiteSpace(u.Host) || u.Port <= 0) return "";
        return u.ToString();
    }
    //End By leewheel
}

/// <summary>By leewheel 20261230 单条循环的触发键配置（单发/连发）。</summary>
public sealed class CycleKeyPair
{
    public string Single { get; set; } = "";
    public string Burst { get; set; } = "";
}

public sealed class SettingsStore
{
    private readonly string _file;

    public SettingsStore(string file)
    {
        _file = file;
        Current = Load();
    }

    public LauncherSettings Current { get; private set; }
    public string FilePath => _file;

    private LauncherSettings Load()
    {
        var raw = JsonUtil.Read<LauncherSettings>(_file);
        return Sanitize(raw ?? new LauncherSettings());
    }

    public LauncherSettings Reload()
    {
        Current = Load();
        return Current;
    }

    public void Save(LauncherSettings value)
    {
        Current = Sanitize(value);
        JsonUtil.Write(_file, Current);
    }

    public void Patch(Action<LauncherSettings> edit)
    {
        edit(Current);
        Save(Current);
    }

    /// <summary>窗口打开后记录本次自动换色结果：随机记下本次 ID 供下次避开，循环把序号推进到下一套。</summary>
    public void RememberStartupTheme(string appliedId)
    {
        var mode = ThemeService.NormalizeMode(Current.ThemeMode);
        var id = ThemeService.NormalizeId(appliedId);
        if (mode == ThemeService.RandomMode)
        {
            Current.ThemeLastRandomId = id;
            Save(Current);
        }
        else if (mode == ThemeService.CycleMode)
        {
            var used = ThemeService.Presets.FindIndex(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            Current.ThemeCycleIndex = used < 0 ? 0 : (used + 1) % ThemeService.Presets.Count;
            Save(Current);
        }
    }

    private static LauncherSettings Sanitize(LauncherSettings s)
    {
        var langs = new[] { "zh", "en", "ru", "fr" };
        if (!langs.Contains(s.Language)) s.Language = "zh";
        if (s.StartPage != "play" && s.StartPage != "server") s.StartPage = "play";
        if (s.Channel != "stable" && s.Channel != "test") s.Channel = "stable";
        //By leewheel 20261226 非法/未知主题 ID 回退默认科幻青；自动模式与循环序号均做规范化
        s.ThemeId = ThemeService.NormalizeId(s.ThemeId);
        s.ThemeMode = ThemeService.NormalizeMode(s.ThemeMode);
        s.ThemeLastRandomId = ThemeService.IsValidId(s.ThemeLastRandomId) ? ThemeService.NormalizeId(s.ThemeLastRandomId) : "";
        s.ThemeCycleIndex = ((s.ThemeCycleIndex % ThemeService.Presets.Count) + ThemeService.Presets.Count) % ThemeService.Presets.Count;
        s.NoteFontScale = FontScaleService.NormalizeScale(s.NoteFontScale);
        //By leewheel 20261228 客户端位数只认 32 / 64，非法值回退 32 位 Ascension.exe
        if (s.ClientBits != "32" && s.ClientBits != "64") s.ClientBits = "32";
        //End By leewheel
        //By leewheel 20261230 代理模式只认 auto/manual/direct；地址做规范化，非法值清空避免拼出坏 URL
        var proxyMode = (s.ProxyMode ?? "auto").Trim().ToLowerInvariant();
        if (proxyMode != "auto" && proxyMode != "manual" && proxyMode != "direct") proxyMode = "auto";
        s.ProxyMode = proxyMode;
        s.ProxyUrl = LauncherSettings.NormalizeProxyUrl(s.ProxyUrl);
        //End By leewheel
        if (s.WindowWidth < 900 || s.WindowWidth > 8000) s.WindowWidth = 1280;
        if (s.WindowHeight < 620 || s.WindowHeight > 5000) s.WindowHeight = 820;
        //By leewheel 20261230 小助手参数夹到可用范围（间隔太短会把 CPU 打满，按住时长按原版上限 2000ms）
        s.AssistantIntervalMs = Math.Clamp(s.AssistantIntervalMs, 10, 2000);
        s.AssistantHoldMs = Math.Clamp(s.AssistantHoldMs, 0, 2000);
        s.AssistantPauseTime = Math.Clamp(s.AssistantPauseTime, 1, 600);
        s.AssistantPressMode = Math.Clamp(s.AssistantPressMode, 1, 3);
        s.AssistantClientDir = CleanFolder(s.AssistantClientDir);
        s.AssistantCycleKeys ??= new Dictionary<string, CycleKeyPair>();
        s.AssistantCycleKeys = s.AssistantCycleKeys
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null
                         && (!string.IsNullOrWhiteSpace(kv.Value.Single) || !string.IsNullOrWhiteSpace(kv.Value.Burst)))
            .ToDictionary(kv => kv.Key.Trim(),
                kv => new CycleKeyPair { Single = (kv.Value.Single ?? "").Trim().ToUpperInvariant(), Burst = (kv.Value.Burst ?? "").Trim().ToUpperInvariant() });
        s.InstallPaths ??= new Dictionary<string, string>();
        s.InstallPaths = s.InstallPaths
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => CleanFolder(kv.Value));
        s.Instances = (s.Instances ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathRooted(p))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        s.Modules ??= new Dictionary<string, bool>();
        s.IgnoredReleases ??= new List<string>();
        if (!s.Modules.ContainsKey("squidbots")) s.Modules["squidbots"] = true;
        return s;
    }

    // 相对路径（如 Client、Server）照旧接受，但禁止 .. 往外跳
    public static string CleanFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "";
        folder = folder.Trim();
        if (Path.IsPathRooted(folder)) return Path.GetFullPath(folder);
        var parts = folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == ".." || p == ".")) return "";
        return Path.Combine(parts);
    }
}