using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.Windows;

public sealed partial class WindowsPlatformShell : IPlatformShell
{
    private static readonly Uri WindowsIconUri = new("avares://UsageLens/Assets/AppIcon.ico");

    private TrayIcon? _trayIcon;
    private WindowIcon? _windowIcon;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _activationWaitHandle;

    public bool PreferBottomRightFallback => true;

    public void InitializeTray(
        string tooltip,
        Action<StatusIconAnchor?> onTogglePopover,
        Action onOpenMainWindow,
        Action onRefreshNow,
        Action onQuit)
    {
        var app = Application.Current!;
        app.Styles.Add(new WindowsTrayMenuStyles());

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
        quitItem.Click += (_, _) => Dispatcher.UIThread.Post(onQuit);
        menu.Add(quitItem);

        var icon = new TrayIcon
        {
            Icon = GetOrCreateWindowIcon(),
            ToolTipText = tooltip,
            Menu = menu,
            IsVisible = true
        };
        icon.Clicked += (_, _) => onTogglePopover(null);
        _trayIcon = icon;
        TrayIcon.SetIcons(app, [icon]);

        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ActivationEventName);
        _activationWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activationEvent,
            (_, _) => Dispatcher.UIThread.Post(onOpenMainWindow),
            state: null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void ConfigurePopoverWindow(Window window)
    {
    }

    public void ConfigureMainWindow(Window window)
    {
        window.Icon = GetOrCreateWindowIcon();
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
        _activationWaitHandle?.Unregister(null);
        _activationWaitHandle = null;
        _activationEvent?.Dispose();
        _activationEvent = null;

        if (Application.Current is { } app)
        {
            TrayIcon.SetIcons(app, null);
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        _windowIcon = null;
    }

    private WindowIcon GetOrCreateWindowIcon()
    {
        if (_windowIcon is null)
        {
            using var stream = AssetLoader.Open(WindowsIconUri);
            _windowIcon = new WindowIcon(stream);
        }

        return _windowIcon;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);
}
