namespace UsageLens.Core.Models;

public sealed record UsageMetricsSummary(
    int ConversationCount,
    int CallCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double? AvgTokPerSec,
    int SpeedSampleCount,
    double? AvgTtftSec,
    int TtftSampleCount,
    double TotalDurationSec)
{
    public long TotalPromptTokens => InputTokens + CacheReadTokens;
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record TrendBucket(
    DateTimeOffset BucketStart,
    string Label,
    int CallCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record ModelRankingRow(
    string ModelKey,
    string DisplayName,
    int CallCount,
    int ConversationCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record WorkspaceRankingRow(
    string WorkspacePath,
    string WorkspaceName,
    int ConversationCount,
    int CallCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record ConversationRankingRow(
    string ConversationId,
    string Title,
    string WorkspaceName,
    string PrimaryModel,
    DateTimeOffset LastActivityAt,
    int CallCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public enum CongestionTier
{
    Empty = 0,
    Smooth = 1,
    Slow = 2,
    Congested = 3
}

public sealed record HourlyCongestionCell(
    int Hour,
    int CallCount,
    double? AvgTtftSec,
    double? AvgTokPerSec,
    CongestionTier Tier);

public sealed record ModelCongestionRow(
    string ModelDisplayName,
    int CallCount,
    double? BaselineTtftSec,
    IReadOnlyList<HourlyCongestionCell> Hourly);

public sealed record MonthlyModelSlice(
    string DisplayName,
    string ColorHex,
    long TotalTokens,
    int CallCount);

public sealed record MonthlyUsageBucket(
    int Year,
    int Month,
    string Label,
    int CallCount,
    int ConversationCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec,
    IReadOnlyList<MonthlyModelSlice> TopModels)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;

    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

public sealed record ContextWindowStats(
    int SampleStepCount,
    long AvgContextTokens,
    long PeakContextTokens,
    long MaxContextCapacity,
    double AvgUsagePercent,
    double PeakUsagePercent,
    int LowBandCount,
    int MidBandCount,
    int WarmBandCount,
    int HighBandCount,
    int CompactionCount,
    int BreakdownConversationCount,
    ContextWindowBreakdown? AverageBreakdown);

public sealed record UsageStatisticsSnapshot(
    UsageTimeRange Range,
    DateTimeOffset GeneratedAt,
    UsageMetricsSummary Summary,
    ContextWindowStats ContextStats,
    IReadOnlyList<TrendBucket> Trend,
    IReadOnlyList<ModelRankingRow> ModelRankings,
    IReadOnlyList<WorkspaceRankingRow> WorkspaceRankings,
    IReadOnlyList<ConversationRankingRow> ConversationRankings,
    IReadOnlyList<ModelCongestionRow> ModelCongestion);
