using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.Shell;

public sealed partial class TrayPopoverWindow : Window
{
    private const double OuterShadowMarginPt = 10.0;
    private readonly IPlatformShell _platformShell;
    private DateTimeOffset _lastDeactivatedHideUtc = DateTimeOffset.MinValue;
    private bool _windowConfigured;

    public TrayPopoverWindow()
    {
        _platformShell = App.Services.GetRequiredService<IPlatformShell>();
        InitializeComponent();
        Deactivated += OnWindowDeactivated;
    }

    public void ShowAtAnchor(StatusIconAnchor? anchor)
    {
        PositionNearAnchor(anchor);
        _platformShell.ActivateCurrentApp();

        if (!IsVisible)
        {
            Show();
        }

        if (!_windowConfigured)
        {
            _platformShell.ConfigurePopoverWindow(this);
            _windowConfigured = true;
        }

        // 首次 Show 后按真实 DesktopScaling 与测量高度再校准一次，确保精准贴合托盘位置
        PositionNearAnchor(anchor);
        Activate();
    }

    public bool ToggleAtAnchor(StatusIconAnchor? anchor)
    {
        if (IsVisible)
        {
            Hide();
            return false;
        }

        // 防止悬浮窗打开时再次点击托盘图标先触发 Deactivated 隐藏又被立即重新打开
        if ((DateTimeOffset.UtcNow - _lastDeactivatedHideUtc) < TimeSpan.FromMilliseconds(240))
        {
            return false;
        }

        ShowAtAnchor(anchor);
        return true;
    }

    private void PositionNearAnchor(StatusIconAnchor? anchor)
    {
        var scale = DesktopScaling > 0 ? DesktopScaling : 1.0;

        if (anchor is { } icon)
        {
            const double edgeMarginPt = 6.0;
            const double visibleGapPt = 4.0;
            var desiredLeftPt = icon.IconLeftPt + (icon.IconWidthPt - Width) / 2.0;
            var minLeftPt = icon.ScreenLeftPt + edgeMarginPt - OuterShadowMarginPt;
            var maxLeftPt = icon.ScreenLeftPt + icon.ScreenWidthPt - Width - edgeMarginPt + OuterShadowMarginPt;
            desiredLeftPt = Math.Clamp(desiredLeftPt, minLeftPt, Math.Max(minLeftPt, maxLeftPt));

            // 抵消外层透明阴影 Margin，让可见圆角卡片顶部紧贴菜单栏下方 4pt
            var desiredTopPt = icon.MenuBarBottomPt + visibleGapPt - OuterShadowMarginPt;
            Position = new PixelPoint(
                (int)Math.Round(desiredLeftPt * scale),
                (int)Math.Round(desiredTopPt * scale));
            return;
        }

        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is not null)
        {
            var workArea = screen.WorkingArea;
            var widthPx = (int)Math.Round(Width * scale);
            var marginPx = (int)Math.Round(6 * scale);
            var x = workArea.Right - widthPx - marginPx;
            int y;
            if (_platformShell.PreferBottomRightFallback)
            {
                var logicalHeight = Bounds.Height > 0 ? Bounds.Height : 280.0;
                var heightPx = (int)Math.Round(logicalHeight * scale);
                y = workArea.Bottom - heightPx - (int)Math.Round((4 - OuterShadowMarginPt) * scale);
            }
            else
            {
                y = workArea.Y + (int)Math.Round((4 - OuterShadowMarginPt) * scale);
            }

            Position = new PixelPoint(x, y);
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedHideUtc = DateTimeOffset.UtcNow;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        Deactivated -= OnWindowDeactivated;
        base.OnClosed(e);
    }
}
