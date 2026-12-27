//By leewheel 20261224 配置页交互：选项按钮组点击写回所属 ConfSetting
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using COALauncher.Services;

namespace COALauncher.Views;

public partial class ConfigView : UserControl
{
    public ConfigView()
    {
        InitializeComponent();
    }

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb) return;
        var val = rb.Tag as string ?? (rb.DataContext as ConfChoice)?.Value;
        DependencyObject cur = rb;
        while (cur != null)
        {
            cur = VisualTreeHelper.GetParent(cur);
            if (cur is FrameworkElement fe && fe.DataContext is ConfSetting cs)
            {
                if (val != null) cs.Value = val;
                break;
            }
        }
    }
}
//End By leewheel
