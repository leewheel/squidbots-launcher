using System;
using System.Windows;

namespace COALauncher.Views;

/// <summary>
/// By leewheel 20261231 发布循环到共享服务器（对齐原版 do_open_share_dialog）：
/// 作者名 / 是否公开源码 / 服务器地址确认。
/// </summary>
public partial class SharePublishWindow : Window
{
    /// <summary>是否公开源码。</summary>
    public bool SourcePublic => CbPublic.IsChecked == true;
    /// <summary>作者名（空串时由服务层取「匿名玩家」）。</summary>
    public string Author => (EdAuthor.Text ?? "").Trim();
    /// <summary>点了发布。</summary>
    public bool Confirmed { get; private set; }

    public SharePublishWindow(Window owner, string cycleName, string cycleDesc, string author, string server, string tokenState)
    {
        InitializeComponent();
        if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        TxtCycle.Text = "循环：" + cycleName + (string.IsNullOrWhiteSpace(cycleDesc) ? "" : "  ｜  " + cycleDesc);
        EdAuthor.Text = author ?? "";
        EdServer.Text = server ?? "";
        TxtServerHint.Text = tokenState ?? "";
        CbPublic.IsChecked = true;
    }

    private void OnPublish(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EdServer.Text))
        {
            MessageBox.Show(this, "请先到「选项设置 → 共享服务器」填写服务器地址。",
                "未配置服务器", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Confirmed = true;
        DialogSafe.Close(this, true);
    }
}
