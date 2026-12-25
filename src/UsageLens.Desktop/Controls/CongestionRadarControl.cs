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

    static CongestionRadarControl()
    {
        AffectsMeasure<CongestionRadarControl>(RowsProperty);
        AffectsRender<CongestionRadarControl>(RowsProperty);
    }

    public IReadOnlyList<ModelCongestionRow>? Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Rows?.Count ?? 0;
        var h = count == 0 ? 36 : HeaderHeight + count * RowHeight + 4;
        var w = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        return new Size(w, h);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var rows = Rows;
        if (rows is null || rows.Count == 0)
        {
            UpdateHover(-1, -1);
            return;
        }

        var pt = e.GetPosition(this);
        var matrixW = Bounds.Width - LeftColWidth - RightColWidth - 12;
        if (matrixW <= 24 || pt.Y < HeaderHeight || pt.X < LeftColWidth || pt.X > LeftColWidth + matrixW)
        {
            UpdateHover(-1, -1);
            return;
        }

        var rowIdx = (int)((pt.Y - HeaderHeight) / RowHeight);
        var hourIdx = (int)((pt.X - LeftColWidth) / (matrixW / 24.0));
        if (rowIdx < 0 || rowIdx >= rows.Count || hourIdx < 0 || hourIdx >= 24)
        {
            UpdateHover(-1, -1);
            return;
        }

        UpdateHover(rowIdx, hourIdx);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(-1, -1);
    }

    private void UpdateHover(int rowIdx, int hourIdx)
    {
        if (_hoverRow == rowIdx && _hoverHour == hourIdx)
        {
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
            ToolTip.SetTip(this, tip);
        }
        else
        {
            ToolTip.SetTip(this, null);
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var rows = Rows;
        var typeface = ChartTheme.UiTypeface;
        var monoTypeface = ChartTheme.MonoTypeface;

        if (rows is null || rows.Count == 0)
        {
            var empty = new FormattedText("暂无延迟样本", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, MutedTextBrush);
            context.DrawText(empty, new Point(0, 8));
            return;
        }

        var matrixW = Math.Max(120, Bounds.Width - LeftColWidth - RightColWidth - 12);
        var cellSlot = matrixW / 24.0;
        var cellW = Math.Max(4, cellSlot - 3);
        var cellH = 14.0;

        // 顶部列标题：模型 | 00 06 12 18 23 | 基准
        context.DrawText(new FormattedText("模型", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11, MutedTextBrush), new Point(0, 2));
        foreach (var h in HourTicks)
        {
            var hx = LeftColWidth + h * cellSlot;
            var ht = new FormattedText($"{h:D2}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, monoTypeface, 10.5, MutedTextBrush);
            context.DrawText(ht, new Point(hx, 2));
        }

        var baseHead = new FormattedText("基准", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11, MutedTextBrush);
        context.DrawText(baseHead, new Point(Bounds.Width - baseHead.Width, 2));

        // 逐行绘制 24 小时矩阵
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var rowY = HeaderHeight + r * RowHeight;
            var nameText = new FormattedText(row.ModelDisplayName, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, PrimaryTextBrush)
            {
                MaxTextWidth = LeftColWidth - 10,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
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

            var baseStr = row.BaselineTtftSec.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{row.BaselineTtftSec.Value:F1}s")
                : "—";
            var baseVal = new FormattedText(baseStr, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, monoTypeface, 11, MutedTextBrush);
            context.DrawText(baseVal, new Point(Bounds.Width - baseVal.Width, rowY + (RowHeight - baseVal.Height) / 2));
        }
    }
}
