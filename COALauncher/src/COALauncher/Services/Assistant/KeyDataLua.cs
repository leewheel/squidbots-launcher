using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace COALauncher.Services.Assistant;

/// <summary>
/// By leewheel 20261230 插件键位表 CoAKeyData.lua 的读写（对齐原版 gui/coa_qt.py
/// keydata_entries_span / _read_keydata_desired / _write_keydata_desired）：
/// 只动当前职业 entries 块里「期望键位」字段，其余原样保留。
/// </summary>
public static class KeyDataLua
{
    private static readonly Regex EntryRe = new(
        @"kind\s*=\s*""(macro|spell)"",\s*key\s*=\s*""([^""]*)""\s*,\s*name\s*=\s*""([^""]+)""",
        RegexOptions.Compiled);

    /// <summary>返回职业 cidx 的 entries = { ... } 内部区间；括号配平扫描，字符串内转义安全。</summary>
    public static (int Start, int End)? EntriesSpan(string src, int cidx)
    {
        if (string.IsNullOrEmpty(src)) return null;
        var m = Regex.Match(src, @"\[" + cidx + @"\]\s*=\s*\{");
        if (!m.Success) return null;
        int e = src.IndexOf("entries", m.Index + m.Length, StringComparison.Ordinal);
        if (e < 0 || e > m.Index + m.Length + 500) return null;
        int brace = src.IndexOf('{', e, Math.Min(60, src.Length - e));
        if (brace < 0) return null;

        int depth = 0;
        bool inStr = false, esc = false;
        for (int i = brace; i < src.Length; i++)
        {
            char ch = src[i];
            if (inStr)
            {
                if (esc) esc = false;
                else if (ch == '\\') esc = true;
                else if (ch == '"') inStr = false;
            }
            else
            {
                if (ch == '"') inStr = true;
                else if (ch == '{') depth++;
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0) return (brace + 1, i);
                }
            }
        }
        return null;
    }

    /// <summary>读当前职业期望键位：(kind, name) → key。</summary>
    public static Dictionary<(string Kind, string Name), string> ReadDesired(string path, int cidx)
    {
        var map = new Dictionary<(string, string), string>();
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return map;
            var src = File.ReadAllText(path, Encoding.UTF8);
            var span = EntriesSpan(src, cidx);
            if (span == null) return map;
            var block = src.Substring(span.Value.Start, span.Value.End - span.Value.Start);
            foreach (Match m in EntryRe.Matches(block))
            {
                var key = (m.Groups[1].Value, m.Groups[3].Value);
                if (!map.ContainsKey(key)) map[key] = m.Groups[2].Value;
            }
        }
        catch { }
        return map;
    }

    /// <summary>改某条目的期望键位；成功返回 true 与错误信息。</summary>
    public static bool WriteDesired(string path, int cidx, string kind, string name, string newKey, out string error)
    {
        error = "";
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { error = "键位表文件不存在：" + path; return false; }
            var src = File.ReadAllText(path, Encoding.UTF8);
            var span = EntriesSpan(src, cidx);
            if (span == null) { error = $"CoAKeyData.lua 中找不到职业块 {cidx}"; return false; }
            var block = src.Substring(span.Value.Start, span.Value.End - span.Value.Start);
            var pat = new Regex(
                @"(kind\s*=\s*""" + Regex.Escape(kind) + @""",\s*key\s*=\s*"")([^""]*)("",\s*name\s*=\s*""" +
                Regex.Escape(name) + @""")");
            var mm = pat.Match(block);
            if (!mm.Success) { error = $"找不到条目 {kind} / {name}"; return false; }
            var blobk = block.Substring(0, mm.Index) + mm.Groups[1].Value + newKey + mm.Groups[3].Value +
                        block.Substring(mm.Index + mm.Length);
            var newsrc = src.Substring(0, span.Value.Start) + blobk + src.Substring(span.Value.End);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, newsrc, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
