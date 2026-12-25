namespace UsageLens.Core.Models;

public sealed record ContextChannelSlice(
    string Key,
    string Label,
    string ColorHex,
    long Tokens,
    double PercentOfContext);

public sealed record ContextWindowBreakdown(
    long EstimatedContextTokens,
    long MaxContextTokens,
    long AssistantTokens,
    long ToolResultsTokens,
    long UserInputTokens,
    long SubagentTokens,
    long CheckpointTokens,
    long SystemPromptTokens,
    long SystemToolsTokens,
    long McpToolsTokens,
    long SkillsTokens,
    long UserRulesTokens)
{
    public long TotalChannelTokens =>
        AssistantTokens + ToolResultsTokens + UserInputTokens + SubagentTokens + CheckpointTokens +
        SystemPromptTokens + SystemToolsTokens + McpToolsTokens + SkillsTokens + UserRulesTokens;

    public long EffectiveUsedTokens => EstimatedContextTokens > 0 ? EstimatedContextTokens : TotalChannelTokens;

    public double UsagePercent => MaxContextTokens > 0
        ? Math.Min(100.0, (double)EffectiveUsedTokens / MaxContextTokens * 100.0)
        : 0.0;

    public IReadOnlyList<ContextChannelSlice> BuildChannels()
    {
        var denom = Math.Max(1L, TotalChannelTokens > 0 ? TotalChannelTokens : EffectiveUsedTokens);
        return
        [
            new("assistant", "模型回复", "#3B7DD8", AssistantTokens, (double)AssistantTokens / denom * 100.0),
            new("toolResults", "工具结果", "#20AA98", ToolResultsTokens, (double)ToolResultsTokens / denom * 100.0),
            new("systemTools", "系统工具", "#EC701C", SystemToolsTokens, (double)SystemToolsTokens / denom * 100.0),
            new("subagent", "子代理通知", "#B24FD8", SubagentTokens, (double)SubagentTokens / denom * 100.0),
            new("systemPrompt", "系统提示词", "#6B84A6", SystemPromptTokens, (double)SystemPromptTokens / denom * 100.0),
            new("userInput", "用户消息", "#7C5CE6", UserInputTokens, (double)UserInputTokens / denom * 100.0),
            new("checkpoint", "压缩摘要", "#EDB00C", CheckpointTokens, (double)CheckpointTokens / denom * 100.0),
            new("skills", "Skill", "#2AA866", SkillsTokens, (double)SkillsTokens / denom * 100.0),
            new("userRules", "用户规则", "#E63950", UserRulesTokens, (double)UserRulesTokens / denom * 100.0),
            new("mcpTools", "MCP 工具", "#E64082", McpToolsTokens, (double)McpToolsTokens / denom * 100.0),
        ];
    }
}
