using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

internal sealed record DecodedModelUsage(
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long? ThinkingOutputTokens,
    long? ResponseOutputTokens);

internal sealed record DecodedGeneratorMeta(
    IReadOnlyList<int> StepIndices,
    string CascadeId,
    string Model,
    string ResponseModel,
    string ModelDisplayName,
    DecodedModelUsage? Usage,
    double? TimeToFirstTokenSec,
    double? StreamingDurationSec,
    long EstimatedContextTokens,
    long MaxContextTokens,
    bool HasBreakdownPayload,
    ContextWindowBreakdown? ContextBreakdown);

internal sealed record DecodedStepMeta(
    int StepIndex,
    string OriginCascadeId,
    long CreatedAtNanos,
    DateTimeOffset CreatedAtUtc,
    long StartedAtNanos,
    long FinishedGeneratingAtNanos,
    long CompletedAtNanos,
    string GeneratorModel,
    string ToolCallName,
    string ToolCallArgsJson,
    string ToolSummary,
    DecodedModelUsage? ModelUsage,
    DecodedModelUsage? FirstRetryUsage);

internal sealed record DecodedTracePayload(
    string UserPrompt,
    string ResponseText,
    string ThinkingSummary,
    double? ThinkingDurationSec,
    IReadOnlyList<string> RequestedToolNames,
    string ToolSummary,
    string ToolTargetDetail);

internal sealed record DecodedSummaryBlob(
    string Title,
    string Summary,
    DateTimeOffset LastModifiedAt);
