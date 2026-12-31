using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using COALauncher.Services.Assistant;

namespace COALauncher.Views;

//By leewheel 20261230 表达式选择器（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py ExprPickerDialog）：
//  常用条件预设 + 27 种表达式类型 + 155 项参数目录搜索 + 判断符/数值 + 实时中文说明。
//  确定后把生成的 DSL 原子表达式交给调用方（步骤编辑窗口）。
public partial class ExprPickerWindow : Window
{
    private static readonly string[] BoolOps = { "成立", "不成立" };
    private static readonly string[] ValueOps = { "等于 (=)", "不等于 (≠)", "大于 (>)", "大于等于 (≥)", "小于 (<)", "小于等于 (≤)" };
    private static readonly string[] ParamOps = { "成立", "不成立", "等于 (=)", "不等于 (≠)", "大于 (>)", "大于等于 (≥)", "小于 (<)", "小于等于 (≤)" };

    private static readonly Dictionary<string, string> OpSymbol = new()
    {
        ["成立"] = "", ["不成立"] = "",
        ["等于 (=)"] = "=", ["不等于 (≠)"] = "!=", ["大于 (>)"] = ">",
        ["大于等于 (≥)"] = ">=", ["小于 (<)"] = "<", ["小于等于 (≤)"] = "<=",
    };

    private sealed class ParamItem
    {
        public string Group { get; init; } = "";
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Label => $"「{Group}」{Name}   Param[{Id}]";
        public bool IsBool => ExprCatalog.ParamBoolText.ContainsKey(Id);
    }

    private readonly List<string> _skillChoices;
    private readonly Dictionary<string, List<int>> _idmap;
    private readonly Dictionary<string, List<int>> _names;
    private bool _loading;

    /// <summary>确定后生成的原子表达式（如 Param[0326]&gt;=30、!SpellUsable[致死打击]）。</summary>
    public string ResultDsl { get; private set; } = "";

    public ExprPickerWindow(Window owner, IEnumerable<string> skillChoices,
        Dictionary<string, List<int>> idmap, Dictionary<string, List<int>> names,
        string initialDsl = null, string title = "选择表达式")
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        _skillChoices = (skillChoices ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim()).Distinct().OrderBy(s => s).ToList();
        _idmap = idmap ?? new Dictionary<string, List<int>>();
        _names = names ?? new Dictionary<string, List<int>>();
        TxtHead.Text = title;
        Title = title;

        _loading = true;
        CbQuick.Items.Add("");
        foreach (var p in ExprCatalog.Presets) CbQuick.Items.Add(p.Label);
        CbQuick.SelectedIndex = 0;
        foreach (var t in ExprCatalog.Types) CbType.Items.Add(t.Label);
        CbType.SelectedIndex = 0;
        FillParams("");
        _loading = false;

        // IsEditable 的 ComboBox 手输文字也要触发预览（RoutedEvent 冒泡）
        try
        {
            CbTarget.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((_, _) => { if (!_loading) UpdatePreview(); }));
        }
        catch { }

        RefreshTypeLayout();
        if (!string.IsNullOrWhiteSpace(initialDsl)) ApplyInitial(initialDsl.Trim());
        UpdatePreview();
    }

    private ExprCatalog.PickType CurrentType()
    {
        int i = CbType.SelectedIndex;
        if (i < 0 || i >= ExprCatalog.Types.Length) return ExprCatalog.Types[0];
        return ExprCatalog.Types[i];
    }

    // ==================== 事件 ====================
    private void OnQuickChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        int i = CbQuick.SelectedIndex;
        if (i <= 0 || i - 1 >= ExprCatalog.Presets.Length) { UpdatePreview(); return; }
        var spec = ExprCatalog.Presets[i - 1];
        var fn = string.IsNullOrEmpty(spec.Fn) ? "Param" : spec.Fn;

        _loading = true;
        int ti = Array.FindIndex(ExprCatalog.Types, t => string.Equals(t.Fn, fn, StringComparison.OrdinalIgnoreCase));
        if (ti >= 0) CbType.SelectedIndex = ti;
        RefreshTypeLayout();
        _loading = false;

        if (fn.Equals("Param", StringComparison.OrdinalIgnoreCase))
        {
            SelectParam(spec.Param);
            ApplyOpValue(fn: "Param", op: spec.Op, val: spec.Val, negate: spec.Bool == "false", forceBoolYes: spec.Bool == "true");
        }
        else
        {
            CbTarget.Text = "";
            ApplyOpValue(fn, spec.Op, spec.Val, false, false);
        }
        UpdatePreview();
    }

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        RefreshTypeLayout();
        UpdatePreview();
    }

    private void OnTargetChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading) UpdatePreview();
    }

    private void OnParamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var t = CurrentType();
        if (t.Cmp != "param") { UpdatePreview(); return; }
        // 布尔参数默认「成立」；数值参数默认「大于等于」
        _loading = true;
        var p = CbParam.SelectedItem as ParamItem;
        if (p != null && p.IsBool)
            CbOp.SelectedIndex = (p.Name.Contains("不在") || p.Name.Contains("没有")) ? 1 : 0;
        else
            CbOp.SelectedIndex = 5;
        _loading = false;
        UpdatePreview();
    }

    private void OnParamFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _loading = true;
        FillParams(EdParamFilter.Text);
        _loading = false;
        UpdatePreview();
    }

    private void OnOpChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading) UpdatePreview();
    }

    // ==================== 布局与填值 ====================
    private void RefreshTypeLayout()
    {
        var t = CurrentType();
        bool isParam = t.Kind == "param";
        var vis = isParam ? Visibility.Collapsed : Visibility.Visible;
        LbTarget.Visibility = CbTarget.Visibility = vis;
        LbParam.Visibility = CbParam.Visibility = isParam ? Visibility.Visible : Visibility.Collapsed;
        LbParamFilter.Visibility = EdParamFilter.Visibility = isParam ? Visibility.Visible : Visibility.Collapsed;

        bool old = _loading;
        _loading = true;
        var cur = CbTarget.Text ?? "";
        CbTarget.Items.Clear();
        if (t.Kind == "item")
        {
            LbTarget.Text = "物品槽（1010 手套 / 1013 饰品1 / 1014 饰品2）";
            foreach (var it in new[] { "1010", "1013", "1014" }) CbTarget.Items.Add(it);
            if (cur is "1010" or "1013" or "1014") cur = "";
        }
        else
        {
            LbTarget.Text = "技能（名称或 ID）";
            foreach (var s in _skillChoices) CbTarget.Items.Add(s);
            if (cur is "1010" or "1013" or "1014") cur = "";
        }
        CbTarget.Text = cur;

        var ops = t.Cmp == "bool" ? BoolOps : (t.Cmp == "value" ? ValueOps : ParamOps);
        CbOp.Items.Clear();
        foreach (var o in ops) CbOp.Items.Add(o);
        CbOp.SelectedIndex = t.Cmp == "bool" ? 0 : (t.Cmp == "value" ? 0 : 5);
        bool needValue = t.Cmp != "bool" && (t.Cmp != "param" || CbOp.SelectedIndex >= 2);
        LbValue.Visibility = EdValue.Visibility = needValue ? Visibility.Visible : Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(EdValue.Text)) EdValue.Text = "1";
        _loading = old;
    }

    private void FillParams(string filter)
    {
        var txt = (filter ?? "").Trim().ToLowerInvariant();
        var keep = (CbParam.SelectedItem as ParamItem)?.Id;
        CbParam.Items.Clear();
        foreach (var r in ExprCatalog.ParamCatalog)
        {
            var item = new ParamItem { Group = r.Group, Id = r.Id, Name = r.Name };
            if (txt.Length == 0 || item.Label.ToLowerInvariant().Contains(txt) || r.Id.Contains(txt))
                CbParam.Items.Add(item);
        }
        if (keep != null)
        {
            for (int i = 0; i < CbParam.Items.Count; i++)
                if (((ParamItem)CbParam.Items[i]).Id == keep) { CbParam.SelectedIndex = i; break; }
        }
        if (CbParam.SelectedIndex < 0 && CbParam.Items.Count > 0) CbParam.SelectedIndex = 0;
    }

    private void SelectParam(string pid)
    {
        pid = (pid ?? "").Trim();
        if (pid.All(char.IsDigit) && pid.Length > 0) pid = pid.PadLeft(4, '0');
        if (pid.Length == 0) return;
        bool old = _loading;
        _loading = true;
        if (CbParam.SelectedItem == null || ((ParamItem)CbParam.SelectedItem).Id != pid)
        {
            // 若被过滤器挡住了，先清过滤
            bool found = false;
            for (int i = 0; i < CbParam.Items.Count; i++)
                if (((ParamItem)CbParam.Items[i]).Id == pid) { CbParam.SelectedIndex = i; found = true; break; }
            if (!found)
            {
                EdParamFilter.Text = "";
                FillParams("");
                for (int i = 0; i < CbParam.Items.Count; i++)
                    if (((ParamItem)CbParam.Items[i]).Id == pid) { CbParam.SelectedIndex = i; break; }
            }
        }
        _loading = old;
    }

    private void ApplyOpValue(string fn, string op, string val, bool negate, bool forceBoolYes)
    {
        var t = CurrentType();
        bool old = _loading;
        _loading = true;
        if (t.Cmp == "bool")
        {
            CbOp.SelectedIndex = negate ? 1 : 0;
        }
        else if (t.Cmp == "param")
        {
            if (forceBoolYes) CbOp.SelectedIndex = 0;
            else if (negate && string.IsNullOrEmpty(op)) CbOp.SelectedIndex = 1;
            else if (string.IsNullOrEmpty(op)) CbOp.SelectedIndex = 0;
            else CbOp.SelectedIndex = IndexOfOp(op);
        }
        else
        {
            CbOp.SelectedIndex = IndexOfOp(string.IsNullOrEmpty(op) ? "=" : op);
        }
        bool needValue = t.Cmp != "bool" && !(t.Cmp == "param" && CbOp.SelectedIndex < 2);
        LbValue.Visibility = EdValue.Visibility = needValue ? Visibility.Visible : Visibility.Collapsed;
        if (needValue) EdValue.Text = string.IsNullOrEmpty(val) ? "1" : val;
        _loading = old;
    }

    private static int IndexOfOp(string op)
    {
        // 比较符顺序：= != > >= < <= 对应索引 2..7（param）或 0..5（value）
        var key = op switch
        {
            "=" => "等于 (=)", "!=" => "不等于 (≠)", ">" => "大于 (>)",
            ">=" => "大于等于 (≥)", "<" => "小于 (<)", "<=" => "小于等于 (≤)",
            _ => "",
        };
        int idx = Array.IndexOf(ValueOps, key);
        return idx < 0 ? 0 : idx;
    }

    // ==================== 初始值（把简单原子表达式还原成选择器字段） ====================
    private void ApplyInitial(string raw)
    {
        try
        {
            var node = AssistantEngine.Parser.Parse(raw.TrimStart('*'));
            bool neg = false;
            if (node.Kind == "not") { neg = true; node = node.L; }
            string op = ""; string val = "";
            if (node.Kind == "cmp")
            {
                op = node.Str ?? "";
                var rhs = node.R;
                if (rhs.Kind == "list") return;
                val = rhs.Kind == "num"
                    ? (Math.Abs(rhs.Num - Math.Round(rhs.Num)) < 1e-9 ? ((long)Math.Round(rhs.Num)).ToString() : rhs.Num.ToString("G6"))
                    : (rhs.Str ?? "");
                node = node.L;
            }
            if (node.Kind != "call") return;
            var fn = (node.CallName ?? "").Trim();
            var args = node.Args ?? new List<AssistantEngine.Node>();
            if (fn.Equals("param", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Count != 1) return;
                var pid = args[0].Kind == "num"
                    ? ((int)Math.Floor(args[0].Num)).ToString().PadLeft(4, '0')
                    : (args[0].Str ?? "").Trim();
                if (pid.Length == 0 || !pid.All(char.IsDigit)) return;
                SelectTypeByFn("Param");
                SelectParam(pid);
                ApplyOpValue("Param", op, val, neg, false);
                return;
            }
            if (!SelectTypeByFn(fn)) return;
            CbTarget.Text = string.Join(",", args.Select(ArgText));
            ApplyOpValue(fn, op, val, neg, false);
        }
        catch { /* 复杂表达式不预填，玩家可在下方原始表达式里改 */ }
    }

    private static string ArgText(AssistantEngine.Node a)
    {
        if (a.Kind == "num") return Math.Abs(a.Num - Math.Round(a.Num)) < 1e-9 ? ((long)Math.Round(a.Num)).ToString() : a.Num.ToString("G6");
        return (a.Str ?? "").Trim();
    }

    private bool SelectTypeByFn(string fn)
    {
        int idx = Array.FindIndex(ExprCatalog.Types, t => string.Equals(t.Fn, fn, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        bool old = _loading;
        _loading = true;
        CbType.SelectedIndex = idx;
        _loading = old;
        RefreshTypeLayout();
        return true;
    }

    // ==================== 生成预览 / 结果 ====================
    private string BuildDsl()
    {
        var t = CurrentType();
        bool negate = false;
        string op = "";
        string val = (EdValue.Text ?? "").Trim();
        int idx = Math.Max(0, CbOp.SelectedIndex);
        if (t.Cmp == "bool")
        {
            negate = idx == 1;
        }
        else if (t.Cmp == "param")
        {
            if (idx == 0) { negate = false; op = ""; }
            else if (idx == 1) { negate = true; op = ""; }
            else { op = OpOfIndex(idx); if (val.Length == 0) val = "1"; }
        }
        else
        {
            op = OpOfIndex(idx); if (val.Length == 0) val = "1";
        }

        if (string.Equals(t.Fn, "Param", StringComparison.OrdinalIgnoreCase))
        {
            var pid = (CbParam.SelectedItem as ParamItem)?.Id ?? "";
            if (pid.Length == 0) return "";
            return ConditionText.MakeAtomDsl("Param", param: pid, op: op, value: val, negate: negate);
        }
        var args = (CbTarget.Text ?? "").Trim();
        if (args.Length == 0) return "";
        return ConditionText.MakeAtomDsl(t.Fn, args: args, op: op, value: val, negate: negate);
    }

    private string OpOfIndex(int idx)
    {
        int baseIdx = CurrentType().Cmp == "param" ? 2 : 0;
        int k = idx - baseIdx;
        if (k < 0 || k >= ValueOps.Length) return "";
        return OpSymbol[ValueOps[k]];
    }

    private void UpdatePreview()
    {
        var dsl = BuildDsl();
        if (dsl.Length == 0)
        {
            TxtRaw.Text = "判断条件表达式：—";
            TxtDesc.Text = "表达式解释：请选择参数/填写技能";
            return;
        }
        TxtRaw.Text = "判断条件表达式：" + dsl;
        TxtDesc.Text = "表达式解释：" + ConditionText.Describe(dsl, _idmap, _names);
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var dsl = BuildDsl();
        if (dsl.Length == 0)
        {
            MessageBox.Show(this, "请先选择参数或填写技能/物品。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var err = ConditionText.Validate(dsl);
        if (err != null)
        {
            MessageBox.Show(this, "表达式有误：" + err, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ResultDsl = dsl;
        DialogSafe.Close(this, true);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogSafe.Close(this, false);
}
