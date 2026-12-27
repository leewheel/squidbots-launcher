//By leewheel 20261227 更新包 configs/configs.patch.json 增量配置补丁执行器（对齐原版 config-patch.cjs）：
//  以前 WPF 只把这个 json 当普通文件拷进 Server\configs 却从不执行，导致机器人版本行（3.6.1）和新参数都没写进 conf。
//  · line：首个 trimStart 后以 prefix 开头的行整行替换为 prefix+value（用于机器人版本等必须随包刷新的行）；
//  · set：找到 key = ... 默认保留玩家现值不动，仅 force:true 时替换值（保留行首缩进、等号与尾部 # 注释）；
//         找不到 key 时插到 anchor 键所在行之后，无 anchor 则追加到末尾（附 # 由启动器补齐 注释）；
//  · 严格限制目标路径在 serverRoot 内（防 .. 越界）；有实际改动才写盘，写前留 .bak-yyyyMMdd-HHmmss，UTF-8 无 BOM。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace COALauncher.Services;

public static class ConfigPatchApplier
{
    public static (int Files, int Keys) Apply(string serverRoot, string patchFile, AppLog log = null)
    {
        if (string.IsNullOrEmpty(patchFile) || !File.Exists(patchFile)) return (0, 0);
        if (string.IsNullOrEmpty(serverRoot) || !Directory.Exists(serverRoot)) return (0, 0);

        JsonObject root;
        try { root = JsonNode.Parse(File.ReadAllText(patchFile, Encoding.UTF8)) as JsonObject; }
        catch (Exception ex) { throw new InvalidOperationException($"读取配置补丁 configs.patch.json 失败：{ex.Message}"); }
        if (root?["files"] is not JsonArray files) return (0, 0);

        var rootFull = Path.GetFullPath(serverRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var appliedFiles = 0;
        var appliedKeys = 0;

        foreach (var fileNode in files)
        {
            if (fileNode is not JsonObject f) continue;
            var relPath = f["path"]?.GetValue<string>() ?? "";
            var entries = f["entries"] as JsonArray;
            if (string.IsNullOrWhiteSpace(relPath) || entries == null || entries.Count == 0) continue;

            var target = Path.GetFullPath(Path.Combine(serverRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"配置补丁里的目标路径越界（不允许写到模拟器目录外）：{relPath}");
            if (!File.Exists(target)) continue;

            var text = File.ReadAllText(target, Encoding.UTF8);
            var (next, changes) = ApplyEntries(text, entries);
            if (changes.Count == 0) continue;

            try { File.Copy(target, $"{target}.bak-{stamp}", true); } catch { }
            File.WriteAllText(target, next, new UTF8Encoding(false));
            appliedFiles++;
            appliedKeys += changes.Count;
            log?.Info($"配置增量补丁：{relPath} 更新 {changes.Count} 处");
        }
        return (appliedFiles, appliedKeys);
    }

    public static (string Text, List<string> Changed) ApplyEntries(string text, JsonArray entries)
    {
        var eol = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var changed = new List<string>();

        foreach (var node in entries)
        {
            if (node is not JsonObject entry) continue;
            var mode = entry["mode"]?.GetValue<string>() ?? "";
            if (mode == "line")
            {
                var prefix = entry["prefix"]?.GetValue<string>() ?? "";
                if (prefix.Length == 0) continue;
                var value = entry["value"]?.GetValue<string>() ?? "";
                var index = lines.FindIndex(l => l.TrimStart().StartsWith(prefix, StringComparison.Ordinal));
                if (index < 0) continue;
                var nextLine = prefix + value;
                if (lines[index] != nextLine) { lines[index] = nextLine; changed.Add(nextLine); }
                continue;
            }

            if (mode != "set") continue;
            var key = entry["key"]?.GetValue<string>() ?? "";
            if (key.Length == 0) continue;
            var val = entry["value"]?.GetValue<string>() ?? "";
            var force = false;
            try { force = entry["force"]?.GetValue<bool>() == true; } catch { }
            var keyRe = new Regex(@"^\s*" + Regex.Escape(key) + @"\s*=", RegexOptions.CultureInvariant);
            var rowIndex = lines.FindIndex(l => keyRe.IsMatch(l));
            if (rowIndex >= 0)
            {
                if (!force) continue; // 玩家已调过的值保留，只有补丁显式 force:true 才覆盖
                var parts = SplitAssignment(lines[rowIndex], key);
                if (parts == null) continue;
                var nextLine = parts.Value.Head + val + parts.Value.Tail;
                if (lines[rowIndex] != nextLine) { lines[rowIndex] = nextLine; changed.Add($"{key} = {val}"); }
                continue;
            }

            var anchor = entry["anchor"]?.GetValue<string>() ?? "";
            var anchorIndex = -1;
            if (anchor.Length > 0)
            {
                var anchorRe = new Regex(@"^\s*" + Regex.Escape(anchor) + @"\s*=", RegexOptions.CultureInvariant);
                anchorIndex = lines.FindIndex(l => anchorRe.IsMatch(l));
            }
            var inserted = $"{key} = {val}";
            if (anchorIndex >= 0) lines.Insert(anchorIndex + 1, inserted);
            else { lines.Add(""); lines.Add($"# 由启动器补齐：{key}"); lines.Add(inserted); }
            changed.Add($"{key} = {val}（新增）");
        }

        return (lines.Count == 0 ? "" : string.Join(eol, lines), changed);
    }

    private static (string Head, string Tail)? SplitAssignment(string line, string key)
    {
        var m = Regex.Match(line, @"^(\s*" + Regex.Escape(key) + @"\s*=\s*)([^#\r\n]*?)(\s*(?:#.*)?)$");
        if (!m.Success) return null;
        return (m.Groups[1].Value, m.Groups[3].Value);
    }
}
