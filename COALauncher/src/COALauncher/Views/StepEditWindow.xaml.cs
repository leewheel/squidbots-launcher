using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using COALauncher.Services.Assistant;

namespace COALauncher.Views;

//By leewheel 20261230 步骤编辑窗口（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py StepEditDialog）：
//  技能 + 是否占公共GCD + 条件子句表（连接/中文说明/原始表达式）+ 原始表达式直接改。
//  子句表与原始表达式互为镜像：表里改 → 同步到 EdRaw；EdRaw 改 → 重拆子句表。
public partial class StepEditWindow : Window
{
    /// <summary>子句表一行（绑定用；Join 首行为全角破折号）。</summary>
    public sealed class ClauseRow
    {
        public string Join { get; init; } = "";
        public string Desc { get; init; } = "";
        public string Raw { get; init; } = "";
    }

    private readonly List<(string Join, string Raw)> _clauses = new();
    private readonly List<string> _skillChoices;
    private readonly Dictionary<string, List<int>> _idmap;
    private readonly Dictionary<string, List<int>> _names;
    private int _curIdx = -1;
    private bool _updating;

    /// <summary>确定后输出：技能 / 表达式（不含 *）/ 是否不需公共 GCD。</summary>
    public CycleStepDoc ResultStep { get; private set; }

    public StepEditWindow(Window owner, CycleStepDoc step, string classCn,
        Dictionary<string, List<int>> idmap, Dictionary<string, List<int>> names,
        IEnumerable<string> skillChoices)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        Title = step == null ? "新增步骤" : "编辑步骤";
        if (!string.IsNullOrWhiteSpace(classCn)) Title += " · " + classCn;

        _idmap = idmap ?? new Dictionary<string, List<int>>();
        _names = names ?? new Dictionary<string, List<int>>();
        _skillChoices = (skillChoices ?? Enumerable.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
            .Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();

        _updating = true;
        foreach (var s in _skillChoices) CbSkill.Items.Add(s);
        if (step != null)
        {
            CbSkill.Text = step.Skill ?? "";
            var (noGcd, cl) = ConditionText.SplitClauses(step.FullExpr);
            _clauses.AddRange(cl);
            CbGcd.IsChecked = !step.NoGcd;
        }
        else
        {
            CbGcd.IsChecked = true;
        }
        _updating = false;

        CbGcd.Checked += (_, _) => UpdatePreview();
        CbGcd.Unchecked += (_, _) => UpdatePreview();
        _curIdx = _clauses.Count > 0 ? 0 : -1;
        RefreshTable();
    }

    // ==================== 子句与表达式互转 ====================
    private string Body() => ConditionText.ComposeClauses(false, _clauses);

    private string FullRaw()
    {
        var body = Body();
        return CbGcd.IsChecked != true && body.Length > 0 ? "*" + body : body;
    }

    private void RefreshTable(bool keepRaw = false)
    {
        _updating = true;
        var rows = new List<ClauseRow>();
        for (int i = 0; i < _clauses.Count; i++)
        {
            var (join, raw) = _clauses[i];
            rows.Add(new ClauseRow
            {
                Join = i == 0 ? "—" : (string.IsNullOrEmpty(join) ? "且" : join),
                Desc = ConditionText.Describe(raw, _idmap, _names),
                Raw = raw,
            });
        }
        GridClauses.ItemsSource = rows;
        if (_curIdx >= 0 && _curIdx < rows.Count) GridClauses.SelectedIndex = _curIdx;
        _updating = false;
        if (!keepRaw) UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_updating) return;
        var body = Body();
        var full = FullRaw();
        _updating = true;
        if (!Eq(EdRaw.Text, full)) EdRaw.Text = full;
        _updating = false;

        if (body.Length == 0)
        {
            TxtDesc.Text = "表达式解释：未设置条件（总是成立；建议至少添加一条条件）";
            TxtStatus.Text = "";
            return;
        }
        var err = ConditionText.Validate(body);
        if (err != null)
        {
            TxtDesc.Text = "表达式有误：" + err;
            TxtStatus.Text = "表达式有误：" + err;
            return;
        }
        TxtDesc.Text = "表达式解释：" + ConditionText.Describe(full, _idmap, _names);
        TxtStatus.Text = "";
    }

    private static bool Eq(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.Ordinal);

    // ==================== 选中 ====================
    private int SelectedIdx()
    {
        int i = GridClauses.SelectedIndex;
        if (i >= 0 && i < _clauses.Count) return i;
        return -1;
    }

    // ==================== 事件 ====================
    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e) => EditSelected();

    private void OnAddClause(object sender, RoutedEventArgs e)
    {
        var dlg = new ExprPickerWindow(this, _skillChoices, _idmap, _names, null, "添加表达式");
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultDsl))
        {
            _clauses.Add((_clauses.Count > 0 ? "且" : "", dlg.ResultDsl.Trim()));
            _curIdx = _clauses.Count - 1;
            RefreshTable();
        }
    }

    private void OnEditClause(object sender, RoutedEventArgs e) => EditSelected();

    private void EditSelected()
    {
        int idx = SelectedIdx();
        if (idx < 0)
        {
            MessageBox.Show(this, "请先选中一条表达式", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var raw = _clauses[idx].Raw;
        if (IsAtom(raw))
        {
            var dlg = new ExprPickerWindow(this, _skillChoices, _idmap, _names, raw, "编辑表达式");
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultDsl))
            {
                _clauses[idx] = (_clauses[idx].Join, dlg.ResultDsl.Trim());
                _curIdx = idx;
                RefreshTable();
            }
            return;
        }
        // 复合表达式（含 且/或/分组）：直接编辑原文，实时校验 + 中文说明
        var edited = PromptComposite(raw);
        if (edited != null)
        {
            _clauses[idx] = (_clauses[idx].Join, edited);
            _curIdx = idx;
            RefreshTable();
        }
    }

    /// <summary>判断子句是否为单个原子表达式（原子才能回填进选择器）。</summary>
    private static bool IsAtom(string raw)
    {
        try
        {
            var node = AssistantEngine.Parser.Parse((raw ?? "").Trim().TrimStart('*'));
            while (node.Kind == "not") node = node.L;
            if (node.Kind == "cmp") node = node.L;
            return node.Kind == "call";
        }
        catch { return false; }
    }

    /// <summary>复合表达式编辑小窗（对齐原版 _edit_complex_clause）。</summary>
    private string PromptComposite(string initial)
    {
        var res = Application.Current?.Resources;
        Brush Br(string key, string fb) => res != null && res[key] is Brush b
            ? b : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fb));
        Style St(string key) => res != null && res[key] is Style s ? s : null;

        var win = new Window
        {
            Title = "编辑复合表达式",
            Width = 660, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = Br("BgBase", "#FF0A121C"),
            Foreground = Br("Text", "#FFF5F6F6"),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 12.5,
        };
        var root = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        root.Children.Add(new TextBlock
        {
            Text = "该条是复合表达式（含 且/或/分组），可直接修改原始表达式：\n" +
                   "优先级：且(&) 高于 或(|)，例如 C&(A|B) 表示 C 且（A 或 B）。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Br("TextTertiary", "#FFA7ACB1"),
            Margin = new Thickness(0, 0, 0, 10),
        });
        var ed = new TextBox
        {
            Text = initial ?? "",
            Height = 34,
            Style = St("InputMono"),
            FontSize = 12,
        };
        root.Children.Add(ed);
        var lb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Br("AccentText", "#FF6BE6FC"),
            Margin = new Thickness(0, 10, 0, 0),
        };
        root.Children.Add(lb);

        void Upd()
        {
            var t = (ed.Text ?? "").Trim();
            var err = ConditionText.Validate(t);
            lb.Text = err != null
                ? "表达式有误：" + err
                : "表达式解释：" + ConditionText.Describe(t, _idmap, _names);
        }
        ed.TextChanged += (_, _) => Upd();
        Upd();

        string result = null;
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var ok = new Button
        {
            Content = "确定", Width = 100, Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true, Style = St("BtnPrimary"),
        };
        var cancel = new Button { Content = "取消", Width = 100, IsCancel = true, Style = St("Btn") };
        ok.Click += (_, _) =>
        {
            var t = (ed.Text ?? "").Trim();
            if (t.Length == 0)
            {
                MessageBox.Show(win, "表达式不能为空。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var err = ConditionText.Validate(t);
            if (err != null)
            {
                MessageBox.Show(win, "表达式有误：" + err, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            result = t;
            DialogSafe.Close(win, true);
        };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);
        root.Children.Add(bar);
        win.Content = root;
        win.Loaded += (_, _) => { ed.Focus(); ed.SelectAll(); };
        win.ShowDialog();
        return result;
    }

    private void OnDelClause(object sender, RoutedEventArgs e)
    {
        int idx = SelectedIdx();
        if (idx < 0) return;
        _clauses.RemoveAt(idx);
        _curIdx = Math.Min(idx, _clauses.Count - 1);
        RefreshTable();
    }

    private void OnUpClause(object sender, RoutedEventArgs e) => Move(-1);

    private void OnDownClause(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        int idx = SelectedIdx();
        int j = idx + delta;
        if (idx < 0 || j < 0 || j >= _clauses.Count) return;
        (_clauses[idx], _clauses[j]) = (_clauses[j], _clauses[idx]);
        _curIdx = j;
        RefreshTable();
    }

    private void OnToggleJoin(object sender, RoutedEventArgs e)
    {
        int idx = SelectedIdx();
        if (idx <= 0)
        {
            MessageBox.Show(this, "第一条表达式前面不需要连接词；请选中第 2 条及之后的表达式。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var join = _clauses[idx].Join == "或" ? "且" : "或";
        _clauses[idx] = (join, _clauses[idx].Raw);
        _curIdx = idx;
        RefreshTable();
    }

    /// <summary>原始表达式改动后回拆子句表（对齐原版 _on_raw_edited）。</summary>
    private void OnRawEdited(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        var text = (EdRaw.Text ?? "").Trim();
        bool noGcd = false;
        var body = text;
        while (body.StartsWith("*")) { noGcd = true; body = body.Substring(1).Trim(); }

        _updating = true;
        CbGcd.IsChecked = !noGcd;
        _updating = false;

        var err = ConditionText.Validate(body);
        _clauses.Clear();
        if (body.Length == 0)
        {
            // 空条件：总是成立
        }
        else if (err == null)
        {
            var (_, cl) = ConditionText.SplitClauses(body);
            _clauses.AddRange(cl);
        }
        else
        {
            // 解析失败也保留原文，让玩家继续修，而不是把输入吃掉
            _clauses.Add(("", body));
        }
        _curIdx = _clauses.Count > 0 ? 0 : -1;
        RefreshTable(keepRaw: true);
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var skill = (CbSkill.Text ?? "").Trim();
        if (skill.Length == 0)
        {
            MessageBox.Show(this, "请填写技能名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            CbSkill.Focus();
            return;
        }
        var body = Body();
        if (body.Length > 0)
        {
            var err = ConditionText.Validate(body);
            if (err != null)
            {
                MessageBox.Show(this, "表达式有误：" + err, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        ResultStep = new CycleStepDoc { Skill = skill, Expr = body, NoGcd = CbGcd.IsChecked != true };
        DialogSafe.Close(this, true);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogSafe.Close(this, false);
}
