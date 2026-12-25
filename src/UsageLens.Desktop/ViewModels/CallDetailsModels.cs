using Avalonia.Media;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using UsageLens.Core.Models;

namespace UsageLens.Desktop.ViewModels;

public sealed record ConversationListItemVm(
    string ConversationId,
    string Title,
    string WorkspaceName,
    string TimeText,
    string PrimaryModel,
    int CallCount,
    string TotalTokensText,
    string CacheHitText,
    string SpeedText,
    long InputTokens,
    long CacheReadTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double ScaleRatio);

public sealed record AgentEventItemVm(
    string StepBadge,
    string TimeText,
    string KindLabel,
    IBrush KindBadgeBg,
    IBrush KindBadgeFg,
    string Title,
    string DetailText,
    bool HasDetail,
    string ModelText,
    bool HasModel,
    string DurationText,
    bool HasDuration,
    bool HasModelUsage,
    string SpeedText,
    bool HasSpeed,
    string TtftText,
    bool HasTtft,
    string ContextText,
    bool HasContext,
    string CacheText,
    string TokensText);

public sealed partial class TurnTraceItemVm : ReactiveObject
{
    private readonly IReadOnlyList<AgentExecutionEvent> _rawEvents;
    private readonly Func<AgentExecutionEvent, AgentEventItemVm> _mapper;
    private IReadOnlyList<AgentEventItemVm>? _materializedEvents;

    [Reactive] private bool _isExpanded;
    [Reactive] private string _expandChevron;
    [Reactive] private IReadOnlyList<AgentEventItemVm> _visibleEvents;

    public TurnTraceItemVm(
        int turnIndex,
        string turnBadge,
        string timeText,
        string userPrompt,
        string countsText,
        string totalTokensText,
        string cacheHitText,
        string speedText,
        string ttftText,
        string durationText,
        long inputTokens,
        long cacheReadTokens,
        long thinkingTokens,
        long responseTokens,
        double scaleRatio,
        IReadOnlyList<AgentExecutionEvent> rawEvents,
        Func<AgentExecutionEvent, AgentEventItemVm> mapper,
        bool isExpanded)
    {
        TurnIndex = turnIndex;
        TurnBadge = turnBadge;
        DetailMetaText = $"{timeText} · {countsText}";
        UserPrompt = userPrompt;
        PromptTitle = userPrompt.Replace('\r', ' ').Replace('\n', ' ').Trim();
        HasExpandedPrompt = userPrompt.Contains('\n') || PromptTitle.Length > 36;
        TotalTokensText = totalTokensText;
        CacheHitText = cacheHitText;
        SpeedText = speedText;
        TtftText = ttftText;
        DurationText = durationText;
        InputTokens = inputTokens;
        CacheReadTokens = cacheReadTokens;
        ThinkingTokens = thinkingTokens;
        ResponseTokens = responseTokens;
        ScaleRatio = scaleRatio;
        _rawEvents = rawEvents;
        _mapper = mapper;

        _isExpanded = isExpanded;
        _expandChevron = isExpanded ? "▾" : "▸";
        _visibleEvents = isExpanded ? MaterializeEvents() : [];
    }

    public int TurnIndex { get; }
    public string TurnBadge { get; }
    public string DetailMetaText { get; }
    public string UserPrompt { get; }
    public string PromptTitle { get; }
    public bool HasExpandedPrompt { get; }
    public string TotalTokensText { get; }
    public string CacheHitText { get; }
    public string SpeedText { get; }
    public string TtftText { get; }
    public string DurationText { get; }
    public long InputTokens { get; }
    public long CacheReadTokens { get; }
    public long ThinkingTokens { get; }
    public long ResponseTokens { get; }
    public double ScaleRatio { get; }

    public void SetExpanded(bool expanded)
    {
        if (IsExpanded == expanded)
        {
            return;
        }

        IsExpanded = expanded;
        ExpandChevron = expanded ? "▾" : "▸";
        VisibleEvents = expanded ? MaterializeEvents() : [];
    }

    private IReadOnlyList<AgentEventItemVm> MaterializeEvents()
    {
        if (_materializedEvents is not null)
        {
            return _materializedEvents;
        }

        var list = new List<AgentEventItemVm>(_rawEvents.Count);
        for (var i = 0; i < _rawEvents.Count; i++)
        {
            list.Add(_mapper(_rawEvents[i]));
        }

        _materializedEvents = list;
        return list;
    }

    [ReactiveCommand]
    private void ToggleExpand() => SetExpanded(!IsExpanded);
}

public sealed record SessionModelSummaryRowVm(
    string ModelDisplayName,
    string ShareText,
    string TotalTokensText,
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
    string FooterMetricsText);
