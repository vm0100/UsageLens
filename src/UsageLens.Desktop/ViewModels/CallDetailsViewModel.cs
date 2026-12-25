using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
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
    private static readonly IBrush LlmThinkBg = new SolidColorBrush(Color.FromArgb(24, 124, 92, 230));
    private static readonly IBrush LlmThinkFg = new SolidColorBrush(Color.Parse("#6D48E5"));
    private static readonly IBrush LlmReplyBg = new SolidColorBrush(Color.FromArgb(24, 37, 99, 235));
    private static readonly IBrush LlmReplyFg = new SolidColorBrush(Color.Parse("#2563EB"));
    private static readonly IBrush CmdBg = new SolidColorBrush(Color.FromArgb(26, 236, 107, 21));
    private static readonly IBrush CmdFg = new SolidColorBrush(Color.Parse("#C2550A"));
    private static readonly IBrush FileBg = new SolidColorBrush(Color.FromArgb(24, 19, 154, 176));
    private static readonly IBrush FileFg = new SolidColorBrush(Color.Parse("#0E7C90"));
    private static readonly IBrush McpBg = new SolidColorBrush(Color.FromArgb(24, 35, 160, 90));
    private static readonly IBrush McpFg = new SolidColorBrush(Color.Parse("#15803D"));
    private static readonly IBrush SearchBg = new SolidColorBrush(Color.FromArgb(24, 14, 116, 144));
    private static readonly IBrush SearchFg = new SolidColorBrush(Color.Parse("#0E7490"));
    private static readonly IBrush SubagentBg = new SolidColorBrush(Color.FromArgb(24, 178, 79, 216));
    private static readonly IBrush SubagentFg = new SolidColorBrush(Color.Parse("#9333EA"));
    private static readonly IBrush CompactBg = new SolidColorBrush(Color.FromArgb(26, 237, 176, 12));
    private static readonly IBrush CompactFg = new SolidColorBrush(Color.Parse("#A16207"));
    private static readonly IBrush OtherBg = new SolidColorBrush(Color.FromArgb(20, 71, 85, 105));
    private static readonly IBrush OtherFg = new SolidColorBrush(Color.Parse("#475569"));

    private readonly UsageDataService _dataService;
    private readonly IDisposable _querySubscription;
    private readonly IDisposable _selectionSubscription;
    private string? _selectedConversationId;
    private long _traceLoadVersion;
    private long _appliedRevision = -1;
    private bool _isActive;
    private bool _summaryDirty = true;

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

        _querySubscription = this.WhenAnyValue(
                static x => x.ViewModeIndex,
                static x => x.SelectedRangeIndex,
                static x => x.SearchText,
                static x => x.LineMetricIndex,
                static x => x.FitMetricIndex,
                static x => x.TurnsDescending)
            .Subscribe(_ =>
            {
                IsSessionModeVisible = ViewModeIndex == 0;
                IsSummaryModeVisible = ViewModeIndex == 1;
                TurnOrderButtonText = TurnsDescending ? "最新在前" : "正序时间线";
                _summaryDirty = true;
                if (_isActive)
                {
                    RebuildAll();
                }
            });

        _selectionSubscription = this.WhenAnyValue(static x => x.SelectedConversation)
            .Subscribe(item =>
            {
                if (item is null || !_isActive)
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

        SelectedConversation = nextSelected;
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

            var totalLlm = trace.Turns.Sum(static t => t.LlmStepCount);
            var totalTools = trace.Turns.Sum(static t => t.ToolStepCount);
            SelectedMetaText = $"{trace.WorkspaceName} · {trace.Turns.Count} 轮 · {totalLlm} 次 LLM · {totalTools} 次工具";

            var maxTurnTok = Math.Max(1L, trace.Turns.Max(static t => t.TotalTokens));
            var orderedTurns = TurnsDescending
                ? trace.Turns.OrderByDescending(static t => t.TurnIndex).ToList()
                : trace.Turns.OrderBy(static t => t.TurnIndex).ToList();

            for (var i = 0; i < orderedTurns.Count; i++)
            {
                var t = orderedTurns[i];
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
        var (bg, fg) = ev.Kind switch
        {
            AgentEventKind.LlmThinking => (LlmThinkBg, LlmThinkFg),
            AgentEventKind.LlmResponse => (LlmReplyBg, LlmReplyFg),
            AgentEventKind.Command => (CmdBg, CmdFg),
            AgentEventKind.FileOp => (FileBg, FileFg),
            AgentEventKind.McpTool => (McpBg, McpFg),
            AgentEventKind.SearchOrWeb => (SearchBg, SearchFg),
            AgentEventKind.Subagent => (SubagentBg, SubagentFg),
            AgentEventKind.Compaction => (CompactBg, CompactFg),
            _ => (OtherBg, OtherFg)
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
            bg,
            fg,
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
        _querySubscription.Dispose();
        _selectionSubscription.Dispose();
    }
}
