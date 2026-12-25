using System.Runtime.InteropServices;
using Avalonia.Controls;
using SkiaSharp;
using UsageLens.Desktop.Controls;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.Windows;

public sealed partial class WindowsPlatformShell : IPlatformShell
{
    private TrayIcon? _trayIcon;

    public bool PreferBottomRightFallback => true;

    public void InitializeTray(
        string tooltip,
        Action<StatusIconAnchor?> onTogglePopover,
        Action onOpenMainWindow,
        Action onRefreshNow,
        Action onQuit)
    {
        var menu = new NativeMenu();

        var toggleItem = new NativeMenuItem("显示/隐藏悬浮窗");
        toggleItem.Click += (_, _) => onTogglePopover(null);
        menu.Add(toggleItem);

        var openMainItem = new NativeMenuItem("打开完整主面板");
        openMainItem.Click += (_, _) => onOpenMainWindow();
        menu.Add(openMainItem);

        menu.Add(new NativeMenuItemSeparator());

        var refreshItem = new NativeMenuItem("立即刷新本地数据");
        refreshItem.Click += (_, _) => onRefreshNow();
        menu.Add(refreshItem);

        menu.Add(new NativeMenuItemSeparator());

        var quitItem = new NativeMenuItem("退出 UsageLens");
        quitItem.Click += (_, _) => onQuit();
        menu.Add(quitItem);

        var icon = new TrayIcon
        {
            Icon = TrayIconFactory.CreateAppWindowIcon(),
            ToolTipText = tooltip,
            Menu = menu,
            IsVisible = true
        };
        icon.Clicked += (_, _) => onTogglePopover(null);
        _trayIcon = icon;
    }

    public void ConfigurePopoverWindow(Window window)
    {
    }

    public void ConfigureMainWindow(Window window)
    {
        window.Icon = TrayIconFactory.CreateAppWindowIcon();
    }

    public void ActivateCurrentApp()
    {
    }

    public void SetDockIconVisible(bool visible)
    {
    }

    public void PurgeGraphicsCaches() => SKGraphics.PurgeAllCaches();

    public void TrimNativeHeap()
    {
        if (OperatingSystem.IsWindows())
        {
            SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
    }

    public void Dispose()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);
}
