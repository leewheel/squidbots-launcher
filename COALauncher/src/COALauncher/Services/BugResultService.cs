using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 2026-12-30
// 读取自己提交过的 BUG 处理结果（老大第 3 条：启动器里要能看结果，可刷新）。
//
// 安全链路：
//   请求走 SecureChannel（地址运行时派生 + HMAC 签名 + nonce 防重放），
//   参数带「查询码列表 + 本机密钥」，服务端双因子校验通过才返回。
//
// 刷新限流（老大明确要求）：
//   - 按「每条记录」单独计时，30 秒内不允许再刷；
//   - 打开卡片时的那一次刷新也计入限流，不能靠反复关开绕过；
//   - 手动刷新按钮在这 30 秒内置灰并显示倒计时。
public sealed class BugResultService
{
    /// <summary>单条记录的最小刷新间隔</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    private readonly AppServices _app;
    // code(大写) -> 上次成功发起查询的时间
    private readonly Dictionary<string, DateTimeOffset> _lastFetch = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public BugResultService(AppServices app) => _app = app;

    /// <summary>服务端返回的一条结果</summary>
    public sealed class Item
    {
        public string Code { get; set; } = "";
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Status { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string Stage { get; set; } = "";
        public string FixVersion { get; set; } = "";
        public string FixNote { get; set; } = "";
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
        public int ShotCount { get; set; }
        public List<Note> Notes { get; set; } = new();

        public sealed class Note
        {
            public string Text { get; set; } = "";
            public long CreatedAt { get; set; }
        }
    }

    public sealed class FetchResult
    {
        public bool Ok { get; init; }
        /// <summary>被本地 30 秒限流拦下（不是错误，界面显示倒计时即可）</summary>
        public bool Throttled { get; init; }
        /// <summary>剩余需要等待的秒数（Throttled 时有意义）</summary>
        public int WaitSeconds { get; init; }
        public string Message { get; init; } = "";
        public List<Item> Items { get; init; } = new();
    }

    /// <summary>某条记录还要等多少秒才能再刷（0 = 现在可以刷）</summary>
    public int SecondsUntilRefreshable(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return 0;
        lock (_lock)
        {
            if (!_lastFetch.TryGetValue(code, out var last)) return 0;
            var elapsed = DateTimeOffset.UtcNow - last;
            var left = RefreshInterval - elapsed;
            return left.TotalSeconds <= 0 ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        }
    }

    /// <summary>
    /// 拉取指定查询码对应的处理结果。
    /// 只要其中有任意一条还在 30 秒冷却内，整次请求就被拒（Throttled），
    /// 避免用「多选几条」的方式绕过限流。
    /// </summary>
    public async Task<FetchResult> FetchAsync(IReadOnlyList<string> codes)
    {
        var list = new List<string>();
        foreach (var c in codes)
        {
            var v = (c ?? "").Trim().ToUpperInvariant();
            if (v.Length == 12 && !list.Contains(v)) list.Add(v);
            if (list.Count >= 50) break;
        }
        if (list.Count == 0)
            return new FetchResult { Ok = false, Message = "本机还没有提交记录" };

        // 先算限流，任何一条在冷却中就整次拒绝
        var worst = 0;
        lock (_lock)
        {
            foreach (var code in list)
            {
                var s = SecondsUntilRefreshable(code);
                if (s > worst) worst = s;
            }
        }
        if (worst > 0)
            return new FetchResult { Ok = false, Throttled = true, WaitSeconds = worst, Message = $"{worst} 秒后可刷新" };

        var device = _app.BugCredentials?.DeviceKey ?? "";
        if (device.Length < 16)
            return new FetchResult { Ok = false, Message = "本机凭证异常，无法查询" };

        var url = SecureChannel.BugCheckUrl
                  + "?code=" + Uri.EscapeDataString(string.Join(",", list))
                  + "&device=" + Uri.EscapeDataString(device);

        // 先记时间再发请求：即使请求失败也要吃满 30 秒，防止用失败快速重试刷服务器
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var code in list) _lastFetch[code] = now;
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var req = SecureChannel.Signed(HttpMethod.Get, url);
            using var resp = await http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                return new FetchResult
                {
                    Ok = false,
                    Message = resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                        ? "查询过于频繁，请稍后再试"
                        : "暂时查不到结果，请稍后再试",
                };
            }

            var items = new List<Item>();
            using (var doc = JsonDocument.Parse(body))
            {
                if (doc.RootElement.TryGetProperty("bugs", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var it = new Item
                        {
                            Code = Str(el, "code"),
                            Id = Int(el, "id"),
                            Title = Str(el, "title"),
                            Description = Str(el, "description"),
                            Status = Str(el, "status"),
                            StatusText = Str(el, "status_text"),
                            Stage = Str(el, "stage"),
                            FixVersion = Str(el, "fix_version"),
                            FixNote = Str(el, "fix_note"),
                            CreatedAt = Long(el, "created_at"),
                            UpdatedAt = Long(el, "updated_at"),
                            ShotCount = Int(el, "shot_count"),
                        };
                        if (el.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var n in notes.EnumerateArray())
                                it.Notes.Add(new Item.Note { Text = Str(n, "note"), CreatedAt = Long(n, "created_at") });
                        }
                        items.Add(it);
                        // 顺手把最新状态写回本地，下次离线也能看到上次结果
                        //By leewheel 20261230 标题和单号一并回填，保证本地记录里「编号 → 标题」对得上
                        _app.BugCredentials?.UpdateFromServer(it.Code, it.Status, it.StatusText, it.Stage,
                            it.FixVersion, it.FixNote, it.UpdatedAt, it.Title, it.Id);
                    }
                }
            }

            return new FetchResult { Ok = true, Items = items };
        }
        catch (Exception ex)
        {
            try { _app.Log.Warn($"查询 BUG 结果失败：{ex.Message}"); } catch { }
            return new FetchResult { Ok = false, Message = "网络不通，请稍后再试" };
        }
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static long Long(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : 0;
}
