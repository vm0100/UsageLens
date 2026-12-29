using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 复刻 antigravity-usage-monitor 的平滑蓝色面积趋势曲线（虚线网格 + 峰值浮标 + 悬停十字线与详情提示）。
/// </summary>
public sealed class UsageTrendChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<TrendBucket>?> BucketsProperty =
        AvaloniaProperty.Register<UsageTrendChart, IReadOnlyList<TrendBucket>?>(nameof(Buckets));

    private static readonly IBrush AxisTextBrush = new SolidColorBrush(Color.FromRgb(115, 122, 134));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush PeakBadgeBg = new SolidColorBrush(Color.FromArgb(24, 37, 99, 235));
    private static readonly IBrush PeakBadgeText = new SolidColorBrush(Color.FromRgb(30, 41, 59));
    private static readonly IPen DashedGridPen = new Pen(new SolidColorBrush(Color.FromArgb(22, 15, 23, 42)), 1, new DashStyle([3, 3], 0));
    private static readonly IPen CrosshairPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 37, 99, 235)), 1, new DashStyle([3, 3], 0));
    private static readonly IPen LinePen = new Pen(AccentBrush, 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen DotHaloPen = new Pen(Brushes.White, 2.0);
    private static readonly IBrush AreaBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.FromArgb(62, 37, 99, 235), 0),
            new GradientStop(Color.FromArgb(6, 37, 99, 235), 1)
        ]
    };

    private int _hoveredIndex = -1;
    private TrendRenderCache? _renderCache;
    private FormattedText? _emptyText;

    static UsageTrendChart()
    {
        AffectsRender<UsageTrendChart>(BucketsProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BucketsProperty)
        {
            _renderCache = null;
        }
    }

    public IReadOnlyList<TrendBucket>? Buckets
    {
        get => GetValue(BucketsProperty);
        set => SetValue(BucketsProperty, value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var buckets = Buckets;
        if (buckets is null || buckets.Count == 0)
        {
            UpdateHover(-1, null);
            return;
        }

        const double padX = 14;
        var plotW = Math.Max(1, Bounds.Width - padX * 2);
        var pos = e.GetPosition(this);
        var x = Math.Clamp(pos.X - padX, 0, plotW);
        var idx = buckets.Count == 1
            ? 0
            : Math.Clamp((int)Math.Round(x / plotW * (buckets.Count - 1)), 0, buckets.Count - 1);
        UpdateHover(idx, pos);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(-1, null);
    }

    private void UpdateHover(int nextIndex, Point? pointer)
    {
        if (_hoveredIndex == nextIndex)
        {
            if (nextIndex >= 0 && pointer is { } pt)
            {
                ChartTheme.UpdateTooltipPosition(this, pt);
            }
            return;
        }

        _hoveredIndex = nextIndex;
        var buckets = Buckets;
        if (_hoveredIndex >= 0 && buckets is not null && _hoveredIndex < buckets.Count)
        {
            var b = buckets[_hoveredIndex];
            ChartTheme.SetTooltip(
                this,
                $"{b.Label}\n总计: {UsageFormatters.FormatTokens(b.TotalTokens)}（{b.CallCount} 次）\n缓存: {UsageFormatters.FormatTokens(b.CacheReadTokens)} ({UsageFormatters.FormatPercent(b.CacheHitPercent)})\n输入: {UsageFormatters.FormatTokens(b.InputTokens)} · 输出: {UsageFormatters.FormatTokens(b.OutputTokens)}\n均速: {UsageFormatters.FormatSpeed(b.AvgTokPerSec)} · 首字: {UsageFormatters.FormatDuration(b.AvgTtftSec)}",
                pointer);
        }
        else
        {
            ChartTheme.SetTooltip(this, null);
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = Bounds;
        if (bounds.Width <= 80 || bounds.Height <= 60)
        {
            return;
        }

        var buckets = Buckets;

        if (buckets is null || buckets.Count == 0)
        {
            _renderCache = null;
            var emptyText = _emptyText ??= new FormattedText("暂无趋势数据", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, ChartTheme.UiTypeface, 12, AxisTextBrush);
            context.DrawText(emptyText, new Point((bounds.Width - emptyText.Width) / 2, (bounds.Height - emptyText.Height) / 2));
            return;
        }

        const double leftPad = 12;
        const double rightPad = 12;
        const double topPad = 28;
        const double bottomPad = 24;

        var plotW = bounds.Width - leftPad - rightPad;
        var plotH = bounds.Height - topPad - bottomPad;
        if (plotW <= 10 || plotH <= 10)
        {
            return;
        }

        var cache = _renderCache;
        if (cache is null
            || !ReferenceEquals(cache.Buckets, buckets)
            || Math.Abs(cache.Width - bounds.Width) > 0.5
            || Math.Abs(cache.Height - bounds.Height) > 0.5)
        {
            cache = BuildRenderCache(buckets, bounds.Width, bounds.Height, leftPad, topPad, plotW, plotH);
            _renderCache = cache;
        }

        // 虚线横向与纵向网格
        for (var i = 0; i <= 3; i++)
        {
            var y = topPad + plotH * i / 3.0;
            context.DrawLine(DashedGridPen, new Point(leftPad, y), new Point(leftPad + plotW, y));
        }
        for (var i = 1; i <= 4; i++)
        {
            var x = leftPad + plotW * i / 5.0;
            context.DrawLine(DashedGridPen, new Point(x, topPad), new Point(x, topPad + plotH));
        }

        if (cache.PeakText is not null)
        {
            context.FillRectangle(PeakBadgeBg, cache.PeakPillRect, 6f);
            context.DrawText(cache.PeakText, cache.PeakTextPos);
        }

        context.DrawGeometry(AreaBrush, null, cache.AreaGeo);
        context.DrawGeometry(null, LinePen, cache.LineGeo);

        // 悬停十字线与焦点圆点
        if (_hoveredIndex >= 0 && _hoveredIndex < cache.Points.Length)
        {
            var hp = cache.Points[_hoveredIndex];
            context.DrawLine(CrosshairPen, new Point(hp.X, topPad), new Point(hp.X, cache.BaseY));
            context.DrawEllipse(AccentBrush, DotHaloPen, hp, 4.5, 4.5);
        }

        for (var i = 0; i < cache.XLabels.Length; i++)
        {
            var (txt, pos) = cache.XLabels[i];
            context.DrawText(txt, pos);
        }
    }

    private static TrendRenderCache BuildRenderCache(
        IReadOnlyList<TrendBucket> buckets,
        double width,
        double height,
        double leftPad,
        double topPad,
        double plotW,
        double plotH)
    {
        var typeface = ChartTheme.UiTypeface;
        var peakIdx = 0;
        var maxVal = 0L;
        for (var i = 0; i < buckets.Count; i++)
        {
            if (buckets[i].TotalTokens > maxVal)
            {
                maxVal = buckets[i].TotalTokens;
                peakIdx = i;
            }
        }
        var scaleMax = Math.Max(1L, maxVal);

        FormattedText? peakText = null;
        Rect peakPillRect = default;
        Point peakTextPos = default;
        if (maxVal > 0)
        {
            var peakLabel = $"峰值 {buckets[peakIdx].Label} · {UsageFormatters.FormatTokensCompact(maxVal)}";
            peakText = new FormattedText(peakLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, PeakBadgeText);
            var pillW = peakText.Width + 14;
            var pillH = peakText.Height + 6;
            var pillX = leftPad + plotW - pillW;
            const double pillY = 2.0;
            peakPillRect = new Rect(pillX, pillY, pillW, pillH);
            peakTextPos = new Point(pillX + 7, pillY + 3);
        }

        var count = buckets.Count;
        var pts = new Point[count];
        for (var i = 0; i < count; i++)
        {
            var x = count == 1 ? leftPad + plotW / 2.0 : leftPad + plotW * i / (count - 1.0);
            var y = topPad + plotH - (double)buckets[i].TotalTokens / scaleMax * plotH;
            pts[i] = new Point(x, y);
        }

        var baseY = topPad + plotH;

        var lineGeo = new StreamGeometry();
        var areaGeo = new StreamGeometry();
        using (var lg = lineGeo.Open())
        using (var ag = areaGeo.Open())
        {
            lg.BeginFigure(pts[0], false);
            ag.BeginFigure(new Point(pts[0].X, baseY), true);
            ag.LineTo(pts[0]);

            for (var i = 0; i < count - 1; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                var midX = (p0.X + p1.X) / 2.0;
                lg.CubicBezierTo(new Point(midX, p0.Y), new Point(midX, p1.Y), p1);
                ag.CubicBezierTo(new Point(midX, p0.Y), new Point(midX, p1.Y), p1);
            }

            ag.LineTo(new Point(pts[^1].X, baseY));
            ag.EndFigure(true);
            lg.EndFigure(false);
        }

        var labelCount = Math.Min(count, Math.Max(2, (int)(plotW / 92)));
        var xLabels = new (FormattedText Text, Point Pos)[labelCount];
        for (var k = 0; k < labelCount; k++)
        {
            var idx = labelCount == 1 ? 0 : (int)Math.Round((double)k / (labelCount - 1) * (count - 1));
            var txt = new FormattedText(buckets[idx].Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush);
            var tx = Math.Clamp(pts[idx].X - txt.Width / 2, leftPad, leftPad + plotW - txt.Width);
            xLabels[k] = (txt, new Point(tx, baseY + 6));
        }

        return new TrendRenderCache(buckets, width, height, baseY, pts, lineGeo, areaGeo, peakText, peakPillRect, peakTextPos, xLabels);
    }

    private sealed record TrendRenderCache(
        IReadOnlyList<TrendBucket> Buckets,
        double Width,
        double Height,
        double BaseY,
        Point[] Points,
        StreamGeometry LineGeo,
        StreamGeometry AreaGeo,
        FormattedText? PeakText,
        Rect PeakPillRect,
        Point PeakTextPos,
        (FormattedText Text, Point Pos)[] XLabels);
}
