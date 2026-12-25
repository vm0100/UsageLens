using Microsoft.Data.Sqlite;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

/// <summary>
/// 按需纯只读解析单个会话的每轮对话 Agent 执行时间线（用户输入、LLM 思考/回复、命令调用、文件/MCP 工具等）。
/// </summary>
internal static class ConversationTraceReader
{
    public static ConversationTraceRecord? ReadTrace(
        string dbPath,
        ConversationLedgerHeader conversation,
        CancellationToken ct)
    {
        using var conn = AntigravitySyncJob.OpenReadOnly(dbPath);
        var blobBuffer = new byte[8192];
        var genByStep = new Dictionary<int, DecodedGeneratorMeta>();

        if (AntigravitySyncJob.TableExists(conn, "gen_metadata"))
        {
            using var genCmd = conn.CreateCommand();
            genCmd.CommandText = "SELECT data FROM gen_metadata ORDER BY idx ASC";
            using var genReader = genCmd.ExecuteReader();
            while (genReader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var span = AntigravitySyncJob.ReadBlobSpan(genReader, 0, ref blobBuffer);
                if (span.IsEmpty)
                {
                    continue;
                }

                var decoded = AntigravityProtoDecoder.DecodeGeneratorMeta(span, includeBreakdown: false);
                if (decoded is null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(decoded.CascadeId)
                    && !decoded.CascadeId.Equals(conversation.ConversationId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var idx in decoded.StepIndices)
                {
                    genByStep[idx] = decoded;
                }
            }
        }

        if (!AntigravitySyncJob.TableExists(conn, "steps"))
        {
            return null;
        }

        var hasPayloadCol = ColumnExists(conn, "steps", "step_payload");
        var payloadBuffer = new byte[8192];
        var turnBuilders = new List<TurnTraceBuilder>();
        TurnTraceBuilder? activeTurn = null;

        using var stepCmd = conn.CreateCommand();
        stepCmd.CommandText = hasPayloadCol
            ? "SELECT idx, step_type, status, metadata, CASE WHEN step_type IN (14, 15, 23, 132) THEN step_payload ELSE NULL END FROM steps ORDER BY idx ASC"
            : "SELECT idx, step_type, status, metadata, NULL FROM steps ORDER BY idx ASC";
        using var stepReader = stepCmd.ExecuteReader();
        while (stepReader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var rawIdx = stepReader.IsDBNull(0) ? 0 : stepReader.GetInt32(0);
            var stepTypeNum = stepReader.IsDBNull(1) ? 0 : stepReader.GetInt32(1);
            var statusNum = stepReader.IsDBNull(2) ? 3 : stepReader.GetInt32(2);
            var metaSpan = AntigravitySyncJob.ReadBlobSpan(stepReader, 3, ref blobBuffer);
            var payloadSpan = AntigravitySyncJob.ReadBlobSpan(stepReader, 4, ref payloadBuffer);

            var meta = !metaSpan.IsEmpty
                ? AntigravityProtoDecoder.DecodeStepMeta(metaSpan, rawIdx, includeToolArgs: true)
                : new DecodedStepMeta(rawIdx, string.Empty, 0, default, 0, 0, 0, string.Empty, string.Empty, string.Empty, string.Empty, null, null);

            if (!string.IsNullOrEmpty(meta.OriginCascadeId)
                && !meta.OriginCascadeId.Equals(conversation.ConversationId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var createdAt = meta.CreatedAtUtc != default ? meta.CreatedAtUtc : conversation.LastModifiedAt;

            if (stepTypeNum == 14)
            {
                var decodedUser = !payloadSpan.IsEmpty ? TracePayloadDecoder.Decode(14, payloadSpan) : null;
                var prompt = CleanSingleLine(decodedUser?.UserPrompt, 240);
                if (string.IsNullOrEmpty(prompt))
                {
                    prompt = $"第 {turnBuilders.Count + 1} 轮对话";
                }

                activeTurn = new TurnTraceBuilder(turnBuilders.Count + 1, createdAt, prompt);
                turnBuilders.Add(activeTurn);
                continue;
            }

            // 仅步骤自身携带 modelUsage 或 retryInfos[0].usage 才是真实模型调用，绝不把 gen_metadata 分摊到工具步
            genByStep.TryGetValue(meta.StepIndex, out var gm);
            var usage = meta.ModelUsage ?? meta.FirstRetryUsage;
            var hasUsage = usage is not null && (usage.InputTokens > 0 || usage.CacheReadTokens > 0 || usage.OutputTokens > 0);
            if (stepTypeNum is 101 or 90 && !hasUsage)
            {
                continue;
            }

            if (activeTurn is null)
            {
                activeTurn = new TurnTraceBuilder(1, createdAt, "初始对话");
                turnBuilders.Add(activeTurn);
            }

            var payload = !payloadSpan.IsEmpty ? TracePayloadDecoder.Decode(stepTypeNum, payloadSpan) : null;
            var status = AntigravityProtoDecoder.DecodeStepStatus(statusNum);
            var isCleared = status == "CLEARED";
            var isDone = status is "DONE" or "CLEARED";

            double? durationSec = null;
            if (hasUsage)
            {
                var endNanos = meta.FinishedGeneratingAtNanos > 0
                    ? meta.FinishedGeneratingAtNanos
                    : (isCleared ? 0L : meta.CompletedAtNanos);
                if (isDone && meta.CreatedAtNanos > 0 && endNanos >= meta.CreatedAtNanos)
                {
                    durationSec = (endNanos - meta.CreatedAtNanos) / 1_000_000_000.0;
                }
            }
            else
            {
                var startNanos = meta.StartedAtNanos > 0 ? meta.StartedAtNanos : meta.CreatedAtNanos;
                var endNanos = meta.CompletedAtNanos > 0 ? meta.CompletedAtNanos : meta.FinishedGeneratingAtNanos;
                if (startNanos > 0 && endNanos >= startNanos)
                {
                    durationSec = (endNanos - startNanos) / 1_000_000_000.0;
                }
            }

            var isCompaction = stepTypeNum == 23;
            var ttftSec = gm?.TimeToFirstTokenSec;
            var isComplete = isDone && durationSec is > 0;
            var validTiming = isComplete
                && durationSec!.Value >= AntigravitySyncJob.MinSpeedDurationSeconds
                && (!ttftSec.HasValue || ttftSec.Value <= durationSec.Value + 0.01);

            double? tokPerSec = hasUsage && validTiming ? usage!.OutputTokens / durationSec!.Value : null;
            long inputTok = 0, cacheTok = 0, outputTok = 0, thinkingTok = 0, responseTok = 0, estCtx = 0, maxCtx = 0;
            string? modelDisplay = null;

            if (hasUsage && usage is not null)
            {
                inputTok = usage.InputTokens;
                cacheTok = usage.CacheReadTokens;
                outputTok = usage.OutputTokens;
                var rawThinking = usage.ThinkingOutputTokens ?? gm?.Usage?.ThinkingOutputTokens ?? 0L;
                var rawResponse = usage.ResponseOutputTokens ?? gm?.Usage?.ResponseOutputTokens;
                thinkingTok = rawResponse.HasValue ? rawThinking : Math.Min(outputTok, rawThinking);
                responseTok = rawResponse ?? Math.Max(0L, outputTok - thinkingTok);
                estCtx = gm?.EstimatedContextTokens is > 0 ? gm.EstimatedContextTokens : inputTok + cacheTok;
                maxCtx = gm?.MaxContextTokens is > 0 ? gm.MaxContextTokens : 256_000L;

                var modelKey = AntigravitySyncJob.ResolveModelKey(usage.Model, gm?.Usage?.Model, gm?.Model, meta.GeneratorModel, gm?.ResponseModel);
                modelDisplay = UsageFormatters.FormatModelDisplayName(modelKey, gm?.ModelDisplayName, gm?.ResponseModel);
            }

            var (kind, kindLabel, title, detail) = ClassifyTraceEvent(stepTypeNum, meta, payload, hasUsage, thinkingTok);

            var ev = new AgentExecutionEvent(
                meta.StepIndex,
                activeTurn.TurnIndex,
                createdAt,
                kind,
                kindLabel,
                title,
                detail,
                status,
                durationSec,
                hasUsage,
                modelDisplay,
                inputTok,
                cacheTok,
                outputTok,
                thinkingTok,
                responseTok,
                estCtx,
                maxCtx,
                tokPerSec,
                ttftSec,
                payload?.ThinkingDurationSec);

            activeTurn.AddEvent(ev, isCompaction, validTiming && !isCompaction && outputTok >= AntigravitySyncJob.MinMeanOutputTokens, isComplete);
        }

        var turns = new List<ConversationTurnTrace>(turnBuilders.Count);
        foreach (var builder in turnBuilders)
        {
            if (builder.Events.Count > 0)
            {
                turns.Add(builder.Build());
            }
        }

        return new ConversationTraceRecord(conversation.ConversationId, conversation.Title, conversation.WorkspaceName, turns);
    }

    private static (AgentEventKind Kind, string KindLabel, string Title, string Detail) ClassifyTraceEvent(
        int stepTypeNum,
        DecodedStepMeta meta,
        DecodedTracePayload? payload,
        bool hasUsage,
        long thinkingTokens)
    {
        if (stepTypeNum == 23)
        {
            return (
                AgentEventKind.Compaction,
                "上下文压缩",
                "生成会话压缩摘要",
                CleanSingleLine(payload?.ThinkingSummary, 160));
        }

        if (stepTypeNum == 15)
        {
            var hasResponse = !string.IsNullOrWhiteSpace(payload?.ResponseText);
            var tools = payload?.RequestedToolNames ?? [];
            var hasThinking = thinkingTokens > 0 || !string.IsNullOrWhiteSpace(payload?.ThinkingSummary);

            if (hasResponse && tools.Count == 0)
            {
                return (
                    AgentEventKind.LlmResponse,
                    "LLM 回复",
                    CleanSingleLine(payload!.ResponseText, 120),
                    hasThinking ? CleanSingleLine(payload.ThinkingSummary, 160) : string.Empty);
            }

            var toolDesc = tools.Count > 0
                ? $"规划调用：{string.Join("、", tools.Distinct().Take(4))}{(tools.Count > 4 ? $" 等 {tools.Count} 项" : string.Empty)}"
                : "深度思考与推理";
            var detail = !string.IsNullOrWhiteSpace(payload?.ThinkingSummary)
                ? CleanSingleLine(payload.ThinkingSummary, 160)
                : CleanSingleLine(payload?.ResponseText, 160);

            return (AgentEventKind.LlmThinking, "LLM 思考", toolDesc, detail);
        }

        if (stepTypeNum == 132)
        {
            var toolName = meta.ToolCallName;
            var summary = !string.IsNullOrWhiteSpace(payload?.ToolSummary) ? payload!.ToolSummary : meta.ToolSummary;
            var target = CleanSingleLine(payload?.ToolTargetDetail, 160);
            if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(meta.ToolCallArgsJson))
            {
                target = CleanSingleLine(meta.ToolCallArgsJson, 140);
            }

            return ClassifyToolName(toolName, summary, target);
        }

        var fallbackLabel = AntigravityProtoDecoder.DecodeStepTypeLabel(stepTypeNum);
        return stepTypeNum switch
        {
            21 or 28 or 100 => (AgentEventKind.Command, fallbackLabel, fallbackLabel, string.Empty),
            5 or 8 or 9 or 25 => (AgentEventKind.FileOp, fallbackLabel, fallbackLabel, string.Empty),
            7 or 31 or 33 => (AgentEventKind.SearchOrWeb, fallbackLabel, fallbackLabel, string.Empty),
            38 or 51 or 52 => (AgentEventKind.McpTool, fallbackLabel, fallbackLabel, string.Empty),
            85 or 127 => (AgentEventKind.Subagent, fallbackLabel, fallbackLabel, string.Empty),
            _ => (hasUsage ? AgentEventKind.LlmResponse : AgentEventKind.OtherTool, fallbackLabel, fallbackLabel, string.Empty)
        };
    }

    private static (AgentEventKind Kind, string KindLabel, string Title, string Detail) ClassifyToolName(
        string toolName,
        string summary,
        string target)
    {
        var lower = toolName.ToLowerInvariant();
        var displayTitle = !string.IsNullOrEmpty(summary)
            ? summary
            : (!string.IsNullOrEmpty(toolName) ? toolName : "工具调用");

        if (lower is "run_command" or "manage_task" || lower.Contains("run_checks", StringComparison.Ordinal))
        {
            return (AgentEventKind.Command, "命令调用", displayTitle, target);
        }

        if (lower is "read_file" or "view_file" or "edit_file" or "write_file" or "write_to_file" or "replace_file_content" or "multi_replace_file_content"
            || lower.Contains("apply_edits", StringComparison.Ordinal)
            || lower.Contains("read_slices", StringComparison.Ordinal)
            || lower.Contains("quick_outline", StringComparison.Ordinal))
        {
            var fileLabel = lower.Contains("read", StringComparison.Ordinal) || lower.Contains("view", StringComparison.Ordinal) || lower.Contains("outline", StringComparison.Ordinal)
                ? "读取文件"
                : (lower.Contains("write", StringComparison.Ordinal) ? "写入文件" : "编辑文件");
            var shortTarget = ShortenPath(target);
            return (AgentEventKind.FileOp, fileLabel, !string.IsNullOrEmpty(summary) ? summary : shortTarget, !string.IsNullOrEmpty(summary) ? shortTarget : string.Empty);
        }

        if (lower.StartsWith("mcp_", StringComparison.Ordinal) || lower is "call_mcp_tool" or "list_resources" or "read_resource")
        {
            return (AgentEventKind.McpTool, "MCP 工具", displayTitle, string.IsNullOrEmpty(target) ? toolName : target);
        }

        if (lower is "search_web" or "grep_search" or "find_by_name" or "list_dir" || lower.Contains("batch_search", StringComparison.Ordinal))
        {
            return (AgentEventKind.SearchOrWeb, "检索搜索", displayTitle, target);
        }

        if (lower is "invoke_subagent" or "send_message" or "manage_subagents" or "swarm")
        {
            return (AgentEventKind.Subagent, "子代理", displayTitle, target);
        }

        return (AgentEventKind.OtherTool, string.IsNullOrEmpty(toolName) ? "工具调用" : toolName, displayTitle, target);
    }

    private static string ShortenPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length <= 64)
        {
            return raw;
        }

        var parts = raw.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 ? $"…/{parts[^2]}/{parts[^1]}" : raw;
    }

    internal static string CleanSingleLine(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cap = Math.Min(raw.Length, maxLen + 1);
        Span<char> buf = cap <= 256 ? stackalloc char[cap] : new char[cap];
        var written = 0;
        var prevSpace = true;

        foreach (var ch in raw)
        {
            var isWs = ch is ' ' or '\r' or '\n' or '\t';
            if (isWs)
            {
                if (prevSpace)
                {
                    continue;
                }
                prevSpace = true;
                if (written < maxLen)
                {
                    buf[written++] = ' ';
                }
                else
                {
                    buf[maxLen - 1] = '…';
                    return new string(buf[..maxLen]);
                }
            }
            else
            {
                prevSpace = false;
                if (written < maxLen)
                {
                    buf[written++] = ch;
                }
                else
                {
                    buf[maxLen] = '…';
                    return new string(buf[..(maxLen + 1)]);
                }
            }
        }

        while (written > 0 && buf[written - 1] == ' ')
        {
            written--;
        }

        return written == 0 ? string.Empty : new string(buf[..written]);
    }

    private static bool ColumnExists(SqliteConnection conn, string tableName, string columnName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(1) && reader.GetString(1).Equals(columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class TurnTraceBuilder(int turnIndex, DateTimeOffset startedAt, string userPrompt)
    {
        private long _input, _cache, _output, _thinking, _response, _peakCtx, _maxCtx;
        private long _speedTokens;
        private double _speedSeconds;
        private double _ttftSum;
        private int _ttftCount;
        private double _totalDuration;
        private int _llmCount;
        private int _toolCount;

        public int TurnIndex { get; } = turnIndex;
        public List<AgentExecutionEvent> Events { get; } = [];

        public void AddEvent(AgentExecutionEvent ev, bool isCompaction, bool speedEligible, bool isComplete)
        {
            Events.Add(ev);
            if (ev.DurationSec.HasValue)
            {
                _totalDuration += ev.DurationSec.Value;
            }

            if (ev.HasModelUsage)
            {
                _llmCount++;
                _input += ev.InputTokens;
                _cache += ev.CacheReadTokens;
                _output += ev.OutputTokens;
                _thinking += ev.ThinkingTokens;
                _response += ev.ResponseTokens;
                if (ev.EstimatedContextTokens > _peakCtx) _peakCtx = ev.EstimatedContextTokens;
                if (ev.MaxContextTokens > _maxCtx) _maxCtx = ev.MaxContextTokens;

                if (speedEligible && ev.DurationSec is > 0)
                {
                    _speedTokens += ev.OutputTokens;
                    _speedSeconds += ev.DurationSec.Value;
                }

                if (!isCompaction && isComplete && ev.DurationSec.HasValue && ev.TtftSec is >= 0 && ev.TtftSec.Value <= ev.DurationSec.Value + 0.01)
                {
                    _ttftSum += ev.TtftSec.Value;
                    _ttftCount++;
                }
            }
            else
            {
                _toolCount++;
            }
        }

        public ConversationTurnTrace Build() => new(
            TurnIndex,
            startedAt,
            userPrompt,
            _llmCount,
            _toolCount,
            _input,
            _cache,
            _output,
            _thinking,
            _response,
            _peakCtx,
            _maxCtx,
            _speedSeconds > 0 ? _speedTokens / _speedSeconds : null,
            _ttftCount > 0 ? _ttftSum / _ttftCount : null,
            _totalDuration > 0 ? _totalDuration : null,
            Events);
    }
}
