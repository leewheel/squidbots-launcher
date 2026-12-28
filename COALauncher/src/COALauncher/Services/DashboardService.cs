using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace COALauncher.Services;

/// <summary>
/// 机器人面板（CoA-Bots 自带 squidbots.py）管理：定位脚本与整合包自带 Python、把真实路径与数据库连接写进
/// dashboard.json、启动/停止进程，并判断端口上跑的到底是不是本包的面板。
/// 与原版 Electron 启动器的 dashboard.cjs 行为一致。
/// </summary>
//By leewheel 20261214
public sealed class DashboardService
{
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private Process _child;
    private int _trackedPid;
    private string _childRoot = "";
    private readonly object _gate = new();

    public DashboardService(AppPaths paths, AppLog log)
    {
        _paths = paths;
        _log = log;
    }

    /// <summary>面板文件位置：CoA-Bots\Tools\Dashboard（2.x）或 CoA-Bots\Dashboard（旧包）。</summary>
    public string Folder
    {
        get
        {
            var root = _paths.PackRoot;
            var tools = Path.Combine(root, "CoA-Bots", "Tools", "Dashboard");
            if (File.Exists(Path.Combine(tools, "squidbots.py"))) return tools;
            return Path.Combine(root, "CoA-Bots", "Dashboard");
        }
    }

    public string Script => Path.Combine(Folder, "squidbots.py");
    public string Python => Path.Combine(_paths.PackRoot, "Runtime", "python", "python.exe");
    public string SettingsFile => Path.Combine(Folder, "dashboard.json");

    public bool Available => File.Exists(Script) && File.Exists(Python);

    /// <summary>面板端口：读 dashboard.json 的 port，缺省 8088。</summary>
    public int Port
    {
        get
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
                if (doc.RootElement.TryGetProperty("port", out var port) && port.TryGetInt32(out var value) && value > 0)
                    return value;
            }
            catch
            {
                // 配置不存在或坏掉就按默认端口来
            }
            return 8088;
        }
    }

    public string Url => $"http://127.0.0.1:{Port}/";

    /// <summary>面板版本：取 CHANGELOG.md 里第一行的版本号。</summary>
    public string Version
    {
        get
        {
            try
            {
                foreach (var line in File.ReadLines(Path.Combine(Folder, "CHANGELOG.md")))
                {
                    var text = line.TrimStart('#', ' ');
                    if (text.Length > 0 && char.IsDigit(text[0]))
                    {
                        var end = text.IndexOfAny(new[] { ' ', '—', '-' });
                        return end > 0 ? text[..end] : text;
                    }
                }
            }
            catch
            {
                // 没有 CHANGELOG 就不显示版本
            }
            return "";
        }
    }

    // ---------------------------------------------------------------- 状态
    public sealed class Info
    {
        public bool Available { get; set; }
        public bool Running { get; set; }
        public string BlockedBy { get; set; } = "";
        public int Port { get; set; }
        public string Url { get; set; } = "";
        public string Version { get; set; } = "";
    }

    public async Task<Info> StatusAsync()
    {
        var info = new Info
        {
            Available = Available,
            Port = Port,
            Url = Url,
            Version = Version,
        };
        if (!info.Available) return info;
        info.Running = await IsOwnDashboardAsync(info.Port);
        if (!info.Running && await PortUtil.IsOpenAsync(info.Port))
        {
            var owner = await PortUtil.OwnerPidAsync(info.Port, true);
            var cmd = owner > 0 ? ProcessTable.CommandLineOf(owner) : "";
            if (!string.IsNullOrEmpty(cmd) && cmd.Contains("squidbots.py", StringComparison.OrdinalIgnoreCase))
                info.BlockedBy = "另一个整合包的面板";
            else
            {
                var rows = await ProcessTable.RowsAsync(fresh: true);
                var row = rows.Find(item => item.Pid == owner);
                info.BlockedBy = row != null ? $"其它程序（{row.Name}）" : "其它程序";
            }
        }
        return info;
    }

    private bool CmdRunsOurScript(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return false;
        var normCmd = cmd.Replace('/', '\\');
        var normScript = Path.GetFullPath(Script).Replace('/', '\\');
        return normCmd.Contains(normScript, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 端口上跑的是本包脚本（命令行里的 squidbots.py 路径等于本包 Script，或上次本启动器拉起的子进程仍在）就算本包面板；
    /// 启动器重启后 _child 丢失也能按脚本路径认回来。绝不把别人家整合包的页面塞进面板。
    /// </summary>
    private async Task<bool> IsOwnDashboardAsync(int port)
    {
        if (!await PortUtil.IsOpenAsync(port)) return false;
        lock (_gate)
        {
            if (_child != null && !_child.HasExited) return true;
        }
        var owner = await PortUtil.OwnerPidAsync(port, true);
        if (owner <= 0) return false;
        var cmd = ProcessTable.CommandLineOf(owner);
        if (!string.IsNullOrEmpty(cmd))
        {
            if (CmdRunsOurScript(cmd))
            {
                lock (_gate) _trackedPid = owner;
                return true;
            }
            return false;
        }
        // 命令行读不到时退回旧的 python 路径兜底判断
        var rows = await ProcessTable.RowsAsync(fresh: true);
        var row = rows.Find(item => item.Pid == owner);
        if (row == null || !string.Equals(row.Name, "python.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var image = ProcessTable.PathOf(owner, fresh: true);
        if (string.IsNullOrEmpty(image)) return false;
        var pythonHome = Path.GetDirectoryName(Python) ?? "";
        if (image.StartsWith(pythonHome, StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate) _trackedPid = owner;
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- 配置同步
    /// <summary>
    /// 启动前把本包的真实路径与数据库参数写进 dashboard.json（玩家原有的 port / footer 等键保留）。
    /// 面板只认 Server\... 结构，直接用它自己的默认值会既连不上库也读不到机器人设置。
    /// </summary>
    public bool SyncSettings(bool mainRealm)
    {
        Dictionary<string, object> current;
        try
        {
            current = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(SettingsFile)) ?? new();
        }
        catch
        {
            current = new();
        }

        var root = _paths.PackRoot;
        current["repack"] = root;

        // 全局 configDir 只在起主服面板时写；多国度面板由面板自己按 Ronde 目录取配置
        var modules = Path.Combine(_paths.ServerDir, "configs", "modules");
        if (mainRealm && Directory.Exists(modules)) current["configDir"] = modules;
        else if (!mainRealm && current.TryGetValue("configDir", out var existing)
                 && existing is string text && text.Contains(Path.Combine("configs", "modules"), StringComparison.OrdinalIgnoreCase))
            current.Remove("configDir");

        var mysqlExe = Path.Combine(_paths.ServerDir, "mysql", "bin", "mysql.exe");
        if (File.Exists(mysqlExe)) current["mysqlExe"] = mysqlExe;

        var db = ReadWorldDatabaseInfo();
        if (db != null) current["mysqlArgs"] = db;

        void Put(string key, string path)
        {
            if (File.Exists(path)) current[key] = path;
        }
        Put("worldserverPath", Path.Combine(_paths.ServerDir, "worldserver.exe"));
        var logDir = Path.Combine(_paths.ServerDir, "logs");
        Put("coaLog", Path.Combine(logDir, "Playerbots.log"));
        if (Directory.Exists(Path.Combine(_paths.ServerDir, "Crashes"))) current["crashesDir"] = Path.Combine(_paths.ServerDir, "Crashes");
        if (File.Exists(Path.Combine(_paths.ServerDir, "ClientData", "dbc", "AreaTable.dbc")))
            current["dbcDir"] = Path.Combine(_paths.ServerDir, "ClientData", "dbc");
        if (!string.IsNullOrEmpty(_paths.ClientDir) && File.Exists(Path.Combine(_paths.ClientDir, "Data", "common.MPQ")))
            current["gameClient"] = _paths.ClientDir;
        // 设置由启动器统一写 conf，面板只读，不再重复提供编辑页
        current["settingsPage"] = false;

        try
        {
            var json = JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFile, json + Environment.NewLine, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn("写面板配置失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>从 worldserver.conf 的 WorldDatabaseInfo 取 host;port;user;password。</summary>
    private List<string> ReadWorldDatabaseInfo()
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(_paths.ServerDir, "configs", "worldserver.conf")))
            {
                var text = line.Trim();
                if (!text.StartsWith("WorldDatabaseInfo", StringComparison.Ordinal)) continue;
                var start = text.IndexOf('"');
                var end = text.LastIndexOf('"');
                if (start < 0 || end <= start) return null;
                var parts = text[(start + 1)..end].Split(';');
                var host = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : "127.0.0.1";
                var port = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "3306";
                var user = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : "acore";
                var pass = parts.Length > 3 ? parts[3] : "";
                return new List<string> { $"-h{host}", $"-P{port}", $"-u{user}", $"--password={pass}", "--default-character-set=utf8mb4" };
            }
        }
        catch (Exception ex)
        {
            _log.Warn("读世界库连接串失败：" + ex.Message);
        }
        return null;
    }

    // ---------------------------------------------------------------- 启停
    public async Task<Info> StartAsync(bool mainRealm = true, Action<string> progress = null)
    {
        if (!File.Exists(Script)) throw new InvalidOperationException("这个整合包没有装机器人面板（CoA-Bots\\Tools\\Dashboard\\squidbots.py）。");
        if (!File.Exists(Python)) throw new InvalidOperationException("这个整合包没有自带 Python（Runtime\\python\\python.exe），面板起不来。");

        var port = Port;
        var before = ReadConfigDir();
        SyncSettings(mainRealm);
        var after = ReadConfigDir();

        if (await IsOwnDashboardAsync(port))
        {
            // 已经在跑的是本包脚本：配置变了就重启它换配置；没变就直接收养显示运行中
            if (!string.IsNullOrEmpty(before) && !string.IsNullOrEmpty(after) && before != after)
            {
                progress?.Invoke("面板配置变了，重启本包面板…");
                await StopOwnListenerAsync(port);
            }
            else
            {
                return await StatusAsync();
            }
        }
        else if (await PortUtil.IsOpenAsync(port))
        {
            // 端口被别的整合包面板或无关程序占着：不强杀对方，自动找下一个空闲端口，写进 dashboard.json 再启动
            var freePort = FindFreePort(port + 1, port + 30);
            if (freePort <= 0)
                throw new InvalidOperationException($"端口 {port} 被占用，且附近端口（{port + 1}~{port + 30}）也不可用，无法启动机器人面板。");
            progress?.Invoke($"端口 {port} 被占用，自动改用端口 {freePort} 启动面板…");
            _log.Info($"面板端口 {port} 被其它进程占用，自动改用 {freePort}。");
            port = freePort;
        }

        WritePort(port);
        StopTrackedOnly();
        Directory.CreateDirectory(Path.Combine(_paths.PackRoot, "logs"));
        var logFile = Path.Combine(_paths.PackRoot, "logs", "launcher-dashboard.log");
        var start = new ProcessStartInfo
        {
            FileName = Python,
            Arguments = $"-B \"{Script}\"",
            WorkingDirectory = Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["COA_DASHBOARD_PORT"] = port.ToString();

        progress?.Invoke("正在启动机器人面板…");
        var child = Process.Start(start) ?? throw new InvalidOperationException("面板进程启动失败。");
        lock (_gate)
        {
            _child = child;
            _trackedPid = child.Id;
            _childRoot = _paths.PackRoot;
        }

        void Append(string line)
        {
            try
            {
                File.AppendAllText(logFile, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // 日志写不进去不影响面板本身
            }
        }
        Append($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} squidbots.py (port {port}) ====");
        child.OutputDataReceived += (_, e) => { if (e.Data != null) Append(e.Data); };
        child.ErrorDataReceived += (_, e) => { if (e.Data != null) Append(e.Data); };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await PortUtil.IsOpenAsync(port))
            {
                var info = await StatusAsync();
                if (info.Running)
                {
                    _log.Info($"机器人面板已就绪：{info.Url}");
                    return info;
                }
            }
            if (child.HasExited)
            {
                try { child.WaitForExit(2000); } catch { }
                throw new InvalidOperationException($"面板启动后立刻退出了（退出码 {child.ExitCode}）。\n{TailOfLog(logFile)}");
            }
            await Task.Delay(400);
        }
        try { if (!child.HasExited) KillTree(child.Id); } catch { }
        throw new TimeoutException($"面板 30 秒内没有在端口 {port} 上就绪。\n{TailOfLog(logFile)}");
    }

    private async Task StopOwnListenerAsync(int port)
    {
        var pid = await PortUtil.OwnerPidAsync(port, true);
        if (pid <= 0) return;
        var cmd = ProcessTable.CommandLineOf(pid);
        if (!CmdRunsOurScript(cmd) && pid != _trackedPid) return;
        KillTree(pid);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && await PortUtil.IsOpenAsync(port)) await Task.Delay(250);
    }

    private void StopTrackedOnly()
    {
        Process child;
        int trackedPid;
        lock (_gate)
        {
            child = _child;
            trackedPid = _trackedPid;
            _child = null;
            _trackedPid = 0;
            _childRoot = "";
        }
        try
        {
            if (child != null && !child.HasExited) KillTree(child.Id);
            else if (trackedPid > 0)
            {
                var cmd = ProcessTable.CommandLineOf(trackedPid);
                if (CmdRunsOurScript(cmd) && ProcessTable.Alive(trackedPid)) KillTree(trackedPid);
            }
        }
        catch (Exception ex)
        {
            _log.Warn("停止面板失败：" + ex.Message);
        }
    }

    public void Stop()
    {
        try
        {
            var port = Port;
            // 同步入口：防止跨 UI 上下文死锁，放到线程池里取监听 PID 并确认是本包脚本
            Task.Run(() => StopOwnListenerAsync(port)).GetAwaiter().GetResult();
        }
        catch (Exception ex) { _log.Warn("停止端口面板失败：" + ex.Message); }
        StopTrackedOnly();
    }

    private void WritePort(int port)
    {
        try
        {
            var dict = File.Exists(SettingsFile)
                ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(SettingsFile))
                : null;
            var node = new System.Text.Json.Nodes.JsonObject();
            if (dict != null)
                foreach (var kv in dict)
                    node[kv.Key] = System.Text.Json.Nodes.JsonNode.Parse(kv.Value.GetRawText());
            node["port"] = port;
            File.WriteAllText(SettingsFile, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            _log.Warn("写入面板端口失败：" + ex.Message);
        }
    }

    private static int FindFreePort(int from, int to)
    {
        for (var p = from; p <= to; p++)
        {
            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, p);
                listener.Start(1);
                listener.Stop();
                return p;
            }
            catch (SocketException) { }
        }
        return -1;
    }

    private static string TailOfLog(string logFile)
    {
        try
        {
            if (!File.Exists(logFile)) return "日志文件尚未生成。";
            var text = File.ReadAllText(logFile, Encoding.UTF8);
            var tail = text.Length > 1800 ? text[^1800..] : text;
            return "launcher-dashboard.log 末尾内容：\n" + tail.Trim();
        }
        catch (Exception ex) { return "读日志失败：" + ex.Message; }
    }

    private string ReadConfigDir()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            return doc.RootElement.TryGetProperty("configDir", out var value) ? value.GetString() ?? "" : "";
        }
        catch
        {
            return "";
        }
    }

    private void KillTree(int pid)
    {
        try
        {
            using var kill = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill.exe",
                Arguments = $"/PID {pid} /T /F",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            kill?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            _log.Warn($"结束进程 {pid} 失败：{ex.Message}");
        }
    }
}
//End By leewheel