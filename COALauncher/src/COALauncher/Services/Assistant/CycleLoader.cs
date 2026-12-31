using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using COALauncher.Services;

namespace COALauncher.Services.Assistant;

/// <summary>
/// COA小助手数据层：循环 INI / keyset / spell_names / classes 的加载与解析，
/// 语义与 Python 侧 Cycle / load_keyset / load_names_map / find_cycle 一致。
/// 作者：吃吃 QQ：445919061
/// </summary>
//By leewheel 20261229
public sealed class CycleInfo
{
    public string Name;
    public string File;
    public string Class;          // keyset 里的 class token（BARBARIAN 等）
    public int Steps;
    public string Path;
    /// <summary>By leewheel 20261229 原版共享循环表「循环说明」列：取 INI 头部注释/描述，没有就留空。</summary>
    public string Description = "";
}

public sealed class Cycle
{
    public string Name;
    public string File;
    public readonly Dictionary<string, List<int>> Idmap = new();
    public readonly Dictionary<string, string> Macros = new();
    public readonly Dictionary<string, AssistantEngine.Node> Groups = new();
    public readonly Dictionary<string, AssistantEngine.Node> Vars = new();
    public readonly List<CycleStep> Steps = new();
    public readonly List<(int Num, string Skill, string Expr, string Err)> ParseErrors = new();
    public bool AllowsFriendly;    // 条件正向要求 Param[2021]（治疗/辅助循环才允许友方目标输出）

    public static Cycle FromIni(string path)
    {
        //By leewheel 20261231 只读私有副本（.coacyc，SecureChannel 封包）先解封再解析
        if (path != null && path.EndsWith(".coacyc", StringComparison.OrdinalIgnoreCase))
        {
            var sealedB64 = System.IO.File.ReadAllText(path, Encoding.UTF8).Trim();
            var plain = SecureChannel.Open(sealedB64) ?? throw new InvalidOperationException("只读循环副本解密失败：" + path);
            return FromText(plain, Path.GetFileNameWithoutExtension(path));
        }
        //By leewheel 20261230 读循环 INI 走 IniText（UTF-8/GB18030 自动识别），编辑器另存的 GB18030 循环才不会乱码
        var text = IniText.Read(path);
        return FromText(text, Path.GetFileName(path));

        Cycle FromText(string text, string fileName)
        {
        var ini = ParseIniSections(text);
        var special = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2" };
        var names = ini.Keys.Where(s => !special.Contains(s)).ToList();
        if (names.Count == 0) throw new InvalidOperationException("no cycle section in " + path);
        var c = new Cycle { Name = names[0] }; c.File = fileName;
        if (!ini.TryGetValue(c.Name, out var section))
        {
            var cand = names.FirstOrDefault(s => s.Contains(c.Name) || c.Name.Contains(s));
            if (cand == null) throw new KeyNotFound($"cycle {c.Name} not found in {path}");
            c.Name = cand;
            section = ini[cand];
        }

        foreach (var (k, v) in ini.TryGetValue("IDMAP-USER", out var idmapList) ? idmapList : Enumerable.Empty<(string, string)>())
        {
            var body = v.Split(':', 2)[0];
            var ids = body.Split(',').Select(x => x.Trim()).Where(x => x.All(char.IsDigit)).Select(int.Parse).ToList();
            if (ids.Count > 0) c.Idmap[k.Trim()] = ids;
        }
        foreach (var (k, v) in ini.TryGetValue("MACROS", out var macroList) ? macroList : Enumerable.Empty<(string, string)>())
            c.Macros[k] = v.Replace("/r/n", "\n").Trim();

        var conds = new List<(int, string, string)>();
        foreach (var (k, v) in section)
        {
            var m = Regex.Match(k, @"^Condition(\d+)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var body = v.Trim();
            int ci = body.IndexOf(':');
            if (ci < 0) continue;
            conds.Add((int.Parse(m.Groups[1].Value), body[..ci].Trim(), body[(ci + 1)..].Trim()));
        }
        conds.Sort((a, b) => a.Item1.CompareTo(b.Item1));

        // 正向 Param[2021]（非 !Param[2021]）→ 允许友方目标（与 Python 一致，跳过 IDLE/TAB 清理行）
        foreach (var (_, skill, expr) in conds)
        {
            if (skill is "IDLE" or "idle" or "停止按键" or "TAB" or "tab" or "(宏)TAB") continue;
            foreach (Match mm in Regex.Matches(expr, @"Param\[0?2021\]", RegexOptions.IgnoreCase))
            {
                if (!expr[..mm.Index].TrimEnd().EndsWith("!")) { c.AllowsFriendly = true; break; }
            }
            if (c.AllowsFriendly) break;
        }

        foreach (var (num, skill, expr) in conds)
        {
            try
            {
                //By leewheel 20261231 原版 * 前缀 = 不需公共 GCD：解析时剥掉存 CycleStep.NoGcd，
                //  运行时 Evaluator.IsNoGcdStep 才能跳过 GCD 等待（此前词法器遇到 * 直接跳过，标记被丢弃）。
                var body = expr.TrimStart();
                bool noGcd = body.StartsWith("*");
                if (noGcd) body = body[1..].Trim();
                var ast = AssistantEngine.Parser.Parse(body);
                if (skill.StartsWith("{") && skill.EndsWith("}") && skill.Count(ch => ch == '{') == 1)
                {
                    c.Groups[skill[1..^1].Trim()] = ast;
                    continue;
                }
                if (skill.StartsWith("$"))
                {
                    c.Vars[skill[1..].Trim()] = ast;
                    continue;
                }
                c.Steps.Add(new CycleStep { Num = num, Skill = skill, Expr = expr, Ast = ast, NoGcd = noGcd });
            }
            catch (Exception ex)
            {
                c.ParseErrors.Add((num, skill, expr, ex.Message));
            }
        }
        return c;
        }
    }

    /// <summary>与 Python parse_ini_sections 一致：[节] 分组，k=v 收进当前节；非节内行丢弃。</summary>
    public static Dictionary<string, List<(string K, string V)>> ParseIniSections(string text)
    {
        var outd = new Dictionary<string, List<(string, string)>>();
        string cur = null;
        foreach (var line in text.Split('\n'))
        {
            var s = line.Trim();
            if (s.Length == 0) continue;
            if (s.StartsWith("[") && s.EndsWith("]"))
            {
                cur = s[1..^1];
                if (!outd.ContainsKey(cur)) outd[cur] = new List<(string, string)>();
                continue;
            }
            if (cur == null) continue;
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            outd[cur].Add((line[..eq].Trim(), line[(eq + 1)..]));
        }
        return outd;
    }

    private sealed class KeyNotFound : Exception { public KeyNotFound(string m) : base(m) { } }
}

public sealed class CycleStep
{
    public int Num;
    public string Skill;
    public string Expr;
    public AssistantEngine.Node Ast;
    /// <summary>By leewheel 20261231 原版 * 前缀：此步骤不需等公共 GCD（IDLE/停止按键也视为无 GCD）。</summary>
    public bool NoGcd;
}

/// <summary>keyset 加载结果：职业表 + 循环索引。</summary>
public sealed class Keyset
{
    public Dictionary<string, JsonElement> Classes = new();       // token -> {index, cn, en, steps}
    public List<CycleInfo> Cycles = new();
    public Dictionary<string, List<int>> Names = new();           // spell_names_coa.json

    /// <summary>By leewheel 20261229 只读 INI 头部第一行 Desc=，读不到就返回空串（列表加载不能因为缺文件而炸）。</summary>
    internal static string ReadCycleDesc(string path) => CycleDesc.Read(path);

    public static Keyset Load(string dir)
    {
        var ks = new Keyset();
        var ksPath = Path.Combine(dir, "keyset_coa.json");
        if (!File.Exists(ksPath)) throw new FileNotFoundException("缺 keyset_coa.json", ksPath);
        using var doc = JsonDocument.Parse(File.ReadAllText(ksPath));
        var root = doc.RootElement;
        if (root.TryGetProperty("classes", out var classes))
            foreach (var p in classes.EnumerateObject())
                ks.Classes[p.Name] = p.Value.Clone();
        if (root.TryGetProperty("cycles", out var cycles) && cycles.ValueKind == JsonValueKind.Array)
            foreach (var c in cycles.EnumerateArray())
                ks.Cycles.Add(new CycleInfo
                {
                    Name = c.TryGetProperty("name", out var n) ? n.GetString() : "",
                    File = c.TryGetProperty("file", out var f) ? f.GetString() : "",
                    Class = c.TryGetProperty("class", out var cl) ? cl.GetString() : "",
                    Steps = c.TryGetProperty("steps", out var st) ? st.GetInt32() : 0,
                    Path = c.TryGetProperty("path", out var pth) ? pth.GetString() : "",
                    //By leewheel 20261229 原版共享循环表「循环说明」列 = INI 头部 Desc= 行（keyset 里没这字段）
                    Description = ReadCycleDesc(Path.Combine(dir,
                        c.TryGetProperty("path", out var pth2) ? pth2.GetString() : "")),
                });

        var namesPath = Path.Combine(dir, "spell_names_coa.json");
        if (File.Exists(namesPath))
        {
            using var nd = JsonDocument.Parse(File.ReadAllText(namesPath));
            foreach (var p in nd.RootElement.EnumerateObject())
            {
                var ids = new List<int>();
                foreach (var e in p.Value.EnumerateArray()) ids.Add(e.GetInt32());
                ks.Names[p.Name] = ids;
            }
        }
        return ks;
    }

    /// <summary>按 token/中文名/序号找职业 token（与 Python find_cycle 的类匹配一致）。</summary>
    public string FindClass(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        foreach (var (token, info) in Classes)
        {
            if (string.Equals(query, token, StringComparison.OrdinalIgnoreCase)) return token;
            if (info.TryGetProperty("cn", out var cn) && cn.GetString() == query) return token;
            if (info.TryGetProperty("index", out var ix) && ix.GetInt32().ToString() == query) return token;
        }
        return null;
    }

    /// <summary>循环文件定位：优先 keyset 的 path，回退 rotations_coa/&lt;cn&gt;/&lt;file&gt;（与 Python find_cycle 一致）。</summary>
    public string FindCycleFile(string dir, CycleInfo info)
    {
        if (!string.IsNullOrEmpty(info.Path))
        {
            var p1 = Path.Combine(dir, info.Path);
            if (File.Exists(p1)) return p1;
            var p2 = Path.Combine(dir, "rotations_coa", info.Path);
            if (File.Exists(p2)) return p2;
        }
        var cn = Classes.TryGetValue(info.Class, out var ci) && ci.TryGetProperty("cn", out var cnv) ? cnv.GetString() : info.Class;
        var p3 = Path.Combine(dir, "rotations_coa", cn ?? "", info.File);
        return File.Exists(p3) ? p3 : null;
    }
}

/// <summary>By leewheel 20261229 循环 INI 描述读取（共享循环/我的循环两处共用）。</summary>
public static class CycleDesc
{
    /// <summary>只读 INI 头部前 5 行的 Desc=，读不到返回空串（缺文件不能炸列表）。</summary>
    public static string Read(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            //By leewheel 20261230 同样走 IniText：GB18030 的循环说明也要能读出来
            var lines = IniText.Read(path).Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < Math.Min(5, lines.Length); i++)
            {
                var line = lines[i];
                if (line.StartsWith("Desc=", StringComparison.OrdinalIgnoreCase))
                    return line.Substring(5).Trim();
            }
        }
        catch { /* 缺文件/编码问题不影响列表 */ }
        return "";
    }
}