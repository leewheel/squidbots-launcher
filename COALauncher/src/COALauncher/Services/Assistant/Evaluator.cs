using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace COALauncher.Services.Assistant;

/// <summary>
/// 条件求值器 + 步骤选择（与 Python Evaluator 同构）。
/// 作者：吃吃 QQ：445919061
/// </summary>
//By leewheel 20261229
public sealed class Evaluator
{
    private readonly AssistantEngine.GameParams _gp;
    private readonly Cycle _cycle;
    private readonly Dictionary<string, List<int>> _names;
    private readonly Keyset _keyset;
    private readonly HashSet<int> _disabled;
    private Dictionary<int, AssistantEngine.GameParams.SpellCell> _cells;
    private Dictionary<int, (double Left, int Stacks, bool Own)> _player, _target, _focus;
    private readonly Dictionary<string, object> _varCache = new();
    private readonly HashSet<string> _unknownFuncs = new();
    private readonly Action<string> _log;
    private bool _gcdReady = true;
    /// <summary>By leewheel 20261231 玩家实际绑定覆盖（bindings-cache.wtf），非空时 keyset 键位被其覆盖。</summary>
    private readonly BindingOverlay _overlay;

    public bool OocOnly { get; set; }
    public bool OocStart { get; set; }
    public CycleStep LastStep { get; private set; }

    /// <summary>该步骤是否「不需公共冷却时间」（与 Python is_no_gcd_step 一致）。
    ///  By leewheel 20261231 补上 * 前缀标记：此前 * 被词法器丢弃，编辑器勾选的「不需公共GCD」运行时不生效。</summary>
    public static bool IsNoGcdStep(CycleStep st) =>
        st != null && (st.NoGcd || st.Skill?.Trim() is "IDLE" or "idle" or "停止按键");

    public Evaluator(AssistantEngine.GameParams gp, Cycle cycle, Dictionary<string, List<int>> names,
        Keyset keyset, HashSet<int> disabled, bool oocOnly, bool oocStart, bool gcdReady, Action<string> log,
        BindingOverlay overlay = null)
    {
        _gp = gp; _cycle = cycle; _names = names ?? new(); _keyset = keyset;
        _disabled = disabled ?? new(); _log = log ?? (_ => { });
        OocOnly = oocOnly; OocStart = oocStart; _gcdReady = gcdReady;
        _overlay = overlay;
        Update();
    }

    public void Update()
    {
        _cells = _gp.SpellCells();
        _player = _gp.Auras(AssistantEngine.PlayerAuraStart);
        _target = _gp.Auras(AssistantEngine.DestAuraStart);
        _focus = _gp.Auras(AssistantEngine.FocusAuraStart);
        _varCache.Clear();
        ObserveHistory();
    }

    /// <summary>按 1033/1056（成功）与 933/966（施放）维护逐法术时间戳。
    ///  By leewheel 20261231 时间戳与已流逝时长都用浮点秒（此前整秒截断，短窗口条件变粗，与官方 float 秒不一致）。</summary>
    private void ObserveHistory()
    {
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        foreach (var (pid, epid, hist) in new[]
        {
            (1033, 1056, _gp.SuccessHist),
            (933, 966, _gp.CastHist),
        })
        {
            try
            {
                int sid = (int)_gp.Param(pid);
                double el = _gp.Param(epid);
                if (sid > 0 && el >= 0.0 && el < 900.0)
                {
                    double ts = now - el;
                    if (!hist.TryGetValue(sid, out var old) || ts > old + 0.02)
                        hist[sid] = ts;
                }
            }
            catch { }
        }
    }

    private double ElapsedFor(IEnumerable<int> ids, Dictionary<int, double> hist)
    {
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double? best = null;
        foreach (var sid in ids)
        {
            if (!hist.TryGetValue(sid, out var ts)) continue;
            var e = now - ts;
            if (e < 0) e = 0;
            if (best == null || e < best) best = e;
        }
        return best ?? 999.0;
    }

    // ---- 参数解析：数字 / 循环 IDMAP / spell_names ----
    private List<int> IdsOf(List<AssistantEngine.Node> args)
    {
        var ids = new List<int>();
        foreach (var a in args)
        {
            if (a.Kind == "num") ids.Add((int)a.Num);
            else if (a.Kind is "str" or "word")
            {
                var s = a.Str?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                if (s.All(char.IsDigit)) { ids.Add(int.Parse(s)); continue; }
                if (_cycle.Idmap.TryGetValue(s, out var m)) { ids.AddRange(m); continue; }
                if (_names.TryGetValue(s, out var n)) ids.AddRange(n);
            }
        }
        return ids;
    }

    private static bool Has(Dictionary<int, (double Left, int Stacks, bool Own)> tbl, IEnumerable<int> ids) =>
        ids.Any(sid => tbl.ContainsKey(sid));
    private static double Left(Dictionary<int, (double Left, int Stacks, bool Own)> tbl, IEnumerable<int> ids)
    {
        double best = 0;
        foreach (var sid in ids)
            if (tbl.TryGetValue(sid, out var a) && a.Left > best) best = a.Left;
        return best;
    }
    private static double Num(Dictionary<int, (double Left, int Stacks, bool Own)> tbl, IEnumerable<int> ids)
    {
        double best = 0;
        foreach (var sid in ids)
            if (tbl.TryGetValue(sid, out var a) && a.Stacks > best) best = a.Stacks;
        return best;
    }

    // ---- 求值 ----
    public object Eval(AssistantEngine.Node node)
    {
        switch (node.Kind)
        {
            case "num": return node.Num;
            case "str": return node.Str;
            case "var":
            {
                if (_cycle.Vars.TryGetValue(node.Str, out var v))
                {
                    if (!_varCache.TryGetValue(node.Str, out var cv)) { cv = Eval(v); _varCache[node.Str] = cv; }
                    return AssistantEngine.Truth(cv) ? 1.0 : 0.0;
                }
                return 0.0;
            }
            case "group":
            {
                if (_cycle.Groups.TryGetValue(node.Str, out var v))
                {
                    if (!_varCache.TryGetValue(node.Str, out var cv)) { cv = Eval(v); _varCache[node.Str] = cv; }
                    return AssistantEngine.Truth(cv) ? 1.0 : 0.0;
                }
                return 0.0;
            }
            case "not": return !AssistantEngine.Truth(Eval(node.L));
            case "and": return AssistantEngine.Truth(Eval(node.L)) & AssistantEngine.Truth(Eval(node.R));
            case "or": return AssistantEngine.Truth(Eval(node.L)) | AssistantEngine.Truth(Eval(node.R));
            case "cmp":
            {
                var a = Eval(node.L);
                var rhs = node.R;
                if (rhs.Kind == "list")
                {
                    double lhsNum = a is string as_ ? AssistantEngine.StringCode(as_)
                        : a is bool ab ? (ab ? 1.0 : 0.0) : Convert.ToDouble(a);
                    var vals = new List<double>();
                    foreach (var it in rhs.Items)
                        vals.Add(it.Kind == "num" ? it.Num : AssistantEngine.StringCode(it.Str ?? ""));
                    bool hit = vals.Any(v => Math.Abs(lhsNum - v) < 1e-9);
                    return node.Str == "=" ? hit : node.Str == "!=" ? !hit : false;
                }
                var b = Eval(rhs);
                return AssistantEngine.Compare(node.Str, a, b);
            }
            case "list": return 0.0;
            case "add":
            {
                double a = Eval(node.L) is double ad ? ad : 0.0;
                double b = Eval(node.R) is double bd ? bd : 0.0;
                return a + b;
            }
            case "call": return Call(node.CallName, node.Args);
        }
        throw new FormatException("bad node " + node.Kind);
    }

    private double Usable(IEnumerable<int> ids, bool focus = false)
    {
        foreach (var sid in ids)
            if (_cells.TryGetValue(sid, out var c) && (focus ? c.Focus : c.Usable) != 0) return 1.0;
        return 0.0;
    }

    private double Call(string name, List<AssistantEngine.Node> args)
    {
        var n = name.Trim().ToLowerInvariant();
        if (n == "param")
        {
            if (args.Count == 0) return 0.0;
            var a0 = args[0];
            int p = a0.Kind == "num" ? (int)a0.Num : (int)Math.Floor(double.Parse(a0.Str ?? "0", CultureInfo.InvariantCulture));
            return _gp.Param(p);
        }
        var ids = IdsOf(args);
        switch (n)
        {
            case "spellusable": return Usable(ids);
            case "spellnotusable": return Usable(ids) == 0 ? 1.0 : 0.0;
            case "spellcd":
            {
                var cds = new List<double>();
                foreach (var s in ids)
                {
                    if (!_cells.TryGetValue(s, out var c)) continue;
                    if (c.Cd > 0) cds.Add(c.Cd);
                    else if (c.Usable != 0) cds.Add(0.0);
                }
                return cds.Count > 0 ? cds.Min() : 0.0;
            }
            case "spellpast": return ElapsedFor(ids, _gp.SuccessHist);
            case "havebuff": return Has(_player, ids) ? 1.0 : 0.0;
            case "havenobuff": return Has(_player, ids) ? 0.0 : 1.0;
            case "buffleft": return Left(_player, ids);
            case "buffnum": return Num(_player, ids);
            case "hasdebuff":
            case "hasdebuffa": return Has(_target, ids) ? 1.0 : 0.0;
            case "hasnodebuff":
            case "hasnodebuffa": return Has(_target, ids) ? 0.0 : 1.0;
            case "debuffleft":
            case "debufflefta": return Left(_target, ids);
            case "debuffnum":
            case "debuffnuma": return Num(_target, ids);
            case "focusspellusable":
            case "focusspellususable": return Usable(ids, true);
            case "focushasdebuff":
            case "focushasdebuffa": return Has(_focus, ids) ? 1.0 : 0.0;
            case "focushasnodebuff":
            case "focushasnodebuffa": return Has(_focus, ids) ? 0.0 : 1.0;
            case "focusdebuffleft":
            case "focusdebufflefta": return Left(_focus, ids);
            case "focusdebuffnum":
            case "focusdebuffnuma": return Num(_focus, ids);
            case "itemusable": return Usable(ids);
            case "itemcd":
            {
                var cds = ids.Where(s => _cells.ContainsKey(s)).Select(s => _cells[s].Cd).ToList();
                return cds.Count > 0 ? cds.Min() : 0.0;
            }
            case "castpast": return ElapsedFor(ids, _gp.CastHist);
            case "castingtime":
            {
                double best = 0;
                foreach (var sid in ids)
                    if (_cells.TryGetValue(sid, out var c) && c.CastTime != 0) best = Math.Max(best, c.CastTime / 10.0);
                return best;
            }
            case "spellcount":
            {
                int best = 0;
                foreach (var sid in ids)
                    if (_cells.TryGetValue(sid, out var c)) best = Math.Max(best, c.Count);
                return best;
            }
            case "chargenum": return 0.0;
            case "chargetime": return 999.0;
        }
        if (_unknownFuncs.Add(n)) _log("WARN unknown condition function: " + name);
        return 0.0;
    }

    /// <summary>选步：返回 (skill, key, kind)；null = 无动作/停止。与 Python choose 同规则。</summary>
    public (string Skill, string Key, string Kind)? Choose(string classToken, bool? gcdReady = null)
    {
        if (gcdReady.HasValue) _gcdReady = gcdReady.Value;
        LastStep = null;
        Dictionary<string, JsonStepInfo> stepsMap = new();
        if (!string.IsNullOrEmpty(classToken) && _keyset?.Classes.TryGetValue(classToken, out var cinfo) == true)
            stepsMap = StepInfoMap.FromJson(cinfo);
        foreach (var st in _cycle.Steps)
        {
            if (_disabled.Contains(st.Num)) continue;
            if (OocOnly && Param621Req(st.Ast) != "ooc") continue;
            if (OocStart && Param621Req(st.Ast) is not ("none" or "ooc")) continue;
            if (!_gcdReady && !IsNoGcdStep(st)) continue;
            bool ok;
            try { ok = AssistantEngine.Truth(Eval(st.Ast)); }
            catch { continue; }
            if (!ok) continue;
            var skill = st.Skill;
            if (skill is "IDLE" or "idle" or "停止按键") return null;
            if (!stepsMap.TryGetValue(skill, out var info)) continue;
            info = StepResolver.Resolve(_cycle, info, skill);
            //By leewheel 20261231 玩家实际绑定优先（对齐原版 apply_bind_overlay）：
            //  bindings-cache.wtf 里该技能/宏有真实绑定且非移动键时，用它覆盖 keyset 静态键位，
            //  玩家在游戏里改键 /reload 后助手立刻跟着新键走。
            if (_overlay != null && _overlay.TryGetKey(info.Kind, skill, info.MacroName, out var realKey))
                info.Key = realKey;
            if (string.IsNullOrEmpty(info.Key) || info.Kind == "none") continue;
            LastStep = st;
            return (skill, info.Key, info.Kind ?? "");
        }
        return null;
    }

    // ---- Param[621] 战斗要求分析（与 Python _param621_req 同构）----
    public static string Param621Req(AssistantEngine.Node node)
    {
        if (node == null) return "none";
        if (IsParam621(node)) return "combat";
        switch (node.Kind)
        {
            case "not":
            {
                var r = Param621Req(node.L);
                return r switch { "ooc" => "combat", "combat" => "ooc", _ => r };
            }
            case "and":
            {
                var a = Param621Req(node.L); var b = Param621Req(node.R);
                if (a == "impossible" || b == "impossible") return "impossible";
                if (a == "ooc") return b == "combat" ? "impossible" : "ooc";
                if (b == "ooc") return a == "combat" ? "impossible" : "ooc";
                if (a == "combat" || b == "combat") return "combat";
                return "none";
            }
            case "or":
            {
                var a = Param621Req(node.L); var b = Param621Req(node.R);
                if (a == "impossible") return b;
                if (b == "impossible") return a;
                return a == b ? a : "none";
            }
            case "cmp":
            {
                var op = node.Str;
                bool paramLeft = IsParam621(node.L);
                AssistantEngine.Node other = paramLeft ? node.R : IsParam621(node.R) ? node.L : null;
                if (other == null || other.Kind != "num") return "none";
                double ov = other.Num;
                bool T0 = AssistantEngine.Truth(AssistantEngine.Compare(op, paramLeft ? 0.0 : ov, paramLeft ? ov : 0.0));
                bool T1 = AssistantEngine.Truth(AssistantEngine.Compare(op, paramLeft ? 1.0 : ov, paramLeft ? ov : 1.0));
                if (T0 && !T1) return "ooc";
                if (T1 && !T0) return "combat";
                if (T0 && T1) return "none";
                return "impossible";
            }
        }
        return "none";
    }

    private static bool IsParam621(AssistantEngine.Node node)
    {
        if (node?.Kind != "call") return false;
        if (node.CallName?.Trim().ToLowerInvariant() != "param") return false;
        var args = node.Args;
        if (args == null || args.Count == 0 || args[0].Kind != "num") return false;
        try { return (int)args[0].Num == 621; } catch { return false; }
    }
}