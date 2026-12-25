using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using UsageLens.Core.Models;
using UsageLens.Core.Protobuf;

namespace UsageLens.Core.Storage;

internal static partial class AntigravityProtoDecoder
{
    private static readonly FrozenDictionary<int, string> StaticModels = new Dictionary<int, string>
    {
        [235] = "MODEL_CHAT_20706",
        [246] = "MODEL_GOOGLE_GEMINI_2_5_PRO",
        [269] = "MODEL_CHAT_23310",
        [281] = "MODEL_CLAUDE_4_SONNET",
        [282] = "MODEL_CLAUDE_4_SONNET_THINKING",
        [290] = "MODEL_CLAUDE_4_OPUS",
        [291] = "MODEL_CLAUDE_4_OPUS_THINKING",
        [312] = "MODEL_GOOGLE_GEMINI_2_5_FLASH",
        [313] = "MODEL_GOOGLE_GEMINI_2_5_FLASH_THINKING",
        [327] = "MODEL_GOOGLE_GEMINI_FOR_GOOGLE_2_5_PRO",
        [329] = "MODEL_GOOGLE_GEMINI_2_5_FLASH_THINKING_TOOLS",
        [330] = "MODEL_GOOGLE_GEMINI_2_5_FLASH_LITE",
        [332] = "MODEL_GOOGLE_GEMINI_2_5_FLASH_IMAGE_PREVIEW",
        [333] = "MODEL_CLAUDE_4_5_SONNET",
        [334] = "MODEL_CLAUDE_4_5_SONNET_THINKING",
        [340] = "MODEL_CLAUDE_4_5_HAIKU",
        [341] = "MODEL_CLAUDE_4_5_HAIKU_THINKING",
        [342] = "MODEL_OPENAI_GPT_OSS_120B_MEDIUM",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> TokenTypes = new Dictionary<int, string>
    {
        [1] = "TOKEN_TYPE_SYSTEM_PROMPT",
        [2] = "TOKEN_TYPE_TOOLS",
        [3] = "TOKEN_TYPE_RULES",
        [4] = "TOKEN_TYPE_MCP_TOOLS",
        [5] = "TOKEN_TYPE_SKILLS",
        [6] = "TOKEN_TYPE_SUBAGENTS",
        [7] = "TOKEN_TYPE_CHAT_MESSAGES",
        [8] = "TOKEN_TYPE_WORKFLOWS",
        [9] = "TOKEN_TYPE_PLUGINS",
        [10] = "TOKEN_TYPE_FLOWS",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> StepTypes = new Dictionary<int, string>
    {
        [5] = "代码编辑",
        [7] = "代码检索",
        [8] = "读取文件",
        [9] = "列出目录",
        [14] = "用户输入",
        [15] = "模型回复",
        [17] = "错误消息",
        [21] = "执行命令",
        [23] = "上下文压缩",
        [25] = "文件查找",
        [28] = "命令状态",
        [31] = "读取网页",
        [33] = "网页搜索",
        [38] = "MCP 工具",
        [51] = "资源列表",
        [52] = "读取资源",
        [81] = "任务边界",
        [82] = "通知用户",
        [85] = "浏览器子代理",
        [90] = "临时消息",
        [91] = "图片生成",
        [100] = "终端输入",
        [101] = "系统消息",
        [127] = "调用子代理",
        [132] = "工具调用",
        [138] = "向用户提问",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, string> StepStatuses = new Dictionary<int, string>
    {
        [1] = "PENDING",
        [2] = "RUNNING",
        [3] = "DONE",
        [4] = "INVALID",
        [5] = "CLEARED",
        [6] = "CANCELED",
        [7] = "ERROR",
        [8] = "GENERATING",
        [9] = "WAITING",
        [11] = "QUEUED",
        [12] = "INTERRUPTED",
    }.ToFrozenDictionary();

    public static string DecodeModelEnum(ulong value)
    {
        if (value == 0 || value > int.MaxValue)
        {
            return string.Empty;
        }

        var n = (int)value;
        if (n is >= 1000 and < 100_000)
        {
            return $"MODEL_PLACEHOLDER_M{n - 1000}";
        }

        return StaticModels.GetValueOrDefault(n, string.Empty);
    }

    public static string DecodeStepTypeLabel(int stepTypeNum) =>
        StepTypes.GetValueOrDefault(stepTypeNum, "模型调用");

    public static string DecodeStepStatus(int statusNum) =>
        StepStatuses.GetValueOrDefault(statusNum, "DONE");

    public static DecodedSummaryBlob DecodeSummaryBlob(ReadOnlySpan<byte> blob)
    {
        var summary = string.Empty;
        var title = string.Empty;
        DateTimeOffset lastModifiedAt = default;

        var reader = new ProtoWireReader(blob);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                summary = reader.ReadString();
            }
            else if (field == 3 && wire == 2)
            {
                if (ProtoWireReader.TryDecodeTimestampNanos(reader.ReadLengthDelimitedSpan(), out _, out var ts))
                {
                    lastModifiedAt = ts;
                }
            }
            else if (field == 15 && wire == 2)
            {
                var ann = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (ann.TryReadTag(out var af, out var aw))
                {
                    if (af == 1 && aw == 2)
                    {
                        title = ann.ReadString();
                    }
                    else
                    {
                        ann.SkipField(aw);
                    }
                }
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return new DecodedSummaryBlob(title.Trim(), summary.Trim(), lastModifiedAt);
    }

    public static DecodedModelUsage DecodeModelUsage(ReadOnlySpan<byte> slice)
    {
        var model = string.Empty;
        long inputTokens = 0;
        long outputTokens = 0;
        long cacheReadTokens = 0;
        long? thinkingTokens = null;
        long? responseTokens = null;

        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 0)
            {
                var m = DecodeModelEnum(reader.ReadVarint());
                if (!string.IsNullOrEmpty(m))
                {
                    model = m;
                }
            }
            else if (field == 1 && wire == 2)
            {
                var m = reader.ReadString().Trim();
                if (!string.IsNullOrEmpty(m))
                {
                    model = m;
                }
            }
            else if (field == 2 && wire == 0)
            {
                inputTokens = ToNonNegativeTokenCount(reader.ReadVarint());
            }
            else if (field == 3 && wire == 0)
            {
                outputTokens = ToNonNegativeTokenCount(reader.ReadVarint());
            }
            else if (field == 5 && wire == 0)
            {
                cacheReadTokens = ToNonNegativeTokenCount(reader.ReadVarint());
            }
            else if (field == 9 && wire == 0)
            {
                thinkingTokens = ToNonNegativeTokenCount(reader.ReadVarint());
            }
            else if (field == 10 && wire == 0)
            {
                responseTokens = ToNonNegativeTokenCount(reader.ReadVarint());
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return new DecodedModelUsage(
            model,
            inputTokens,
            outputTokens,
            cacheReadTokens,
            thinkingTokens,
            responseTokens);
    }

    public static DecodedGeneratorMeta? DecodeGeneratorMeta(ReadOnlySpan<byte> blob, bool includeBreakdown = false)
    {
        if (blob.IsEmpty)
        {
            return null;
        }

        var stepIndices = new List<int>(4);
        var hasChat = false;
        var cascadeId = string.Empty;
        var model = string.Empty;
        var responseModel = string.Empty;
        var modelDisplayName = string.Empty;
        DecodedModelUsage? usage = null;
        double? ttftSec = null;
        double? streamSec = null;
        long estimatedContext = 0;
        long maxContext = 0;
        var hasBreakdownPayload = false;
        ContextWindowBreakdown? breakdown = null;

        var reader = new ProtoWireReader(blob);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 2 && wire == 0)
            {
                stepIndices.Add((int)reader.ReadUInt32());
            }
            else if (field == 2 && wire == 2)
            {
                var packed = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (!packed.IsAtEnd)
                {
                    stepIndices.Add((int)packed.ReadUInt32());
                }
            }
            else if (field == 1 && wire == 2)
            {
                hasChat = true;
                DecodeChatModelMeta(
                    reader.ReadLengthDelimitedSpan(),
                    includeBreakdown,
                    ref cascadeId,
                    ref model,
                    ref responseModel,
                    ref modelDisplayName,
                    ref usage,
                    ref ttftSec,
                    ref streamSec,
                    ref estimatedContext,
                    ref maxContext,
                    ref hasBreakdownPayload,
                    ref breakdown);
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (!hasChat)
        {
            return null;
        }

        return new DecodedGeneratorMeta(
            stepIndices,
            cascadeId,
            model,
            responseModel,
            modelDisplayName,
            usage,
            ttftSec,
            streamSec,
            estimatedContext,
            maxContext,
            hasBreakdownPayload,
            breakdown);
    }

    public static DecodedStepMeta DecodeStepMeta(ReadOnlySpan<byte> blob, int fallbackStepIndex, bool includeToolArgs = false)
    {
        var stepIndex = fallbackStepIndex;
        var sawStepIndex = false;
        var originCascadeId = string.Empty;
        long createdAtNanos = 0;
        DateTimeOffset createdAtUtc = default;
        long finishedGeneratingAtNanos = 0;
        long completedAtNanos = 0;
        long startedAtNanos = 0;
        var generatorModel = string.Empty;
        var toolCallName = string.Empty;
        var toolCallArgsJson = string.Empty;
        var toolSummary = string.Empty;
        DecodedModelUsage? modelUsage = null;
        DecodedModelUsage? firstRetryUsage = null;

        var reader = new ProtoWireReader(blob);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                if (ProtoWireReader.TryDecodeTimestampNanos(reader.ReadLengthDelimitedSpan(), out var ns, out var utc))
                {
                    createdAtNanos = ns;
                    createdAtUtc = utc;
                }
            }
            else if (field == 4 && wire == 2)
            {
                if (!includeToolArgs)
                {
                    reader.SkipField(wire);
                    continue;
                }

                var tc = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (tc.TryReadTag(out var tcf, out var tcw))
                {
                    if (tcf == 2 && tcw == 2)
                    {
                        toolCallName = tc.ReadString().Trim();
                    }
                    else if (tcf == 3 && tcw == 2)
                    {
                        toolCallArgsJson = tc.ReadString();
                    }
                    else
                    {
                        tc.SkipField(tcw);
                    }
                }
            }
            else if (field == 7 && wire == 2)
            {
                if (ProtoWireReader.TryDecodeTimestampNanos(reader.ReadLengthDelimitedSpan(), out var ns, out _))
                {
                    finishedGeneratingAtNanos = ns;
                }
            }
            else if (field == 8 && wire == 2)
            {
                if (ProtoWireReader.TryDecodeTimestampNanos(reader.ReadLengthDelimitedSpan(), out var ns, out _))
                {
                    completedAtNanos = ns;
                }
            }
            else if (field == 9 && wire == 2)
            {
                modelUsage = DecodeModelUsage(reader.ReadLengthDelimitedSpan());
            }
            else if (field == 11 && wire == 0)
            {
                generatorModel = DecodeModelEnum(reader.ReadVarint());
            }
            else if (field == 20 && wire == 2)
            {
                var si = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (si.TryReadTag(out var sf, out var sw))
                {
                    if (sf == 2 && sw == 0)
                    {
                        stepIndex = (int)si.ReadUInt32();
                        sawStepIndex = true;
                    }
                    else if (sf == 4 && sw == 2)
                    {
                        originCascadeId = si.ReadString().Trim().ToLowerInvariant();
                    }
                    else
                    {
                        si.SkipField(sw);
                    }
                }
            }
            else if (field == 28 && wire == 2)
            {
                if (firstRetryUsage is not null)
                {
                    reader.SkipField(wire);
                    continue;
                }

                var ri = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (ri.TryReadTag(out var rf, out var rw))
                {
                    if (rf == 2 && rw == 2)
                    {
                        firstRetryUsage = DecodeModelUsage(ri.ReadLengthDelimitedSpan());
                    }
                    else
                    {
                        ri.SkipField(rw);
                    }
                }
            }
            else if (field == 30 && wire == 2)
            {
                if (includeToolArgs)
                {
                    toolSummary = reader.ReadString().Trim();
                }
                else
                {
                    reader.SkipField(wire);
                }
            }
            else if (field == 32 && wire == 2)
            {
                if (ProtoWireReader.TryDecodeTimestampNanos(reader.ReadLengthDelimitedSpan(), out var ns, out _))
                {
                    startedAtNanos = ns;
                }
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (completedAtNanos == 0 && finishedGeneratingAtNanos == 0 && startedAtNanos > 0)
        {
            completedAtNanos = startedAtNanos;
        }

        return new DecodedStepMeta(
            sawStepIndex ? stepIndex : fallbackStepIndex,
            originCascadeId,
            createdAtNanos,
            createdAtUtc,
            startedAtNanos,
            finishedGeneratingAtNanos,
            completedAtNanos,
            generatorModel,
            toolCallName,
            toolCallArgsJson,
            toolSummary,
            modelUsage,
            firstRetryUsage);
    }

    public static string ParseAnnotationTitle(string pbtxtContent)
    {
        var match = TitleLineRegex().Match(pbtxtContent);
        return match.Success ? UnescapePbtxtString(match.Groups[1].Value).Trim() : string.Empty;
    }

    public static string ExtractPrimaryWorkspacePath(string rawWorkspaceUris)
    {
        if (string.IsNullOrWhiteSpace(rawWorkspaceUris))
        {
            return string.Empty;
        }

        foreach (var token in rawWorkspaceUris.Split(['\n', '\r', ',', ';', '[', ']', '"'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(token, UriKind.Absolute, out var uri))
                {
                    return Uri.UnescapeDataString(uri.LocalPath);
                }
            }
            else if (token.StartsWith('/'))
            {
                return token;
            }
        }

        return string.Empty;
    }

    private static void DecodeChatModelMeta(
        ReadOnlySpan<byte> slice,
        bool includeBreakdown,
        ref string cascadeId,
        ref string model,
        ref string responseModel,
        ref string modelDisplayName,
        ref DecodedModelUsage? usage,
        ref double? ttftSec,
        ref double? streamSec,
        ref long estimatedContext,
        ref long maxContext,
        ref bool hasBreakdownPayload,
        ref ContextWindowBreakdown? breakdown)
    {
        var extraModelEnum = string.Empty;
        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 3 && wire == 0)
            {
                var m = DecodeModelEnum(reader.ReadVarint());
                if (!string.IsNullOrEmpty(m) && string.IsNullOrEmpty(model))
                {
                    model = m;
                }
            }
            else if (field == 4 && wire == 2)
            {
                usage = DecodeModelUsage(reader.ReadLengthDelimitedSpan());
            }
            else if (field == 9 && wire == 2)
            {
                var cs = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                while (cs.TryReadTag(out var csf, out var csw))
                {
                    if (csf == 10 && csw == 2)
                    {
                        DecodeContextWindowMeta(
                            cs.ReadLengthDelimitedSpan(),
                            includeBreakdown,
                            ref estimatedContext,
                            ref maxContext,
                            ref hasBreakdownPayload,
                            ref breakdown);
                    }
                    else
                    {
                        cs.SkipField(csw);
                    }
                }
            }
            else if (field == 11 && wire == 2)
            {
                ttftSec = ProtoWireReader.DecodeDurationSeconds(reader.ReadLengthDelimitedSpan());
            }
            else if (field == 12 && wire == 2)
            {
                streamSec = ProtoWireReader.DecodeDurationSeconds(reader.ReadLengthDelimitedSpan());
            }
            else if (field == 19 && wire == 2)
            {
                responseModel = reader.ReadString().Trim();
            }
            else if (field == 20 && wire == 2)
            {
                var (k, v) = ProtoWireReader.DecodeMapStringEntry(reader.ReadLengthDelimitedSpan());
                if (k == "cascade_id" && !string.IsNullOrWhiteSpace(v))
                {
                    cascadeId = v.Trim().ToLowerInvariant();
                }
                else if (k == "model_enum" && !string.IsNullOrWhiteSpace(v))
                {
                    extraModelEnum = v.Trim();
                }
            }
            else if (field == 21 && wire == 2)
            {
                modelDisplayName = reader.ReadString().Trim();
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (!string.IsNullOrEmpty(extraModelEnum)
            && !extraModelEnum.Equals("MODEL_UNSPECIFIED", StringComparison.OrdinalIgnoreCase)
            && !extraModelEnum.Equals("MODEL_UNKNOWN", StringComparison.OrdinalIgnoreCase)
            && extraModelEnum != "0")
        {
            model = extraModelEnum;
        }
    }

    private static void DecodeContextWindowMeta(
        ReadOnlySpan<byte> slice,
        bool includeBreakdown,
        ref long estimatedContext,
        ref long maxContext,
        ref bool hasBreakdownPayload,
        ref ContextWindowBreakdown? breakdown)
    {
        var groups = includeBreakdown ? new List<TokenGroupNode>() : null;
        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 0)
            {
                estimatedContext = Math.Max(0, reader.ReadInt32());
            }
            else if (field == 4 && wire == 0)
            {
                maxContext = Math.Max(0, reader.ReadInt32());
            }
            else if (field == 3 && wire == 2)
            {
                hasBreakdownPayload = true;
                if (includeBreakdown && groups is not null)
                {
                    var tb = new ProtoWireReader(reader.ReadLengthDelimitedSpan());
                    while (tb.TryReadTag(out var tbf, out var tbw))
                    {
                        if (tbf == 1 && tbw == 2)
                        {
                            groups.Add(DecodeTopTokenGroup(tb.ReadLengthDelimitedSpan()));
                        }
                        else
                        {
                            tb.SkipField(tbw);
                        }
                    }
                }
                else
                {
                    reader.SkipField(wire);
                }
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (includeBreakdown && groups is { Count: > 0 })
        {
            breakdown = ClassifyTokenGroups(groups, estimatedContext, maxContext);
        }
    }

    private static TokenGroupNode DecodeTopTokenGroup(ReadOnlySpan<byte> slice)
    {
        var name = string.Empty;
        var type = string.Empty;
        long tokens = 0;
        var children = new List<TokenGroupNode>();

        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                name = reader.ReadString();
            }
            else if (field == 2 && wire == 0)
            {
                type = TokenTypes.GetValueOrDefault((int)reader.ReadUInt32(), string.Empty);
            }
            else if (field == 4 && wire == 0)
            {
                tokens = Math.Max(0, reader.ReadInt32());
            }
            else if (field == 5 && wire == 2)
            {
                children.Add(DecodeChildTokenGroup(reader.ReadLengthDelimitedSpan(), 0));
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return new TokenGroupNode(name, type, tokens, children);
    }

    private static TokenGroupNode DecodeChildTokenGroup(ReadOnlySpan<byte> slice, int depth)
    {
        var name = string.Empty;
        var type = string.Empty;
        long tokens = 0;
        var children = new List<TokenGroupNode>();

        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                name = reader.ReadString();
            }
            else if (field == 2 && wire == 2 && depth < 2)
            {
                children.Add(DecodeChildTokenGroup(reader.ReadLengthDelimitedSpan(), depth + 1));
            }
            else if (field == 2 && wire == 0)
            {
                type = TokenTypes.GetValueOrDefault((int)reader.ReadUInt32(), string.Empty);
            }
            else if ((field == 3 || field == 4) && wire == 0)
            {
                tokens = Math.Max(0, reader.ReadInt32());
            }
            else if (field == 5 && wire == 2 && depth < 2)
            {
                children.Add(DecodeChildTokenGroup(reader.ReadLengthDelimitedSpan(), depth + 1));
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return new TokenGroupNode(name, type, tokens, children);
    }

    private static ContextWindowBreakdown ClassifyTokenGroups(
        List<TokenGroupNode> groups,
        long estimatedContext,
        long maxContext)
    {
        long assistant = 0, toolResults = 0, userInput = 0, subagent = 0, checkpoint = 0;
        long systemPrompt = 0, systemTools = 0, mcpTools = 0, skills = 0, userRules = 0;

        foreach (var g in groups)
        {
            var gType = g.Type;
            var gName = g.Name.Trim();
            var gTokens = g.Tokens;

            if (gType.Equals("TOKEN_TYPE_SYSTEM_PROMPT", StringComparison.OrdinalIgnoreCase)
                || gName.Equals("system prompt", StringComparison.OrdinalIgnoreCase)
                || gName.Equals("system_prompt", StringComparison.OrdinalIgnoreCase))
            {
                if (g.Children.Count > 0)
                {
                    long childSum = 0;
                    foreach (var c in g.Children)
                    {
                        childSum += c.Tokens;
                        ClassifyPromptBucket(c.Name, c.Type, c.Tokens, ref systemPrompt, ref skills, ref userRules, ref mcpTools);
                    }
                    if (gTokens > childSum)
                    {
                        systemPrompt += gTokens - childSum;
                    }
                }
                else
                {
                    systemPrompt += gTokens;
                }
            }
            else if (gType.Equals("TOKEN_TYPE_SKILLS", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("skills", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("skill", StringComparison.OrdinalIgnoreCase))
            {
                skills += gTokens;
            }
            else if (gType.Equals("TOKEN_TYPE_RULES", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("rules", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("user rules", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("user_rules", StringComparison.OrdinalIgnoreCase))
            {
                userRules += gTokens;
            }
            else if (gType.Equals("TOKEN_TYPE_SUBAGENTS", StringComparison.OrdinalIgnoreCase)
                     || gType.Equals("TOKEN_TYPE_PLUGINS", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("subagents", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("plugins", StringComparison.OrdinalIgnoreCase))
            {
                systemPrompt += gTokens;
            }
            else if (gType.Equals("TOKEN_TYPE_TOOLS", StringComparison.OrdinalIgnoreCase)
                     || gType.Contains("MCP", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("tools", StringComparison.OrdinalIgnoreCase))
            {
                if (g.Children.Count > 0)
                {
                    long childSum = 0;
                    foreach (var c in g.Children)
                    {
                        childSum += c.Tokens;
                        if (IsMcpTool(c.Name, c.Type)) mcpTools += c.Tokens;
                        else systemTools += c.Tokens;
                    }
                    if (gTokens > childSum)
                    {
                        if (IsMcpTool(g.Name, g.Type)) mcpTools += gTokens - childSum;
                        else systemTools += gTokens - childSum;
                    }
                }
                else if (IsMcpTool(g.Name, g.Type))
                {
                    mcpTools += gTokens;
                }
                else
                {
                    systemTools += gTokens;
                }
            }
            else if (gType.Equals("TOKEN_TYPE_CHAT_MESSAGES", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("chat messages", StringComparison.OrdinalIgnoreCase)
                     || gName.Equals("messages", StringComparison.OrdinalIgnoreCase))
            {
                if (g.Children.Count > 0)
                {
                    long childSum = 0;
                    foreach (var c in g.Children)
                    {
                        childSum += c.Tokens;
                        if (c.Name.Contains("CHECKPOINT", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("SUMMARY", StringComparison.OrdinalIgnoreCase))
                        {
                            checkpoint += c.Tokens;
                        }
                        else if (c.Name.Contains("PLANNER_RESPONSE", StringComparison.OrdinalIgnoreCase)
                                 || c.Name.Contains("ASSISTANT", StringComparison.OrdinalIgnoreCase)
                                 || c.Name.Contains("MODEL", StringComparison.OrdinalIgnoreCase))
                        {
                            assistant += c.Tokens;
                        }
                        else if (c.Name.Contains("SYSTEM_MESSAGE", StringComparison.OrdinalIgnoreCase)
                                 || c.Name.Contains("SUBAGENT", StringComparison.OrdinalIgnoreCase))
                        {
                            subagent += c.Tokens;
                        }
                        else if (c.Name.Contains("USER_INPUT", StringComparison.OrdinalIgnoreCase)
                                 || c.Name.Equals("USER", StringComparison.OrdinalIgnoreCase))
                        {
                            userInput += c.Tokens;
                        }
                        else
                        {
                            toolResults += c.Tokens;
                        }
                    }
                    if (gTokens > childSum)
                    {
                        userInput += gTokens - childSum;
                    }
                }
                else
                {
                    userInput += gTokens;
                }
            }
            else if (gTokens > 0)
            {
                ClassifyPromptBucket(g.Name, g.Type, gTokens, ref systemPrompt, ref skills, ref userRules, ref mcpTools);
            }
        }

        return new ContextWindowBreakdown(
            estimatedContext,
            maxContext > 0 ? maxContext : 256_000,
            assistant,
            toolResults,
            userInput,
            subagent,
            checkpoint,
            systemPrompt,
            systemTools,
            mcpTools,
            skills,
            userRules);
    }

    private static void ClassifyPromptBucket(
        string name,
        string type,
        long tokens,
        ref long systemPrompt,
        ref long skills,
        ref long userRules,
        ref long mcpTools)
    {
        var key = (string.IsNullOrWhiteSpace(name) ? type : name)
            .Trim()
            .ToLowerInvariant()
            .Replace("token_type_", string.Empty, StringComparison.Ordinal)
            .Replace(' ', '_')
            .Replace('-', '_');

        if (key is "skills" or "skill")
        {
            skills += tokens;
        }
        else if (key is "user_rules" or "user_rule" or "rules" or "rule")
        {
            userRules += tokens;
        }
        else if (key is "mcp_servers" or "mcp_tools" or "mcp" || key.StartsWith("mcp_", StringComparison.Ordinal))
        {
            mcpTools += tokens;
        }
        else
        {
            systemPrompt += tokens;
        }
    }

    private static bool IsMcpTool(string name, string type)
    {
        var n = name.AsSpan().Trim();
        return type.Contains("MCP", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("mcp-", StringComparison.OrdinalIgnoreCase)
            || n.Equals("call_mcp_tool", StringComparison.OrdinalIgnoreCase)
            || n.Equals("list_mcp_resources", StringComparison.OrdinalIgnoreCase)
            || n.Equals("read_mcp_resource", StringComparison.OrdinalIgnoreCase);
    }

    private static long ToNonNegativeTokenCount(ulong raw) =>
        raw <= long.MaxValue ? (long)raw : 0L;

    private static string UnescapePbtxtString(string raw)
    {
        if (!raw.Contains('\\'))
        {
            return raw;
        }

        var buffer = new byte[Encoding.UTF8.GetMaxByteCount(raw.Length)];
        var written = 0;
        Span<byte> utf8Char = stackalloc byte[4];

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch != '\\' || i + 1 >= raw.Length)
            {
                written += EncodeChar(ch, buffer.AsSpan(written), utf8Char);
                continue;
            }

            var next = raw[++i];
            if (next is >= '0' and <= '7')
            {
                var val = next - '0';
                if (i + 1 < raw.Length && raw[i + 1] is >= '0' and <= '7')
                {
                    val = (val << 3) | (raw[++i] - '0');
                }
                if (i + 1 < raw.Length && raw[i + 1] is >= '0' and <= '7')
                {
                    val = (val << 3) | (raw[++i] - '0');
                }
                buffer[written++] = (byte)val;
            }
            else if (next is 'x' or 'X' && i + 2 < raw.Length
                     && TryParseHexByte(raw[i + 1], raw[i + 2], out var hexByte))
            {
                buffer[written++] = hexByte;
                i += 2;
            }
            else if (next == 'n')
            {
                buffer[written++] = 0x0A;
            }
            else if (next == 'r')
            {
                buffer[written++] = 0x0D;
            }
            else if (next == 't')
            {
                buffer[written++] = 0x09;
            }
            else
            {
                written += EncodeChar(next, buffer.AsSpan(written), utf8Char);
            }
        }

        return Encoding.UTF8.GetString(buffer, 0, written);
    }

    private static int EncodeChar(char ch, Span<byte> dest, Span<byte> scratch)
    {
        if (ch < 0x80)
        {
            dest[0] = (byte)ch;
            return 1;
        }

        var len = Encoding.UTF8.GetBytes([ch], scratch);
        scratch[..len].CopyTo(dest);
        return len;
    }

    private static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        var h = HexVal(hi);
        var l = HexVal(lo);
        if (h < 0 || l < 0)
        {
            value = 0;
            return false;
        }

        value = (byte)((h << 4) | l);
        return true;
    }

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    [GeneratedRegex(@"(?:^|\r?\n)\s*title\s*:\s*""((?:\\.|[^""\\])*)""", RegexOptions.CultureInvariant)]
    private static partial Regex TitleLineRegex();

    private sealed record TokenGroupNode(string Name, string Type, long Tokens, List<TokenGroupNode> Children);
}
