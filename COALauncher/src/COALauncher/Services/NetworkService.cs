using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

public sealed class NetworkChoice
{
    public string Mode { get; set; } = "local";       // local 仅本机 / open 允许局域网或公网联机
    public string Address { get; set; } = "127.0.0.1";
    public string Name { get; set; } = "AzerothCore";
    public bool Chosen { get; set; }
}

//By leewheel 20261224 主服网络设置（network.cjs 的 readNetwork / applyNetwork）：
//  选择存 Settings\network.json（更新包不会覆盖）；应用到 BindIP、manage.py 的 realmlist 语句与 acore_auth.realmlist id=1 行
//  只针对主服（与原版 network:get/network:save 一致，不分国度）。写 realmlist 库前强制检查端口 != 3396。
public sealed class NetworkService
{
    private static readonly Regex AddressRe = new(@"^(?=.{1,253}$)[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?$");
    private static readonly Regex NameRe = new(@"^[\w '().\-]{1,32}$");

    private readonly AppPaths _paths;
    private readonly RepackSettings _repack;
    private readonly AppLog _log;

    public NetworkService(AppPaths paths, RepackSettings repack, AppLog log)
    {
        _paths = paths; _repack = repack; _log = log;
    }

    public string Root => _paths.ServerDir ?? "";
    private string ChoiceFile => Path.Combine(Root, "Settings", "network.json");
    private string ManagePyFile => Path.Combine(Root, "Scripts", "manage.py");

    public static List<string> LanAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddressIsLoopbackOrLinkLocal(ip.Address.ToString()))
                        list.Add(ip.Address.ToString());
                }
            }
        }
        catch { }
        return list.Distinct().ToList();
    }

    private static bool IPAddressIsLoopbackOrLinkLocal(string ip) => ip.StartsWith("127.") || ip.StartsWith("169.254.");

    private string ConfPath(string name) => Path.Combine(Root, "configs", name);
    private string TemplatePath(string name) => Path.Combine(Root, "Settings", name + ".template");

    public NetworkChoice Read()
    {
        var node = JsonUtil.ReadNode(ChoiceFile) as JsonObject;
        if (node != null)
        {
            var mode = node["mode"]?.ToString() == "open" ? "open" : "local";
            var addr = node["address"]?.GetValue<string>() ?? "127.0.0.1";
            var name = node["name"]?.GetValue<string>() ?? "AzerothCore";
            return new NetworkChoice
            {
                Mode = mode,
                Address = AddressRe.IsMatch(addr) ? addr : "127.0.0.1",
                Name = NameRe.IsMatch(name) ? name : "AzerothCore",
                Chosen = true,
            };
        }
        return CurrentFromFiles();
    }

    private NetworkChoice CurrentFromFiles()
    {
        string ReadSafe(string p) => File.Exists(p) ? File.ReadAllText(p, Encoding.UTF8) : "";
        var bind = Regex.Match(ReadSafe(TemplatePath("worldserver.conf")), @"^[ \t]*BindIP[ \t]*=[ \t]*""([^""]*)""", RegexOptions.Multiline);
        if (!bind.Success) bind = Regex.Match(ReadSafe(ConfPath("worldserver.conf")), @"^[ \t]*BindIP[ \t]*=[ \t]*""([^""]*)""", RegexOptions.Multiline);
        var row = Regex.Match(ReadSafe(ManagePyFile), @"UPDATE acore_auth\.realmlist SET name='([^']*)',address='([^']*)'");
        return new NetworkChoice
        {
            Mode = bind.Success && bind.Groups[1].Value != "127.0.0.1" ? "open" : "local",
            Address = row.Success && AddressRe.IsMatch(row.Groups[2].Value) ? row.Groups[2].Value : "127.0.0.1",
            Name = row.Success && NameRe.IsMatch(row.Groups[1].Value) ? row.Groups[1].Value : "AzerothCore",
            Chosen = false,
        };
    }

    public async Task<string> SaveAsync(string mode, string address, string name)
    {
        mode = mode == "open" ? "open" : "local";
        address = (address ?? "").Trim();
        name = (name ?? "").Trim();
        if (!AddressRe.IsMatch(address)) throw new InvalidOperationException("服务器地址格式不对：填 IP（例如 192.168.1.20）或域名（例如 wow.example.com），不要带 http:// 或端口。");
        if (!NameRe.IsMatch(name)) throw new InvalidOperationException("服务器名字不合规：只能用字母、数字、空格和 . - ( ) ' _ 符号，长度 1~32 个字符。");

        // 先确认要写 realmlist 库时不会写到 3396 发布库；若是 3396，提前拦下整批保存（保持文件与数据库一致）
        var mysqlUp = await IsMysqlUpAsync();
        if (mysqlUp && MysqlPort() == 3396)
            throw new InvalidOperationException("安全红线保护：当前 MySQL 端口为 3396 发布只读库，未写入 realmlist（文件也未修改）。请指向生产库（3395）后再保存网络设置。");

        var chosen = new NetworkChoice { Mode = mode, Address = address, Name = name, Chosen = true };
        JsonUtil.WriteNode(ChoiceFile, new JsonObject { ["mode"] = chosen.Mode, ["address"] = chosen.Address, ["name"] = chosen.Name });
        var changed = ApplyFiles(chosen);

        if (mysqlUp)
        {
            try
            {
                var sql = $"UPDATE acore_auth.realmlist SET name='{SqlEscape(name)}', address='{SqlEscape(address)}' WHERE id=1;";
                var extra = new List<string> { "--database=acore_auth", "-N", "-B", "-e", sql };
                var (code, _, stderr) = await Db().RunAsync("mysql.exe", extra, 30000);
                if (code != 0) throw new InvalidOperationException(stderr.Trim());
            }
            catch (Exception ex) { _log.Warn("写 acore_auth.realmlist 数据库失败：" + ex.Message); return $"网络设置已保存到文件，但写 realmlist 数据库行失败：{ex.Message}（下次开服时会重试应用）"; }
        }

        return mysqlUp
            ? $"已保存「{(mode == "open" ? "开放联机" : "仅本机游玩")}」，已更新 {string.Join("、", changed)} 并写入 realmlist（重启登录服/世界服后完全生效）。"
            : $"已保存「{(mode == "open" ? "开放联机" : "仅本机游玩")}」，已更新 {string.Join("、", changed)}（数据库当前未启动，启动服务器前会自动同步 realmlist）。";
    }

    public List<string> ApplyFiles(NetworkChoice choice)
    {
        var changed = new List<string>();
        void WriteIfChanged(string file, Func<string, string> transform, string label)
        {
            if (!File.Exists(file)) return;
            var before = File.ReadAllText(file, Encoding.UTF8);
            var after = transform(before);
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                File.WriteAllText(file, after, new UTF8Encoding(false));
                changed.Add(label);
            }
        }

        var bindTarget = choice.Mode == "open" ? "0.0.0.0" : "127.0.0.1";
        foreach (var name in new[] { "worldserver.conf", "authserver.conf" })
        {
            foreach (var path in new[] { ConfPath(name), TemplatePath(name) })
            {
                WriteIfChanged(path, t => ServerConfigService.WriteValue(t, "BindIP", $"\"{bindTarget}\"", ""), Path.GetFileName(path));
            }
        }
        // Ra.IP 永远保持 127.0.0.1（远程控制台不对外暴露）
        foreach (var path in new[] { ConfPath("worldserver.conf"), TemplatePath("worldserver.conf") })
        {
            WriteIfChanged(path, t => ServerConfigService.WriteValue(t, "Ra.IP", "\"127.0.0.1\"", ""), Path.GetFileName(path) + " (Ra.IP)");
        }

        WriteIfChanged(ManagePyFile, text =>
        {
            var escapedAddr = choice.Address.Replace("'", "\\'");
            var escapedName = choice.Name.Replace("'", "\\'");
            var re = new Regex(@"UPDATE acore_auth\.realmlist SET name='[^']*',address='[^']*' WHERE id=1");
            if (re.IsMatch(text)) return re.Replace(text, $"UPDATE acore_auth.realmlist SET name='{escapedName}',address='{escapedAddr}' WHERE id=1");
            return text;
        }, "Scripts/manage.py");

        return changed.Count > 0 ? changed.Distinct().ToList() : new List<string> { "Settings/network.json（配置文件已一致）" };
    }

    private MySqlClient Db() => new(Root, MysqlPort());

    private int MysqlPort()
    {
        foreach (var ini in new[] { Path.Combine(Root, "mysql", "my.ini"), Path.Combine(Root, "my.ini") })
            if (File.Exists(ini))
            {
                var m = Regex.Match(File.ReadAllText(ini, Encoding.Default), @"^\s*port\s*=\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var p)) return p;
            }
        return _repack.MysqlPort > 0 ? _repack.MysqlPort : 3395;
    }

    private async Task<bool> IsMysqlUpAsync()
    {
        try
        {
            var (code, _, _) = await Db().RunAsync("mysql.exe", new[] { "-N", "-B", "-e", "SELECT 1" }, 8000);
            return code == 0;
        }
        catch { return false; }
    }

    private static string SqlEscape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");

    //By leewheel 20261224 原版 network:firewall（network.cjs openFirewall）：为登录/世界/各开放国度世界端口放行 TCP 入站
    public string FirewallRulePrefix
    {
        get
        {
            var baseName = Path.GetFileName((Root ?? "Server").TrimEnd('\\', '/'));
            return $"SquidBots {Regex.Replace(baseName, @"[^\w .\-]", "")}";
        }
    }

    public bool CheckFirewallOpen(int authPort, int worldPort)
    {
        // 原版规则名或 COA-Launcher-<port> 任一存在即视为已放行
        var name = FirewallRulePrefix + " ports";
        if (RunNetshSync($"advfirewall firewall show rule name=\"{name}\"", out var out1) == 0 && HasRuleOutput(out1)) return true;
        foreach (var p in new[] { authPort, worldPort })
        {
            if (RunNetshSync($"advfirewall firewall show rule name=\"COA-Launcher-{p}\"", out var outP) == 0 && HasRuleOutput(outP)) continue;
            return false;
        }
        return true;
    }

    private static bool HasRuleOutput(string output) =>
        output.IndexOf("Rule Name", StringComparison.OrdinalIgnoreCase) >= 0 || output.Contains("规则名");

    private static int RunNetshSync(string args, out string output)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("netsh", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default, StandardErrorEncoding = Encoding.Default,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) { output = ""; return -1; }
            var a = p.StandardOutput.ReadToEndAsync();
            var b = p.StandardError.ReadToEndAsync();
            p.WaitForExit(8000);
            output = (a.Result + "\n" + b.Result);
            return p.ExitCode;
        }
        catch (Exception ex) { output = ex.Message; return -1; }
    }

    public async System.Threading.Tasks.Task<string> OpenFirewallAsync(List<int> extraWorldPorts = null)
    {
        var authPort = _repack.AuthPort > 0 ? _repack.AuthPort : 3724;
        var worldPort = _repack.WorldPort > 0 ? _repack.WorldPort : 8085;
        var worlds = new List<int> { worldPort };
        foreach (var p in extraWorldPorts ?? new List<int>()) if (p > 0 && p < 65536 && !worlds.Contains(p)) worlds.Add(p);
        var allPorts = new List<int> { authPort };
        foreach (var p in worlds) if (!allPorts.Contains(p)) allPorts.Add(p);

        var name = FirewallRulePrefix;
        var lines = new List<string>
        {
            $"netsh advfirewall firewall delete rule name=\"{name} ports\" | Out-Null",
            $"netsh advfirewall firewall add rule name=\"{name} ports\" dir=in action=allow protocol=TCP localport={string.Join(",", allPorts)}",
        };
        for (var i = 0; i <= 2; i++) lines.Add($"netsh advfirewall firewall delete rule name=\"{name} program {i}\" | Out-Null");

        // 保留原来的 COA-Launcher-<port> 规则名（诊断页按名字检查，两边都认）
        foreach (var p in new[] { authPort, worldPort })
        {
            lines.Add($"netsh advfirewall firewall delete rule name=\"COA-Launcher-{p}\" | Out-Null");
            lines.Add($"netsh advfirewall firewall add rule name=\"COA-Launcher-{p}\" dir=in action=allow protocol=TCP localport={p}");
        }

        var worldRel = new[] { "worldserver.exe", @"Core\worldserver.exe", @"CoA-Bots\Core\worldserver.exe" }.Where(rel => File.Exists(Path.Combine(Root, rel))).ToList();
        var authRel = new[] { "authserver.exe", @"Core\authserver.exe" }.Where(rel => File.Exists(Path.Combine(Root, rel))).ToList();
        for (var i = 0; i < worldRel.Count; i++)
        {
            var exe = Path.Combine(Root, worldRel[i]);
            lines.Add($"netsh advfirewall firewall add rule name=\"{name} world {i}\" dir=in action=allow program=\"{exe}\" protocol=TCP localport={string.Join(",", worlds)}");
        }
        for (var i = 0; i < authRel.Count; i++)
        {
            var exe = Path.Combine(Root, authRel[i]);
            lines.Add($"netsh advfirewall firewall add rule name=\"{name} auth {i}\" dir=in action=allow program=\"{exe}\" protocol=TCP localport={authPort}");
        }

        var script = Path.Combine(Path.GetTempPath(), $"coa-firewall-{Environment.ProcessId}.ps1");
        File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n", Encoding.UTF8);
        var esc = script.Replace("'", "''");
        var elevate = $"try {{ Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File','{esc}'; exit 0 }} catch {{ exit 1 }}";
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + elevate.Replace("\"", "\\\"") + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
        };
        using var proc = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("无法启动防火墙配置程序。");
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0) throw new InvalidOperationException("防火墙设置被取消或没有拿到管理员权限（请在弹出的 UAC 窗口点「是」）。");
        return $"防火墙规则已添加：放行 TCP {string.Join("、", allPorts)}（登录服 {authPort}，世界服及国度 {string.Join("/", worlds)}）。";
    }
}
//End By leewheel
