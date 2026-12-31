using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace COALauncher.Services.Assistant;

//By leewheel 20261230 循环 INI 文档模型（循环编辑器专用）。
// 与原版 COA小助手_v1.0.0 gui/coa_qt.py 的 parse_cycle_doc / render_cycle_doc 对齐：
//   - 主段 = 第一个不是 [MACROS] / [IDMAP*] 的段
//   - 步骤 = 主段里的 ConditionN=技能:表达式（表达式开头的 '*' 表示「不需公共 GCD」）
//   - 其余 ConditionN 行（{分组} / $变量 定义）原样放进 Extras，保存时排在步骤之后重新编号
//   - Desc= 行单独维护；其它行（TalentLink= 等）原样保留
public sealed class CycleStepDoc
{
    public string Skill { get; set; } = "";
    public string Expr { get; set; } = "";
    public bool NoGcd { get; set; }

    public CycleStepDoc Clone() => new() { Skill = Skill, Expr = Expr, NoGcd = NoGcd };

    /// <summary>完整原始表达式（含 no_gcd 的 '*' 前缀）。</summary>
    public string FullExpr
    {
        get
        {
            var e = (Expr ?? "").Trim();
            if (NoGcd && e.Length > 0) return "*" + e;
            return e;
        }
    }
}

public sealed class CycleDoc
{
    public List<(string Header, List<string> Lines)> Blocks { get; private set; } = new();
    public int MainIdx { get; private set; } = -1;
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public List<string> MetaLines { get; private set; } = new();
    public List<CycleStepDoc> Steps { get; private set; } = new();
    public List<string> Extras { get; private set; } = new();
    public string NewLine { get; private set; } = "\n";
    public bool Trailing { get; private set; } = true;

    private static readonly HashSet<string> SpecialSections = new(StringComparer.OrdinalIgnoreCase)
        { "MACROS", "IDMAP-USER", "IDMAP", "IDMAP2", "IDMAP-USER2" };

    private static readonly Regex CondRe = new(@"^Condition(\d+)\s*=\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // -------------------- 解析 --------------------
    public static CycleDoc Parse(string text)
    {
        text ??= "";
        var doc = new CycleDoc
        {
            NewLine = text.Contains("\r\n") ? "\r\n" : "\n",
            Trailing = text.EndsWith("\n") || text.EndsWith("\r"),
        };

        // 拆块（保留原始行）
        string curHeader = null;
        var curLines = new List<string>();
        foreach (var ln in SplitLines(text))
        {
            var s = ln.Trim();
            if (s.StartsWith("[") && s.EndsWith("]") && s.Length > 2)
            {
                doc.Blocks.Add((curHeader, curLines));
                curHeader = s.Substring(1, s.Length - 2).Trim();
                curLines = new List<string>();
            }
            else curLines.Add(ln);
        }
        doc.Blocks.Add((curHeader, curLines));

        // 主段 = 第一个非特殊段
        for (int i = 0; i < doc.Blocks.Count; i++)
        {
            var h = doc.Blocks[i].Header;
            if (h != null && !SpecialSections.Contains(h)) { doc.MainIdx = i; break; }
        }
        if (doc.MainIdx < 0) return doc;

        doc.Name = doc.Blocks[doc.MainIdx].Header ?? "";
        foreach (var ln in doc.Blocks[doc.MainIdx].Lines)
        {
            var s = ln.Trim();
            var m = CondRe.Match(ln);
            if (m.Success)
            {
                var body = m.Groups[2].Value.Trim();
                var colon = body.IndexOf(':');
                if (colon < 0) { doc.Extras.Add(body); continue; }
                var skill = body.Substring(0, colon).Trim();
                var expr = body.Substring(colon + 1).Trim();
                if (skill.Length == 0 || skill.StartsWith("{") || skill.StartsWith("$")) { doc.Extras.Add(body); continue; }
                bool noGcd = false;
                while (expr.StartsWith("*")) { noGcd = true; expr = expr.Substring(1).Trim(); }
                doc.Steps.Add(new CycleStepDoc { Skill = skill, Expr = expr, NoGcd = noGcd });
                continue;
            }
            if (s.Length == 0) continue;
            if (s.StartsWith("Desc=", StringComparison.OrdinalIgnoreCase))
                doc.Desc = s.Substring(5).Trim();
            doc.MetaLines.Add(ln);
        }
        return doc;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        // 保留空行，与 Python splitlines 近似（不含末尾哨兵行）
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int n = lines.Length;
        if (n > 0 && lines[n - 1].Length == 0) n--;   // 末尾换行产生的空串不当成一行
        for (int i = 0; i < n; i++) yield return lines[i];
    }

    // -------------------- 渲染 --------------------
    /// <summary>拼回循环 INI 文本（对齐 render_cycle_doc）。</summary>
    public string Render(string name = null, string desc = null)
    {
        name ??= string.IsNullOrEmpty(Name) ? "新循环" : Name;
        desc ??= Desc ?? "";

        var blocks = Blocks.Select(b => (b.Header, new List<string>(b.Lines))).ToList();
        int mainIdx = MainIdx;
        if (mainIdx < 0)
        {
            blocks.Add((name, new List<string>()));
            mainIdx = blocks.Count - 1;
        }

        var meta = MetaLines.Where(l => !l.TrimStart().StartsWith("Desc=", StringComparison.OrdinalIgnoreCase)).ToList();
        var body = new List<string>();
        foreach (var st in Steps)
        {
            var ex = (st.Expr ?? "").Trim();
            if (st.NoGcd && ex.Length > 0) ex = "*" + ex;
            body.Add($"{st.Skill}:{ex}");
        }
        foreach (var ex in Extras) body.Add(ex);

        var outLines = new List<string> { "Desc=" + desc };
        outLines.AddRange(meta);
        for (int i = 0; i < body.Count; i++) outLines.Add($"Condition{i + 1}={body[i]}");

        blocks[mainIdx] = (name, outLines);

        var parts = new List<string>();
        foreach (var (h, lines) in blocks)
        {
            if (h != null) parts.Add($"[{h}]");
            parts.AddRange(lines);
            if (h != null && lines.Count > 0 && lines[lines.Count - 1].Trim().Length != 0) parts.Add("");
        }
        var text = string.Join(NewLine, parts).TrimEnd();
        text += NewLine;
        if (!Trailing) text = text.TrimEnd('\r', '\n');
        return text;
    }

    /// <summary>
    /// 读 [IDMAP-USER] 段（名 → 技能 ID 列表），给中文说明把 ID 翻译成技能名用。
    /// </summary>
    public Dictionary<string, List<int>> IdMapUser()
    {
        var map = new Dictionary<string, List<int>>();
        foreach (var (h, lines) in Blocks)
        {
            if (!string.Equals(h, "IDMAP-USER", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var ln in lines)
            {
                var eq = ln.IndexOf('=');
                if (eq <= 0) continue;
                var key = ln.Substring(0, eq).Trim();
                var val = ln.Substring(eq + 1);
                var head = val.Split(':', 2)[0];
                var ids = new List<int>();
                foreach (var x in head.Split(','))
                {
                    if (int.TryParse(x.Trim(), out var id)) ids.Add(id);
                }
                if (ids.Count > 0 && !map.ContainsKey(key)) map[key] = ids;
            }
        }
        return map;
    }
}

/// <summary>
/// 条件表达式文本工具：子句拆分/合并（对齐原版 split_condition_clauses / compose_condition / make_atom_dsl），
/// 以及中文条件说明（对齐原版 describe_expr / _render_node / _operand_text / _fmt_args）。
/// </summary>
public static class ConditionText
{
    // ==================== 括号 / 顶层拆分 ====================
    public static string StripOuterParens(string s)
    {
        s = (s ?? "").Trim();
        while (s.Length >= 2 && s[0] == '(' && s[^1] == ')')
        {
            int depth = 0; bool ok = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '(') depth++;
                else if (s[i] == ')')
                {
                    depth--;
                    if (depth == 0 && i != s.Length - 1) { ok = false; break; }
                }
            }
            if (!ok || depth != 0) break;
            s = s.Substring(1, s.Length - 2).Trim();
        }
        return s;
    }

    /// <summary>按顶层 & | 拆分（忽略括号/引号内），返回 [(前导运算符, 片段)]，首项运算符为空串。</summary>
    public static List<(string Op, string Part)> SplitTopLogic(string s)
    {
        s ??= "";
        var parts = new List<(string, string)>();
        int depth = 0, start = 0, i = 0, n = s.Length;
        bool inq = false;
        string lastOp = "";
        while (i < n)
        {
            char c = s[i];
            if (c == '"') { inq = !inq; i++; continue; }
            if (inq) { i++; continue; }
            if (c == '(' || c == '[' || c == '{') { depth++; i++; continue; }
            if (c == ')' || c == ']' || c == '}') { depth = Math.Max(0, depth - 1); i++; continue; }
            if (depth == 0 && (c == '&' || c == '|'))
            {
                if (i + 1 < n && s[i + 1] == c) i++;
                parts.Add((lastOp, s.Substring(start, i - start).Trim()));
                lastOp = c.ToString();
                i++;
                start = i;
                continue;
            }
            i++;
        }
        parts.Add((lastOp, s.Substring(start).Trim()));
        return parts;
    }

    public static bool HasTopLevelLogic(string s) => SplitTopLogic(s).Any(p => p.Op.Length > 0);

    /// <summary>把整条条件拆成 (noGcd, [(连接词, 子表达式)])。</summary>
    public static (bool NoGcd, List<(string Join, string Raw)> Clauses) SplitClauses(string expr)
    {
        var e = (expr ?? "").Trim();
        bool noGcd = false;
        while (e.StartsWith("*")) { noGcd = true; e = e.Substring(1).Trim(); }
        while (e.Length > 0 && "&|,".IndexOf(e[0]) >= 0) e = e.Substring(1).Trim();
        while (e.Length > 0 && "&|,".IndexOf(e[^1]) >= 0) e = e.Substring(0, e.Length - 1).Trim();
        var list = new List<(string, string)>();
        if (e.Length == 0) return (noGcd, list);
        var inner = StripOuterParens(e);
        var parts = SplitTopLogic(inner);
        var ops = parts.Where(p => p.Op.Length > 0).Select(p => p.Op).Distinct().ToList();
        if (parts.Count > 1 && ops.Count == 1 && parts.All(p => p.Part.Length > 0))
        {
            var word = ops[0] == "|" ? "或" : "且";
            for (int i = 0; i < parts.Count; i++)
                list.Add((i == 0 ? "" : word, parts[i].Part.Trim()));
            return (noGcd, list);
        }
        list.Add(("", e));
        return (noGcd, list);
    }

    /// <summary>合并子句为表达式文本（noGcd 时加 '*' 前缀）。</summary>
    public static string ComposeClauses(bool noGcd, IEnumerable<(string Join, string Raw)> clauses)
    {
        var list = (clauses ?? Enumerable.Empty<(string, string)>()).ToList();
        var segs = new StringBuilder();
        int used = 0;
        foreach (var (join, raw0) in list)
        {
            var raw = (raw0 ?? "").Trim();
            if (raw.Length == 0) continue;
            if (segs.Length > 0)
            {
                var op = (join ?? "").Trim();
                var isOr = op == "或" || op == "|" || op.Equals("OR", StringComparison.OrdinalIgnoreCase);
                if (HasTopLevelLogic(raw)) raw = "(" + raw + ")";
                segs.Append(isOr ? "|" : "&").Append(raw);
            }
            else
            {
                if (HasTopLevelLogic(raw) && list.Count > 1) raw = "(" + raw + ")";
                segs.Append(raw);
            }
            used++;
        }
        var body = segs.ToString();
        if (body.Length > 0 && noGcd) body = "*" + body;
        return body;
    }

    /// <summary>拼一个原子表达式（对齐原版 make_atom_dsl）。</summary>
    public static string MakeAtomDsl(string func, string param = null, string args = null,
        string op = "", string value = "", bool negate = false)
    {
        string b;
        if (string.Equals(func, "Param", StringComparison.OrdinalIgnoreCase))
            b = $"Param[{(param ?? "").Trim()}]";
        else
            b = $"{func}[{(args ?? "").Trim()}]";
        if (negate) b = "!" + b;
        if (op is "=" or "!=" or ">" or ">=" or "<" or "<=")
        {
            var v = (value ?? "").Trim();
            if (v.Length > 0) b += op + v;
        }
        return b;
    }

    // ==================== 中文说明 ====================
    /// <summary>
    /// 把条件表达式渲染成中文说明。
    /// idmap：循环 [IDMAP-USER]（名 → ID 列表）；names：spell_names（名 → ID 列表）。
    /// 解析失败返回「表达式有误：原式」。
    /// </summary>
    public static string Describe(string expr, Dictionary<string, List<int>> idmap = null,
        Dictionary<string, List<int>> names = null)
    {
        var raw = (expr ?? "").Trim();
        var e = raw;
        while (e.StartsWith("*")) e = e.Substring(1).Trim();
        if (e.Length == 0) return "总是成立";
        AssistantEngine.Node ast;
        try { ast = AssistantEngine.Parser.Parse(e); }
        catch { return "表达式有误：" + raw; }
        try { return RenderNode(ast, 0, idmap, names); }
        catch { return raw.Length > 0 ? raw : expr; }
    }

    /// <summary>表达式是否能被解析（编辑器校验用）。返回 null 表示通过，否则为错误信息。</summary>
    public static string Validate(string expr)
    {
        var raw = (expr ?? "").Trim();
        var e = raw;
        while (e.StartsWith("*")) e = e.Substring(1).Trim();
        if (e.Length == 0) return null;
        //By leewheel 20261231 Parser 对悬空运算符宽容，但编辑器里这些就是输入残缺，要当场报错
        if (Regex.IsMatch(e, @"(&|\|)\s*$")) return "表达式以运算符结尾（缺右操作数）";
        if (Regex.IsMatch(e, @"^\s*(&|\|)")) return "表达式以运算符开头（缺左操作数）";
        if (Regex.IsMatch(e, @"\(\s*\)")) return "存在空括号 ()";
        if (Regex.IsMatch(e, @"\[\s*\]")) return "存在空方括号 []";
        try { AssistantEngine.Parser.Parse(e); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    private static string FmtNum(double v)
    {
        if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e15) return ((long)Math.Round(v)).ToString();
        return v.ToString("G6");
    }

    private static string NumText(AssistantEngine.Node n)
        => n.Kind switch
        {
            "num" => FmtNum(n.Num),
            "str" => n.Str ?? "",
            "word" => n.Str ?? "",
            _ => "",
        };

    private static Dictionary<int, string> ReverseNames(Dictionary<string, List<int>> names)
    {
        var rev = new Dictionary<int, string>();
        if (names == null) return rev;
        foreach (var kv in names)
            foreach (var id in kv.Value)
                if (!rev.ContainsKey(id)) rev[id] = kv.Key;
        return rev;
    }

    private static string FmtArgs(List<AssistantEngine.Node> args, Dictionary<string, List<int>> idmap,
        Dictionary<string, List<int>> names)
    {
        var rev = ReverseNames(names);
        // idmap：id → 候选名列表
        var idNames = new Dictionary<int, List<string>>();
        if (idmap != null)
        {
            foreach (var kv in idmap)
                foreach (var id in kv.Value)
                {
                    if (!idNames.TryGetValue(id, out var l)) idNames[id] = l = new List<string>();
                    l.Add(kv.Key);
                }
        }
        var parts = new List<string>();
        foreach (var a in args ?? new List<AssistantEngine.Node>())
        {
            var s = NumText(a).Trim();
            bool numeric = a.Kind == "num" || (s.Length > 0 && s.All(char.IsDigit));
            if (numeric)
            {
                int iv = 0;
                try { iv = (int)Math.Floor(a.Kind == "num" ? a.Num : double.Parse(s)); } catch { }
                string nm = null;
                if (idNames.TryGetValue(iv, out var cands) && cands.Count > 0)
                {
                    // 选覆盖参数里最多 ID 的名字（等级组都是同一技能名）
                    string best = null; int bestN = 0;
                    foreach (var c in cands)
                    {
                        var set = new HashSet<int>(idmap != null && idmap.TryGetValue(c, out var ids) ? ids : new List<int>());
                        int n = 0;
                        foreach (var a2 in args ?? new List<AssistantEngine.Node>())
                        {
                            var s2 = NumText(a2).Trim();
                            if (a2.Kind == "num" || (s2.Length > 0 && s2.All(char.IsDigit)))
                            {
                                try { if (set.Contains((int)Math.Floor(a2.Kind == "num" ? a2.Num : double.Parse(s2)))) n++; } catch { }
                            }
                        }
                        if (n > bestN) { best = c; bestN = n; }
                    }
                    nm = best;
                }
                if (nm == null && rev.TryGetValue(iv, out var rn)) nm = rn;
                parts.Add(nm ?? iv.ToString());
            }
            else parts.Add(s);
        }
        if (parts.Count == 0) return "?";
        var uniq = new List<string>();
        foreach (var p in parts) if (!uniq.Contains(p)) uniq.Add(p);
        if (uniq.Count == 1) return uniq[0];
        return string.Join("、", uniq.Take(4)) + (uniq.Count > 4 ? "等" : "");
    }

    private static string OperandText(AssistantEngine.Node node, Dictionary<string, List<int>> idmap,
        Dictionary<string, List<int>> names)
    {
        switch (node.Kind)
        {
            case "call":
            {
                var fn = (node.CallName ?? "").Trim().ToLowerInvariant();
                if (fn == "param")
                {
                    var args = node.Args ?? new List<AssistantEngine.Node>();
                    var pid = args.Count > 0 && args[0].Kind == "num"
                        ? ((int)Math.Floor(args[0].Num)).ToString()
                        : "";
                    var key = pid.PadLeft(4, '0');
                    return pid.Length > 0 && ExprCatalog.ParamNames.TryGetValue(key, out var pn)
                        ? pn
                        : $"参数[{pid}]";
                }
                string argtxt;
                if (fn == "itemusable" || fn == "itemcd")
                {
                    var vals = new List<string>();
                    foreach (var a in node.Args ?? new List<AssistantEngine.Node>())
                    {
                        var sv = NumText(a).Trim();
                        if (a.Kind == "num" || (sv.Length > 0 && sv.All(char.IsDigit)))
                        {
                            try { sv = ((int)Math.Floor(double.Parse(sv))).ToString(); } catch { }
                        }
                        vals.Add(ExprCatalog.ItemSlotNames.TryGetValue(sv, out var sn) ? sn : sv);
                    }
                    argtxt = vals.Count > 0 ? string.Join("、", vals) : "?";
                }
                else argtxt = FmtArgs(node.Args, idmap, names);
                if (ExprCatalog.FuncDesc.TryGetValue(fn, out var tpl))
                {
                    try { return string.Format(tpl, argtxt); } catch { return tpl; }
                }
                return $"{node.CallName}[{argtxt}]";
            }
            case "str": return node.Str ?? "";
            case "num": return FmtNum(node.Num);
            case "var": return $"变量[{node.Str}]";
            case "group": return $"分组[{node.Str}]";
            default: return "?";
        }
    }

    private static string RenderNode(AssistantEngine.Node node, int parentPrec,
        Dictionary<string, List<int>> idmap, Dictionary<string, List<int>> names)
    {
        switch (node.Kind)
        {
            case "or":
            case "and":
            {
                int prec = node.Kind == "or" ? 1 : 2;
                var a = RenderNode(node.L, prec, idmap, names);
                var b = RenderNode(node.R, prec, idmap, names);
                if (node.Kind == "or")
                {
                    if (node.L.Kind == "and") a = "（" + a + "）";
                    if (node.R.Kind == "and") b = "（" + b + "）";
                }
                var joiner = node.Kind == "or" ? " 或 " : " 且 ";
                var txt = a + joiner + b;
                return prec < parentPrec ? "（" + txt + "）" : txt;
            }
            case "not":
            {
                var inner = RenderNode(node.L, 0, idmap, names);
                if (node.L.Kind == "or" || node.L.Kind == "and") inner = "（" + inner + "）";
                return $"非（{inner}）";
            }
            case "cmp":
            {
                var op = node.Str ?? "=";
                var lhs = node.L;
                var rhs = node.R;
                // Param[0621]=1 这类布尔参数直接翻成中文
                if (lhs.Kind == "call" && (lhs.CallName ?? "").Trim().ToLowerInvariant() == "param"
                    && lhs.Args != null && lhs.Args.Count > 0 && lhs.Args[0].Kind == "num"
                    && rhs.Kind != "list" && (op == "=" || op == "!="))
                {
                    var pid = ((int)Math.Floor(lhs.Args[0].Num)).ToString().PadLeft(4, '0');
                    double? rv = null;
                    if (rhs.Kind == "num") rv = rhs.Num;
                    else if (double.TryParse(NumText(rhs), System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out var pv)) rv = pv;
                    if (ExprCatalog.ParamBoolText.TryGetValue(pid, out var yes)
                        && ExprCatalog.ParamBoolNoText.TryGetValue(pid, out var no)
                        && rv is double r && (Math.Abs(r) < 1e-9 || Math.Abs(r - 1.0) < 1e-9))
                    {
                        bool wantYes = op == "=" ? Math.Abs(r - 1.0) < 1e-9 : Math.Abs(r) < 1e-9;
                        return wantYes ? yes : no;
                    }
                }
                var ltxt = OperandText(lhs, idmap, names);
                var sym = ExprCatalog.CmpSymbols.TryGetValue(op, out var sy) ? sy : op;
                if (rhs.Kind == "list")
                {
                    var vals = new List<string>();
                    var rev = ReverseNames(names);
                    var idmapNames = new Dictionary<int, string>();
                    if (idmap != null)
                        foreach (var kv in idmap)
                            foreach (var id in kv.Value)
                                if (!idmapNames.ContainsKey(id)) idmapNames[id] = kv.Key;
                    foreach (var it in rhs.Items ?? new List<AssistantEngine.Node>())
                    {
                        var s = NumText(it).Trim();
                        if (it.Kind == "num" || (s.Length > 0 && s.All(char.IsDigit)))
                        {
                            int iv = 0;
                            try { iv = (int)Math.Floor(it.Kind == "num" ? it.Num : double.Parse(s)); } catch { }
                            vals.Add(idmapNames.TryGetValue(iv, out var mn) ? mn : (rev.TryGetValue(iv, out var rn) ? rn : iv.ToString()));
                        }
                        else vals.Add(s);
                    }
                    var uniq = new List<string>();
                    foreach (var v in vals) if (!uniq.Contains(v)) uniq.Add(v);
                    var vs = string.Join("、", uniq.Take(4)) + (uniq.Count > 4 ? "等" : "");
                    if (op == "=") return $"{ltxt} 属于 [{vs}]";
                    if (op == "!=") return $"{ltxt} 不属于 [{vs}]";
                    return $"{ltxt} {sym} [{vs}]";
                }
                var rtxt = OperandText(rhs, idmap, names);
                return $"{ltxt} {sym} {rtxt}";
            }
            case "add":
                return $"{RenderNode(node.L, 4, idmap, names)} + {RenderNode(node.R, 4, idmap, names)}";
            case "call":
            {
                var fn = (node.CallName ?? "").Trim().ToLowerInvariant();
                if (fn == "param")
                {
                    var args = node.Args ?? new List<AssistantEngine.Node>();
                    var pid = args.Count > 0 && args[0].Kind == "num"
                        ? ((int)Math.Floor(args[0].Num)).ToString().PadLeft(4, '0')
                        : "";
                    if (ExprCatalog.ParamBoolText.TryGetValue(pid, out var yes)) return yes;
                    return ExprCatalog.ParamNames.TryGetValue(pid, out var pn) ? pn : $"参数[{pid}]";
                }
                return OperandText(node, idmap, names);
            }
            case "str": return node.Str ?? "";
            case "num": return node.Num != 0 ? "真" : "假";
            case "var": return $"变量[{node.Str}]";
            case "group": return $"分组[{node.Str}]";
            default: return node.Kind;
        }
    }
}
