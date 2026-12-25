using Avalonia.Controls;
using SkiaSharp;
using UsageLens.Desktop.Controls;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.MacOS;

public sealed class MacPlatformShell : IPlatformShell
{
    private MacStatusBarController? _statusBar;

    public bool PreferBottomRightFallback => false;

    public void InitializeTray(
        string tooltip,
        Action<StatusIconAnchor?> onTogglePopover,
        Action onOpenMainWindow,
        Action onRefreshNow,
        Action onQuit)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        // .app 包已通过 Info.plist (AppIcon.icns) 原生提供图标，跳过运行时加载 1024px PNG 可直接省下 ~32MB CG Image 内存
        if (!AppContext.BaseDirectory.Contains(".app/Contents/MacOS/", StringComparison.Ordinal))
        {
            MacStatusBarController.SetApplicationIcon(TrayIconFactory.LoadAppIconBytes());
        }

        MacStatusBarController.SetDockIconVisible(false);
        _statusBar = new MacStatusBarController(
            TrayIconFactory.CreateStatusIconPngBytes(),
            tooltip,
            onTogglePopover,
            onOpenMainWindow,
            onRefreshNow,
            onQuit);
    }

    public void ConfigurePopoverWindow(Window window)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacStatusBarController.ConfigurePopoverWindow(window.TryGetPlatformHandle());
        }
    }

    public void ConfigureMainWindow(Window window)
    {
    }

    public void ActivateCurrentApp()
    {
        if (OperatingSystem.IsMacOS())
        {
            MacStatusBarController.ActivateApp();
        }
    }

    public void SetDockIconVisible(bool visible)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacStatusBarController.SetDockIconVisible(visible);
        }
    }

    public void PurgeGraphicsCaches() => SKGraphics.PurgeAllCaches();

    public void TrimNativeHeap()
    {
        if (OperatingSystem.IsMacOS())
        {
            MacStatusBarController.TrimNativeMemory();
        }
    }

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS())
        {
            _statusBar?.Dispose();
            _statusBar = null;
        }
    }
}
