using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive.Linq;
using Avalonia.Threading;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UsageLens.Core.Analytics;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;
using UsageLens.Core.Services;
using UsageLens.Desktop.Controls;

namespace UsageLens.Desktop.ViewModels;

public sealed partial class CallDetailsViewModel : ReactiveObject, IRoutableViewModel, IDisposable
{
    private readonly UsageDataService _dataService;
    private readonly IDisposable _scopeSubscription;
    private readonly IDisposable _searchSubscription;
    private readonly IDisposable _turnOrderSubscription;
    private readonly IDisposable _lineMetricSubscription;
    private readonly IDisposable _fitMetricSubscription;
    private readonly IDisposable _selectionSubscription;
    private IReadOnlyList<ModelCallStep>? _cachedSummarySteps;
    private string? _selectedConversationId;
    private long _traceLoadVersion;
    private long _appliedRevision = -1;
    private bool _isActive;
    private bool _summaryDirty = true;
    private bool _suppressSelectionLoad;

    [Reactive] private int _viewModeIndex; // 0 = 按会话（宽屏主从时间线）, 1 = 总汇总
    [Reactive] private int _selectedRangeIndex; // 0=今天, 1=7天, 2=30天, 3=全部
    [Reactive] private string _searchText = string.Empty;
    [Reactive] private ConversationListItemVm? _selectedConversation;
    [Reactive] private bool _turnsDescending = true;
    [Reactive] private string _turnOrderButtonText = "最新在前";
    [Reactive] private bool _isLoadingTrace;

    [Reactive] private bool _isSessionModeVisible = true;
    [Reactive] private bool _isSummaryModeVisible;

    // 右侧所选会话概览
    [Reactive] private bool _hasSelectedConversation;
    [Reactive] private string _selectedTitle = "选择左侧会话查看每轮执行明细";
    [Reactive] private string _selectedMetaText = string.Empty;
    [Reactive] private string _selectedTotalTokensText = "0";
    [Reactive] private string _selectedCacheHitText = "—";
    [Reactive] private string _selectedAvgSpeedText = "—";
    [Reactive] private string _selectedAvgTtftText = "—";
    [Reactive] private string _selectedPeakContextText = "—";
    [Reactive] private long _selectedInputTokens;
    [Reactive] private long _selectedCacheTokens;
    [Reactive] private long _selectedThinkingTokens;
    [Reactive] private long _selectedResponseTokens;

    // 总汇总图状态
    [Reactive] private int _lineMetricIndex;
    [Reactive] private string _lineAccentColor = "#2563EB";
    [Reactive] private string _lineUnitHint = "tokens";
    [Reactive] private IReadOnlyList<StepChartPoint> _lineChartPoints = [];

    [Reactive] private int _fitMetricIndex;
    [Reactive] private string _fitUnitHint = "tps";
    [Reactive] private IReadOnlyList<FitScatterSample> _fitSamples = [];

    public CallDetailsViewModel(IScreen hostScreen, UsageDataService dataService)
    {
        HostScreen = hostScreen;
        _dataService = dataService;

        _scopeSubscription = this.WhenAnyValue(
                static x => x.ViewModeIndex,
                static x => x.SelectedRangeIndex)
            .Subscribe(_ =>
            {
                IsSessionModeVisible = ViewModeIndex == 0;
                IsSummaryModeVisible = ViewModeIndex == 1;
                _summaryDirty = true;
                if (_isActive)
                {
                    RebuildAll();
                }
            });

        _searchSubscription = this.WhenAnyValue(static x => x.SearchText)
            .Skip(1)
            .DistinctUntilChanged()
            .Throttle(TimeSpan.FromMilliseconds(180))
            .Subscribe(_ => Dispatcher.UIThread.Post(() =>
            {
                _summaryDirty = true;
                if (_isActive)
                {
                    RebuildAll();
                }
            }));

        _turnOrderSubscription = this.WhenAnyValue(static x => x.TurnsDescending)
            .Skip(1)
            .DistinctUntilChanged()
            .Subscribe(desc =>
            {
                TurnOrderButtonText = desc ? "最新在前" : "正序时间线";
                ReverseTurnsInPlace();
            });

        _lineMetricSubscription = this.WhenAnyValue(static x => x.LineMetricIndex)
            .Skip(1)
            .DistinctUntilChanged()
            .Subscribe(_ =>
            {
                if (_isActive && ViewModeIndex == 1 && _cachedSummarySteps is not null)
                {
                    RebuildCumulativeLineChart(_cachedSummarySteps);
                }
            });

        _fitMetricSubscription = this.WhenAnyValue(static x => x.FitMetricIndex)
            .Skip(1)
            .DistinctUntilChanged()
            .Subscribe(_ =>
            {
                if (_isActive && ViewModeIndex == 1 && _cachedSummarySteps is not null)
                {
                    RebuildFitScatterChart(_cachedSummarySteps);
                }
            });

        _selectionSubscription = this.WhenAnyValue(static x => x.SelectedConversation)
            .Subscribe(item =>
            {
                if (_suppressSelectionLoad || item is null || !_isActive)
                {
                    return;
                }

                if (!string.Equals(_selectedConversationId, item.ConversationId, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedConversationId = item.ConversationId;
                    _ = LoadSelectedConversationTraceAsync(item.ConversationId);
                }
            });
    }

    public string UrlPathSegment => "calls";
    public IScreen HostScreen { get; }

    public ObservableCollection<ConversationListItemVm> Conversations { get; } = [];
    public ObservableCollection<TurnTraceItemVm> Turns { get; } = [];
    public ObservableCollection<SessionModelSummaryRowVm> ModelSummaries { get; } = [];

    public void SetActive(bool active)
    {
        _isActive = active;
        if (active && (_appliedRevision != _dataService.DataRevision || (ViewModeIndex == 1 && _summaryDirty)))
        {
            ApplyData();
        }
    }

    public void ReleaseViewBuffers()
    {
        _isActive = false;
        _appliedRevision = -1;
        _summaryDirty = true;
        _cachedSummarySteps = null;
        Interlocked.Increment(ref _traceLoadVersion);
        SelectedConversation = null;
        Conversations.Clear();
        Turns.Clear();
        ModelSummaries.Clear();
        LineChartPoints = [];
        FitSamples = [];
    }

    public void InspectConversation(string conversationId)
    {
        _selectedConversationId = conversationId;
        ViewModeIndex = 0;

        var matching = _dataService.QueryConversationHeaders(ResolveWindowStart(), SearchText);
        if (!matching.Any(c => c.ConversationId.Equals(conversationId, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedRangeIndex = 3;
        }

        _isActive = true;
        _appliedRevision = -1;
        ApplyData();
    }

    public void ApplyData()
    {
        _summaryDirty = true;
        if (!_isActive)
        {
            return;
        }

        _appliedRevision = _dataService.DataRevision;
        RebuildAll();
    }

    [ReactiveCommand]
    private void ToggleTurnOrder() => TurnsDescending = !TurnsDescending;

    [ReactiveCommand]
    private void ExpandAllTurns()
    {
        foreach (var t in Turns)
        {
            t.SetExpanded(true);
        }
    }

    [ReactiveCommand]
    private void CollapseAllTurns()
    {
        foreach (var t in Turns)
        {
            t.SetExpanded(false);
        }
    }

    private void RebuildAll()
    {
        if (ViewModeIndex == 0)
        {
            RebuildConversationList(_dataService.QueryConversationHeaders(ResolveWindowStart(), SearchText));
        }
        else if (_summaryDirty)
        {
            RebuildSummaryForScope(_dataService.QueryStepsInWindow(ResolveWindowStart(), SearchText));
            _summaryDirty = false;
        }
    }

    private void RebuildConversationList(IReadOnlyList<UsageLens.Core.Storage.ConversationLedgerHeader> matching)
    {
        var maxTok = 1L;
        for (var i = 0; i < matching.Count; i++)
        {
            if (matching[i].TotalTokens > maxTok) maxTok = matching[i].TotalTokens;
        }

        Conversations.Clear();
        ConversationListItemVm? nextSelected = null;

        for (var i = 0; i < matching.Count; i++)
        {
            var conv = matching[i];
            var row = new ConversationListItemVm(
                conv.ConversationId,
                conv.Title,
                conv.WorkspaceName,
                conv.LastModifiedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
                string.Empty,
                conv.CallCount,
                UsageFormatters.FormatTokensCompact(conv.TotalTokens),
                UsageFormatters.FormatPercent(conv.CacheHitPercent),
                conv.AvgTokPerSec.HasValue ? string.Create(CultureInfo.InvariantCulture, $"{conv.AvgTokPerSec.Value:F0} tok/s") : "—",
                conv.InputTokens,
                conv.CacheReadTokens,
                conv.ThinkingTokens,
                conv.ResponseTokens,
                Math.Clamp((double)conv.TotalTokens / maxTok, 0.05, 1.0));

            Conversations.Add(row);
            if (_selectedConversationId is not null
                && conv.ConversationId.Equals(_selectedConversationId, StringComparison.OrdinalIgnoreCase))
            {
                nextSelected = row;
            }
        }

        if (nextSelected is null && Conversations.Count > 0)
        {
            nextSelected = Conversations[0];
            _selectedConversationId = nextSelected.ConversationId;
        }

        _suppressSelectionLoad = true;
        try
        {
            SelectedConversation = nextSelected;
        }
        finally
        {
            _suppressSelectionLoad = false;
        }

        if (nextSelected is not null)
        {
            _ = LoadSelectedConversationTraceAsync(nextSelected.ConversationId);
        }
        else
        {
            HasSelectedConversation = false;
            Turns.Clear();
        }
    }

    private void ReverseTurnsInPlace()
    {
        if (Turns.Count <= 1)
        {
            return;
        }

        var items = new TurnTraceItemVm[Turns.Count];
        Turns.CopyTo(items, 0);
        Array.Reverse(items);
        Turns.Clear();
        for (var i = 0; i < items.Length; i++)
        {
            Turns.Add(items[i]);
        }
    }

    private DateTimeOffset? ResolveWindowStart()
    {
        var now = DateTimeOffset.Now;
        var todayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        return SelectedRangeIndex switch
        {
            0 => todayStart,
            1 => todayStart.AddDays(-6),
            2 => todayStart.AddDays(-29),
            _ => null
        };
    }

    private async Task LoadSelectedConversationTraceAsync(string conversationId)
    {
        var version = Interlocked.Increment(ref _traceLoadVersion);
        var conv = _dataService.FindConversationHeader(conversationId);
        if (conv is null)
        {
            HasSelectedConversation = false;
            Turns.Clear();
            return;
        }

        HasSelectedConversation = true;
        SelectedTitle = conv.Title;
        SelectedTotalTokensText = UsageFormatters.FormatTokensCompact(conv.TotalTokens);
        SelectedCacheHitText = UsageFormatters.FormatPercent(conv.CacheHitPercent);
        SelectedAvgSpeedText = UsageFormatters.FormatSpeed(conv.AvgTokPerSec);
        SelectedAvgTtftText = UsageFormatters.FormatDuration(conv.AvgTtftSec);
        SelectedPeakContextText = UsageFormatters.FormatTokensCompact(conv.PeakContextTokens);
        SelectedInputTokens = conv.InputTokens;
        SelectedCacheTokens = conv.CacheReadTokens;
        SelectedThinkingTokens = conv.ThinkingTokens;
        SelectedResponseTokens = conv.ResponseTokens;
        IsLoadingTrace = true;

        var trace = await _dataService.LoadConversationTraceAsync(conversationId);
        if (version != Volatile.Read(ref _traceLoadVersion))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (version != Volatile.Read(ref _traceLoadVersion))
            {
                return;
            }

            IsLoadingTrace = false;
            Turns.Clear();

            if (trace is null || trace.Turns.Count == 0)
            {
                SelectedMetaText = trace is null
                    ? $"{conv.WorkspaceName} · {conv.CallCount} 次调用（已归档）"
                    : $"{conv.WorkspaceName} · {conv.CallCount} 次调用";
                return;
            }

            var totalLlm = 0;
            var totalTools = 0;
            var maxTurnTok = 1L;
            var turns = trace.Turns;
            for (var i = 0; i < turns.Count; i++)
            {
                var t = turns[i];
                totalLlm += t.LlmStepCount;
                totalTools += t.ToolStepCount;
                if (t.TotalTokens > maxTurnTok)
                {
                    maxTurnTok = t.TotalTokens;
                }
            }

            SelectedMetaText = $"{trace.WorkspaceName} · {turns.Count} 轮 · {totalLlm} 次 LLM · {totalTools} 次工具";

            var desc = TurnsDescending;
            for (var i = 0; i < turns.Count; i++)
            {
                var t = turns[desc ? turns.Count - 1 - i : i];
                var countsText = $"{t.LlmStepCount} LLM · {t.ToolStepCount} 工具";

                Turns.Add(new TurnTraceItemVm(
                    t.TurnIndex,
                    $"第 {t.TurnIndex} 轮",
                    t.StartedAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    t.UserPrompt,
                    countsText,
                    UsageFormatters.FormatTokensCompact(t.TotalTokens),
                    UsageFormatters.FormatPercent(t.CacheHitPercent),
                    UsageFormatters.FormatSpeed(t.AvgTokPerSec),
                    UsageFormatters.FormatDuration(t.AvgTtftSec),
                    UsageFormatters.FormatDuration(t.TotalDurationSec),
                    t.InputTokens,
                    t.CacheReadTokens,
                    t.ThinkingTokens,
                    t.ResponseTokens,
                    Math.Clamp((double)t.TotalTokens / maxTurnTok, 0.04, 1.0),
                    t.Events,
                    MapEventVm,
                    isExpanded: i < 2));
            }
        });
    }

    private static AgentEventItemVm MapEventVm(AgentExecutionEvent ev)
    {
        var tagColor = ev.Kind switch
        {
            AgentEventKind.LlmThinking => "purple",
            AgentEventKind.LlmResponse => "blue",
            AgentEventKind.Command => "orange",
            AgentEventKind.FileOp => "cyan",
            AgentEventKind.McpTool => "green",
            AgentEventKind.SearchOrWeb => "geekblue",
            AgentEventKind.Subagent => "magenta",
            AgentEventKind.Compaction => "gold",
            _ => "default"
        };

        var ctxText = ev.HasModelUsage && ev.EstimatedContextTokens > 0
            ? (ev.ContextUsagePercent.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"上下文 {UsageFormatters.FormatTokensCompact(ev.EstimatedContextTokens)} ({ev.ContextUsagePercent.Value:F0}%)")
                : $"上下文 {UsageFormatters.FormatTokensCompact(ev.EstimatedContextTokens)}")
            : string.Empty;

        var cacheText = ev.HasModelUsage
            ? $"缓存 {UsageFormatters.FormatTokensCompact(ev.CacheReadTokens)} ({UsageFormatters.FormatPercent(ev.CacheHitPercent)})"
            : string.Empty;

        var tokText = ev.HasModelUsage
            ? (ev.ThinkingTokens > 0
                ? $"总 {UsageFormatters.FormatTokensCompact(ev.TotalTokens)} · 输 {UsageFormatters.FormatTokensCompact(ev.InputTokens)} · 出 {UsageFormatters.FormatTokensCompact(ev.OutputTokens)} (思 {UsageFormatters.FormatTokensCompact(ev.ThinkingTokens)})"
                : $"总 {UsageFormatters.FormatTokensCompact(ev.TotalTokens)} · 输 {UsageFormatters.FormatTokensCompact(ev.InputTokens)} · 出 {UsageFormatters.FormatTokensCompact(ev.OutputTokens)}")
            : string.Empty;

        var speedText = ev.HasModelUsage && ev.TokPerSec.HasValue
            ? $"速度 {UsageFormatters.FormatSpeed(ev.TokPerSec)}"
            : string.Empty;

        var ttftText = ev.HasModelUsage && ev.TtftSec.HasValue
            ? $"首字 {UsageFormatters.FormatDuration(ev.TtftSec)}"
            : string.Empty;

        var durText = ev.DurationSec.HasValue ? UsageFormatters.FormatDuration(ev.DurationSec) : string.Empty;

        return new AgentEventItemVm(
            $"#{ev.StepIndex}",
            ev.CreatedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            ev.KindLabel,
            tagColor,
            ev.Title.Replace('\r', ' ').Replace('\n', ' ').Trim(),
            ev.DetailText,
            !string.IsNullOrWhiteSpace(ev.DetailText),
            ev.ModelDisplayName ?? string.Empty,
            !string.IsNullOrWhiteSpace(ev.ModelDisplayName),
            durText,
            !string.IsNullOrWhiteSpace(durText),
            ev.HasModelUsage,
            speedText,
            !string.IsNullOrEmpty(speedText),
            ttftText,
            !string.IsNullOrEmpty(ttftText),
            ctxText,
            !string.IsNullOrEmpty(ctxText),
            cacheText,
            tokText);
    }

    private void RebuildSummaryForScope(IReadOnlyList<ModelCallStep> steps)
    {
        _cachedSummarySteps = steps;
        ModelSummaries.Clear();
        LineChartPoints = [];
        FitSamples = [];

        var summary = UsageAggregator.Summarize(steps);

        RebuildCumulativeLineChart(steps);
        RebuildFitScatterChart(steps);

        var modelSteps = new Dictionary<string, List<ModelCallStep>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!modelSteps.TryGetValue(s.ModelDisplayName, out var bucket))
            {
                bucket = [];
                modelSteps[s.ModelDisplayName] = bucket;
            }
            bucket.Add(s);
        }

        var modelGroups = new List<(string Name, UsageMetricsSummary Summary)>(modelSteps.Count);
        foreach (var (name, list) in modelSteps)
        {
            modelGroups.Add((name, UsageAggregator.Summarize(list)));
        }
        modelGroups.Sort(static (a, b) => b.Summary.TotalTokens.CompareTo(a.Summary.TotalTokens));

        var totalScopeTok = Math.Max(1L, summary.TotalTokens);
        var maxModelTok = Math.Max(1L, modelGroups.Count > 0 ? modelGroups[0].Summary.TotalTokens : 1L);

        foreach (var (name, m) in modelGroups)
        {
            var share = (double)m.TotalTokens / totalScopeTok * 100.0;
            ModelSummaries.Add(new SessionModelSummaryRowVm(
                name,
                string.Create(CultureInfo.InvariantCulture, $"{share:F1}%"),
                UsageFormatters.FormatTokensCompact(m.TotalTokens),
                m.InputTokens,
                m.CacheReadTokens,
                m.ThinkingTokens,
                m.ResponseTokens,
                Math.Clamp((double)m.TotalTokens / maxModelTok, 0.04, 1.0),
                UsageFormatters.FormatTokensCompact(m.InputTokens),
                UsageFormatters.FormatTokensCompact(m.CacheReadTokens),
                UsageFormatters.FormatTokensCompact(m.ThinkingTokens),
                UsageFormatters.FormatTokensCompact(m.ResponseTokens),
                $"调用 {m.CallCount:N0}",
                $"均速 {UsageFormatters.FormatSpeed(m.AvgTokPerSec)} · 首字 {UsageFormatters.FormatDuration(m.AvgTtftSec)} · 缓存 {UsageFormatters.FormatPercent(m.CacheHitPercent)}"));
        }
    }

    private void RebuildCumulativeLineChart(IReadOnlyList<ModelCallStep> steps)
    {
        var pts = new List<StepChartPoint>(steps.Count);
        var seq = 1;
        switch (LineMetricIndex)
        {
            case 1:
                LineAccentColor = "#7C5CE6";
                LineUnitHint = "tokens";
                foreach (var s in steps)
                {
                    pts.Add(new StepChartPoint(
                        seq++, s.ModelDisplayName, s.EstimatedContextTokens,
                        $"上下文 {UsageFormatters.FormatTokens(s.EstimatedContextTokens)}",
                        $"缓存比 {UsageFormatters.FormatPercent(s.CacheHitPercent)}"));
                }
                break;

            case 2:
                LineAccentColor = "#23A05A";
                LineUnitHint = "tps";
                foreach (var s in steps)
                {
                    if (!s.TokPerSec.HasValue) continue;
                    pts.Add(new StepChartPoint(
                        seq++, s.ModelDisplayName, s.TokPerSec.Value,
                        $"速度 {UsageFormatters.FormatSpeed(s.TokPerSec)}",
                        $"输出 {UsageFormatters.FormatTokensCompact(s.OutputTokens)}"));
                }
                break;

            case 3:
                LineAccentColor = "#EC6B15";
                LineUnitHint = "sec";
                foreach (var s in steps)
                {
                    if (!s.TtftSec.HasValue) continue;
                    pts.Add(new StepChartPoint(
                        seq++, s.ModelDisplayName, s.TtftSec.Value,
                        $"首字 {UsageFormatters.FormatDuration(s.TtftSec)}",
                        $"耗时 {UsageFormatters.FormatDuration(s.TotalDurationSec)}"));
                }
                break;

            default:
                LineAccentColor = "#2563EB";
                LineUnitHint = "tokens";
                long running = 0;
                foreach (var s in steps)
                {
                    running += s.TotalTokens;
                    pts.Add(new StepChartPoint(
                        seq++, s.ModelDisplayName, running,
                        $"累计 {UsageFormatters.FormatTokens(running)}",
                        $"本步 {UsageFormatters.FormatTokensCompact(s.TotalTokens)} · 缓存 {UsageFormatters.FormatPercent(s.CacheHitPercent)}"));
                }
                break;
        }

        LineChartPoints = pts;
    }

    private void RebuildFitScatterChart(IReadOnlyList<ModelCallStep> steps)
    {
        var samples = new List<FitScatterSample>(steps.Count);
        var seq = 1;

        switch (FitMetricIndex)
        {
            case 1:
                FitUnitHint = "sec";
                foreach (var s in steps)
                {
                    if (UsageAggregator.IsValidTtftSample(s))
                    {
                        samples.Add(new FitScatterSample(seq++, s.TtftSec!.Value, s.ModelDisplayName));
                    }
                }
                break;

            case 2:
                FitUnitHint = "pct";
                foreach (var s in steps)
                {
                    if (s.CacheHitPercent.HasValue)
                    {
                        samples.Add(new FitScatterSample(seq++, s.CacheHitPercent.Value, s.ModelDisplayName));
                    }
                }
                break;

            default:
                FitUnitHint = "tps";
                foreach (var s in steps)
                {
                    if (s.SpeedSampleEligible && s.TokPerSec is > 0)
                    {
                        samples.Add(new FitScatterSample(seq++, s.TokPerSec.Value, s.ModelDisplayName));
                    }
                }
                break;
        }

        FitSamples = samples;
    }

    public void Dispose()
    {
        _scopeSubscription.Dispose();
        _searchSubscription.Dispose();
        _turnOrderSubscription.Dispose();
        _lineMetricSubscription.Dispose();
        _fitMetricSubscription.Dispose();
        _selectionSubscription.Dispose();
    }
}
