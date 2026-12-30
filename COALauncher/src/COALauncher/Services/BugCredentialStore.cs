using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace COALauncher.Services;

//By leewheel 2026-12-30
// 「我的提交」本地凭证库。
//
// 解决老大第 1 条：只有提交者本人能看到自己提交的问题处理结果。
// 做法是双因子：
//   ① 提交成功 → 服务端返回 12 位查询码（记录的唯一标识）；
//   ② 提交时本机生成 128 bit 随机「本机密钥」，只写在本机，绝不上传明文（服务端只存其哈希）。
// 查询时两者必须同时匹配。查询码被截图转发给别人也没用 —— 他机器上没有这把密钥。
//
//By leewheel 20261230 老大要求：查询码这类东西不要显示在界面上，落盘也必须密文保存。
//   ⇒ 存储位置改到整合包 Server\configs\coa-cred.dat，整个文件 AES-256-CBC 加密后落盘，
//     记事本打开只能看到一串 Base64 密文，看不到任何查询码、标题、密钥明文。
//   ⇒ 本机密钥也并进这个加密文件，不再单独放 .bugdevice 明文。
//   ⇒ 界面上不再展示查询码全文，只留「已保存到本机」这种状态提示。
public sealed class BugCredentialStore
{
    private const string FileName = "coa-cred.dat";
    private readonly string _file;
    private readonly object _lock = new();
    private List<Entry> _items = new();
    private string _deviceKey = "";

    /// <summary>一条本地提交记录</summary>
    public sealed class Entry
    {
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public long CreatedAt { get; set; }
        public int ServerId { get; set; }
        // 最近一次已知状态（离线时也能显示上次看到的结果）
        public string Status { get; set; } = "";
        public string StatusText { get; set; } = "";
        public string Stage { get; set; } = "";
        public string FixVersion { get; set; } = "";
        public string FixNote { get; set; } = "";
        public long UpdatedAt { get; set; }
    }

    /// <summary>落盘的明文结构（只在内存里出现，写盘前整段加密）</summary>
    private sealed class Vault
    {
        public int Version { get; set; } = 1;
        public string DeviceKey { get; set; } = "";
        public List<Entry> Items { get; set; } = new();
    }

    public BugCredentialStore(AppPaths paths)
    {
        _file = Path.Combine(paths.CredentialDir, FileName);
        Directory.CreateDirectory(paths.CredentialDir);
        Load();
        MigrateLegacy(paths);
    }

    /// <summary>凭证文件位置（排查时给管理员看，不含内容）</summary>
    public string VaultPath => _file;

    /// <summary>
    /// 本机密钥（128 bit 随机，Base64）。首次使用时生成，之后固定不变。
    /// 存在加密保险箱里；这里返回的是解密后的明文，只用于跟服务端做双因子校验，绝不显示给玩家。
    /// </summary>
    public string DeviceKey
    {
        get
        {
            lock (_lock)
            {
                if (_deviceKey.Length >= 16) return _deviceKey;
                _deviceKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
                    .Replace("+", "").Replace("/", "").Replace("=", "");
                Save();
                return _deviceKey;
            }
        }
    }

    public IReadOnlyList<Entry> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public bool IsEmpty
    {
        get { lock (_lock) return _items.Count == 0; }
    }

    /// <summary>提交成功后记一条</summary>
    public void Add(string code, string title, int serverId)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        lock (_lock)
        {
            _items.RemoveAll(e => string.Equals(e.Code, code, StringComparison.OrdinalIgnoreCase));
            _items.Insert(0, new Entry
            {
                Code = code,
                Title = title,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ServerId = serverId,
            });
            if (_items.Count > 200) _items.RemoveRange(200, _items.Count - 200);
            Save();
        }
    }

    /// <summary>把服务端返回的最新状态回写到本地（离线时也能显示上次结果）</summary>
    //By leewheel 20261230 老大要求：本地记录必须带上「编号对应的标题」，
    // 不然只剩一个单号，玩家根本不知道是哪条问题。服务端返回的 title/id 一律回填补齐。
    public void UpdateFromServer(string code, string status, string statusText, string stage,
        string fixVersion, string fixNote, long updatedAt, string title = "", int serverId = 0)
    {
        lock (_lock)
        {
            var e = _items.Find(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
            if (e == null) return;
            e.Status = status ?? "";
            e.StatusText = statusText ?? "";
            e.Stage = stage ?? "";
            e.FixVersion = fixVersion ?? "";
            e.FixNote = fixNote ?? "";
            e.UpdatedAt = updatedAt;
            if (!string.IsNullOrWhiteSpace(title)) e.Title = title.Trim();
            if (serverId > 0) e.ServerId = serverId;
            Save();
        }
    }

    /// <summary>清空本地记录（不动本机密钥，避免以后提交的记录与旧记录不一致）</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _items = new List<Entry>();
            Save();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var b64 = File.ReadAllText(_file).Trim();
            if (b64.Length == 0) return;
            var plain = SecureChannel.Open(b64);
            if (plain == null) return;   // 解不开就当作空库，不崩
            var v = JsonSerializer.Deserialize<Vault>(plain);
            if (v == null) return;
            _items = v.Items ?? new List<Entry>();
            _deviceKey = v.DeviceKey ?? "";
        }
        catch { _items = new List<Entry>(); }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new Vault { DeviceKey = _deviceKey, Items = _items });
            var sealedB64 = SecureChannel.Seal(json);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, sealedB64, new UTF8Encoding(false));
            File.Move(tmp, _file, overwrite: true);
            try { File.SetAttributes(_file, FileAttributes.Hidden); } catch { }
        }
        catch { /* 写失败不影响本次使用 */ }
    }

    /// <summary>
    /// 把老版本留下的明文文件（configs\bug-credentials.json / configs\.bugdevice）
    /// 读进加密保险箱后删除，避免机器上同时留着一份明文查询码。
    /// </summary>
    private void MigrateLegacy(AppPaths paths)
    {
        var oldJson = Path.Combine(paths.DataDir, "bug-credentials.json");
        var oldKey = Path.Combine(paths.DataDir, ".bugdevice");
        var migrated = false;

        try
        {
            if (File.Exists(oldJson))
            {
                var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(oldJson));
                if (list is { Count: > 0 })
                {
                    lock (_lock)
                    {
                        foreach (var e in list)
                            if (!_items.Exists(x => string.Equals(x.Code, e.Code, StringComparison.OrdinalIgnoreCase)))
                                _items.Add(e);
                    }
                    migrated = true;
                }
            }
        }
        catch { }

        try
        {
            if (File.Exists(oldKey))
            {
                var k = File.ReadAllText(oldKey).Trim();
                if (k.Length >= 16 && _deviceKey.Length < 16) { _deviceKey = k; migrated = true; }
            }
        }
        catch { }

        if (!migrated) { TryDelete(oldJson); TryDelete(oldKey); return; }

        Save();
        TryDelete(oldJson);
        TryDelete(oldKey);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch { }
    }
}
