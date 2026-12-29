using System.Windows;
using System.Windows.Controls;
using COALauncher.ViewModels;

namespace COALauncher.Views;

/// <summary>
/// COA小助手页后台（作者：吃吃 QQ：445919061）。进页时刷新游戏进程列表。
/// </summary>
//By leewheel 20261229
public partial class AssistantView : UserControl
{
    private AssistantViewModel _vm;

    public AssistantView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _vm = DataContext as AssistantViewModel;
        //By leewheel 20261229 进页刷新进程列表（连游戏用）
        IsVisibleChanged += (_, _) => { if (IsVisible) _vm?.RefreshProcesses(); };
    }

    private void OnRefreshProcesses(object sender, RoutedEventArgs e) => _vm?.RefreshProcesses();
}