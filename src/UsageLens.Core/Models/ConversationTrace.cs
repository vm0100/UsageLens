namespace UsageLens.Core.Models;

public enum AgentEventKind
{
    LlmThinking,
    LlmResponse,
    Command,
    FileOp,
    McpTool,
    SearchOrWeb,
    Subagent,
    Compaction,
    OtherTool
}

public sealed record AgentExecutionEvent(
    int StepIndex,
    int TurnIndex,
    DateTimeOffset CreatedAt,
    AgentEventKind Kind,
    string KindLabel,
    string Title,
    string DetailText,
    string Status,
    double? DurationSec,
    bool HasModelUsage,
    string? ModelDisplayName,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    long EstimatedContextTokens,
    long MaxContextTokens,
    double? TokPerSec,
    double? TtftSec,
    double? ThinkingDurationSec)
{
    public long TotalPromptTokens => InputTokens + CacheReadTokens;
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;

    public double? ContextUsagePercent => MaxContextTokens > 0 && EstimatedContextTokens > 0
        ? Math.Min(100.0, (double)EstimatedContextTokens / MaxContextTokens * 100.0)
        : null;
}

public sealed record ConversationTurnTrace(
    int TurnIndex,
    DateTimeOffset StartedAt,
    string UserPrompt,
    int LlmStepCount,
    int ToolStepCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    long PeakContextTokens,
    long MaxContextTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec,
    double? TotalDurationSec,
    IReadOnlyList<AgentExecutionEvent> Events)
{
    public long TotalPromptTokens => InputTokens + CacheReadTokens;
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record ConversationTraceRecord(
    string ConversationId,
    string Title,
    string WorkspaceName,
    IReadOnlyList<ConversationTurnTrace> Turns);
