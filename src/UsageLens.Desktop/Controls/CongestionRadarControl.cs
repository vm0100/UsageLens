using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 复刻 antigravity-usage-monitor 的 24 小时模型拥堵雷达矩阵（本地 TTFT 基准评分，纯离线）。
/// </summary>
public sealed class CongestionRadarControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<ModelCongestionRow>?> RowsProperty =
        AvaloniaProperty.Register<CongestionRadarControl, IReadOnlyList<ModelCongestionRow>?>(nameof(Rows));

    public static readonly StyledProperty<bool> HeaderOnlyProperty =
        AvaloniaProperty.Register<CongestionRadarControl, bool>(nameof(HeaderOnly));

    public static readonly StyledProperty<bool> ShowHeaderProperty =
        AvaloniaProperty.Register<CongestionRadarControl, bool>(nameof(ShowHeader), true);

    private static readonly IBrush PrimaryTextBrush = new SolidColorBrush(Color.FromRgb(31, 35, 41));
    private static readonly IBrush MutedTextBrush = new SolidColorBrush(Color.FromRgb(115, 122, 134));
    private static readonly IBrush EmptyCellBrush = new SolidColorBrush(Color.FromRgb(238, 241, 246));
    private static readonly IBrush SmoothCellBrush = new SolidColorBrush(Color.Parse("#34B368"));
    private static readonly IBrush SlowCellBrush = new SolidColorBrush(Color.Parse("#E6991A"));
    private static readonly IBrush CongestedCellBrush = new SolidColorBrush(Color.Parse("#E34D42"));
    private static readonly IPen HoverBorderPen = new Pen(new SolidColorBrush(Color.Parse("#2563EB")), 1.4);

    private static readonly int[] HourTicks = [0, 6, 12, 18, 23];

    private const double HeaderHeight = 20;
    private const double RowHeight = 26;
    private const double LeftColWidth = 148;
    private const double RightColWidth = 46;

    private int _hoverRow = -1;
    private int _hoverHour = -1;
    private HeaderTextCache? _headerTextCache;
    private RowTextCache? _rowTextCache;
    private FormattedText? _emptyText;

    static CongestionRadarControl()
    {
        AffectsMeasure<CongestionRadarControl>(RowsProperty, HeaderOnlyProperty, ShowHeaderProperty);
        AffectsRender<CongestionRadarControl>(RowsProperty, HeaderOnlyProperty, ShowHeaderProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowsProperty)
        {
            _rowTextCache = null;
        }
    }

    public IReadOnlyList<ModelCongestionRow>? Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    public bool HeaderOnly
    {
        get => GetValue(HeaderOnlyProperty);
        set => SetValue(HeaderOnlyProperty, value);
    }

    public bool ShowHeader
    {
        get => GetValue(ShowHeaderProperty);
        set => SetValue(ShowHeaderProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        if (HeaderOnly)
        {
            return new Size(w, HeaderHeight);
        }

        var count = Rows?.Count ?? 0;
        var topH = ShowHeader ? HeaderHeight : 0;
        var h = count == 0 ? 32 : topH + count * RowHeight + 4;
        return new Size(w, h);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (HeaderOnly)
        {
            return;
        }

        var rows = Rows;
        if (rows is null || rows.Count == 0)
        {
            UpdateHover(-1, -1, null);
            return;
        }

        var topH = ShowHeader ? HeaderHeight : 0;
        var pt = e.GetPosition(this);
        var matrixW = Bounds.Width - LeftColWidth - RightColWidth - 12;
        if (matrixW <= 24 || pt.Y < topH || pt.X < LeftColWidth || pt.X > LeftColWidth + matrixW)
        {
            UpdateHover(-1, -1, null);
            return;
        }

        var rowIdx = (int)((pt.Y - topH) / RowHeight);
        var hourIdx = (int)((pt.X - LeftColWidth) / (matrixW / 24.0));
        if (rowIdx < 0 || rowIdx >= rows.Count || hourIdx < 0 || hourIdx >= 24)
        {
            UpdateHover(-1, -1, null);
            return;
        }

        UpdateHover(rowIdx, hourIdx, pt);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(-1, -1, null);
    }

    private void UpdateHover(int rowIdx, int hourIdx, Point? pointer)
    {
        if (_hoverRow == rowIdx && _hoverHour == hourIdx)
        {
            if (rowIdx >= 0 && pointer is { } pt)
            {
                ChartTheme.UpdateTooltipPosition(this, pt);
            }
            return;
        }

        _hoverRow = rowIdx;
        _hoverHour = hourIdx;

        var rows = Rows;
        if (_hoverRow >= 0 && rows is not null && _hoverRow < rows.Count && _hoverHour is >= 0 and < 24)
        {
            var row = rows[_hoverRow];
            var cell = row.Hourly[_hoverHour];
            var tierLabel = cell.Tier switch
            {
                CongestionTier.Smooth => "流畅",
                CongestionTier.Slow => "偏慢",
                CongestionTier.Congested => "拥堵",
                _ => "无样本"
            };
            var tip = cell.CallCount == 0
                ? $"{row.ModelDisplayName} · {_hoverHour:D2}:00–{_hoverHour:D2}:59\n无样本"
                : $"{row.ModelDisplayName} · {_hoverHour:D2}:00–{_hoverHour:D2}:59\n状态: {tierLabel}（{cell.CallCount} 次）\n平均首字: {UsageFormatters.FormatDuration(cell.AvgTtftSec)} · 基准: {UsageFormatters.FormatDuration(row.BaselineTtftSec)}\n平均速度: {UsageFormatters.FormatSpeed(cell.AvgTokPerSec)}";
            ChartTheme.SetTooltip(this, tip, pointer);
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
        var typeface = ChartTheme.UiTypeface;

        var matrixW = Math.Max(120, Bounds.Width - LeftColWidth - RightColWidth - 12);
        var cellSlot = matrixW / 24.0;
        var cellW = Math.Max(4, cellSlot - 3);
        var cellH = 14.0;

        if (HeaderOnly || ShowHeader)
        {
            var header = _headerTextCache ??= HeaderTextCache.Create(typeface);
            context.DrawText(header.ModelHead, new Point(0, 2));
            for (var i = 0; i < HourTicks.Length; i++)
            {
                var hx = LeftColWidth + HourTicks[i] * cellSlot;
                context.DrawText(header.HourHeads[i], new Point(hx, 2));
            }

            context.DrawText(header.BaseHead, new Point(Bounds.Width - header.BaseHead.Width, 2));

            if (HeaderOnly)
            {
                return;
            }
        }

        var rows = Rows;
        if (rows is null || rows.Count == 0)
        {
            _rowTextCache = null;
            var empty = _emptyText ??= new FormattedText("暂无延迟样本", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, MutedTextBrush);
            context.DrawText(empty, new Point(0, 8));
            return;
        }

        var rowTexts = _rowTextCache;
        if (rowTexts is null || !ReferenceEquals(rowTexts.Rows, rows))
        {
            rowTexts = RowTextCache.Create(rows, typeface);
            _rowTextCache = rowTexts;
        }

        var topH = ShowHeader ? HeaderHeight : 0;

        // 逐行绘制 24 小时矩阵
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var rowY = topH + r * RowHeight;
            var nameText = rowTexts.Names[r];
            context.DrawText(nameText, new Point(0, rowY + (RowHeight - nameText.Height) / 2));

            var cellY = rowY + (RowHeight - cellH) / 2;
            for (var h = 0; h < 24 && h < row.Hourly.Count; h++)
            {
                var cell = row.Hourly[h];
                var cx = LeftColWidth + h * cellSlot;
                var rect = new Rect(cx, cellY, cellW, cellH);
                var brush = cell.Tier switch
                {
                    CongestionTier.Smooth => SmoothCellBrush,
                    CongestionTier.Slow => SlowCellBrush,
                    CongestionTier.Congested => CongestedCellBrush,
                    _ => EmptyCellBrush
                };
                context.FillRectangle(brush, rect, 3f);

                if (r == _hoverRow && h == _hoverHour)
                {
                    context.DrawRectangle(null, HoverBorderPen, new RoundedRect(rect, 3.5));
                }
            }

            var baseVal = rowTexts.Baselines[r];
            context.DrawText(baseVal, new Point(Bounds.Width - baseVal.Width, rowY + (RowHeight - baseVal.Height) / 2));
        }
    }

    private sealed record HeaderTextCache(FormattedText ModelHead, FormattedText BaseHead, FormattedText[] HourHeads)
    {
        public static HeaderTextCache Create(Typeface typeface)
        {
            var hourHeads = new FormattedText[HourTicks.Length];
            for (var i = 0; i < HourTicks.Length; i++)
            {
                hourHeads[i] = new FormattedText($"{HourTicks[i]:D2}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, MutedTextBrush);
            }

            return new HeaderTextCache(
                new FormattedText("模型", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11, MutedTextBrush),
                new FormattedText("基准", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11, MutedTextBrush),
                hourHeads);
        }
    }

    private sealed record RowTextCache(IReadOnlyList<ModelCongestionRow> Rows, FormattedText[] Names, FormattedText[] Baselines)
    {
        public static RowTextCache Create(IReadOnlyList<ModelCongestionRow> rows, Typeface typeface)
        {
            var names = new FormattedText[rows.Count];
            var baselines = new FormattedText[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                names[i] = new FormattedText(row.ModelDisplayName, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, PrimaryTextBrush)
                {
                    MaxTextWidth = LeftColWidth - 10,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };

                var baseStr = row.BaselineTtftSec.HasValue
                    ? string.Create(CultureInfo.InvariantCulture, $"{row.BaselineTtftSec.Value:F1}s")
                    : "—";
                baselines[i] = new FormattedText(baseStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, MutedTextBrush);
            }

            return new RowTextCache(rows, names, baselines);
        }
    }
}
