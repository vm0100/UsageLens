using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;
using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

/// <summary>
/// UsageLens 独立计量账本（~/Library/Application Support/UsageLens/ledger.db）。
/// 本文件负责连接管理、写侧增量 upsert 与公共行映射；只读查询位于 UsageLedgerStore.Queries.cs，
/// 建表与版本迁移位于 LedgerSchemaMigrator.cs。
/// </summary>
public sealed partial class UsageLedgerStore
{
    private readonly string _dbPath;
    private readonly string _readOnlyConnectionString;
    private readonly string _readWriteConnectionString;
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
        _readOnlyConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();
        _readWriteConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString();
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
        if (!EnsureReadableSchema())
        {
            return map;
        }

        using var conn = OpenReadOnly();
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
        EnsureWritableSchema(conn);
        using var tx = conn.BeginTransaction();

        using var convCmd = conn.CreateCommand();
        convCmd.Transaction = tx;
        convCmd.CommandText = """
            INSERT INTO conversations (
                conversation_id, title, workspace_path, workspace_name, product_name,
                last_modified_ticks,
                source_main_len, source_main_ticks, source_wal_len, source_wal_ticks,
                bd_est, bd_max, bd_assist, bd_tool, bd_user, bd_sub, bd_ckpt,
                bd_sys_prompt, bd_sys_tools, bd_mcp, bd_skills, bd_rules,
                call_count, input_tokens, cache_read_tokens, output_tokens,
                thinking_tokens, response_tokens, peak_ctx_tokens,
                avg_tok_per_sec, avg_ttft_sec
            ) VALUES (
                $id, $title, $wp, $wn, $prod,
                $lastMod,
                $ml, $mt, $wl, $wt,
                $bdEst, $bdMax, $bdAssist, $bdTool, $bdUser, $bdSub, $bdCkpt,
                $bdSysPrompt, $bdSysTools, $bdMcp, $bdSkills, $bdRules,
                $calls, $inTok, $caTok, $outTok,
                $thTok, $resTok, $peakCtx,
                $avgTps, $avgTtft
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
                bd_rules = COALESCE(excluded.bd_rules, conversations.bd_rules),
                call_count = excluded.call_count,
                input_tokens = excluded.input_tokens,
                cache_read_tokens = excluded.cache_read_tokens,
                output_tokens = excluded.output_tokens,
                thinking_tokens = excluded.thinking_tokens,
                response_tokens = excluded.response_tokens,
                peak_ctx_tokens = excluded.peak_ctx_tokens,
                avg_tok_per_sec = excluded.avg_tok_per_sec,
                avg_ttft_sec = excluded.avg_ttft_sec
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
        var pCalls = convCmd.Parameters.Add("$calls", SqliteType.Integer);
        var pInTok = convCmd.Parameters.Add("$inTok", SqliteType.Integer);
        var pCaTok = convCmd.Parameters.Add("$caTok", SqliteType.Integer);
        var pOutTok = convCmd.Parameters.Add("$outTok", SqliteType.Integer);
        var pThTok = convCmd.Parameters.Add("$thTok", SqliteType.Integer);
        var pResTok = convCmd.Parameters.Add("$resTok", SqliteType.Integer);
        var pPeakCtx = convCmd.Parameters.Add("$peakCtx", SqliteType.Integer);
        var pAvgTps = convCmd.Parameters.Add("$avgTps", SqliteType.Real);
        var pAvgTtft = convCmd.Parameters.Add("$avgTtft", SqliteType.Real);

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

        List<double>? speedScratch = null;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var rec = entry.Record;
            var sig = entry.Signature;
            var bd = rec.LatestContextBreakdown;
            var summary = SummarizeConversationSteps(rec.Steps, ref speedScratch);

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

            pBdEst.Value = DbValue(bd?.EstimatedContextTokens);
            pBdMax.Value = DbValue(bd?.MaxContextTokens);
            pBdAssist.Value = DbValue(bd?.AssistantTokens);
            pBdTool.Value = DbValue(bd?.ToolResultsTokens);
            pBdUser.Value = DbValue(bd?.UserInputTokens);
            pBdSub.Value = DbValue(bd?.SubagentTokens);
            pBdCkpt.Value = DbValue(bd?.CheckpointTokens);
            pBdSysPrompt.Value = DbValue(bd?.SystemPromptTokens);
            pBdSysTools.Value = DbValue(bd?.SystemToolsTokens);
            pBdMcp.Value = DbValue(bd?.McpToolsTokens);
            pBdSkills.Value = DbValue(bd?.SkillsTokens);
            pBdRules.Value = DbValue(bd?.UserRulesTokens);

            pCalls.Value = summary.CallCount;
            pInTok.Value = summary.InputTokens;
            pCaTok.Value = summary.CacheReadTokens;
            pOutTok.Value = summary.OutputTokens;
            pThTok.Value = summary.ThinkingTokens;
            pResTok.Value = summary.ResponseTokens;
            pPeakCtx.Value = summary.PeakContextTokens;
            pAvgTps.Value = DbValue(summary.AvgTokPerSec);
            pAvgTtft.Value = DbValue(summary.AvgTtftSec);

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
                sDur.Value = DbValue(st.TotalDurationSec);
                sTtft.Value = DbValue(st.TtftSec);
                sSDur.Value = DbValue(st.StreamDurationSec);
                sTps.Value = DbValue(st.TokPerSec);
                sSTps.Value = DbValue(st.StreamTokPerSec);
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
        EnsureWritableSchema(conn);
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

    private SqliteConnection OpenReadOnly()
    {
        var conn = new SqliteConnection(_readOnlyConnectionString);
        conn.Open();
        return conn;
    }

    private SqliteConnection OpenReadWrite()
    {
        var conn = new SqliteConnection(_readWriteConnectionString);
        conn.Open();
        return conn;
    }

    private bool EnsureReadableSchema()
    {
        if (_schemaReady)
        {
            return true;
        }

        if (!File.Exists(_dbPath))
        {
            return false;
        }

        lock (_schemaLock)
        {
            if (_schemaReady)
            {
                return true;
            }

            using (var roConn = OpenReadOnly())
            {
                if (!LedgerSchemaMigrator.HasCoreTables(roConn))
                {
                    return false;
                }

                if (LedgerSchemaMigrator.IsReadyForRead(roConn))
                {
                    _schemaReady = true;
                    return true;
                }
            }

            using var rwConn = OpenReadWrite();
            LedgerSchemaMigrator.EnsureLatest(rwConn);
            _schemaReady = true;
            return true;
        }
    }

    private void EnsureWritableSchema(SqliteConnection conn)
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

            LedgerSchemaMigrator.EnsureLatest(conn);
            _schemaReady = true;
        }
    }

    private static object DbValue(long? value) => value.HasValue ? value.Value : DBNull.Value;
    private static object DbValue(double? value) => value.HasValue ? value.Value : DBNull.Value;

    private static ConversationSummaryStats SummarizeConversationSteps(
        IReadOnlyList<ModelCallStep> steps,
        ref List<double>? speedScratch)
    {
        speedScratch?.Clear();
        long input = 0, cache = 0, output = 0, thinking = 0, response = 0, peakCtx = 0;
        double ttftSum = 0;
        var ttftCount = 0;

        for (var i = 0; i < steps.Count; i++)
        {
            var st = steps[i];
            input += st.InputTokens;
            cache += st.CacheReadTokens;
            output += st.OutputTokens;
            thinking += st.ThinkingTokens;
            response += st.ResponseTokens;
            if (st.EstimatedContextTokens > peakCtx) peakCtx = st.EstimatedContextTokens;
            if (st.SpeedSampleEligible && st.TokPerSec is > 0) (speedScratch ??= []).Add(st.TokPerSec.Value);
            if (UsageAggregator.IsValidTtftSample(st))
            {
                ttftSum += st.TtftSec!.Value;
                ttftCount++;
            }
        }

        return new ConversationSummaryStats(
            steps.Count,
            input,
            cache,
            output,
            thinking,
            response,
            peakCtx,
            UsageAggregator.ComputeMedian(speedScratch),
            ttftCount > 0 ? ttftSum / ttftCount : null);
    }

    private readonly record struct ConversationSummaryStats(
        int CallCount,
        long InputTokens,
        long CacheReadTokens,
        long OutputTokens,
        long ThinkingTokens,
        long ResponseTokens,
        long PeakContextTokens,
        double? AvgTokPerSec,
        double? AvgTtftSec);
}
