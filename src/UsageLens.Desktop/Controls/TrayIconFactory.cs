using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace UsageLens.Desktop.Controls;

/// <summary>
/// macOS 27 Liquid Glass 应用图标加载与菜单栏模板图标（18pt @2x SF Symbols 笔触规范）渲染器。
/// </summary>
public static class TrayIconFactory
{
    private static readonly Uri AppIconUri = new("avares://UsageLens.Desktop/Assets/AppIcon.png");

    public static byte[] LoadAppIconBytes()
    {
        using var stream = AssetLoader.Open(AppIconUri);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static WindowIcon CreateAppWindowIcon()
    {
        using var stream = AssetLoader.Open(AppIconUri);
        return new WindowIcon(stream);
    }

    public static byte[] CreateStatusIconPngBytes()
    {
        using var rtb = RenderTemplateStatusBitmap();
        using var ms = new MemoryStream();
        rtb.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    /// <summary>
    /// 渲染 36x36 (18pt @2x) 单色黑色模板图标（配合 NSImage.setTemplate:YES 自动适配 macOS 27 浅/深/液态玻璃菜单栏），
    /// 造型与应用图标同源：270° 开放仪表环 + 3 根圆角用量柱 + 底部指示点。
    /// </summary>
    private static RenderTargetBitmap RenderTemplateStatusBitmap()
    {
        var pixelSize = new PixelSize(36, 36);
        var rtb = new RenderTargetBitmap(pixelSize, new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext())
        {
            var ink = Brushes.Black;
            var ringPen = new Pen(ink, 3.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

            const double cx = 18.0;
            const double cy = 18.0;
            const double r = 12.6;

            // 270° 仪表环（底部对称开口：135° -> 45° 顺时针扫过顶部 270°）
            var startRad = 135.0 * Math.PI / 180.0;
            var endRad = 45.0 * Math.PI / 180.0;
            var startPt = new Point(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
            var endPt = new Point(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));

            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(startPt, false);
                g.ArcTo(endPt, new Size(r, r), 0, isLargeArc: true, SweepDirection.Clockwise);
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, ringPen, arc);

            // 中心 3 根圆角用量柱（与 Liquid Glass 应用图标同源造型）
            const double barW = 2.9;
            const double gap = 2.0;
            const double baselineY = 23.4;
            var startX = cx - (barW * 3 + gap * 2) / 2.0;
            double[] heights = [6.6, 11.4, 8.6];

            for (var i = 0; i < heights.Length; i++)
            {
                var bx = startX + i * (barW + gap);
                var bh = heights[i];
                ctx.FillRectangle(ink, new Rect(bx, baselineY - bh, barW, bh), (float)(barW / 2.0));
            }

            // 底部开口处精准圆点
            ctx.DrawEllipse(ink, null, new Point(cx, cy + r - 0.3), 1.65, 1.65);
        }

        return rtb;
    }
}
