using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace COALauncher.Services;

//By leewheel 20261228 路径守卫：任何写死的绝对路径（LogsDir / DataDir / CoaBots.TalentBuildsPath）一律纠回包内相对路径。
// 背景：老 Node 启动器建的部分国度把 LogsDir/DataDir 写成打包机绝对路径，换目录后日志和 DBC 目录串到别的整合包。
public static class ConfigPathGuard
{
    private static string ReadRaw(string text, string key)
    {
        var m = Regex.Match(text ?? "", $"^[ \\t]*{Regex.Escape(key)}[ \\t]*=[ \\t]*\"?([^\"\\r\\n]+?)\"?[ \\t]*$", RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string RelFrom(string baseDir, string absPath)
        => Path.GetRelativePath(baseDir, absPath).Replace('\\', '/');

    private static bool WriteAtomic(string file, string body, List<string> changes, string label)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            var bak = file + ".bak-pathfix-" + stamp;
            if (!File.Exists(bak)) File.Copy(file, bak);
            File.WriteAllText(file, body, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            changes.Add($"{label} 写盘失败：{ex.Message}");
            return false;
        }
    }

    public static List<string> NormalizeRealm(string serverRoot, string realmKey)
    {
        var changes = new List<string>();
        if (string.IsNullOrWhiteSpace(serverRoot) || string.IsNullOrWhiteSpace(realmKey)) return changes;
        var realmDir = Path.Combine(serverRoot, "Royaumes", realmKey);
        var confDir = Path.Combine(realmDir, "configs");
        if (!Directory.Exists(confDir)) return changes;

        var wsFile = Path.Combine(confDir, "worldserver.conf");
        if (File.Exists(wsFile))
        {
            var text = File.ReadAllText(wsFile, Encoding.UTF8);
            var orig = text;

            var logsBefore = ReadRaw(text, "LogsDir");
            if (!string.Equals(logsBefore, "Logs", StringComparison.Ordinal))
            {
                text = ServerConfigService.WriteValue(text, "LogsDir", "\"Logs\"", "");
                changes.Add($"{realmKey}: LogsDir \"{logsBefore}\" -> \"Logs\"");
            }

            var dataBefore = ReadRaw(text, "DataDir");
            var clientDataAbs = Path.Combine(serverRoot, "ClientData");
            var wantData = RelFrom(realmDir, clientDataAbs);
            if (!string.Equals(dataBefore.Replace('\\', '/'), wantData, StringComparison.OrdinalIgnoreCase))
            {
                text = ServerConfigService.WriteValue(text, "DataDir", $"\"{wantData}\"", "");
                changes.Add($"{realmKey}: DataDir \"{dataBefore}\" -> \"{wantData}\"");
            }

            var manBefore = ReadRaw(text, "Manastorm.NativeDBCPath");
            var manAbs = Path.Combine(serverRoot, "ClientData", "dbc", "Manastorm.dbc");
            if (File.Exists(manAbs))
            {
                var wantMan = RelFrom(realmDir, manAbs);
                if (!string.Equals(manBefore.Replace('\\', '/'), wantMan, StringComparison.OrdinalIgnoreCase))
                {
                    text = ServerConfigService.WriteValue(text, "Manastorm.NativeDBCPath", $"\"{wantMan}\"", "");
                    changes.Add($"{realmKey}: Manastorm.NativeDBCPath \"{manBefore}\" -> \"{wantMan}\"");
                }
            }

            if (text != orig) WriteAtomic(wsFile, text, changes, $"{realmKey} worldserver.conf");
        }

        NormalizeTalentBuilds(Path.Combine(confDir, "modules", "mod_coa_playerbots.conf"), realmDir, serverRoot, realmKey, changes);
        return changes;
    }

    public static List<string> NormalizeMain(string serverRoot)
    {
        var changes = new List<string>();
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot)) return changes;
        var wsFile = Path.Combine(serverRoot, "configs", "worldserver.conf");
        if (File.Exists(wsFile))
        {
            var text = File.ReadAllText(wsFile, Encoding.UTF8);
            var orig = text;

            var logsBefore = ReadRaw(text, "LogsDir");
            if (Path.IsPathRooted(logsBefore))
            {
                var relLogs = RelFrom(serverRoot, logsBefore);
                text = ServerConfigService.WriteValue(text, "LogsDir", $"\"{relLogs}\"", "");
                changes.Add($"main: LogsDir \"{logsBefore}\" -> \"{relLogs}\"");
            }

            var dataBefore = ReadRaw(text, "DataDir");
            if (Path.IsPathRooted(dataBefore))
            {
                var relData = RelFrom(serverRoot, dataBefore);
                text = ServerConfigService.WriteValue(text, "DataDir", $"\"{relData}\"", "");
                changes.Add($"main: DataDir \"{dataBefore}\" -> \"{relData}\"");
            }

            var manBefore = ReadRaw(text, "Manastorm.NativeDBCPath");
            var manAbs = Path.Combine(serverRoot, "ClientData", "dbc", "Manastorm.dbc");
            if (File.Exists(manAbs))
            {
                var wantMan = RelFrom(serverRoot, manAbs);
                if (!string.Equals(manBefore.Replace('\\', '/'), wantMan, StringComparison.OrdinalIgnoreCase))
                {
                    text = ServerConfigService.WriteValue(text, "Manastorm.NativeDBCPath", $"\"{wantMan}\"", "");
                    changes.Add($"main: Manastorm.NativeDBCPath \"{manBefore}\" -> \"{wantMan}\"");
                }
            }

            if (text != orig) WriteAtomic(wsFile, text, changes, "main worldserver.conf");
        }

        NormalizeTalentBuilds(Path.Combine(serverRoot, "configs", "modules", "mod_coa_playerbots.conf"), serverRoot, serverRoot, "main", changes);
        return changes;
    }

    private static void NormalizeTalentBuilds(string file, string cwdDir, string serverRoot, string tag, List<string> changes)
    {
        if (!File.Exists(file)) return;
        var refFile = Path.Combine(serverRoot, "reference", "ascensionsidekick-level-builds.json");
        if (!File.Exists(refFile)) return; // 包内没有该文件时不乱指

        var text = File.ReadAllText(file, Encoding.UTF8);
        var cur = ReadRaw(text, "CoaBots.TalentBuildsPath");
        var want = RelFrom(cwdDir, refFile);
        if (string.Equals(cur.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) return;
        if (!Path.IsPathRooted(cur) && File.Exists(Path.GetFullPath(Path.Combine(cwdDir, cur))) && cur.StartsWith("..", StringComparison.Ordinal))
            return; // 已经是包内有效的相对路径就不强改

        var updated = ServerConfigService.WriteValue(text, "CoaBots.TalentBuildsPath", $"\"{want}\"", "");
        if (updated != text && WriteAtomic(file, updated, changes, $"{tag} mod_coa_playerbots.conf"))
            changes.Add($"{tag}: CoaBots.TalentBuildsPath \"{cur}\" -> \"{want}\"");
    }
}
