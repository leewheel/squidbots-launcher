//By leewheel 20261224 游戏首页：原版 serverhome.js 的免费声明 canvas 故障特效（文案运行时 base64 解码生成而非固定 XAML 文本）。
//By leewheel 20261227 重构为「频度/幅度双随机的信号失锁」模型：已取消底部滚动光线；
// 干扰间隔随机且上限 <2s（必发一次），幅度从轻微抖动到整行文字完全撕裂成噪点随机变化。
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace COALauncher.Views;

public partial class PlayView : UserControl
{
    private const string FreeNoticeB64 = "5pys5qih5ouf5Zmo5a6M5YWo5YWN6LS577yM6Iqx6ZKx6LSt5Lmw55qE6YO95piv5YK76YC8IeWAkuWNlueLl+WkqeWkqei4qeeLl+Wxju+8gQ==";
    private const string FreeMetaB64 = "5Y+q5pyJ55So54ix5Y+R55S155qE5Y+v5Lul6L+Z5qC36K+0CumYtOmYs+aAquawlOaKiueUqOeIseWPkeeUtQrnkIbmiYDlvZPnhLbnmoTkurrmsqHotYTmoLw=";

    // 预分配上限（最高幅度时铺满整个文字区域；画刷全部冻结共享，仅 Canvas 位置/尺寸赋值，无布局重排）
    private const int MaxSlices = 24;
    private const int MaxSpecks = 64;
    private const double StageHeight = 44;

    // 单次长间隔等待（平静期不空转），爆发期切到 34~59ms 连续跑 4~13 帧。
    // 间隔 350~1949ms 严格 <2s，保证最多 2 秒必定出现一次干扰；窗口失活/最小化彻底停摆并复位干净画面。
    private readonly DispatcherTimer _fxTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly Random _rand = new();
    private readonly string _slogan;
    private TextBlock _main, _ghostWarm, _ghostAccent;
    private readonly List<Border> _slices = new();
    private readonly List<TextBlock> _sliceTexts = new();
    private readonly List<Rectangle> _specks = new();

    private static readonly SolidColorBrush MainText = Frozen(255, 245, 246, 246);
    private static readonly SolidColorBrush WarmGhost = Frozen(230, 255, 110, 140);
    private static readonly SolidColorBrush SpeckA = Frozen(88, 126, 243, 255);
    private static readonly SolidColorBrush SpeckB = Frozen(60, 255, 60, 120);
    private static readonly SolidColorBrush SpeckC = Frozen(110, 245, 246, 246);

    private double _fontSize = 18;
    private int _burstFramesLeft;
    private int _burstTotalFrames;
    private double _burstIntensity;
    private bool _fxActive;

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
        // 隐藏页面仍持续重绘特效会拖死桌面合成。现在统一按 IsVisible 起停定时器，离开首页彻底停。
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

    private void SyncEffects()
    {
        var win = Window.GetWindow(this);
        var on = IsLoaded && IsVisible && win != null && win.IsActive && win.WindowState != WindowState.Minimized;
        if (on && !_fxActive)
        {
            _fxActive = true;
            // 首次干扰 0.25~1.0s 内出现，之后按 <2s 随机间隔
            _fxTimer.Interval = TimeSpan.FromMilliseconds(250 + _rand.Next(750));
            _fxTimer.Start();
        }
        else if (!on && _fxActive)
        {
            _fxActive = false;
            _fxTimer.Stop();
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

        // 预创建 24 个撕裂窗口：背景绑定横幅底色，遮住原位文字后再画错位副本，形成真正的「切断错位」
        for (var i = 0; i < MaxSlices; i++)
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

        // 预创建 64 条水平扫描噪点（1~3px 高，最高幅度时密集铺满文字带）
        var colors = new[] { SpeckA, SpeckB, SpeckC };
        for (var i = 0; i < MaxSpecks; i++)
        {
            var r = new Rectangle
            {
                Fill = colors[i % colors.Length],
                IsHitTestVisible = false,
                Height = 1,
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
                // 回锁：复位干净画面，安排下一次干扰（350~1949ms，严格 <2s）
                ClearGlitch();
                _fxTimer.Interval = TimeSpan.FromMilliseconds(350 + _rand.Next(1600));
            }
            else
            {
                PaintFreeNotice(_burstTotalFrames - _burstFramesLeft, _burstTotalFrames, _burstIntensity);
            }
        }
        else
        {
            // 每次干扰的幅度、持续帧数、帧节奏全部随机
            _burstIntensity = 0.22 + _rand.NextDouble() * 0.78;
            _burstTotalFrames = 4 + _rand.Next(10);
            _burstFramesLeft = _burstTotalFrames - 1;
            _fxTimer.Interval = TimeSpan.FromMilliseconds(34 + _rand.Next(26));
            PaintFreeNotice(0, _burstTotalFrames, _burstIntensity);
        }
    }

    private void PaintFreeNotice(int frame, int total, double intensity)
    {
        if (FreeCanvas == null || FreeCanvas.ActualWidth < 40) return;
        var width = FreeCanvas.ActualWidth;
        var centerX = width / 2;
        var textH = Math.Max(12, _main.DesiredSize.Height);
        var mainTop = StageHeight / 2 - textH / 2;
        var textW = Math.Max(10, _main.DesiredSize.Width);

        // 包络：起手爬升、中段最强、末段回锁衰减；amp 为本次实际干扰强度
        var t = frame / (double)Math.Max(1, total - 1);
        var env = Math.Sin(Math.PI * (0.12 + 0.88 * t)) * (1.0 - 0.15 * t);
        env = Math.Max(0.12, Math.Min(1, env));
        var amp = intensity * env;
        var fullTear = amp > 0.68; // 最高幅度：整块文字区域全部撕裂成噪点

        var shiftX = (_rand.NextDouble() * 2 - 1) * (2 + 7 * amp);
        var chroma = (0.8 + _rand.NextDouble() * 2.6) * (0.35 + amp);

        // 色散随幅度增强；极强时几乎吞没主体
        _ghostWarm.Opacity = Math.Min(0.72, 0.18 + 0.5 * amp);
        _ghostAccent.Opacity = Math.Min(0.72, 0.18 + 0.5 * amp);
        Place(_ghostWarm, centerX + chroma + shiftX - _ghostWarm.DesiredSize.Width / 2, mainTop);
        Place(_ghostAccent, centerX - chroma + shiftX - _ghostAccent.DesiredSize.Width / 2, mainTop);

        // 主体：强撕裂时淡出，让位给布满整行的错位条与噪点
        Place(_main, centerX + shiftX - textW / 2, mainTop);
        _main.Opacity = fullTear
            ? Math.Max(0.04, (1 - amp) * 0.35)
            : (t > 0.82 ? 0.78 + _rand.NextDouble() * 0.22 : 1);

        // 水平撕裂带：最高幅度时按行均匀铺满整个文字高度，不留空隙；低幅度时随机稀疏分布
        var sliceCount = fullTear
            ? 14 + _rand.Next(MaxSlices - 13)
            : 1 + (int)(amp * 6) + _rand.Next(2);
        var boxW = Math.Min(width, textW + 84);
        for (var i = 0; i < _slices.Count; i++)
        {
            var box = _slices[i];
            if (i >= sliceCount)
            {
                box.Visibility = Visibility.Collapsed;
                continue;
            }
            var band = fullTear ? 2 + _rand.NextDouble() * 5 : 2 + _rand.NextDouble() * 4.5;
            var top = fullTear
                ? mainTop + (i / (double)sliceCount) * textH + (_rand.NextDouble() - 0.5) * 2
                : mainTop + _rand.NextDouble() * textH;
            top = Math.Max(0, Math.Min(StageHeight - 2, top));
            var dx = (_rand.NextDouble() * 2 - 1) * (5 + _rand.NextDouble() * (fullTear ? 34 : 16)) * (0.4 + amp);
            box.Width = boxW;
            box.Height = band;
            box.Visibility = Visibility.Visible;
            _sliceTexts[i].Opacity = fullTear ? 0.4 + _rand.NextDouble() * 0.6 : 1;
            // 内部文本负偏移露出对应横条，整个窗口相对文字中心横向错位 dx
            _sliceTexts[i].Margin = new Thickness((boxW - _sliceTexts[i].DesiredSize.Width) / 2, mainTop - top, 0, 0);
            Canvas.SetLeft(box, centerX + shiftX - boxW / 2 + dx);
            Canvas.SetTop(box, top);
        }

        // 水平噪点：最高幅度时 36~64 条密集铺满整个文字带，低幅度时仅零星几条
        var specks = fullTear ? 36 + _rand.Next(MaxSpecks - 35) : 2 + (int)(amp * 18);
        var noiseSpan = textW + (fullTear ? 48 : 0);
        for (var i = 0; i < _specks.Count; i++)
        {
            if (i >= specks) { _specks[i].Width = 0; continue; }
            _specks[i].Width = fullTear ? 6 + _rand.NextDouble() * 70 : 6 + _rand.NextDouble() * 32;
            _specks[i].Height = fullTear ? 1 + _rand.NextDouble() * 2.5 : 1;
            _specks[i].Opacity = (0.22 + _rand.NextDouble() * 0.48) * (0.4 + amp);
            Canvas.SetLeft(_specks[i], centerX - noiseSpan / 2 + _rand.NextDouble() * noiseSpan);
            Canvas.SetTop(_specks[i], Math.Max(0, Math.Min(StageHeight - 3, mainTop + _rand.NextDouble() * textH)));
        }
    }

    /// <summary>复位到完全干净的静止画面（平静期与停摆时调用）。</summary>
    private void ClearGlitch()
    {
        if (FreeCanvas == null || _main == null) return;
        var centerX = FreeCanvas.ActualWidth / 2;
        var mainTop = StageHeight / 2 - _main.DesiredSize.Height / 2;
        Place(_main, centerX - _main.DesiredSize.Width / 2, mainTop);
        _main.Opacity = 1;
        _ghostWarm.Opacity = 0;
        _ghostAccent.Opacity = 0;
        foreach (var s in _slices) s.Visibility = Visibility.Collapsed;
        foreach (var p in _specks) p.Width = 0;
    }

    private static void Place(UIElement el, double left, double top)
    {
        Canvas.SetLeft(el, left);
        Canvas.SetTop(el, top);
    }
}
//End By leewheel
