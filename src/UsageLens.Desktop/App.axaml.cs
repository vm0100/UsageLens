using AtomUI.Controls.Commons;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using UsageLens.Core.Services;
using UsageLens.Desktop.Platform;
using UsageLens.Desktop.Shell;

namespace UsageLens.Desktop;

public sealed partial class App : Application
{
    private IPlatformShell? _platformShell;
    private UsageDataService? _dataService;
    private TrayPopoverWindow? _popoverWindow;
    private TrayPopoverViewModel? _popoverViewModel;
    private IServiceScope? _mainWindowScope;
    private MainWindow? _mainWindow;
    private long _memoryTrimVersion;
    private bool _isShuttingDown;

    public static IServiceProvider Services { get; set; } = default!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // AtomUI 6.4.1 在 Windows CSD 下将 TitleBar 托管在 TopLevelHost._overlay（TopLevel 兄弟节点），
        // 导致 AbstractSegmented.ShouldTriggerSelection 调用 TopLevel.GetTopLevel 返回 null 而拦截点击。
        InputElement.PointerReleasedEvent.AddClassHandler<AbstractSegmentedItem>(OnOverlaySegmentedItemPointerReleased);
    }

    private static void OnOverlaySegmentedItemPointerReleased(AbstractSegmentedItem item, PointerReleasedEventArgs e)
    {
        if (e.Handled
            || e.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased
            || !item.IsEffectivelyEnabled
            || !item.IsEffectivelyVisible
            || TopLevel.GetTopLevel(item) is not null
            || item.Parent is not AbstractSegmented segmented
            || item.GetVisualAncestors().LastOrDefault() is not (Visual rootVisual and IInputElement rootInput))
        {
            return;
        }

        if (rootInput.InputHitTest(e.GetPosition(rootVisual)) is not Visual hit
            || (hit != item && !item.IsVisualAncestorOf(hit)))
        {
            return;
        }

        var index = segmented.IndexFromContainer(item);
        if (index >= 0)
        {
            segmented.SelectedIndex = index;
            e.Handled = true;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var platformShell = Services.GetRequiredService<IPlatformShell>();
            var dataService = Services.GetRequiredService<UsageDataService>();
            var popoverVm = Services.GetRequiredService<TrayPopoverViewModel>();

            _platformShell = platformShell;
            _dataService = dataService;
            _popoverViewModel = popoverVm;

            popoverVm.OpenMainWindowRequested += () =>
            {
                _popoverWindow?.Hide();
                ShowMainWindow();
            };

            // 默认纯托盘常驻模式：不预创建主面板与图表作用域，日常内存最小化
            dataService.StartBackgroundSync();
            platformShell.InitializeTray(
                "UsageLens · 左键打开悬浮窗，右键打开菜单",
                TogglePopoverAtAnchor,
                ShowMainWindow,
                () => _ = dataService.TriggerSyncAsync(),
                () => ShutdownApp(desktop));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void TogglePopoverAtAnchor(StatusIconAnchor? anchor)
    {
        if (_popoverWindow is null)
        {
            var pop = Services.GetRequiredService<TrayPopoverWindow>();
            pop.DataContext = _popoverViewModel;
            _popoverWindow = pop;
        }

        if (_popoverWindow.ToggleAtAnchor(anchor))
        {
            _popoverViewModel?.ApplyData();
            _ = _dataService?.TriggerSyncIfStaleAsync();
        }
    }

    private void ShowMainWindow()
    {
        Interlocked.Increment(ref _memoryTrimVersion);
        _platformShell?.SetDockIconVisible(true);

        if (_mainWindow is null)
        {
            var scope = Services.CreateScope();
            var mainVm = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();
            var win = scope.ServiceProvider.GetRequiredService<MainWindow>();
            win.DataContext = mainVm;
            _platformShell?.ConfigureMainWindow(win);
            win.Activated += OnMainWindowActivated;
            win.Closed += OnMainWindowClosed;
            _mainWindowScope = scope;
            _mainWindow = win;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _ = _dataService?.TriggerSyncIfStaleAsync();
    }

    private void OnMainWindowActivated(object? sender, EventArgs e) =>
        _ = _dataService?.TriggerSyncIfStaleAsync();

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is MainWindow win)
        {
            win.Activated -= OnMainWindowActivated;
            win.Closed -= OnMainWindowClosed;
            win.Content = null;
            win.DataContext = null;
            if (ReferenceEquals(_mainWindow, win))
            {
                _mainWindow = null;
            }
        }

        // 彻底释放主窗口作用域（HostScreen + ViewModels + 图表数据）并裁剪非托盘缓存
        _mainWindowScope?.Dispose();
        _mainWindowScope = null;
        _dataService?.TrimForTrayMode();
        _platformShell?.SetDockIconVisible(false);

        var trimVersion = Interlocked.Increment(ref _memoryTrimVersion);
        var shell = _platformShell;
        _ = Task.Delay(600).ContinueWith(
            _ =>
            {
                if (Volatile.Read(ref _memoryTrimVersion) != trimVersion || shell is null)
                {
                    return;
                }

                shell.PurgeGraphicsCaches();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                shell.TrimNativeHeap();
            },
            TaskScheduler.Default);
    }

    private void ShutdownApp(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        Interlocked.Increment(ref _memoryTrimVersion);

        if (_mainWindow is { } win)
        {
            win.Activated -= OnMainWindowActivated;
            win.Closed -= OnMainWindowClosed;
            win.Content = null;
            win.DataContext = null;
            win.Close();
            _mainWindow = null;
        }

        _mainWindowScope?.Dispose();
        _mainWindowScope = null;

        _popoverWindow?.Close();
        _popoverWindow = null;

        _platformShell?.Dispose();
        _platformShell = null;

        _popoverViewModel?.Dispose();
        _popoverViewModel = null;

        _dataService?.Dispose();
        _dataService = null;

        desktop.Shutdown();
    }
}
