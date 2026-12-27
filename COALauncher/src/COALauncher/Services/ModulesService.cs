using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace COALauncher.Services;

//By leewheel 20261214 模块开关服务（对齐原版 launcher/src/modules.cjs 的行为）：
// 原版把「模块」页做成一堆开关，值都住在服务端 configs\modules\*.conf 里（没有 .conf 就读 .conf.dist，
// 第一次拨开关时从 .dist 复制一份出来）。这里按同样的规则扫真实存在的 conf，列出所有 `xxx.Enable = 0/1` 开关，
// 拨动时只改那一行、先留 .bak 备份，并提示需要重启世界服才生效。
public sealed class ModulesService
{
    private readonly AppPaths _paths;
    private readonly AppLog _log;

    public ModulesService(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    private static readonly Regex SwitchLine = new(@"^\s*([A-Za-z][\w.\-]*\.Enable)\s*=\s*([01])\s*$", RegexOptions.Compiled);
    private static readonly Regex AnySwitch = new(@"^\s*([A-Za-z][\w.\-]*\.(?:Enable|Enable[A-Za-z]*))\s*=\s*([01])\s*$", RegexOptions.Compiled);

    /// <summary>模块配置目录（发布版在 Server\configs\modules，旧包可能在整包根下）。</summary>
    public string Folder
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(_paths.ServerDir, "configs", "modules"),
                Path.Combine(_paths.PackRoot, "configs", "modules"),
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }
    }

    public bool Available => Directory.Exists(Folder);

    public sealed class Switch
    {
        public string Key { get; init; } = "";
        public bool Enabled { get; init; }
        public string Hint { get; init; } = "";
    }

    public sealed class ModuleInfo
    {
        public string Name { get; init; } = "";
        public string File { get; init; } = "";
        public string FullPath { get; init; } = "";
        public bool Enabled { get; init; }
        public int SwitchCount { get; init; }
        public int EnabledCount { get; init; }
        public string Source { get; init; } = "conf";
        public IReadOnlyList<Switch> Switches { get; init; } = Array.Empty<Switch>();
    }

    /// <summary>扫一遍所有模块配置，返回模块清单（跳过备份文件）。</summary>
    public List<ModuleInfo> Scan()
    {
        var result = new List<ModuleInfo>();
        if (!Available) return result;

        foreach (var file in Directory.GetFiles(Folder, "*.conf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Contains(".bak", StringComparison.OrdinalIgnoreCase)) continue;

            var text = SafeRead(file);
            var source = "conf";
            if (text == null)
            {
                var dist = file + ".dist";
                text = SafeRead(dist);
                source = "dist";
            }
            if (text == null) continue;

            var switches = new List<Switch>();
            foreach (var line in text.Split('\n'))
            {
                var m = AnySwitch.Match(line);
                if (!m.Success) continue;
                var key = m.Groups[1].Value;
                var on = m.Groups[2].Value == "1";
                if (switches.Any(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase))) continue;
                switches.Add(new Switch { Key = key, Enabled = on, Hint = Truncate(Comment(line), 90) });
            }

            var enabled = switches.Count(s => s.Enabled);
            result.Add(new ModuleInfo
            {
                Name = DisplayName(name, switches),
                File = Path.GetFileName(file),
                FullPath = file,
                Enabled = switches.Count > 0 && enabled == switches.Count,
                SwitchCount = switches.Count,
                EnabledCount = enabled,
                Source = source,
                Switches = switches,
            });
        }
        return result;
    }

    /// <summary>拨一个开关：写 .conf（没有就从 .dist 复制），改完保留 .bak 备份。</summary>
    public string Toggle(ModuleInfo module, string key, bool value)
    {
        if (module == null) throw new InvalidOperationException("没有选中模块。");
        var file = module.FullPath;
        var text = SafeRead(file);
        if (text == null)
        {
            var dist = file + ".dist";
            text = SafeRead(dist) ?? throw new InvalidOperationException($"找不到 {module.File}，也没有 {module.File}.dist 可以复制。");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        }
        else
        {
            // 备份一份，方便玩家自己改回去
            var bak = file + ".bak-" + DateTime.Now.ToString("yyyy-MM-ddTHH-mm-ss");
            try { File.Copy(file, bak, true); } catch { /* 备份失败不挡道 */ }
        }

        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var hit = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var m = AnySwitch.Match(lines[i]);
            if (!m.Success || !string.Equals(m.Groups[1].Value, key, StringComparison.OrdinalIgnoreCase)) continue;
            lines[i] = Regex.Replace(lines[i], @"=\s*[01]\s*$", value ? "= 1" : "= 0");
            hit = true;
            break;
        }
        if (!hit) throw new InvalidOperationException($"{module.File} 里找不到 {key}。");

        File.WriteAllText(file, string.Join("\r\n", lines), new UTF8Encoding(false));
        _log.Info($"模块开关：{module.File} 的 {key} 改为 {(value ? "开" : "关")}");
        return $"{key} 已{(value ? "打开" : "关闭")}，重启世界服后生效。";
    }

    private static string SafeRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    private static string Comment(string line)
    {
        var index = line.IndexOf('#');
        return index > 0 ? line[(index + 1)..].Trim() : "";
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    // 模块名尽量取得好认：先看开关键前缀，再看文件名
    private static string DisplayName(string file, List<Switch> switches)
    {
        var prefix = switches.Select(s => s.Key.Split('.')[0]).FirstOrDefault() ?? "";
        var pretty = prefix.Replace("_", " ").Trim();
        if (string.IsNullOrWhiteSpace(pretty)) pretty = file.Replace("mod_", "").Replace("mod-", "").Replace("_", " ").Trim();
        return pretty;
    }
}