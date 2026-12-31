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
    //By leewheel 20261231 同步宏到游戏回调（VM 提供，内部走 CTRL_MACRO_REQ 通道）；null 时隐藏按钮
    private readonly Func<(bool Ok, int Created, int Updated, int Existed, int Failed, string Error)> _sync;

    public MacrosWindow(Window owner, string cycleName, IEnumerable<MacroRow> rows,
        Func<(bool Ok, int Created, int Updated, int Existed, int Failed, string Error)> syncMacros = null)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        Title = "宏管理 · " + (cycleName ?? "");
        TxtSub.Text = "循环：" + (cycleName ?? "");
        _rows = (rows ?? Enumerable.Empty<MacroRow>()).ToList();
        _sync = syncMacros;
        BtnSync.Visibility = _sync != null ? Visibility.Visible : Visibility.Collapsed;
        Grid.ItemsSource = _rows;
        if (_rows.Count > 0) Grid.SelectedIndex = 0;
        else
        {
            TxtBody.Text = "该循环当前不需要宏：所有步骤都直接绑定到技能/物品/动作，无需宏。";
            TxtDetailHead.Text = "说明";
        }
    }

    /// <summary>By leewheel 20261231 对齐原版 add_to_game：写 CTRL_MACRO_REQ 请求插件创建/更新宏并绑定键位。</summary>
    private async void OnSyncToGame(object sender, RoutedEventArgs e)
    {
        if (_sync == null) return;
        BtnSync.IsEnabled = false;
        TxtStatus.Text = "正在同步宏到游戏…";
        var res = await System.Threading.Tasks.Task.Run(_sync);
        BtnSync.IsEnabled = true;
        if (!res.Ok)
        {
            TxtStatus.Text = "同步失败：" + res.Error;
            MessageBox.Show(this, res.Error, "同步宏到游戏", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        TxtStatus.Text = $"已同步宏与键位：新建 {res.Created}，更新 {res.Updated}，已存在 {res.Existed}，失败 {res.Failed}";
        MessageBox.Show(this,
            $"已同步当前职业的宏与键位：新建 {res.Created} 个，更新 {res.Updated} 个，已存在 {res.Existed} 个，失败 {res.Failed} 个。\n\n" +
            "插件宏由插件自动创建、原地更新并绑定键位，无需手动添加到游戏宏，也无需把宏拖到动作条；直接启动循环即可使用。",
            "同步宏到游戏", MessageBoxButton.OK, MessageBoxImage.Information);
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
