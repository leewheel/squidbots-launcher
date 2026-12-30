using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261228 命令行 API：COALauncher.exe --cli <command> [选项] [--out <json文件>]
// 供运维与自动化（门禁测试等）直接调用启动器内部服务：查状态、启停指定服务/国度、读写配置、同步相对路径配置、发控制台/RA 命令。
// 无头运行：不建主窗口、不占单实例互斥锁、不起后台跟随/省电定时器。
public static class CliCommandRunner
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int dwProcessId);
    private const int AttachParentProcess = -1;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class CliArgs
    {
        public string Command = "help";
        public readonly Dictionary<string, string> Opts = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Positional = new();

        public string Get(string key, string def = "") => Opts.TryGetValue(key, out var v) ? v : def;
        public bool Flag(string key) => Opts.TryGetValue(key, out var v) && (v == "" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" || v.Equals("yes", StringComparison.OrdinalIgnoreCase));
        public int Int(string key, int def) => int.TryParse(Get(key, ""), out var n) ? n : def;
    }

    public static void WriteLastError(Exception ex, string[] args)
    {
        try
        {
            var parsed = Parse(args);
            var obj = new JsonObject { ["ok"] = false, ["error"] = ex.ToString(), ["command"] = parsed.Command };
            Emit(parsed.Get("out", ""), obj);
        }
        catch { }
    }

    public static async Task<int> RunAsync(string[] rawArgs)
    {
        AttachConsole(AttachParentProcess);
        var a = Parse(rawArgs);
        var sw = Stopwatch.StartNew();
        JsonObject result;
        try
        {
            var services = AppServices.Create(headlessCli: true);
            result = await DispatchAsync(services, a).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new JsonObject { ["ok"] = false, ["command"] = a.Command, ["error"] = ex.Message, ["detail"] = ex.ToString() };
        }
        result["elapsedMs"] = sw.ElapsedMilliseconds;
        Emit(a.Get("out", ""), result);
        return result["ok"]?.GetValue<bool>() == true ? 0 : 1;
    }

    private static CliArgs Parse(string[] raw)
    {
        var res = new CliArgs();
        var list = new List<string>();
        foreach (var r in raw ?? Array.Empty<string>())
            if (!r.Equals("--cli", StringComparison.OrdinalIgnoreCase) && !r.Equals("-cli", StringComparison.OrdinalIgnoreCase))
                list.Add(r);

        for (int i = 0; i < list.Count; i++)
        {
            var tok = list[i];
            if (tok.StartsWith("--", StringComparison.Ordinal))
            {
                var key = tok[2..];
                var eq = key.IndexOf('=');
                if (eq >= 0)
                {
                    res.Opts[key[..eq]] = key[(eq + 1)..];
                }
                else if (i + 1 < list.Count && (!list[i + 1].StartsWith("--", StringComparison.Ordinal) || IsNumeric(list[i + 1])))
                {
                    res.Opts[key] = list[++i];
                }
                else res.Opts[key] = "";
            }
            else if (res.Command == "help" && res.Positional.Count == 0)
            {
                res.Command = tok.ToLowerInvariant();
                res.Positional.Add(tok);
            }
            else res.Positional.Add(tok);
        }
        return res;
    }

    private static bool IsNumeric(string s) => double.TryParse(s, out _);

    private static void Emit(string outPath, JsonObject obj)
    {
        var json = obj.ToJsonString(JsonOpts);
        try
        {
            var defaultOut = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "configs", "cli-last-result.json");
            var target = string.IsNullOrWhiteSpace(outPath) ? defaultOut : outPath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".");
            File.WriteAllText(target, json, new UTF8Encoding(false));
        }
        catch { }
        //By leewheel 20261228 WPF 单文件包未内嵌 System.Console.dll 时，直接在 Emit 内引用 Console.Out
        // 会让 JIT 编译 Emit 方法本身抛 FileNotFoundException（内部 try/catch 接不住），导致 --out 报告写不出。
        // 拆到独立 NoInlining 方法并把调用包在 try/catch 里：控制台写不出绝不影响报告落盘。
        try { WriteStdoutSafe(json); } catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void WriteStdoutSafe(string text)
    {
        try { Console.Out.WriteLine(text); Console.Out.Flush(); } catch { }
    }

    private static async Task<JsonObject> DispatchAsync(AppServices app, CliArgs a)
    {
        switch (a.Command)
        {
            case "help": return Help();
            case "status": return await StatusAsync(app).ConfigureAwait(false);
            case "update-check": return await UpdateCheckAsync(app).ConfigureAwait(false);
            case "start": return await StartStopAsync(app, a, start: true).ConfigureAwait(false);
            case "stop": return await StartStopAsync(app, a, start: false).ConfigureAwait(false);
            case "restart": return await RestartAsync(app, a).ConfigureAwait(false);
            case "get": return await GetConfAsync(app, a).ConfigureAwait(false);
            case "set": return await SetConfAsync(app, a).ConfigureAwait(false);
            case "config-sync": return await ConfigSyncAsync(app, a).ConfigureAwait(false);
            case "exec": return await ExecAsync(app, a).ConfigureAwait(false);
            //By leewheel 20261230 兼容旧快捷脚本，仅修改鲜活自动省电偏好。
            case "eco":
                if (a.Get("target", "living") != "living") throw new InvalidOperationException("此命令只支持鲜活世界。");
                var enabled = a.Get("enabled", "");
                if (!bool.TryParse(enabled, out var ecoOn)) throw new InvalidOperationException("请传入 --enabled true 或 false。");
                await app.Eco.SetEnabledAsync("living", ecoOn).ConfigureAwait(false);
                var eco = app.Eco.StatusOf("living");
                return new JsonObject { ["ok"] = true, ["saved"] = true, ["enabled"] = eco.On, ["asleep"] = eco.Asleep, ["status"] = eco.Detail };
            //End By leewheel
            case "gate": return await GateAsync(app, a).ConfigureAwait(false);
            case "selftest-base": return SelfTestBase(app);
            default:
                return new JsonObject { ["ok"] = false, ["command"] = a.Command, ["error"] = $"未知命令 {a.Command}，用 --cli help 查看支持命令。" };
        }
    }

    private static JsonObject Help()
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["usage"] = "COALauncher.exe --cli <command> [options] [--out result.json]",
            ["commands"] = new JsonArray
            {
                "status  --out s.json                                        查主服/数据库/登录服/各状态（含各 conf 的 LogsDir/DataDir）",
                "update-check --out u.json                                   按 12.27 底包 + 当日包状态机核验待装队列（不安装）",
                "start   --target <mysql|auth|main|all|国度key[,...]> [--timeout 1200]  启动指定服务或国度（自动确保 mysql/auth 先就绪）",
                "stop    --target <mysql|auth|main|all|国度key[,...]> [--timeout 360]   优雅停止指定服务或国度",
                "restart --target <main|国度key>                              先停后起",
                //By leewheel 20261230 记录只保存偏好、不伪造生效回执的命令。
                "eco     --target living --enabled <true|false>                保存鲜活自动省电偏好并查询实际运行状态",
                //End By leewheel
                "get     --target <main|国度key> [--file worldserver.conf] [--key X]     读取配置值",
                "set     --target <main|国度key> --file F --key K --value V [--kind raw|quoted] [--persist true]  修改配置项（自动备份，国度同步 settings.json）",
                "set     --target <main|国度key> --json '{\"worldserver.conf\":{\"K\":\"V\"}}'   批量改配置（可选 --kinds '{\"K\":\"quoted\"}'）",
                "config-sync --target <all|main|国度key[,...]> [--full]     默认就地纠偏 LogsDir/DataDir/TalentBuildsPath 为相对路径；--full 重建国度 conf",
                "exec    --target <main|国度key> --command \"server info\"      通过控制台或 RA 在世界服执行命令",
                "gate    --target <main|国度key> [--duration 600] [--settle 15]  完整门禁：归档旧 log -> 启动至就绪 -> 稳态跑 duration 秒 -> 优雅停机 -> 全量核查 Errors.log 与各 log 错误特征和崩溃文件"
            },
            ["targetAliases"] = new JsonObject { ["main/world/coa"] = "主服世界服（8085）", ["realm:<key> 或 <key>"] = "Royaumes 下的国度，如 living / reborn / dawnrise / wildcard", ["all"] = "start/stop 时含主服服务与全部国度；config-sync 时含主服与全部国度" },
        };
    }

    private static async Task<bool> IsPortOpenAsync(int port)
    {
        if (port <= 0) return false;
        try
        {
            using var c = new TcpClient();
            var t = c.ConnectAsync("127.0.0.1", port);
            if (await Task.WhenAny(t, Task.Delay(600)).ConfigureAwait(false) != t) return false;
            await t.ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    private static async Task<JsonObject> UpdateCheckAsync(AppServices app)
    {
        var status = await app.Update.CheckAsync().ConfigureAwait(false);
        var pending = new JsonArray();
        foreach (var item in status.Pending)
            pending.Add(new JsonObject { ["tag"] = item.Tag, ["version"] = item.Version, ["asset"] = item.AssetName, ["sha256"] = item.AssetDigest });
        return new JsonObject
        {
            ["ok"] = string.IsNullOrEmpty(status.Error),
            ["command"] = "update-check",
            ["error"] = status.Error,
            ["baseVerified"] = app.Update.HasBasePackageVerified(),
            ["current"] = status.Current,
            ["latestDaily"] = status.Latest?.Tag ?? "",
            ["latestDailySha256"] = status.Latest?.AssetDigest ?? "",
            ["pending"] = pending,
            ["historyFile"] = app.Update.HistoryFile,
            ["sqlLogFile"] = app.Update.SqlImportLogFile,
        };
    }

    private static async Task<JsonObject> StatusAsync(AppServices app)
    {
        var root = app.Paths.ServerDir;
        var services = new JsonArray();
        try
        {
            var list = await app.Server.StatusAsync().ConfigureAwait(false);
            foreach (var s in list)
            {
                services.Add(new JsonObject
                {
                    ["id"] = s.Id, ["name"] = s.Name, ["port"] = s.Port, ["state"] = s.State, ["pid"] = s.Pid,
                    ["memoryMB"] = Math.Round(s.MemoryBytes / 1048576.0), ["other"] = s.Other,
                });
            }
        }
        catch (Exception ex) { services.Add(new JsonObject { ["error"] = ex.Message }); }

        var realms = new JsonArray();
        foreach (var r in await app.Realms.ListAsync().ConfigureAwait(false))
        {
            var conf = Path.Combine(root, "Royaumes", r.Key, "configs", "worldserver.conf");
            string logsDir = "", dataDir = "";
            if (File.Exists(conf))
            {
                var txt = File.ReadAllText(conf);
                logsDir = ServerConfigService.ReadValue(txt, "LogsDir", "quoted");
                dataDir = ServerConfigService.ReadValue(txt, "DataDir", "quoted");
            }
            realms.Add(new JsonObject
            {
                ["key"] = r.Key, ["id"] = r.Id, ["name"] = r.Name, ["worldPort"] = r.WorldPort, ["raPort"] = r.RaPort,
                ["autostart"] = r.Autostart, ["disabled"] = r.Disabled, ["state"] = r.State, ["pid"] = r.Pid,
                ["memoryMB"] = Math.Round(r.MemoryBytes / 1048576.0),
                ["logsDir"] = logsDir, ["dataDir"] = dataDir,
                ["logsDirRelative"] = !Path.IsPathRooted(logsDir), ["dataDirRelative"] = !Path.IsPathRooted(dataDir),
            });
        }

        var mainConf = Path.Combine(root, "configs", "worldserver.conf");
        var mainText = File.Exists(mainConf) ? File.ReadAllText(mainConf) : "";
        return new JsonObject
        {
            ["ok"] = true,
            ["command"] = "status",
            ["serverRoot"] = root,
            ["mysqlPortListening"] = await IsPortOpenAsync(app.Repack.MysqlPort > 0 ? app.Repack.MysqlPort : 3396).ConfigureAwait(false),
            ["authPortListening"] = await IsPortOpenAsync(app.Repack.AuthPort > 0 ? app.Repack.AuthPort : 3724).ConfigureAwait(false),
            ["mainLogsDir"] = ServerConfigService.ReadValue(mainText, "LogsDir", "quoted"),
            ["mainDataDir"] = ServerConfigService.ReadValue(mainText, "DataDir", "quoted"),
            ["services"] = services,
            ["realms"] = realms,
        };
    }

    private static List<string> SplitTargets(CliArgs a, string def = "")
    {
        var raw = a.Get("target", a.Get("targets", def));
        return raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static string NormalizeTargetKind(string t)
    {
        var x = t.Trim();
        if (x.StartsWith("realm:", StringComparison.OrdinalIgnoreCase)) return x[6..];
        if (x.Equals("main", StringComparison.OrdinalIgnoreCase) || x.Equals("world", StringComparison.OrdinalIgnoreCase) || x.Equals("coa", StringComparison.OrdinalIgnoreCase)) return "world";
        if (x.Equals("login", StringComparison.OrdinalIgnoreCase)) return "auth";
        return x;
    }

    private static async Task EnsureServiceRunningAsync(AppServices app, string serviceId, int port, int timeoutSec, JsonObject logBag)
    {
        if (await IsPortOpenAsync(port).ConfigureAwait(false)) { logBag[serviceId] = "already-running"; return; }
        var res = await app.Server.StartAsync(serviceId).ConfigureAwait(false);
        if (!res.Ok) throw new InvalidOperationException($"启动 {serviceId} 失败：{res.Output}");
        logBag[serviceId] = new JsonObject { ["ok"] = res.Ok, ["output"] = res.Output };
    }

    private static async Task<JsonObject> StartStopAsync(AppServices app, CliArgs a, bool start)
    {
        var targets = SplitTargets(a);
        if (targets.Count == 0) throw new InvalidOperationException("请用 --target 指定目标（mysql/auth/main/all/国度key）。");
        var timeoutSec = a.Int("timeout", start ? 1200 : 360);
        var results = new JsonArray();

        // 展开 all：停止时先停全部国度再停主服三件套；启动时按 mysql -> auth -> world(可选) -> 国度 顺序
        var expanded = new List<string>();
        foreach (var t in targets)
        {
            if (t.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (start) { if (!expanded.Contains("mysql")) expanded.Add("mysql"); if (!expanded.Contains("auth")) expanded.Add("auth"); if (!expanded.Contains("world")) expanded.Add("world"); }
                else { foreach (var r in await app.Realms.ListAsync().ConfigureAwait(false)) if (!expanded.Contains(r.Key)) expanded.Insert(0, r.Key); expanded.Add("world"); expanded.Add("auth"); expanded.Add("mysql"); }
                foreach (var r in await app.Realms.ListAsync().ConfigureAwait(false))
                    if (!expanded.Contains(r.Key)) { if (start) expanded.Add(r.Key); else expanded.Insert(0, r.Key); }
            }
            else expanded.Add(t);
        }

        foreach (var rawTarget in expanded)
        {
            var target = NormalizeTargetKind(rawTarget);
            var sw = Stopwatch.StartNew();
            try
            {
                if (target is "mysql" or "auth" or "world")
                {
                    if (start)
                    {
                        var port = target == "mysql" ? (app.Repack.MysqlPort > 0 ? app.Repack.MysqlPort : 3396) : target == "auth" ? (app.Repack.AuthPort > 0 ? app.Repack.AuthPort : 3724) : (app.Repack.WorldPort > 0 ? app.Repack.WorldPort : 8085);
                        var depLog = new JsonObject();
                        if (target != "mysql") await EnsureServiceRunningAsync(app, "mysql", app.Repack.MysqlPort > 0 ? app.Repack.MysqlPort : 3396, timeoutSec, depLog).ConfigureAwait(false);
                        if (target == "world") await EnsureServiceRunningAsync(app, "auth", app.Repack.AuthPort > 0 ? app.Repack.AuthPort : 3724, timeoutSec, depLog).ConfigureAwait(false);
                        var res = await WithTimeout(app.Server.StartAsync(target), TimeSpan.FromSeconds(timeoutSec)).ConfigureAwait(false);
                        results.Add(new JsonObject { ["target"] = rawTarget, ["ok"] = res.Ok, ["output"] = res.Output, ["deps"] = depLog, ["elapsedSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1) });
                    }
                    else
                    {
                        var res = await WithTimeout(app.Server.StopAsync(target), TimeSpan.FromSeconds(timeoutSec)).ConfigureAwait(false);
                        results.Add(new JsonObject { ["target"] = rawTarget, ["ok"] = res.Ok, ["output"] = res.Output, ["elapsedSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1) });
                    }
                }
                else
                {
                    var realm = app.Realms.ReadRealm(target) ?? throw new InvalidOperationException($"找不到国度 {target}");
                    if (start)
                    {
                        var depLog = new JsonObject();
                        await EnsureServiceRunningAsync(app, "mysql", app.Repack.MysqlPort > 0 ? app.Repack.MysqlPort : 3396, timeoutSec, depLog).ConfigureAwait(false);
                        await EnsureServiceRunningAsync(app, "auth", app.Repack.AuthPort > 0 ? app.Repack.AuthPort : 3724, timeoutSec, depLog).ConfigureAwait(false);
                        var info = await WithTimeout(app.Realms.StartAsync(target, new Progress<string>(_ => { })), TimeSpan.FromSeconds(timeoutSec)).ConfigureAwait(false);
                        results.Add(new JsonObject { ["target"] = target, ["name"] = info.Name, ["ok"] = true, ["state"] = info.State, ["pid"] = info.Pid, ["worldPort"] = info.WorldPort, ["deps"] = depLog, ["elapsedSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1) });
                    }
                    else
                    {
                        await WithTimeout(app.Realms.StopAsync(target), TimeSpan.FromSeconds(timeoutSec)).ConfigureAwait(false);
                        results.Add(new JsonObject { ["target"] = target, ["ok"] = true, ["state"] = "stopped", ["elapsedSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1) });
                    }
                }
            }
            catch (Exception ex)
            {
                results.Add(new JsonObject { ["target"] = rawTarget, ["ok"] = false, ["error"] = ex.Message, ["elapsedSec"] = Math.Round(sw.Elapsed.TotalSeconds, 1) });
            }
        }

        var okAll = results.All(r => r["ok"]?.GetValue<bool>() == true);

        // --hold <秒>：让本次 CLI 进程保持存活指定时长（世界服 stdin 管道保持打开，防 EOF 自杀；stdout 持续泵读防管道写满卡死）。
        // 配合 --stop-after 可在 hold 结束后自动优雅停止本次目标。
        var holdSec = a.Int("hold", 0);
        if (start && holdSec > 0)
        {
            var swHold = Stopwatch.StartNew();
            while (swHold.Elapsed.TotalSeconds < holdSec)
            {
                // 若启动的世界服中途退出，提前结束 hold 并返回非 0
                foreach (var r in results)
                {
                    var t = r["target"]?.GetValue<string>() ?? "";
                    if (t is "mysql" or "auth" or "world" || r["worldPort"] == null) continue;
                    if (r["pid"] != null && r["pid"]!.GetValue<int>() > 0 && !IsPidAlive(r["pid"]!.GetValue<int>()))
                    {
                        return new JsonObject { ["ok"] = false, ["command"] = "start", ["error"] = $"hold 期间目标 {t} 进程退出（pid {r["pid"]}）", ["holdElapsedSec"] = Math.Round(swHold.Elapsed.TotalSeconds, 1), ["results"] = results };
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            if (a.Flag("stop-after"))
            {
                var stopArgs = new CliArgs { Command = "stop" };
                foreach (var kv in a.Opts) stopArgs.Opts[kv.Key] = kv.Value;
                var sr = await StartStopAsync(app, stopArgs, start: false).ConfigureAwait(false);
                return new JsonObject { ["ok"] = sr["ok"]?.GetValue<bool>() == true && okAll, ["command"] = "start", ["holdCompletedSec"] = Math.Round(swHold.Elapsed.TotalSeconds, 1), ["results"] = results, ["stopResults"] = sr["results"]?.DeepClone() };
            }
        }

        return new JsonObject { ["ok"] = okAll, ["command"] = start ? "start" : "stop", ["results"] = results };
    }

    private static bool IsPidAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    //By leewheel 20261228 单目标门禁：就绪后稳态运行 duration 秒 -> RA 优雅停机 -> 全量扫描本次产生的所有 .log
    private static async Task<JsonObject> GateAsync(AppServices app, CliArgs a)
    {
        var targetRaw = a.Get("target", "living");
        var target = NormalizeTargetKind(targetRaw);
        var durationSec = a.Int("duration", 600);
        var settleSec = a.Int("settle", 15);
        var startupTimeoutSec = a.Int("startup-timeout", 1200);
        var root = app.Paths.ServerDir;

        string realmKey = target is "world" or "main" or "coa" ? "" : (target.StartsWith("realm:", StringComparison.OrdinalIgnoreCase) ? target[6..] : target);
        string logDir, cwdDir;
        int worldPort, pid = 0;
        string logsDirConf;

        if (realmKey.Length > 0)
        {
            var realm = app.Realms.ReadRealm(realmKey) ?? throw new InvalidOperationException($"找不到国度 {realmKey}");
            cwdDir = Path.Combine(root, "Royaumes", realmKey);
            var wsConf = Path.Combine(cwdDir, "configs", "worldserver.conf");
            logsDirConf = ServerConfigService.ReadValue(File.Exists(wsConf) ? await File.ReadAllTextAsync(wsConf) : "", "LogsDir", "quoted");
            logDir = Path.IsPathRooted(logsDirConf) ? logsDirConf : Path.GetFullPath(Path.Combine(cwdDir, logsDirConf));
            worldPort = realm.WorldPort;
        }
        else
        {
            cwdDir = root;
            var wsConf = Path.Combine(root, "configs", "worldserver.conf");
            logsDirConf = ServerConfigService.ReadValue(File.Exists(wsConf) ? await File.ReadAllTextAsync(wsConf) : "", "LogsDir", "quoted");
            logDir = Path.IsPathRooted(logsDirConf) ? logsDirConf : Path.GetFullPath(Path.Combine(cwdDir, logsDirConf));
            worldPort = app.Repack.WorldPort > 0 ? app.Repack.WorldPort : 8085;
        }

        // 确保 MySQL 与登录服在跑（若由本进程拉起，gate 结束前也一并停掉它们，防止管道 EOF/满缓冲）
        var startedDeps = new List<string>();
        var depPorts = new (string id, int port)[] { ("mysql", app.Repack.MysqlPort > 0 ? app.Repack.MysqlPort : 3396), ("auth", app.Repack.AuthPort > 0 ? app.Repack.AuthPort : 3724) };
        foreach (var (id, port) in depPorts)
        {
            if (!await IsPortOpenAsync(port).ConfigureAwait(false))
            {
                var r = await app.Server.StartAsync(id).ConfigureAwait(false);
                if (!r.Ok) throw new InvalidOperationException($"门禁前置启动 {id} 失败：{r.Output}");
                startedDeps.Add(id);
            }
        }

        Directory.CreateDirectory(logDir);
        // 归档本目录旧的 .log / .log.N，确保本次跑完后 Logs 里每一个 .log 文件都是本次全新产生的
        var archiveDir = Path.Combine(logDir, "_pre_gate_" + DateTime.Now.ToString("yyyyMMddHHmmss"));
        var archiveErrors = new List<string>();
        foreach (var f in Directory.GetFiles(logDir))
        {
            var fn = Path.GetFileName(f);
            //By leewheel 20261228 只排除跨次运行的共享基础设施日志 Auth.log / MySQL / 登录服日志；主服 launcher-world.log 必须归档并参与扫描
            if (fn.Equals("Auth.log", StringComparison.OrdinalIgnoreCase)
                || fn.Equals("launcher-mysql.log", StringComparison.OrdinalIgnoreCase)
                || fn.Equals("launcher-auth.log", StringComparison.OrdinalIgnoreCase)) continue;
            if (fn.Contains(".log", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Directory.CreateDirectory(archiveDir);
                    File.Move(f, Path.Combine(archiveDir, fn));
                }
                catch (Exception ex)
                {
                    archiveErrors.Add($"{fn}: {ex.Message}");
                }
            }
        }
        if (archiveErrors.Count > 0)
            throw new InvalidOperationException("归档旧日志失败（请先退出占用日志的启动器/世界服进程后再跑门禁）：" + string.Join("; ", archiveErrors));

        var crashesDir = Path.Combine(root, "Crashes");
        var crashBefore = Directory.Exists(crashesDir) ? Directory.GetFiles(crashesDir, "*", SearchOption.AllDirectories).ToHashSet() : new HashSet<string>();

        var gateStart = DateTime.Now;
        string startErr = "";
        try
        {
            if (realmKey.Length > 0)
            {
                app.Log.Info($"[gate] 开始启动目标 {targetRaw}，时长 {durationSec}s…");
                var info = await WithTimeout(app.Realms.StartAsync(realmKey, new Progress<string>(m => app.Log.Info("[gate] " + m))), TimeSpan.FromSeconds(startupTimeoutSec)).ConfigureAwait(false);
                pid = info.Pid > 0 ? info.Pid : await PortOwnerPidSafe(worldPort);
            }
            else
            {
                var r = await WithTimeout(app.Server.StartAsync("world"), TimeSpan.FromSeconds(startupTimeoutSec)).ConfigureAwait(false);
                if (!r.Ok) startErr = r.Output;
                pid = await PortOwnerPidSafe(worldPort);
            }
        }
        catch (Exception ex) { startErr = ex.Message; }

        var readyAt = DateTime.Now;
        var holdSecondsActual = 0.0;
        var minWorkingSetMb = double.MaxValue;
        var maxWorkingSetMb = 0.0;
        var exitedEarly = false;

        if (startErr.Length == 0 && pid > 0)
        {
            if (settleSec > 0) await Task.Delay(TimeSpan.FromSeconds(settleSec)).ConfigureAwait(false);
            var holdStart = DateTime.Now;
            while (true)
            {
                if (!IsPidAlive(pid)) { exitedEarly = true; break; }
                try
                {
                    using var p = Process.GetProcessById(pid);
                    var mb = p.WorkingSet64 / 1048576.0;
                    minWorkingSetMb = Math.Min(minWorkingSetMb, mb);
                    maxWorkingSetMb = Math.Max(maxWorkingSetMb, mb);
                }
                catch { exitedEarly = true; break; }
                var elapsed = (DateTime.Now - holdStart).TotalSeconds;
                if (elapsed >= durationSec) { holdSecondsActual = elapsed; break; }
                await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            holdSecondsActual = Math.Round(holdSecondsActual > 0 ? holdSecondsActual : (DateTime.Now - holdStart).TotalSeconds, 1);
        }

        // 优雅停机
        app.Log.Info($"[gate] 目标 {targetRaw} 稳态阶段结束（actual={holdSecondsActual}s, exitedEarly={exitedEarly}, startErr={startErr}），开始优雅停机…");
        var stopOk = false;
        string stopError = "";
        try
        {
            if (realmKey.Length > 0) await WithTimeout(app.Realms.StopAsync(realmKey), TimeSpan.FromSeconds(360)).ConfigureAwait(false);
            else await WithTimeout(app.Server.StopAsync("world"), TimeSpan.FromSeconds(360)).ConfigureAwait(false);
            stopOk = true;
        }
        catch (Exception ex) { stopError = ex.Message; }

        // StopAsync 只按端口关闭判定完成，进程可能还在关库收尾；必须等 PID 真正退出再读日志
        var forcedKill = false;
        var waitExitSw = Stopwatch.StartNew();
        while (pid > 0 && IsPidAlive(pid) && waitExitSw.Elapsed.TotalSeconds < 120)
            await Task.Delay(1000).ConfigureAwait(false);
        if (pid > 0 && IsPidAlive(pid))
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); forcedKill = true; } catch { }
            await Task.Delay(2000).ConfigureAwait(false);
        }

        foreach (var id in startedDeps)
        {
            try { await app.Server.StopAsync(id).ConfigureAwait(false); } catch { }
        }

        //By leewheel 20261228 门禁扫描标准升级（老大铁律：所有 log 0 错误 0 警告，不靠删日志/空占位）：
        // 覆盖 LogsDir 下全部世界服 .log（含 Server.log / Errors.log / world-console.log / Playerbots.log / launcher-world.log 等），
        // 既查 Errors.log 非空，也严查裸行输出的 ERROR/WARN（如 SpellRank 断链、Missing property、Can't log-in all 等）。
        var logsInfo = new JsonArray();
        var errorLogLines = new List<string>();
        var otherErrorHits = new List<string>();
        var warnRx = new System.Text.RegularExpressions.Regex(@"(?i)(\[warning\]|\[warn\]|\bwarning\b|\bwarnings\b|警告)");
        var strictErrorRx = new System.Text.RegularExpressions.Regex(
            @"(?i)(\berror\b|severity[=:\s]+error|\bfatal\b|unhandled exception|0xc0000|\bsegfault\b|assert(?:ion)?\s+fail|did not match dbc|did not pass Validate\(\)|is not assigned in the database|Table '[^']+' doesn't exist|Duplicate entry|has invalid unit_class|have data0=0 but Spell|SmartGameobjectAI enabled but no SmartAI|not marked as repeatable|Script named '[^']+' is not assigned|datastore failed to load|requires matching Manastorm\.dbc|Config:\s*Missing property|Missing property [A-Za-z0-9_.]+ in config file|SpellRank\.dbc\s+chain|chain skipped|out of order or does not exist|Can't log-in all|Not enough unassigned|access violation|critical error)");

        long errorsLogBytes = -1;
        long preciseErrorsLogCount = 0;
        long preciseOtherErrCount = 0;
        long preciseWarnCount = 0;

        foreach (var f in Directory.GetFiles(logDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var fi = new FileInfo(f);
            if (!fi.Name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && !fi.Name.Contains(".log.", StringComparison.OrdinalIgnoreCase)) continue;
            // 仅排除共享基础设施进程日志（跨多轮门禁长期写入，非本次世界服输出）
            if (fi.Name.Equals("Auth.log", StringComparison.OrdinalIgnoreCase)
                || fi.Name.Equals("launcher-mysql.log", StringComparison.OrdinalIgnoreCase)
                || fi.Name.Equals("launcher-auth.log", StringComparison.OrdinalIgnoreCase)) continue;
            string[] lines;
            try { lines = ReadLinesShared(fi.FullName); } catch (Exception ex) { logsInfo.Add(new JsonObject { ["file"] = fi.Name, ["readError"] = ex.Message }); continue; }
            long errInFile = 0, warnInFile = 0;
            foreach (var ln in lines)
            {
                if (string.IsNullOrWhiteSpace(ln)) continue;
                if (fi.Name.Equals("Errors.log", StringComparison.OrdinalIgnoreCase))
                {
                    errInFile++;
                    preciseErrorsLogCount++;
                    if (errorLogLines.Count < 500) errorLogLines.Add(ln.Length > 400 ? ln[..400] : ln);
                }
                else if (strictErrorRx.IsMatch(ln))
                {
                    errInFile++;
                    preciseOtherErrCount++;
                    if (otherErrorHits.Count < 500) otherErrorHits.Add($"{fi.Name}: {(ln.Length > 400 ? ln[..400] : ln)}");
                }
                else if (warnRx.IsMatch(ln))
                {
                    warnInFile++;
                    preciseWarnCount++;
                    if (otherErrorHits.Count < 500) otherErrorHits.Add($"{fi.Name} [WARN]: {(ln.Length > 400 ? ln[..400] : ln)}");
                }
            }
            if (fi.Name.Equals("Errors.log", StringComparison.OrdinalIgnoreCase)) errorsLogBytes = fi.Length;
            logsInfo.Add(new JsonObject { ["file"] = fi.Name, ["size"] = fi.Length, ["lines"] = lines.Length, ["errorHits"] = errInFile, ["warningHits"] = warnInFile });
        }

        var crashNew = Directory.Exists(crashesDir)
            ? Directory.GetFiles(crashesDir, "*", SearchOption.AllDirectories).Where(x => !crashBefore.Contains(x)).ToList()
            : new List<string>();

        var totalIssues = preciseErrorsLogCount + preciseOtherErrCount + preciseWarnCount;
        var pass = startErr.Length == 0 && !exitedEarly && stopOk && !forcedKill && holdSecondsActual >= durationSec - 1.0 && totalIssues == 0 && crashNew.Count == 0;

        return new JsonObject
        {
            ["ok"] = pass,
            ["pass"] = pass,
            ["command"] = "gate",
            ["target"] = targetRaw,
            ["realmKey"] = realmKey,
            ["worldPort"] = worldPort,
            ["pid"] = pid,
            ["logDir"] = logDir,
            ["logsDirConf"] = logsDirConf,
            ["logsDirRelative"] = !Path.IsPathRooted(logsDirConf),
            ["gateStart"] = gateStart.ToString("yyyy-MM-dd HH:mm:ss"),
            ["readyAt"] = readyAt.ToString("yyyy-MM-dd HH:mm:ss"),
            ["requiredDurationSec"] = durationSec,
            ["holdDurationSec"] = holdSecondsActual,
            ["exitedEarly"] = exitedEarly,
            ["gracefulStopOk"] = stopOk,
            ["forcedKill"] = forcedKill,
            ["stopError"] = stopError,
            ["startError"] = startErr,
            ["errorsLogLines"] = preciseErrorsLogCount,
            ["errorsLogBytes"] = errorsLogBytes,
            ["otherLogErrorHits"] = preciseOtherErrCount,
            ["otherLogWarningHits"] = preciseWarnCount,
            ["totalLogIssues"] = totalIssues,
            ["newCrashFiles"] = new JsonArray(crashNew.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
            ["minWorkingSetMB"] = minWorkingSetMb == double.MaxValue ? 0 : Math.Round(minWorkingSetMb),
            ["maxWorkingSetMB"] = Math.Round(maxWorkingSetMb),
            ["logFiles"] = logsInfo,
            ["errorsLogSample"] = new JsonArray(errorLogLines.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
            ["otherLogErrorSample"] = new JsonArray(otherErrorHits.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()),
        };
    }

    private static async Task<int> PortOwnerPidSafe(int port)
    {
        try { return await PortUtil.OwnerPidAsync(port, true).ConfigureAwait(false); } catch { return 0; }
    }

    private static string[] ReadLinesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var list = new List<string>();
        string line;
        while ((line = sr.ReadLine()) != null) list.Add(line);
        return list.ToArray();
    }

    private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout)
    {
        var winner = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        if (winner != task) throw new TimeoutException($"操作超过 {timeout.TotalSeconds:0} 秒未完成。");
        return await task.ConfigureAwait(false);
    }

    private static async Task WithTimeout(Task task, TimeSpan timeout)
    {
        var winner = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        if (winner != task) throw new TimeoutException($"操作超过 {timeout.TotalSeconds:0} 秒未完成。");
        await task.ConfigureAwait(false);
    }

    private static async Task<JsonObject> RestartAsync(AppServices app, CliArgs a)
    {
        var stopArgs = new CliArgs { Command = "stop" };
        foreach (var kv in a.Opts) stopArgs.Opts[kv.Key] = kv.Value;
        var stopRes = await StartStopAsync(app, stopArgs, start: false).ConfigureAwait(false);
        if (stopRes["ok"]?.GetValue<bool>() != true) return stopRes;
        var startRes = await StartStopAsync(app, a, start: true).ConfigureAwait(false);
        startRes["command"] = "restart";
        startRes["stopResults"] = stopRes["results"]?.DeepClone();
        return startRes;
    }

    private static (string ConfDir, string RealmDir, string Target) ResolveScope(AppServices app, string target)
    {
        target = string.IsNullOrWhiteSpace(target) ? "main" : target.Trim();
        if (target.Equals("main", StringComparison.OrdinalIgnoreCase) || target.Equals("world", StringComparison.OrdinalIgnoreCase) || target.Equals("coa", StringComparison.OrdinalIgnoreCase))
            return (Path.Combine(app.Paths.ServerDir, "configs"), app.Paths.ServerDir, "main");

        var key = target.StartsWith("realm:", StringComparison.OrdinalIgnoreCase) ? target[6..] : target;
        var realmDir = Path.Combine(app.Paths.ServerDir, "Royaumes", key);
        if (!Directory.Exists(realmDir)) throw new InvalidOperationException($"找不到国度目录 {realmDir}");
        return (Path.Combine(realmDir, "configs"), realmDir, key);
    }

    private static string ResolveConfFile(string confDir, string file)
    {
        file = (string.IsNullOrWhiteSpace(file) ? "worldserver.conf" : file.Trim()).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(file) || file.Contains("..")) throw new InvalidOperationException("配置文件名必须位于该服务配置目录内。");
        if (file.Contains(Path.DirectorySeparatorChar)) return Path.Combine(confDir, file);
        if (file.Equals("worldserver.conf", StringComparison.OrdinalIgnoreCase) || file.Equals("authserver.conf", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(confDir, file);
        var mod = Path.Combine(confDir, "modules", file);
        return File.Exists(mod) ? mod : Path.Combine(confDir, file);
    }

    private static async Task<JsonObject> GetConfAsync(AppServices app, CliArgs a)
    {
        var (confDir, _, target) = ResolveScope(app, a.Get("target", "main"));
        var file = ResolveConfFile(confDir, a.Get("file", "worldserver.conf"));
        if (!File.Exists(file)) throw new InvalidOperationException($"找不到配置文件 {file}");
        var text = await File.ReadAllTextAsync(file, Encoding.UTF8).ConfigureAwait(false);
        var key = a.Get("key", "");
        if (!string.IsNullOrEmpty(key))
            return new JsonObject { ["ok"] = true, ["target"] = target, ["file"] = Path.GetFileName(file), ["key"] = key, ["value"] = ServerConfigService.ReadValue(text, key, a.Get("kind", "quoted") == "raw" ? "text" : "quoted") };

        var map = new JsonObject();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"^([ \t]*)([A-Za-z][A-Za-z0-9_.\-]*)[ \t]*=[ \t]*([^\r\n]*)$", System.Text.RegularExpressions.RegexOptions.Multiline))
            map[m.Groups[2].Value] = m.Groups[3].Value.Trim();
        return new JsonObject { ["ok"] = true, ["target"] = target, ["file"] = Path.GetFileName(file), ["values"] = map };
    }

    private static async Task<JsonObject> SetConfAsync(AppServices app, CliArgs a)
    {
        var (confDir, realmDir, target) = ResolveScope(app, a.Get("target", "main"));
        var kindDefault = a.Get("kind", "raw"); // raw=原样写入（自带引号需自己带）；quoted/string=自动加引号
        var writes = new List<(string File, string Key, string Val, string Kind)>();

        var jsonBatch = a.Get("json", "");
        if (!string.IsNullOrWhiteSpace(jsonBatch))
        {
            var node = JsonNode.Parse(jsonBatch);
            if (node is JsonObject fileMap)
            {
                var kindsNode = string.IsNullOrWhiteSpace(a.Get("kinds", "")) ? null : JsonNode.Parse(a.Get("kinds"));
                foreach (var f in fileMap)
                {
                    if (f.Value is not JsonObject kvMap) continue;
                    foreach (var kv in kvMap)
                    {
                        var k = kindDefault;
                        if (kindsNode?[f.Key] is JsonObject kf && kf[kv.Key] != null) k = kf[kv.Key]!.GetValue<string>();
                        else if (k == "auto")
                        {
                            var rawV = kv.Value?.GetValue<string>() ?? kv.Value?.ToJsonString() ?? "";
                            k = (rawV.Length >= 2 && rawV.StartsWith("\"") && rawV.EndsWith("\"")) ? "quoted" : "raw";
                        }
                        writes.Add((f.Key, kv.Key, UnwrapJsonValue(kv.Value), k));
                    }
                }
            }
            else if (node is JsonArray arr)
            {
                foreach (var item in arr)
                    if (item is JsonObject o)
                        writes.Add((o["file"]?.GetValue<string>() ?? "worldserver.conf", o["key"]!.GetValue<string>(), o["value"]?.ToString() ?? "", o["kind"]?.GetValue<string>() ?? kindDefault));
            }
        }
        else
        {
            var key = a.Get("key", "");
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("请指定 --key 和 --value，或 --json 批量。");
            writes.Add((a.Get("file", "worldserver.conf"), key, a.Get("value", ""), kindDefault));
        }

        var persist = !a.Flag("no-persist") && !string.Equals(a.Get("persist", "true"), "false", StringComparison.OrdinalIgnoreCase);
        var ownPath = Path.Combine(realmDir, "settings.json");
        JsonObject own = null;
        if (target != "main" && persist && File.Exists(ownPath))
            own = JsonNode.Parse(await File.ReadAllTextAsync(ownPath).ConfigureAwait(false)) as JsonObject ?? new JsonObject();

        var touchedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var results = new JsonArray();

        foreach (var (file, key, rawVal, kind) in writes)
        {
            var full = ResolveConfFile(confDir, file);
            if (!File.Exists(full)) throw new InvalidOperationException($"找不到配置文件 {full}");
            if (key == "LogsDir" || key == "DataDir")
            {
                var unq = rawVal.Trim('"');
                if (Path.IsPathRooted(unq)) throw new InvalidOperationException($"{key} 禁止设置为绝对路径（{rawVal}），请用相对路径（LogsDir 推荐 \"Logs\"）。");
            }

            if (!touchedFiles.ContainsKey(full))
            {
                var bak = full + ".bak-cli-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(full, bak);
                touchedFiles[full] = bak;
            }

            var kindForWrite = kind.Equals("string", StringComparison.OrdinalIgnoreCase) ? "quoted" : kind;
            var text = await File.ReadAllTextAsync(full, Encoding.UTF8).ConfigureAwait(false);
            var stored = kindForWrite == "quoted" ? rawVal.Trim('"') : rawVal;
            text = ServerConfigService.WriteValue(text, key, stored, kindForWrite == "quoted" ? "quoted" : "");
            var tmp = full + ".coa-cli-tmp";
            await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false)).ConfigureAwait(false);
            File.Move(tmp, full, true);

            // 同步 settings.json（存最终写进 conf 的完整字面量，和 WriteConfigsAsync 的 own 处理一致）
            if (own != null)
            {
                var relName = Path.GetFileName(full);
                var bagNode = own[relName] as JsonObject;
                if (bagNode == null) { bagNode = new JsonObject(); own[relName] = bagNode; }
                bagNode[key] = kindForWrite == "quoted" ? $"\"{stored}\"" : rawVal;
            }
            results.Add(new JsonObject { ["file"] = relNameFor(full, confDir), ["key"] = key, ["written"] = kindForWrite == "quoted" ? $"\"{stored}\"" : rawVal });
        }

        if (own != null)
            File.WriteAllText(ownPath, own.ToJsonString(JsonOpts), new UTF8Encoding(false));

        return new JsonObject { ["ok"] = true, ["command"] = "set", ["target"] = target, ["count"] = results.Count, ["results"] = results, ["settingsJsonUpdated"] = own != null };
    }

    private static string relNameFor(string full, string confDir) => Path.GetRelativePath(confDir, full).Replace('\\', '/');

    private static string UnwrapJsonValue(JsonNode node)
    {
        if (node == null) return "";
        if (node is JsonValue jv && jv.TryGetValue<string>(out var s)) return s;
        return node.ToJsonString();
    }

    private static async Task<JsonObject> ConfigSyncAsync(AppServices app, CliArgs a)
    {
        var targetRaw = a.Get("target", "all");
        var full = a.Flag("full");
        var changes = new JsonArray();

        var parts = targetRaw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var doMain = parts.Length == 0 || parts.Any(p => p.Equals("all", StringComparison.OrdinalIgnoreCase) || p.Equals("main", StringComparison.OrdinalIgnoreCase) || p.Equals("world", StringComparison.OrdinalIgnoreCase));
        var doAllRealms = parts.Length == 0 || parts.Any(p => p.Equals("all", StringComparison.OrdinalIgnoreCase));
        if (doMain)
            foreach (var c in ConfigPathGuard.NormalizeMain(app.Paths.ServerDir)) changes.Add(c);

        if (doAllRealms)
        {
            foreach (var r in await app.Realms.ListAsync().ConfigureAwait(false))
            {
                if (full) await app.Realms.WriteConfigsAsync(r.Key).ConfigureAwait(false);
                foreach (var c in ConfigPathGuard.NormalizeRealm(app.Paths.ServerDir, r.Key)) changes.Add(c);
            }
        }
        else
        {
            foreach (var t in parts)
            {
                var key = NormalizeTargetKind(t);
                if (key is "world" or "main" or "all") continue;
                if (full) await app.Realms.WriteConfigsAsync(key).ConfigureAwait(false);
                foreach (var c in ConfigPathGuard.NormalizeRealm(app.Paths.ServerDir, key)) changes.Add(c);
            }
        }
        return new JsonObject { ["ok"] = true, ["command"] = "config-sync", ["changes"] = changes };
    }

    private static async Task<JsonObject> ExecAsync(AppServices app, CliArgs a)
    {
        var target = a.Get("target", "main");
        var cmd = a.Get("command", "");
        if (string.IsNullOrWhiteSpace(cmd)) throw new InvalidOperationException("exec 需要 --command。");
        var realmKey = target.Equals("main", StringComparison.OrdinalIgnoreCase) || target.Equals("world", StringComparison.OrdinalIgnoreCase) ? "" : (target.StartsWith("realm:", StringComparison.OrdinalIgnoreCase) ? target[6..] : target);
        var output = await WithTimeout(app.Server.SendConsoleAsync(cmd, realmKey), TimeSpan.FromSeconds(a.Int("timeout", 30))).ConfigureAwait(false);
        return new JsonObject { ["ok"] = true, ["command"] = "exec", ["target"] = target, ["executed"] = cmd, ["output"] = output };
    }

    private static JsonObject SelfTestBase(AppServices app)
    {
        var results = new JsonArray();
        void Check(string name, bool ok, string detail)
        {
            results.Add(new JsonObject { ["name"] = name, ["ok"] = ok, ["detail"] = detail });
        }

        // 1) ResolveLayout：扁平 zip（12.27 大包结构）与外层包裹 zip（12.28 增量包结构）都必须准确定位到 server/
        var root = Path.Combine(Path.GetTempPath(), "coa-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var mi = typeof(UpdateService).GetMethod("ResolveLayout", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            foreach (var wrap in new[] { false, true })
            {
                var t = Path.Combine(root, wrap ? "wrapped" : "flat");
                var content = wrap ? Path.Combine(t, "CoA-Update-2026.12.28-inc") : t;
                var srv = Path.Combine(content, "server");
                Directory.CreateDirectory(srv);
                Directory.CreateDirectory(Path.Combine(srv, "SQL"));
                Directory.CreateDirectory(Path.Combine(content, "client", "data", "mpq", "patch-ZZN.mpq", "DBFilesClient"));
                Directory.CreateDirectory(Path.Combine(content, "configs"));
                Directory.CreateDirectory(Path.Combine(content, "CoA-Bots", "Tools"));
                Directory.CreateDirectory(Path.Combine(content, "dbcheck"));
                File.WriteAllBytes(Path.Combine(srv, "worldserver.exe"), new byte[2048]);
                File.WriteAllText(Path.Combine(content, "client", ".version"), "test");

                var layout = mi.Invoke(app.Update, new object[] { t, "CoA64.exe" });
                var lt = layout.GetType();
                var tasks = ((System.Collections.IEnumerable)lt.GetField("Tasks").GetValue(layout))
                    .Cast<object>().ToList();
                string Prop(object o, string n) => o.GetType().GetField(n)?.GetValue(o)?.ToString() ?? o.GetType().GetProperty(n)?.GetValue(o)?.ToString() ?? "";
                var sTask = tasks.FirstOrDefault(x => Prop(x, "Label") == "Server" && Prop(x, "Phase") == "服务端");
                var from = Prop(sTask, "From");
                var to = Prop(sTask, "To");
                var coreSz = (long)lt.GetField("ExpectedCoreSize").GetValue(layout);
                var cliRoot = lt.GetField("ClientRootPath").GetValue(layout)?.ToString() ?? "";
                var botsTask = tasks.FirstOrDefault(x => Prop(x, "Phase") == "附加 CoA-Bots");
                var botsTo = Prop(botsTask, "To");

                Check($"layout_server_root_wrap={wrap}",
                    string.Equals(Path.GetFileName(from), "server", StringComparison.OrdinalIgnoreCase) && from == srv,
                    $"From={from}, To={to}");
                Check($"layout_core_size_wrap={wrap}", coreSz == 2048, $"ExpectedCoreSize={coreSz}");
                Check($"layout_client_root_wrap={wrap}",
                    string.Equals(Path.GetFileName(cliRoot), "client", StringComparison.OrdinalIgnoreCase),
                    $"ClientRoot={cliRoot}");
                Check($"layout_bots_root_wrap={wrap}",
                    botsTo.Equals(Path.Combine(app.Paths.AppDir, "CoA-Bots"), StringComparison.OrdinalIgnoreCase),
                    $"CoA-Bots To={botsTo}");
            }
        }
        finally { try { Directory.Delete(root, true); } catch { } }

        // 1b) ConfigPathGuard 自动补齐缺失默认键（不覆盖已有自定义值）
        var guardDir = Path.Combine(Path.GetTempPath(), "coa-guard-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var confDir = Path.Combine(guardDir, "configs");
            Directory.CreateDirectory(confDir);
            var wsPath = Path.Combine(confDir, "worldserver.conf");
            File.WriteAllText(wsPath, "LogsDir = \"Logs\"\nAiPlayerbot.RandomBotArenaPct = 9\n", new System.Text.UTF8Encoding(false));
            ConfigPathGuard.NormalizeMain(guardDir);
            var after = File.ReadAllText(wsPath);
            var hasNotice = System.Text.RegularExpressions.Regex.IsMatch(after, @"(?m)^WorldMcp\.AgentConnectNotice\s*=\s*""小助手已上线");
            var keptCustom = System.Text.RegularExpressions.Regex.IsMatch(after, @"(?m)^AiPlayerbot\.RandomBotArenaPct\s*=\s*9\b");
            Check("guard_fills_missing_keeps_custom", hasNotice && keptCustom, "hasNotice=" + hasNotice + " keptCustom=" + keptCustom);
        }
        finally { try { Directory.Delete(guardDir, true); } catch { } }

        // 2) 双包状态机：12.27 完整安装凭据 + 当日包成功记录（版本时间 + SHA256 + 资产上传时间）。
        var baseRel = new ReleaseInfo
        {
            Tag = ReleaseUpdate.BaseReleaseTag, Version = ReleaseUpdate.BaseReleaseTag, Name = ReleaseUpdate.BaseReleaseTag,
            AssetName = ReleaseUpdate.BaseAssetName, AssetUrl = "https://example/base.zip", AssetSize = 1586352305,
            AssetDigest = "sha256:" + ReleaseUpdate.BaseAssetSha256,
            PublishedAt = "2026-12-27T23:09:27Z", AssetUpdatedAt = "2026-12-27T23:12:50Z"
        };
        var incRel = new ReleaseInfo
        {
            Tag = "COA-UPDATE-202612281325", Version = "COA-UPDATE-202612281325", Name = "COA-UPDATE-202612281325",
            AssetName = "CoA-Update-2026.12.28-inc.zip", AssetUrl = "https://example/inc.zip", AssetSize = 90443234,
            AssetDigest = "sha256:f7c6cadebc7349395e12ac36237acc16c0e8e3d6af490c591ee5d105169e9564",
            PublishedAt = "2026-12-28T05:25:46Z", AssetUpdatedAt = "2026-12-28T05:28:31Z"
        };
        var rels = new List<ReleaseInfo> { incRel, baseRel }; // 故意乱序传入
        var baseHistory = new UpdateHistoryEntry
        {
            Tag = baseRel.Tag, Asset = baseRel.AssetName, AssetSize = baseRel.AssetSize, AssetKey = baseRel.AssetKey,
            Version = baseRel.Version, Origin = "update", At = "2026-12-28T03:00:00Z"
        };
        UpdateHistoryEntry DailyHistory(string digest, string tag = null, string at = "2026-12-28T06:00:00Z") => new()
        {
            Tag = tag ?? incRel.Tag, Asset = incRel.AssetName, AssetSize = incRel.AssetSize,
            AssetKey = string.IsNullOrEmpty(digest) ? "" : $"{incRel.AssetName}|{incRel.AssetSize}|sha256:{digest}",
            Version = incRel.Version, Origin = "update", At = at
        };
        var dailyDigest = "f7c6cadebc7349395e12ac36237acc16c0e8e3d6af490c591ee5d105169e9564";

        // A：底包未完成，baseline 假记录和当日包成功记录都不能跳过任何一步。
        var qA = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry>
        {
            new() { Tag = baseRel.Tag, Asset = baseRel.AssetName, Version = baseRel.Version, Origin = "baseline", At = "2026-12-28T01:00:00Z" },
            DailyHistory(dailyDigest)
        }, "20991231", "2099.12.31", basePackageVerified: false);
        Check("queue_A_base_missing_installs_base_then_daily", qA.Count == 2 && qA[0].Tag == baseRel.Tag && qA[1].Tag == incRel.Tag,
            string.Join(",", qA.Select(q => q.Tag)));

        // B：底包完整、当日包未装，只装当日包，永不重装底包。
        var qB = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory }, "20261215", "coa-publish-20261215", basePackageVerified: true);
        Check("queue_B_base_done_daily_only", qB.Count == 1 && qB[0].Tag == incRel.Tag, string.Join(",", qB.Select(q => q.Tag)));

        // C：底包完整 + 当日包同指纹完成，直接空队列；未来文件时间/旧基线不影响结果。
        var qC = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory, DailyHistory(dailyDigest) },
            "20261215", "2099.12.31", basePackageVerified: true);
        Check("queue_C_daily_fingerprint_done_short_circuits_all", qC.Count == 0, "count=" + qC.Count);

        // D：同日同 Tag 重传但 SHA256 改变，必须重装当日包。
        var qD = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory, DailyHistory(new string('0', 64)) },
            "", "", basePackageVerified: true);
        Check("queue_D_same_tag_different_sha_reinstalls_daily", qD.Count == 1 && qD[0].Tag == incRel.Tag, "count=" + qD.Count);

        // E：Tag 改了但 SHA256 与大小完全一致，内容没变，不重复安装。
        var qE = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory, DailyHistory(dailyDigest, "COA-UPDATE-202612281200") },
            "", "", basePackageVerified: true);
        Check("queue_E_different_tag_same_sha_stays_done", qE.Count == 0, "count=" + qE.Count);

        // F：无指纹老记录仅在 Tag + 资产名 + 大小一致且安装时间晚于最后上传时间时兼容认完成。
        var legacyDone = DailyHistory("", at: "2026-12-28T05:29:31Z");
        var legacyStale = DailyHistory("", at: "2026-12-28T05:20:00Z");
        var qFLegacyDone = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory, legacyDone }, "", "", basePackageVerified: true);
        var qFLegacyStale = UpdateService.BuildQueue(rels, new List<UpdateHistoryEntry> { baseHistory, legacyStale }, "", "", basePackageVerified: true);
        Check("queue_F_legacy_time_fallback_exact", qFLegacyDone.Count == 0 && qFLegacyStale.Count == 1,
            "afterUpload=" + qFLegacyDone.Count + " beforeUpload=" + qFLegacyStale.Count);

        // G：同日多次发布时按 12 位版本时间选最新，不被 GitHub PublishedAt 倒挂误导。
        var oldDaily = new ReleaseInfo
        {
            Tag = "COA-UPDATE-202612280900", Version = "COA-UPDATE-202612280900", AssetName = "old-daily.zip",
            AssetUrl = "https://example/old.zip", AssetSize = 100, AssetDigest = "sha256:" + new string('1', 64),
            PublishedAt = "2026-12-28T23:00:00Z", AssetUpdatedAt = "2026-12-28T23:00:00Z"
        };
        var newDaily = new ReleaseInfo
        {
            Tag = "COA-UPDATE-202612281000", Version = "COA-UPDATE-202612281000", AssetName = "new-daily.zip",
            AssetUrl = "https://example/new.zip", AssetSize = 101, AssetDigest = "sha256:" + new string('2', 64),
            PublishedAt = "2026-12-28T01:00:00Z", AssetUpdatedAt = "2026-12-28T01:00:00Z"
        };
        var qG = UpdateService.BuildQueue(new List<ReleaseInfo> { oldDaily, baseRel, newDaily },
            new List<UpdateHistoryEntry> { baseHistory }, "", "", basePackageVerified: true);
        Check("queue_G_same_day_uses_full_version_not_publish_time", qG.Count == 1 && qG[0].Tag == newDaily.Tag,
            string.Join(",", qG.Select(q => q.Tag)));

        // H：底包重装会撤回所有非基线完成状态；当日包重装只撤回当日包，保留底包记录。
        var mixed = new List<UpdateHistoryEntry>
        {
            new() { Version = "old", Origin = "baseline" }, baseHistory, DailyHistory(dailyDigest)
        };
        var afterBase = UpdateService.PruneHistoryForPackageInstall(mixed, true);
        var afterDaily = UpdateService.PruneHistoryForPackageInstall(mixed, false);
        Check("history_H_base_reinstall_invalidates_daily", afterBase.Count == 1 && afterBase[0].Origin == "baseline"
            && afterDaily.Count == 2 && afterDaily.Any(h => h.Tag == baseRel.Tag),
            "afterBase=" + afterBase.Count + " afterDaily=" + afterDaily.Count);

        // I：污染历史撤回后仍严格底包 → 当日包。
        var histI = UpdateService.PruneUnverifiedNonBaseHistory(mixed, false);
        var qI = UpdateService.BuildQueue(rels, histI, "", "", basePackageVerified: false);
        Check("queue_I_poisoned_history_never_skips_daily", histI.Count == 1 && qI.Count == 2
            && qI[0].Tag == baseRel.Tag && qI[1].Tag == incRel.Tag,
            "history=" + histI.Count + " queue=" + string.Join(",", qI.Select(q => q.Tag)));

        // 场景 J：老 .coa-launcher 与 configs 旧命名都迁移为 Server\configs\*.dont-delete.*，新位置更新时不回退覆盖。
        var migRoot = Path.Combine(Path.GetTempPath(), "coa-selftest-migrate-" + Guid.NewGuid().ToString("N")[..8]);
        var migServer = Path.Combine(migRoot, "Server");
        var migConfigs = Path.Combine(migServer, "configs");
        var migLegacy = Path.Combine(migRoot, ".coa-launcher");
        Directory.CreateDirectory(migConfigs);
        Directory.CreateDirectory(Path.Combine(migLegacy, "logs"));
        try
        {
            File.WriteAllText(Path.Combine(migLegacy, "update-history.json"), "[]");
            File.WriteAllText(Path.Combine(migLegacy, "base-package.ok.json"), "{\"baseOk\":true}");
            File.WriteAllText(Path.Combine(migLegacy, "logs", "sql-import.log"), "OLD_LOG");
            File.WriteAllText(Path.Combine(migConfigs, "update-history.json"), "[{\"tag\":\"newer\"}]");
            File.SetLastWriteTimeUtc(Path.Combine(migConfigs, "update-history.json"), DateTime.UtcNow.AddMinutes(1));
            UpdateService.MigrateLegacyRecords(migRoot, migServer, null);
            var protectedHistory = Path.Combine(migConfigs, UpdateService.HistoryRecordName);
            var protectedReceipt = Path.Combine(migConfigs, UpdateService.BaseReceiptRecordName);
            var protectedSqlLog = Path.Combine(migConfigs, UpdateService.SqlImportRecordName);
            var okMig = File.Exists(protectedHistory)
                && File.ReadAllText(protectedHistory).Contains("newer")
                && !File.Exists(Path.Combine(migConfigs, "update-history.json"))
                && !File.Exists(Path.Combine(migLegacy, "update-history.json"))
                && File.Exists(protectedReceipt)
                && !File.Exists(Path.Combine(migLegacy, "base-package.ok.json"))
                && File.ReadAllText(protectedSqlLog) == "OLD_LOG"
                && !File.Exists(Path.Combine(migLegacy, "logs", "sql-import.log"));
            Check("records_migrate_to_dont_delete_in_server_configs", okMig,
                "configs=" + string.Join(",", Directory.GetFiles(migConfigs).Select(Path.GetFileName)));
        }
        finally { try { Directory.Delete(migRoot, true); } catch { } }

        // 场景 K：自更新第三通道 jsDelivr 镜像清单解析（与 raw/API 共用同一解析器；无网络可验）。
        var manifestOk = LauncherUpdateService.ParseManifestJson(
            "{\"version\":\"1.0.202612282300\",\"title\":\"COA-LAUNCHER-1.0.202612282300\",\"asset\":\"CoA-Launcher-1.0.202612282300.exe\",\"size\":70123456,\"sha256\":\"ABCDEF\",\"notes\":\"n\"}",
            "leewheel/squidbots-launcher");
        Check("launcher_manifest_parse_official_and_mirror",
            manifestOk != null && manifestOk.Version == "1.0.202612282300"
            && manifestOk.AssetName == "CoA-Launcher-1.0.202612282300.exe"
            && manifestOk.Bytes == 70123456 && manifestOk.Sha256 == "abcdef"
            && manifestOk.AssetUrl == "https://github.com/leewheel/squidbots-launcher/releases/download/COA-LAUNCHER-1.0.202612282300/CoA-Launcher-1.0.202612282300.exe"
            && manifestOk.FoundRelease,
            "version=" + manifestOk?.Version + " asset=" + manifestOk?.AssetName + " url=" + manifestOk?.AssetUrl);
        var manifestBad = LauncherUpdateService.ParseManifestJson("{\"version\":\"1.0.202612282300\",\"asset\":\"readme.txt\"}", "leewheel/squidbots-launcher");
        Check("launcher_manifest_parse_rejects_non_exe", manifestBad == null, manifestBad == null ? "null" : "unexpected=" + manifestBad.AssetName);
        var fallbackUrls = LauncherUpdateService.BuildFallbackUrls("leewheel/squidbots-launcher", "main");
        Check("launcher_jsdelivr_latest_preferred_over_main",
            fallbackUrls.Count == 4
            && fallbackUrls[0] == "https://cdn.jsdelivr.net/gh/leewheel/squidbots-launcher@latest/launcher-release.json"
            && fallbackUrls[1] == "https://cdn.jsdelivr.net/gh/leewheel/squidbots-launcher@latest/squidbots-launcher/launcher-release.json"
            && fallbackUrls[2].Contains("@main/launcher-release.json") && fallbackUrls[3].Contains("@main/squidbots-launcher/launcher-release.json"),
            string.Join(" | ", fallbackUrls));

        var okAll = results.All(r => r["ok"].GetValue<bool>());
        return new JsonObject { ["ok"] = okAll, ["pass"] = okAll, ["results"] = results };
    }

}
