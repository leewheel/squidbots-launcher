//By leewheel 20261226 界面主题色服务：6 套预设配色（默认「科幻青」严格等于原配色），点选立即热切换并写入 launcher-settings.json。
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
    };

    public static bool IsValidId(string id) => Presets.Any(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));

    public static string NormalizeId(string id) => Presets.FirstOrDefault(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase))?.Id ?? DefaultId;

    public static void Apply(string id)
    {
        var p = Presets.FirstOrDefault(x => x.Id == NormalizeId(id)) ?? Presets[0];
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
        SetSolid(res, "Text", p.Text);
        SetSolid(res, "Muted", p.Muted);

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
        SetSolid(res, "MonoFg", p.MonoFg);
        SetSolid(res, "AccentSoft", p.AccentSoft);
        SetSolid(res, "AccentHoverBg", p.AccentHoverBg);
        SetSolid(res, "AccentSelectedBg", p.AccentSelectedBg);
        SetSolid(res, "RowSelectedBg", p.RowSelectedBg);
        SetSolid(res, "RowSelectedBorder", p.RowSelectedBorder);
        SetSolid(res, "AccentTrack", p.AccentTrack);
        SetSolid(res, "AccentSelection", p.AccentSelection);

        // 渐变画刷（原地改 GradientStop.Color）
        SetGradient(res, "WindowBg", p.BgDeep, p.WindowMid, p.WindowBottom);
        SetGradient(res, "PanelGrad", p.PanelGradTop, p.PanelGradBottom);
        SetGradient(res, "AccentGrad", p.AccentGradTop, p.AccentGradBottom);
        SetGradient(res, "CtaGrad", p.CtaTop, p.CtaBottom);
        SetGradient(res, "CtaHoverGrad", p.CtaHoverTop, p.CtaHoverBottom);
        SetGradient(res, "CtaPressedGrad", p.CtaPressedTop, p.CtaPressedBottom);
        SetGradient(res, "CardGrad", p.CardGradTop, p.CardGradBottom);

        // 对应的 Color 类型资源同步更新（供少数直接引用 ColXxx 的位置）
        res["ColAccent"] = ThemePalette.ParseColor(p.Accent);
        res["ColAccentDim"] = ThemePalette.ParseColor(p.AccentDim);
        res["ColLine"] = ThemePalette.ParseColor(p.Line);
        res["ColLineSoft"] = ThemePalette.ParseColor(p.LineSoft);
        res["ColBgDeep"] = ThemePalette.ParseColor(p.BgDeep);
        res["ColBgBase"] = ThemePalette.ParseColor(p.BgBase);
        res["ColPanel"] = ThemePalette.ParseColor(p.Panel);
        res["ColPanelAlt"] = ThemePalette.ParseColor(p.PanelAlt);
        res["ColText"] = ThemePalette.ParseColor(p.Text);
        res["ColMuted"] = ThemePalette.ParseColor(p.Muted);

        // 残留辉光效果色
        if (res["GlowCyan"] is DropShadowEffect glow && !glow.IsFrozen) glow.Color = ThemePalette.ParseColor(p.Accent);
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
