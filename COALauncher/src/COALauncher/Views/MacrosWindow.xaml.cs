using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace COALauncher.Views;

/// <summary>宏管理窗口一行。</summary>
public sealed class MacroRow
{
    public string Name { get; init; } = "";
    public string Key { get; init; } = "—";
    public string Steps { get; set; } = "";
    public string Body { get; init; } = "";
    public string Preview
    {
        get
        {
            var first = (Body ?? "").Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#coaassistantflag", StringComparison.OrdinalIgnoreCase)) ?? "";
            return first.Length > 60 ? first.Substring(0, 60) + "…" : first;
        }
    }
}

//By leewheel 20261230 宏管理（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py do_show_macros + collect_cycle_macros）：
//  4 列（宏名/实际键位/对应步骤/内容预览）+ 详情区 + 复制宏体。
public partial class MacrosWindow : Window
{
    private readonly List<MacroRow> _rows;

    public MacrosWindow(Window owner, string cycleName, IEnumerable<MacroRow> rows)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        Title = "宏管理 · " + (cycleName ?? "");
        TxtSub.Text = "循环：" + (cycleName ?? "");
        _rows = (rows ?? Enumerable.Empty<MacroRow>()).ToList();
        Grid.ItemsSource = _rows;
        if (_rows.Count > 0) Grid.SelectedIndex = 0;
        else
        {
            TxtBody.Text = "该循环当前不需要宏：所有步骤都直接绑定到技能/物品/动作，无需宏。";
            TxtDetailHead.Text = "说明";
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var r = Grid.SelectedItem as MacroRow;
        if (r == null) return;
        TxtDetailHead.Text = $"宏内容：{r.Name}（键位 {r.Key}）";
        TxtBody.Text = CleanBody(r.Body);
    }

    /// <summary>去掉内部标记 #coaassistantflag，保留可直接粘贴进游戏宏管理的完整内容。</summary>
    private static string CleanBody(string body)
    {
        var lines = (body ?? "").Replace("/r/n", "\n").Replace("\\r\\n", "\n").Replace("\\n", "\n")
            .Split('\n').Select(l => l.TrimEnd())
            .Where(l => !string.Equals(l.Trim(), "#coaassistantflag", StringComparison.OrdinalIgnoreCase))
            .ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\n", lines);
    }

    private void OnCopyBody(object sender, RoutedEventArgs e)
    {
        var r = Grid.SelectedItem as MacroRow;
        if (r == null) { TxtStatus.Text = "先选一条宏"; return; }
        try
        {
            Clipboard.SetText(CleanBody(r.Body));
            TxtStatus.Text = $"已复制宏体：{r.Name}";
        }
        catch (Exception ex) { TxtStatus.Text = "复制失败：" + ex.Message; }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
