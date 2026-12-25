using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.DesignTokens;
using AtomUI.Theme;
using AtomUI.Theme.Configuration;
using AtomUI.Theme.DesignTokens;
using AtomUI.Theme.Languages;

namespace UsageLens.Desktop.Bootstrap;

/// <summary>
/// UsageLens 统一 AtomUI Design Token 主题定义：
/// - DefaultTheme：主窗口全局主题（Google Material 3 色板 × Ant Design 紧凑桌面令牌）
/// - PopoverTheme：托盘悬浮窗局部 ThemeConfigProvider 覆写（半透明胶囊表面与紧凑密度）
/// </summary>
public static class UsageLensThemes
{
    public static string UiFontFamilyName { get; } = OperatingSystem.IsWindows()
        ? "Microsoft YaHei UI"
        : "PingFang SC";

    public static ThemeConfig DefaultTheme { get; } = new ThemeConfigBuilder()
        .WithAppearance(ThemeAppearance.Light)
        .WithDensity(DesignDensity.Default)
        // 全局字体：显式覆写 AtomUI 默认 Alibaba Sans / Helvetica Neue，与系统原生字体 100% 统一
        .WithToken(nameof(DesignToken.FontFamily), UiFontFamilyName)
        // 全局语义色与表面令牌
        .WithToken(nameof(DesignToken.ColorPrimary), "#1A73E8")
        .WithToken(nameof(DesignToken.ColorSuccess), "#15803D")
        .WithToken(nameof(DesignToken.ColorWarning), "#B06000")
        .WithToken(nameof(DesignToken.ColorInfo), "#2563EB")
        .WithToken(nameof(DesignToken.ColorBgLayout), "#EBF2F4F8")
        .WithToken(nameof(DesignToken.ColorBgContainer), "#FCFFFFFF")
        .WithToken(nameof(DesignToken.ColorBgElevated), "#FCFFFFFF")
        .WithToken(nameof(DesignToken.ColorBorder), "#220F172A")
        .WithToken(nameof(DesignToken.ColorBorderSecondary), "#140F172A")
        .WithToken(nameof(DesignToken.ColorText), "#1F1F1F")
        .WithToken(nameof(DesignToken.ColorTextSecondary), "#5F6368")
        .WithToken(nameof(DesignToken.ColorFillSecondary), "#100F172A")
        .WithToken(nameof(DesignToken.ColorFillTertiary), "#080F172A")
        .WithToken(nameof(DesignToken.ColorFillQuaternary), "#060F172A")
        // 全局圆角、字号与紧凑控件高度（BorderRadiusXS=6 确保 Small 尺寸 Segmented 选中白块保持圆润圆角）
        .WithToken(nameof(DesignToken.BorderRadiusXS), "6")
        .WithToken(nameof(DesignToken.BorderRadiusSM), "8")
        .WithToken(nameof(DesignToken.BorderRadius), "8")
        .WithToken(nameof(DesignToken.BorderRadiusLG), "14")
        .WithToken(nameof(DesignToken.FontSize), "12")
        .WithToken(nameof(DesignToken.FontSizeSM), "11")
        .WithToken(nameof(DesignToken.ControlHeightSM), "25")
        // Segmented：精致软胶囊分段切换
        .WithControl(
            SegmentedTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(SegmentedToken.TrackBg), "#100F172A")
                .WithToken(nameof(SegmentedToken.TrackPadding), "2")
                .WithToken(nameof(SegmentedToken.ItemSelectedBg), "#FFFFFFFF")
                .WithToken(nameof(SegmentedToken.ItemSelectedColor), "#1A73E8")
                .WithToken(nameof(SegmentedToken.ItemColor), "#5F6368")
                .WithToken(nameof(SegmentedToken.ItemHoverColor), "#1F1F1F")
                .WithToken(nameof(SegmentedToken.ItemHoverBg), "#00000000")
                .WithToken(nameof(SegmentedToken.ItemMinHeight), "24")
                .WithToken(nameof(SegmentedToken.ItemMinHeightSM), "21")
                .WithToken(nameof(SegmentedToken.SegmentedItemPadding), "10,0")
                .WithToken(nameof(SegmentedToken.SegmentedItemPaddingSM), "8,0")
                .Build())
        // Card：紧凑宽屏卡片内边距与字号
        .WithControl(
            CardTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(CardToken.BodyPaddingSM), "15,12")
                .WithToken(nameof(CardToken.HeaderPaddingSM), "15,8")
                .WithToken(nameof(CardToken.HeaderHeightSM), "36")
                .WithToken(nameof(CardToken.HeaderFontSizeSM), "13")
                .Build())
        // Button：紧凑操作按钮
        .WithControl(
            ButtonTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(AbstractButtonGeometryToken.ContentFontSizeSM), "11")
                .WithToken(nameof(AbstractButtonGeometryToken.ContentPaddingSM), "10,3")
                .WithToken(nameof(AbstractButtonVariantToken.TextHoverBg), "#080F172A")
                .Build())
        // ListBox：会话列表与虚拟化列表原生 Token
        .WithControl(
            ListBoxTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(ListBoxToken.ContentPadding), "0")
                .WithToken(nameof(ListBoxToken.ItemBgColor), "#00000000")
                .WithToken(nameof(ListBoxToken.ItemHoverBgColor), "#080F172A")
                .WithToken(nameof(ListBoxToken.ItemSelectedBgColor), "#141A73E8")
                .WithToken(nameof(ListBoxToken.ItemSelectedColor), "#1F1F1F")
                .WithToken(nameof(ListBoxToken.ItemMargin), "0,0,2,4")
                .WithToken(nameof(ListBoxToken.ItemPadding), "10,9")
                .WithToken(nameof(ListBoxToken.ItemPaddingSM), "0")
                .Build())
        // ScrollViewer：轻量化纤细滚动条
        .WithControl(
            ScrollViewerTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(ScrollViewerToken.LiteModeThumbThickness), "5")
                .WithToken(nameof(ScrollViewerToken.ThumbCornerRadius), "3")
                .Build())
        // Tag：紧凑占比/状态徽章
        .WithControl(
            TagTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(AbstractTagToken.TagFontSize), "10.5")
                .Build())
        // ToolTip：清晰浅底微阴影浮层（用于全部图表与明细提示）
        .WithControl(
            ToolTipTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithToken(nameof(ToolTipToken.ToolTipBackground), "#FCFFFFFF")
                .WithToken(nameof(ToolTipToken.ToolTipColor), "#1F2937")
                .WithToken(nameof(ToolTipToken.ToolTipCornerRadius), "8")
                .WithToken(nameof(ToolTipToken.ToolTipFontSize), "11")
                .WithToken(nameof(ToolTipToken.ContentPadding), "10,7")
                .WithToken(nameof(ToolTipToken.ToolTipMaxWidth), "320")
                .WithToken(nameof(ToolTipToken.ToolTipShadows), "0 6 18 0 #260F172A")
                .Build())
        // DateViewer / RangeDateViewer：紧凑双月日历面板（周日第一列，无冗余留白）
        .WithControl(
            DateViewerTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithDensity(DesignDensity.Compact)
                .WithToken(nameof(AbstractDateViewerToken.PanelWidth), "204")
                .WithToken(nameof(AbstractDateViewerToken.CellWidth), "24")
                .WithToken(nameof(AbstractDateViewerToken.CellHeight), "22")
                .WithToken(nameof(AbstractDateViewerToken.CellRowHeight), "24")
                .WithToken(nameof(AbstractDateViewerToken.WeekHeaderHeight), "22")
                .WithToken(nameof(AbstractDateViewerToken.DateBodyPadding), "2,2")
                .WithToken(nameof(AbstractDateViewerToken.PanelPadding), "2,2")
                .WithToken(nameof(AbstractDateViewerToken.HeaderHorizontalPadding), "4,0")
                .WithToken(nameof(AbstractDateViewerToken.CellCornerRadius), "6")
                .Build())
        .WithControl(
            RangeDateViewerTokens.Identity,
            new ControlThemeConfigBuilder()
                .WithDensity(DesignDensity.Compact)
                .WithToken(nameof(RangeDateViewerToken.PanelSpacing), "10")
                .WithToken(nameof(AbstractDateViewerToken.PanelWidth), "204")
                .WithToken(nameof(AbstractDateViewerToken.CellWidth), "24")
                .WithToken(nameof(AbstractDateViewerToken.CellHeight), "22")
                .WithToken(nameof(AbstractDateViewerToken.CellRowHeight), "24")
                .WithToken(nameof(AbstractDateViewerToken.WeekHeaderHeight), "22")
                .WithToken(nameof(AbstractDateViewerToken.DateBodyPadding), "2,2")
                .WithToken(nameof(AbstractDateViewerToken.PanelPadding), "2,2")
                .WithToken(nameof(AbstractDateViewerToken.HeaderHorizontalPadding), "4,0")
                .WithToken(nameof(AbstractDateViewerToken.CellCornerRadius), "6")
                .Build())
        .Build();

    public static ThemeConfig PopoverTheme { get; } = new ThemeConfigBuilder()
        .WithInherit(true)
        .WithDensity(DesignDensity.Compact)
        .WithToken(nameof(DesignToken.ColorBgElevated), "#ECF8FAFD")
        .WithToken(nameof(DesignToken.ColorBgContainer), "#F4FFFFFF")
        .WithToken(nameof(DesignToken.ColorBorder), "#261A73E8")
        .WithToken(nameof(DesignToken.ColorBorderSecondary), "#1A000000")
        .WithToken(nameof(DesignToken.BorderRadiusLG), "16")
        .WithToken(nameof(DesignToken.BorderRadius), "12")
        .Build();
}
