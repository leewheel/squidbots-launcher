using System.Windows;
using System.Windows.Controls;
using COALauncher.ViewModels;

namespace COALauncher.Views;

//By leewheel 20261224 模块页 code-behind：开关用 Click 统一走 VM 校验与执行（UI 永远与后端真实值一致，不会假切换）
public partial class ModulesView : UserControl
{
    public ModulesView() => InitializeComponent();

    private void ModuleSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string id && DataContext is ModulesViewModel vm)
            vm.ToggleModuleCommand.Execute(id);
    }

    private void CostBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is ModulesViewModel vm) vm.SaveEnchanterCosts();
    }

    private void RealmRadio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string key && DataContext is ModulesViewModel vm)
            vm.SelectRealmCommand.Execute(key);
    }
}
//End By leewheel
