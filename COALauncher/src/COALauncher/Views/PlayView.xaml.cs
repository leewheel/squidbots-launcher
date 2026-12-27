//By leewheel 20261224 游戏首页：原版 serverhome.js 的免费声明 canvas 故障特效（文案运行时 base64 解码生成而非固定 XAML 文本）。
//By leewheel 20261227 重构为「事件驱动的信号失锁」模型：平静期完全静止无重影，每隔数秒偶发一次短爆发，
// 爆发内模拟 失锁→水平撕裂→回锁 三个阶段，色散跟随主题强调色，资源占用低于原先的常驻抖动。
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace COALauncher.Views;

public partial class PlayView : UserControl
{
    private const string FreeNoticeB64 = "5pys5qih5ouf5Zmo5a6M5YWo5YWN6LS577yM6Iqx6ZKx6LSt5Lmw55qE6YO95piv5YK76YC8IeWAkuWNlueLl+WkqeWkqei4qeeLl+Wxju+8gQ==";
    private const string FreeMetaB64 = "5Y+q5pyJ55So54ix5Y+R55S155qE5Y+v5Lul6L+Z5qC36K+0CumYtOmYs+aAquawlOaKiueUqOeIseWPkeeUtQrnkIbmiYDlvZPnhLbnmoTkurrmsqHotYTmoLw=";

    // 事件驱动定时器：平静期单次长间隔等待（不空转），爆发期切到 45ms 连续跑 6~9 帧。
    // 平均约 1.5 帧/秒，低于旧版 5fps 常驻全量重绘；窗口失活/最小化彻底停摆并复位干净画面。
    private readonly DispatcherTimer _fxTimer = new() { Interval = TimeSpan.FromMilliseconds(3800) };
    private readonly Random _rand = new();
    private readonly string _slogan;
    private TextBlock _main, _ghostWarm, _ghostAccent;
    private Rectangle _scanLine;
    private readonly List<Border> _slices = new();
    private readonly List<TextBlock> _sliceTexts = new();
    private readonly List<Rectangle> _specks = new();

    // 冻结画刷：不参与动画、不逐帧分配；主体与文字层级统一为中性白
    private static readonly SolidColorBrush MainText = Frozen(255, 245, 246, 246);
    private static readonly SolidColorBrush WarmGhost = Frozen(230, 255, 110, 140);
    private static readonly SolidColorBrush SpeckA = Frozen(88, 126, 243, 255);
    private static readonly SolidColorBrush SpeckB = Frozen(60, 255, 60, 120);
    private static readonly SolidColorBrush ScanHighlight = Frozen(110, 245, 246, 246);

    private double _fontSize = 18;
    private int _burstFramesLeft;
    private int _burstTotalFrames;

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public PlayView()
    {
        InitializeComponent();
        _slogan = DecodeUtf8(FreeNoticeB64);
        FreeMetaText.Text = string.Join("\n", DecodeUtf8(FreeMetaB64).Split('\n'));
        FreeMetaText.SizeChanged += (_, _) => FitFreeMetaFont();
        BuildFreeStage();
        _fxTimer.Tick += FxTimer_Tick;
        //By leewheel 20261226 修复切 TAB 导致整机卡死：首页在 MainWindow 里只切 Visibility，不会触发 Unloaded，
        // 旧代码的 20fps 故障文字定时器与 Forever 扫光/辉光动画切走后照跑，隐藏页面仍持续重绘特效（实测空转 23%~45% 单核 + GPU），
        // 切到带 WebView2 的页面时把桌面合成一起拖死。现在统一按 IsVisible 起停定时器与动画，离开首页彻底停。
        IsVisibleChanged += (_, _) => SyncEffects();
        Loaded += (_, _) =>
        {
            SyncEffects();
            var win = Window.GetWindow(this);
            if (win != null)
            {
                win.Activated += (_, _) => SyncEffects();
                win.Deactivated += (_, _) => SyncEffects();
                win.StateChanged += (_, _) => SyncEffects();
            }
        };
        Unloaded += (_, _) => SyncEffects();
    }

    private Storyboard _freeBoard;
    private bool _fxActive;

    private void EnsureFreeBoard()
    {
        if (_freeBoard != null) return;
        _freeBoard = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        // 仅保留 RenderTransform 扫光（合成层位移，GPU 友好）；去掉 Opacity 呼吸动画，避免每帧重绘整块横幅
        var scan = new DoubleAnimation { From = -220, To = 1400, Duration = TimeSpan.FromSeconds(4.8) };
        Storyboard.SetTarget(scan, ScanBar);
        Storyboard.SetTargetProperty(scan, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
        _freeBoard.Children.Add(scan);
    }

    private void SyncEffects()
    {
        var win = Window.GetWindow(this);
        var on = IsLoaded && IsVisible && win != null && win.IsActive && win.WindowState != WindowState.Minimized;
        if (on && !_fxActive)
        {
            _fxActive = true;
            EnsureFreeBoard();
            _freeBoard.Begin(this, true);
            // 首次爆发稍快出现（1.2~3.0s），之后按 3.8~7.6s 随机间隔
            _fxTimer.Interval = TimeSpan.FromMilliseconds(1200 + _rand.Next(1800));
            _fxTimer.Start();
        }
        else if (!on && _fxActive)
        {
            _fxActive = false;
            _fxTimer.Stop();
            _freeBoard?.Stop(this);
            _burstFramesLeft = 0;
            ClearGlitch();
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
        const double limitH = 52;
        double fontSize = 12;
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
        while (fontSize > 9.5 && (MeasureMax(fontSize) > limitW || 3 * Math.Ceiling(fontSize * 1.32) > limitH))
            fontSize -= 0.5;
        FreeMetaText.FontSize = fontSize;
        FreeMetaText.LineHeight = Math.Ceiling(fontSize * 1.32);
    }
    //End By leewheel

    private TextBlock MakeSloganBlock(SolidColorBrush brush)
    {
        var tb = new TextBlock
        {
            Text = _slogan,
            FontFamily = YaHei,
            FontWeight = FontWeights.Bold,
            FontSize = _fontSize,
            Foreground = brush,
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

        // 一层暖色散 + 一层主题强调色散：后者用 DynamicResource 跟随主题切换，不写死青蓝
        _ghostWarm = MakeSloganBlock(WarmGhost);
        _ghostAccent = MakeSloganBlock(MainText);
        _ghostAccent.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _main = MakeSloganBlock(MainText);
        _ghostWarm.Opacity = 0;
        _ghostAccent.Opacity = 0;
        FreeCanvas.Children.Add(_ghostWarm);
        FreeCanvas.Children.Add(_ghostAccent);
        FreeCanvas.Children.Add(_main);

        // 预创建 3 个横向撕裂窗口：背景绑定横幅底色，遮住原位文字后再画错位副本，形成真正的「切断错位」
        for (var i = 0; i < 3; i++)
        {
            var inner = MakeSloganBlock(MainText);
            inner.HorizontalAlignment = HorizontalAlignment.Left;
            inner.VerticalAlignment = VerticalAlignment.Top;
            var clip = new Border
            {
                Child = inner,
                ClipToBounds = true,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            clip.SetResourceReference(Border.BackgroundProperty, "BannerBg");
            _slices.Add(clip);
            _sliceTexts.Add(inner);
            FreeCanvas.Children.Add(clip);
        }

        // 细短水平扫描噪点（1px 高，不是大块雪花）
        for (var i = 0; i < 8; i++)
        {
            var r = new Rectangle
            {
                Fill = i % 2 == 0 ? SpeckA : SpeckB,
                IsHitTestVisible = false,
                Height = 1,
            };
            _specks.Add(r);
            FreeCanvas.Children.Add(r);
        }

        // 单条同步亮线：信号失锁时掠过的一细条高亮
        _scanLine = new Rectangle
        {
            Fill = ScanHighlight,
            Height = 1,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        FreeCanvas.Children.Add(_scanLine);
        RefreshFreeFontSize();
    }

    private void FreeCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshFreeFontSize();

    private void RefreshFreeFontSize()
    {
        var width = FreeCanvas.ActualWidth;
        if (width < 80) width = 560;
        var limit = width - 28;
        _fontSize = Math.Max(15, Math.Round(44 * 0.42));
        _main.FontSize = _fontSize;
        _main.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        if (_main.DesiredSize.Width > limit)
            _fontSize = Math.Max(11, Math.Floor(_fontSize * (limit / _main.DesiredSize.Width)));
        foreach (var tb in new[] { _main, _ghostWarm, _ghostAccent })
        {
            tb.FontSize = _fontSize;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        foreach (var tb in _sliceTexts)
        {
            tb.FontSize = _fontSize;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        if (_burstFramesLeft == 0) ClearGlitch();
    }

    private void FxTimer_Tick(object sender, EventArgs e)
    {
        if (_burstFramesLeft > 0)
        {
            _burstFramesLeft--;
            if (_burstFramesLeft <= 0)
            {
                // 回锁：清掉全部特效，恢复完全干净的静止画面，并安排下一次随机间隔
                ClearGlitch();
                _fxTimer.Interval = TimeSpan.FromMilliseconds(3800 + _rand.Next(3800));
            }
            else
            {
                PaintFreeNotice(_burstTotalFrames - _burstFramesLeft, _burstTotalFrames);
            }
        }
        else
        {
            // 失锁起始：6~9 帧 × 45ms ≈ 270~405ms，模拟一次短促的信号干扰
            _burstTotalFrames = 6 + _rand.Next(4);
            _burstFramesLeft = _burstTotalFrames - 1;
            _fxTimer.Interval = TimeSpan.FromMilliseconds(45);
            PaintFreeNotice(0, _burstTotalFrames);
        }
    }

    private void PaintFreeNotice(int frame, int total)
    {
        if (FreeCanvas == null || FreeCanvas.ActualWidth < 40) return;
        var width = FreeCanvas.ActualWidth;
        const double height = 44;
        // 包络：起手快速爬升、中段最强、末段回锁衰减
        var t = frame / (double)Math.Max(1, total - 1);
        var env = Math.Sin(Math.PI * (0.12 + 0.88 * t)) * (1.0 - 0.15 * t);
        env = Math.Max(0.12, Math.Min(1, env));

        var centerX = width / 2;
        var mainTop = height / 2 - _main.DesiredSize.Height / 2;
        var textW = Math.Max(10, _main.DesiredSize.Width);
        var shiftX = (_rand.NextDouble() * 2 - 1) * 2.6 * env;

        // 色散只在爆发期出现，峰值约 0.34 透明度、偏移 0.8~2.6px（不再常驻 55% 霓虹双影）
        var chroma = (0.8 + _rand.NextDouble() * 1.8) * env;
        _ghostWarm.Opacity = 0.34 * env;
        _ghostAccent.Opacity = 0.34 * env;
        Place(_ghostWarm, centerX + chroma + shiftX - _ghostWarm.DesiredSize.Width / 2, mainTop);
        Place(_ghostAccent, centerX - chroma + shiftX - _ghostAccent.DesiredSize.Width / 2, mainTop);

        // 主体：随同步轻微水平抖动，回锁末帧一次短促亮度波动
        Place(_main, centerX + shiftX - textW / 2, mainTop);
        _main.Opacity = t > 0.82 ? 0.78 + _rand.NextDouble() * 0.22 : 1;

        // 水平撕裂带：1~3 条，厚度 2~6.5px，位移 ±5~12px；先用底色遮住原位文字再错位
        var sliceCount = env > 0.55 ? 1 + _rand.Next(3) : (_rand.NextDouble() > 0.5 ? 1 : 0);
        var boxW = Math.Min(width, textW + 36);
        for (var i = 0; i < _slices.Count; i++)
        {
            var box = _slices[i];
            if (i >= sliceCount)
            {
                box.Visibility = Visibility.Collapsed;
                continue;
            }
            var top = Math.Max(0, Math.Min(height - 3, mainTop + _rand.NextDouble() * _main.DesiredSize.Height));
            var band = 2 + _rand.NextDouble() * 4.5;
            var dx = (_rand.NextDouble() * 2 - 1) * (5 + _rand.NextDouble() * 7) * env;
            box.Width = boxW;
            box.Height = band;
            box.Visibility = Visibility.Visible;
            // 内部文本负偏移露出对应横条，整个窗口相对文字中心横向错位 dx
            _sliceTexts[i].Margin = new Thickness((boxW - _sliceTexts[i].DesiredSize.Width) / 2, mainTop - top, 0, 0);
            Canvas.SetLeft(box, centerX + shiftX - boxW / 2 + dx);
            Canvas.SetTop(box, top);
        }

        // 细短水平扫描噪点：2~5 条，只落在文字所在区域
        var specks = 2 + _rand.Next(4);
        for (var i = 0; i < _specks.Count; i++)
        {
            if (i >= specks) { _specks[i].Width = 0; continue; }
            _specks[i].Width = 8 + _rand.NextDouble() * 30;
            _specks[i].Opacity = (0.22 + _rand.NextDouble() * 0.28) * env;
            Canvas.SetLeft(_specks[i], centerX - textW / 2 + _rand.NextDouble() * textW);
            Canvas.SetTop(_specks[i], Math.Max(0, Math.Min(height - 1, mainTop + _rand.NextDouble() * _main.DesiredSize.Height)));
        }

        // 单条同步亮线
        _scanLine.Width = 36 + _rand.NextDouble() * Math.Max(20, textW * 0.35);
        _scanLine.Opacity = 0.28 * env;
        Canvas.SetLeft(_scanLine, centerX - textW / 2 + _rand.NextDouble() * Math.Max(1, textW - _scanLine.Width));
        Canvas.SetTop(_scanLine, Math.Max(0, Math.Min(height - 1, mainTop + _rand.NextDouble() * _main.DesiredSize.Height)));
    }

    /// <summary>复位到完全干净的静止画面（平静期与停摆时调用）。</summary>
    private void ClearGlitch()
    {
        if (FreeCanvas == null || _main == null) return;
        var centerX = FreeCanvas.ActualWidth / 2;
        var mainTop = 44 / 2 - _main.DesiredSize.Height / 2;
        Place(_main, centerX - _main.DesiredSize.Width / 2, mainTop);
        _main.Opacity = 1;
        _ghostWarm.Opacity = 0;
        _ghostAccent.Opacity = 0;
        foreach (var s in _slices) s.Visibility = Visibility.Collapsed;
        foreach (var p in _specks) p.Width = 0;
        _scanLine.Opacity = 0;
    }

    private static void Place(UIElement el, double left, double top)
    {
        Canvas.SetLeft(el, left);
        Canvas.SetTop(el, top);
    }
}
//End By leewheel
