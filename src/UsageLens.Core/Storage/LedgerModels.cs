using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

public readonly record struct SourceFileSignature(long MainLength, long MainTicks, long WalLength, long WalTicks);

public sealed record ConversationLedgerHeader(
    string ConversationId,
    string Title,
    string WorkspacePath,
    string WorkspaceName,
    DateTimeOffset LastModifiedAt,
    int CallCount,
    long InputTokens,
    long CacheReadTokens,
    long OutputTokens,
    long ThinkingTokens,
    long ResponseTokens,
    long PeakContextTokens,
    double? AvgTokPerSec,
    double? AvgTtftSec)
{
    public long TotalTokens => InputTokens + CacheReadTokens + OutputTokens;
    public long TotalPromptTokens => InputTokens + CacheReadTokens;
    public double? CacheHitPercent => TotalPromptTokens > 0
        ? (double)CacheReadTokens / TotalPromptTokens * 100.0
        : null;
}

internal sealed record LedgerSyncCursor(
    SourceFileSignature Signature,
    string Title,
    bool HasBreakdown,
    int SyncedStepCount,
    long SyncedTotalTokens,
    int SafeCompletedStepIndex);

internal sealed record LedgerConversationEntry(
    SourceFileSignature Signature,
    ConversationUsageRecord Record,
    int SkipStepsUpToIndex);
