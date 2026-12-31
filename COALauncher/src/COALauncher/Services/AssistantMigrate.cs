using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace COALauncher.Services;

/// <summary>
/// By leewheel 20261231 小助手配置迁移 + 客户端目录自动带出（对齐原版 gui_config.json 互通）：
/// 1) AssistantClientDir 为空时，先从运行中的 Ascension/CoA64 进程带出，再从启动器旁的整合包 Client 带出；
/// 2) 玩家用过官方 COA小助手（data/gui_config.json + data/my_cycles）时，一次性把配置与我的循环迁进启动器。
/// </summary>
public static class AssistantMigrate
{
    /// <summary>自动探测客户端目录；找不到返回 ""。</summary>
    public static string DetectClientDir()
    {
        try
        {
            // 1) 运行中的客户端进程（对齐原版 detect_running_client_dir）
            foreach (var name in new[] { "Ascension", "CoA64" })
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
                {
                    try
                    {
                        var exe = p.MainModule?.FileName;
                        if (string.IsNullOrEmpty(exe)) continue;
                        var dir = Path.GetDirectoryName(exe);
                        if (LooksLikeClient(dir)) return dir;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            // 2) 整合包结构：启动器 exe 旁 Client\（exe 在包根）
            var appDir = Path.GetFullPath(Path.GetDirectoryName(Environment.ProcessPath)
                         ?? AppDomain.CurrentDomain.BaseDirectory ?? ".");
            foreach (var cand in new[] { Path.Combine(appDir, "Client"),
                                         Path.Combine(Path.GetDirectoryName(appDir) ?? appDir, "Client") })
                if (LooksLikeClient(cand)) return cand;
        }
        catch { }
        return "";
    }

    private static bool LooksLikeClient(string dir)
        => !string.IsNullOrEmpty(dir) && Directory.Exists(dir)
           && (File.Exists(Path.Combine(dir, "wow.exe")) || Directory.Exists(Path.Combine(dir, "Interface")));

    /// <summary>
    /// 一次性迁移官方小助手数据（gui_config.json + my_cycles）。
    /// 返回迁移说明（没找到官方数据或已迁移过返回 null）。
    /// </summary>
    public static string MigrateOfficial(LauncherSettings cfg, string ourDataDir)
    {
        if (cfg.AssistantMigrated) return null;
        try
        {
            var appDir = Path.GetFullPath(Path.GetDirectoryName(Environment.ProcessPath)
                         ?? AppDomain.CurrentDomain.BaseDirectory ?? ".");
            string src = null;
            foreach (var cand in new[] { Path.Combine(appDir, "COA小助手", "data"),
                                         Path.Combine(appDir, "COA小助手_v1.0.0", "成品", "COA小助手", "data"),
                                         Path.Combine(Path.GetDirectoryName(appDir) ?? appDir, "COA小助手", "data") })
                if (File.Exists(Path.Combine(cand, "gui_config.json"))) { src = cand; break; }
            cfg.AssistantMigrated = true;   // 无论找没找到，只跑一次
            if (src == null) return null;

            JsonElement g;
            try { g = JsonDocument.Parse(File.ReadAllText(Path.Combine(src, "gui_config.json"))).RootElement; }
            catch { return null; }
            if (g.ValueKind != JsonValueKind.Object) return null;

            string S(string k) => g.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            int? I(string k) => g.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : (int?)null;
            bool? B(string k) => g.TryGetProperty(k, out var e)
                ? (e.ValueKind == JsonValueKind.True ? true : e.ValueKind == JsonValueKind.False ? false : (bool?)null)
                : (bool?)null;

            // 配置只在启动器这边还没用过（客户端目录和职业都为空）时才导入，避免覆盖玩家已调好的参数
            bool fresh = string.IsNullOrWhiteSpace(cfg.AssistantClientDir)
                      && string.IsNullOrWhiteSpace(cfg.AssistantActiveClass);
            var imported = new List<string>();
            if (fresh)
            {
                var cd = S("client_dir");
                if (!string.IsNullOrWhiteSpace(cd) && LooksLikeClient(cd)) { cfg.AssistantClientDir = cd; imported.Add("客户端目录"); }
                cfg.AssistantIntervalMs = Math.Clamp(I("interval_ms") ?? cfg.AssistantIntervalMs, 10, 2000);
                cfg.AssistantHoldMs = Math.Clamp(I("hold_ms") ?? cfg.AssistantHoldMs, 0, 2000);
                cfg.AssistantPauseTime = Math.Clamp(I("pause_time") ?? cfg.AssistantPauseTime, 1, 600);
                cfg.AssistantPressMode = Math.Clamp(I("press_mode") ?? cfg.AssistantPressMode, 1, 3);
                cfg.AssistantToggleKey = S("toggle_key") ?? cfg.AssistantToggleKey;
                cfg.AssistantSingleKey = S("single_key") ?? cfg.AssistantSingleKey;
                cfg.AssistantStopKey = S("stop_key") ?? cfg.AssistantStopKey;
                cfg.AssistantStartKey = S("start_key") ?? cfg.AssistantStartKey;
                cfg.AssistantPauseKey = S("pause_key") ?? cfg.AssistantPauseKey;
                cfg.AssistantBackgroundMode = B("background_mode") ?? cfg.AssistantBackgroundMode;
                cfg.AssistantStopOutOfCombat = B("stop_out_of_combat") ?? cfg.AssistantStopOutOfCombat;
                cfg.AssistantActiveClass = S("active_class") ?? cfg.AssistantActiveClass;
                cfg.AssistantActiveCycle = S("active_cycle") ?? cfg.AssistantActiveCycle;
                cfg.AssistantAuthorName = S("author_name") ?? cfg.AssistantAuthorName;
                cfg.AssistantShareUrl = S("share_server_url") ?? cfg.AssistantShareUrl;
                cfg.AssistantShareToken = S("share_server_token") ?? cfg.AssistantShareToken;
                // 每循环独立触发键：{"WARRIOR/循环名": {"single","burst"}}
                if (g.TryGetProperty("cycle_keys", out var ck) && ck.ValueKind == JsonValueKind.Object)
                {
                    foreach (var kv in ck.EnumerateObject())
                    {
                        if (kv.Value.ValueKind != JsonValueKind.Object) continue;
                        string s = kv.Value.TryGetProperty("single", out var e1) && e1.ValueKind == JsonValueKind.String ? e1.GetString() : null;
                        string b = kv.Value.TryGetProperty("burst", out var e2) && e2.ValueKind == JsonValueKind.String ? e2.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(s) || !string.IsNullOrWhiteSpace(b))
                            cfg.AssistantCycleKeys[kv.Name] = new CycleKeyPair
                            {
                                Single = s ?? "",
                                Burst = b ?? "",
                            };
                    }
                    if (cfg.AssistantCycleKeys.Count > 0) imported.Add("循环触发键 " + cfg.AssistantCycleKeys.Count + " 条");
                }
                imported.Add("键位/间隔等参数");
            }

            // 我的循环：整目录合并复制（同名保留现有文件不动）
            int copied = 0;
            var mySrc = Path.Combine(src, "my_cycles");
            if (Directory.Exists(mySrc))
            {
                var myDst = Path.Combine(ourDataDir ?? "", "my_cycles");
                Directory.CreateDirectory(myDst);
                foreach (var f in Directory.EnumerateFiles(mySrc, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(mySrc, f);
                    var target = Path.Combine(myDst, rel);
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(f, target);
                    copied++;
                }
                if (copied > 0) imported.Add("我的循环 " + copied + " 个");
            }

            var desc = "检测到官方 COA小助手 数据，已迁移：" + string.Join("、", imported);
            return imported.Count > 0 ? desc : null;
        }
        catch (Exception ex)
        {
            return "迁移官方小助手数据失败：" + ex.Message;
        }
    }
}
