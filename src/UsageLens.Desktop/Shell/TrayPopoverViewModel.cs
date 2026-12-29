using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Threading;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;
using UsageLens.Core.Services;

namespace UsageLens.Desktop.Shell;

public sealed partial class TrayPopoverViewModel : ReactiveObject, IDisposable
{
    private readonly UsageDataService _dataService;
    private readonly IDisposable _rangeSubscription;
    private long _appliedRevision = -1;
    private int _appliedRangeIndex = -1;
    private bool _disposed;

    [Reactive] private int _selectedRangeIndex;
    [Reactive] private string _totalTokensText = "0";
    [Reactive] private string _tokenBreakdownText = "输入 0 · 输出 0 · 缓存 0";
    [Reactive] private string _callCountText = "0";
    [Reactive] private string _callSubText = "0 会话";
    [Reactive] private string _cacheHitText = "—";
    [Reactive] private string _avgSpeedText = "—";
    [Reactive] private string _speedSubText = "0 样本";
    [Reactive] private string _avgTtftText = "—";
    [Reactive] private string _ttftSubText = "0 样本";

    public TrayPopoverViewModel(UsageDataService dataService)
    {
        _dataService = dataService;
        _dataService.DataChanged += OnDataChanged;
        _rangeSubscription = this.WhenAnyValue(static x => x.SelectedRangeIndex)
            .DistinctUntilChanged()
            .Skip(1)
            .Subscribe(_ => RefreshMetricsForSelectedRange());
    }

    public event Action? OpenMainWindowRequested;

    public void ApplyData() => RefreshMetricsForSelectedRange();

    private void OnDataChanged()
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
            {
                RefreshMetricsForSelectedRange();
            }
        });
    }

    private void RefreshMetricsForSelectedRange()
    {
        var rev = _dataService.DataRevision;
        if (_appliedRevision == rev && _appliedRangeIndex == SelectedRangeIndex)
        {
            return;
        }

        _appliedRevision = rev;
        _appliedRangeIndex = SelectedRangeIndex;

        var range = SelectedRangeIndex switch
        {
            1 => UsageTimeRange.ThisWeek,
            2 => UsageTimeRange.ThisMonth,
            _ => UsageTimeRange.Today
        };

        var summary = _dataService.GetSummary(range);
        TotalTokensText = UsageFormatters.FormatTokens(summary.TotalTokens);
        TokenBreakdownText = $"输入 {UsageFormatters.FormatTokensCompact(summary.InputTokens)} · 输出 {UsageFormatters.FormatTokensCompact(summary.OutputTokens)} · 缓存 {UsageFormatters.FormatTokensCompact(summary.CacheReadTokens)}";
        CallCountText = summary.CallCount.ToString("N0", CultureInfo.InvariantCulture);
        CallSubText = $"{summary.ConversationCount} 会话";
        CacheHitText = summary.CacheHitPercent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{summary.CacheHitPercent.Value:F2}%")
            : "—";
        AvgSpeedText = UsageFormatters.FormatSpeed(summary.AvgTokPerSec);
        SpeedSubText = $"{summary.SpeedSampleCount} 样本";
        AvgTtftText = UsageFormatters.FormatDuration(summary.AvgTtftSec);
        TtftSubText = $"{summary.TtftSampleCount} 样本";
    }

    [ReactiveCommand]
    private void OpenMainWindow() => OpenMainWindowRequested?.Invoke();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dataService.DataChanged -= OnDataChanged;
        _rangeSubscription.Dispose();
    }
}
