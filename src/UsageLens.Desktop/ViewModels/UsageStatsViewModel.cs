using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Linq;
using AtomUI.Desktop.Controls;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;
using UsageLens.Core.Services;
using UsageLens.Desktop.Controls;
using UsageLens.Desktop.Navigation;

namespace UsageLens.Desktop.ViewModels;

public sealed record ContextChannelItemVm(
    string Label,
    Avalonia.Media.IBrush DotBrush,
    string TokensText);

public sealed record RankedBarRowVm(
    string? ConversationId,
    string Title,
    string ShareText,
    string TotalTokensText,
    string SpeedText,
    long InputTokens,
    long CacheReadTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double ScaleRatio,
    string InputText,
    string CacheText,
    string ThinkingText,
    string ResponseText,
    string CallsText,
    bool IsClickable);

public sealed partial class UsageStatsViewModel : ReactiveObject, IRoutableViewModel, IDisposable
{
    private readonly UsageDataService _dataService;
    private readonly CallDetailsViewModel _callDetailsViewModel;
    private readonly IDisposable _rankingSubscription;
    private readonly IDisposable _rangeSubscription;
    private readonly IDisposable _dateSubscription;
    private readonly IDisposable _yearSubscription;
    private int _selectedYear = DateTime.Now.Year;
    private long _appliedRevision = -1;
    private UsageStatisticsSnapshot? _currentSnapshot;
    private long _currentTotalDenom = 1L;
    private bool _isActive;
    private bool _syncingTimeSelection;

    [Reactive] private int _selectedRangeIndex;
    [Reactive] private DateViewerRange _selectedDateRange = new(null, null);
    [Reactive] private string _selectedDateLabel = "按日期";
    [Reactive] private int _selectedRankingTabIndex;
    [Reactive] private int _selectedRankingSortIndex;
    [Reactive] private int _selectedYearIndex;

    // 卡片 1：2×3 概览 + 4 段式条
    [Reactive] private string _dateSpanText = string.Empty;
    [Reactive] private string _totalTokensText = "0";
    [Reactive] private string _callsInlineText = "0 次";
    [Reactive] private string _avgSpeedText = "—";
    [Reactive] private string _avgTtftInlineText = "首字 —";
    [Reactive] private string _cacheHitText = "—";
    [Reactive] private string _cacheHitInlineText = "命中 0";
    [Reactive] private string _inputTokensText = "0";
    [Reactive] private string _inputShareText = "0%";
    [Reactive] private string _cacheReadTokensText = "0";
    [Reactive] private string _cacheReadShareText = "0%";
    [Reactive] private string _outputTokensText = "0";
    [Reactive] private string _outputShareText = "0%";
    [Reactive] private long _overviewInputTokens;
    [Reactive] private long _overviewCacheTokens;
    [Reactive] private long _overviewThinkingTokens;
    [Reactive] private long _overviewResponseTokens;

    // 卡片 2：用量趋势
    [Reactive] private IReadOnlyList<TrendBucket> _trendBuckets = [];

    // 卡片 3：上下文窗口（按当前时间窗聚合，2×5 图例）
    [Reactive] private string _contextHeaderRatioText = "—";
    [Reactive] private ContextWindowBreakdown? _averageContextBreakdown;
    [Reactive] private bool _hasContextChannels;

    // 卡片 4：模型/项目/会话排行
    [Reactive] private string _modelTabTitle = "模型排行 (0)";
    [Reactive] private string _workspaceTabTitle = "项目排行 (0)";
    [Reactive] private string _conversationTabTitle = "会话排行 (0)";

    // 卡片 5：拥堵雷达
    [Reactive] private IReadOnlyList<ModelCongestionRow> _congestionRows = [];

    // 卡片 6：月度统计
    [Reactive] private string _monthlyYearText = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);
    [Reactive] private IReadOnlyList<MonthlyUsageBucket> _monthlyBuckets = [];
    [Reactive] private bool _hasMultipleYears;

    public UsageStatsViewModel(
        IScreen hostScreen,
        UsageDataService dataService,
        CallDetailsViewModel callDetailsViewModel)
    {
        HostScreen = hostScreen;
        _dataService = dataService;
        _callDetailsViewModel = callDetailsViewModel;

        _rangeSubscription = this.WhenAnyValue(static x => x.SelectedRangeIndex)
            .DistinctUntilChanged()
            .Skip(1)
            .Subscribe(idx =>
            {
                if (_syncingTimeSelection)
                {
                    return;
                }

                if (idx >= 0)
                {
                    _syncingTimeSelection = true;
                    try
                    {
                        SelectedDateRange = new DateViewerRange(null, null);
                        SelectedDateLabel = "按日期";
                    }
                    finally
                    {
                        _syncingTimeSelection = false;
                    }
                }

                if (_isActive)
                {
                    ApplyData();
                }
            });

        _dateSubscription = this.WhenAnyValue(static x => x.SelectedDateRange)
            .DistinctUntilChanged()
            .Skip(1)
            .Subscribe(range =>
            {
                if (_syncingTimeSelection)
                {
                    return;
                }

                // 仅在起止两个日期都选定后切换为自定义范围视图（选第一个日期时保持弹层继续选第二个）
                if (!range.Start.HasValue || !range.End.HasValue)
                {
                    return;
                }

                _syncingTimeSelection = true;
                try
                {
                    SelectedRangeIndex = -1;
                }
                finally
                {
                    _syncingTimeSelection = false;
                }

                if (_isActive)
                {
                    ApplyData();
                }
            });

        _rankingSubscription = this.WhenAnyValue(
                static x => x.SelectedRankingTabIndex,
                static x => x.SelectedRankingSortIndex)
            .Skip(1)
            .Subscribe(_ =>
            {
                if (_isActive && _currentSnapshot is not null)
                {
                    RebuildRankingRows(_currentSnapshot, _currentTotalDenom);
                }
            });

        _yearSubscription = this.WhenAnyValue(static x => x.SelectedYearIndex)
            .DistinctUntilChanged()
            .Subscribe(idx =>
            {
                if (_isActive && idx >= 0 && idx < AvailableYears.Count)
                {
                    _selectedYear = AvailableYears[idx];
                    ApplyMonthlySeries();
                }
            });
    }

    public string UrlPathSegment => "stats";
    public IScreen HostScreen { get; }

    /// <summary>
    /// 双月面板左月默认展示上月、右月展示本月，方便直接勾选近期历史日期范围。
    /// </summary>
    public DateTime RangeDisplayDate { get; } = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-1);

    public ObservableCollection<int> AvailableYears { get; } = [];
    public ObservableCollection<ContextChannelItemVm> ContextChannels { get; } = [];
    public ObservableCollection<RankedBarRowVm> ActiveRankingRows { get; } = [];

    public void SetActive(bool active)
    {
        _isActive = active;
        if (active && _appliedRevision != _dataService.DataRevision)
        {
            ApplyData();
        }
    }

    public void ReleaseViewBuffers()
    {
        _isActive = false;
        _appliedRevision = -1;
        _currentSnapshot = null;
        _currentTotalDenom = 1L;
        TrendBuckets = [];
        AverageContextBreakdown = null;
        HasContextChannels = false;
        ContextChannels.Clear();
        ActiveRankingRows.Clear();
        CongestionRows = [];
        MonthlyBuckets = [];
    }

    public void ApplyData()
    {
        if (!_isActive)
        {
            return;
        }

        _appliedRevision = _dataService.DataRevision;
        var now = DateTime.Now;
        UsageStatisticsSnapshot snapshot;

        if (SelectedDateRange is { Start: { } rawStart, End: { } rawEnd })
        {
            var start = DateOnly.FromDateTime(rawStart);
            var end = DateOnly.FromDateTime(rawEnd);
            if (end < start)
            {
                (start, end) = (end, start);
            }

            if (start == end)
            {
                SelectedDateLabel = start.ToString("MM-dd", CultureInfo.InvariantCulture);
                DateSpanText = start.Year == now.Year
                    ? $"{start.Month}月{start.Day}日"
                    : $"{start.Year}年{start.Month}月{start.Day}日";
            }
            else
            {
                SelectedDateLabel = start.Year == end.Year
                    ? $"{start:MM-dd} ~ {end:MM-dd}"
                    : $"{start:yy-MM-dd} ~ {end:yy-MM-dd}";
                DateSpanText = start.Year == now.Year && end.Year == now.Year
                    ? $"{start.Month}月{start.Day}日 – {end.Month}月{end.Day}日"
                    : $"{start.Year}年{start.Month}月{start.Day}日 – {end.Year}年{end.Month}月{end.Day}日";
            }

            snapshot = _dataService.GetStatisticsForDateRange(start, end);
        }
        else
        {
            SelectedDateLabel = "按日期";
            var range = SelectedRangeIndex switch
            {
                1 => UsageTimeRange.ThisWeek,
                2 => UsageTimeRange.ThisMonth,
                _ => UsageTimeRange.Today
            };

            var diffToMon = now.DayOfWeek == DayOfWeek.Sunday ? 6 : (int)now.DayOfWeek - 1;
            var weekStart = now.Date.AddDays(-diffToMon);
            var monthStart = new DateTime(now.Year, now.Month, 1);

            DateSpanText = range switch
            {
                UsageTimeRange.ThisWeek => $"{weekStart:MM/dd} – {now:MM/dd}",
                UsageTimeRange.ThisMonth => $"{monthStart:MM/dd} – {now:MM/dd}",
                _ => $"{now.Month}月{now.Day}日"
            };

            snapshot = _dataService.GetStatistics(range);
        }

        var s = snapshot.Summary;
        var totalDenom = Math.Max(1L, s.TotalTokens);
        _currentSnapshot = snapshot;
        _currentTotalDenom = totalDenom;

        // 卡片 1：2×3 概览
        TotalTokensText = UsageFormatters.FormatTokensCompact(s.TotalTokens);
        CallsInlineText = $"{s.CallCount:N0} 次";
        AvgSpeedText = UsageFormatters.FormatSpeed(s.AvgTokPerSec);
        AvgTtftInlineText = $"首字 {UsageFormatters.FormatDuration(s.AvgTtftSec)}";
        CacheHitText = UsageFormatters.FormatPercent(s.CacheHitPercent);
        CacheHitInlineText = $"命中 {UsageFormatters.FormatTokensCompact(s.CacheReadTokens)}";

        InputTokensText = UsageFormatters.FormatTokensCompact(s.InputTokens);
        InputShareText = string.Create(CultureInfo.InvariantCulture, $"{(double)s.InputTokens / totalDenom * 100.0:F1}%");
        CacheReadTokensText = UsageFormatters.FormatTokensCompact(s.CacheReadTokens);
        CacheReadShareText = string.Create(CultureInfo.InvariantCulture, $"{(double)s.CacheReadTokens / totalDenom * 100.0:F1}%");
        OutputTokensText = UsageFormatters.FormatTokensCompact(s.OutputTokens);
        OutputShareText = string.Create(CultureInfo.InvariantCulture, $"{(double)s.OutputTokens / totalDenom * 100.0:F1}%");

        OverviewInputTokens = s.InputTokens;
        OverviewCacheTokens = s.CacheReadTokens;
        OverviewThinkingTokens = s.ThinkingTokens;
        OverviewResponseTokens = s.ResponseTokens;

        // 卡片 2：用量趋势
        TrendBuckets = snapshot.Trend;

        // 卡片 3：上下文窗口（按当前时间窗平均，不监听最近会话）
        ApplyContextWindow(snapshot.ContextStats);

        // 卡片 4：排行标签计数与排序列表
        ModelTabTitle = $"模型排行 ({snapshot.ModelRankings.Count})";
        WorkspaceTabTitle = $"项目排行 ({snapshot.WorkspaceRankings.Count})";
        ConversationTabTitle = $"会话排行 ({snapshot.ConversationRankings.Count})";
        RebuildRankingRows(snapshot, totalDenom);

        // 卡片 5：拥堵雷达
        CongestionRows = snapshot.ModelCongestion;

        // 卡片 6：月度统计
        SyncYearsAndMonthly();
    }

    private void ApplyContextWindow(ContextWindowStats ctx)
    {
        ContextChannels.Clear();
        AverageContextBreakdown = ctx.AverageBreakdown;

        if (ctx.AverageBreakdown is { } avg)
        {
            ContextHeaderRatioText = string.Create(
                CultureInfo.InvariantCulture,
                $"{UsageFormatters.FormatTokensCompact(avg.EffectiveUsedTokens)} / {UsageFormatters.FormatTokensCompact(avg.MaxContextTokens)} ({avg.UsagePercent:F0}%)");
            foreach (var ch in avg.BuildChannels())
            {
                ContextChannels.Add(new ContextChannelItemVm(
                    ch.Label,
                    ChartTheme.GetBrush(ch.ColorHex),
                    UsageFormatters.FormatTokensCompact(ch.Tokens)));
            }
            HasContextChannels = ContextChannels.Count > 0;
        }
        else if (ctx.SampleStepCount > 0 && ctx.MaxContextCapacity > 0)
        {
            ContextHeaderRatioText = string.Create(
                CultureInfo.InvariantCulture,
                $"{UsageFormatters.FormatTokensCompact(ctx.AvgContextTokens)} / {UsageFormatters.FormatTokensCompact(ctx.MaxContextCapacity)} ({ctx.AvgUsagePercent:F0}%)");
            HasContextChannels = false;
        }
        else
        {
            ContextHeaderRatioText = "—";
            HasContextChannels = false;
        }
    }

    private void RebuildRankingRows(UsageStatisticsSnapshot snapshot, long totalRangeTokens)
    {
        ActiveRankingRows.Clear();

        if (SelectedRankingTabIndex == 0)
        {
            var sorted = CopyAndSortRows(snapshot.ModelRankings, static r => r.TotalTokens, static r => r.AvgTokPerSec, static r => r.CallCount, out var maxVal);
            for (var i = 0; i < sorted.Count; i++)
            {
                var r = sorted[i];
                ActiveRankingRows.Add(CreateBarRow(
                    null, r.DisplayName, r.TotalTokens, totalRangeTokens, maxVal,
                    r.InputTokens, r.CacheReadTokens, r.ThinkingTokens, r.ResponseTokens,
                    r.AvgTokPerSec, r.CallCount, isClickable: false));
            }
        }
        else if (SelectedRankingTabIndex == 1)
        {
            var sorted = CopyAndSortRows(snapshot.WorkspaceRankings, static r => r.TotalTokens, static r => r.AvgTokPerSec, static r => r.CallCount, out var maxVal);
            for (var i = 0; i < sorted.Count; i++)
            {
                var r = sorted[i];
                ActiveRankingRows.Add(CreateBarRow(
                    null, r.WorkspaceName, r.TotalTokens, totalRangeTokens, maxVal,
                    r.InputTokens, r.CacheReadTokens, r.ThinkingTokens, r.ResponseTokens,
                    r.AvgTokPerSec, r.CallCount, isClickable: false));
            }
        }
        else
        {
            var sorted = CopyAndSortRows(snapshot.ConversationRankings, static r => r.TotalTokens, static r => r.AvgTokPerSec, static r => r.CallCount, out var maxVal);
            for (var i = 0; i < sorted.Count; i++)
            {
                var r = sorted[i];
                ActiveRankingRows.Add(CreateBarRow(
                    r.ConversationId, r.Title, r.TotalTokens, totalRangeTokens, maxVal,
                    r.InputTokens, r.CacheReadTokens, r.ThinkingTokens, r.ResponseTokens,
                    r.AvgTokPerSec, r.CallCount, isClickable: true));
            }
        }
    }

    private List<T> CopyAndSortRows<T>(
        IReadOnlyList<T> source,
        Func<T, long> tokensSelector,
        Func<T, double?> speedSelector,
        Func<T, int> callsSelector,
        out long maxTokens)
    {
        var list = new List<T>(source.Count);
        maxTokens = 1L;
        for (var i = 0; i < source.Count; i++)
        {
            var item = source[i];
            list.Add(item);
            var tok = tokensSelector(item);
            if (tok > maxTokens)
            {
                maxTokens = tok;
            }
        }

        switch (SelectedRankingSortIndex)
        {
            case 1:
                list.Sort((a, b) => (speedSelector(b) ?? -1).CompareTo(speedSelector(a) ?? -1));
                break;
            case 2:
                list.Sort((a, b) => callsSelector(b).CompareTo(callsSelector(a)));
                break;
            default:
                list.Sort((a, b) => tokensSelector(b).CompareTo(tokensSelector(a)));
                break;
        }

        return list;
    }

    private static RankedBarRowVm CreateBarRow(
        string? conversationId,
        string title,
        long totalTokens,
        long totalRangeTokens,
        long maxRowTokens,
        long inputTokens,
        long cacheTokens,
        long thinkingTokens,
        long responseTokens,
        double? avgSpeed,
        int calls,
        bool isClickable)
    {
        var sharePct = (double)totalTokens / totalRangeTokens * 100.0;
        return new RankedBarRowVm(
            conversationId,
            title,
            string.Create(CultureInfo.InvariantCulture, $"{sharePct:F1}%"),
            UsageFormatters.FormatTokensCompact(totalTokens),
            avgSpeed.HasValue ? string.Create(CultureInfo.InvariantCulture, $"{avgSpeed.Value:F0} tok/s") : "—",
            inputTokens,
            cacheTokens,
            thinkingTokens,
            responseTokens,
            Math.Clamp((double)totalTokens / maxRowTokens, 0.04, 1.0),
            UsageFormatters.FormatTokensCompact(inputTokens),
            UsageFormatters.FormatTokensCompact(cacheTokens),
            UsageFormatters.FormatTokensCompact(thinkingTokens),
            UsageFormatters.FormatTokensCompact(responseTokens),
            $"调用 {calls:N0}",
            isClickable);
    }

    private void SyncYearsAndMonthly()
    {
        var years = _dataService.GetAvailableYears();
        if (!AvailableYears.SequenceEqual(years))
        {
            AvailableYears.Clear();
            foreach (var y in years)
            {
                AvailableYears.Add(y);
            }
        }

        HasMultipleYears = AvailableYears.Count > 1;
        var idx = AvailableYears.IndexOf(_selectedYear);
        if (idx < 0 && AvailableYears.Count > 0)
        {
            idx = 0;
            _selectedYear = AvailableYears[0];
        }
        if (idx >= 0 && SelectedYearIndex != idx)
        {
            SelectedYearIndex = idx;
        }

        ApplyMonthlySeries();
    }

    private void ApplyMonthlySeries()
    {
        MonthlyYearText = _selectedYear.ToString(CultureInfo.InvariantCulture);
        MonthlyBuckets = _dataService.GetMonthlySeries(_selectedYear);
    }

    [ReactiveCommand]
    private void OpenRankedRow(RankedBarRowVm? row)
    {
        if (row is null || !row.IsClickable || string.IsNullOrEmpty(row.ConversationId))
        {
            return;
        }

        _callDetailsViewModel.InspectConversation(row.ConversationId);
        HostScreen.NavigateTo("calls", resetStack: true);
    }

    public void Dispose()
    {
        _rankingSubscription.Dispose();
        _rangeSubscription.Dispose();
        _dateSubscription.Dispose();
        _yearSubscription.Dispose();
    }
}
