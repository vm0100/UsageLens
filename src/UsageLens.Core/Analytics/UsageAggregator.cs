using System.Globalization;
using System.Runtime.InteropServices;
using UsageLens.Core.Models;

namespace UsageLens.Core.Analytics;

public static class UsageAggregator
{
    internal static readonly string[] ModelPalette =
    [
        "#1A73E8", // Google Blue
        "#34A853", // Google Green
        "#7B1FA2", // Purple
        "#F9AB00", // Amber
        "#00ACC1", // Cyan
        "#E37400", // Deep Orange
        "#D93025", // Red
        "#5F6368", // Slate
    ];

    public const double MinDecodeSeconds = 0.1;
    public const double MaxDecodeTokPerSec = 10_000.0;
    public const double HeldWindowSeconds = 1.0;
    public const double HeldShareRatio = 4.0;

    public static bool IsValidTtftSample(
        bool isCompactionStep,
        bool isComplete,
        double? totalDurationSec,
        double? ttftSec) =>
        !isCompactionStep
        && isComplete
        && totalDurationSec.HasValue
        && ttftSec is >= 0
        && ttftSec.Value <= totalDurationSec.Value + 0.01;

    public static bool IsValidTtftSample(ModelCallStep step) =>
        IsValidTtftSample(step.IsCompactionStep, step.IsComplete, step.TotalDurationSec, step.TtftSec);

    /// <summary>
    /// 扣掉首字等待（TTFT）后的单步纯解码输出速度（tok/s），过滤短窗憋包突发与异常高值。
    /// </summary>
    public static double? ComputeDecodeTokPerSec(
        bool isCompactionStep,
        bool isComplete,
        long outputTokens,
        double? totalDurationSec,
        double? ttftSec)
    {
        if (isCompactionStep || !isComplete || outputTokens <= 0
            || totalDurationSec is not > 0 || ttftSec is not > 0)
        {
            return null;
        }

        var decodeSec = totalDurationSec.Value - ttftSec.Value;
        if (decodeSec < MinDecodeSeconds)
        {
            return null;
        }

        if (decodeSec < HeldWindowSeconds && ttftSec.Value > HeldShareRatio * decodeSec)
        {
            return null;
        }

        var speed = outputTokens / decodeSec;
        return speed <= MaxDecodeTokPerSec ? speed : null;
    }

    public static double? ComputeDecodeTokPerSec(ModelCallStep step) =>
        ComputeDecodeTokPerSec(step.IsCompactionStep, step.IsComplete, step.OutputTokens, step.TotalDurationSec, step.TtftSec);

    public static double? ComputeMedian(List<double>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var mid = values.Count / 2;
        return (values.Count & 1) == 1
            ? values[mid]
            : (values[mid - 1] + values[mid]) * 0.5;
    }

    public static UsageStatisticsSnapshot BuildSnapshot(
        IReadOnlyList<ConversationUsageRecord> conversations,
        UsageTimeRange range,
        DateTimeOffset? nowOverride = null)
    {
        var now = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        var windowStart = ResolveWindowStart(range, now);
        var isHourly = range == UsageTimeRange.Today;
        var dayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);

        return BuildSnapshotCore(
            conversations,
            range,
            now,
            windowStart,
            windowEnd: null,
            isHourly,
            dayStart,
            defaultMaxHour: now.Hour);
    }

    public static UsageStatisticsSnapshot BuildSnapshotForDate(
        IReadOnlyList<ConversationUsageRecord> conversations,
        DateOnly date,
        DateTimeOffset? nowOverride = null)
    {
        var now = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        var dayStartLocal = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Local);
        var dayStart = new DateTimeOffset(dayStartLocal, TimeZoneInfo.Local.GetUtcOffset(dayStartLocal));
        var dayEnd = dayStart.AddDays(1);
        var isToday = DateOnly.FromDateTime(now.DateTime) == date;

        return BuildSnapshotCore(
            conversations,
            UsageTimeRange.Today,
            dayStart,
            windowStart: dayStart,
            windowEnd: dayEnd,
            isHourly: true,
            dayStart,
            defaultMaxHour: isToday ? now.Hour : 23);
    }

    public static UsageStatisticsSnapshot BuildSnapshotForDateRange(
        IReadOnlyList<ConversationUsageRecord> conversations,
        DateOnly startDate,
        DateOnly endDate,
        DateTimeOffset? nowOverride = null)
    {
        if (endDate < startDate)
        {
            (startDate, endDate) = (endDate, startDate);
        }

        if (startDate == endDate)
        {
            return BuildSnapshotForDate(conversations, startDate, nowOverride);
        }

        var startLocal = new DateTime(startDate.Year, startDate.Month, startDate.Day, 0, 0, 0, DateTimeKind.Local);
        var endNextLocal = new DateTime(endDate.Year, endDate.Month, endDate.Day, 0, 0, 0, DateTimeKind.Local).AddDays(1);
        var windowStart = new DateTimeOffset(startLocal, TimeZoneInfo.Local.GetUtcOffset(startLocal));
        var windowEnd = new DateTimeOffset(endNextLocal, TimeZoneInfo.Local.GetUtcOffset(endNextLocal));

        return BuildSnapshotCore(
            conversations,
            UsageTimeRange.All,
            windowEnd.AddSeconds(-1),
            windowStart,
            windowEnd,
            isHourly: false,
            hourlyDayStart: windowStart,
            defaultMaxHour: 23,
            customDailyStart: startDate,
            customDailyEnd: endDate);
    }

    public static UsageMetricsSummary Summarize(IEnumerable<ModelCallStep> steps, int? conversationCountOverride = null)
    {
        var convIds = conversationCountOverride.HasValue ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MetricsAccumulator acc = default;

        foreach (var step in steps)
        {
            convIds?.Add(step.ConversationId);
            acc.Add(step);
        }

        return acc.ToSummary(conversationCountOverride ?? convIds!.Count);
    }

    public static IReadOnlyList<int> GetAvailableYears(IReadOnlyList<ConversationUsageRecord> conversations)
    {
        var years = new HashSet<int> { DateTimeOffset.Now.Year };
        foreach (var conv in conversations)
        {
            foreach (var step in conv.Steps)
            {
                var y = step.CreatedAt.ToLocalTime().Year;
                if (y is >= 2020 and <= 2100)
                {
                    years.Add(y);
                }
            }
        }

        var list = new List<int>(years);
        list.Sort(static (a, b) => b.CompareTo(a));
        return list;
    }

    public static IReadOnlyList<MonthlyUsageBucket> BuildMonthlySeries(
        IReadOnlyList<ConversationUsageRecord> conversations,
        int year)
    {
        var monthAccs = new MetricsAccumulator[12];
        var monthConvCounts = new int[12];
        var monthModels = new Dictionary<string, (long Tokens, int Calls)>[12];
        var yearModelTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        for (var c = 0; c < conversations.Count; c++)
        {
            var conv = conversations[c];
            uint seenMonthMask = 0;

            for (var s = 0; s < conv.Steps.Count; s++)
            {
                var step = conv.Steps[s];
                var local = step.CreatedAt.ToLocalTime();
                if (local.Year != year)
                {
                    continue;
                }

                var mIdx = local.Month - 1;
                monthAccs[mIdx].Add(step);

                var bit = 1u << mIdx;
                if ((seenMonthMask & bit) == 0)
                {
                    seenMonthMask |= bit;
                    monthConvCounts[mIdx]++;
                }

                var mDict = monthModels[mIdx] ??= new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);
                ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(mDict, step.ModelDisplayName, out _);
                slot.Tokens += step.TotalTokens;
                slot.Calls++;

                ref var yTotal = ref CollectionsMarshal.GetValueRefOrAddDefault(yearModelTotals, step.ModelDisplayName, out _);
                yTotal += step.TotalTokens;
            }
        }

        // 按年度总消耗稳定分配模型颜色
        var orderedModels = new List<KeyValuePair<string, long>>(yearModelTotals);
        orderedModels.Sort(static (a, b) => b.Value.CompareTo(a.Value));
        var colorByModel = new Dictionary<string, string>(orderedModels.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < orderedModels.Count; i++)
        {
            colorByModel[orderedModels[i].Key] = ModelPalette[i % ModelPalette.Length];
        }

        var result = new List<MonthlyUsageBucket>(12);
        for (var m = 0; m < 12; m++)
        {
            ref var acc = ref monthAccs[m];
            var monthNumber = m + 1;
            if (acc.CallCount == 0)
            {
                result.Add(new MonthlyUsageBucket(year, monthNumber, $"{monthNumber}月", 0, 0, 0, 0, 0, null, null, []));
                continue;
            }

            var mDict = monthModels[m]!;
            var slices = new List<MonthlyModelSlice>(mDict.Count);
            foreach (var (name, (tokens, calls)) in mDict)
            {
                slices.Add(new MonthlyModelSlice(
                    name,
                    colorByModel.GetValueOrDefault(name, ModelPalette[0]),
                    tokens,
                    calls));
            }
            slices.Sort(static (a, b) => b.TotalTokens.CompareTo(a.TotalTokens));

            result.Add(new MonthlyUsageBucket(
                year,
                monthNumber,
                $"{monthNumber}月",
                acc.CallCount,
                monthConvCounts[m],
                acc.InputTokens,
                acc.CacheReadTokens,
                acc.OutputTokens,
                acc.AvgTokPerSec,
                acc.AvgTtftSec,
                slices));
        }

        return result;
    }

    private static UsageStatisticsSnapshot BuildSnapshotCore(
        IReadOnlyList<ConversationUsageRecord> conversations,
        UsageTimeRange range,
        DateTimeOffset generatedAt,
        DateTimeOffset? windowStart,
        DateTimeOffset? windowEnd,
        bool isHourly,
        DateTimeOffset hourlyDayStart,
        int defaultMaxHour,
        DateOnly? customDailyStart = null,
        DateOnly? customDailyEnd = null)
    {
        MetricsAccumulator totalAcc = default;
        var activeConvCount = 0;

        // 上下文统计累加器
        var ctxSampleCount = 0;
        long ctxSum = 0, peakCtx = 0, maxCapacity = 0;
        double pctSum = 0, peakPct = 0;
        var pctCount = 0;
        var lowBand = 0;
        var midBand = 0;
        var warmBand = 0;
        var highBand = 0;
        var compactions = 0;
        var bdCount = 0;
        long bdEst = 0, bdMax = 0, bdAssist = 0, bdTool = 0, bdUser = 0, bdSub = 0, bdCkpt = 0;
        long bdSysPrompt = 0, bdSysTools = 0, bdMcp = 0, bdSkills = 0, bdRules = 0;

        // 趋势桶累加器（按小时用定长 24 数组；按天用 DateOnly 字典）
        MetricsAccumulator[]? hourlyAccs = isHourly ? new MetricsAccumulator[24] : null;
        var maxObservedHour = 0;
        Dictionary<DateOnly, MetricsAccumulator>? dailyAccs = isHourly ? null : new Dictionary<DateOnly, MetricsAccumulator>(32);
        var minObservedDate = DateOnly.MaxValue;

        // 排行与拥堵累加器
        var modelGroups = new Dictionary<string, ModelAggregate>(StringComparer.OrdinalIgnoreCase);
        var workspaceGroups = new Dictionary<string, WorkspaceAggregate>(StringComparer.OrdinalIgnoreCase);
        var convRankings = new List<ConversationRankingRow>(Math.Min(conversations.Count, 64));

        // 单会话内复用字典，避免每会话重复分配
        var convModelTokens = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        for (var c = 0; c < conversations.Count; c++)
        {
            var conv = conversations[c];
            var steps = conv.Steps;
            if (steps.Count == 0)
            {
                continue;
            }

            MetricsAccumulator convAcc = default;
            convModelTokens.Clear();
            var convLastAt = DateTimeOffset.MinValue;
            var convHasAny = false;

            for (var s = 0; s < steps.Count; s++)
            {
                var step = steps[s];
                var localAt = step.CreatedAt.ToLocalTime();
                if (windowStart.HasValue && localAt < windowStart.Value)
                {
                    continue;
                }
                if (windowEnd.HasValue && localAt >= windowEnd.Value)
                {
                    continue;
                }

                convHasAny = true;
                totalAcc.Add(step);
                convAcc.Add(step);
                if (step.CreatedAt > convLastAt)
                {
                    convLastAt = step.CreatedAt;
                }

                // 上下文统计
                if (step.IsCompactionStep) compactions++;
                if (step.MaxContextTokens > maxCapacity) maxCapacity = step.MaxContextTokens;
                if (step.EstimatedContextTokens > 0)
                {
                    ctxSampleCount++;
                    ctxSum += step.EstimatedContextTokens;
                    if (step.EstimatedContextTokens > peakCtx) peakCtx = step.EstimatedContextTokens;

                    if (step.MaxContextTokens > 0)
                    {
                        var pct = Math.Min(100.0, (double)step.EstimatedContextTokens / step.MaxContextTokens * 100.0);
                        pctSum += pct;
                        pctCount++;
                        if (pct > peakPct) peakPct = pct;
                        if (pct < 25.0) lowBand++;
                        else if (pct < 50.0) midBand++;
                        else if (pct < 75.0) warmBand++;
                        else highBand++;
                    }
                }

                // 趋势桶
                var hour = localAt.Hour;
                if (isHourly)
                {
                    hourlyAccs![hour].Add(step);
                    if (hour > maxObservedHour) maxObservedHour = hour;
                }
                else
                {
                    var dKey = DateOnly.FromDateTime(localAt.DateTime);
                    if (dKey < minObservedDate) minObservedDate = dKey;
                    ref var dayAcc = ref CollectionsMarshal.GetValueRefOrAddDefault(dailyAccs!, dKey, out _);
                    dayAcc.Add(step);
                }

                // 模型排行 + 24 小时拥堵雷达
                if (!modelGroups.TryGetValue(step.ModelDisplayName, out var mAgg))
                {
                    mAgg = new ModelAggregate(step.ModelKey, step.ModelDisplayName);
                    modelGroups[step.ModelDisplayName] = mAgg;
                }
                mAgg.AddStep(step, c, hour);

                // 会话内主模型统计
                ref var cmTok = ref CollectionsMarshal.GetValueRefOrAddDefault(convModelTokens, step.ModelDisplayName, out _);
                cmTok += step.TotalTokens;

                // 项目排行
                if (!workspaceGroups.TryGetValue(conv.WorkspacePath, out var wAgg))
                {
                    wAgg = new WorkspaceAggregate(conv.WorkspacePath, conv.WorkspaceName);
                    workspaceGroups[conv.WorkspacePath] = wAgg;
                }
                wAgg.AddStep(step, c);
            }

            if (!convHasAny)
            {
                continue;
            }

            activeConvCount++;
            if (conv.LatestContextBreakdown is { } bd)
            {
                bdCount++;
                bdEst += bd.EstimatedContextTokens;
                bdMax += bd.MaxContextTokens;
                bdAssist += bd.AssistantTokens;
                bdTool += bd.ToolResultsTokens;
                bdUser += bd.UserInputTokens;
                bdSub += bd.SubagentTokens;
                bdCkpt += bd.CheckpointTokens;
                bdSysPrompt += bd.SystemPromptTokens;
                bdSysTools += bd.SystemToolsTokens;
                bdMcp += bd.McpToolsTokens;
                bdSkills += bd.SkillsTokens;
                bdRules += bd.UserRulesTokens;
            }

            var primaryModel = string.Empty;
            var primaryTok = -1L;
            foreach (var (mName, mTok) in convModelTokens)
            {
                if (mTok > primaryTok)
                {
                    primaryTok = mTok;
                    primaryModel = mName;
                }
            }

            convRankings.Add(new ConversationRankingRow(
                conv.ConversationId,
                conv.Title,
                conv.WorkspaceName,
                primaryModel,
                convLastAt,
                convAcc.CallCount,
                convAcc.InputTokens,
                convAcc.CacheReadTokens,
                convAcc.OutputTokens,
                convAcc.ThinkingTokens,
                convAcc.ResponseTokens,
                convAcc.AvgTokPerSec,
                convAcc.AvgTtftSec));
        }

        // 1. 总汇总
        var summary = totalAcc.ToSummary(activeConvCount);

        // 2. 上下文统计
        ContextWindowBreakdown? avgBreakdown = bdCount > 0
            ? new ContextWindowBreakdown(
                (long)Math.Round((double)bdEst / bdCount),
                (long)Math.Round((double)bdMax / bdCount),
                (long)Math.Round((double)bdAssist / bdCount),
                (long)Math.Round((double)bdTool / bdCount),
                (long)Math.Round((double)bdUser / bdCount),
                (long)Math.Round((double)bdSub / bdCount),
                (long)Math.Round((double)bdCkpt / bdCount),
                (long)Math.Round((double)bdSysPrompt / bdCount),
                (long)Math.Round((double)bdSysTools / bdCount),
                (long)Math.Round((double)bdMcp / bdCount),
                (long)Math.Round((double)bdSkills / bdCount),
                (long)Math.Round((double)bdRules / bdCount))
            : null;

        var contextStats = new ContextWindowStats(
            ctxSampleCount,
            ctxSampleCount > 0 ? ctxSum / ctxSampleCount : 0,
            peakCtx,
            maxCapacity,
            pctCount > 0 ? pctSum / pctCount : 0,
            peakPct,
            lowBand,
            midBand,
            warmBand,
            highBand,
            compactions,
            bdCount,
            avgBreakdown);

        // 3. 趋势序列
        IReadOnlyList<TrendBucket> trend;
        if (isHourly)
        {
            var maxHour = Math.Clamp(Math.Max(defaultMaxHour, maxObservedHour), 0, 23);
            var hourlyList = new List<TrendBucket>(maxHour + 1);
            for (var h = 0; h <= maxHour; h++)
            {
                hourlyList.Add(hourlyAccs![h].ToTrendBucket(hourlyDayStart.AddHours(h), $"{h:D2}:00"));
            }
            trend = hourlyList;
        }
        else
        {
            trend = BuildDailyTrend(dailyAccs!, range, generatedAt, minObservedDate, customDailyStart, customDailyEnd);
        }

        // 4. 模型排行与拥堵雷达
        var modelRankings = new List<ModelRankingRow>(modelGroups.Count);
        var congestionCandidates = new List<ModelAggregate>(modelGroups.Count);
        foreach (var agg in modelGroups.Values)
        {
            modelRankings.Add(agg.ToRankingRow());
            congestionCandidates.Add(agg);
        }
        modelRankings.Sort(static (a, b) => b.TotalTokens.CompareTo(a.TotalTokens));

        congestionCandidates.Sort(static (a, b) => b.Totals.CallCount.CompareTo(a.Totals.CallCount));
        var congestionCount = Math.Min(5, congestionCandidates.Count);
        var congestion = new List<ModelCongestionRow>(congestionCount);
        for (var i = 0; i < congestionCount; i++)
        {
            congestion.Add(congestionCandidates[i].ToCongestionRow());
        }

        // 5. 项目排行
        var workspaceRankings = new List<WorkspaceRankingRow>(workspaceGroups.Count);
        foreach (var agg in workspaceGroups.Values)
        {
            workspaceRankings.Add(agg.ToRankingRow());
        }
        workspaceRankings.Sort(static (a, b) => b.TotalTokens.CompareTo(a.TotalTokens));

        // 6. 会话排行
        convRankings.Sort(static (a, b) => b.TotalTokens.CompareTo(a.TotalTokens));

        return new UsageStatisticsSnapshot(
            range,
            generatedAt,
            summary,
            contextStats,
            trend,
            modelRankings,
            workspaceRankings,
            convRankings,
            congestion);
    }

    internal static DateTimeOffset? ResolveWindowStart(UsageTimeRange range, DateTimeOffset nowLocal)
    {
        var todayStart = new DateTimeOffset(nowLocal.Year, nowLocal.Month, nowLocal.Day, 0, 0, 0, nowLocal.Offset);
        return range switch
        {
            UsageTimeRange.Today => todayStart,
            UsageTimeRange.ThisWeek => todayStart.AddDays(-(nowLocal.DayOfWeek == DayOfWeek.Sunday ? 6 : (int)nowLocal.DayOfWeek - 1)),
            UsageTimeRange.ThisMonth => new DateTimeOffset(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, nowLocal.Offset),
            UsageTimeRange.Last7Days => todayStart.AddDays(-6),
            UsageTimeRange.Last14Days => todayStart.AddDays(-13),
            UsageTimeRange.Last30Days => todayStart.AddDays(-29),
            UsageTimeRange.All => null,
            _ => todayStart
        };
    }

    private static IReadOnlyList<TrendBucket> BuildDailyTrend(
        Dictionary<DateOnly, MetricsAccumulator> dailyAccs,
        UsageTimeRange range,
        DateTimeOffset nowLocal,
        DateOnly minObservedDate,
        DateOnly? customDailyStart,
        DateOnly? customDailyEnd)
    {
        if (customDailyStart.HasValue && customDailyEnd.HasValue)
        {
            var startLocal = new DateTime(customDailyStart.Value.Year, customDailyStart.Value.Month, customDailyStart.Value.Day, 0, 0, 0, DateTimeKind.Local);
            var customStart = new DateTimeOffset(startLocal, TimeZoneInfo.Local.GetUtcOffset(startLocal));
            var customDays = Math.Max(1, customDailyEnd.Value.DayNumber - customDailyStart.Value.DayNumber + 1);
            var customBuckets = new List<TrendBucket>(customDays);
            for (var d = 0; d < customDays; d++)
            {
                var dateKey = customDailyStart.Value.AddDays(d);
                var dayStart = customStart.AddDays(d);
                dailyAccs.TryGetValue(dateKey, out var acc);
                customBuckets.Add(acc.ToTrendBucket(dayStart, dateKey.ToString("MM-dd", CultureInfo.InvariantCulture)));
            }

            return customBuckets;
        }

        var todayDate = new DateTimeOffset(nowLocal.Year, nowLocal.Month, nowLocal.Day, 0, 0, 0, nowLocal.Offset);
        DateTimeOffset startDate;

        if (range == UsageTimeRange.All)
        {
            if (dailyAccs.Count == 0 || minObservedDate == DateOnly.MaxValue)
            {
                return [];
            }

            startDate = new DateTimeOffset(minObservedDate.Year, minObservedDate.Month, minObservedDate.Day, 0, 0, 0, nowLocal.Offset);
            if ((todayDate - startDate).TotalDays > 60)
            {
                startDate = todayDate.AddDays(-59);
            }
        }
        else
        {
            startDate = ResolveWindowStart(range, nowLocal)!.Value;
        }

        var days = Math.Max(1, (int)(todayDate - startDate).TotalDays + 1);
        var buckets = new List<TrendBucket>(days);
        for (var d = 0; d < days; d++)
        {
            var dayStart = startDate.AddDays(d);
            var dateKey = DateOnly.FromDateTime(dayStart.DateTime);
            dailyAccs.TryGetValue(dateKey, out var acc);
            buckets.Add(acc.ToTrendBucket(dayStart, dayStart.ToString("MM-dd", CultureInfo.InvariantCulture)));
        }

        return buckets;
    }

    private static CongestionTier ResolveCongestionTier(double? hourTtft, double? baselineTtft)
    {
        if (!hourTtft.HasValue)
        {
            return CongestionTier.Empty;
        }

        var t = hourTtft.Value;
        var baseRef = Math.Max(0.8, baselineTtft ?? 3.0);
        var ratio = t / baseRef;

        if (t >= 14.0 || (ratio >= 2.0 && t >= 6.0))
        {
            return CongestionTier.Congested;
        }

        if (t >= 8.0 || (ratio >= 1.35 && t >= 3.5))
        {
            return CongestionTier.Slow;
        }

        return CongestionTier.Smooth;
    }

    private struct MetricsAccumulator
    {
        private List<double>? _speeds;

        public int CallCount;
        public long InputTokens;
        public long CacheReadTokens;
        public long OutputTokens;
        public long ThinkingTokens;
        public long ResponseTokens;
        public double TtftSum;
        public int TtftSamples;
        public double TotalDuration;

        public readonly int SpeedSamples => _speeds?.Count ?? 0;
        public readonly double? AvgTokPerSec => ComputeMedian(_speeds);
        public readonly double? AvgTtftSec => TtftSamples > 0 ? TtftSum / TtftSamples : null;

        public void Add(ModelCallStep step)
        {
            CallCount++;
            InputTokens += step.InputTokens;
            CacheReadTokens += step.CacheReadTokens;
            OutputTokens += step.OutputTokens;
            ThinkingTokens += step.ThinkingTokens;
            ResponseTokens += step.ResponseTokens;

            if (step.TotalDurationSec.HasValue)
            {
                TotalDuration += step.TotalDurationSec.Value;
            }

            if (ComputeDecodeTokPerSec(step) is { } decodeSpeed)
            {
                (_speeds ??= []).Add(decodeSpeed);
            }

            if (IsValidTtftSample(step))
            {
                TtftSum += step.TtftSec!.Value;
                TtftSamples++;
            }
        }

        public readonly UsageMetricsSummary ToSummary(int conversationCount) => new(
            conversationCount,
            CallCount,
            InputTokens,
            CacheReadTokens,
            OutputTokens,
            ThinkingTokens,
            ResponseTokens,
            AvgTokPerSec,
            SpeedSamples,
            AvgTtftSec,
            TtftSamples,
            TotalDuration);

        public readonly TrendBucket ToTrendBucket(DateTimeOffset start, string label) =>
            CallCount == 0
                ? new TrendBucket(start, label, 0, 0, 0, 0, null, null)
                : new TrendBucket(start, label, CallCount, InputTokens, CacheReadTokens, OutputTokens, AvgTokPerSec, AvgTtftSec);
    }

    private sealed class ModelAggregate(string modelKey, string displayName)
    {
        private readonly MetricsAccumulator[] _hourly = new MetricsAccumulator[24];
        private readonly List<double> _validTtfts = [];
        private int _lastConvOrdinal = -1;
        private int _convCount;

        public MetricsAccumulator Totals;

        public void AddStep(ModelCallStep step, int convOrdinal, int hour)
        {
            if (convOrdinal != _lastConvOrdinal)
            {
                _lastConvOrdinal = convOrdinal;
                _convCount++;
            }

            Totals.Add(step);
            _hourly[hour].Add(step);

            if (IsValidTtftSample(step))
            {
                _validTtfts.Add(step.TtftSec!.Value);
            }
        }

        public ModelRankingRow ToRankingRow() => new(
            modelKey,
            displayName,
            Totals.CallCount,
            _convCount,
            Totals.InputTokens,
            Totals.CacheReadTokens,
            Totals.OutputTokens,
            Totals.ThinkingTokens,
            Totals.ResponseTokens,
            Totals.AvgTokPerSec,
            Totals.AvgTtftSec);

        public ModelCongestionRow ToCongestionRow()
        {
            var baseline = ComputeMedian(_validTtfts);

            var cells = new HourlyCongestionCell[24];
            for (var h = 0; h < 24; h++)
            {
                ref var hAcc = ref _hourly[h];
                if (hAcc.CallCount == 0)
                {
                    cells[h] = new HourlyCongestionCell(h, 0, null, null, CongestionTier.Empty);
                }
                else
                {
                    var ttft = hAcc.AvgTtftSec;
                    cells[h] = new HourlyCongestionCell(h, hAcc.CallCount, ttft, hAcc.AvgTokPerSec, ResolveCongestionTier(ttft, baseline));
                }
            }

            return new ModelCongestionRow(displayName, Totals.CallCount, baseline, cells);
        }
    }

    private sealed class WorkspaceAggregate(string workspacePath, string workspaceName)
    {
        private int _lastConvOrdinal = -1;
        private int _convCount;
        private MetricsAccumulator _totals;

        public void AddStep(ModelCallStep step, int convOrdinal)
        {
            if (convOrdinal != _lastConvOrdinal)
            {
                _lastConvOrdinal = convOrdinal;
                _convCount++;
            }

            _totals.Add(step);
        }

        public WorkspaceRankingRow ToRankingRow() => new(
            workspacePath,
            workspaceName,
            _convCount,
            _totals.CallCount,
            _totals.InputTokens,
            _totals.CacheReadTokens,
            _totals.OutputTokens,
            _totals.ThinkingTokens,
            _totals.ResponseTokens,
            _totals.AvgTokPerSec,
            _totals.AvgTtftSec);
    }
}
