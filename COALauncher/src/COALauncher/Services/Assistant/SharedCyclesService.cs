using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace COALauncher.Services.Assistant;

/// <summary>
/// By leewheel 20261231 共享循环服务器全链路（对齐原版 share_http_json / refresh_shared_from_server /
/// build_publish_payload / add_shared_cycle_to_mine 的核心路径）：
///  - GET  /api/v1/cycles?class_token=xx  拉取当前职业共享列表；
///  - GET  /api/v1/cycles/&lt;id&gt;          取单条内容（公开明文 / 私有 sealed 密文）；
///  - POST /api/v1/cycles                 发布（公开 content / 私有 sealed，服务端只存密文）；
///  - DELETE /api/v1/cycles/&lt;id&gt;         下架自己发布的；
///  - 本地缓存 assistant\shared_cycles\&lt;职业&gt;\ + meta assistant\shared_server.json（含已添加记录）。
/// </summary>
public static class SharedCyclesService
{
    public const string MetaFile = "shared_server.json";

    public sealed class SharedCycle
    {
        public string Id = "";
        public string Name = "";
        public string Desc = "";
        public string Author = "";
        public string Updated = "";
        public string Sha256 = "";
        public bool SourcePublic;
        public string ClassToken = "";
    }

    // ---------------- HTTP ----------------

    private static JsonObject HttpJson(string baseUrl, string path, string method, JsonObject payload, string token, int timeoutSec)
    {
        var base2 = (baseUrl ?? "").Trim().TrimEnd('/');
        if (base2.Length == 0) throw new InvalidOperationException("未配置共享服务器地址（请到「选项设置 → 共享服务器」填写）");
        if (!base2.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !base2.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            base2 = "https://" + base2;
        var url = base2 + "/" + (path ?? "").TrimStart('/');
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSec)) };
        using var req = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), url);
        req.Headers.Accept.ParseAdd("application/json");
        if (!string.IsNullOrWhiteSpace(token)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token.Trim());
        if (payload != null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            req.Content = new ByteArrayContent(bytes);
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            req.Content.Headers.ContentType.CharSet = "utf-8";
        }
        HttpResponseMessage resp;
        try { resp = http.SendAsync(req).GetAwaiter().GetResult(); }
        catch (Exception ex) { throw new InvalidOperationException("无法连接共享服务器：" + ex.Message); }
        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!resp.IsSuccessStatusCode)
        {
            var detail = "";
            try
            {
                var n = JsonNode.Parse(body) as JsonObject;
                detail = n?["error"]?.GetValue<string>() ?? n?["message"]?.GetValue<string>() ?? "";
            }
            catch { }
            throw new InvalidOperationException($"共享服务器返回 HTTP {(int)resp.StatusCode}{(detail.Length > 0 ? "：" + detail : "")}");
        }
        if (string.IsNullOrWhiteSpace(body)) return new JsonObject();
        JsonObject obj;
        try { obj = JsonNode.Parse(body) as JsonObject; }
        catch { throw new InvalidOperationException("共享服务器返回格式异常（非 JSON）"); }
        if (obj == null) throw new InvalidOperationException("共享服务器返回格式异常");
        if (obj.TryGetPropertyValue("ok", out var ok) && ok is JsonValue v && v.TryGetValue<bool>(out var b) && !b)
            throw new InvalidOperationException(obj["error"]?.GetValue<string>() ?? obj["message"]?.GetValue<string>() ?? "共享服务器拒绝请求");
        return obj;
    }

    public static List<SharedCycle> ListCycles(string server, string token, string classToken)
    {
        var path = "/api/v1/cycles" + (string.IsNullOrWhiteSpace(classToken) ? "" : "?class_token=" + Uri.EscapeDataString(classToken));
        var obj = HttpJson(server, path, "GET", null, token, 12);
        var outList = new List<SharedCycle>();
        if (obj.TryGetPropertyValue("cycles", out var cyc) && cyc is JsonArray arr)
        {
            foreach (var item in arr.OfType<JsonObject>())
            {
                var c = new SharedCycle
                {
                    Id = Str(item, "id", "cycle_id"),
                    Name = Str(item, "name") is { Length: > 0 } n ? n : "共享循环",
                    Desc = Str(item, "desc") ?? Str(item, "description") ?? "",
                    Author = string.IsNullOrWhiteSpace(Str(item, "author")) ? "匿名玩家" : Str(item, "author"),
                    Updated = Str(item, "updated_at") ?? Str(item, "updated") ?? "",
                    Sha256 = Str(item, "sha256") ?? "",
                    SourcePublic = item.TryGetPropertyValue("source_public", out var sp) && sp is JsonValue spv && spv.TryGetValue<bool>(out var spb) && spb,
                    ClassToken = Str(item, "class_token") ?? "",
                };
                if (c.Id.Length == 0) continue;
                outList.Add(c);
            }
        }
        return outList;
    }

    public static JsonObject GetCycle(string server, string token, string id) =>
        HttpJson(server, "/api/v1/cycles/" + Uri.EscapeDataString(id ?? ""), "GET", null, token, 12);

    public static JsonObject Publish(string server, string token, JsonObject payload) =>
        HttpJson(server, "/api/v1/cycles", "POST", payload ?? new JsonObject(), token, 20);

    public static void Delete(string server, string token, string id) =>
        HttpJson(server, "/api/v1/cycles/" + Uri.EscapeDataString(id ?? ""), "DELETE", null, token, 12);

    private static string Str(JsonObject o, params string[] keys)
    {
        foreach (var k in keys)
            if (o.TryGetPropertyValue(k, out var v) && v is JsonValue vv && vv.TryGetValue<string>(out var s) && s != null)
                return s;
        return "";
    }

    // ---------------- 本地 meta / 缓存 ----------------

    public static string CacheDir(string dataDir, string cn) => Path.Combine(dataDir, "shared_cycles", cn ?? "");

    public static JsonObject LoadMeta(string dataDir)
    {
        try
        {
            if (JsonUtil.ReadNode(Path.Combine(dataDir, MetaFile)) is JsonObject o) return o;
        }
        catch { }
        return new JsonObject { ["cycles"] = new JsonObject(), ["added"] = new JsonObject() };
    }

    public static void SaveMeta(string dataDir, JsonObject meta)
    {
        try { JsonUtil.WriteNode(Path.Combine(dataDir, MetaFile), meta); } catch { }
    }

    /// <summary>当前职业的服务器缓存条目（meta.cycles 里 class_cn 匹配的），按 server_id 索引。</summary>
    public static Dictionary<string, JsonObject> CachedForClass(JsonObject meta, string cn)
    {
        var d = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (meta.TryGetPropertyValue("cycles", out var c) && c is JsonObject cycles)
        {
            foreach (var kv in cycles)
                if (kv.Value is JsonObject e
                    && e.TryGetPropertyValue("class_cn", out var ccn) && ccn is JsonValue cv && cv.TryGetValue<string>(out var cs)
                    && cs == cn && e.TryGetPropertyValue("server_id", out var sid) && sid is JsonValue sv && sv.TryGetValue<string>(out var ss))
                    d[ss] = e;
        }
        return d;
    }

    /// <summary>某职业某循环名是否已添加过（meta.added）。</summary>
    public static JsonObject AddedEntry(JsonObject meta, string cn, string sourceName)
    {
        if (meta.TryGetPropertyValue("added", out var a) && a is JsonObject added
            && added.TryGetPropertyValue(cn ?? "", out var per) && per is JsonObject perObj
            && perObj.TryGetPropertyValue(sourceName ?? "", out var ent) && ent is JsonObject entObj)
            return entObj;
        return null;
    }

    public static void SetAdded(JsonObject meta, string cn, string sourceName, string localName, string localPath, bool readonlyCopy)
    {
        if (!meta.TryGetPropertyValue("added", out var a) || a is not JsonObject added)
            meta["added"] = added = new JsonObject();
        if (!added.TryGetPropertyValue(cn ?? "", out var per) || per is not JsonObject perObj)
            added[cn ?? ""] = perObj = new JsonObject();
        perObj[sourceName ?? ""] = new JsonObject
        {
            ["local_name"] = localName ?? "",
            ["local_path"] = localPath ?? "",
            ["readonly"] = readonlyCopy,
            ["at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
        };
    }

    public static string UniqueLocalName(string baseName, string myCyclesDir)
    {
        baseName = string.IsNullOrWhiteSpace(baseName) ? "共享循环" : baseName.Trim();
        if (!File.Exists(Path.Combine(myCyclesDir, baseName + ".INI"))
            && !File.Exists(Path.Combine(myCyclesDir, baseName + ".coacyc"))) return baseName;
        var cand = baseName + "-我的";
        if (!File.Exists(Path.Combine(myCyclesDir, cand + ".INI"))
            && !File.Exists(Path.Combine(myCyclesDir, cand + ".coacyc"))) return cand;
        for (int i = 2; i < 1000; i++)
        {
            var c2 = $"{baseName} ({i})";
            if (!File.Exists(Path.Combine(myCyclesDir, c2 + ".INI"))
                && !File.Exists(Path.Combine(myCyclesDir, c2 + ".coacyc"))) return c2;
        }
        return baseName + " " + DateTime.Now.Ticks;
    }

    /// <summary>发布载荷（对齐 build_publish_payload）：公开明文 content、私有 SecureChannel 封包 sealed；sha256 都不包含键位。</summary>
    public static JsonObject BuildPublishPayload(string classToken, string classCn, string author,
        string cycleName, string desc, string iniText, bool sourcePublic)
    {
        author = string.IsNullOrWhiteSpace(author) ? "匿名玩家" : author.Trim();
        var outObj = new JsonObject
        {
            ["author"] = author,
            ["class_token"] = classToken ?? "",
            ["class_cn"] = classCn ?? "",
            ["name"] = cycleName ?? "",
            ["desc"] = desc ?? "",
            ["description"] = desc ?? "",
            ["source_public"] = sourcePublic,
            ["visibility"] = sourcePublic ? "public" : "private",
        };
        if (sourcePublic)
        {
            var txt = iniText ?? "";
            outObj["content"] = txt;
            outObj["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(txt))).ToLowerInvariant();
        }
        else
        {
            var sealedB64 = SecureChannel.Seal(iniText ?? "");
            var raw = Convert.FromBase64String(sealedB64);
            outObj["sealed"] = sealedB64;
            outObj["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)).ToLowerInvariant();
        }
        return outObj;
    }
}
