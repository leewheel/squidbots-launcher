using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace COALauncher.Views;

//By leewheel 20261214 打赏弹窗（对齐原版 public/js/token.js 2026-11-18 定稿的样子）：
// 点「打赏Token」直接出收款码（wxp:// 微信个人收款码，现场用 QRCoder 画，不落盘、不贴图）；
// 「大爷赏你了」→ 感谢窗，2.6 秒后自己关；「滚!臭要饭的!」→ 直接关，什么都不发生。
public partial class TokenWindow : Window
{
    private const string PayUrl = "wxp://f2f0IjJeGECiUbG1e_Doe-fvAjSFtFRogly-HGmH2c1feOE";
    private readonly DispatcherTimer _thanksTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private bool _thanks;

    public TokenWindow()
    {
        InitializeComponent();
        _thanksTimer.Tick += (_, _) => { _thanksTimer.Stop(); Close(); };
        Loaded += (_, _) => CodeImage.Source = MakeQr(PayUrl);
    }

    private static BitmapImage MakeQr(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8, false);
        var image = new BitmapImage();
        using var stream = new MemoryStream(png);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // 「大爷赏你了」：换成感谢窗，2.6 秒后自动关
    private void OnPaid(object sender, RoutedEventArgs e)
    {
        _thanks = true;
        QrBox.Visibility = Visibility.Collapsed;
        SubText.Visibility = Visibility.Collapsed;
        NoteText.Text = "感谢你为广大群友的事业做出贡献";
        NoteText.FontSize = 15;
        NoteText.Margin = new Thickness(20, 26, 20, 10);
        // 两个按钮换成一句"可以关了"，跟原版一致：感谢窗只留文字，用户不用点
        ButtonRow.Visibility = Visibility.Collapsed;
        _thanksTimer.Start();
    }

    // 「滚!臭要饭的!」：直接关
    private void OnNo(object sender, RoutedEventArgs e)
    {
        _thanksTimer.Stop();
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        _thanksTimer.Stop();
        Close();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (_thanks) return;
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    protected override void OnClosed(EventArgs e)
    {
        _thanksTimer.Stop();
        base.OnClosed(e);
    }
}
//End By leewheel