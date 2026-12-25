using Avalonia.Controls;

namespace UsageLens.Desktop.Platform;

public interface IPlatformShell : IDisposable
{
    bool PreferBottomRightFallback { get; }

    void InitializeTray(
        string tooltip,
        Action<StatusIconAnchor?> onTogglePopover,
        Action onOpenMainWindow,
        Action onRefreshNow,
        Action onQuit);

    void ConfigurePopoverWindow(Window window);

    void ConfigureMainWindow(Window window);

    void ActivateCurrentApp();

    void SetDockIconVisible(bool visible);

    void PurgeGraphicsCaches();

    void TrimNativeHeap();
}
