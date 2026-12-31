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
// 2) 打一个 zip：BUG信息.txt、环境信息.json、截图\、日志\（主服+每个国度的完整 logs 整目录）；
// 3) 以 multipart 上传到 BUG 服务，字段名与服务端约定一致，product 固定 COA。
// 另外保留「只打包不上传」的用法，服务器连不上时玩家可以直接把 zip 发出来。
public sealed class BugReportService
{
    //By leewheel 2026-12-30 老大第2条：服务器地址不再硬编码明文。
    // 真实地址由 SecureChannel 在运行时解密拼出，exe 里搜不到可直接使用的域名:端口。
    public static string DefaultEndpoint => SecureChannel.BugUploadUrl;
    public const string DefaultProduct = "COA";
    //By leewheel 20261230 老大要求：接收服务器连不上时，弹窗不暴露任何服务器信息
    //（地址/端口/异常详情/状态码/响应体一律不显示），只给这一句提示
    public const string ServerFaultText = "BUG提交服务器故障，暂时可不用，请稍后再试";
    private const long MaxShotBytes = 20 * 1024 * 1024;
    //By leewheel 20261231 老大要求：BUG 提交收集客户端 WTF（键位/宏/插件配置，实测仅几 MB）
    //  与 Client\Errors 当天的崩溃文件（Crash.txt/.dmp，单个几百 KB）。防呆上限：
    //  WTF 单文件 20MB / 总量 80MB，超限跳过并在包里写说明；Errors 只收当天，非当天一律不带。
    private const long MaxWtfFileBytes = 20 * 1024 * 1024;
    private const long MaxWtfTotalBytes = 80L * 1024 * 1024;
    private const long MaxErrorFileBytes = 50 * 1024 * 1024;
    //By leewheel 20261231 老大拍板：服务端日志整目录全打包（主服 + 国度），不挑文件。
    //  防呆只兜底：单文件 50MB / 日志总量 300MB，超限跳过并写进 附件说明.txt。
    private const long MaxServerLogFileBytes = 50 * 1024 * 1024;
    private const long MaxLogTotalBytes = 300L * 1024 * 1024;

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
        //By leewheel 20261231 老大要求：BUG 包附带客户端 WTF 与当天 Errors（数量统计进 Env）
        public bool HasClientWtf { get; set; }
        public int TodayErrorFiles { get; set; }
        //End By leewheel
        //By leewheel 20261231 老大实测反馈 bug_337：反馈包里只有主服 coa 的日志，玩家实际游玩的国度
        //  （如 WCR = reborn，RealmID 3）日志完全没进包，无法回放现场。
        //  老大拍板：不做任何挑选/推断，把整个 logs 全打包回来（主服 + 每个国度），附清单进 Env。
        public List<string> RealmLogs { get; set; } = new();
        //End By leewheel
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
        /// <summary>接收服务器不可达/故障：弹窗只允许显示 ServerFaultText，不得带任何服务器信息。</summary>
        public bool ServerUnavailable { get; init; }
        public string Message { get; init; } = "";
        public string ZipPath { get; init; } = "";
        public int Id { get; init; }
        //By leewheel 20261230 玩家自查凭证：服务端返回 12 位查询码与直达链接，
        // 玩家凭码在 /bugcheck 页面查自己这条的处理进度（不需要账号密码）。
        public string AccessCode { get; init; } = "";
        public string QueryUrl { get; init; } = "";
        //End By leewheel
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
            //By leewheel 20261231 WTF/当天错误统计（强制随包一起打包）
            HasClientWtf = Directory.Exists(Path.Combine(client ?? "", "WTF")),
            TodayErrorFiles = CountTodayErrors(Path.Combine(client ?? "", "Errors")),
            //End By leewheel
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
            //By leewheel 20261230 本机密钥：服务端只存哈希，查询时双因子校验
            Add("device_key", _app.BugCredentials?.DeviceKey ?? "");
            //End By leewheel

            var bytes = await File.ReadAllBytesAsync(zip);
            var fileContent = new ByteArrayContent(bytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            form.Add(fileContent, "zip", Path.GetFileName(zip));

            //By leewheel 20261230 走签名通道：地址运行时派生 + HMAC 签名 + 一次性 nonce 防重放
            using var request = SecureChannel.Signed(HttpMethod.Post,
                string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint, form);
            var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                try { _app.Log.Warn($"BUG 提交服务返回 {status}：{body[..Math.Min(body.Length, 200)]}"); } catch { }
                //By leewheel 20261230 区分「服务器故障」与「内容被服务端拒绝」：
                // 服务器明明在线，却返回 400（如"QQ号、标题、详细描述均为必填"）属于填写问题，
                // 绝不能弹「服务器故障」；只有 5xx / 429 才是服务端故障，才隐藏一切服务器信息。
                if (status >= 500 || status == 429)
                    return new Result { Ok = false, Uploaded = false, ServerUnavailable = true, Message = ServerFaultText, ZipPath = zip };
                var biz = ExtractServerError(body);
                return new Result { Ok = false, Uploaded = false, ServerUnavailable = false, Message = biz, ZipPath = zip };
            }

            var id = 0;
            var code = "";
            var queryUrl = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("id", out var idValue)) id = idValue.GetInt32();
                //By leewheel 20261230 服务端新版会多返回 access_code / query_url；
                // 老服务端没有这两个字段，取不到就留空，界面自动降级不显示查询码区域。
                if (doc.RootElement.TryGetProperty("access_code", out var codeValue))
                    code = codeValue.GetString() ?? "";
                if (doc.RootElement.TryGetProperty("query_url", out var urlValue))
                    queryUrl = urlValue.GetString() ?? "";
                //End By leewheel
            }
            catch { /* 不是 JSON 就当成功 */ }
            return new Result
            {
                Ok = true,
                Uploaded = true,
                Message = "提交成功" + (id > 0 ? $"，单号 {id}" : ""),
                ZipPath = zip,
                Id = id,
                AccessCode = code,
                QueryUrl = queryUrl,
            };
        }
        catch (Exception ex)
        {
            //By leewheel 20261230 连不上时 ex.Message 常带主机/端口/DNS 信息，一律只写日志、不进弹窗
            try { _app.Log.Warn($"BUG 提交服务连接失败：{ex.Message}"); } catch { }
            return new Result { Ok = false, Uploaded = false, ServerUnavailable = true, Message = ServerFaultText, ZipPath = zip };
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

        //By leewheel 20261231 老大拍板：别再挑文件，把整个 logs 全打包回来。
        //  bug_337 实测：原来只收主服 4 份日志尾部，玩家玩的国度（WCR=reborn）日志没进包，没法回放现场。
        //  现在收：主服 Server\logs 整目录 + Server\Crashes + 每个国度 Royaumes\<key>\Logs 整目录。
        //  目录名：日志\主服、日志\主服崩溃、日志\国度-<key>；防呆只兜底（单文件 50MB / 总量 300MB）。
        var skipped = new List<string>();
        if (includeLogs)
        {
            long total = 0;
            var mainLogs = Path.Combine(_app.Paths.ServerDir, "logs");
            if (Directory.Exists(mainLogs))
            {
                var copied = CopyDirAll(mainLogs, Path.Combine(logDir, "主服"), skipped,
                    MaxServerLogFileBytes, "主服logs", total);
                total += copied;
                if (copied == 0) try { Directory.Delete(Path.Combine(logDir, "主服"), true); } catch { }
                else env.RealmLogs.Add("主服");
            }
            var mainCrashes = Path.Combine(_app.Paths.ServerDir, "Crashes");
            if (Directory.Exists(mainCrashes))
            {
                var copied = CopyDirAll(mainCrashes, Path.Combine(logDir, "主服崩溃"), skipped,
                    MaxServerLogFileBytes, "主服Crashes", total);
                total += copied;
                if (copied == 0) try { Directory.Delete(Path.Combine(logDir, "主服崩溃"), true); } catch { }
            }
            var realmsRoot = Path.Combine(_app.Paths.ServerDir, "Royaumes");
            if (Directory.Exists(realmsRoot))
            {
                foreach (var dir in Directory.GetDirectories(realmsRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var realmLogs = Path.Combine(dir, "Logs");
                    if (!Directory.Exists(realmLogs)) continue;
                    var key = Path.GetFileName(dir);
                    var target = Path.Combine(logDir, "国度-" + key);
                    var copied = CopyDirAll(realmLogs, target, skipped, MaxServerLogFileBytes, "国度" + key, total);
                    total += copied;
                    if (copied == 0) try { Directory.Delete(target, true); } catch { }
                    else env.RealmLogs.Add(key);
                }
            }
        }
        else
        {
            try { Directory.Delete(logDir, true); } catch { }
        }

        //By leewheel 20261231 老大要求1：客户端 WTF 一起打包（键位/宏/插件设置都在里面，定位问题必需）
        //  强制附带（不给选）；超限的文件跳过并在 WTF附件说明.txt 里记录原因。
        if (includeLogs) CopyClientWtf(Path.Combine(temp, "客户端WTF"), skipped);
        // 老大要求2：Client\Errors 只收当天的错误文件（Crash.txt / .dmp），非当天的不要。
        if (includeLogs) CopyTodayClientErrors(Path.Combine(temp, "客户端错误"), skipped);
        if (skipped.Count > 0)
        {
            try { File.WriteAllText(Path.Combine(temp, "附件说明.txt"),
                "以下文件未打包进附件（超过大小上限或复制失败）：\n" + string.Join("\n", skipped), new UTF8Encoding(true)); }
            catch { }
        }
        //End By leewheel

        File.WriteAllText(Path.Combine(temp, "BUG信息.txt"), HumanText(qq, title, description, includeLogs, index, env), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(temp, "环境信息.json"), JsonSerializer.Serialize(env, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

        progress.Report("正在打包…");
        //By leewheel 20261231 zip 名带时间到秒：同一天同 QQ 同标题重复提交不互相覆盖
        var zipName = $"COA+{Sanitize(string.IsNullOrWhiteSpace(qq) ? "anonymous" : qq, 20)}+{Sanitize(title, 40)}+{DateTime.Now:yyyyMMdd-HHmmss}.zip";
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
        //By leewheel 20261231 老大要求：包内新增 客户端WTF / 客户端错误（仅当天），数量在 Collect 统计
        sb.AppendLine($"  客户端WTF : {(env.HasClientWtf ? "已附在包内「客户端WTF」目录" : "未找到 WTF 目录")}");
        sb.AppendLine($"  当天错误  : {(env.TodayErrorFiles > 0 ? $"已附 {env.TodayErrorFiles} 个当天文件在包内「客户端错误」目录" : "当天没有客户端错误文件")}");
        //End By leewheel
        //By leewheel 20261231 服务端日志整目录全打包：主服 + 每个国度的完整 logs（老大拍板，不挑文件）
        var realmKeys = env.RealmLogs.Where(x => x != "主服").ToList();
        sb.AppendLine($"服务端日志 : {(env.RealmLogs.Count > 0
            ? $"已整包附带（主服 + {realmKeys.Count} 个国度：{string.Join("、", realmKeys)}）在包内「日志」目录"
            : "未找到服务端日志")}");
        //End By leewheel
        if (env.RecentCrashes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("最近崩溃报告（logs/Crashes）:");
            foreach (var item in env.RecentCrashes) sb.AppendLine("  " + item);
        }
        return sb.ToString();
    }

    //By leewheel 20261231 服务端日志整目录复制（保留相对结构），老大拍板：整个 logs 全打包，不挑文件。
    //  防呆只兜底：单文件 perFileMax / 全包日志总量 MaxLogTotalBytes，超限跳过并记入 skipped。
    //  复制失败的文件也记入 skipped（不影响整包）。返回实际复制的字节数。
    private static long CopyDirAll(string source, string targetDir, List<string> skipped,
        long perFileMax, string tag, long totalBefore)
    {
        long copied = 0;
        try
        {
            if (!Directory.Exists(source)) return 0;
            var all = totalBefore;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
                    var rel = Path.GetRelativePath(source, file);
                    if (info.Length > perFileMax)
                    {
                        skipped.Add($"[{tag}] {rel}（{info.Length / 1048576.0:0.0} MB 超过单文件上限）");
                        continue;
                    }
                    if (all + copied + info.Length > MaxLogTotalBytes)
                    {
                        skipped.Add($"[{tag}] {rel}（日志总量超上限，未打包）");
                        continue;
                    }
                    var target = Path.Combine(targetDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target) ?? targetDir);
                    File.Copy(file, target, true);
                    copied += info.Length;
                }
                catch (Exception ex)
                {
                    skipped.Add($"[{tag}] {Path.GetFileName(file)}（复制失败：{ex.Message}）");
                }
            }
        }
        catch { /* 整目录失败不影响整包 */ }
        return copied;
    }

    //By leewheel 20261231 客户端 WTF 整目录收集：保留相对结构；跳过超限文件。
    //  老玩家 WTF 里可能混有旧缓存（Cache/Screenshots 引用等），单文件 20MB / 总量 80MB 封顶。
    private void CopyClientWtf(string targetDir, List<string> skipped)
    {
        try
        {
            var wtf = Path.Combine(_app.Paths.ClientDir ?? "", "WTF");
            if (!Directory.Exists(wtf)) return;
            Directory.CreateDirectory(targetDir);
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(wtf, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    var rel = Path.GetRelativePath(wtf, file);
                    if (len > MaxWtfFileBytes) { skipped.Add($"[WTF] {rel}（{len / 1048576.0:0.0} MB 超过单文件上限）"); continue; }
                    if (total + len > MaxWtfTotalBytes) { skipped.Add($"[WTF] {rel}（总量超上限，未打包）"); continue; }
                    var target = Path.Combine(targetDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target) ?? targetDir);
                    File.Copy(file, target, true);
                    total += len;
                }
                catch { /* 单个文件失败不影响整包 */ }
            }
        }
        catch { /* WTF 收集失败不影响整包 */ }
    }

    /// <summary>统计当天错误文件数（HumanText 展示用）。</summary>
    private static int CountTodayErrors(string errorsDir)
    {
        try
        {
            if (!Directory.Exists(errorsDir)) return 0;
            var today = DateTime.Today;
            return Directory.GetFiles(errorsDir).Count(f =>
                IsTodayErrorFile(f, today)
                && (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)));
        }
        catch { return 0; }
    }

    /// <summary>Client\Errors 只收当天的错误文件（Crash.txt/.dmp），非当天的不要（老大 20261231 要求）。
    ///  判定优先用文件名开头的日期（玩家错误文件命名为 "yyyy-MM-dd HH.mm.ss Crash.txt"），
    ///  文件名不带日期的才退回按最后修改时间判断 —— 避免玩家后来动过旧文件导致误收。</summary>
    private static bool IsTodayErrorFile(string file, DateTime today)
    {
        var m = Regex.Match(Path.GetFileName(file), @"^(\d{4}-\d{2}-\d{2})");
        if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
            return d == today;
        return File.GetLastWriteTime(file).Date == today;
    }

    private void CopyTodayClientErrors(string targetDir, List<string> skipped)
    {
        try
        {
            var errors = Path.Combine(_app.Paths.ClientDir ?? "", "Errors");
            if (!Directory.Exists(errors)) return;
            var today = DateTime.Today;
            var files = Directory.GetFiles(errors)
                .Where(f => IsTodayErrorFile(f, today)
                            && (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                                || f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(File.GetLastWriteTime)
                .ToList();
            if (files.Count == 0) return;
            Directory.CreateDirectory(targetDir);
            foreach (var file in files)
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    if (len > MaxErrorFileBytes) { skipped.Add($"[Errors] {Path.GetFileName(file)}（{len / 1048576.0:0.0} MB 超过单文件上限）"); continue; }
                    File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), true);
                }
                catch { /* 单个文件失败不影响整包 */ }
            }
        }
        catch { /* Errors 收集失败不影响整包 */ }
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

    /// <summary>从 4xx 响应体里取服务端给出的业务提示（如"必填"），只取纯文案，绝不拼地址/状态码/异常。</summary>
    private static string ExtractServerError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
            {
                var msg = e.GetString()?.Trim() ?? "";
                if (msg.Length > 0) return msg;
            }
            if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
            {
                var msg = m.GetString()?.Trim() ?? "";
                if (msg.Length > 0) return msg;
            }
        }
        catch { /* 非 JSON 用兜底文案 */ }
        return "提交内容有误，请检查填写内容后重试";
    }
}