using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace COALauncher.Services.Assistant;

/// <summary>
/// By leewheel 20261230 循环步骤启用/禁用持久化（对齐原版 engine/coa_engine.py
/// load_cycle_disabled / get_disabled_steps / set_disabled_steps）：
/// 文件 assistant\cycle_disabled.json，格式 {"version":1,"cycles":{"TOKEN/循环名":[步骤号,...]}}。
/// </summary>
public static class CycleControl
{
    private sealed class DisabledFile
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("cycles")] public Dictionary<string, List<int>> Cycles { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FilePath(string dataDir) => Path.Combine(dataDir ?? "", "cycle_disabled.json");
    public static string KeyOf(string classToken, string cycleName) => $"{classToken}/{cycleName}";

    public static Dictionary<string, List<int>> LoadAll(string dataDir)
    {
        var result = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var p = FilePath(dataDir);
            if (!Directory.Exists(dataDir) || !File.Exists(p)) return result;
            var text = File.ReadAllText(p, System.Text.Encoding.UTF8).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text)) return result;
            var doc = JsonSerializer.Deserialize<DisabledFile>(text, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            if (doc?.Cycles == null) return result;
            foreach (var kv in doc.Cycles)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                var nums = kv.Value.Where(x => x > 0).Distinct().OrderBy(x => x).ToList();
                if (nums.Count > 0) result[kv.Key.Trim()] = nums;
            }
        }
        catch { /* 坏文件/不存在按空处理，与原版一致 */ }
        return result;
    }

    public static HashSet<int> Get(string dataDir, string classToken, string cycleName)
    {
        var all = LoadAll(dataDir);
        var key = KeyOf(classToken, cycleName);
        foreach (var kv in all)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return new HashSet<int>(kv.Value);
        return new HashSet<int>();
    }

    public static bool Set(string dataDir, string classToken, string cycleName, IEnumerable<int> nums)
    {
        try
        {
            var all = LoadAll(dataDir);
            var key = KeyOf(classToken, cycleName);
            // 去掉旧键（大小写不敏感）
            foreach (var k in all.Keys.Where(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)).ToList())
                all.Remove(k);
            var vals = (nums ?? Enumerable.Empty<int>()).Where(x => x > 0).Distinct().OrderBy(x => x).ToList();
            if (vals.Count > 0) all[key] = vals;
            Directory.CreateDirectory(dataDir);
            var p = FilePath(dataDir);
            var tmp = p + ".tmp";
            var json = JsonSerializer.Serialize(new DisabledFile
            {
                Version = 1,
                Cycles = all.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(x => x).ToList()),
            }, Opt);
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            File.Move(tmp, p, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>By leewheel 20261230 热键/键位格式校验（对齐原版 gui/coa_qt.py valid_hotkey）。</summary>
public static class HotkeyUtil
{
    private static readonly Regex Re = new(
        @"^(?:(?:ALT|CTRL|SHIFT)-)?(?:[A-Z0-9]|F(?:[1-9]|1[0-2])|TAB|SPACE|ENTER|ESC)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>allowSingle=true 允许单键（F9）；false 必须带单修饰键（ALT-X），用于技能/宏键位。</summary>
    public static bool IsValid(string combo, bool allowSingle = true)
    {
        var v = (combo ?? "").Trim().ToUpperInvariant();
        if (v.Length == 0 || v == "ALT-F4") return false;
        if (!Re.IsMatch(v)) return false;
        if (!allowSingle && !v.Contains('-')) return false;
        return true;
    }

    /// <summary>全局热键集合（连发/单发/中止/启动/暂停，暂停支持分号分隔多键）。</summary>
    public static HashSet<string> GlobalCombos(LauncherSettings cfg)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cfg == null) return set;
        foreach (var v in new[] { cfg.AssistantToggleKey, cfg.AssistantSingleKey, cfg.AssistantStopKey, cfg.AssistantStartKey })
            if (!string.IsNullOrWhiteSpace(v)) set.Add(v.Trim().ToUpperInvariant());
        foreach (var part in (cfg.AssistantPauseKey ?? "").Split(';', '|', ',', '，', '；'))
            if (!string.IsNullOrWhiteSpace(part)) set.Add(part.Trim().ToUpperInvariant());
        return set;
    }
}
