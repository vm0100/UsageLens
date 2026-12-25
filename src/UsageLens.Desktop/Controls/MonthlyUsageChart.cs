using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 复刻 antigravity-usage-monitor 的 12 个月垂直堆叠柱状图：
/// 空月圆点占位 + 有数据月多模型配色堆叠柱 + 顶部调用次数 + 底部 Token 总量 + 当月蓝色胶囊高亮。
/// </summary>
public sealed class MonthlyUsageChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<MonthlyUsageBucket>?> BucketsProperty =
        AvaloniaProperty.Register<MonthlyUsageChart, IReadOnlyList<MonthlyUsageBucket>?>(nameof(Buckets));

    private static readonly IBrush AxisTextBrush = new SolidColorBrush(Color.FromRgb(100, 108, 120));
    private static readonly IBrush SubValueBrush = new SolidColorBrush(Color.FromRgb(118, 126, 138));
    private static readonly IBrush CurrentMonthPillBg = new SolidColorBrush(Color.FromArgb(30, 37, 99, 235));
    private static readonly IBrush CurrentMonthText = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush EmptyDotBrush = new SolidColorBrush(Color.FromRgb(190, 196, 206));
    private static readonly IBrush HoverColumnBg = new SolidColorBrush(Color.FromArgb(14, 37, 99, 235));

    private int _hoveredIndex = -1;

    static MonthlyUsageChart()
    {
        AffectsRender<MonthlyUsageChart>(BucketsProperty);
    }

    public IReadOnlyList<MonthlyUsageBucket>? Buckets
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

        const double padX = 8;
        var plotW = Math.Max(1, Bounds.Width - padX * 2);
        var pos = e.GetPosition(this);
        var x = pos.X - padX;
        if (x < 0 || x > plotW)
        {
            UpdateHover(-1, null);
            return;
        }

        var idx = Math.Clamp((int)(x / (plotW / buckets.Count)), 0, buckets.Count - 1);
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
            if (b.CallCount == 0)
            {
                ChartTheme.SetTooltip(this, $"{b.Year} 年 {b.Month} 月 · 暂无数据", pointer);
            }
            else
            {
                var sb = new StringBuilder();
                sb.Append(CultureInfo.InvariantCulture, $"{b.Year} 年 {b.Month} 月\n");
                sb.Append(CultureInfo.InvariantCulture, $"总 Token: {UsageFormatters.FormatTokens(b.TotalTokens)}（{b.CallCount:N0} 次 · {b.ConversationCount} 会话）\n");
                sb.Append(CultureInfo.InvariantCulture, $"缓存比: {UsageFormatters.FormatPercent(b.CacheHitPercent)} · 均速: {UsageFormatters.FormatSpeed(b.AvgTokPerSec)}");
                if (b.TopModels.Count > 0)
                {
                    var shown = Math.Min(5, b.TopModels.Count);
                    for (var i = 0; i < shown; i++)
                    {
                        var m = b.TopModels[i];
                        var pct = b.TotalTokens > 0 ? (double)m.TotalTokens / b.TotalTokens * 100.0 : 0;
                        sb.Append(CultureInfo.InvariantCulture, $"\n· {m.DisplayName}: {UsageFormatters.FormatTokens(m.TotalTokens)} ({pct:F1}%)");
                    }
                }
                ChartTheme.SetTooltip(this, sb.ToString(), pointer);
            }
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

        var buckets = Buckets;
        if (buckets is null || buckets.Count == 0)
        {
            return;
        }

        var typeface = ChartTheme.UiTypeface;
        var boldTypeface = ChartTheme.BoldTypeface;
        var monoTypeface = ChartTheme.MonoTypeface;

        const double padX = 8;
        const double topPad = 20;
        const double bottomPad = 38;
        var plotW = bounds.Width - padX * 2;
        var plotH = Math.Max(24, bounds.Height - topPad - bottomPad);
        var baseY = topPad + plotH;

        var maxTokens = Math.Max(1L, buckets.Max(static b => b.TotalTokens));
        var now = DateTime.Now;
        var slotW = plotW / buckets.Count;
        var barW = Math.Clamp(slotW * 0.42, 12, 22);

        for (var i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            var slotX = padX + i * slotW;
            var centerX = slotX + slotW / 2.0;
            var barX = centerX - barW / 2.0;
            var isHovered = i == _hoveredIndex;
            var isCurrentMonth = b.Year == now.Year && b.Month == now.Month;

            if (isHovered)
            {
                context.FillRectangle(HoverColumnBg, new Rect(slotX + 1, 2, slotW - 2, bounds.Height - 4), 8f);
            }

            if (b.TotalTokens > 0)
            {
                var totalH = Math.Max(6.0, (double)b.TotalTokens / maxTokens * plotH);
                var barTop = baseY - totalH;

                var cursorY = baseY;
                for (var sIdx = 0; sIdx < b.TopModels.Count; sIdx++)
                {
                    var slice = b.TopModels[sIdx];
                    if (slice.TotalTokens <= 0)
                    {
                        continue;
                    }

                    var segH = Math.Max(1.5, (double)slice.TotalTokens / b.TotalTokens * totalH);
                    var segTop = Math.Max(barTop, cursorY - segH);
                    var drawH = Math.Max(1.5, cursorY - segTop);
                    var radius = sIdx == b.TopModels.Count - 1 ? 3f : 0f;
                    context.FillRectangle(ChartTheme.GetBrush(slice.ColorHex), new Rect(barX, segTop, barW, drawH + 0.5), radius);
                    cursorY = segTop;
                }

                // 顶部调用次数微标
                var topLabel = new FormattedText(
                    $"{b.CallCount}次",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    monoTypeface,
                    9.5,
                    SubValueBrush);
                context.DrawText(topLabel, new Point(centerX - topLabel.Width / 2, Math.Max(2, barTop - topLabel.Height - 3)));
            }
            else
            {
                // 空月居中微圆点（与原版一致）
                context.DrawEllipse(EmptyDotBrush, null, new Point(centerX, baseY - 3), 1.6, 1.6);
            }

            // 月份标签（当月带蓝色胶囊底）
            var monthText = new FormattedText(
                b.Label,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                isCurrentMonth ? boldTypeface : typeface,
                10.5,
                isCurrentMonth ? CurrentMonthText : AxisTextBrush);

            var labelY = baseY + 6;
            if (isCurrentMonth)
            {
                var pillW = monthText.Width + 10;
                var pillH = monthText.Height + 3;
                context.FillRectangle(CurrentMonthPillBg, new Rect(centerX - pillW / 2, labelY - 1.5, pillW, pillH), 5f);
            }
            context.DrawText(monthText, new Point(centerX - monthText.Width / 2, labelY));

            // 底部 Token 总量（有数据的月份显示，千万级省略小数位避免 12 列拥挤粘连）
            if (b.TotalTokens > 0)
            {
                var tokText = new FormattedText(
                    FormatMonthlyTokens(b.TotalTokens),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    monoTypeface,
                    8.5,
                    SubValueBrush);
                context.DrawText(tokText, new Point(centerX - tokText.Width / 2, labelY + monthText.Height + 3));
            }
        }
    }

    private static string FormatMonthlyTokens(long tokens)
    {
        if (tokens >= 100_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 100_000_000.0:F1}亿");
        }

        if (tokens >= 10_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{tokens / 10_000.0:F0}万");
        }

        return UsageFormatters.FormatTokensCompact(tokens);
    }
}
