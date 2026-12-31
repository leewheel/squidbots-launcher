using System;
using System.Windows;
using COALauncher.ViewModels;

namespace COALauncher.Views;

/// <summary>
/// By leewheel 20261231 共享循环双击简介弹窗（对齐原版 do_open_shared_cycle_info）：
/// 名称/作者/步骤/更新时间/源码公开性/已添加状态，可一键添加到我的循环。
/// </summary>
public partial class SharedCycleInfoWindow : Window
{
    /// <summary>用户点了「添加到我的循环」。</summary>
    public bool AddRequested { get; private set; }

    public SharedCycleInfoWindow(Window owner, AssistantViewModel.SharedCycleItem it, bool added)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        TxtName.Text = it.Name;
        TxtSource.Text = it.Source + (it.Source == "共享服务器" ? (it.Readonly ? " · 未公开源码" : " · 公开源码") : "");
        TxtAuthor.Text = it.Author;
        TxtSteps.Text = it.Steps + " 步";
        TxtUpdated.Text = string.IsNullOrWhiteSpace(it.Modified) ? "—" : it.Modified;
        TxtPublic.Text = it.Source == "内置脚本" ? "内置开源" : (it.Readonly ? "未公开（只读副本，只能运行）" : "公开（可编辑）");
        TxtStatus.Text = added ? "● 已添加到我的循环" : it.Status;
        TxtDesc.Text = string.IsNullOrWhiteSpace(it.Description) ? "（作者没写循环说明）" : it.Description;
        ChkAdded.Visibility = added ? Visibility.Visible : Visibility.Collapsed;
        BtnAdd.Visibility = added ? Visibility.Collapsed : Visibility.Visible;
        BtnAdd.Content = it.Source == "内置脚本" ? "添加到我的循环" : "添加到我的循环";
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        AddRequested = true;
        DialogSafe.Close(this, true);
    }
}
