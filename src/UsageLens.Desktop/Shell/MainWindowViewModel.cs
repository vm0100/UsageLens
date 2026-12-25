using System.Reactive.Linq;
using Avalonia.Threading;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UsageLens.Core.Services;
using UsageLens.Desktop.Navigation;
using UsageLens.Desktop.ViewModels;

namespace UsageLens.Desktop.Shell;

/// <summary>
/// 主面板作用域根视图模型：随主窗口打开创建、随主窗口关闭释放，与常驻托盘进程零耦合。
/// </summary>
public sealed partial class MainWindowViewModel : ReactiveObject, IDisposable
{
    private readonly UsageDataService _dataService;
    private readonly UsageStatsViewModel _statsViewModel;
    private readonly CallDetailsViewModel _callDetailsViewModel;
    private readonly IDisposable _tabSubscription;
    private readonly IDisposable _routeSubscription;
    private bool _syncingTab;
    private bool _disposed;

    [Reactive] private int _selectedTabIndex;

    public MainWindowViewModel(
        IScreen screen,
        UsageDataService dataService,
        UsageStatsViewModel statsViewModel,
        CallDetailsViewModel callDetailsViewModel)
    {
        Screen = screen;
        _dataService = dataService;
        _statsViewModel = statsViewModel;
        _callDetailsViewModel = callDetailsViewModel;

        _tabSubscription = this.WhenAnyValue(static x => x.SelectedTabIndex)
            .DistinctUntilChanged()
            .Subscribe(OnTabIndexChanged);

        _routeSubscription = Screen.Router.CurrentViewModel.Subscribe(vm =>
        {
            _syncingTab = true;
            try
            {
                if (vm is UsageStatsViewModel)
                {
                    SelectedTabIndex = 0;
                }
                else if (vm is CallDetailsViewModel)
                {
                    SelectedTabIndex = 1;
                }
            }
            finally
            {
                _syncingTab = false;
            }

            SyncActiveViewModels();
        });

        _dataService.DataChanged += OnDataChanged;
        Screen.NavigateTo("stats", resetStack: true);
        SyncActiveViewModels();
    }

    public IScreen Screen { get; }

    private void OnDataChanged()
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            _statsViewModel.ApplyData();
            _callDetailsViewModel.ApplyData();
        });
    }

    private void SyncActiveViewModels()
    {
        var current = Screen.Router.GetCurrentViewModel();
        _statsViewModel.SetActive(!_disposed && current is UsageStatsViewModel);
        _callDetailsViewModel.SetActive(!_disposed && current is CallDetailsViewModel);
    }

    private void OnTabIndexChanged(int index)
    {
        if (_syncingTab)
        {
            return;
        }

        var target = index == 1 ? "calls" : "stats";
        if ((index == 0 && Screen.Router.GetCurrentViewModel() is UsageStatsViewModel)
            || (index == 1 && Screen.Router.GetCurrentViewModel() is CallDetailsViewModel))
        {
            return;
        }

        Screen.NavigateTo(target, resetStack: true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dataService.DataChanged -= OnDataChanged;
        _tabSubscription.Dispose();
        _routeSubscription.Dispose();
        _statsViewModel.ReleaseViewBuffers();
        _callDetailsViewModel.ReleaseViewBuffers();
    }
}
