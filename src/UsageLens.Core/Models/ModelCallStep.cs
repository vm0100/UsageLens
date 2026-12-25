namespace UsageLens.Core.Models;

public sealed record ModelCallStep(
    string ConversationId,
    int StepIndex,
    int TurnIndex,
    DateTimeOffset CreatedAt,
    string ModelKey,
    string ModelDisplayName,
    string StepType,
    string StepStatus,
    bool IsCompactionStep,
    bool IsComplete,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    long EstimatedContextTokens,
    long MaxContextTokens,
    double? TotalDurationSec,
    double? TtftSec,
    double? StreamDurationSec,
    double? TokPerSec,
    double? StreamTokPerSec,
    bool SpeedSampleEligible)
{
    public long TotalPromptTokens => InputTokens + CacheReadTokens;
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}
