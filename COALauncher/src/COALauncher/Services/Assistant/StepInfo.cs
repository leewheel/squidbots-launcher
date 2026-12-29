using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace COALauncher.Services.Assistant;

/// <summary>键位表步骤条目（keyset_coa.json classes.&lt;token&gt;.steps.&lt;skill&gt;）。</summary>
//By leewheel 20261229
public sealed class JsonStepInfo
{
    public string Key;
    public string Kind;
    public string MacroName;
    public string Body;
    public bool Force;
    public bool NoGcd;
    public List<JsonMacroVariant> Variants = new();

    public static JsonStepInfo FromElement(JsonElement e)
    {
        var r = new JsonStepInfo();
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("key", out var k)) r.Key = k.GetString();
            if (e.TryGetProperty("kind", out var kd)) r.Kind = kd.GetString();
            if (e.TryGetProperty("macro_name", out var mn)) r.MacroName = mn.GetString();
            if (e.TryGetProperty("body", out var b)) r.Body = b.GetString();
            if (e.TryGetProperty("force", out var f)) r.Force = f.ValueKind == JsonValueKind.True;
            if (e.TryGetProperty("no_gcd", out var ng)) r.NoGcd = ng.ValueKind == JsonValueKind.True;
            if (e.TryGetProperty("variants", out var vs) && vs.ValueKind == JsonValueKind.Array)
                foreach (var v in vs.EnumerateArray())
                {
                    var mv = new JsonMacroVariant();
                    if (v.TryGetProperty("key", out var vk)) mv.Key = vk.GetString();
                    if (v.TryGetProperty("body", out var vb)) mv.Body = vb.GetString();
                    r.Variants.Add(mv);
                }
        }
        else if (e.ValueKind == JsonValueKind.String)
        {
            r.Key = e.GetString();
            r.Kind = "key";
        }
        return r;
    }
}

public sealed class JsonMacroVariant
{
    public string Key;
    public string Body;
}

/// <summary>从 JsonElement（classes 节点）提取 steps 字典。</summary>
public static class StepInfoMap
{
    public static Dictionary<string, JsonStepInfo> FromJson(JsonElement classInfo)
    {
        var map = new Dictionary<string, JsonStepInfo>();
        if (classInfo.ValueKind != JsonValueKind.Object) return map;
        if (!classInfo.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in steps.EnumerateObject())
            map[p.Name] = JsonStepInfo.FromElement(p.Value);
        return map;
    }
}

/// <summary>宏体规范化：忽略 #showtooltip 与空行，统一补 #coaassistantflag 头（与 Python normalize_macro_body 一致）。</summary>
public static class MacroUtil
{
    public static string NormalizeBody(string body)
    {
        var b = (body ?? "").Replace("/r/n", "\n").Replace("\\r\\n", "\n").Replace("\\n", "\n");
        var lines = new List<string>();
        foreach (var ln in b.Split('\n'))
        {
            var t = ln.Trim();
            if (t.Length == 0 || t.StartsWith("#showtooltip", StringComparison.OrdinalIgnoreCase)) continue;
            lines.Add(t);
        }
        var joined = string.Join("\n", lines);
        if (!joined.StartsWith("#coaassistantflag")) joined = "#coaassistantflag\n" + joined;
        return joined;
    }
}

/// <summary>按循环 [MACROS] 选择宏变体；找不到回退主条目（与 Python resolve_step_info 一致）。</summary>
public static class StepResolver
{
    public static JsonStepInfo Resolve(Cycle cycle, JsonStepInfo info, string skill)
    {
        if (info?.Kind != "macro") return info;
        if (info.Variants == null || info.Variants.Count == 0 || cycle == null) return info;
        var b = skill.StartsWith("(宏)") ? skill[3..] : skill;
        string raw = null;
        if (!cycle.Macros.TryGetValue(b, out raw)) cycle.Macros.TryGetValue(skill, out raw);
        if (string.IsNullOrWhiteSpace(raw)) return info;
        var want = MacroUtil.NormalizeBody(raw);
        foreach (var v in info.Variants)
        {
            if (MacroUtil.NormalizeBody(v.Body) == want)
            {
                var outInfo = new JsonStepInfo
                {
                    Key = v.Key ?? info.Key,
                    Kind = info.Kind,
                    MacroName = info.MacroName,
                    Body = v.Body ?? info.Body,
                    Force = info.Force,
                    NoGcd = info.NoGcd,
                    Variants = info.Variants,
                };
                return outInfo;
            }
        }
        return info;
    }
}