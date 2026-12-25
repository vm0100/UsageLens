using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// Google Material Design 3 风格的 10 通道上下文窗口彩色分段进度条。
/// </summary>
public sealed class ContextSegmentBar : Control
{
    public static readonly StyledProperty<ContextWindowBreakdown?> BreakdownProperty =
        AvaloniaProperty.Register<ContextSegmentBar, ContextWindowBreakdown?>(nameof(Breakdown));

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(26, 26, 115, 232));
    private readonly List<(double X1, double X2, ContextChannelSlice Slice)> _segments = [];

    static ContextSegmentBar()
    {
        AffectsRender<ContextSegmentBar>(BreakdownProperty);
    }

    public ContextWindowBreakdown? Breakdown
    {
        get => GetValue(BreakdownProperty);
        set => SetValue(BreakdownProperty, value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        var x = pos.X;
        foreach (var (x1, x2, slice) in _segments)
        {
            if (x >= x1 && x <= x2)
            {
                ChartTheme.SetTooltip(
                    this,
                    $"{slice.Label}: {UsageFormatters.FormatTokens(slice.Tokens)} ({slice.PercentOfContext:F1}%)",
                    pos);
                return;
            }
        }

        if (Breakdown is { } bd)
        {
            ChartTheme.SetTooltip(
                this,
                $"上下文窗口: {UsageFormatters.FormatTokens(bd.EffectiveUsedTokens)} / {UsageFormatters.FormatTokens(bd.MaxContextTokens)} ({bd.UsagePercent:F1}%)",
                pos);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _segments.Clear();

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 2)
        {
            return;
        }

        var radius = (float)(h / 2.0);
        context.FillRectangle(TrackBrush, new Rect(0, 0, w, h), radius);

        var bd = Breakdown;
        if (bd is null || bd.MaxContextTokens <= 0)
        {
            return;
        }

        var allChannels = bd.BuildChannels();
        long channelTotal = 0;
        var positiveCount = 0;
        for (var i = 0; i < allChannels.Count; i++)
        {
            if (allChannels[i].Tokens > 0)
            {
                channelTotal += allChannels[i].Tokens;
                positiveCount++;
            }
        }

        var totalUsedWidth = Math.Clamp(bd.UsagePercent / 100.0, 0.0, 1.0) * w;
        if (channelTotal <= 0 || totalUsedWidth <= 0.5)
        {
            return;
        }

        using var clip = context.PushClip(new RoundedRect(new Rect(0, 0, w, h), radius));
        var curX = 0.0;
        const double gap = 1.2;
        var seen = 0;

        for (var i = 0; i < allChannels.Count; i++)
        {
            var ch = allChannels[i];
            if (ch.Tokens <= 0)
            {
                continue;
            }

            seen++;
            var segW = (double)ch.Tokens / channelTotal * totalUsedWidth;
            if (segW < 1.5)
            {
                segW = 1.5;
            }

            var drawW = Math.Max(0.5, segW - (seen < positiveCount ? gap : 0));
            if (curX >= w)
            {
                break;
            }

            if (curX + drawW > w)
            {
                drawW = w - curX;
            }

            context.FillRectangle(ChartTheme.GetBrush(ch.ColorHex), new Rect(curX, 0, drawW, h));
            _segments.Add((curX, curX + drawW, ch));
            curX += segW;
        }
    }
}
