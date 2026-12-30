using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using COALauncher.Services.Assistant;

namespace COALauncher.Views;

//By leewheel 20261230 全部参数表（对齐原版 COA小助手_v1.0.0 gui/coa_qt.py do_show_all_params）：
//  PARAM_CATALOG 全量参数（分组/4 位编号/含义 + 当前值），可搜索，双击复制 Param[编号]。
public partial class AllParamsWindow : Window
{
    public sealed class ParamItem : INotifyPropertyChanged
    {
        public string Group { get; init; } = "";
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        private string _value = "—";
        public string Value
        {
            get => _value;
            set { if (_value == value) return; _value = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    private readonly ObservableCollection<ParamItem> _all = new();
    private readonly ObservableCollection<ParamItem> _view = new();
    private readonly Func<string, string> _readValue;

    public AllParamsWindow(Window owner, Func<string, string> readValue)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        _readValue = readValue;
        Grid.ItemsSource = _view;

        foreach (var r in ExprCatalog.ParamCatalog)
            _all.Add(new ParamItem { Group = r.Group, Id = r.Id, Name = r.Name });

        ApplyFilter("");
        BtnRefresh.Visibility = _readValue != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyFilter(string filter)
    {
        var txt = (filter ?? "").Trim().ToLowerInvariant();
        _view.Clear();
        foreach (var p in _all)
        {
            if (txt.Length > 0 &&
                !p.Group.ToLowerInvariant().Contains(txt) &&
                !p.Name.ToLowerInvariant().Contains(txt) &&
                !p.Id.Contains(txt)) continue;
            _view.Add(p);
        }
        TxtCount.Text = txt.Length == 0
            ? $"共 {_all.Count} 项"
            : $"匹配 {_view.Count} / {_all.Count} 项";
    }

    private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ApplyFilter(EdSearch.Text);

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        if (_readValue == null) return;
        // 只刷新当前筛选出来的行，避免一次读 155 项拖慢界面
        int n = 0;
        foreach (var p in _view)
        {
            try { p.Value = _readValue(p.Id) ?? "—"; }
            catch { p.Value = "—"; }
            n++;
            if (n >= 200) break;
        }
        TxtStatus.Text = $"已刷新 {n} 项当前值";
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e) => CopySelected();

    private void CopySelected()
    {
        var p = Grid.SelectedItem as ParamItem;
        if (p == null) return;
        var dsl = $"Param[{p.Id}]";
        try
        {
            Clipboard.SetText(dsl);
            TxtStatus.Text = $"已复制 {dsl}（{p.Name}）";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "复制失败：" + ex.Message;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
