using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// 4 段式 Token 构成比例条（对应 antigravity-usage-monitor 的 FourSegmentBar）：
/// 新输入（橙） · 缓存读取（蓝） · 思考推理（绿） · 正文输出（青）。
/// </summary>
public sealed class FourSegmentBar : Control
{
    public static readonly StyledProperty<long> InputTokensProperty =
        AvaloniaProperty.Register<FourSegmentBar, long>(nameof(InputTokens));

    public static readonly StyledProperty<long> CacheReadTokensProperty =
        AvaloniaProperty.Register<FourSegmentBar, long>(nameof(CacheReadTokens));

    public static readonly StyledProperty<long> ThinkingTokensProperty =
        AvaloniaProperty.Register<FourSegmentBar, long>(nameof(ThinkingTokens));

    public static readonly StyledProperty<long> ResponseTokensProperty =
        AvaloniaProperty.Register<FourSegmentBar, long>(nameof(ResponseTokens));

    public static readonly StyledProperty<double> ScaleRatioProperty =
        AvaloniaProperty.Register<FourSegmentBar, double>(nameof(ScaleRatio), 1.0);

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromArgb(20, 15, 23, 42));
    private static readonly IBrush InputBrush = new SolidColorBrush(Color.Parse("#EC6B15"));
    private static readonly IBrush CachedBrush = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush ThinkingBrush = new SolidColorBrush(Color.Parse("#23A05A"));
    private static readonly IBrush ResponseBrush = new SolidColorBrush(Color.Parse("#139AB0"));

    static FourSegmentBar()
    {
        AffectsRender<FourSegmentBar>(
            InputTokensProperty,
            CacheReadTokensProperty,
            ThinkingTokensProperty,
            ResponseTokensProperty,
            ScaleRatioProperty);
    }

    public long InputTokens
    {
        get => GetValue(InputTokensProperty);
        set => SetValue(InputTokensProperty, value);
    }

    public long CacheReadTokens
    {
        get => GetValue(CacheReadTokensProperty);
        set => SetValue(CacheReadTokensProperty, value);
    }

    public long ThinkingTokens
    {
        get => GetValue(ThinkingTokensProperty);
        set => SetValue(ThinkingTokensProperty, value);
    }

    public long ResponseTokens
    {
        get => GetValue(ResponseTokensProperty);
        set => SetValue(ResponseTokensProperty, value);
    }

    public double ScaleRatio
    {
        get => GetValue(ScaleRatioProperty);
        set => SetValue(ScaleRatioProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 1)
        {
            return;
        }

        var radius = (float)(h / 2.0);
        context.FillRectangle(TrackBrush, new Rect(0, 0, w, h), radius);

        var total = InputTokens + CacheReadTokens + ThinkingTokens + ResponseTokens;
        var ratio = Math.Clamp(ScaleRatio, 0.0, 1.0);
        if (total <= 0 || ratio <= 0)
        {
            return;
        }

        var fillW = Math.Max(4.0, w * ratio);
        using (context.PushClip(new RoundedRect(new Rect(0, 0, fillW, h), radius)))
        {
            var x = 0.0;
            DrawSlice(context, InputBrush, InputTokens, total, fillW, h, ref x);
            DrawSlice(context, CachedBrush, CacheReadTokens, total, fillW, h, ref x);
            DrawSlice(context, ThinkingBrush, ThinkingTokens, total, fillW, h, ref x);
            DrawSlice(context, ResponseBrush, ResponseTokens, total, fillW, h, ref x);
        }
    }

    private static void DrawSlice(
        DrawingContext context,
        IBrush brush,
        long value,
        long total,
        double fillW,
        double h,
        ref double x)
    {
        if (value <= 0)
        {
            return;
        }

        var sw = (double)value / total * fillW;
        if (sw < 1.0)
        {
            sw = 1.0;
        }

        context.FillRectangle(brush, new Rect(x, 0, sw + 0.5, h));
        x += sw;
    }
}
