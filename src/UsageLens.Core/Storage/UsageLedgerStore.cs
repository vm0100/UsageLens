using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;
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

/// <summary>
/// UsageLens 独立计量账本（~/Library/Application Support/UsageLens/ledger.db）。
/// 写侧仅由 AntigravitySyncJob 增量 upsert；读侧支持按时间窗索引查询，无需在内存常驻全量历史步骤。
/// </summary>
public sealed class UsageLedgerStore
{
    private readonly string _dbPath;
    private readonly Lock _schemaLock = new();
    private volatile bool _schemaReady;

    public UsageLedgerStore()
        : this(null)
    {
    }

    public UsageLedgerStore(string? customDbPath)
    {
        _dbPath = string.IsNullOrWhiteSpace(customDbPath)
            ? ResolveDefaultLedgerPath()
            : customDbPath;
    }

    public string DatabasePath => _dbPath;

    public static string ResolveDefaultLedgerPath()
    {
        var appSupport = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "UsageLens")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsageLens");
        return Path.Combine(appSupport, "ledger.db");
    }

    internal Dictionary<string, LedgerSyncCursor> LoadSyncCursors()
    {
        var map = new Dictionary<string, LedgerSyncCursor>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_dbPath))
        {
            return map;
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "conversations"))
        {
            return map;
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.conversation_id, c.title,
                   c.source_main_len, c.source_main_ticks, c.source_wal_len, c.source_wal_ticks,
                   c.bd_est IS NOT NULL,
                   COUNT(s.step_index),
                   COALESCE(SUM(s.input_tokens + s.cache_read_tokens + s.output_tokens), 0),
                   COALESCE(
                       MIN(CASE WHEN s.is_complete = 0 OR s.model_key = 'unknown' THEN s.step_index END) - 1,
                       MAX(s.step_index),
                       -1)
            FROM conversations c
            LEFT JOIN model_steps s ON s.conversation_id = c.conversation_id
            GROUP BY c.conversation_id
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var sig = new SourceFileSignature(
                reader.GetInt64(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5));
            map[id] = new LedgerSyncCursor(
                sig,
                reader.GetString(1),
                reader.GetInt32(6) != 0,
                reader.GetInt32(7),
                reader.GetInt64(8),
                reader.GetInt32(9));
        }

        return map;
    }

    internal void UpsertBatch(IReadOnlyList<LedgerConversationEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var conn = OpenReadWrite();
        EnsureSchema(conn);
        using var tx = conn.BeginTransaction();

        using var convCmd = conn.CreateCommand();
        convCmd.Transaction = tx;
        convCmd.CommandText = """
            INSERT INTO conversations (
                conversation_id, title, workspace_path, workspace_name, product_name,
                last_modified_ticks,
                source_main_len, source_main_ticks, source_wal_len, source_wal_ticks,
                bd_est, bd_max, bd_assist, bd_tool, bd_user, bd_sub, bd_ckpt,
                bd_sys_prompt, bd_sys_tools, bd_mcp, bd_skills, bd_rules
            ) VALUES (
                $id, $title, $wp, $wn, $prod,
                $lastMod,
                $ml, $mt, $wl, $wt,
                $bdEst, $bdMax, $bdAssist, $bdTool, $bdUser, $bdSub, $bdCkpt,
                $bdSysPrompt, $bdSysTools, $bdMcp, $bdSkills, $bdRules
            )
            ON CONFLICT(conversation_id) DO UPDATE SET
                title = excluded.title,
                workspace_path = excluded.workspace_path,
                workspace_name = excluded.workspace_name,
                product_name = excluded.product_name,
                last_modified_ticks = MAX(conversations.last_modified_ticks, excluded.last_modified_ticks),
                source_main_len = excluded.source_main_len,
                source_main_ticks = excluded.source_main_ticks,
                source_wal_len = excluded.source_wal_len,
                source_wal_ticks = excluded.source_wal_ticks,
                bd_est = COALESCE(excluded.bd_est, conversations.bd_est),
                bd_max = COALESCE(excluded.bd_max, conversations.bd_max),
                bd_assist = COALESCE(excluded.bd_assist, conversations.bd_assist),
                bd_tool = COALESCE(excluded.bd_tool, conversations.bd_tool),
                bd_user = COALESCE(excluded.bd_user, conversations.bd_user),
                bd_sub = COALESCE(excluded.bd_sub, conversations.bd_sub),
                bd_ckpt = COALESCE(excluded.bd_ckpt, conversations.bd_ckpt),
                bd_sys_prompt = COALESCE(excluded.bd_sys_prompt, conversations.bd_sys_prompt),
                bd_sys_tools = COALESCE(excluded.bd_sys_tools, conversations.bd_sys_tools),
                bd_mcp = COALESCE(excluded.bd_mcp, conversations.bd_mcp),
                bd_skills = COALESCE(excluded.bd_skills, conversations.bd_skills),
                bd_rules = COALESCE(excluded.bd_rules, conversations.bd_rules)
            """;

        var pId = convCmd.Parameters.Add("$id", SqliteType.Text);
        var pTitle = convCmd.Parameters.Add("$title", SqliteType.Text);
        var pWp = convCmd.Parameters.Add("$wp", SqliteType.Text);
        var pWn = convCmd.Parameters.Add("$wn", SqliteType.Text);
        var pProd = convCmd.Parameters.Add("$prod", SqliteType.Text);
        var pLastMod = convCmd.Parameters.Add("$lastMod", SqliteType.Integer);
        var pMl = convCmd.Parameters.Add("$ml", SqliteType.Integer);
        var pMt = convCmd.Parameters.Add("$mt", SqliteType.Integer);
        var pWl = convCmd.Parameters.Add("$wl", SqliteType.Integer);
        var pWt = convCmd.Parameters.Add("$wt", SqliteType.Integer);
        var pBdEst = convCmd.Parameters.Add("$bdEst", SqliteType.Integer);
        var pBdMax = convCmd.Parameters.Add("$bdMax", SqliteType.Integer);
        var pBdAssist = convCmd.Parameters.Add("$bdAssist", SqliteType.Integer);
        var pBdTool = convCmd.Parameters.Add("$bdTool", SqliteType.Integer);
        var pBdUser = convCmd.Parameters.Add("$bdUser", SqliteType.Integer);
        var pBdSub = convCmd.Parameters.Add("$bdSub", SqliteType.Integer);
        var pBdCkpt = convCmd.Parameters.Add("$bdCkpt", SqliteType.Integer);
        var pBdSysPrompt = convCmd.Parameters.Add("$bdSysPrompt", SqliteType.Integer);
        var pBdSysTools = convCmd.Parameters.Add("$bdSysTools", SqliteType.Integer);
        var pBdMcp = convCmd.Parameters.Add("$bdMcp", SqliteType.Integer);
        var pBdSkills = convCmd.Parameters.Add("$bdSkills", SqliteType.Integer);
        var pBdRules = convCmd.Parameters.Add("$bdRules", SqliteType.Integer);

        using var stepCmd = conn.CreateCommand();
        stepCmd.Transaction = tx;
        stepCmd.CommandText = """
            INSERT OR REPLACE INTO model_steps (
                conversation_id, step_index, turn_index, created_ticks,
                model_key, model_display_name, step_type, step_status,
                is_compaction, is_complete,
                input_tokens, cache_read_tokens, output_tokens, thinking_tokens, response_tokens,
                est_ctx_tokens, max_ctx_tokens,
                total_duration_sec, ttft_sec, stream_duration_sec, tok_per_sec, stream_tok_per_sec,
                speed_eligible
            ) VALUES (
                $cid, $sidx, $tidx, $ct,
                $mk, $mdn, $st, $ss,
                $cmp, $done,
                $inT, $caT, $outT, $thT, $resT,
                $estC, $maxC,
                $dur, $ttft, $sDur, $tps, $sTps,
                $elig
            )
            """;

        var sCid = stepCmd.Parameters.Add("$cid", SqliteType.Text);
        var sIdx = stepCmd.Parameters.Add("$sidx", SqliteType.Integer);
        var sTidx = stepCmd.Parameters.Add("$tidx", SqliteType.Integer);
        var sCt = stepCmd.Parameters.Add("$ct", SqliteType.Integer);
        var sMk = stepCmd.Parameters.Add("$mk", SqliteType.Text);
        var sMdn = stepCmd.Parameters.Add("$mdn", SqliteType.Text);
        var sSt = stepCmd.Parameters.Add("$st", SqliteType.Text);
        var sSs = stepCmd.Parameters.Add("$ss", SqliteType.Text);
        var sCmp = stepCmd.Parameters.Add("$cmp", SqliteType.Integer);
        var sDone = stepCmd.Parameters.Add("$done", SqliteType.Integer);
        var sIn = stepCmd.Parameters.Add("$inT", SqliteType.Integer);
        var sCa = stepCmd.Parameters.Add("$caT", SqliteType.Integer);
        var sOut = stepCmd.Parameters.Add("$outT", SqliteType.Integer);
        var sTh = stepCmd.Parameters.Add("$thT", SqliteType.Integer);
        var sRes = stepCmd.Parameters.Add("$resT", SqliteType.Integer);
        var sEst = stepCmd.Parameters.Add("$estC", SqliteType.Integer);
        var sMax = stepCmd.Parameters.Add("$maxC", SqliteType.Integer);
        var sDur = stepCmd.Parameters.Add("$dur", SqliteType.Real);
        var sTtft = stepCmd.Parameters.Add("$ttft", SqliteType.Real);
        var sSDur = stepCmd.Parameters.Add("$sDur", SqliteType.Real);
        var sTps = stepCmd.Parameters.Add("$tps", SqliteType.Real);
        var sSTps = stepCmd.Parameters.Add("$sTps", SqliteType.Real);
        var sElig = stepCmd.Parameters.Add("$elig", SqliteType.Integer);

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var rec = entry.Record;
            var sig = entry.Signature;

            pId.Value = rec.ConversationId;
            pTitle.Value = rec.Title;
            pWp.Value = rec.WorkspacePath;
            pWn.Value = rec.WorkspaceName;
            pProd.Value = rec.SourceProduct;
            pLastMod.Value = rec.LastModifiedAt.UtcTicks;
            pMl.Value = sig.MainLength;
            pMt.Value = sig.MainTicks;
            pWl.Value = sig.WalLength;
            pWt.Value = sig.WalTicks;

            if (rec.LatestContextBreakdown is { } bd)
            {
                pBdEst.Value = bd.EstimatedContextTokens;
                pBdMax.Value = bd.MaxContextTokens;
                pBdAssist.Value = bd.AssistantTokens;
                pBdTool.Value = bd.ToolResultsTokens;
                pBdUser.Value = bd.UserInputTokens;
                pBdSub.Value = bd.SubagentTokens;
                pBdCkpt.Value = bd.CheckpointTokens;
                pBdSysPrompt.Value = bd.SystemPromptTokens;
                pBdSysTools.Value = bd.SystemToolsTokens;
                pBdMcp.Value = bd.McpToolsTokens;
                pBdSkills.Value = bd.SkillsTokens;
                pBdRules.Value = bd.UserRulesTokens;
            }
            else
            {
                pBdEst.Value = DBNull.Value;
                pBdMax.Value = DBNull.Value;
                pBdAssist.Value = DBNull.Value;
                pBdTool.Value = DBNull.Value;
                pBdUser.Value = DBNull.Value;
                pBdSub.Value = DBNull.Value;
                pBdCkpt.Value = DBNull.Value;
                pBdSysPrompt.Value = DBNull.Value;
                pBdSysTools.Value = DBNull.Value;
                pBdMcp.Value = DBNull.Value;
                pBdSkills.Value = DBNull.Value;
                pBdRules.Value = DBNull.Value;
            }

            convCmd.ExecuteNonQuery();

            for (var j = 0; j < rec.Steps.Count; j++)
            {
                var st = rec.Steps[j];
                if (st.StepIndex <= entry.SkipStepsUpToIndex)
                {
                    continue;
                }

                sCid.Value = rec.ConversationId;
                sIdx.Value = st.StepIndex;
                sTidx.Value = st.TurnIndex;
                sCt.Value = st.CreatedAt.UtcTicks;
                sMk.Value = st.ModelKey;
                sMdn.Value = st.ModelDisplayName;
                sSt.Value = st.StepType;
                sSs.Value = st.StepStatus;
                sCmp.Value = st.IsCompactionStep ? 1 : 0;
                sDone.Value = st.IsComplete ? 1 : 0;
                sIn.Value = st.InputTokens;
                sCa.Value = st.CacheReadTokens;
                sOut.Value = st.OutputTokens;
                sTh.Value = st.ThinkingTokens;
                sRes.Value = st.ResponseTokens;
                sEst.Value = st.EstimatedContextTokens;
                sMax.Value = st.MaxContextTokens;
                sDur.Value = st.TotalDurationSec.HasValue ? st.TotalDurationSec.Value : DBNull.Value;
                sTtft.Value = st.TtftSec.HasValue ? st.TtftSec.Value : DBNull.Value;
                sSDur.Value = st.StreamDurationSec.HasValue ? st.StreamDurationSec.Value : DBNull.Value;
                sTps.Value = st.TokPerSec.HasValue ? st.TokPerSec.Value : DBNull.Value;
                sSTps.Value = st.StreamTokPerSec.HasValue ? st.StreamTokPerSec.Value : DBNull.Value;
                sElig.Value = st.SpeedSampleEligible ? 1 : 0;

                stepCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    internal void UpdateTitles(IReadOnlyList<(string ConversationId, string Title)> updates)
    {
        if (updates.Count == 0 || !File.Exists(_dbPath))
        {
            return;
        }

        using var conn = OpenReadWrite();
        EnsureSchema(conn);
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE conversations SET title = $title WHERE conversation_id = $id";
        var pId = cmd.Parameters.Add("$id", SqliteType.Text);
        var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);

        for (var i = 0; i < updates.Count; i++)
        {
            pId.Value = updates[i].ConversationId;
            pTitle.Value = updates[i].Title;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>
    /// 按 UTC 时间窗利用 created_ticks 索引按需加载会话与步骤，避免常驻全量历史数据。
    /// </summary>
    public IReadOnlyList<ConversationUsageRecord> QueryConversationsInWindow(long? startUtcTicks, long? endUtcTicks)
    {
        if (!File.Exists(_dbPath))
        {
            return [];
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "model_steps"))
        {
            return [];
        }

        var stringPool = new Dictionary<string, string>(StringComparer.Ordinal);
        var stepsByConv = new Dictionary<string, List<ModelCallStep>>(StringComparer.OrdinalIgnoreCase);

        using (var stepCmd = conn.CreateCommand())
        {
            stepCmd.CommandText = """
                SELECT conversation_id, step_index, turn_index, created_ticks,
                       model_key, model_display_name, step_type, step_status,
                       is_compaction, is_complete,
                       input_tokens, cache_read_tokens, output_tokens, thinking_tokens, response_tokens,
                       est_ctx_tokens, max_ctx_tokens,
                       total_duration_sec, ttft_sec, stream_duration_sec, tok_per_sec, stream_tok_per_sec,
                       speed_eligible
                FROM model_steps
                WHERE ($start IS NULL OR created_ticks >= $start)
                  AND ($end IS NULL OR created_ticks < $end)
                ORDER BY conversation_id ASC, step_index ASC
                """;
            stepCmd.Parameters.AddWithValue("$start", startUtcTicks.HasValue ? startUtcTicks.Value : DBNull.Value);
            stepCmd.Parameters.AddWithValue("$end", endUtcTicks.HasValue ? endUtcTicks.Value : DBNull.Value);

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

        var records = new List<ConversationUsageRecord>(stepsByConv.Count);
        using (var convCmd = conn.CreateCommand())
        {
            convCmd.CommandText = """
                SELECT conversation_id, title, workspace_path, workspace_name, product_name,
                       last_modified_ticks,
                       bd_est, bd_max, bd_assist, bd_tool, bd_user, bd_sub, bd_ckpt,
                       bd_sys_prompt, bd_sys_tools, bd_mcp, bd_skills, bd_rules
                FROM conversations
                """;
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

    public IReadOnlyList<int> QueryAvailableYears()
    {
        var years = new HashSet<int> { DateTimeOffset.Now.Year };
        if (!File.Exists(_dbPath))
        {
            return [.. years];
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "model_steps"))
        {
            return [.. years];
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT created_ticks FROM model_steps";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var y = new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero).ToLocalTime().Year;
            if (y is >= 2020 and <= 2100)
            {
                years.Add(y);
            }
        }

        var list = new List<int>(years);
        list.Sort(static (a, b) => b.CompareTo(a));
        return list;
    }

    public IReadOnlyList<MonthlyUsageBucket> QueryMonthlySeries(int year)
    {
        var yearStartLocal = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var yearEndLocal = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var startTicks = new DateTimeOffset(yearStartLocal, TimeZoneInfo.Local.GetUtcOffset(yearStartLocal)).UtcTicks;
        var endTicks = new DateTimeOffset(yearEndLocal, TimeZoneInfo.Local.GetUtcOffset(yearEndLocal)).UtcTicks;

        var conversations = QueryConversationsInWindow(startTicks, endTicks);
        return UsageAggregator.BuildMonthlySeries(conversations, year);
    }

    /// <summary>
    /// 直接 SQL 聚合出左侧会话摘要列表（零 ModelCallStep 列表内存常驻）。
    /// </summary>
    public IReadOnlyList<ConversationLedgerHeader> QueryConversationHeaders(long? windowStartUtcTicks, string? keyword)
    {
        if (!File.Exists(_dbPath))
        {
            return [];
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "conversations"))
        {
            return [];
        }

        var kw = string.IsNullOrWhiteSpace(keyword) ? null : $"%{keyword.Trim()}%";

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.conversation_id,
                   c.title,
                   c.workspace_path,
                   c.workspace_name,
                   c.last_modified_ticks,
                   COUNT(s.step_index) AS call_count,
                   COALESCE(SUM(s.input_tokens), 0),
                   COALESCE(SUM(s.cache_read_tokens), 0),
                   COALESCE(SUM(s.output_tokens), 0),
                   COALESCE(SUM(s.thinking_tokens), 0),
                   COALESCE(SUM(s.response_tokens), 0),
                   COALESCE(MAX(s.est_ctx_tokens), 0),
                   SUM(CASE WHEN s.speed_eligible = 1 AND s.total_duration_sec > 0 THEN s.output_tokens ELSE 0 END),
                   SUM(CASE WHEN s.speed_eligible = 1 AND s.total_duration_sec > 0 THEN s.total_duration_sec ELSE 0.0 END),
                   SUM(CASE WHEN s.is_compaction = 0 AND s.is_complete = 1 AND s.total_duration_sec IS NOT NULL AND s.ttft_sec >= 0 AND s.ttft_sec <= s.total_duration_sec + 0.01 THEN s.ttft_sec ELSE 0.0 END),
                   SUM(CASE WHEN s.is_compaction = 0 AND s.is_complete = 1 AND s.total_duration_sec IS NOT NULL AND s.ttft_sec >= 0 AND s.ttft_sec <= s.total_duration_sec + 0.01 THEN 1 ELSE 0 END)
            FROM conversations c
            INNER JOIN model_steps s ON s.conversation_id = c.conversation_id
            WHERE ($start IS NULL OR c.last_modified_ticks >= $start)
              AND ($kw IS NULL
                   OR c.title LIKE $kw
                   OR c.workspace_name LIKE $kw
                   OR EXISTS (
                       SELECT 1 FROM model_steps ms
                       WHERE ms.conversation_id = c.conversation_id
                         AND ms.model_display_name LIKE $kw
                   ))
            GROUP BY c.conversation_id
            ORDER BY c.last_modified_ticks DESC
            """;
        cmd.Parameters.AddWithValue("$start", windowStartUtcTicks.HasValue ? windowStartUtcTicks.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$kw", kw is not null ? kw : DBNull.Value);

        var result = new List<ConversationLedgerHeader>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var speedTokens = reader.GetInt64(12);
            var speedSec = reader.GetDouble(13);
            var ttftSum = reader.GetDouble(14);
            var ttftCount = reader.GetInt32(15);

            result.Add(new ConversationLedgerHeader(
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
                speedSec > 0 ? speedTokens / speedSec : null,
                ttftCount > 0 ? ttftSum / ttftCount : null));
        }

        return result;
    }

    public ConversationLedgerHeader? QueryConversationHeaderById(string conversationId)
    {
        if (!File.Exists(_dbPath))
        {
            return null;
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "conversations"))
        {
            return null;
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.conversation_id,
                   c.title,
                   c.workspace_path,
                   c.workspace_name,
                   c.last_modified_ticks,
                   COUNT(s.step_index),
                   COALESCE(SUM(s.input_tokens), 0),
                   COALESCE(SUM(s.cache_read_tokens), 0),
                   COALESCE(SUM(s.output_tokens), 0),
                   COALESCE(SUM(s.thinking_tokens), 0),
                   COALESCE(SUM(s.response_tokens), 0),
                   COALESCE(MAX(s.est_ctx_tokens), 0),
                   SUM(CASE WHEN s.speed_eligible = 1 AND s.total_duration_sec > 0 THEN s.output_tokens ELSE 0 END),
                   SUM(CASE WHEN s.speed_eligible = 1 AND s.total_duration_sec > 0 THEN s.total_duration_sec ELSE 0.0 END),
                   SUM(CASE WHEN s.is_compaction = 0 AND s.is_complete = 1 AND s.total_duration_sec IS NOT NULL AND s.ttft_sec >= 0 AND s.ttft_sec <= s.total_duration_sec + 0.01 THEN s.ttft_sec ELSE 0.0 END),
                   SUM(CASE WHEN s.is_compaction = 0 AND s.is_complete = 1 AND s.total_duration_sec IS NOT NULL AND s.ttft_sec >= 0 AND s.ttft_sec <= s.total_duration_sec + 0.01 THEN 1 ELSE 0 END)
            FROM conversations c
            INNER JOIN model_steps s ON s.conversation_id = c.conversation_id
            WHERE c.conversation_id = $id
            GROUP BY c.conversation_id
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$id", conversationId);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var speedTokens = reader.GetInt64(12);
        var speedSec = reader.GetDouble(13);
        var ttftSum = reader.GetDouble(14);
        var ttftCount = reader.GetInt32(15);

        return new ConversationLedgerHeader(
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
            speedSec > 0 ? speedTokens / speedSec : null,
            ttftCount > 0 ? ttftSum / ttftCount : null);
    }

    public IReadOnlyList<ModelCallStep> QueryStepsInWindow(long? startUtcTicks, string? keyword)
    {
        if (!File.Exists(_dbPath))
        {
            return [];
        }

        using var conn = OpenReadOnly();
        if (!TableExists(conn, "model_steps"))
        {
            return [];
        }

        var kw = string.IsNullOrWhiteSpace(keyword) ? null : $"%{keyword.Trim()}%";
        var stringPool = new Dictionary<string, string>(StringComparer.Ordinal);
        var steps = new List<ModelCallStep>();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.conversation_id, s.step_index, s.turn_index, s.created_ticks,
                   s.model_key, s.model_display_name, s.step_type, s.step_status,
                   s.is_compaction, s.is_complete,
                   s.input_tokens, s.cache_read_tokens, s.output_tokens, s.thinking_tokens, s.response_tokens,
                   s.est_ctx_tokens, s.max_ctx_tokens,
                   s.total_duration_sec, s.ttft_sec, s.stream_duration_sec, s.tok_per_sec, s.stream_tok_per_sec,
                   s.speed_eligible
            FROM model_steps s
            INNER JOIN conversations c ON c.conversation_id = s.conversation_id
            WHERE ($start IS NULL OR s.created_ticks >= $start)
              AND ($kw IS NULL
                   OR c.title LIKE $kw
                   OR c.workspace_name LIKE $kw
                   OR s.model_display_name LIKE $kw)
            ORDER BY s.created_ticks ASC, s.step_index ASC
            """;
        cmd.Parameters.AddWithValue("$start", startUtcTicks.HasValue ? startUtcTicks.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$kw", kw is not null ? kw : DBNull.Value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var convId = Intern(stringPool, reader.GetString(0));
            steps.Add(ReadStep(reader, convId, stringPool));
        }

        return steps;
    }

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

    private SqliteConnection OpenReadOnly()
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    private SqliteConnection OpenReadWrite()
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    private static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private void EnsureSchema(SqliteConnection conn)
    {
        if (_schemaReady)
        {
            return;
        }

        lock (_schemaLock)
        {
            if (_schemaReady)
            {
                return;
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS conversations (
                    conversation_id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    workspace_path TEXT NOT NULL,
                    workspace_name TEXT NOT NULL,
                    product_name TEXT NOT NULL,
                    last_modified_ticks INTEGER NOT NULL,
                    source_main_len INTEGER NOT NULL,
                    source_main_ticks INTEGER NOT NULL,
                    source_wal_len INTEGER NOT NULL,
                    source_wal_ticks INTEGER NOT NULL,
                    bd_est INTEGER,
                    bd_max INTEGER,
                    bd_assist INTEGER,
                    bd_tool INTEGER,
                    bd_user INTEGER,
                    bd_sub INTEGER,
                    bd_ckpt INTEGER,
                    bd_sys_prompt INTEGER,
                    bd_sys_tools INTEGER,
                    bd_mcp INTEGER,
                    bd_skills INTEGER,
                    bd_rules INTEGER
                );

                CREATE TABLE IF NOT EXISTS model_steps (
                    conversation_id TEXT NOT NULL,
                    step_index INTEGER NOT NULL,
                    turn_index INTEGER NOT NULL,
                    created_ticks INTEGER NOT NULL,
                    model_key TEXT NOT NULL,
                    model_display_name TEXT NOT NULL,
                    step_type TEXT NOT NULL,
                    step_status TEXT NOT NULL,
                    is_compaction INTEGER NOT NULL,
                    is_complete INTEGER NOT NULL,
                    input_tokens INTEGER NOT NULL,
                    cache_read_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL,
                    thinking_tokens INTEGER NOT NULL,
                    response_tokens INTEGER NOT NULL,
                    est_ctx_tokens INTEGER NOT NULL,
                    max_ctx_tokens INTEGER NOT NULL,
                    total_duration_sec REAL,
                    ttft_sec REAL,
                    stream_duration_sec REAL,
                    tok_per_sec REAL,
                    stream_tok_per_sec REAL,
                    speed_eligible INTEGER NOT NULL,
                    PRIMARY KEY (conversation_id, step_index)
                );

                CREATE INDEX IF NOT EXISTS idx_model_steps_created ON model_steps(created_ticks);
                CREATE INDEX IF NOT EXISTS idx_conversations_last_mod ON conversations(last_modified_ticks DESC);
                """;
            cmd.ExecuteNonQuery();
            _schemaReady = true;
        }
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
