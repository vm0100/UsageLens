using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using UsageLens.Desktop.Bootstrap;
using AtomToolTip = AtomUI.Desktop.Controls.ToolTip;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 图表共享字体与画刷缓存，避免自定义控件在 Render 热路径重复分配 Typeface / Brush / Pen。
/// </summary>
internal static class ChartTheme
{
    public static readonly Typeface UiTypeface = new(UsageLensThemes.UiFontFamilyName);
    public static readonly Typeface BoldTypeface = new(UsageLensThemes.UiFontFamilyName, FontStyle.Normal, FontWeight.SemiBold);
    public static readonly Typeface MonoTypeface = UiTypeface;

    private static readonly Dictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, AccentStyleSet> AccentCache = new(StringComparer.OrdinalIgnoreCase);

    public static IBrush GetBrush(string hex)
    {
        if (!BrushCache.TryGetValue(hex, out var brush))
        {
            brush = new SolidColorBrush(Color.Parse(hex));
            BrushCache[hex] = brush;
        }
        return brush;
    }

    public static AccentStyleSet GetAccentStyles(string hex)
    {
        if (!AccentCache.TryGetValue(hex, out var styles))
        {
            var color = Color.Parse(hex);
            var brush = new SolidColorBrush(color);
            var linePen = new Pen(brush, 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var crosshairPen = new Pen(new SolidColorBrush(Color.FromArgb(90, color.R, color.G, color.B)), 1, new DashStyle([3, 3], 0));
            var areaBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(62, color.R, color.G, color.B), 0),
                    new GradientStop(Color.FromArgb(6, color.R, color.G, color.B), 1)
                ]
            };
            styles = new AccentStyleSet(brush, linePen, crosshairPen, areaBrush);
            AccentCache[hex] = styles;
        }
        return styles;
    }

    public static void SetTooltip(Control control, string? tip, Point? pointer = null)
    {
        AtomToolTip.SetIsArrowVisible(control, false);
        AtomToolTip.SetShowDelay(control, 60);
        if (pointer is { } pt)
        {
            UpdateTooltipPosition(control, pt);
        }
        AtomToolTip.SetTip(control, tip);
    }

    public static void UpdateTooltipPosition(Control control, Point pointer)
    {
        var width = control.Bounds.Width;
        var height = control.Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        const double cursorGap = 12;
        var x = Math.Clamp(pointer.X, 0, width);
        var y = Math.Clamp(pointer.Y, 0, height);
        var alignRight = x > width * 0.5;

        AtomToolTip.SetPlacement(control, alignRight ? PlacementMode.TopEdgeAlignedRight : PlacementMode.TopEdgeAlignedLeft);
        AtomToolTip.SetHorizontalOffset(control, alignRight ? x - width - cursorGap : x + cursorGap);
        AtomToolTip.SetVerticalOffset(control, y);
    }

    internal sealed record AccentStyleSet(IBrush Brush, IPen LinePen, IPen CrosshairPen, IBrush AreaBrush);
}
