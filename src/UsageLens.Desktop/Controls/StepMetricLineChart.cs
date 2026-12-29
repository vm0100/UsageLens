using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Formatting;

namespace UsageLens.Desktop.Controls;

public sealed record StepChartPoint(
    int StepIndex,
    string Label,
    double Value,
    string PrimaryDetail,
    string SecondaryDetail);

/// <summary>
/// 复刻 antigravity-usage-monitor「调用明细 → 总汇总」顶部的平滑蓝色面积走势图（带峰值浮标与悬停十字线）。
/// </summary>
public sealed class StepMetricLineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<StepChartPoint>?> PointsProperty =
        AvaloniaProperty.Register<StepMetricLineChart, IReadOnlyList<StepChartPoint>?>(nameof(Points));

    public static readonly StyledProperty<string> AccentColorHexProperty =
        AvaloniaProperty.Register<StepMetricLineChart, string>(nameof(AccentColorHex), "#2563EB");

    public static readonly StyledProperty<string> UnitHintProperty =
        AvaloniaProperty.Register<StepMetricLineChart, string>(nameof(UnitHint), "tokens");

    private static readonly IBrush AxisTextBrush = new SolidColorBrush(Color.FromRgb(115, 122, 134));
    private static readonly IBrush PeakBadgeBg = new SolidColorBrush(Color.FromArgb(24, 37, 99, 235));
    private static readonly IBrush PeakBadgeText = new SolidColorBrush(Color.FromRgb(30, 41, 59));
    private static readonly IPen DashedGridPen = new Pen(new SolidColorBrush(Color.FromArgb(22, 15, 23, 42)), 1, new DashStyle([3, 3], 0));
    private static readonly IPen DotHaloPen = new Pen(Brushes.White, 2.0);

    private const int MaxRenderedPoints = 240;

    private int _hoveredIndex = -1;
    private StepChartPoint[] _displayPoints = [];
    private int _displayPeakIndex;
    private double _displayMaxVal;
    private StepLineRenderCache? _renderCache;
    private FormattedText? _emptyText;

    static StepMetricLineChart()
    {
        AffectsRender<StepMetricLineChart>(PointsProperty, AccentColorHexProperty, UnitHintProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PointsProperty)
        {
            _renderCache = null;
            RebuildDisplayPoints();
        }
        else if (change.Property == UnitHintProperty)
        {
            _renderCache = null;
        }
    }

    private void RebuildDisplayPoints()
    {
        var raw = Points;
        if (raw is null || raw.Count == 0)
        {
            _displayPoints = [];
            _displayPeakIndex = 0;
            _displayMaxVal = 0;
            return;
        }

        if (raw.Count <= MaxRenderedPoints)
        {
            var copy = new StepChartPoint[raw.Count];
            var peakIdx = 0;
            var maxVal = 0.0;
            for (var i = 0; i < raw.Count; i++)
            {
                copy[i] = raw[i];
                if (raw[i].Value > maxVal)
                {
                    maxVal = raw[i].Value;
                    peakIdx = i;
                }
            }
            _displayPoints = copy;
            _displayPeakIndex = peakIdx;
            _displayMaxVal = maxVal;
            return;
        }

        // 大样本像素级分桶抽稀：保留首尾与每桶最大值，防止万级贝塞尔段撑爆 Skia GPU 内存
        var sampled = new StepChartPoint[MaxRenderedPoints];
        sampled[0] = raw[0];
        sampled[MaxRenderedPoints - 1] = raw[^1];
        var innerSlots = MaxRenderedPoints - 2;
        var bucketSize = (double)(raw.Count - 2) / innerSlots;

        for (var b = 0; b < innerSlots; b++)
        {
            var start = 1 + (int)Math.Floor(b * bucketSize);
            var end = Math.Min(raw.Count - 1, 1 + (int)Math.Floor((b + 1) * bucketSize));
            if (end <= start) end = start + 1;

            var best = raw[start];
            for (var j = start + 1; j < end; j++)
            {
                if (raw[j].Value > best.Value)
                {
                    best = raw[j];
                }
            }
            sampled[b + 1] = best;
        }

        var dPeakIdx = 0;
        var dMaxVal = 0.0;
        for (var i = 0; i < sampled.Length; i++)
        {
            if (sampled[i].Value > dMaxVal)
            {
                dMaxVal = sampled[i].Value;
                dPeakIdx = i;
            }
        }

        _displayPoints = sampled;
        _displayPeakIndex = dPeakIdx;
        _displayMaxVal = dMaxVal;
    }

    public IReadOnlyList<StepChartPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public string AccentColorHex
    {
        get => GetValue(AccentColorHexProperty);
        set => SetValue(AccentColorHexProperty, value);
    }

    public string UnitHint
    {
        get => GetValue(UnitHintProperty);
        set => SetValue(UnitHintProperty, value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var points = _displayPoints;
        if (points.Length == 0)
        {
            UpdateHover(-1, null);
            return;
        }

        const double padX = 12;
        var plotW = Math.Max(1, Bounds.Width - padX * 2);
        var pos = e.GetPosition(this);
        var x = Math.Clamp(pos.X - padX, 0, plotW);
        var idx = points.Length == 1
            ? 0
            : Math.Clamp((int)Math.Round(x / plotW * (points.Length - 1)), 0, points.Length - 1);
        UpdateHover(idx, pos);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(-1, null);
    }

    private void UpdateHover(int next, Point? pointer)
    {
        if (_hoveredIndex == next)
        {
            if (next >= 0 && pointer is { } pt)
            {
                ChartTheme.UpdateTooltipPosition(this, pt);
            }
            return;
        }

        _hoveredIndex = next;
        var points = _displayPoints;
        if (_hoveredIndex >= 0 && _hoveredIndex < points.Length)
        {
            var p = points[_hoveredIndex];
            ChartTheme.SetTooltip(this, $"#{p.StepIndex} · {p.Label}\n{p.PrimaryDetail}\n{p.SecondaryDetail}", pointer);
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
        if (bounds.Width <= 80 || bounds.Height <= 55)
        {
            return;
        }

        var points = _displayPoints;

        if (points.Length == 0)
        {
            _renderCache = null;
            var empty = _emptyText ??= new FormattedText("暂无走势样本", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, ChartTheme.UiTypeface, 12, AxisTextBrush);
            context.DrawText(empty, new Point((bounds.Width - empty.Width) / 2, (bounds.Height - empty.Height) / 2));
            return;
        }

        var styles = ChartTheme.GetAccentStyles(AccentColorHex);

        const double leftPad = 12;
        const double rightPad = 12;
        const double topPad = 26;
        const double bottomPad = 22;

        var plotW = bounds.Width - leftPad - rightPad;
        var plotH = bounds.Height - topPad - bottomPad;
        if (plotW <= 10 || plotH <= 10)
        {
            return;
        }

        var unitHint = UnitHint;
        var cache = _renderCache;
        if (cache is null
            || !ReferenceEquals(cache.Points, points)
            || !string.Equals(cache.UnitHint, unitHint, StringComparison.Ordinal)
            || Math.Abs(cache.Width - bounds.Width) > 0.5
            || Math.Abs(cache.Height - bounds.Height) > 0.5)
        {
            cache = BuildRenderCache(points, unitHint, bounds.Width, bounds.Height, leftPad, topPad, plotW, plotH);
            _renderCache = cache;
        }

        for (var i = 0; i <= 3; i++)
        {
            var y = topPad + plotH * i / 3.0;
            context.DrawLine(DashedGridPen, new Point(leftPad, y), new Point(leftPad + plotW, y));
        }

        context.FillRectangle(PeakBadgeBg, cache.PeakPillRect, 6f);
        context.DrawText(cache.PeakText, cache.PeakTextPos);

        context.DrawGeometry(styles.AreaBrush, null, cache.AreaGeo);
        context.DrawGeometry(null, styles.LinePen, cache.LineGeo);

        if (_hoveredIndex >= 0 && _hoveredIndex < cache.ScreenPts.Length)
        {
            var hp = cache.ScreenPts[_hoveredIndex];
            context.DrawLine(styles.CrosshairPen, new Point(hp.X, topPad), new Point(hp.X, cache.BaseY));
            context.DrawEllipse(styles.Brush, DotHaloPen, hp, 4.5, 4.5);
        }

        for (var i = 0; i < cache.XLabels.Length; i++)
        {
            var (txt, pos) = cache.XLabels[i];
            context.DrawText(txt, pos);
        }
    }

    private StepLineRenderCache BuildRenderCache(
        StepChartPoint[] points,
        string unitHint,
        double width,
        double height,
        double leftPad,
        double topPad,
        double plotW,
        double plotH)
    {
        var typeface = ChartTheme.UiTypeface;
        var peakIdx = _displayPeakIndex;
        var maxVal = _displayMaxVal;
        var scaleMax = Math.Max(1e-6, maxVal);

        var peakTextStr = $"峰值 #{points[peakIdx].StepIndex} · {FormatAxisValue(maxVal)}";
        var peakText = new FormattedText(peakTextStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, PeakBadgeText);
        var pillW = peakText.Width + 14;
        var pillH = peakText.Height + 6;
        var peakPillRect = new Rect(leftPad + plotW - pillW, 1, pillW, pillH);
        var peakTextPos = new Point(leftPad + plotW - pillW + 7, 4);

        var count = points.Length;
        var screenPts = new Point[count];
        for (var i = 0; i < count; i++)
        {
            var x = count == 1 ? leftPad + plotW / 2.0 : leftPad + plotW * i / (count - 1.0);
            var y = topPad + plotH - (points[i].Value / scaleMax) * plotH;
            screenPts[i] = new Point(x, y);
        }

        var baseY = topPad + plotH;
        var lineGeo = new StreamGeometry();
        var areaGeo = new StreamGeometry();
        using (var lg = lineGeo.Open())
        using (var ag = areaGeo.Open())
        {
            lg.BeginFigure(screenPts[0], false);
            ag.BeginFigure(new Point(screenPts[0].X, baseY), true);
            ag.LineTo(screenPts[0]);

            for (var i = 0; i < count - 1; i++)
            {
                var p0 = screenPts[i];
                var p1 = screenPts[i + 1];
                var midX = (p0.X + p1.X) / 2.0;
                lg.CubicBezierTo(new Point(midX, p0.Y), new Point(midX, p1.Y), p1);
                ag.CubicBezierTo(new Point(midX, p0.Y), new Point(midX, p1.Y), p1);
            }

            ag.LineTo(new Point(screenPts[^1].X, baseY));
            ag.EndFigure(true);
            lg.EndFigure(false);
        }

        var tickCount = Math.Min(count, 6);
        var xLabels = new (FormattedText Text, Point Pos)[tickCount];
        for (var k = 0; k < tickCount; k++)
        {
            var idx = tickCount == 1 ? 0 : (int)Math.Round((double)k / (tickCount - 1) * (count - 1));
            var txt = new FormattedText($"#{points[idx].StepIndex}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush);
            var tx = Math.Clamp(screenPts[idx].X - txt.Width / 2, leftPad, leftPad + plotW - txt.Width);
            xLabels[k] = (txt, new Point(tx, baseY + 5));
        }

        return new StepLineRenderCache(points, unitHint, width, height, baseY, screenPts, lineGeo, areaGeo, peakText, peakPillRect, peakTextPos, xLabels);
    }

    private sealed record StepLineRenderCache(
        StepChartPoint[] Points,
        string UnitHint,
        double Width,
        double Height,
        double BaseY,
        Point[] ScreenPts,
        StreamGeometry LineGeo,
        StreamGeometry AreaGeo,
        FormattedText PeakText,
        Rect PeakPillRect,
        Point PeakTextPos,
        (FormattedText Text, Point Pos)[] XLabels);

    private string FormatAxisValue(double value) => UnitHint switch
    {
        "tps" => string.Create(CultureInfo.InvariantCulture, $"{value:F1} tok/s"),
        "sec" => UsageFormatters.FormatDuration(value),
        _ => UsageFormatters.FormatTokensCompact((long)Math.Round(value))
    };
}
