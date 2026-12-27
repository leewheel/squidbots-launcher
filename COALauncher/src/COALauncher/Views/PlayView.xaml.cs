//By leewheel 20261224 游戏首页：原版 serverhome.js 的免费声明 canvas 故障特效（20fps 按帧重绘、
// 文案运行时 base64 解码生成而非固定 XAML 文本，含色散重影、随机横向切片错位、扫描噪点、辉光与闪烁）。
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace COALauncher.Views;

public partial class PlayView : UserControl
{
    private const string FreeNoticeB64 = "5pys5qih5ouf5Zmo5a6M5YWo5YWN6LS577yM6Iqx6ZKx6LSt5Lmw55qE6YO95piv5YK76YC8IeWAkuWNlueLl+WkqeWkqei4qeeLl+Wxju+8gQ==";
    private const string FreeMetaB64 = "5Y+q5pyJ55So54ix5Y+R55S155qE5Y+v5Lul6L+Z5qC36K+0CumYtOmYs+aAquawlOaKiueUqOeIseWPkeeUtQrnkIbmiYDlvZPnhLbnmoTkurrmsqHotYTmoLw=";

    //By leewheel 20261226 降耗：20fps 改 12.5fps（80ms）——闪电故障效果本来就随机闪烁，肉眼看不出差别；
    // 不再每帧改 BlurRadius（每次都让 WPF 重新烘焙整块文字阴影，单核空转 50%），辉光闪烁改用整体透明度表现
    private readonly DispatcherTimer _glitchTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly Random _rand = new();
    private readonly string _slogan;
    private TextBlock _main, _ghostRed, _ghostCyan;
    private readonly List<Border> _slices = new();
    private readonly List<TextBlock> _sliceTexts = new();
    private readonly List<Rectangle> _specks = new();
    private readonly SolidColorBrush _white = new(Color.FromRgb(0xEA, 0xFC, 0xFF));
    private readonly SolidColorBrush _red = new(Color.FromArgb(230, 255, 60, 120));
    private readonly SolidColorBrush _cyan = new(Color.FromArgb(230, 0, 229, 255));
    private readonly DropShadowEffect _mainGlow = new() { Color = Color.FromRgb(0, 229, 255), BlurRadius = 14, ShadowDepth = 0, Opacity = 0.85 };
    private double _fontSize = 22;
    private DateTime _started = DateTime.UtcNow;

    public PlayView()
    {
        InitializeComponent();
        _slogan = DecodeUtf8(FreeNoticeB64);
        FreeMetaText.Text = string.Join("\n", DecodeUtf8(FreeMetaB64).Split('\n'));
        FreeMetaText.SizeChanged += (_, _) => FitFreeMetaFont();
        BuildFreeStage();
        _glitchTimer.Tick += (_, _) => PaintFreeNotice();
        //By leewheel 20261226 修复切 TAB 导致整机卡死：首页在 MainWindow 里只切 Visibility，不会触发 Unloaded，
        // 旧代码的 20fps 故障文字定时器与 Forever 扫光/辉光动画切走后照跑，隐藏页面仍持续重绘特效（实测空转 23%~45% 单核 + GPU），
        // 切到带 WebView2 的页面时把桌面合成一起拖死。现在统一按 IsVisible 起停定时器与动画，离开首页彻底停。
        IsVisibleChanged += (_, _) => SyncEffects();
        Loaded += (_, _) => { _started = DateTime.UtcNow; SyncEffects(); };
        Unloaded += (_, _) => SyncEffects();
    }

    private Storyboard _freeBoard;
    private bool _fxActive;

    private void EnsureFreeBoard()
    {
        if (_freeBoard != null) return;
        _freeBoard = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var scan = new DoubleAnimation { From = -220, To = 1400, Duration = TimeSpan.FromSeconds(3.6) };
        Storyboard.SetTarget(scan, ScanBar);
        Storyboard.SetTargetProperty(scan, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        var glow = new DoubleAnimation { From = 0.35, To = 1, Duration = TimeSpan.FromSeconds(1.9), AutoReverse = true };
        Storyboard.SetTarget(glow, FreeGlow);
        Storyboard.SetTargetProperty(glow, new PropertyPath("Opacity"));
        _freeBoard.Children.Add(scan);
        _freeBoard.Children.Add(glow);
    }

    private void SyncEffects()
    {
        var on = IsLoaded && IsVisible;
        if (on && !_fxActive)
        {
            _fxActive = true;
            _started = DateTime.UtcNow;
            EnsureFreeBoard();
            _freeBoard.Begin(this, true);
            _glitchTimer.Start();
            PaintFreeNotice();
        }
        else if (!on && _fxActive)
        {
            _fxActive = false;
            _glitchTimer.Stop();
            _freeBoard?.Stop(this);
        }
    }
    //End By leewheel

    private static string DecodeUtf8(string b64)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
        catch { return ""; }
    }

    private static FontFamily YaHei => new("Microsoft YaHei, Noto Sans SC, Segoe UI, sans-serif");

    //By leewheel 20261226 对齐原版 drawFreeMeta：按铭牌实际可用宽度与高度双重收缩字号，
    // 三行按语义断句（文案自带 \n），单行超宽也只缩字号绝不换行错位
    private void FitFreeMetaFont()
    {
        var lines = FreeMetaText.Text.Split('\n');
        if (lines.Length == 0) return;
        double limitW = FreeMetaText.ActualWidth;
        if (limitW < 80) limitW = 190; // 初次布局前回退默认宽度
        const double limitH = 44;
        double fontSize = 11.5;
        double MeasureMax(double size)
        {
            var max = 0.0;
            var tf = new Typeface("Microsoft YaHei");
            foreach (var line in lines)
            {
                var ft = new FormattedText(line, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, tf, size, Brushes.White, VisualTreeHelper.GetDpi(FreeMetaText).PixelsPerDip);
                if (ft.Width > max) max = ft.Width;
            }
            return max;
        }
        while (fontSize > 8.5 && (MeasureMax(fontSize) > limitW || 3 * Math.Ceiling(fontSize * 1.32) > limitH))
            fontSize -= 0.5;
        FreeMetaText.FontSize = fontSize;
        FreeMetaText.LineHeight = Math.Ceiling(fontSize * 1.32);
    }
    //End By leewheel

    private TextBlock MakeSloganBlock(SolidColorBrush brush, Effect effect = null)
    {
        var tb = new TextBlock
        {
            Text = _slogan,
            FontFamily = YaHei,
            FontWeight = FontWeights.Bold,
            FontSize = _fontSize,
            Foreground = brush,
            Effect = effect,
        };
        TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
        return tb;
    }

    private void BuildFreeStage()
    {
        FreeCanvas.Children.Clear();
        _slices.Clear();
        _sliceTexts.Clear();
        _specks.Clear();

        // 噪点层放最底（原版是在主体后叠半透明噪点，层级接近，放顶层也不挡主体文字，这里放底层主体清晰）
        _ghostRed = MakeSloganBlock(_red);
        _ghostCyan = MakeSloganBlock(_cyan);
        _main = MakeSloganBlock(_white, _mainGlow);
        FreeCanvas.Children.Add(_ghostRed);
        FreeCanvas.Children.Add(_ghostCyan);
        FreeCanvas.Children.Add(_main);

        // 预创建 3 个横向切片窗口（内部放同一段文字的副本，通过负 Margin 把对应横条对齐后横向错位）
        for (var i = 0; i < 3; i++)
        {
            var inner = MakeSloganBlock(_white);
            inner.HorizontalAlignment = HorizontalAlignment.Left;
            inner.VerticalAlignment = VerticalAlignment.Top;
            var clip = new Border
            {
                Child = inner,
                ClipToBounds = true,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            _slices.Add(clip);
            _sliceTexts.Add(inner);
            FreeCanvas.Children.Add(clip);
        }

        for (var i = 0; i < 18; i++)
        {
            var r = new Rectangle
            {
                Fill = i % 2 == 0 ? new SolidColorBrush(Color.FromArgb(82, 126, 243, 255)) : new SolidColorBrush(Color.FromArgb(56, 255, 60, 120)),
                IsHitTestVisible = false,
            };
            _specks.Add(r);
            FreeCanvas.Children.Add(r);
        }
        RefreshFreeFontSize();
    }

    private void FreeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshFreeFontSize();

    private void RefreshFreeFontSize()
    {
        var width = FreeCanvas.ActualWidth;
        if (width < 80) width = 560;
        var limit = width - 28;
        _fontSize = Math.Max(16, Math.Round(44 * 0.52));
        _main.FontSize = _fontSize;
        _main.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (_main.DesiredSize.Width > limit)
            _fontSize = Math.Max(11, Math.Floor(_fontSize * (limit / _main.DesiredSize.Width)));
        foreach (var tb in new[] { _main, _ghostRed, _ghostCyan })
        {
            tb.FontSize = _fontSize;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        foreach (var tb in _sliceTexts)
        {
            tb.FontSize = _fontSize;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
    }

    private double Burst(double clock, double period, double duration, double range)
    {
        var phase = clock % period;
        if (phase > duration) return 0;
        return (_rand.NextDouble() * 2 - 1) * range * (0.6 + _rand.NextDouble());
    }

    private void PaintFreeNotice()
    {
        if (FreeCanvas == null || FreeCanvas.ActualWidth < 40) return;
        var width = FreeCanvas.ActualWidth;
        const double height = 44;
        var clock = (DateTime.UtcNow - _started).TotalSeconds;
        var flicker = clock % 6.5 > 6.34;

        var shiftA = Burst(clock, 3.7, 0.16, 2.2 + _rand.NextDouble() * 3.0);
        var shiftB = Burst(clock, 4.3, 0.13, 1.8 + _rand.NextDouble() * 2.4);
        var centerX = width / 2 + shiftA * 0.6;
        var middle = height / 2;
        var mainTop = middle - _main.DesiredSize.Height / 2;
        var chroma = 1 + _rand.NextDouble() * 2.2;

        // 红/青色散重影
        Place(_ghostRed, centerX + chroma + shiftA - _ghostRed.DesiredSize.Width / 2, mainTop + 0.4 + shiftB * 0.3);
        _ghostRed.Opacity = 0.55;
        Place(_ghostCyan, centerX - chroma - shiftB - _ghostCyan.DesiredSize.Width / 2, mainTop - 0.4 - shiftA * 0.3);
        _ghostCyan.Opacity = 0.55;

        // 主体 + 随机辉光 + 6.5 秒亮度跳动（不再逐帧改 BlurRadius，避免每帧重算阴影）
        Place(_main, centerX - _main.DesiredSize.Width / 2, mainTop);
        _main.Opacity = flicker ? 0.55 : 1;

        // 横向切片错位（1~3 条，厚度 1~14px、位移 ±14px，随机触发）
        var slices = 1 + _rand.Next(3);
        for (var i = 0; i < _slices.Count; i++)
        {
            var box = _slices[i];
            if (i >= slices || _rand.NextDouble() > 0.42)
            {
                box.Visibility = Visibility.Collapsed;
                continue;
            }
            var top = _rand.NextDouble() * height;
            var band = 1 + _rand.NextDouble() * 13;
            var dx = (_rand.NextDouble() * 2 - 1) * 14;
            var boxW = Math.Max(10, _main.DesiredSize.Width);
            box.Width = boxW;
            box.Height = band;
            box.Visibility = Visibility.Visible;
            // 内部文本负偏移露出对应横条，整个窗口相对文字中心横向错位 dx
            _sliceTexts[i].Margin = new Thickness((boxW - _sliceTexts[i].DesiredSize.Width) / 2, mainTop - top, 0, 0);
            Canvas.SetLeft(box, centerX - boxW / 2 + dx);
            Canvas.SetTop(box, top);
        }

        // 扫描噪点：随机位置、宽高
        var specks = 4 + _rand.Next(14);
        for (var i = 0; i < _specks.Count; i++)
        {
            if (i >= specks) { _specks[i].Width = 0; continue; }
            _specks[i].Width = 4 + _rand.NextDouble() * 56;
            _specks[i].Height = 1 + _rand.NextDouble() * 5;
            Canvas.SetLeft(_specks[i], _rand.NextDouble() * width);
            Canvas.SetTop(_specks[i], _rand.NextDouble() * height);
        }
    }

    private static void Place(UIElement el, double left, double top)
    {
        Canvas.SetLeft(el, left);
        Canvas.SetTop(el, top);
    }
}
//End By leewheel
