using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace COALauncher.Services;

//By leewheel 20261214 统一的 JSON 读写：容忍注释与尾逗号，写盘一律缩进、原子替换
public static class JsonUtil
{
    public static readonly JsonSerializerOptions ReadOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static T Read<T>(string file, T fallback = default)
    {
        try
        {
            if (!File.Exists(file)) return fallback;
            var text = File.ReadAllText(file, Encoding.UTF8).TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            return JsonSerializer.Deserialize<T>(text, ReadOptions) ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    public static JsonNode ReadNode(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var text = File.ReadAllText(file, Encoding.UTF8).TrimStart('\uFEFF');
            return JsonNode.Parse(text, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch
        {
            return null;
        }
    }

    public static void Write<T>(string file, T value)
    {
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, WriteOptions), new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(tmp, file, null);
        else File.Move(tmp, file);
    }

    //By leewheel 20261214 只要序列化结果、不落盘（转服备份的 .json 说明文件用）
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, WriteOptions);
    //End By leewheel

    public static void WriteNode(string file, JsonNode value)
    {
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, value?.ToJsonString(WriteOptions) ?? "{}", new UTF8Encoding(false));
        if (File.Exists(file)) File.Replace(tmp, file, null);
        else File.Move(tmp, file);
    }
}