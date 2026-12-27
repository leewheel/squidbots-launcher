using System.Windows.Controls;

namespace COALauncher.Views;

public partial class ServerView : UserControl
{
    public ServerView()
    {
        InitializeComponent();
        //By leewheel 20261214 日志自动滚到底，方便盯着世界服启动
        //By leewheel 20261225 服务端子页「控制台」已删（与顶部「控制台」TAB 重复），不再有 ConsoleBox
        LogBox.TextChanged += (_, _) => LogBox.ScrollToEnd();
    }

    //By leewheel 20261214 服务卡片里的日志框跟着新内容滚到最新一行
    private void OnLogTailChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box) box.ScrollToEnd();
    }
}
//End By leewheel