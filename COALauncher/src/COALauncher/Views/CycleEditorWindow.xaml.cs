using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using COALauncher.Services.Assistant;
using Microsoft.Win32;

namespace COALauncher.Views;

/// <summary>循环编辑器入参（由 ViewModel 组装）。</summary>
public sealed class CycleEditorContext
{
    /// <summary>职业中文名（my_cycles 子目录名）。</summary>
    public string ClassCn = "";
    public string ClassToken = "";
    /// <summary>保存目录：assistant\my_cycles\&lt;中文职业&gt;。</summary>
    public string MyCyclesDir = "";
    /// <summary>编辑「我的循环」时的原文件路径；新增 / 内置 / 共享循环为空。</summary>
    public string LocalPath = "";
    /// <summary>"内置脚本" / "共享循环" / 空（我的循环或新增）。</summary>
    public string OriginLabel = "";
    public string BaseText = "";
    public string InitName = "";
    public string InitDesc = "";
    /// <summary>技能 → 键位（keyset classes.&lt;token&gt;.steps）。</summary>
    public Dictionary<string, string> KeyBySkill = new();
    /// <summary>spell_names_coa.json（名 → ID 列表），中文说明翻译用。</summary>
    public Dictionary<string, List<int>> Names = new();
    public IEnumerable<string> SkillChoices;
    /// <summary>本职业已有循环名（内置 + 我的），判重名加后缀用。</summary>
    public IEnumerable<string> ExistingNames;
    public Action<string> Log;
}

//By leewheel 20261230 循环编辑器（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py _open_cycle_editor）。
//By leewheel 20261231 专业版升级（老大要求"高大上的专用编辑器"）：
//  · 双面板：左侧步骤表全内联编辑（技能下拉/公共GCD勾选/原始表达式行内改），右侧选中步骤详情面板；
//  · 表格内改动实时翻译中文说明 + 行内校验状态列 + 顶部统计徽章（总步数/有GCD/无GCD/异常数）；
//  · 详情面板直接改同一份数据：原始表达式实时校验、条件子句表（增删改/双击表达式选择器）；
//  · 快捷键：Ctrl+S 保存 / Insert 新增 / Delete 删除 / Ctrl+↑↓ 移动；
//  · 保存 GB18030、内置/共享另存「我的循环」等行为与上一版完全一致。
public partial class CycleEditorWindow : Window
{
    private sealed class RowItem : INotifyPropertyChanged
    {
        public CycleEditorWindow _owner;
        public CycleStepDoc Step = new();
        public int Index { get; set; }
        public string Key { get; set; } = "—";
        public string Desc { get; set; } = "";
        public string Error { get; set; } = "";
        public bool HasError => !string.IsNullOrEmpty(Error);
        public string Status => string.IsNullOrEmpty(Error) ? "✓" : Error;
        /// <summary>技能下拉候选（所有行共享同一份）。</summary>
        public IList<string> SkillChoices { get; set; }
        /// <summary>流程图视图选中高亮（与 GridSteps.SelectedIndex 双向联动）。</summary>
        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); } }
        }

        public string Skill
        {
            get => Step.Skill;
            set => _owner?.CommitSkill(this, value);
        }
        public bool NoGcd
        {
            get => Step.NoGcd;
            set => _owner?.CommitGcd(this, value);
        }
        public string RawText
        {
            get => Step.FullExpr;
            set => _owner?.CommitRaw(this, value, fromDetail: false);
        }

        /// <summary>由窗口在数据变更后统一刷新行视图。</summary>
        public void Refresh(string key, string desc, string error)
        {
            Key = key;
            Desc = desc;
            Error = error;
            OnPropertyChanged(nameof(Skill));
            OnPropertyChanged(nameof(NoGcd));
            OnPropertyChanged(nameof(RawText));
            OnPropertyChanged(nameof(Key));
            OnPropertyChanged(nameof(Desc));
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(Status));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void OnPropertyChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private sealed class ClauseRow
    {
        public string Join { get; set; } = "";
        public string Raw { get; set; } = "";
        public string Desc { get; set; } = "";
        public int Index { get; set; }
    }

    private const string DefaultTalentUrl = "https://fourcourtjester.github.io/CoAC-Hourglass/#/";

    private readonly CycleEditorContext _ctx;
    private CycleDoc _doc;
    private readonly ObservableCollection<RowItem> _rows = new();
    private readonly ObservableCollection<ClauseRow> _clauseRows = new();
    private readonly List<string> _skillList = new();
    private bool _detailSync;      // 详情面板编程赋值时不触发反向提交
    private bool _rebuilding;      // 表格重建时不触发选中变化联动

    public string SavedPath { get; private set; }
    public string SavedName { get; private set; }

    public CycleEditorWindow(Window owner, CycleEditorContext ctx)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));

        bool isEdit = !string.IsNullOrEmpty(_ctx.LocalPath) || !string.IsNullOrEmpty(_ctx.OriginLabel);
        TxtHead.Text = isEdit ? "编辑循环" : "新增循环";
        Title = TxtHead.Text + " · " + (_ctx.ClassCn ?? "");
        TxtClass.Text = "职业：" + (_ctx.ClassCn ?? "");

        foreach (var s in _ctx.SkillChoices ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(s) && !_skillList.Contains(s.Trim())) _skillList.Add(s.Trim());
        foreach (var k in _ctx.KeyBySkill?.Keys ?? Enumerable.Empty<string>())
            if (!string.IsNullOrWhiteSpace(k) && !_skillList.Contains(k.Trim())) _skillList.Add(k.Trim());

        var text = string.IsNullOrEmpty(_ctx.BaseText) ? CycleTemplate(_ctx.InitName, _ctx.InitDesc) : _ctx.BaseText;
        _doc = CycleDoc.Parse(text);
        foreach (var st in _doc.Steps)
            if (!string.IsNullOrWhiteSpace(st.Skill) && !_skillList.Contains(st.Skill.Trim())) _skillList.Add(st.Skill.Trim());

        TxtName.Text = string.IsNullOrEmpty(_ctx.InitName) ? _doc.Name ?? "" : _ctx.InitName;
        TxtDesc.Text = string.IsNullOrEmpty(_ctx.InitDesc) ? _doc.Desc ?? "" : _ctx.InitDesc;
        GridSteps.ItemsSource = _rows;
        GridDetailClauses.ItemsSource = _clauseRows;
        FlowSteps.ItemsSource = _rows;
        CbDetailSkill.ItemsSource = _skillList.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        CbDetailSkill.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnDetailSkillTextChanged));
        ChkDetailGcd.Checked += (_, _) => CommitGcd(SelectedRow(), true, fromDetail: true);
        ChkDetailGcd.Unchecked += (_, _) => CommitGcd(SelectedRow(), false, fromDetail: true);

        if (!string.IsNullOrEmpty(_ctx.OriginLabel))
            SetInfo($"来源：{_ctx.OriginLabel} —— 保存会另存为「我的循环」，不改动原文件");

        RebuildRows(0);
    }

    /// <summary>新增循环模板（与原版 make_template 一致）。</summary>
    private static string CycleTemplate(string name, string desc)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "新循环";
        return
            $"[{name}]\n" +
            $"Desc={desc}\n" +
            "TalentLink=\n" +
            "BuyPoint=1\n" +
            "Condition1=Tab:*(!Param[2011]|(Param[2011]&Param[2426]=0))&Param[0621]\n" +
            "Condition2=(宏)攻击:*Param[2011]&!Param[2031]\n" +
            "Condition3=战斗怒吼:SpellUsable[战斗怒吼]&!HaveBuff[战斗怒吼]&Param[2011]\n";
    }

    // ==================== 表格与状态 ====================
    private Dictionary<string, List<int>> Idmap() => _doc.IdMapUser();

    private void RebuildRows(int selectIdx)
    {
        _rebuilding = true;
        var idmap = Idmap();
        var rows = new List<RowItem>();
        for (int i = 0; i < _doc.Steps.Count; i++)
        {
            var st = _doc.Steps[i];
            string key = KeyOfSkill(st.Skill);
            string err = ValidateStep(st);
            rows.Add(new RowItem
            {
                _owner = this,
                Step = st,
                Index = i + 1,
                Key = key,
                Desc = ConditionText.Describe(st.FullExpr, idmap, _ctx.Names),
                Error = err,
                SkillChoices = _skillList,
            });
        }
        _rows.Clear();
        foreach (var r in rows) _rows.Add(r);
        if (selectIdx >= 0 && selectIdx < _rows.Count) GridSteps.SelectedIndex = selectIdx;
        else if (_rows.Count > 0 && GridSteps.SelectedIndex < 0) GridSteps.SelectedIndex = 0;
        _rebuilding = false;
        UpdateStats();
        SyncDetailFromRow(SelectedRow());
        SyncFlowSelection(scroll: false);
    }

    // ==================== 流程图视图 ====================
    /// <summary>视图切换：流程图 ⇄ 表格（同一份数据，两种看法）。</summary>
    private void OnViewModeChanged(object sender, RoutedEventArgs e)
    {
        if (FlowHost == null || GridHost == null || RbFlow == null) return;   // XAML 解析期间触发，跳过
        bool flow = RbFlow.IsChecked == true;
        FlowHost.Visibility = flow ? Visibility.Visible : Visibility.Collapsed;
        GridHost.Visibility = flow ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>表格选中 → 流程图节点高亮（可选滚动到可见）。</summary>
    private void SyncFlowSelection(bool scroll = true)
    {
        int sel = GridSteps.SelectedIndex;
        for (int i = 0; i < _rows.Count; i++)
            _rows[i].IsSelected = i == sel;
        if (scroll && sel >= 0 && RbFlow.IsChecked == true &&
            FlowSteps.ItemContainerGenerator.ContainerFromIndex(sel) is FrameworkElement fe)
        {
            fe.BringIntoView();
        }
    }

    /// <summary>流程图节点单击 → 选中对应行（联动右侧详情）。</summary>
    private void OnFlowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_rebuilding) return;
        var container = ItemsControl.ContainerFromElement(FlowSteps, e.OriginalSource as DependencyObject) as FrameworkElement;
        if (container == null) return;
        int idx = FlowSteps.ItemContainerGenerator.IndexFromContainer(container);
        if (idx < 0 || idx >= _rows.Count) return;
        e.Handled = true;
        if (GridSteps.SelectedIndex != idx)
            GridSteps.SelectedIndex = idx;      // 触发 OnGridSelectionChanged → 详情同步 + 高亮
        else
            SyncFlowSelection();
    }

    /// <summary>流程图节点双击 → 打开步骤编辑器（与表格双击一致）。</summary>
    private void OnFlowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GridSteps.SelectedIndex >= 0) EditSelected();
    }

    private string KeyOfSkill(string skill)
    {
        if (_ctx.KeyBySkill != null && _ctx.KeyBySkill.TryGetValue(skill ?? "", out var k) && !string.IsNullOrWhiteSpace(k))
            return k;
        return "—";
    }

    private static string ValidateStep(CycleStepDoc st)
    {
        if (string.IsNullOrWhiteSpace(st.Skill)) return "缺技能名";
        return ConditionText.Validate(st.Expr) ?? "";
    }

    private void UpdateStats()
    {
        int n = _doc.Steps.Count;
        int noGcd = _doc.Steps.Count(s => s.NoGcd);
        int errs = _rows.Count(r => r.HasError);
        TxtStats.Text = $"{n} 步 · 有GCD {n - noGcd} · 无GCD {noGcd}";
        if (errs > 0)
        {
            TxtErrBadge.Text = $"{errs} 处异常";
            ChkErrBadge.Visibility = Visibility.Visible;
        }
        else ChkErrBadge.Visibility = Visibility.Collapsed;
    }

    private void SetInfo(string text) => TxtStatus.Text = text ?? "";

    private RowItem SelectedRow()
    {
        int i = GridSteps.SelectedIndex;
        return i >= 0 && i < _rows.Count ? _rows[i] : null;
    }

    private IEnumerable<string> SortedSkills() => _skillList.OrderBy(s => s, StringComparer.OrdinalIgnoreCase);

    // ==================== 行内提交（表格 ⇄ 数据 ⇄ 详情面板 三方同步） ====================
    private void CommitSkill(RowItem row, string value)
    {
        if (row == null) return;
        row.Step.Skill = (value ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(row.Step.Skill) && !_skillList.Contains(row.Step.Skill))
            _skillList.Add(row.Step.Skill);
        row.Refresh(KeyOfSkill(row.Step.Skill), row.Desc, ValidateStep(row.Step));
        UpdateStats();
        if (ReferenceEquals(row, SelectedRow()) && !_detailSync)
        {
            _detailSync = true;
            if (!string.Equals(CbDetailSkill.Text, row.Step.Skill, StringComparison.Ordinal)) CbDetailSkill.Text = row.Step.Skill;
            _detailSync = false;
        }
    }

    private void CommitGcd(RowItem row, bool value, bool fromDetail = false)
    {
        if (row == null) return;
        row.Step.NoGcd = value;
        RefreshRowComputed(row);
        if (!fromDetail) SyncDetailFromRow(row);
        UpdateStats();
    }

    private void CommitRaw(RowItem row, string raw, bool fromDetail)
    {
        if (row == null) return;
        raw = raw ?? "";
        var trimmed = raw.TrimStart();
        bool noGcd = trimmed.StartsWith("*");
        if (noGcd) trimmed = trimmed[1..].Trim();
        row.Step.NoGcd = noGcd;
        row.Step.Expr = trimmed;
        RefreshRowComputed(row);
        if (!fromDetail) SyncDetailFromRow(row);   // 表格编辑 → 详情面板跟随
        UpdateStats();
    }

    private void RefreshRowComputed(RowItem row)
    {
        var idmap = Idmap();
        row.Refresh(KeyOfSkill(row.Step.Skill), ConditionText.Describe(row.Step.FullExpr, idmap, _ctx.Names), ValidateStep(row.Step));
    }

    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuilding) return;
        SyncFlowSelection();
        SyncDetailFromRow(SelectedRow());
    }

    /// <summary>把选中行数据铺到右侧详情面板（编程赋值，不触发反向提交）。</summary>
    private void SyncDetailFromRow(RowItem row)
    {
        _detailSync = true;
        try
        {
            if (row == null)
            {
                TxtDetailNo.Text = "";
                CbDetailSkill.Text = "";
                CbDetailSkill.IsEnabled = ChkDetailGcd.IsEnabled = EdDetailRaw.IsEnabled = GridDetailClauses.IsEnabled = false;
                ChkDetailGcd.IsChecked = false;
                EdDetailRaw.Text = "";
                TxtDetailError.Text = "";
                TxtDetailDesc.Text = "在左侧选择一行步骤后，这里可以直接编辑它的条件。";
                _clauseRows.Clear();
                return;
            }
            int r = GridSteps.SelectedIndex;
            TxtDetailNo.Text = "第 " + (r + 1) + " / " + _rows.Count + " 步";
            CbDetailSkill.IsEnabled = ChkDetailGcd.IsEnabled = EdDetailRaw.IsEnabled = GridDetailClauses.IsEnabled = true;
            if (!string.Equals(CbDetailSkill.Text, row.Step.Skill, StringComparison.Ordinal)) CbDetailSkill.Text = row.Step.Skill;
            ChkDetailGcd.IsChecked = row.Step.NoGcd;
            EdDetailRaw.Text = row.RawText;
            RebuildClauses(row);
            TxtDetailError.Text = row.Error;
            TxtDetailDesc.Text = row.Desc;
        }
        finally { _detailSync = false; }
    }

    private void RebuildClauses(RowItem row)
    {
        _clauseRows.Clear();
        var idmap = Idmap();
        var (_, clauses) = ConditionText.SplitClauses(row.RawText);
        for (int i = 0; i < clauses.Count; i++)
        {
            var c = clauses[i];
            _clauseRows.Add(new ClauseRow
            {
                Index = i,
                Join = string.IsNullOrEmpty(c.Join) ? "—当" : c.Join,
                Raw = c.Raw,
                Desc = ConditionText.Describe(c.Raw, idmap, _ctx.Names),
            });
        }
    }

    // ---- 表格内联编辑回调 ----
    private void OnDetailSkillTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_detailSync) return;
        CommitSkill(SelectedRow(), CbDetailSkill.Text);
    }

    private void OnDetailRawChanged(object sender, TextChangedEventArgs e)
    {
        if (_detailSync) return;
        var row = SelectedRow();
        if (row == null) return;
        // 实时解析写回数据并刷新左侧行（但不回写本框，避免光标跳动）
        var raw = EdDetailRaw.Text ?? "";
        var trimmed = raw.TrimStart();
        bool noGcd = trimmed.StartsWith("*");
        if (noGcd) trimmed = trimmed[1..].Trim();
        row.Step.NoGcd = noGcd;
        row.Step.Expr = trimmed;
        RefreshRowComputed(row);
        TxtDetailError.Text = row.Error;
        TxtDetailDesc.Text = row.Desc;
        RebuildClauses(row);
        UpdateStats();
    }

    // ---- 详情面板：表达式选择器 / 子句增删改 ----
    private void OnDetailPickExpr(object sender, RoutedEventArgs e)
    {
        var row = SelectedRow();
        if (row == null) { MessageBox.Show(this, "请先选择一行步骤。", "提示", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var dlg = new ExprPickerWindow(this, SortedSkills(), Idmap(), _ctx.Names, row.RawText, "选择表达式 · " + (row.Step.Skill ?? ""));
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultDsl))
            CommitRaw(row, dlg.ResultDsl, fromDetail: false);
    }

    private void OnDetailAddClause(object sender, RoutedEventArgs e) => DetailClauseOp(addNew: true);
    private void OnDetailEditClause(object sender, RoutedEventArgs e) => DetailClauseOp(addNew: false);
    private void OnDetailClauseDoubleClick(object sender, MouseButtonEventArgs e) => DetailClauseOp(addNew: false);

    private void DetailClauseOp(bool addNew)
    {
        var row = SelectedRow();
        if (row == null) { MessageBox.Show(this, "请先选择一行步骤。", "提示", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var (_, clauses) = ConditionText.SplitClauses(row.RawText);
        int editIdx = addNew ? -1 : GridDetailClauses.SelectedIndex;
        if (!addNew && (editIdx < 0 || editIdx >= clauses.Count))
        {
            MessageBox.Show(this, "请先在子句表里选择一条子句。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var initial = addNew ? "" : clauses[editIdx].Raw;
        var dlg = new ExprPickerWindow(this, SortedSkills(), Idmap(), _ctx.Names, initial,
            addNew ? "添加子句 · " + (row.Step.Skill ?? "") : "编辑子句 · " + (row.Step.Skill ?? ""));
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.ResultDsl)) return;
        if (addNew) clauses.Add(("", dlg.ResultDsl));
        else clauses[editIdx] = (clauses[editIdx].Join, dlg.ResultDsl);
        CommitRaw(row, ConditionText.ComposeClauses(row.Step.NoGcd, clauses), fromDetail: false);
    }

    private void OnDetailDelClause(object sender, RoutedEventArgs e)
    {
        var row = SelectedRow();
        if (row == null) return;
        int idx = GridDetailClauses.SelectedIndex;
        var (_, clauses) = ConditionText.SplitClauses(row.RawText);
        if (idx < 0 || idx >= clauses.Count)
        {
            MessageBox.Show(this, "请先在子句表里选择一条子句。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        clauses.RemoveAt(idx);
        CommitRaw(row, ConditionText.ComposeClauses(row.Step.NoGcd, clauses), fromDetail: false);
        SetInfo($"已删除子句 #{idx + 1}");
    }

    // ==================== 工具栏 ====================
    private void OnAddStep(object sender, RoutedEventArgs e)
    {
        var dlg = new StepEditWindow(this, null, _ctx.ClassCn, Idmap(), _ctx.Names, SortedSkills())
        { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (dlg.ShowDialog() == true && dlg.ResultStep != null)
        {
            _doc.Steps.Add(dlg.ResultStep);
            if (!string.IsNullOrWhiteSpace(dlg.ResultStep.Skill) && !_skillList.Contains(dlg.ResultStep.Skill.Trim()))
                _skillList.Add(dlg.ResultStep.Skill.Trim());
            RebuildRows(_doc.Steps.Count - 1);
            SetInfo("已添加步骤：" + dlg.ResultStep.Skill);
        }
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e) => EditSelected();

    private void EditSelected()
    {
        int r = GridSteps.SelectedIndex;
        if (r < 0)
        {
            MessageBox.Show(this, "请先选择一行步骤。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var cur = _doc.Steps[r];
        var dlg = new StepEditWindow(this, cur.Clone(), _ctx.ClassCn, Idmap(), _ctx.Names, SortedSkills())
        { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (dlg.ShowDialog() == true && dlg.ResultStep != null)
        {
            _doc.Steps[r] = dlg.ResultStep;
            if (!string.IsNullOrWhiteSpace(dlg.ResultStep.Skill) && !_skillList.Contains(dlg.ResultStep.Skill.Trim()))
                _skillList.Add(dlg.ResultStep.Skill.Trim());
            RebuildRows(r);
        }
    }

    private void OnDelStep(object sender, RoutedEventArgs e)
    {
        int r = GridSteps.SelectedIndex;
        if (r < 0)
        {
            MessageBox.Show(this, "请先选择要删除的步骤。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var sk = _doc.Steps[r].Skill;
        var ans = MessageBox.Show(this, $"确定删除步骤 #{r + 1}「{sk}」？", "删除步骤",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ans != MessageBoxResult.Yes) return;
        _doc.Steps.RemoveAt(r);
        RebuildRows(_doc.Steps.Count > 0 ? Math.Min(r, _doc.Steps.Count - 1) : -1);
        SetInfo("已删除步骤：" + sk);
    }

    private void OnUpStep(object sender, RoutedEventArgs e) => MoveStep(-1);

    private void OnDownStep(object sender, RoutedEventArgs e) => MoveStep(1);

    private void MoveStep(int delta)
    {
        int r = GridSteps.SelectedIndex;
        int j = r + delta;
        if (r < 0 || j < 0 || j >= _doc.Steps.Count) return;
        (_doc.Steps[r], _doc.Steps[j]) = (_doc.Steps[j], _doc.Steps[r]);
        RebuildRows(j);
    }

    /// <summary>窗口快捷键：Ctrl+S 保存 / Insert 新增 / Delete 删除 / Ctrl+↑↓ 移动。</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        // 焦点在文本框/下拉里时，Delete/Insert 交给正常编辑，不抢
        bool editing = Keyboard.FocusedElement is TextBox or ComboBox && !(Keyboard.Modifiers == ModifierKeys.Control);
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            OnSave(null, null);
        }
        else if (e.Key == Key.Insert && !editing)
        {
            e.Handled = true;
            OnAddStep(null, null);
        }
        else if (e.Key == Key.Delete && !editing)
        {
            e.Handled = true;
            OnDelStep(null, null);
        }
        else if (e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            MoveStep(-1);
        }
        else if (e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            MoveStep(1);
        }
    }

    private void OnTalent(object sender, RoutedEventArgs e)
    {
        var txt = RenderNow(out _);
        var m = Regex.Match(txt, @"(?im)^\s*TalentLink\s*=\s*(\S+)\s*$");
        var url = m.Success ? m.Groups[1].Value : "";
        if (string.IsNullOrEmpty(url))
        {
            url = DefaultTalentUrl;
            SetInfo("本循环未设置 TalentLink，已打开 CoAC-Hourglass：" + url);
        }
        else
        {
            if (!Regex.IsMatch(url, @"^https?://", RegexOptions.IgnoreCase)) url = "http://" + url;
            SetInfo("已在浏览器打开推荐天赋：" + url);
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "打不开网址：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ==================== 高级源码 / 导入 / 导出 / 校验 ====================
    private string RenderNow(out string name, string descOverride = null)
    {
        name = (TxtName.Text ?? "").Trim();
        if (name.Length == 0) name = string.IsNullOrEmpty(_doc.Name) ? "新循环" : _doc.Name;
        var desc = descOverride ?? (TxtDesc.Text ?? "").Trim();
        return _doc.Render(name, desc);
    }

    /// <summary>解析整份 INI，返回 (合法?, 错误列表, 步数)。</summary>
    private static (bool Ok, List<string> Errors, int Steps) CheckText(string text)
    {
        var errs = new List<string>();
        var doc = CycleDoc.Parse(text ?? "");
        if (doc.MainIdx < 0 || string.IsNullOrEmpty(doc.Name))
        {
            errs.Add("没有找到 [循环名] 段");
            return (false, errs, 0);
        }
        int idx = 0;
        foreach (var st in doc.Steps)
        {
            idx++;
            if (string.IsNullOrWhiteSpace(st.Skill)) errs.Add($"步骤 #{idx} 缺技能名");
            var err = ConditionText.Validate(st.Expr);
            if (err != null) errs.Add($"步骤 #{idx}「{st.Skill}」：{err}");
        }
        return (errs.Count == 0, errs, doc.Steps.Count);
    }

    private void OnRawSource(object sender, RoutedEventArgs e) => OpenRawSource();

    private void OpenRawSource()
    {
        var res = Application.Current?.Resources;
        Style St(string key) => res != null && res[key] is Style s ? s : null;
        Brush Br(string key, string fb) => res != null && res[key] is Brush b
            ? b : new SolidColorBrush((Color)ColorConverter.ConvertFromString(fb));

        var name = (TxtName.Text ?? "").Trim();
        var win = new Window
        {
            Title = "高级源码（INI） · " + (name.Length > 0 ? name : _ctx.ClassCn),
            Width = 980, Height = 660, MinWidth = 760, MinHeight = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this,
            Background = Br("BgBase", "#FF0A121C"), Foreground = Br("Text", "#FFF5F6F6"),
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 12.5,
        };
        var root = new Grid { Margin = new Thickness(14, 12, 14, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var tip = new TextBlock
        {
            Text = "高级模式：直接编辑完整 INI（含 [MACROS] / [IDMAP-USER] / 条件组）。" +
                   "应用后会同步回可视化步骤列表；建议优先用「选择表达式」编辑条件。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Br("TextTertiary", "#FFA7ACB1"), Margin = new Thickness(0, 0, 0, 8),
        };
        Services.FontScaleService.BindNote(tip, 11.5);
        Grid.SetRow(tip, 0);
        root.Children.Add(tip);

        var ed = new TextBox
        {
            Text = RenderNow(out _),
            AcceptsReturn = true, AcceptsTab = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 12.5,
            Background = Br("SurfaceDeep", "#FF060D16"),
            Foreground = Br("Text", "#FFF5F6F6"),
            BorderBrush = Br("StrokeSoft", "#FF0F2C3E"), BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Style = null,
        };
        var host = new Border { Child = ed, CornerRadius = new CornerRadius(6) };
        Grid.SetRow(host, 1);
        root.Children.Add(host);

        var info = new TextBlock
        {
            Text = "", TextWrapping = TextWrapping.Wrap,
            Foreground = Br("AccentText", "#FF6BE6FC"), Margin = new Thickness(0, 8, 0, 0),
        };
        Services.FontScaleService.BindNote(info, 11.5);
        Grid.SetRow(info, 2);
        root.Children.Add(info);

        void DoValidate()
        {
            var (ok, errs, n) = CheckText(ed.Text);
            if (ok) info.Text = $"校验通过：动作步骤 {n}";
            else info.Text = "校验失败：" + string.Join("；", errs.Take(3)) + (errs.Count > 3 ? " …" : "");
        }

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var bVal = new Button { Content = "校验", Width = 92, Margin = new Thickness(0, 0, 8, 0), Style = St("BtnGhost") };
        var bCancel = new Button { Content = "取消", Width = 92, Margin = new Thickness(0, 0, 8, 0), Style = St("BtnGhost"), IsCancel = true };
        var bApply = new Button { Content = "应用到可视化", Width = 132, Style = St("BtnPrimary") };
        bVal.Click += (_, _) => DoValidate();
        bCancel.Click += (_, _) => DialogSafe.Close(win, false);
        bApply.Click += (_, _) =>
        {
            var txt2 = ed.Text ?? "";
            var (ok, errs, _) = CheckText(txt2);
            if (!ok)
            {
                var ans = MessageBox.Show(win,
                    $"循环有 {errs.Count} 个解析问题：\n{string.Join("\n", errs.Take(5))}\n\n仍然应用？",
                    "存在解析错误", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ans != MessageBoxResult.Yes) return;
            }
            var newDoc = CycleDoc.Parse(txt2);
            _doc = newDoc;
            if (!string.IsNullOrWhiteSpace(newDoc.Name)) TxtName.Text = newDoc.Name;
            TxtDesc.Text = newDoc.Desc ?? "";
            foreach (var st in _doc.Steps)
                if (!string.IsNullOrWhiteSpace(st.Skill) && !_skillList.Contains(st.Skill.Trim())) _skillList.Add(st.Skill.Trim());
            RebuildRows(0);
            SetInfo("已应用高级源码：动作步骤 " + _doc.Steps.Count);
            DialogSafe.Close(win, true);
        };
        bar.Children.Add(bVal);
        bar.Children.Add(bCancel);
        bar.Children.Add(bApply);
        Grid.SetRow(bar, 3);
        root.Children.Add(bar);

        win.Content = root;
        win.Loaded += (_, _) => ed.Focus();
        win.ShowDialog();
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入循环 INI",
            Filter = "循环文件 (*.INI)|*.INI;*.ini|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var txt = IniText.Read(dlg.FileName);
            var (ok, errs, n) = CheckText(txt);
            var newDoc = CycleDoc.Parse(txt);
            _doc = newDoc;
            if (!string.IsNullOrWhiteSpace(newDoc.Name)) TxtName.Text = newDoc.Name;
            TxtDesc.Text = newDoc.Desc ?? "";
            foreach (var st in _doc.Steps)
                if (!string.IsNullOrWhiteSpace(st.Skill) && !_skillList.Contains(st.Skill.Trim())) _skillList.Add(st.Skill.Trim());
            RebuildRows(0);
            SetInfo($"已导入 {Path.GetFileName(dlg.FileName)}（步骤 {n}，错误 {errs.Count}）");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导入失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        var name = (TxtName.Text ?? "").Trim();
        if (name.Length == 0) name = "循环";
        var dlg = new SaveFileDialog
        {
            Title = "导出循环 INI",
            Filter = "循环文件 (*.INI)|*.INI|所有文件 (*.*)|*.*",
            FileName = SafeFileName(name) + ".INI",
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var txt = RenderNow(out _, TxtDesc.Text.Trim());
            IniText.WriteGb18030(dlg.FileName, txt);
            SetInfo("已导出：" + dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnValidate(object sender, RoutedEventArgs e)
    {
        var txt = RenderNow(out var name);
        var (ok, errs, n) = CheckText(txt);
        if (!ok)
        {
            SetInfo("校验失败：" + string.Join("；", errs.Take(3)));
            return;
        }
        var parsed = CycleDoc.Parse(txt);
        int withGcd = parsed.Steps.Count(s => !s.NoGcd);
        int noGcd = parsed.Steps.Count(s => s.NoGcd);
        SetInfo($"校验通过：循环 [{name}]，动作步骤 {n}（有GCD {withGcd} / 无GCD {noGcd}）");
        if (string.IsNullOrWhiteSpace(TxtDesc.Text) && !string.IsNullOrWhiteSpace(parsed.Desc))
            TxtDesc.Text = parsed.Desc;
    }

    // ==================== 保存 ====================
    private static string SafeFileName(string s)
    {
        foreach (var ch in "\\/:*?\"<>|") s = s.Replace(ch, '_');
        s = (s ?? "").Trim();
        return s.Length == 0 ? "cycle" : s;
    }

    private string UniqueName(string baseName, string tag)
    {
        var names = new HashSet<string>(_ctx.ExistingNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!string.IsNullOrEmpty(_ctx.MyCyclesDir) && Directory.Exists(_ctx.MyCyclesDir))
                foreach (var f in Directory.EnumerateFiles(_ctx.MyCyclesDir, "*.INI"))
                    names.Add(Path.GetFileNameWithoutExtension(f));
        }
        catch { }
        baseName = string.IsNullOrWhiteSpace(baseName) ? "共享循环" : baseName.Trim();
        if (!names.Contains(baseName)) return baseName;
        var cand = baseName + "-" + tag;
        if (!names.Contains(cand)) return cand;
        for (int i = 2; i < 1000; i++)
        {
            var c2 = $"{baseName} ({i})";
            if (!names.Contains(c2)) return c2;
        }
        return baseName + " " + DateTime.Now.Ticks;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = (TxtName.Text ?? "").Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "请填写循环名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtName.Focus();
            return;
        }
        var desc = (TxtDesc.Text ?? "").Trim();
        var txt = _doc.Render(name, desc);
        var (ok, errs, _) = CheckText(txt);
        if (!ok)
        {
            var ans = MessageBox.Show(this,
                $"循环有 {errs.Count} 个条件解析问题：\n{string.Join("\n", errs.Take(5))}\n\n仍然保存？",
                "存在解析错误", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;
        }

        try
        {
            var outDir = _ctx.MyCyclesDir;
            if (string.IsNullOrWhiteSpace(outDir)) throw new InvalidOperationException("未指定保存目录");
            Directory.CreateDirectory(outDir);

            bool isLocal = !string.IsNullOrEmpty(_ctx.LocalPath) && File.Exists(_ctx.LocalPath);
            string outPath;
            if (isLocal)
            {
                outPath = _ctx.LocalPath;
                if (!string.Equals(Path.GetFileName(outPath), SafeFileName(name) + ".INI", StringComparison.OrdinalIgnoreCase))
                    outPath = Path.Combine(outDir, SafeFileName(name) + ".INI");
            }
            else
            {
                var existing = new HashSet<string>(_ctx.ExistingNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                if (existing.Contains(name))
                {
                    name = UniqueName(name, "我的");
                    TxtName.Text = name;
                    txt = _doc.Render(name, desc);
                }
                outPath = Path.Combine(outDir, SafeFileName(name) + ".INI");
                if (File.Exists(outPath))
                {
                    var ov = MessageBox.Show(this, $"已存在同名文件：\n{outPath}\n\n覆盖？", "覆盖确认",
                        MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (ov != MessageBoxResult.Yes) return;
                }
            }

            IniText.WriteGb18030(outPath, txt);

            if (isLocal && !string.Equals(outPath, _ctx.LocalPath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(_ctx.LocalPath))
            {
                try { File.Delete(_ctx.LocalPath); } catch { }
            }

            SavedPath = outPath;
            SavedName = name;
            _ctx.Log?.Invoke("已保存循环：" + name + " -> " + outPath);
            SetInfo("已保存：" + outPath);
            DialogSafe.Close(this, true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogSafe.Close(this, false);
}
