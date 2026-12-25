namespace UsageLens.Core.Models;

public sealed record ConversationUsageRecord(
    string ConversationId,
    string Title,
    string WorkspacePath,
    string WorkspaceName,
    string SourceProduct,
    DateTimeOffset LastModifiedAt,
    IReadOnlyList<ModelCallStep> Steps,
    ContextWindowBreakdown? LatestContextBreakdown = null)
{
    public int CallCount => Steps.Count;
    public long InputTokens { get; } = Steps.Sum(static s => s.InputTokens);
    public long CacheReadTokens { get; } = Steps.Sum(static s => s.CacheReadTokens);
    public long OutputTokens { get; } = Steps.Sum(static s => s.OutputTokens);
    public long ThinkingTokens { get; } = Steps.Sum(static s => s.ThinkingTokens);
    public long ResponseTokens { get; } = Steps.Sum(static s => s.ResponseTokens);
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}
