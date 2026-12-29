using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 20261214 BUG 反馈（对齐原版 launcher/src/bug-report.cjs）：
// 1) 收集环境信息（启动器/服务端/客户端/系统/最近崩溃）；
// 2) 打一个 zip：BUG信息.txt、环境信息.json、截图\、日志\（日志尾部）；
// 3) 以 multipart 上传到 BUG 服务，字段名与服务端约定一致，product 固定 COA。
// 另外保留「只打包不上传」的用法，服务器连不上时玩家可以直接把 zip 发出来。
public sealed class BugReportService
{
    public const string DefaultEndpoint = "http://www.shboxi.com.cn:8081/api/bugreport";
    public const string DefaultProduct = "COA";
    private const long MaxLogTail = 2 * 1024 * 1024;
    private const long MaxShotBytes = 20 * 1024 * 1024;

    private readonly AppServices _app;

    public BugReportService(AppServices app) => _app = app;

    private static bool IsWorldRunning()
    {
        try { return Process.GetProcessesByName("worldserver").Length > 0; }
        catch { return false; }
    }

    public sealed class Env
    {
        public string CollectedAt { get; set; } = "";
        public string LauncherVersion { get; set; } = "";
        public string CoreVersion { get; set; } = "";
        //By leewheel 20261229 问题提交自动带入机器人版本（playerbots.conf 的 AiPlayerbot.Version，回退 CoA-Bots\release.json）
        public string BotsVersion { get; set; } = "";
        //End By leewheel
        public string LauncherExe { get; set; } = "";
        public string WorkDir { get; set; } = "";
        public string OSInfo { get; set; } = "";
        public string Arch { get; set; } = "";
        public string DotNetVersion { get; set; } = "";
        public bool ServerRunning { get; set; }
        public string WorldServerPath { get; set; } = "";
        public bool WorldServerExists { get; set; }
        public long WorldServerSize { get; set; }
        public string WorldServerTime { get; set; } = "";
        public string WorldServerMd5 { get; set; } = "";
        public string AuthServerPath { get; set; } = "";
        public bool AuthServerExists { get; set; }
        public string ClientInfo { get; set; } = "";
        public List<string> RecentCrashes { get; set; } = new();
    }

    //By leewheel 20261229 读取机器人版本：优先主服 playerbots.conf 首行 "# AiPlayerbot.Version = x.y.z"，回退 CoA-Bots\release.json
    public string ReadBotsVersion()
    {
        try
        {
            var conf = Path.Combine(_app.Paths.ServerDir ?? "", "configs", "modules", "playerbots.conf");
            if (File.Exists(conf))
            {
                var m = Regex.Match(File.ReadAllText(conf, Encoding.UTF8),
                    @"^[ \t]*#[ \t]*AiPlayerbot\.Version[ \t]*=[ \t]*([0-9][0-9.]*)", RegexOptions.Multiline);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        catch { }
        try
        {
            foreach (var root in new[] { _app.Paths.ServerDir ?? "", _app.Paths.PackRoot ?? "" })
            {
                var node = JsonUtil.ReadNode(Path.Combine(root, "CoA-Bots", "release.json"));
                if (node is JsonObject o)
                {
                    var v = o["version"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(v)) return v;
                }
            }
        }
        catch { }
        return "";
    }

    //By leewheel 20261229 提交内容里统一附带的三项版本摘要
    public string AttachSummary()
    {
        var core = string.IsNullOrWhiteSpace(_app.Repack?.CoreVersion) ? "未知" : _app.Repack!.CoreVersion;
        var bots = ReadBotsVersion();
        return $"启动器版本：{_app.AppVersion}；核心版本：{core}；机器人版本：{(string.IsNullOrWhiteSpace(bots) ? "未知" : bots)}";
    }
    //End By leewheel

    public sealed class Result
    {
        public bool Ok { get; init; }
        public bool Uploaded { get; init; }
        public string Message { get; init; } = "";
        public string ZipPath { get; init; } = "";
        public int Id { get; init; }
    }

    public Env Collect(bool serverRunning)
    {
        var server = _app.Paths.ServerDir;
        var world = Path.Combine(server, "worldserver.exe");
        var auth = Path.Combine(server, "authserver.exe");
        var client = _app.Paths.ClientDir;
        var crashes = new List<string>();
        foreach (var dir in new[] { Path.Combine(server, "Crashes"), Path.Combine(server, "logs") })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.GetFiles(dir).Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
                             .OrderByDescending(File.GetLastWriteTime).Take(5))
                    crashes.Add($"{Path.GetFileName(file)}  ({File.GetLastWriteTime(file):yyyy-MM-dd HH:mm:ss})");
            }
            catch { /* 列不出来就算了 */ }
        }

        var clientInfo = "";
        try
        {
            var exe = Path.Combine(client, "Ascension.exe");
            if (File.Exists(exe))
            {
                var info = new FileInfo(exe);
                clientInfo = $"Ascension.exe {info.Length / 1048576.0:0.0} MB / {info.LastWriteTime:yyyy-MM-dd}";
            }
        }
        catch { }

        return new Env
        {
            CollectedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            LauncherVersion = _app.AppVersion,
            CoreVersion = _app.Repack?.CoreVersion ?? "",
            BotsVersion = ReadBotsVersion(),
            LauncherExe = Environment.ProcessPath ?? "",
            WorkDir = _app.Paths.PackRoot,
            OSInfo = $"{Environment.OSVersion.VersionString}",
            Arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            DotNetVersion = Environment.Version.ToString(),
            ServerRunning = serverRunning,
            WorldServerPath = world,
            WorldServerExists = File.Exists(world),
            WorldServerSize = File.Exists(world) ? new FileInfo(world).Length : 0,
            WorldServerTime = File.Exists(world) ? File.GetLastWriteTime(world).ToString("yyyy-MM-dd HH:mm:ss") : "",
            WorldServerMd5 = Md5Of(world),
            AuthServerPath = auth,
            AuthServerExists = File.Exists(auth),
            ClientInfo = string.IsNullOrEmpty(clientInfo) ? "未找到客户端" : clientInfo,
            RecentCrashes = crashes,
        };
    }

    public async Task<Result> SubmitAsync(string qq, string title, string description, bool includeLogs,
        IReadOnlyList<string> screenshots, string endpoint, bool upload, IProgress<string> progress)
    {
        var env = Collect(IsWorldRunning());
        var zip = await Task.Run(() => BuildZip(env, qq, title, description, includeLogs, screenshots, progress));
        if (!upload)
            return new Result { Ok = true, Uploaded = false, Message = "已打好包（没有上传）：" + zip, ZipPath = zip };

        progress.Report("正在上传，" + (new FileInfo(zip).Length / 1048576.0).ToString("0.0") + " MB…");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            using var form = new MultipartFormDataContent();
            void Add(string name, string value) => form.Add(new StringContent(value ?? ""), name);
            Add("product", DefaultProduct);
            Add("qq", qq);
            Add("title", title);
            //By leewheel 20261229 提交内容自动带入：启动器版本 / 核心版本 / 机器人版本（描述正文末尾 + 独立字段双写，服务端任一方式展示都能看到）
            var autoLine = "【自动附带】" + AttachSummary();
            var descWithVersions = string.IsNullOrWhiteSpace(description) ? autoLine : description.TrimEnd() + "\n\n" + autoLine;
            Add("description", descWithVersions);
            Add("launcher_version", env.LauncherVersion);
            Add("core_version", env.CoreVersion);
            Add("bots_version", env.BotsVersion);
            Add("version_info", AttachSummary());
            //End By leewheel
            Add("server_version", env.WorldServerTime);
            Add("server_build", "文件版本 " + SafeSlice(env.WorldServerMd5, 12) + " / 文件时间 " + env.WorldServerTime);
            Add("server_file", "worldserver.exe");
            Add("server_size", env.WorldServerSize.ToString());
            Add("server_hash", env.WorldServerMd5);
            Add("client_info", env.ClientInfo);
            Add("os_info", env.OSInfo + " (" + env.Arch + ")");
            Add("env_json", JsonSerializer.Serialize(env, new JsonSerializerOptions { WriteIndented = false }));
            Add("shot_count", screenshots.Count.ToString());
            Add("log_included", includeLogs ? "1" : "0");
            Add("zip_name", Path.GetFileName(zip));

            var bytes = await File.ReadAllBytesAsync(zip);
            var fileContent = new ByteArrayContent(bytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            form.Add(fileContent, "zip", Path.GetFileName(zip));

            var response = await http.PostAsync(string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint, form);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                return new Result { Ok = false, Uploaded = false, Message = $"服务器返回 {(int)response.StatusCode}：{body[..Math.Min(body.Length, 200)]}", ZipPath = zip };

            var id = 0;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("id", out var idValue)) id = idValue.GetInt32();
            }
            catch { /* 不是 JSON 就当成功 */ }
            return new Result { Ok = true, Uploaded = true, Message = "提交成功" + (id > 0 ? $"，单号 {id}" : ""), ZipPath = zip, Id = id };
        }
        catch (Exception ex)
        {
            return new Result { Ok = false, Uploaded = false, Message = "上传失败：" + ex.Message + "\n可以先把打包好的 zip 手动发给管理员。", ZipPath = zip };
        }
    }

    private string BuildZip(Env env, string qq, string title, string description, bool includeLogs,
        IReadOnlyList<string> screenshots, IProgress<string> progress)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var temp = Path.Combine(Path.GetTempPath(), "COA_BugReport_" + stamp);
        var shotDir = Path.Combine(temp, "截图");
        var logDir = Path.Combine(temp, "日志");
        Directory.CreateDirectory(shotDir);
        Directory.CreateDirectory(logDir);

        var index = 0;
        foreach (var file in screenshots)
        {
            try
            {
                if (!File.Exists(file)) continue;
                if (new FileInfo(file).Length > MaxShotBytes) continue;
                index++;
                var target = Path.Combine(shotDir, $"截图{index:00}_{Sanitize(Path.GetFileNameWithoutExtension(file))}{Path.GetExtension(file)}");
                File.Copy(file, target, true);
            }
            catch { /* 单张失败不影响整包 */ }
        }

        if (includeLogs)
        {
            var logs = Path.Combine(_app.Paths.ServerDir, "logs");
            foreach (var name in new[] { "Server.log", "Errors.log", "launcher-world.log", "Playerbots.log" })
                CopyTail(Path.Combine(logs, name), Path.Combine(logDir, name), MaxLogTail);
            try
            {
                var today = DateTime.Today;
                var crashes = Directory.Exists(logs)
                    ? Directory.GetFiles(logs).Where(f => (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase))
                                                         && File.GetLastWriteTime(f).Date == today).Take(2).ToList()
                    : new List<string>();
                if (crashes.Count > 0)
                {
                    var dir = Path.Combine(logDir, "崩溃报告");
                    Directory.CreateDirectory(dir);
                    foreach (var file in crashes) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), true);
                }
            }
            catch { /* 崩溃报告可选 */ }
        }
        else
        {
            try { Directory.Delete(logDir, true); } catch { }
        }

        File.WriteAllText(Path.Combine(temp, "BUG信息.txt"), HumanText(qq, title, description, includeLogs, index, env), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(temp, "环境信息.json"), JsonSerializer.Serialize(env, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

        progress.Report("正在打包…");
        var zipName = $"COA+{Sanitize(string.IsNullOrWhiteSpace(qq) ? "anonymous" : qq, 20)}+{Sanitize(title, 40)}+{DateTime.Now:yyyyMMdd}.zip";
        var zipPath = Path.Combine(Path.GetTempPath(), zipName);
        try { File.Delete(zipPath); } catch { }
        ZipFile.CreateFromDirectory(temp, zipPath, CompressionLevel.Optimal, false);
        try { Directory.Delete(temp, true); } catch { }
        return zipPath;
    }

    private static string HumanText(string qq, string title, string description, bool includeLogs, int shotCount, Env env)
    {
        var sb = new StringBuilder();
        sb.AppendLine("========== CoA BUG 反馈 ==========");
        sb.AppendLine($"提交时间 : {env.CollectedAt}");
        sb.AppendLine($"QQ 号    : {qq}");
        sb.AppendLine($"标  题   : {title}");
        sb.AppendLine($"截图数量 : {shotCount}");
        sb.AppendLine($"附带日志 : {(includeLogs ? "是" : "否")}");
        sb.AppendLine();
        sb.AppendLine("---------- 详细描述 ----------");
        sb.AppendLine(description ?? "");
        sb.AppendLine();
        sb.AppendLine("---------- 运行环境（自动采集，请勿修改） ----------");
        sb.AppendLine($"启动器版本 : {env.LauncherVersion}");
        sb.AppendLine($"核心版本   : {(string.IsNullOrWhiteSpace(env.CoreVersion) ? "未知" : env.CoreVersion)}");
        sb.AppendLine($"机器人版本 : {(string.IsNullOrWhiteSpace(env.BotsVersion) ? "未知" : env.BotsVersion)}");
        sb.AppendLine($"启动器路径 : {env.LauncherExe}");
        sb.AppendLine($"运行目录   : {env.WorkDir}");
        sb.AppendLine($".NET 版本  : {env.DotNetVersion}");
        sb.AppendLine($"操作系统   : {env.OSInfo} ({env.Arch})");
        sb.AppendLine($"提交时服务器 : {(env.ServerRunning ? "运行中" : "未运行/启动失败")}");
        sb.AppendLine();
        sb.AppendLine("worldserver.exe:");
        sb.AppendLine($"  路径      : {env.WorldServerPath} (存在={env.WorldServerExists})");
        sb.AppendLine($"  文件大小  : {env.WorldServerSize} 字节");
        sb.AppendLine($"  文件时间  : {env.WorldServerTime}");
        sb.AppendLine($"  MD5       : {env.WorldServerMd5}");
        sb.AppendLine();
        sb.AppendLine("authserver.exe:");
        sb.AppendLine($"  路径      : {env.AuthServerPath} (存在={env.AuthServerExists})");
        sb.AppendLine();
        sb.AppendLine("客户端:");
        sb.AppendLine($"  {env.ClientInfo}");
        if (env.RecentCrashes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("最近崩溃报告（logs/Crashes）:");
            foreach (var item in env.RecentCrashes) sb.AppendLine("  " + item);
        }
        return sb.ToString();
    }

    private static void CopyTail(string source, string target, long maxBytes)
    {
        try
        {
            if (!File.Exists(source)) return;
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var start = Math.Max(0, input.Length - maxBytes);
            input.Seek(start, SeekOrigin.Begin);
            using var output = File.Create(target);
            input.CopyTo(output);
        }
        catch { /* 单份日志失败不影响整包 */ }
    }

    private static string Md5Of(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(MD5.HashData(stream)).ToLowerInvariant();
        }
        catch { return ""; }
    }

    private static string Sanitize(string text, int max = 40)
    {
        var clean = new string((text ?? "").Select(c => "\\/:*?\"<>|\r\n\t".Contains(c) ? '_' : c).ToArray()).Trim();
        if (clean.Length == 0) clean = "x";
        return clean.Length <= max ? clean : clean[..max];
    }

    private static string SafeSlice(string text, int len) => string.IsNullOrEmpty(text) ? "" : text[..Math.Min(len, text.Length)];
}