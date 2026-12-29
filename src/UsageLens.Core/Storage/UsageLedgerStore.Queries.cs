using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;
using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

public sealed partial class UsageLedgerStore
{
    private const string StepSelectColumns = """
        s.conversation_id, s.step_index, s.turn_index, s.created_ticks,
        s.model_key, s.model_display_name, s.step_type, s.step_status,
        s.is_compaction, s.is_complete,
        s.input_tokens, s.cache_read_tokens, s.output_tokens, s.thinking_tokens, s.response_tokens,
        s.est_ctx_tokens, s.max_ctx_tokens,
        s.total_duration_sec, s.ttft_sec, s.stream_duration_sec, s.tok_per_sec, s.stream_tok_per_sec,
        s.speed_eligible
        """;

    private const string ConversationHeaderColumns = """
        c.conversation_id, c.title, c.workspace_path, c.workspace_name, c.last_modified_ticks,
        c.call_count, c.input_tokens, c.cache_read_tokens, c.output_tokens,
        c.thinking_tokens, c.response_tokens, c.peak_ctx_tokens,
        c.avg_tok_per_sec, c.avg_ttft_sec
        """;

    /// <summary>
    /// 按 UTC 时间窗利用 (created_ticks, step_index) 索引按需加载会话与步骤，避免全表扫描与全量常驻。
    /// </summary>
    public IReadOnlyList<ConversationUsageRecord> QueryConversationsInWindow(long? startUtcTicks, long? endUtcTicks)
    {
        if (!EnsureReadableSchema())
        {
            return [];
        }

        using var conn = OpenReadOnly();
        var stringPool = new Dictionary<string, string>(StringComparer.Ordinal);
        var stepsByConv = new Dictionary<string, List<ModelCallStep>>(StringComparer.OrdinalIgnoreCase);

        using (var stepCmd = conn.CreateCommand())
        {
            var sql = new StringBuilder($"SELECT {StepSelectColumns} FROM model_steps s");
            AppendTimeWindowWhere(sql, stepCmd, "s.created_ticks", startUtcTicks, endUtcTicks);
            stepCmd.CommandText = sql.ToString();

            using var reader = stepCmd.ExecuteReader();
            while (reader.Read())
            {
                var convId = Intern(stringPool, reader.GetString(0));
                if (!stepsByConv.TryGetValue(convId, out var list))
                {
                    list = [];
                    stepsByConv[convId] = list;
                }

                list.Add(ReadStep(reader, convId, stringPool));
            }
        }

        if (stepsByConv.Count == 0)
        {
            return [];
        }

        foreach (var list in stepsByConv.Values)
        {
            if (!IsSortedByStepIndex(list))
            {
                list.Sort(static (a, b) => a.StepIndex.CompareTo(b.StepIndex));
            }
        }

        var records = new List<ConversationUsageRecord>(stepsByConv.Count);
        using (var convCmd = conn.CreateCommand())
        {
            var convSql = new StringBuilder("""
                SELECT conversation_id, title, workspace_path, workspace_name, product_name,
                       last_modified_ticks,
                       bd_est, bd_max, bd_assist, bd_tool, bd_user, bd_sub, bd_ckpt,
                       bd_sys_prompt, bd_sys_tools, bd_mcp, bd_skills, bd_rules
                FROM conversations
                """);

            // 命中会话较少时（如今日/本周）走主键 IN 精确回查，跳过其余无关会话行
            if (stepsByConv.Count <= 64)
            {
                convSql.Append(" WHERE conversation_id IN (");
                var idx = 0;
                foreach (var convId in stepsByConv.Keys)
                {
                    if (idx > 0) convSql.Append(',');
                    var paramName = $"$c{idx++}";
                    convSql.Append(paramName);
                    convCmd.Parameters.AddWithValue(paramName, convId);
                }
                convSql.Append(')');
            }

            convCmd.CommandText = convSql.ToString();
            using var reader = convCmd.ExecuteReader();
            while (reader.Read())
            {
                var convId = reader.GetString(0);
                if (!stepsByConv.TryGetValue(convId, out var steps))
                {
                    continue;
                }

                records.Add(ReadConversationHeaderWithSteps(reader, Intern(stringPool, convId), steps, stringPool));
            }
        }

        records.Sort(static (a, b) => b.LastModifiedAt.CompareTo(a.LastModifiedAt));
        return records;
    }

    /// <summary>
    /// 轻量流式汇总查询（供托盘悬浮窗专线使用，不构造完整趋势/排行/拥堵雷达与步骤对象）。
    /// </summary>
    public UsageMetricsSummary QuerySummaryInWindow(long? startUtcTicks, long? endUtcTicks)
    {
        if (!EnsureReadableSchema())
        {
            return new UsageMetricsSummary(0, 0, 0, 0, 0, 0, 0, null, 0, null, 0, 0);
        }

        using var conn = OpenReadOnly();
        using var cmd = conn.CreateCommand();
        var sql = new StringBuilder("""
            SELECT conversation_id, is_compaction, is_complete,
                   input_tokens, cache_read_tokens, output_tokens, thinking_tokens, response_tokens,
                   total_duration_sec, ttft_sec, tok_per_sec, speed_eligible
            FROM model_steps
            """);
        AppendTimeWindowWhere(sql, cmd, "created_ticks", startUtcTicks, endUtcTicks);
        cmd.CommandText = sql.ToString();

        var convIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<double>? speeds = null;
        var callCount = 0;
        long input = 0, cache = 0, output = 0, thinking = 0, response = 0;
        double ttftSum = 0, totalDuration = 0;
        var ttftCount = 0;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            convIds.Add(reader.GetString(0));
            callCount++;
            input += reader.GetInt64(3);
            cache += reader.GetInt64(4);
            output += reader.GetInt64(5);
            thinking += reader.GetInt64(6);
            response += reader.GetInt64(7);

            var totalDur = reader.IsDBNull(8) ? (double?)null : reader.GetDouble(8);
            if (totalDur.HasValue) totalDuration += totalDur.Value;

            if (reader.GetInt32(11) != 0 && !reader.IsDBNull(10))
            {
                var tps = reader.GetDouble(10);
                if (tps > 0) (speeds ??= []).Add(tps);
            }

            var ttft = reader.IsDBNull(9) ? (double?)null : reader.GetDouble(9);
            if (UsageAggregator.IsValidTtftSample(reader.GetInt32(1) != 0, reader.GetInt32(2) != 0, totalDur, ttft))
            {
                ttftSum += ttft!.Value;
                ttftCount++;
            }
        }

        return new UsageMetricsSummary(
            convIds.Count,
            callCount,
            input,
            cache,
            output,
            thinking,
            response,
            UsageAggregator.ComputeMedian(speeds),
            speeds?.Count ?? 0,
            ttftCount > 0 ? ttftSum / ttftCount : null,
            ttftCount,
            totalDuration);
    }

    /// <summary>
    /// 通过双标量子查询做 2 次 O(log N) B-Tree 首尾跳查 + 中间年份 EXISTS 探测获取可用年份。
    /// </summary>
    public IReadOnlyList<int> QueryAvailableYears()
    {
        var currentYear = DateTimeOffset.Now.Year;
        var years = new HashSet<int> { currentYear };
        if (!EnsureReadableSchema())
        {
            return [currentYear];
        }

        using var conn = OpenReadOnly();
        long minTicks, maxTicks;
        using (var boundsCmd = conn.CreateCommand())
        {
            boundsCmd.CommandText = """
                SELECT (SELECT MIN(created_ticks) FROM model_steps),
                       (SELECT MAX(created_ticks) FROM model_steps)
                """;
            using var reader = boundsCmd.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
            {
                return [currentYear];
            }

            minTicks = reader.GetInt64(0);
            maxTicks = reader.GetInt64(1);
        }

        var minYear = Math.Clamp(new DateTimeOffset(minTicks, TimeSpan.Zero).ToLocalTime().Year, 2020, 2100);
        var maxYear = Math.Clamp(new DateTimeOffset(maxTicks, TimeSpan.Zero).ToLocalTime().Year, 2020, 2100);

        years.Add(minYear);
        years.Add(maxYear);

        if (maxYear - minYear > 1)
        {
            using var probeCmd = conn.CreateCommand();
            probeCmd.CommandText = "SELECT 1 FROM model_steps WHERE created_ticks >= $s AND created_ticks < $e LIMIT 1";
            var pStart = probeCmd.Parameters.Add("$s", SqliteType.Integer);
            var pEnd = probeCmd.Parameters.Add("$e", SqliteType.Integer);

            for (var y = minYear + 1; y < maxYear; y++)
            {
                if (years.Contains(y))
                {
                    continue;
                }

                var (yStart, yEnd) = GetLocalYearUtcRange(y);
                pStart.Value = yStart;
                pEnd.Value = yEnd;
                if (probeCmd.ExecuteScalar() is not null)
                {
                    years.Add(y);
                }
            }
        }

        var list = new List<int>(years);
        list.Sort(static (a, b) => b.CompareTo(a));
        return list;
    }

    /// <summary>
    /// 流式按月聚合指定年份，直接消费 SqliteDataReader 而不实例化整年 ModelCallStep / ConversationUsageRecord。
    /// </summary>
    public IReadOnlyList<MonthlyUsageBucket> QueryMonthlySeries(int year)
    {
        if (!EnsureReadableSchema())
        {
            return BuildEmptyMonthlySeries(year);
        }

        var (startTicks, endTicks) = GetLocalYearUtcRange(year);

        var monthCalls = new int[12];
        var monthInput = new long[12];
        var monthCache = new long[12];
        var monthOutput = new long[12];
        var monthTtftSum = new double[12];
        var monthTtftCount = new int[12];
        var monthSpeeds = new List<double>?[12];
        var monthConvs = new HashSet<string>?[12];
        var monthModels = new Dictionary<string, (long Tokens, int Calls)>?[12];
        var yearModelTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        using (var conn = OpenReadOnly())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT created_ticks, conversation_id, model_display_name,
                       is_compaction, is_complete,
                       input_tokens, cache_read_tokens, output_tokens,
                       total_duration_sec, ttft_sec, tok_per_sec, speed_eligible
                FROM model_steps
                WHERE created_ticks >= $start AND created_ticks < $end
                """;
            cmd.Parameters.AddWithValue("$start", startTicks);
            cmd.Parameters.AddWithValue("$end", endTicks);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var local = new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero).ToLocalTime();
                if (local.Year != year)
                {
                    continue;
                }

                var mIdx = local.Month - 1;
                var convId = reader.GetString(1);
                var modelName = reader.GetString(2);
                var inTok = reader.GetInt64(5);
                var caTok = reader.GetInt64(6);
                var outTok = reader.GetInt64(7);
                var totalTok = inTok + caTok + outTok;

                monthCalls[mIdx]++;
                monthInput[mIdx] += inTok;
                monthCache[mIdx] += caTok;
                monthOutput[mIdx] += outTok;
                (monthConvs[mIdx] ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(convId);

                if (reader.GetInt32(11) != 0 && !reader.IsDBNull(10))
                {
                    var tps = reader.GetDouble(10);
                    if (tps > 0) (monthSpeeds[mIdx] ??= []).Add(tps);
                }

                var totalDur = reader.IsDBNull(8) ? (double?)null : reader.GetDouble(8);
                var ttft = reader.IsDBNull(9) ? (double?)null : reader.GetDouble(9);
                if (UsageAggregator.IsValidTtftSample(reader.GetInt32(3) != 0, reader.GetInt32(4) != 0, totalDur, ttft))
                {
                    monthTtftSum[mIdx] += ttft!.Value;
                    monthTtftCount[mIdx]++;
                }

                var mDict = monthModels[mIdx] ??= new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);
                ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(mDict, modelName, out _);
                slot.Tokens += totalTok;
                slot.Calls++;

                ref var yTotal = ref CollectionsMarshal.GetValueRefOrAddDefault(yearModelTotals, modelName, out _);
                yTotal += totalTok;
            }
        }

        var orderedModels = new List<KeyValuePair<string, long>>(yearModelTotals);
        orderedModels.Sort(static (a, b) => b.Value.CompareTo(a.Value));
        var palette = UsageAggregator.ModelPalette;
        var colorByModel = new Dictionary<string, string>(orderedModels.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < orderedModels.Count; i++)
        {
            colorByModel[orderedModels[i].Key] = palette[i % palette.Length];
        }

        var result = new List<MonthlyUsageBucket>(12);
        for (var m = 0; m < 12; m++)
        {
            var monthNumber = m + 1;
            if (monthCalls[m] == 0)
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
                    colorByModel.GetValueOrDefault(name, palette[0]),
                    tokens,
                    calls));
            }
            slices.Sort(static (a, b) => b.TotalTokens.CompareTo(a.TotalTokens));

            result.Add(new MonthlyUsageBucket(
                year,
                monthNumber,
                $"{monthNumber}月",
                monthCalls[m],
                monthConvs[m]!.Count,
                monthInput[m],
                monthCache[m],
                monthOutput[m],
                UsageAggregator.ComputeMedian(monthSpeeds[m]),
                monthTtftCount[m] > 0 ? monthTtftSum[m] / monthTtftCount[m] : null,
                slices));
        }

        return result;
    }

    /// <summary>
    /// 直接从 conversations 预聚合列查询左侧会话摘要列表，无关键词时不扫描 model_steps。
    /// </summary>
    public IReadOnlyList<ConversationLedgerHeader> QueryConversationHeaders(long? windowStartUtcTicks, string? keyword)
    {
        if (!EnsureReadableSchema())
        {
            return [];
        }

        using var conn = OpenReadOnly();
        using var cmd = conn.CreateCommand();
        var kw = string.IsNullOrWhiteSpace(keyword) ? null : $"%{keyword.Trim()}%";

        var sql = new StringBuilder($"SELECT {ConversationHeaderColumns} FROM conversations c WHERE c.call_count > 0");
        if (windowStartUtcTicks.HasValue)
        {
            sql.Append(" AND c.last_modified_ticks >= $start");
            cmd.Parameters.AddWithValue("$start", windowStartUtcTicks.Value);
        }

        if (kw is not null)
        {
            sql.Append("""
                 AND (c.title LIKE $kw
                      OR c.workspace_name LIKE $kw
                      OR EXISTS (
                          SELECT 1 FROM model_steps ms
                          WHERE ms.conversation_id = c.conversation_id
                            AND ms.model_display_name LIKE $kw
                      ))
                """);
            cmd.Parameters.AddWithValue("$kw", kw);
        }

        sql.Append(" ORDER BY c.last_modified_ticks DESC");
        cmd.CommandText = sql.ToString();

        var result = new List<ConversationLedgerHeader>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadConversationLedgerHeader(reader));
        }

        return result;
    }

    public ConversationLedgerHeader? QueryConversationHeaderById(string conversationId)
    {
        if (!EnsureReadableSchema())
        {
            return null;
        }

        using var conn = OpenReadOnly();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {ConversationHeaderColumns} FROM conversations c WHERE c.conversation_id = $id AND c.call_count > 0 LIMIT 1";
        cmd.Parameters.AddWithValue("$id", conversationId);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadConversationLedgerHeader(reader) : null;
    }

    public IReadOnlyList<ModelCallStep> QueryStepsInWindow(long? startUtcTicks, string? keyword)
    {
        if (!EnsureReadableSchema())
        {
            return [];
        }

        using var conn = OpenReadOnly();
        var kw = string.IsNullOrWhiteSpace(keyword) ? null : $"%{keyword.Trim()}%";
        var stringPool = new Dictionary<string, string>(StringComparer.Ordinal);
        var steps = new List<ModelCallStep>();

        using var cmd = conn.CreateCommand();
        var sql = new StringBuilder($"SELECT {StepSelectColumns} FROM model_steps s");
        if (kw is not null)
        {
            sql.Append(" INNER JOIN conversations c ON c.conversation_id = s.conversation_id");
        }

        var hasWhere = false;
        if (startUtcTicks.HasValue)
        {
            sql.Append(" WHERE s.created_ticks >= $start");
            cmd.Parameters.AddWithValue("$start", startUtcTicks.Value);
            hasWhere = true;
        }

        if (kw is not null)
        {
            sql.Append(hasWhere ? " AND " : " WHERE ");
            sql.Append("(c.title LIKE $kw OR c.workspace_name LIKE $kw OR s.model_display_name LIKE $kw)");
            cmd.Parameters.AddWithValue("$kw", kw);
        }

        sql.Append(" ORDER BY s.created_ticks ASC, s.step_index ASC");
        cmd.CommandText = sql.ToString();

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var convId = Intern(stringPool, reader.GetString(0));
            steps.Add(ReadStep(reader, convId, stringPool));
        }

        return steps;
    }

    private static ConversationLedgerHeader ReadConversationLedgerHeader(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero),
        reader.GetInt32(5),
        reader.GetInt64(6),
        reader.GetInt64(7),
        reader.GetInt64(8),
        reader.GetInt64(9),
        reader.GetInt64(10),
        reader.GetInt64(11),
        reader.IsDBNull(12) ? null : reader.GetDouble(12),
        reader.IsDBNull(13) ? null : reader.GetDouble(13));

    private static ModelCallStep ReadStep(SqliteDataReader reader, string convId, Dictionary<string, string> stringPool) => new(
        convId,
        reader.GetInt32(1),
        reader.GetInt32(2),
        new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero),
        Intern(stringPool, reader.GetString(4)),
        Intern(stringPool, reader.GetString(5)),
        Intern(stringPool, reader.GetString(6)),
        Intern(stringPool, reader.GetString(7)),
        reader.GetInt32(8) != 0,
        reader.GetInt32(9) != 0,
        reader.GetInt64(10),
        reader.GetInt64(11),
        reader.GetInt64(12),
        reader.GetInt64(13),
        reader.GetInt64(14),
        reader.GetInt64(15),
        reader.GetInt64(16),
        reader.IsDBNull(17) ? null : reader.GetDouble(17),
        reader.IsDBNull(18) ? null : reader.GetDouble(18),
        reader.IsDBNull(19) ? null : reader.GetDouble(19),
        reader.IsDBNull(20) ? null : reader.GetDouble(20),
        reader.IsDBNull(21) ? null : reader.GetDouble(21),
        reader.GetInt32(22) != 0);

    private static ConversationUsageRecord ReadConversationHeaderWithSteps(
        SqliteDataReader reader,
        string convId,
        List<ModelCallStep> steps,
        Dictionary<string, string> stringPool)
    {
        ContextWindowBreakdown? bd = reader.IsDBNull(6)
            ? null
            : new ContextWindowBreakdown(
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt64(10),
                reader.GetInt64(11),
                reader.GetInt64(12),
                reader.GetInt64(13),
                reader.GetInt64(14),
                reader.GetInt64(15),
                reader.GetInt64(16),
                reader.GetInt64(17));

        return new ConversationUsageRecord(
            convId,
            reader.GetString(1),
            Intern(stringPool, reader.GetString(2)),
            Intern(stringPool, reader.GetString(3)),
            Intern(stringPool, reader.GetString(4)),
            new DateTimeOffset(reader.GetInt64(5), TimeSpan.Zero),
            steps,
            bd);
    }

    private static void AppendTimeWindowWhere(
        StringBuilder sql,
        SqliteCommand cmd,
        string columnName,
        long? startUtcTicks,
        long? endUtcTicks)
    {
        if (startUtcTicks.HasValue && endUtcTicks.HasValue)
        {
            sql.Append(" WHERE ").Append(columnName).Append(" >= $start AND ").Append(columnName).Append(" < $end");
            cmd.Parameters.AddWithValue("$start", startUtcTicks.Value);
            cmd.Parameters.AddWithValue("$end", endUtcTicks.Value);
        }
        else if (startUtcTicks.HasValue)
        {
            sql.Append(" WHERE ").Append(columnName).Append(" >= $start");
            cmd.Parameters.AddWithValue("$start", startUtcTicks.Value);
        }
        else if (endUtcTicks.HasValue)
        {
            sql.Append(" WHERE ").Append(columnName).Append(" < $end");
            cmd.Parameters.AddWithValue("$end", endUtcTicks.Value);
        }
    }

    private static (long StartUtcTicks, long EndUtcTicks) GetLocalYearUtcRange(int year)
    {
        var yearStartLocal = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var yearEndLocal = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Local);
        return (
            new DateTimeOffset(yearStartLocal, TimeZoneInfo.Local.GetUtcOffset(yearStartLocal)).UtcTicks,
            new DateTimeOffset(yearEndLocal, TimeZoneInfo.Local.GetUtcOffset(yearEndLocal)).UtcTicks);
    }

    private static List<MonthlyUsageBucket> BuildEmptyMonthlySeries(int year)
    {
        var result = new List<MonthlyUsageBucket>(12);
        for (var m = 1; m <= 12; m++)
        {
            result.Add(new MonthlyUsageBucket(year, m, $"{m}月", 0, 0, 0, 0, 0, null, null, []));
        }
        return result;
    }

    private static bool IsSortedByStepIndex(List<ModelCallStep> steps)
    {
        for (var i = 1; i < steps.Count; i++)
        {
            if (steps[i].StepIndex < steps[i - 1].StepIndex)
            {
                return false;
            }
        }
        return true;
    }

    private static string Intern(Dictionary<string, string> pool, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (pool.TryGetValue(value, out var existing))
        {
            return existing;
        }

        pool[value] = value;
        return value;
    }
}
