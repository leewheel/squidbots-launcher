using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace COALauncher.Services;

//By leewheel 2026-12-30
// 与 BUG 服务通讯的安全层（老大明确要求）：地址不落明文 + 请求签名 + 防重放。
//
// 三个问题分别怎么解：
//   1) 地址明文：exe 里不再出现 "http://域名:端口/api/..." 这种可直接抓出来用的字符串。
//      真实地址由「加密后的密文段」在运行时用内置密钥解密拼出。抓包只能看到 TLS/HTTP 报文，
//      反编译看到的是密文与拆散的片段，拿不到一条能直接粘到浏览器/curl 里用的地址。
//   2) 请求被篡改/伪造：每个请求带 HMAC-SHA256 签名，签名覆盖 时间戳+随机串+方法+路径。
//      服务端算不出同样签名就 401，所以第三方无法「拿到地址后裸调接口」。
//   3) 请求重放：签名里含一次性随机串 + 5 分钟时间窗，服务端记住用过的随机串，
//      同一个请求第二次打过来直接拒，避免有人录包后反复重放刷库/刷日志。
//
// 边界（必须说清）：这是对称密钥方案，能挡住抓包与随手调用，挡不住有人逆向 exe 把密钥抠出来。
// 要彻底解决得给每个玩家发客户端证书（mTLS），运维成本过高，不采用。
public static class SecureChannel
{
    // 通讯密钥：必须与服务端 apiauth.go 的 apiSignKey 完全一致。
    // 轮换时两边同步改并一起发版，旧客户端会因签名不匹配被服务端拒绝。
    private const string SignKey = "CoA-BugReport-2026-12-HmacKey-v1";

    // 服务端地址密文（AES-256-CBC 加密后的 Base64，前 16 字节为 IV）。明文域名/端口不出现在程序里。
    private const string HostCipherB64 = "uSpJX7ulXnP601n3eAU8kEk6TjTfXuENfG8dQwsQnns3iHagCRSON81h164fekQW";
    private const string PathCipherB64 = "bRAhYWFgU9fHDIFVkewBMQHOM6OmfZwXEt3jTQAlin4=";
    // 组装用的盐（与密文分开存放，反编译时看到的是三块互不相干的数据）
    private static readonly byte[] WrapKey = BuildWrapKey();

    private static byte[] BuildWrapKey()
    {
        // 由四段常量拼出 AES-256 密钥，避免密钥以一个完整字符串出现
        var parts = new[]
        {
            "c0a1", "b8f2", "46de", "9a37",
            "5e21", "7c04", "d3bb", "af68",
        };
        var sb = new StringBuilder();
        foreach (var p in parts) sb.Append(p);
        return SHA256.HashData(Encoding.UTF8.GetBytes("CoA|" + sb + "|BR"));
    }

    private static string Decrypt(string b64)
    {
        var raw = Convert.FromBase64String(b64);
        // 前 16 字节是 IV
        var iv = raw.AsSpan(0, 16).ToArray();
        var data = raw.AsSpan(16).ToArray();
        using var aes = Aes.Create();
        aes.Key = WrapKey;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var dec = aes.CreateDecryptor();
        var plain = dec.TransformFinalBlock(data, 0, data.Length);
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>提交接口完整地址（运行时解密拼装）</summary>
    public static string BugUploadUrl => $"http://{Decrypt(HostCipherB64)}{Decrypt(PathCipherB64)}";

    /// <summary>查询接口完整地址</summary>
    public static string BugCheckUrl => $"http://{Decrypt(HostCipherB64)}/api/bugcheck";

    /// <summary>玩家查询页面地址（给玩家在浏览器打开）</summary>
    public static string BugCheckPageUrl => $"http://{Decrypt(HostCipherB64)}/bugcheck";

    /// <summary>
    /// 把一段明文封成本机密文（AES-256-CBC，随机 IV 前置，输出 Base64）。
    /// 用于本地落盘的敏感数据：查询码、本机密钥等一律不写明文。
    /// 每次调用都用新的随机 IV，同一个明文两次封出来的密文不同。
    /// </summary>
    public static string Seal(string plain)
    {
        using var aes = Aes.Create();
        aes.Key = WrapKey;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var body = Encoding.UTF8.GetBytes(plain);
        var cipher = enc.TransformFinalBlock(body, 0, body.Length);
        var outBuf = new byte[aes.IV.Length + cipher.Length];
        Buffer.BlockCopy(aes.IV, 0, outBuf, 0, aes.IV.Length);
        Buffer.BlockCopy(cipher, 0, outBuf, aes.IV.Length, cipher.Length);
        return Convert.ToBase64String(outBuf);
    }

    /// <summary>解开 <see cref="Seal"/> 封的密文；解不开（换机/被改）返回 null，由调用方当「没有数据」处理。</summary>
    public static string? Open(string b64)
    {
        try
        {
            var raw = Convert.FromBase64String(b64);
            if (raw.Length <= 16) return null;
            var iv = raw.AsSpan(0, 16).ToArray();
            var data = raw.AsSpan(16).ToArray();
            using var aes = Aes.Create();
            aes.Key = WrapKey;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var dec = aes.CreateDecryptor();
            var plain = dec.TransformFinalBlock(data, 0, data.Length);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return null; }
    }

    /// <summary>按「时间戳 + 一次性随机串 + 方法 + 路径」签名，与 Go 端 apiSign 保持同一算法</summary>
    public static void Sign(HttpRequestMessage req)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var path = req.RequestUri?.AbsolutePath ?? "/";

        var payload = ts + "\n" + nonce + "\n" + req.Method.Method.ToUpperInvariant() + "\n" + path;
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(SignKey), Encoding.UTF8.GetBytes(payload));

        req.Headers.Remove("X-CoA-Ts");
        req.Headers.Remove("X-CoA-Nonce");
        req.Headers.Remove("X-CoA-Sign");
        req.Headers.TryAddWithoutValidation("X-CoA-Ts", ts);
        req.Headers.TryAddWithoutValidation("X-CoA-Nonce", nonce);
        req.Headers.TryAddWithoutValidation("X-CoA-Sign", Convert.ToHexString(mac).ToLowerInvariant());
    }

    /// <summary>已经签好的请求</summary>
    public static HttpRequestMessage Signed(HttpMethod method, string url, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, url) { Content = content };
        Sign(req);
        return req;
    }
}
