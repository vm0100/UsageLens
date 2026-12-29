using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;

namespace UsageLens.Core.Storage;

/// <summary>
/// 账本 Schema 初始化与版本演进（PRAGMA user_version），与运行时读写彻底解耦。
/// </summary>
internal static class LedgerSchemaMigrator
{
    public const int CurrentVersion = 2;

    public static bool IsReadyForRead(SqliteConnection readOnlyConn) =>
        TableExists(readOnlyConn, "conversations")
        && TableExists(readOnlyConn, "model_steps")
        && GetUserVersion(readOnlyConn) >= CurrentVersion;

    public static void EnsureLatest(SqliteConnection readWriteConn)
    {
        using (var pragmaCmd = readWriteConn.CreateCommand())
        {
            pragmaCmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                """;
            pragmaCmd.ExecuteNonQuery();
        }

        var existingVersion = GetUserVersion(readWriteConn);

        using var tx = readWriteConn.BeginTransaction();
        using (var ddlCmd = readWriteConn.CreateCommand())
        {
            ddlCmd.Transaction = tx;
            ddlCmd.CommandText = """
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
                    bd_rules INTEGER,
                    call_count INTEGER NOT NULL DEFAULT 0,
                    input_tokens INTEGER NOT NULL DEFAULT 0,
                    cache_read_tokens INTEGER NOT NULL DEFAULT 0,
                    output_tokens INTEGER NOT NULL DEFAULT 0,
                    thinking_tokens INTEGER NOT NULL DEFAULT 0,
                    response_tokens INTEGER NOT NULL DEFAULT 0,
                    peak_ctx_tokens INTEGER NOT NULL DEFAULT 0,
                    avg_tok_per_sec REAL,
                    avg_ttft_sec REAL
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

                DROP INDEX IF EXISTS idx_model_steps_created;
                CREATE INDEX IF NOT EXISTS idx_model_steps_created_step ON model_steps(created_ticks, step_index);
                CREATE INDEX IF NOT EXISTS idx_conversations_last_mod ON conversations(last_modified_ticks DESC);
                """;
            ddlCmd.ExecuteNonQuery();
        }

        if (existingVersion < CurrentVersion)
        {
            EnsureConversationSummaryColumns(readWriteConn, tx);
            BackfillV2Metrics(readWriteConn, tx);

            using var verCmd = readWriteConn.CreateCommand();
            verCmd.Transaction = tx;
            verCmd.CommandText = $"PRAGMA user_version = {CurrentVersion};";
            verCmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public static bool HasCoreTables(SqliteConnection conn) =>
        TableExists(conn, "conversations") && TableExists(conn, "model_steps");

    private static void EnsureConversationSummaryColumns(SqliteConnection conn, SqliteTransaction tx)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.Transaction = tx;
            infoCmd.CommandText = "PRAGMA table_info(conversations)";
            using var reader = infoCmd.ExecuteReader();
            while (reader.Read())
            {
                existingCols.Add(reader.GetString(1));
            }
        }

        (string Name, string Definition)[] columns =
        [
            ("call_count", "INTEGER NOT NULL DEFAULT 0"),
            ("input_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("cache_read_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("output_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("thinking_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("response_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("peak_ctx_tokens", "INTEGER NOT NULL DEFAULT 0"),
            ("avg_tok_per_sec", "REAL"),
            ("avg_ttft_sec", "REAL")
        ];

        for (var i = 0; i < columns.Length; i++)
        {
            var (name, def) = columns[i];
            if (existingCols.Contains(name))
            {
                continue;
            }

            using var alterCmd = conn.CreateCommand();
            alterCmd.Transaction = tx;
            alterCmd.CommandText = $"ALTER TABLE conversations ADD COLUMN {name} {def}";
            alterCmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// 一次性将旧库 model_steps 的 tok_per_sec/speed_eligible 统一为纯解码口径，并回填 conversations 预聚合列。
    /// </summary>
    private static void BackfillV2Metrics(SqliteConnection conn, SqliteTransaction tx)
    {
        var stepFixes = new List<(string ConvId, int StepIndex, double? TokPerSec, int Eligible)>();
        var convAccs = new Dictionary<string, ConversationBackfillAcc>(StringComparer.OrdinalIgnoreCase);

        using (var readCmd = conn.CreateCommand())
        {
            readCmd.Transaction = tx;
            readCmd.CommandText = """
                SELECT conversation_id, step_index, is_compaction, is_complete,
                       input_tokens, cache_read_tokens, output_tokens, thinking_tokens, response_tokens,
                       est_ctx_tokens, total_duration_sec, ttft_sec, tok_per_sec, speed_eligible
                FROM model_steps
                """;
            using var reader = readCmd.ExecuteReader();
            while (reader.Read())
            {
                var convId = reader.GetString(0);
                var stepIndex = reader.GetInt32(1);
                var isCompaction = reader.GetInt32(2) != 0;
                var isComplete = reader.GetInt32(3) != 0;
                var inTok = reader.GetInt64(4);
                var caTok = reader.GetInt64(5);
                var outTok = reader.GetInt64(6);
                var thTok = reader.GetInt64(7);
                var resTok = reader.GetInt64(8);
                var estCtx = reader.GetInt64(9);
                var totalDur = reader.IsDBNull(10) ? (double?)null : reader.GetDouble(10);
                var ttft = reader.IsDBNull(11) ? (double?)null : reader.GetDouble(11);
                var oldTps = reader.IsDBNull(12) ? (double?)null : reader.GetDouble(12);
                var oldElig = reader.GetInt32(13);

                var newTps = UsageAggregator.ComputeDecodeTokPerSec(isCompaction, isComplete, outTok, totalDur, ttft);
                var newElig = newTps.HasValue ? 1 : 0;

                if (oldElig != newElig
                    || oldTps.HasValue != newTps.HasValue
                    || (oldTps.HasValue && newTps.HasValue && Math.Abs(oldTps.Value - newTps.Value) > 1e-6))
                {
                    stepFixes.Add((convId, stepIndex, newTps, newElig));
                }

                if (!convAccs.TryGetValue(convId, out var acc))
                {
                    acc = new ConversationBackfillAcc();
                    convAccs[convId] = acc;
                }

                acc.CallCount++;
                acc.InputTokens += inTok;
                acc.CacheReadTokens += caTok;
                acc.OutputTokens += outTok;
                acc.ThinkingTokens += thTok;
                acc.ResponseTokens += resTok;
                if (estCtx > acc.PeakContextTokens) acc.PeakContextTokens = estCtx;
                if (newTps.HasValue) (acc.Speeds ??= []).Add(newTps.Value);
                if (UsageAggregator.IsValidTtftSample(isCompaction, isComplete, totalDur, ttft))
                {
                    acc.TtftSum += ttft!.Value;
                    acc.TtftCount++;
                }
            }
        }

        if (stepFixes.Count > 0)
        {
            using var fixCmd = conn.CreateCommand();
            fixCmd.Transaction = tx;
            fixCmd.CommandText = "UPDATE model_steps SET tok_per_sec = $tps, speed_eligible = $elig WHERE conversation_id = $cid AND step_index = $sidx";
            var pTps = fixCmd.Parameters.Add("$tps", SqliteType.Real);
            var pElig = fixCmd.Parameters.Add("$elig", SqliteType.Integer);
            var pCid = fixCmd.Parameters.Add("$cid", SqliteType.Text);
            var pSidx = fixCmd.Parameters.Add("$sidx", SqliteType.Integer);

            for (var i = 0; i < stepFixes.Count; i++)
            {
                var (cid, sidx, tps, elig) = stepFixes[i];
                pTps.Value = tps.HasValue ? tps.Value : DBNull.Value;
                pElig.Value = elig;
                pCid.Value = cid;
                pSidx.Value = sidx;
                fixCmd.ExecuteNonQuery();
            }
        }

        if (convAccs.Count > 0)
        {
            using var updConv = conn.CreateCommand();
            updConv.Transaction = tx;
            updConv.CommandText = """
                UPDATE conversations
                SET call_count = $calls,
                    input_tokens = $inTok,
                    cache_read_tokens = $caTok,
                    output_tokens = $outTok,
                    thinking_tokens = $thTok,
                    response_tokens = $resTok,
                    peak_ctx_tokens = $peakCtx,
                    avg_tok_per_sec = $avgTps,
                    avg_ttft_sec = $avgTtft
                WHERE conversation_id = $cid
                """;
            var pCalls = updConv.Parameters.Add("$calls", SqliteType.Integer);
            var pIn = updConv.Parameters.Add("$inTok", SqliteType.Integer);
            var pCa = updConv.Parameters.Add("$caTok", SqliteType.Integer);
            var pOut = updConv.Parameters.Add("$outTok", SqliteType.Integer);
            var pTh = updConv.Parameters.Add("$thTok", SqliteType.Integer);
            var pRes = updConv.Parameters.Add("$resTok", SqliteType.Integer);
            var pPeak = updConv.Parameters.Add("$peakCtx", SqliteType.Integer);
            var pTps = updConv.Parameters.Add("$avgTps", SqliteType.Real);
            var pTtft = updConv.Parameters.Add("$avgTtft", SqliteType.Real);
            var pCid = updConv.Parameters.Add("$cid", SqliteType.Text);

            foreach (var (cid, acc) in convAccs)
            {
                var med = UsageAggregator.ComputeMedian(acc.Speeds);
                var avgTtft = acc.TtftCount > 0 ? acc.TtftSum / acc.TtftCount : (double?)null;

                pCalls.Value = acc.CallCount;
                pIn.Value = acc.InputTokens;
                pCa.Value = acc.CacheReadTokens;
                pOut.Value = acc.OutputTokens;
                pTh.Value = acc.ThinkingTokens;
                pRes.Value = acc.ResponseTokens;
                pPeak.Value = acc.PeakContextTokens;
                pTps.Value = med.HasValue ? med.Value : DBNull.Value;
                pTtft.Value = avgTtft.HasValue ? avgTtft.Value : DBNull.Value;
                pCid.Value = cid;
                updConv.ExecuteNonQuery();
            }
        }
    }

    private static int GetUserVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private sealed class ConversationBackfillAcc
    {
        public int CallCount;
        public long InputTokens;
        public long CacheReadTokens;
        public long OutputTokens;
        public long ThinkingTokens;
        public long ResponseTokens;
        public long PeakContextTokens;
        public List<double>? Speeds;
        public double TtftSum;
        public int TtftCount;
    }
}
