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

            EnsureMissingDefaults(text, ref text, changes, $"{realmKey} worldserver.conf");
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

            EnsureMissingDefaults(text, ref text, changes, "main worldserver.conf");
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

    //By leewheel 20261228 消除控制台/Server.log「Config: Missing property」告警：
    // 以下键在 C++ 模块 GetOption 中未在 .conf 显式声明就会打印告警并回落到默认值。
    // 这里显式写入的值就是 C++ 原默认值（行为零变化），玩家若已在 .conf 自定义过该键则保留玩家的值不动。
    private static readonly (string Key, string Val)[] MissingDefaults = new (string, string)[]
    {
        ("AiPlayerbot.CoaCombat.WakingTears.Enable", "0"),
        ("Social.RealIdFriends", "0"),
        ("RecruitAFriend.XPBonus", "200"),
        ("CreatureZoneLeash", "1"),
        ("CoA.DungeonDifficulty.Mythic.BossSpellHealthScaling", "1"),
        ("MythicPlus.MarkOfTriumph.GainRate", "1"),
        ("WorldMcp.AgentConnectNotice", "\"小助手已上线，有什么需求都可以和她沟通\""),
        ("WorldMcp.AgentConnectNoticeCooldownSec", "60"),
        //By leewheel 20261228 玩家包内 mod-worldserver-mcp.conf 缺这些键时报 Missing property（指向 worldserver.conf）：
        // 按 .dist / C++ 原默认值补进 worldserver.conf（已有自定义值不覆盖），消除告警。
        ("WorldMcp.Assistant.AllowLiveRelocate", "0"),
        ("WorldMcp.Assistant.ClaimLeaseSeconds", "300"),
        ("WorldMcp.Assistant.Command", "\"小助手\""),
        ("WorldMcp.Assistant.CreatureMaxCount", "40"),
        ("WorldMcp.Assistant.CreatureRadius", "60.0"),
        ("WorldMcp.Assistant.DuplicateWindowSec", "60"),
        ("WorldMcp.Assistant.Enable", "1"),
        ("WorldMcp.Assistant.GoMaxCount", "50"),
        ("WorldMcp.Assistant.GoRadius", "40.0"),
        ("WorldMcp.Assistant.MaxClaimAttempts", "5"),
        ("WorldMcp.Assistant.OfflineConfirmSec", "5"),
        ("WorldMcp.Assistant.ProtectedDbPort", "0"),
        ("WorldMcp.Assistant.RateLimitCount", "10"),
        ("WorldMcp.Assistant.RateLimitWindowSec", "600"),
        ("WorldMcp.RequireAuth", "1"),
        ("WorldMcp.WebhookAllowHosts", "\"127.0.0.1,localhost\""),
        ("WorldMcp.WebhookTimeoutMs", "5000"),
        ("WorldMcp.WorkerThreads", "4"),
        ("AiPlayerbot.CoaHealerHeavyAttackPct", "15"),
        ("AiPlayerbot.RandomBotArenaPairing", "1"),
        ("AiPlayerbot.RandomBotArenaPct", "4"),
        ("AiPlayerbot.RandomBotArenaMaxPctOfLevel60", "15"),
        ("AiPlayerbot.CoaCombat.FightCues.Enable", "0"),
        ("AiPlayerbot.CoaCombat.KillFirst.Enable", "0"),
        ("AiPlayerbot.CoaCombat.BossPools.Enable", "0"),
        ("AiPlayerbot.CoaCombat.KillOrder.Enable", "0"),
        ("AiPlayerbot.CoaCombat.Greench.Enable", "0"),
        ("AiPlayerbot.CoaCombat.BlackrockCaverns.Enable", "1"),
        ("AiPlayerbot.CoaCombat.BuruEggs.Enable", "0"),
        ("AiPlayerbot.CoaCombat.Basalthane.Enable", "0"),
        ("AiPlayerbot.CoaCombat.WorldBossShrines.Enable", "0"),
        ("AiPlayerbot.CoaCombat.WorldBosses.Enable", "0"),
        ("AiPlayerbot.CoaCombat.Atalzul.Enable", "1"),
        ("AiPlayerbot.CoaCombat.CounterHold.Enable", "0"),
        ("AiPlayerbot.CoaCombat.PvpReaction.Enable", "0"),
        ("AiPlayerbot.CoaCombat.QuietWay.Enable", "0"),
        ("AiPlayerbot.CoaCombat.Manastorm.Enable", "0"),
        ("AiPlayerbot.CoaCombat.ZulGurub.HakkarSons.Enable", "0"),
        ("CoA.SpecLoot.SpellPowerChance", "90"),
        ("CoA.SpecLoot.TankStatChance", "75"),
        ("CoA.SpecLoot.HealerStatChance", "75"),
        ("CoA.SpecLoot.FitnessBand", "0.6"),
        ("CoA.SpecLoot.Enable", "1"),
        ("CoA.WinterVeilGreench.ShowLockout", "1"),
        ("AiPlayerbot.CoaCombat.SelfAreaSpells.Enable", "0"),
        ("AiPlayerbot.CoaCombat.AreaSpellsHoldIdle.Enable", "1"),
    };

    private static int EnsureMissingDefaults(string text, ref string outText, List<string> changes, string label)
    {
        outText = text;
        var add = new List<string>();
        foreach (var (k, v) in MissingDefaults)
        {
            var re = new Regex(@"^[ \t]*" + Regex.Escape(k) + @"[ \t]*=", RegexOptions.Multiline);
            if (!re.IsMatch(outText)) add.Add(k + " = " + v);
        }
        if (add.Count == 0) return 0;
        var eol = outText.Contains("\r\n") ? "\r\n" : "\n";
        outText = outText.TrimEnd('\r', '\n') + eol + eol
            + "# [launcher] 显式补齐模块默认参数，消除 Config: Missing property 告警（值为 C++ 原默认值）" + eol
            + string.Join(eol, add) + eol;
        changes.Add($"{label}: 补齐 {add.Count} 个缺失默认配置键（消除 Missing property）");
        return add.Count;
    }
}
