//By leewheel 20261226 界面主题色服务：12 套预设配色（默认「科幻青」严格等于原配色），支持固定 / 随机 / 依次循环三种模式，点选立即热切换并写入 launcher-settings.json。
// 原理：WPF 密封 Style 时会冻结其中的共享画刷，因此热换肤走「在 SciFi.xaml 所在字典里替换画刷/渐变实例 + 各样式与页面使用 {DynamicResource} 引用」，
// 所有引用处随 DynamicResource 资源变更通知立即刷新，无需重启启动器（未冻结的实例兼容原地改色）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace COALauncher.Services;

public sealed class ThemePalette
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Desc { get; init; } = "";

    public string Accent { get; init; } = "";
    public string AccentDim { get; init; } = "";
    public string Line { get; init; } = "";
    public string LineSoft { get; init; } = "";
    public string AccentGradTop { get; init; } = "";
    public string AccentGradBottom { get; init; } = "";

    public string CtaTop { get; init; } = "";
    public string CtaBottom { get; init; } = "";
    public string CtaHoverTop { get; init; } = "";
    public string CtaHoverBottom { get; init; } = "";
    public string CtaPressedTop { get; init; } = "";
    public string CtaPressedBottom { get; init; } = "";
    public string CtaBorder { get; init; } = "";
    public string CtaInk { get; init; } = "";

    public string BgDeep { get; init; } = "";
    public string BgBase { get; init; } = "";
    public string WindowMid { get; init; } = "";
    public string WindowBottom { get; init; } = "";
    public string Panel { get; init; } = "";
    public string PanelAlt { get; init; } = "";
    public string PanelGradTop { get; init; } = "";
    public string PanelGradBottom { get; init; } = "";
    public string HeaderBg { get; init; } = "";
    public string NavBarBg { get; init; } = "";

    public string CardGradTop { get; init; } = "";
    public string CardGradBottom { get; init; } = "";
    public string CardBorder { get; init; } = "";
    public string SubBorder { get; init; } = "";
    public string StatBg { get; init; } = "";
    public string StripBg { get; init; } = "";
    public string StripBorder { get; init; } = "";
    public string ChipBg { get; init; } = "";

    public string BtnBg { get; init; } = "";
    public string BtnBorder { get; init; } = "";
    public string BtnHoverBg { get; init; } = "";
    public string BtnPressedBg { get; init; } = "";

    public string BtnSolidFg { get; init; } = "";
    public string BtnSolidBg { get; init; } = "";
    public string BtnSolidBorder { get; init; } = "";
    public string BtnSolidHoverBg { get; init; } = "";

    public string InputBg { get; init; } = "";
    public string ComboHighlightBg { get; init; } = "";
    public string QuickCardBg { get; init; } = "";
    public string AccentIconBg { get; init; } = "";
    public string RowHoverBg { get; init; } = "";

    public string Text { get; init; } = "";
    public string Muted { get; init; } = "";
    public string MonoFg { get; init; } = "";

    // 半透明强调色叠层（选中底、开关轨道、文本选区等）
    public string AccentSoft { get; init; } = "";
    public string AccentHoverBg { get; init; } = "";
    public string AccentSelectedBg { get; init; } = "";
    public string RowSelectedBg { get; init; } = "";
    public string RowSelectedBorder { get; init; } = "";
    public string AccentTrack { get; init; } = "";
    public string AccentSelection { get; init; } = "";

    // ===== 语义派生令牌：由 12 套主题的基础色确定性派生，彻底消除 XAML 里的硬编码青蓝/低对比文字 =====
    // 文本层级借鉴 WPF-UI（Fluent 2）：Primary/Secondary/Tertiary 用「中性白 + 与主题底色轻微调和」，
    // 不用带色相的 Muted 承托正文，保证 12 套主题下文字干净统一，只由 Accent 承担色彩点缀。
    public string TextPrimary { get; private set; } = "";
    public string TextSecondary { get; private set; } = "";
    public string TextTertiary { get; private set; } = "";
    public string TextBright { get; private set; } = "";
    public string TextSoft { get; private set; } = "";
    public string TextDim { get; private set; } = "";
    public string AccentText { get; private set; } = "";
    public string SurfaceDeep { get; private set; } = "";
    public string SurfaceAlt { get; private set; } = "";
    public string SurfaceHover { get; private set; } = "";
    public string SurfacePressed { get; private set; } = "";
    public string StrokeSoft { get; private set; } = "";
    public string StrokeStrong { get; private set; } = "";
    public string StripNoticeBg { get; private set; } = "";
    public string BusyBg { get; private set; } = "";
    public string ToastBg { get; private set; } = "";
    public string StatusBg { get; private set; } = "";
    public string MaskBg { get; private set; } = "";
    public string BannerBg { get; private set; } = "";
    public string BannerGlow { get; private set; } = "";
    public string BannerGlowMid { get; private set; } = "";
    public string BannerBorder { get; private set; } = "";
    public string BannerTagBorder { get; private set; } = "";
    public string NavPillBg { get; private set; } = "";
    public string NavPillHoverBg { get; private set; } = "";
    public string NavPillBorder { get; private set; } = "";
    public string ToolTileBg { get; private set; } = "";
    public string ToolTileFg { get; private set; } = "";
    public string ToolTileIcon { get; private set; } = "";
    public string ToolTileBorder { get; private set; } = "";
    public string LinkBtnFg { get; private set; } = "";
    public string RowBtnBg { get; private set; } = "";
    public string RowBtnBorder { get; private set; } = "";
    public string SwitchTrackOff { get; private set; } = "";
    public string SwitchKnobOff { get; private set; } = "";
    public string ScrollThumb { get; private set; } = "";
    public string ProgressTrack { get; private set; } = "";
    public string ChipToggleBg { get; private set; } = "";
    public string ChipToggleBorder { get; private set; } = "";
    public string ChipToggleHoverBorder { get; private set; } = "";
    public string ChipItemBg { get; private set; } = "";
    public string PopupBg { get; private set; } = "";
    public string TooltipBg { get; private set; } = "";
    public string CheckboxBg { get; private set; } = "";
    // 语义状态色：跨主题含义固定，但底色/边框与当前主题融合，绝不出现蓝底配暖金主题的割裂感
    public string OkText { get; private set; } = "";
    public string WarnText { get; private set; } = "";
    public string BadText { get; private set; } = "";
    public string WarnPanelBg { get; private set; } = "";
    public string WarnPanelBorder { get; private set; } = "";
    public string ErrorBg { get; private set; } = "";
    public string ErrorBorder { get; private set; } = "";
    public string DangerBg { get; private set; } = "";
    public string DangerBorder { get; private set; } = "";
    public string DangerText { get; private set; } = "";
    public string DangerGradTop { get; private set; } = "";
    public string DangerGradBottom { get; private set; } = "";
    public string DangerGradHoverTop { get; private set; } = "";
    public string DangerGradHoverBottom { get; private set; } = "";

    /// <summary>根据主题基础色派生全部语义令牌，并对次级文字做 WCAG 对比度兜底。</summary>
    internal void Derive()
    {
        // Fluent 2 文本层级：中性白叠加，避免紫/蓝/灰主题下正文发色、发灰
        TextPrimary = Mix(Panel, "#FFFFFFFF", 0.96);
        TextSecondary = Mix(Panel, "#FFFFFFFF", 0.80);
        TextTertiary = Mix(Panel, "#FFFFFFFF", 0.64);
        for (int i = 0; i < 12 && Contrast(TextTertiary, Panel) < 6.0; i++)
            TextTertiary = Mix(TextTertiary, "#FFFFFFFF", 0.10);

        TextBright = TextPrimary;
        TextSoft = TextSecondary;
        TextDim = TextTertiary;
        AccentText = Mix(Accent, TextPrimary, 0.28);

        SurfaceDeep = Mix(BgDeep, Panel, 0.32);
        SurfaceAlt = Mix(Panel, PanelAlt, 0.45);
        SurfaceHover = Mix(BtnBg, BtnHoverBg, 0.55);
        SurfacePressed = Mix(BgDeep, BtnPressedBg, 0.60);
        StrokeSoft = Mix(LineSoft, PanelAlt, 0.25);
        StrokeStrong = Mix(Line, AccentDim, 0.35);

        StripNoticeBg = Mix(Panel, Accent, 0.09);
        BusyBg = Mix(PanelAlt, BgDeep, 0.22);
        ToastBg = Mix(PanelAlt, BgDeep, 0.25);
        StatusBg = Mix(BgBase, BgDeep, 0.45);
        MaskBg = Mix(BgDeep, "#FF000000", 0.35);
        BannerBg = Mix(BgBase, Panel, 0.35);
        BannerGlow = Mix(BgDeep, Accent, 0.03);
        BannerGlowMid = Tint(Accent, 0x22);
        BannerBorder = Mix(Line, AccentDim, 0.30);
        BannerTagBorder = AccentTrack;

        NavPillBg = Mix(BgDeep, PanelAlt, 0.42);
        NavPillHoverBg = Mix(NavPillBg, Accent, 0.10);
        NavPillBorder = Mix(Line, AccentDim, 0.25);

        ToolTileBg = Mix(Panel, BgDeep, 0.28);
        ToolTileFg = TextSoft;
        ToolTileIcon = Mix(AccentDim, Accent, 0.35);
        ToolTileBorder = LineSoft;
        LinkBtnFg = TextSoft;
        RowBtnBg = Mix(BtnBg, Panel, 0.30);
        RowBtnBorder = Mix(BtnBorder, Line, 0.35);
        // WPF-UI Fluent 2 ToggleSwitch：关闭态用中性白低透明叠层 + 亮灰拇指，开启态由 Accent 接管
        SwitchTrackOff = Mix(Panel, "#FFFFFFFF", 0.10);
        SwitchKnobOff = TextSecondary;
        ScrollThumb = Mix(Line, AccentDim, 0.40);
        ProgressTrack = Mix(InputBg, Line, 0.40);
        ChipToggleBg = Mix(Panel, BgDeep, 0.25);
        ChipToggleBorder = LineSoft;
        ChipToggleHoverBorder = AccentDim;
        ChipItemBg = Tint(Accent, 0x14);
        PopupBg = Mix(Panel, BgDeep, 0.30);
        TooltipBg = Mix(PanelAlt, BgDeep, 0.28);
        CheckboxBg = InputBg;

        // 状态语义色：保证在任意主题底色上都有高对比度
        OkText = "#FFB8F5D2";
        WarnText = "#FFFFD79A";
        BadText = "#FFFFA8B4";
        WarnPanelBg = Tint("#FFFFB84D", 0x18);
        WarnPanelBorder = Tint("#FFFFC870", 0x70);
        ErrorBg = Tint("#FFFF5F7A", 0x16);
        ErrorBorder = Tint("#FFFF5F7A", 0x55);
        DangerBg = Mix(BgDeep, "#FF6E2836", 0.22);
        DangerBorder = Mix(Line, "#FF6E2836", 0.55);
        DangerText = "#FFFFD3DB";
        DangerGradTop = "#FFE05A4F";
        DangerGradBottom = "#FFB33228";
        DangerGradHoverTop = "#FFF06C60";
        DangerGradHoverBottom = "#FFC43E33";
    }

    private static string Mix(string a, string b, double t)
    {
        var ca = ParseColor(a);
        var cb = ParseColor(b);
        byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return $"#{Math.Max(ca.A, cb.A):X2}{Lerp(ca.R, cb.R):X2}{Lerp(ca.G, cb.G):X2}{Lerp(ca.B, cb.B):X2}";
    }

    private static double Luminance(string hex)
    {
        var c = ParseColor(hex);
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // 设置页主题预览小卡片直接绑定的画刷（惰性生成并冻结；注意对象初始化器在构造函数之后才赋值，不能在构造函数里读属性）
    private SolidColorBrush _previewBg, _previewPanel, _previewAccent, _previewCta, _previewBorder;
    public SolidColorBrush PreviewBg => _previewBg ??= FrozenBrush(BgDeep);
    public SolidColorBrush PreviewPanel => _previewPanel ??= FrozenBrush(PanelAlt);
    public SolidColorBrush PreviewAccent => _previewAccent ??= FrozenBrush(Accent);
    public SolidColorBrush PreviewCta => _previewCta ??= FrozenBrush(CtaTop);
    public SolidColorBrush PreviewBorder => _previewBorder ??= FrozenBrush(CardBorder);

    private static SolidColorBrush FrozenBrush(string hex)
    {
        var b = new SolidColorBrush(ParseColor(hex));
        b.Freeze();
        return b;
    }

    public static Color ParseColor(string hex)
    {
        if (ColorConverter.ConvertFromString(hex) is Color c) return c;
        return Colors.White;
    }

    public static string Tint(string accentHex, byte alpha)
    {
        var c = ParseColor(accentHex);
        return $"#{alpha:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}

public sealed class ThemeOption : COALauncher.Core.ObservableObject
{
    public ThemePalette Palette { get; }
    public ThemeOption(ThemePalette palette) { Palette = palette; }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public static class ThemeService
{
    public const string DefaultId = "cyan";
    /// <summary>当前实际生效的配色 ID（自动模式下与固定选色分开，设置页徽标和卡片勾标据此显示）。</summary>
    public static string ActiveId { get; private set; } = DefaultId;
    public const string FixedMode = "fixed";
    public const string RandomMode = "random";
    public const string CycleMode = "cycle";

    // 在 Presets 初始化完成后立即派生全部语义令牌，确保设置页预览与 Apply 都能读到完整色板
    static ThemeService() { foreach (var preset in Presets) preset.Derive(); }

    public static readonly List<ThemePalette> Presets = new()
    {
        // 1. 默认配色：与 SciFi.xaml 原科幻青逐字节一致
        new ThemePalette
        {
            Id = "cyan", Name = "科幻青（默认）", Desc = "深空蓝黑底 + 青蓝荧光",
            Accent = "#FF35E0FF", AccentDim = "#FF1C7E96", Line = "#FF1A4A63", LineSoft = "#FF102F42",
            AccentGradTop = "#FF3FE6FF", AccentGradBottom = "#FF1C9FBE",
            CtaTop = "#FF55ECFF", CtaBottom = "#FF1BAFD2", CtaHoverTop = "#FF7DF3FF", CtaHoverBottom = "#FF25C4E8",
            CtaPressedTop = "#FF32CFEA", CtaPressedBottom = "#FF128CAB", CtaBorder = "#FF9BF6FF", CtaInk = "#FF02141C",
            BgDeep = "#FF04080E", BgBase = "#FF071019", WindowMid = "#FF07131F", WindowBottom = "#FF050C14",
            Panel = "#FF0A1926", PanelAlt = "#FF0D2130", PanelGradTop = "#F20C1F2D", PanelGradBottom = "#F2091825",
            HeaderBg = "#F2091520", NavBarBg = "#F2081420",
            CardGradTop = "#F20E2434", CardGradBottom = "#F20A1A26", CardBorder = "#FF1B4157", SubBorder = "#FF17384B", StatBg = "#CC0C1E2B",
            StripBg = "#E6081826", StripBorder = "#FF153A4E", ChipBg = "#33163446",
            BtnBg = "#FF0E2434", BtnBorder = "#FF20485E", BtnHoverBg = "#FF16405A", BtnPressedBg = "#FF0A1D2A",
            BtnSolidFg = "#FF9FE9FA", BtnSolidBg = "#FF0C2E3D", BtnSolidBorder = "#FF2C7E96", BtnSolidHoverBg = "#FF12414F",
            InputBg = "#FF07131D", ComboHighlightBg = "#FF12384D", QuickCardBg = "#CC0B1B27", AccentIconBg = "#331F4B60", RowHoverBg = "#141E3B4F",
            Text = "#FFDCF2FF", Muted = "#FF7FA3B8", MonoFg = "#FFBFE6F5",
            AccentSoft = "#3322C7E0", AccentHoverBg = "#1A22C7E0", AccentSelectedBg = "#1422C7E0",
            RowSelectedBg = "#2A35E0FF", RowSelectedBorder = "#6635E0FF", AccentTrack = "#5535E0FF", AccentSelection = "#8035E0FF",
        },
        // 2. 琥珀金焰
        new ThemePalette
        {
            Id = "amber", Name = "琥珀金焰", Desc = "暖金琥珀 · 废土古铜",
            Accent = "#FFFFB84D", AccentDim = "#FFB37426", Line = "#FF5A411C", LineSoft = "#FF332610",
            AccentGradTop = "#FFFFC966", AccentGradBottom = "#FFD18A24",
            CtaTop = "#FFFFD277", CtaBottom = "#FFE59826", CtaHoverTop = "#FFFFE09C", CtaHoverBottom = "#FFF2AA36",
            CtaPressedTop = "#FFEBB34D", CtaPressedBottom = "#FFC97D18", CtaBorder = "#FFFFE6B3", CtaInk = "#FF1E1203",
            BgDeep = "#FF0B0805", BgBase = "#FF120D08", WindowMid = "#FF161008", WindowBottom = "#FF0D0905",
            Panel = "#FF19130C", PanelAlt = "#FF221A10", PanelGradTop = "#F2241B10", PanelGradBottom = "#F217120B",
            HeaderBg = "#F2140E08", NavBarBg = "#F2110C07",
            CardGradTop = "#F2241B11", CardGradBottom = "#F218120B", CardBorder = "#FF47331B", SubBorder = "#FF3A2B17", StatBg = "#CC1E160D",
            StripBg = "#E61B140C", StripBorder = "#FF382815", ChipBg = "#33C8922E",
            BtnBg = "#FF231A10", BtnBorder = "#FF5A3F1E", BtnHoverBg = "#FF382714", BtnPressedBg = "#FF1A120A",
            BtnSolidFg = "#FFFFD88A", BtnSolidBg = "#FF2B1F10", BtnSolidBorder = "#FF7A5628", BtnSolidHoverBg = "#FF3B2B16",
            InputBg = "#FF130E08", ComboHighlightBg = "#FF3B2A14", QuickCardBg = "#CC1A140C", AccentIconBg = "#334C361A", RowHoverBg = "#182B1F11",
            Text = "#FFFFF3E0", Muted = "#FFB8A488", MonoFg = "#FFFFDFA8",
            AccentSoft = "#33FFB84D", AccentHoverBg = "#1FFFB84D", AccentSelectedBg = "#19FFB84D",
            RowSelectedBg = "#2EFFB84D", RowSelectedBorder = "#6BFFB84D", AccentTrack = "#59FFB84D", AccentSelection = "#80FFB84D",
        },
        // 3. 星辉紫晶
        new ThemePalette
        {
            Id = "violet", Name = "星辉紫晶", Desc = "霓虹电光紫 · 赛博暗夜",
            Accent = "#FFB78CFF", AccentDim = "#FF7652C4", Line = "#FF3D2B6B", LineSoft = "#FF251A44",
            AccentGradTop = "#FFC59EFF", AccentGradBottom = "#FF8B5CF6",
            CtaTop = "#FFD1B5FF", CtaBottom = "#FF9A6BFA", CtaHoverTop = "#FFE2D2FF", CtaHoverBottom = "#FFAE85FF",
            CtaPressedTop = "#FFB693F5", CtaPressedBottom = "#FF7C4FE0", CtaBorder = "#FFE2D2FF", CtaInk = "#FF1A0B33",
            BgDeep = "#FF07050F", BgBase = "#FF0C0918", WindowMid = "#FF100C22", WindowBottom = "#FF080614",
            Panel = "#FF130F26", PanelAlt = "#FF1B1536", PanelGradTop = "#F21A1433", PanelGradBottom = "#F2120E24",
            HeaderBg = "#F2100C20", NavBarBg = "#F20D0A1B",
            CardGradTop = "#F21B1535", CardGradBottom = "#F2130F27", CardBorder = "#FF362657", SubBorder = "#FF2B1F47", StatBg = "#CC16112C",
            StripBg = "#E6141029", StripBorder = "#FF2C204D", ChipBg = "#33553399",
            BtnBg = "#FF1A1433", BtnBorder = "#FF443070", BtnHoverBg = "#FF2B204E", BtnPressedBg = "#FF130E26",
            BtnSolidFg = "#FFD9C2FF", BtnSolidBg = "#FF221A42", BtnSolidBorder = "#FF5E4199", BtnSolidHoverBg = "#FF302354",
            InputBg = "#FF0D0A1D", ComboHighlightBg = "#FF2F2152", QuickCardBg = "#CC151029", AccentIconBg = "#333B2A66", RowHoverBg = "#1A1D1236",
            Text = "#FFF2ECFF", Muted = "#FFA796C8", MonoFg = "#FFE0D0FF",
            AccentSoft = "#33B78CFF", AccentHoverBg = "#1AB78CFF", AccentSelectedBg = "#16B78CFF",
            RowSelectedBg = "#2EB78CFF", RowSelectedBorder = "#66B78CFF", AccentTrack = "#55B78CFF", AccentSelection = "#80B78CFF",
        },
        // 4. 翡翠绿光
        new ThemePalette
        {
            Id = "emerald", Name = "翡翠绿光", Desc = "深林翡翠 · 荧光生机",
            Accent = "#FF3DF5A6", AccentDim = "#FF1F9C66", Line = "#FF1B5A3D", LineSoft = "#FF103826",
            AccentGradTop = "#FF52F7B4", AccentGradBottom = "#FF1FBA79",
            CtaTop = "#FF6FF7BC", CtaBottom = "#FF2AD188", CtaHoverTop = "#FF95FAD0", CtaHoverBottom = "#FF45E09E",
            CtaPressedTop = "#FF4AD99B", CtaPressedBottom = "#FF1AA667", CtaBorder = "#FFB8FFE0", CtaInk = "#FF032014",
            BgDeep = "#FF030B07", BgBase = "#FF07140E", WindowMid = "#FF081912", WindowBottom = "#FF040E09",
            Panel = "#FF0B1D14", PanelAlt = "#FF10271B", PanelGradTop = "#F20E2419", PanelGradBottom = "#F20A1A11",
            HeaderBg = "#F2091A12", NavBarBg = "#F207160F",
            CardGradTop = "#F210271B", CardGradBottom = "#F20C1C13", CardBorder = "#FF1B4A34", SubBorder = "#FF173D2B", StatBg = "#CC0C2116",
            StripBg = "#E6091D13", StripBorder = "#FF184530", ChipBg = "#331D6B47",
            BtnBg = "#FF0F281C", BtnBorder = "#FF21593E", BtnHoverBg = "#FF193D2B", BtnPressedBg = "#FF0A1B12",
            BtnSolidFg = "#FF8EF7C8", BtnSolidBg = "#FF102F21", BtnSolidBorder = "#FF297A53", BtnSolidHoverBg = "#FF18402D",
            InputBg = "#FF07160E", ComboHighlightBg = "#FF164531", QuickCardBg = "#CC0B1F15", AccentIconBg = "#331B543B", RowHoverBg = "#141C3022",
            Text = "#FFE6FFF3", Muted = "#FF7EB39B", MonoFg = "#FFC2F5DC",
            AccentSoft = "#333DF5A6", AccentHoverBg = "#1A3DF5A6", AccentSelectedBg = "#163DF5A6",
            RowSelectedBg = "#2A3DF5A6", RowSelectedBorder = "#663DF5A6", AccentTrack = "#553DF5A6", AccentSelection = "#803DF5A6",
        },
        // 5. 赤焰绯红
        new ThemePalette
        {
            Id = "crimson", Name = "赤焰绯红", Desc = "熔岩绯红 · 战斗热血",
            Accent = "#FFFF6B7A", AccentDim = "#FFB23846", Line = "#FF5C2430", LineSoft = "#FF36141C",
            AccentGradTop = "#FFFF808D", AccentGradBottom = "#FFD63C52",
            CtaTop = "#FFFF96A0", CtaBottom = "#FFE14B62", CtaHoverTop = "#FFFFB3BA", CtaHoverBottom = "#FFF06478",
            CtaPressedTop = "#FFEB7582", CtaPressedBottom = "#FFC7384D", CtaBorder = "#FFFFC2C8", CtaInk = "#FF24060C",
            BgDeep = "#FF0D0406", BgBase = "#FF14070A", WindowMid = "#FF1A090D", WindowBottom = "#FF0F0508",
            Panel = "#FF1C0B10", PanelAlt = "#FF271017", PanelGradTop = "#F2261018", PanelGradBottom = "#F21B0B10",
            HeaderBg = "#F2180A0F", NavBarBg = "#F215080D",
            CardGradTop = "#F2281219", CardGradBottom = "#F21C0C11", CardBorder = "#FF52212C", SubBorder = "#FF421B24", StatBg = "#CC230E15",
            StripBg = "#E61E0C12", StripBorder = "#FF451B26", ChipBg = "#33782A3A",
            BtnBg = "#FF261118", BtnBorder = "#FF662B38", BtnHoverBg = "#FF3B1922", BtnPressedBg = "#FF1B0B11",
            BtnSolidFg = "#FFFFB0B9", BtnSolidBg = "#FF2F141C", BtnSolidBorder = "#FF873645", BtnSolidHoverBg = "#FF431C26",
            InputBg = "#FF16080C", ComboHighlightBg = "#FF461D28", QuickCardBg = "#CC1E0D13", AccentIconBg = "#335E222F", RowHoverBg = "#1A2B1218",
            Text = "#FFFFEBEE", Muted = "#FFC08F98", MonoFg = "#FFFFCCD2",
            AccentSoft = "#33FF6B7A", AccentHoverBg = "#1AFF6B7A", AccentSelectedBg = "#16FF6B7A",
            RowSelectedBg = "#2EFF6B7A", RowSelectedBorder = "#66FF6B7A", AccentTrack = "#55FF6B7A", AccentSelection = "#80FF6B7A",
        },
        // 6. 冰川钴蓝
        new ThemePalette
        {
            Id = "azure", Name = "冰川钴蓝", Desc = "深海钴蓝 · 冷冽科技",
            Accent = "#FF6CB8FF", AccentDim = "#FF3A77BD", Line = "#FF224C7C", LineSoft = "#FF152E4D",
            AccentGradTop = "#FF82C4FF", AccentGradBottom = "#FF3383E6",
            CtaTop = "#FF9CD0FF", CtaBottom = "#FF4B9BF5", CtaHoverTop = "#FFBFE0FF", CtaHoverBottom = "#FF6AB0FF",
            CtaPressedTop = "#FF7CBBF7", CtaPressedBottom = "#FF2B7AD9", CtaBorder = "#FFD0E8FF", CtaInk = "#FF051A33",
            BgDeep = "#FF040914", BgBase = "#FF081120", WindowMid = "#FF0B1629", WindowBottom = "#FF050C18",
            Panel = "#FF0C182C", PanelAlt = "#FF12223B", PanelGradTop = "#F2102038", PanelGradBottom = "#F20B172A",
            HeaderBg = "#F20A1527", NavBarBg = "#F2081222",
            CardGradTop = "#F211223B", CardGradBottom = "#F20C182B", CardBorder = "#FF23456E", SubBorder = "#FF1C395B", StatBg = "#CC0E1D34",
            StripBg = "#E60C1A30", StripBorder = "#FF1E3D64", ChipBg = "#33244E80",
            BtnBg = "#FF13253F", BtnBorder = "#FF2D5688", BtnHoverBg = "#FF1D3B61", BtnPressedBg = "#FF0D1A2D",
            BtnSolidFg = "#FFB3DAFF", BtnSolidBg = "#FF152D4B", BtnSolidBorder = "#FF3A6DA8", BtnSolidHoverBg = "#FF1F4068",
            InputBg = "#FF081322", ComboHighlightBg = "#FF1E4270", QuickCardBg = "#CC0E1C31", AccentIconBg = "#332A4E7A", RowHoverBg = "#14192E48",
            Text = "#FFEBF5FF", Muted = "#FF8AA9CC", MonoFg = "#FFC8E4FF",
            AccentSoft = "#336CB8FF", AccentHoverBg = "#1A6CB8FF", AccentSelectedBg = "#166CB8FF",
            RowSelectedBg = "#2A6CB8FF", RowSelectedBorder = "#666CB8FF", AccentTrack = "#556CB8FF", AccentSelection = "#806CB8FF",
        },
        // 7. 玫瑰星云
        new ThemePalette
        {
            Id = "rose", Name = "玫瑰星云", Desc = "柔粉霓虹 · 星云柔光",
            Accent = "#FFFF8FBE", AccentDim = "#FFC2548C", Line = "#FF6B3550", LineSoft = "#FF3F1E2F",
            AccentGradTop = "#FFFFA6CC", AccentGradBottom = "#FFE65E9C",
            CtaTop = "#FFFFB8D6", CtaBottom = "#FFF16FA8", CtaHoverTop = "#FFFFCCE2", CtaHoverBottom = "#FFFA8BBB",
            CtaPressedTop = "#FFEFA4C7", CtaPressedBottom = "#FFD85694", CtaBorder = "#FFFFD6E7", CtaInk = "#FF2A0818",
            BgDeep = "#FF0D050A", BgBase = "#FF150911", WindowMid = "#FF1B0B16", WindowBottom = "#FF10060D",
            Panel = "#FF1E0D18", PanelAlt = "#FF291322", PanelGradTop = "#F226111E", PanelGradBottom = "#F21B0C15",
            HeaderBg = "#F2190B14", NavBarBg = "#F2160912",
            CardGradTop = "#F228121F", CardGradBottom = "#F21C0D16", CardBorder = "#FF5E2F47", SubBorder = "#FF4C263A", StatBg = "#CC251019",
            StripBg = "#E6210F18", StripBorder = "#FF4F273C", ChipBg = "#337A3A5A",
            BtnBg = "#FF281220", BtnBorder = "#FF703A56", BtnHoverBg = "#FF3D1C30", BtnPressedBg = "#FF1C0C16",
            BtnSolidFg = "#FFFFC3DA", BtnSolidBg = "#FF321725", BtnSolidBorder = "#FF984C72", BtnSolidHoverBg = "#FF462136",
            InputBg = "#FF17090F", ComboHighlightBg = "#FF4B2238", QuickCardBg = "#CC201018", AccentIconBg = "#33642C49", RowHoverBg = "#182D1724",
            Text = "#FFFFEDF5", Muted = "#FFC69DB4", MonoFg = "#FFFFD0E3",
            AccentSoft = "#33FF8FBE", AccentHoverBg = "#1AFF8FBE", AccentSelectedBg = "#16FF8FBE",
            RowSelectedBg = "#2EFF8FBE", RowSelectedBorder = "#66FF8FBE", AccentTrack = "#55FF8FBE", AccentSelection = "#80FF8FBE",
        },
        // 8. 曜金熔岩
        new ThemePalette
        {
            Id = "gold", Name = "曜金熔岩", Desc = "鎏金火光 · 暗曜熔岩",
            Accent = "#FFFFD166", AccentDim = "#FFC18B2D", Line = "#FF63491B", LineSoft = "#FF3A2A0F",
            AccentGradTop = "#FFFFDC80", AccentGradBottom = "#FFE89A2A",
            CtaTop = "#FFFFE499", CtaBottom = "#FFF0A934", CtaHoverTop = "#FFFFF0B5", CtaHoverBottom = "#FFFFC04F",
            CtaPressedTop = "#FFEDC672", CtaPressedBottom = "#FFD18C22", CtaBorder = "#FFFFF0C0", CtaInk = "#FF221600",
            BgDeep = "#FF0A0803", BgBase = "#FF120E05", WindowMid = "#FF171106", WindowBottom = "#FF0C0904",
            Panel = "#FF1A1408", PanelAlt = "#FF241C0C", PanelGradTop = "#F2251C0C", PanelGradBottom = "#F2181208",
            HeaderBg = "#F2151007", NavBarBg = "#F2120D06",
            CardGradTop = "#F2271E0D", CardGradBottom = "#F21A1409", CardBorder = "#FF503B18", SubBorder = "#FF402F14", StatBg = "#CC21190A",
            StripBg = "#E61E160A", StripBorder = "#FF4A3616", ChipBg = "#33C49230",
            BtnBg = "#FF241B0B", BtnBorder = "#FF62471E", BtnHoverBg = "#FF3A2A12", BtnPressedBg = "#FF1A1307",
            BtnSolidFg = "#FFFFE2A0", BtnSolidBg = "#FF2E220F", BtnSolidBorder = "#FF855F2A", BtnSolidHoverBg = "#FF402F16",
            InputBg = "#FF140F06", ComboHighlightBg = "#FF3F2E13", QuickCardBg = "#CC1C1509", AccentIconBg = "#3351361B", RowHoverBg = "#182E1F10",
            Text = "#FFFFF7E6", Muted = "#FFC2AE85", MonoFg = "#FFFFE8B5",
            AccentSoft = "#33FFD166", AccentHoverBg = "#1AFFD166", AccentSelectedBg = "#16FFD166",
            RowSelectedBg = "#2EFFD166", RowSelectedBorder = "#66FFD166", AccentTrack = "#55FFD166", AccentSelection = "#80FFD166",
        },
        // 9. 极光青绿
        new ThemePalette
        {
            Id = "aurora", Name = "极光青绿", Desc = "极光碧波 · 冷暖交汇",
            Accent = "#FF52E8D4", AccentDim = "#FF21998C", Line = "#FF1A5C56", LineSoft = "#FF0F3734",
            AccentGradTop = "#FF68F0DE", AccentGradBottom = "#FF1FBCA9",
            CtaTop = "#FF82F4E3", CtaBottom = "#FF2CD2BC", CtaHoverTop = "#FFA6F8EA", CtaHoverBottom = "#FF47E0CC",
            CtaPressedTop = "#FF60DFCD", CtaPressedBottom = "#FF1AA391", CtaBorder = "#FFC2FFF4", CtaInk = "#FF031F1D",
            BgDeep = "#FF030C0B", BgBase = "#FF061613", WindowMid = "#FF081C19", WindowBottom = "#FF040F0E",
            Panel = "#FF0A201D", PanelAlt = "#FF0F2C28", PanelGradTop = "#F20D2925", PanelGradBottom = "#F2091C19",
            HeaderBg = "#F2091A17", NavBarBg = "#F2071614",
            CardGradTop = "#F20E2C27", CardGradBottom = "#F20A1E1B", CardBorder = "#FF1B514B", SubBorder = "#FF16433E", StatBg = "#CC0B231F",
            StripBg = "#E6091F1B", StripBorder = "#FF194C46", ChipBg = "#331E7067",
            BtnBg = "#FF0F2A26", BtnBorder = "#FF22635B", BtnHoverBg = "#FF19433D", BtnPressedBg = "#FF0A1C19",
            BtnSolidFg = "#FF9AF5E7", BtnSolidBg = "#FF10332E", BtnSolidBorder = "#FF2A857A", BtnSolidHoverBg = "#FF184740",
            InputBg = "#FF071612", ComboHighlightBg = "#FF174B44", QuickCardBg = "#CC0B211D", AccentIconBg = "#331B5C54", RowHoverBg = "#141C332F",
            Text = "#FFE8FFFB", Muted = "#FF81B8B0", MonoFg = "#FFC6F5EE",
            AccentSoft = "#3352E8D4", AccentHoverBg = "#1A52E8D4", AccentSelectedBg = "#1652E8D4",
            RowSelectedBg = "#2A52E8D4", RowSelectedBorder = "#6652E8D4", AccentTrack = "#5552E8D4", AccentSelection = "#8052E8D4",
        },
        // 10. 深空银灰
        new ThemePalette
        {
            Id = "silver", Name = "深空银灰", Desc = "月银冷调 · 极简金属",
            Accent = "#FFD8E6F2", AccentDim = "#FF8096A8", Line = "#FF3C4B57", LineSoft = "#FF232D35",
            AccentGradTop = "#FFE4EFF8", AccentGradBottom = "#FF9BB2C4",
            CtaTop = "#FFEDF5FB", CtaBottom = "#FFAEC4D5", CtaHoverTop = "#FFFFFFFF", CtaHoverBottom = "#FFC2D6E5",
            CtaPressedTop = "#FFD5E4EF", CtaPressedBottom = "#FF8EA7BA", CtaBorder = "#FFFFFFFF", CtaInk = "#FF101A22",
            BgDeep = "#FF070A0D", BgBase = "#FF0C1116", WindowMid = "#FF10171E", WindowBottom = "#FF080C10",
            Panel = "#FF131B23", PanelAlt = "#FF1A252F", PanelGradTop = "#F218222B", PanelGradBottom = "#F2111920",
            HeaderBg = "#F2111820", NavBarBg = "#F20F151C",
            CardGradTop = "#F219232D", CardGradBottom = "#F2131B23", CardBorder = "#FF374653", SubBorder = "#FF2C3842", StatBg = "#CC161F28",
            StripBg = "#E6131B23", StripBorder = "#FF30404C", ChipBg = "#33425261",
            BtnBg = "#FF1A242E", BtnBorder = "#FF3E4E5C", BtnHoverBg = "#FF283542", BtnPressedBg = "#FF131B23",
            BtnSolidFg = "#FFE6F0F8", BtnSolidBg = "#FF1F2B36", BtnSolidBorder = "#FF61788B", BtnSolidHoverBg = "#FF2C3B49",
            InputBg = "#FF0E141A", ComboHighlightBg = "#FF2B3A48", QuickCardBg = "#CC141C24", AccentIconBg = "#333B4D5E", RowHoverBg = "#1824302E",
            Text = "#FFF4F9FD", Muted = "#FFA3B4C2", MonoFg = "#FFD9E6F0",
            AccentSoft = "#33D8E6F2", AccentHoverBg = "#1AD8E6F2", AccentSelectedBg = "#16D8E6F2",
            RowSelectedBg = "#2ED8E6F2", RowSelectedBorder = "#66D8E6F2", AccentTrack = "#55D8E6F2", AccentSelection = "#80D8E6F2",
        },
        // 11. 薄荷冰霜
        new ThemePalette
        {
            Id = "mint", Name = "薄荷冰霜", Desc = "冰薄青绿 · 清透冷光",
            Accent = "#FF8CF7C8", AccentDim = "#FF3EA87B", Line = "#FF266048", LineSoft = "#FF163A2B",
            AccentGradTop = "#FFA2FAD5", AccentGradBottom = "#FF4CC997",
            CtaTop = "#FFB6FBE0", CtaBottom = "#FF5ED6A5", CtaHoverTop = "#FFCCFCE9", CtaHoverBottom = "#FF7CE4B8",
            CtaPressedTop = "#FF95EBCA", CtaPressedBottom = "#FF3FB489", CtaBorder = "#FFD8FFF0", CtaInk = "#FF062417",
            BgDeep = "#FF040B09", BgBase = "#FF081510", WindowMid = "#FF0A1B14", WindowBottom = "#FF050F0B",
            Panel = "#FF0C2018", PanelAlt = "#FF112B20", PanelGradTop = "#F20F271C", PanelGradBottom = "#F20A1B14",
            HeaderBg = "#F20A1912", NavBarBg = "#F2081610",
            CardGradTop = "#F2102A1F", CardGradBottom = "#F20C1D15", CardBorder = "#FF1F5741", SubBorder = "#FF194635", StatBg = "#CC0D241A",
            StripBg = "#E60B2118", StripBorder = "#FF1D5140", ChipBg = "#33217052",
            BtnBg = "#FF10291E", BtnBorder = "#FF296E52", BtnHoverBg = "#FF1B4231", BtnPressedBg = "#FF0B1D15",
            BtnSolidFg = "#FFAEFAD9", BtnSolidBg = "#FF133224", BtnSolidBorder = "#FF3C9973", BtnSolidHoverBg = "#FF1C4533",
            InputBg = "#FF08170F", ComboHighlightBg = "#FF1A4B36", QuickCardBg = "#CC0C2218", AccentIconBg = "#33225C42", RowHoverBg = "#141F3627",
            Text = "#FFEEFFF6", Muted = "#FF8EBBA5", MonoFg = "#FFCDF5E2",
            AccentSoft = "#338CF7C8", AccentHoverBg = "#1A8CF7C8", AccentSelectedBg = "#168CF7C8",
            RowSelectedBg = "#2E8CF7C8", RowSelectedBorder = "#668CF7C8", AccentTrack = "#558CF7C8", AccentSelection = "#808CF7C8",
        },
        // 12. 霓虹橙焰
        new ThemePalette
        {
            Id = "tangerine", Name = "霓虹橙焰", Desc = "烈焰橙光 · 霓虹脉冲",
            Accent = "#FFFF9C5C", AccentDim = "#FFC9682C", Line = "#FF6B3818", LineSoft = "#FF3F210D",
            AccentGradTop = "#FFFFB074", AccentGradBottom = "#FFE86A24",
            CtaTop = "#FFFFC38F", CtaBottom = "#FFF47F38", CtaHoverTop = "#FFFFD4AC", CtaHoverBottom = "#FFFF9952",
            CtaPressedTop = "#FFECA677", CtaPressedBottom = "#FFD65E26", CtaBorder = "#FFFFE0C4", CtaInk = "#FF240D02",
            BgDeep = "#FF0C0603", BgBase = "#FF140B05", WindowMid = "#FF1A0E06", WindowBottom = "#FF0F0704",
            Panel = "#FF1D1008", PanelAlt = "#FF28160B", PanelGradTop = "#F226150A", PanelGradBottom = "#F2190E07",
            HeaderBg = "#F2180D06", NavBarBg = "#F2150B05",
            CardGradTop = "#F228160B", CardGradBottom = "#F21B1008", CardBorder = "#FF5E3217", SubBorder = "#FF4C2913", StatBg = "#CC241309",
            StripBg = "#E6201108", StripBorder = "#FF522C15", ChipBg = "#337A4524",
            BtnBg = "#FF27150A", BtnBorder = "#FF6E3B1B", BtnHoverBg = "#FF3C2110", BtnPressedBg = "#FF1B0E07",
            BtnSolidFg = "#FFFFC79E", BtnSolidBg = "#FF311A0D", BtnSolidBorder = "#FF924F26", BtnSolidHoverBg = "#FF452614",
            InputBg = "#FF160B05", ComboHighlightBg = "#FF482612", QuickCardBg = "#CC1E1108", AccentIconBg = "#3360341C", RowHoverBg = "#182D190E",
            Text = "#FFFFF1E6", Muted = "#FFC4A38B", MonoFg = "#FFFFD7BC",
            AccentSoft = "#33FF9C5C", AccentHoverBg = "#1AFF9C5C", AccentSelectedBg = "#16FF9C5C",
            RowSelectedBg = "#2EFF9C5C", RowSelectedBorder = "#66FF9C5C", AccentTrack = "#55FF9C5C", AccentSelection = "#80FF9C5C",
        },
    };

    public static bool IsValidId(string id) => Presets.Any(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));

    public static string NormalizeId(string id) => Presets.FirstOrDefault(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase))?.Id ?? DefaultId;

    public static string NormalizeMode(string mode) =>
        string.Equals(mode, RandomMode, StringComparison.OrdinalIgnoreCase) ? RandomMode :
        string.Equals(mode, CycleMode, StringComparison.OrdinalIgnoreCase) ? CycleMode : FixedMode;

    /// <summary>按模式选出本次图形启动要用的主题。固定模式读玩家选色；随机避开上次随机结果；循环按序号推进。</summary>
    public static string GetStartupId(LauncherSettings settings)
    {
        if (settings == null) return DefaultId;
        switch (NormalizeMode(settings.ThemeMode))
        {
            case RandomMode:
                var pool = Presets.Where(p => !string.Equals(p.Id, settings.ThemeLastRandomId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (pool.Count == 0) pool = Presets;
                return pool[Random.Shared.Next(pool.Count)].Id;
            case CycleMode:
                var idx = ((settings.ThemeCycleIndex % Presets.Count) + Presets.Count) % Presets.Count;
                return Presets[idx].Id;
            default:
                return NormalizeId(settings.ThemeId);
        }
    }

    public static void Apply(string id)
    {
        var p = Presets.FirstOrDefault(x => x.Id == NormalizeId(id)) ?? Presets[0];
        ActiveId = p.Id;
        var res = Application.Current?.Resources;
        if (res == null) return;

        // 单色画刷（原地改 Color 属性，所有 StaticResource 引用同步刷新）
        SetSolid(res, "Accent", p.Accent);
        SetSolid(res, "AccentDim", p.AccentDim);
        SetSolid(res, "Line", p.Line);
        SetSolid(res, "LineSoft", p.LineSoft);
        SetSolid(res, "BgDeep", p.BgDeep);
        SetSolid(res, "BgBase", p.BgBase);
        SetSolid(res, "Panel", p.Panel);
        SetSolid(res, "PanelAlt", p.PanelAlt);
        // 文本统一走中性白灰层级（Fluent 2），基础色中的带色相 Text/Muted 不再用于正文
        SetSolid(res, "Text", p.TextPrimary);
        SetSolid(res, "Muted", p.TextTertiary);

        SetSolid(res, "HeaderBg", p.HeaderBg);
        SetSolid(res, "NavBarBg", p.NavBarBg);
        SetSolid(res, "CardBorder", p.CardBorder);
        SetSolid(res, "SubBorder", p.SubBorder);
        SetSolid(res, "StatBg", p.StatBg);
        SetSolid(res, "StripBg", p.StripBg);
        SetSolid(res, "StripBorder", p.StripBorder);
        SetSolid(res, "ChipBg", p.ChipBg);
        SetSolid(res, "BtnBg", p.BtnBg);
        SetSolid(res, "BtnBorder", p.BtnBorder);
        SetSolid(res, "BtnHoverBg", p.BtnHoverBg);
        SetSolid(res, "BtnPressedBg", p.BtnPressedBg);
        SetSolid(res, "CtaBorder", p.CtaBorder);
        SetSolid(res, "CtaInk", p.CtaInk);
        SetSolid(res, "BtnSolidFg", p.BtnSolidFg);
        SetSolid(res, "BtnSolidBg", p.BtnSolidBg);
        SetSolid(res, "BtnSolidBorder", p.BtnSolidBorder);
        SetSolid(res, "BtnSolidHoverBg", p.BtnSolidHoverBg);
        SetSolid(res, "InputBg", p.InputBg);
        SetSolid(res, "ComboHighlightBg", p.ComboHighlightBg);
        SetSolid(res, "QuickCardBg", p.QuickCardBg);
        SetSolid(res, "AccentIconBg", p.AccentIconBg);
        SetSolid(res, "RowHoverBg", p.RowHoverBg);
        SetSolid(res, "MonoFg", p.TextSecondary);
        SetSolid(res, "AccentSoft", p.AccentSoft);
        SetSolid(res, "AccentHoverBg", p.AccentHoverBg);
        SetSolid(res, "AccentSelectedBg", p.AccentSelectedBg);
        SetSolid(res, "RowSelectedBg", p.RowSelectedBg);
        SetSolid(res, "RowSelectedBorder", p.RowSelectedBorder);
        SetSolid(res, "AccentTrack", p.AccentTrack);
        SetSolid(res, "AccentSelection", p.AccentSelection);

        // 语义派生令牌（与基础色同源，切主题时一起刷新，XAML 全量使用 DynamicResource 引用）
        SetSolid(res, "TextPrimary", p.TextPrimary);
        SetSolid(res, "TextSecondary", p.TextSecondary);
        SetSolid(res, "TextTertiary", p.TextTertiary);
        SetSolid(res, "TextBright", p.TextBright);
        SetSolid(res, "TextSoft", p.TextSoft);
        SetSolid(res, "TextDim", p.TextDim);
        SetSolid(res, "AccentText", p.AccentText);
        SetSolid(res, "SurfaceDeep", p.SurfaceDeep);
        SetSolid(res, "SurfaceAlt", p.SurfaceAlt);
        SetSolid(res, "SurfaceHover", p.SurfaceHover);
        SetSolid(res, "SurfacePressed", p.SurfacePressed);
        SetSolid(res, "StrokeSoft", p.StrokeSoft);
        SetSolid(res, "StrokeStrong", p.StrokeStrong);
        SetSolid(res, "StripNoticeBg", p.StripNoticeBg);
        SetSolid(res, "BusyBg", p.BusyBg);
        SetSolid(res, "ToastBg", p.ToastBg);
        SetSolid(res, "StatusBg", p.StatusBg);
        SetSolid(res, "MaskBg", p.MaskBg);
        SetSolid(res, "BannerBg", p.BannerBg);
        SetSolid(res, "BannerGlow", p.BannerGlow);
        SetSolid(res, "BannerGlowMid", p.BannerGlowMid);
        SetSolid(res, "BannerBorder", p.BannerBorder);
        SetSolid(res, "BannerTagBorder", p.BannerTagBorder);
        SetSolid(res, "NavPillBg", p.NavPillBg);
        SetSolid(res, "NavPillHoverBg", p.NavPillHoverBg);
        SetSolid(res, "NavPillBorder", p.NavPillBorder);
        SetSolid(res, "ToolTileBg", p.ToolTileBg);
        SetSolid(res, "ToolTileFg", p.ToolTileFg);
        SetSolid(res, "ToolTileIcon", p.ToolTileIcon);
        SetSolid(res, "ToolTileBorder", p.ToolTileBorder);
        SetSolid(res, "LinkBtnFg", p.LinkBtnFg);
        SetSolid(res, "RowBtnBg", p.RowBtnBg);
        SetSolid(res, "RowBtnBorder", p.RowBtnBorder);
        SetSolid(res, "SwitchTrackOff", p.SwitchTrackOff);
        SetSolid(res, "SwitchKnobOff", p.SwitchKnobOff);
        SetSolid(res, "ScrollThumb", p.ScrollThumb);
        SetSolid(res, "ProgressTrack", p.ProgressTrack);
        SetSolid(res, "ChipToggleBg", p.ChipToggleBg);
        SetSolid(res, "ChipToggleBorder", p.ChipToggleBorder);
        SetSolid(res, "ChipToggleHoverBorder", p.ChipToggleHoverBorder);
        SetSolid(res, "ChipItemBg", p.ChipItemBg);
        SetSolid(res, "PopupBg", p.PopupBg);
        SetSolid(res, "TooltipBg", p.TooltipBg);
        SetSolid(res, "CheckboxBg", p.CheckboxBg);
        SetSolid(res, "OkText", p.OkText);
        SetSolid(res, "WarnText", p.WarnText);
        SetSolid(res, "BadText", p.BadText);
        SetSolid(res, "WarnPanelBg", p.WarnPanelBg);
        SetSolid(res, "WarnPanelBorder", p.WarnPanelBorder);
        SetSolid(res, "ErrorBg", p.ErrorBg);
        SetSolid(res, "ErrorBorder", p.ErrorBorder);
        SetSolid(res, "DangerBg", p.DangerBg);
        SetSolid(res, "DangerBorder", p.DangerBorder);
        SetSolid(res, "DangerText", p.DangerText);
        SetSolid(res, "DangerGradTop", p.DangerGradTop);
        SetSolid(res, "DangerGradBottom", p.DangerGradBottom);
        SetSolid(res, "DangerGradHoverTop", p.DangerGradHoverTop);
        SetSolid(res, "DangerGradHoverBottom", p.DangerGradHoverBottom);

        // 渐变画刷（原地改 GradientStop.Color）
        SetGradient(res, "WindowBg", p.BgDeep, p.WindowMid, p.WindowBottom);
        SetGradient(res, "PanelGrad", p.PanelGradTop, p.PanelGradBottom);
        SetGradient(res, "AccentGrad", p.AccentGradTop, p.AccentGradBottom);
        SetGradient(res, "CtaGrad", p.CtaTop, p.CtaBottom);
        SetGradient(res, "CtaHoverGrad", p.CtaHoverTop, p.CtaHoverBottom);
        SetGradient(res, "CtaPressedGrad", p.CtaPressedTop, p.CtaPressedBottom);
        SetGradient(res, "CardGrad", p.CardGradTop, p.CardGradBottom);

        // 对应的 Color 类型资源同步更新（供 GradientStop.Color / WebView2 背景等直接引用 ColXxx 的位置）
        var colOwner = OwnerDict(res, "ColAccent");
        colOwner["ColAccent"] = ThemePalette.ParseColor(p.Accent);
        colOwner["ColAccentDim"] = ThemePalette.ParseColor(p.AccentDim);
        colOwner["ColLine"] = ThemePalette.ParseColor(p.Line);
        colOwner["ColLineSoft"] = ThemePalette.ParseColor(p.LineSoft);
        colOwner["ColBgDeep"] = ThemePalette.ParseColor(p.BgDeep);
        colOwner["ColBgBase"] = ThemePalette.ParseColor(p.BgBase);
        colOwner["ColPanel"] = ThemePalette.ParseColor(p.Panel);
        colOwner["ColPanelAlt"] = ThemePalette.ParseColor(p.PanelAlt);
        colOwner["ColText"] = ThemePalette.ParseColor(p.TextPrimary);
        colOwner["ColMuted"] = ThemePalette.ParseColor(p.TextTertiary);

        // 软件阴影资源已全部移除（CPU 光栅化开销大且跨主题发青），无需再同步辉光色
    }

    // WPF 会冻结 Style 内的共享画刷，所以通过替换字典项 + 所有引用处使用 DynamicResource 来热切换。
    // 注意必须写回包含该 key 的那个字典（本项目的 SciFi.xaml 是 Application.Resources.MergedDictionaries 成员），
    // 直接写 Application.Resources[key] 会与合并字典里的旧值重复或通知不到订阅方。
    private static ResourceDictionary OwnerDict(ResourceDictionary appRes, string key)
    {
        foreach (var d in appRes.MergedDictionaries)
        {
            if (d.Contains(key)) return d;
            foreach (var sub in d.MergedDictionaries)
                if (sub.Contains(key)) return sub;
        }
        return appRes;
    }

    private static void SetSolid(ResourceDictionary res, string key, string hex)
    {
        var color = ThemePalette.ParseColor(hex);
        var owner = OwnerDict(res, key);
        if (owner[key] is SolidColorBrush b && !b.IsFrozen)
        {
            b.Color = color;   // 未冻结的画刷原地改色立即生效
        }
        else
        {
            owner[key] = new SolidColorBrush(color); // 已冻结则替换新实例，由 DynamicResource 触发全部引用更新
        }
    }

    private static void SetGradient(ResourceDictionary res, string key, params string[] hexStops)
    {
        var colors = hexStops.Select(ThemePalette.ParseColor).ToArray();
        var owner = OwnerDict(res, key);
        if (owner[key] is LinearGradientBrush g && !g.IsFrozen && g.GradientStops.Count == colors.Length)
        {
            for (int i = 0; i < colors.Length; i++)
            {
                var stop = g.GradientStops[i];
                if (stop != null && !stop.IsFrozen && stop.Color != colors[i]) stop.Color = colors[i];
            }
        }
        else
        {
            var brush = new LinearGradientBrush { StartPoint = gStart(owner, key), EndPoint = gEnd(owner, key) };
            var offsets = gOffsets(owner, key);
            for (int i = 0; i < colors.Length; i++) brush.GradientStops.Add(new GradientStop(colors[i], offsets[i]));
            owner[key] = brush;
        }
    }

    private static System.Windows.Point gStart(ResourceDictionary res, string key) =>
        res[key] is LinearGradientBrush g ? g.StartPoint : new System.Windows.Point(0, 0);

    private static System.Windows.Point gEnd(ResourceDictionary res, string key) =>
        res[key] is LinearGradientBrush g ? g.EndPoint : new System.Windows.Point(0, 1);

    private static double[] gOffsets(ResourceDictionary res, string key)
    {
        if (res[key] is LinearGradientBrush g && g.GradientStops.Count > 0)
            return g.GradientStops.Select(s => s.Offset).ToArray();
        return new[] { 0.0, 1.0 };
    }
}
//End By leewheel
