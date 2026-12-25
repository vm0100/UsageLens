using Avalonia;
using Avalonia.Media;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 图表共享字体与画刷缓存，避免自定义控件在 Render 热路径重复分配 Typeface / Brush / Pen。
/// </summary>
internal static class ChartTheme
{
    public static readonly Typeface UiTypeface = new("PingFang SC, SF Pro Text");
    public static readonly Typeface BoldTypeface = new("PingFang SC, SF Pro Text", FontStyle.Normal, FontWeight.SemiBold);
    public static readonly Typeface MonoTypeface = new("SF Mono, Menlo, PingFang SC");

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

    internal sealed record AccentStyleSet(IBrush Brush, IPen LinePen, IPen CrosshairPen, IBrush AreaBrush);
}
