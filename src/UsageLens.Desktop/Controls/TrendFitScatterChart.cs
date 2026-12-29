using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Analytics;
using UsageLens.Core.Formatting;

namespace UsageLens.Desktop.Controls;

public sealed record FitScatterSample(int StepIndex, double Value, string ModelName);

/// <summary>
/// 复刻 antigravity-usage-monitor「调用明细 → 总汇总」中的趋势拟合图：
/// 散点观测值 + LOESS 平滑拟合曲线 + 95% 置信带 + OLS 虚线线性趋势 + r / R² 统计。
/// </summary>
public sealed class TrendFitScatterChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<FitScatterSample>?> SamplesProperty =
        AvaloniaProperty.Register<TrendFitScatterChart, IReadOnlyList<FitScatterSample>?>(nameof(Samples));

    public static readonly StyledProperty<string> UnitHintProperty =
        AvaloniaProperty.Register<TrendFitScatterChart, string>(nameof(UnitHint), "tps");

    private static readonly IBrush AxisTextBrush = new SolidColorBrush(Color.FromRgb(115, 122, 134));
    private static readonly IBrush ScatterDotBrush = new SolidColorBrush(Color.FromArgb(128, 100, 125, 165));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush CiBandBrush = new SolidColorBrush(Color.FromArgb(42, 37, 99, 235));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(20, 15, 23, 42)), 1);
    private static readonly IPen LoessPen = new Pen(AccentBrush, 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen OlsPen = new Pen(new SolidColorBrush(Color.FromArgb(145, 71, 85, 105)), 1.2, new DashStyle([4, 3], 0));
    private static readonly IPen HoverRingPen = new Pen(Brushes.White, 1.8);

    private const int MaxRenderedDots = 500;

    private int _hoveredIndex = -1;
    private double[] _cachedXs = [];
    private double[] _cachedYs = [];
    private int[] _drawDotIndices = [];
    private StepRegressionResult? _cachedFit;
    private double _cachedYMax = 1.0;
    private FitRenderCache? _renderCache;
    private LegendTextCache? _legendCache;
    private FormattedText? _emptyText;

    static TrendFitScatterChart()
    {
        AffectsRender<TrendFitScatterChart>(SamplesProperty, UnitHintProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SamplesProperty || change.Property == UnitHintProperty)
        {
            _renderCache = null;
            RecomputeFitCache();
        }
    }

    private void RecomputeFitCache()
    {
        var samples = Samples;
        if (samples is null || samples.Count == 0)
        {
            _cachedXs = [];
            _cachedYs = [];
            _drawDotIndices = [];
            _cachedFit = null;
            _cachedYMax = 1.0;
            return;
        }

        var xs = new double[samples.Count];
        var ys = new double[samples.Count];
        var maxY = 0.0;
        for (var i = 0; i < samples.Count; i++)
        {
            xs[i] = i;
            ys[i] = samples[i].Value;
            if (ys[i] > maxY) maxY = ys[i];
        }

        var maxAllowed = UnitHint == "pct" ? 100.0 : double.PositiveInfinity;
        var fit = StepRegressionMath.Compute(xs, ys, 0, maxAllowed, gridSize: 48, span: 0.45);
        foreach (var gp in fit.Grid)
        {
            if (gp.CiHigh > maxY) maxY = gp.CiHigh;
        }

        // LOESS 回归使用 100% 全量样本；圆点绘制超过 500 点时均匀抽样，杜绝万级 DrawEllipse GPU 暴涨
        int[] dotIndices;
        if (samples.Count <= MaxRenderedDots)
        {
            dotIndices = new int[samples.Count];
            for (var i = 0; i < samples.Count; i++) dotIndices[i] = i;
        }
        else
        {
            dotIndices = new int[MaxRenderedDots];
            var step = (double)(samples.Count - 1) / (MaxRenderedDots - 1);
            for (var i = 0; i < MaxRenderedDots; i++)
            {
                dotIndices[i] = (int)Math.Round(i * step);
            }
        }

        _cachedXs = xs;
        _cachedYs = ys;
        _drawDotIndices = dotIndices;
        _cachedFit = fit;
        _cachedYMax = NiceCeiling(Math.Max(1.0, maxY), maxAllowed);
    }

    public IReadOnlyList<FitScatterSample>? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public string UnitHint
    {
        get => GetValue(UnitHintProperty);
        set => SetValue(UnitHintProperty, value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var samples = Samples;
        if (samples is null || samples.Count == 0)
        {
            UpdateHover(-1, null);
            return;
        }

        const double leftPad = 36;
        const double rightPad = 12;
        var plotW = Math.Max(1, Bounds.Width - leftPad - rightPad);
        var pos = e.GetPosition(this);
        var x = Math.Clamp(pos.X - leftPad, 0, plotW);
        var idx = samples.Count == 1
            ? 0
            : Math.Clamp((int)Math.Round(x / plotW * (samples.Count - 1)), 0, samples.Count - 1);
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
        var samples = Samples;
        if (_hoveredIndex >= 0 && samples is not null && _hoveredIndex < samples.Count)
        {
            var s = samples[_hoveredIndex];
            ChartTheme.SetTooltip(this, $"#{s.StepIndex} · {s.ModelName}\n{FormatVal(s.Value)}", pointer);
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
        if (bounds.Width <= 80 || bounds.Height <= 70)
        {
            return;
        }

        var samples = Samples;

        if (samples is null || samples.Count == 0)
        {
            _renderCache = null;
            var empty = _emptyText ??= new FormattedText("暂无拟合样本", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, ChartTheme.UiTypeface, 12, AxisTextBrush);
            context.DrawText(empty, new Point((bounds.Width - empty.Width) / 2, (bounds.Height - empty.Height) / 2));
            return;
        }

        const double leftPad = 36;
        const double rightPad = 12;
        const double topPad = 14;
        const double bottomPad = 42;

        var plotW = bounds.Width - leftPad - rightPad;
        var plotH = bounds.Height - topPad - bottomPad;
        if (plotW <= 10 || plotH <= 16)
        {
            return;
        }

        if (_cachedFit is null || _cachedXs.Length != samples.Count)
        {
            RecomputeFitCache();
        }

        var fit = _cachedFit!;
        var unitHint = UnitHint;
        var cache = _renderCache;
        if (cache is null
            || !ReferenceEquals(cache.Samples, samples)
            || !ReferenceEquals(cache.Fit, fit)
            || !string.Equals(cache.UnitHint, unitHint, StringComparison.Ordinal)
            || Math.Abs(cache.Width - bounds.Width) > 0.5
            || Math.Abs(cache.Height - bounds.Height) > 0.5)
        {
            cache = BuildRenderCache(samples, fit, unitHint, bounds.Width, bounds.Height, leftPad, topPad, plotW, plotH);
            _renderCache = cache;
        }

        // 水平参考线与左侧刻度
        for (var i = 0; i < cache.YGridYs.Length; i++)
        {
            var y = cache.YGridYs[i];
            context.DrawLine(GridPen, new Point(leftPad, y), new Point(leftPad + plotW, y));
            var (txt, pos) = cache.YLabels[i];
            context.DrawText(txt, pos);
        }

        if (cache.CiGeo is not null)
        {
            context.DrawGeometry(CiBandBrush, null, cache.CiGeo);
        }

        for (var k = 0; k < cache.DotPoints.Length; k++)
        {
            context.DrawEllipse(ScatterDotBrush, null, cache.DotPoints[k], 2.2, 2.2);
        }

        if (cache.OlsLine is { } ols)
        {
            context.DrawLine(OlsPen, ols.Start, ols.End);
        }

        if (cache.LoessGeo is not null)
        {
            context.DrawGeometry(null, LoessPen, cache.LoessGeo);
        }

        // 悬停高亮散点
        if (_hoveredIndex >= 0 && _hoveredIndex < samples.Count)
        {
            var maxX = Math.Max(1.0, samples.Count - 1.0);
            var hx = samples.Count == 1 ? leftPad + plotW / 2.0 : leftPad + (_cachedXs[_hoveredIndex] / maxX) * plotW;
            var hy = cache.BaseY - Math.Clamp(_cachedYs[_hoveredIndex] / _cachedYMax, 0, 1) * plotH;
            context.DrawEllipse(AccentBrush, HoverRingPen, new Point(hx, hy), 4.5, 4.5);
        }

        for (var i = 0; i < cache.XLabels.Length; i++)
        {
            var (txt, pos) = cache.XLabels[i];
            context.DrawText(txt, pos);
        }

        var legend = _legendCache ??= LegendTextCache.Create(ChartTheme.UiTypeface);
        var legendY = cache.BaseY + 23;
        var lx = leftPad;
        context.DrawEllipse(ScatterDotBrush, null, new Point(lx + 3, legendY + 6), 2.8, 2.8);
        context.DrawText(legend.Obs, new Point(lx + 9, legendY));
        lx += legend.Obs.Width + 20;

        context.DrawLine(LoessPen, new Point(lx, legendY + 6), new Point(lx + 10, legendY + 6));
        context.DrawText(legend.Loess, new Point(lx + 14, legendY));
        lx += legend.Loess.Width + 24;

        context.FillRectangle(CiBandBrush, new Rect(lx, legendY + 2, 10, 8), 2f);
        context.DrawText(legend.Ci, new Point(lx + 14, legendY));
        lx += legend.Ci.Width + 24;

        context.DrawLine(OlsPen, new Point(lx, legendY + 6), new Point(lx + 12, legendY + 6));
        context.DrawText(legend.Ols, new Point(lx + 16, legendY));

        context.DrawText(cache.StatText, cache.StatPos);
    }

    private FitRenderCache BuildRenderCache(
        IReadOnlyList<FitScatterSample> samples,
        StepRegressionResult fit,
        string unitHint,
        double width,
        double height,
        double leftPad,
        double topPad,
        double plotW,
        double plotH)
    {
        var typeface = ChartTheme.UiTypeface;
        var xs = _cachedXs;
        var ys = _cachedYs;
        var yMax = _cachedYMax;
        var baseY = topPad + plotH;

        var yGridYs = new double[3];
        var yLabels = new (FormattedText Text, Point Pos)[3];
        for (var i = 0; i <= 2; i++)
        {
            var ratio = i / 2.0;
            var y = baseY - plotH * ratio;
            yGridYs[i] = y;

            var tickVal = yMax * ratio;
            var tickStr = unitHint == "pct"
                ? string.Create(CultureInfo.InvariantCulture, $"{tickVal:F0}%")
                : string.Create(CultureInfo.InvariantCulture, $"{tickVal:F0}");
            var tickTxt = new FormattedText(tickStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, AxisTextBrush);
            yLabels[i] = (tickTxt, new Point(leftPad - tickTxt.Width - 6, y - tickTxt.Height / 2));
        }

        var maxX = Math.Max(1.0, samples.Count - 1.0);
        Point MapPt(double xVal, double yVal) => new(
            samples.Count == 1 ? leftPad + plotW / 2.0 : leftPad + (xVal / maxX) * plotW,
            baseY - Math.Clamp(yVal / yMax, 0, 1) * plotH);

        StreamGeometry? ciGeo = null;
        if (fit.Grid.Count >= 2)
        {
            ciGeo = new StreamGeometry();
            using var g = ciGeo.Open();
            g.BeginFigure(MapPt(fit.Grid[0].X, fit.Grid[0].CiHigh), true);
            for (var i = 1; i < fit.Grid.Count; i++)
            {
                g.LineTo(MapPt(fit.Grid[i].X, fit.Grid[i].CiHigh));
            }
            for (var i = fit.Grid.Count - 1; i >= 0; i--)
            {
                g.LineTo(MapPt(fit.Grid[i].X, fit.Grid[i].CiLow));
            }
            g.EndFigure(true);
        }

        var dotPoints = new Point[_drawDotIndices.Length];
        for (var k = 0; k < _drawDotIndices.Length; k++)
        {
            var i = _drawDotIndices[k];
            dotPoints[k] = MapPt(xs[i], ys[i]);
        }

        (Point Start, Point End)? olsLine = samples.Count >= 2
            ? (MapPt(0, Math.Clamp(fit.Intercept, 0, yMax)), MapPt(maxX, Math.Clamp(fit.Intercept + fit.Slope * maxX, 0, yMax)))
            : null;

        StreamGeometry? loessGeo = null;
        if (fit.Grid.Count >= 2)
        {
            loessGeo = new StreamGeometry();
            using var g = loessGeo.Open();
            g.BeginFigure(MapPt(fit.Grid[0].X, fit.Grid[0].Fit), false);
            for (var i = 1; i < fit.Grid.Count; i++)
            {
                g.LineTo(MapPt(fit.Grid[i].X, fit.Grid[i].Fit));
            }
            g.EndFigure(false);
        }

        var tickCount = Math.Min(samples.Count, 6);
        var xLabels = new (FormattedText Text, Point Pos)[tickCount];
        for (var k = 0; k < tickCount; k++)
        {
            var idx = tickCount == 1 ? 0 : (int)Math.Round((double)k / (tickCount - 1) * (samples.Count - 1));
            var p = MapPt(xs[idx], 0);
            var txt = new FormattedText($"#{samples[idx].StepIndex}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, AxisTextBrush);
            var tx = Math.Clamp(p.X - txt.Width / 2, leftPad, leftPad + plotW - txt.Width);
            xLabels[k] = (txt, new Point(tx, baseY + 4));
        }

        var statStr = string.Create(CultureInfo.InvariantCulture, $"r = {fit.R:F2} · R² = {fit.R2:F2}");
        var statText = new FormattedText(statStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush);
        var statPos = new Point(leftPad + plotW - statText.Width, baseY + 23);

        return new FitRenderCache(samples, fit, unitHint, width, height, baseY, yGridYs, yLabels, ciGeo, dotPoints, olsLine, loessGeo, xLabels, statText, statPos);
    }

    private sealed record FitRenderCache(
        IReadOnlyList<FitScatterSample> Samples,
        StepRegressionResult Fit,
        string UnitHint,
        double Width,
        double Height,
        double BaseY,
        double[] YGridYs,
        (FormattedText Text, Point Pos)[] YLabels,
        StreamGeometry? CiGeo,
        Point[] DotPoints,
        (Point Start, Point End)? OlsLine,
        StreamGeometry? LoessGeo,
        (FormattedText Text, Point Pos)[] XLabels,
        FormattedText StatText,
        Point StatPos);

    private sealed record LegendTextCache(FormattedText Obs, FormattedText Loess, FormattedText Ci, FormattedText Ols)
    {
        public static LegendTextCache Create(Typeface typeface) => new(
            new FormattedText("观测值", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush),
            new FormattedText("LOESS 拟合", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush),
            new FormattedText("95% CI", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush),
            new FormattedText("OLS 线性", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10.5, AxisTextBrush));
    }

    private static double NiceCeiling(double value, double cap)
    {
        if (double.IsFinite(cap) && value >= cap * 0.85)
        {
            return cap;
        }

        var exp = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, value))));
        var norm = value / exp;
        var nice = norm <= 1.2 ? 1.2 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
        var res = nice * exp;
        return double.IsFinite(cap) ? Math.Min(cap, res) : res;
    }

    private string FormatVal(double v) => UnitHint switch
    {
        "sec" => UsageFormatters.FormatDuration(v),
        "pct" => string.Create(CultureInfo.InvariantCulture, $"{v:F1}%"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{v:F1} tok/s")
    };
}
