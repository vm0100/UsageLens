using System.Diagnostics;
using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;
using UsageLens.Core.Protobuf;
using UsageLens.Core.Services;
using UsageLens.Core.Storage;
using Xunit;

namespace UsageLens.Tests;

public sealed class UsageLensCoreTests(ITestOutputHelper output)
{
    [Fact]
    public void ProtoWireReader_DecodesTimestampAndDuration()
    {
        var tsBytes = new List<byte> { 0x08 };
        WriteVarint(tsBytes, 1_700_000_000UL);
        tsBytes.Add(0x10);
        WriteVarint(tsBytes, 500_000_000UL);

        Assert.True(ProtoWireReader.TryDecodeTimestampNanos(tsBytes.ToArray(), out var nanos, out var utc));
        Assert.Equal(1_700_000_000_500_000_000L, nanos);
        Assert.Equal(1_700_000_000_500L, utc.ToUnixTimeMilliseconds());

        var durBytes = new List<byte> { 0x08, 0x01, 0x10 };
        WriteVarint(durBytes, 250_000_000UL);

        var sec = ProtoWireReader.DecodeDurationSeconds(durBytes.ToArray());
        Assert.NotNull(sec);
        Assert.Equal(1.25, sec.Value, 6);
    }

    [Fact]
    public void UsageAggregator_ComputesWeightedSpeedCacheHitAndExcludesCompaction()
    {
        var now = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.FromHours(8));
        var steps = new[]
        {
            new ModelCallStep(
                "c1", 1, 1, now.AddMinutes(-10), "MODEL_GOOGLE_GEMINI_2_5_PRO", "Gemini 2.5 Pro",
                "模型回复", "DONE", false, true,
                1000, 9000, 200, 50, 150, 10000, 256000,
                2.0, 0.8, 1.2, 100.0, 166.7, true),
            new ModelCallStep(
                "c1", 2, 1, now.AddMinutes(-5), "MODEL_GOOGLE_GEMINI_2_5_PRO", "Gemini 2.5 Pro",
                "上下文压缩", "DONE", true, true,
                500, 500, 300, 0, 300, 1000, 256000,
                1.0, 0.4, 0.6, 300.0, 500.0, false),
            new ModelCallStep(
                "c1", 3, 2, now.AddMinutes(-1), "MODEL_GOOGLE_GEMINI_2_5_PRO", "Gemini 2.5 Pro",
                "模型回复", "DONE", false, true,
                500, 1500, 400, 100, 300, 2000, 256000,
                4.0, 1.2, 2.8, 100.0, 142.9, true),
        };

        var conv = new ConversationUsageRecord("c1", "测试会话", "/tmp/demo", "demo", "antigravity", now, steps);
        var snapshot = UsageAggregator.BuildSnapshot([conv], UsageTimeRange.Today, now);

        Assert.Equal(2000, snapshot.Summary.InputTokens);
        Assert.Equal(11000, snapshot.Summary.CacheReadTokens);
        Assert.Equal(900, snapshot.Summary.OutputTokens);
        Assert.NotNull(snapshot.Summary.CacheHitPercent);
        Assert.InRange(snapshot.Summary.CacheHitPercent!.Value, 84.6, 84.7);

        Assert.Equal(2, snapshot.Summary.SpeedSampleCount);
        // 2 个有效纯解码样本：200/(2.0-0.8)=166.6667、400/(4.0-1.2)=142.8571，中位数为 154.7619
        Assert.Equal((200.0 / 1.2 + 400.0 / 2.8) / 2.0, snapshot.Summary.AvgTokPerSec!.Value, 4);

        // 中位数对多个极端高/低毛刺免疫，且自动剔除短窗憋包突发
        var medianSteps = new[]
        {
            new ModelCallStep(
                "c2", 1, 1, now.AddMinutes(-6), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 40, 0, 40, 1000, 256000, 3.0, 1.0, 2.0, 20.0, 20.0, true),      // decode = 20 tok/s (low outlier)
            new ModelCallStep(
                "c2", 2, 1, now.AddMinutes(-5), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 360, 0, 360, 1000, 256000, 3.0, 1.0, 2.0, 180.0, 180.0, true),  // decode = 180 tok/s
            new ModelCallStep(
                "c2", 3, 1, now.AddMinutes(-4), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 400, 0, 400, 1000, 256000, 3.0, 1.0, 2.0, 200.0, 200.0, true),  // decode = 200 tok/s (median)
            new ModelCallStep(
                "c2", 4, 1, now.AddMinutes(-3), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 3000, 0, 3000, 1000, 256000, 3.0, 1.0, 2.0, 1500.0, 1500.0, true), // decode = 1500 tok/s (high outlier #1)
            new ModelCallStep(
                "c2", 5, 1, now.AddMinutes(-2), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 6000, 0, 6000, 1000, 256000, 3.0, 1.0, 2.0, 3000.0, 3000.0, true), // decode = 3000 tok/s (high outlier #2)
            new ModelCallStep(
                "c2", 6, 1, now.AddMinutes(-1), "M", "M", "模型回复", "DONE", false, true,
                100, 900, 400, 0, 400, 1000, 256000, 8.25, 8.0, 0.25, 1600.0, 1600.0, true), // 憋包突发: w=0.25s < 1s 且 ttft=8s > 4*0.25s (filtered)
        };
        var medianSnap = UsageAggregator.BuildSnapshot(
            [new ConversationUsageRecord("c2", "中位数测试", "/tmp/demo", "demo", "antigravity", now, medianSteps)],
            UsageTimeRange.Today,
            now);
        Assert.Equal(5, medianSnap.Summary.SpeedSampleCount);
        Assert.Equal(200.0, medianSnap.Summary.AvgTokPerSec!.Value, 4);

        Assert.Equal(2, snapshot.Summary.TtftSampleCount);
        Assert.Equal(1.0, snapshot.Summary.AvgTtftSec!.Value, 4);

        Assert.Equal(3, snapshot.ContextStats.SampleStepCount);
        Assert.Equal(10000, snapshot.ContextStats.PeakContextTokens);
        Assert.Equal(1, snapshot.ContextStats.CompactionCount);

        var monthly = UsageAggregator.BuildMonthlySeries([conv], 2026);
        Assert.Equal(12, monthly.Count);
        var dec = monthly[11];
        Assert.Equal(3, dec.CallCount);
        Assert.Single(dec.TopModels);
        Assert.Equal("Gemini 2.5 Pro", dec.TopModels[0].DisplayName);

        Assert.Single(snapshot.ModelCongestion);
        Assert.Equal(24, snapshot.ModelCongestion[0].Hourly.Count);

        var fit = StepRegressionMath.Compute([0, 1, 2, 3, 4, 5], [10, 20, 30, 40, 50, 60]);
        Assert.Equal(1.0, fit.R, 4);
        Assert.Equal(1.0, fit.R2, 4);
        Assert.NotEmpty(fit.Grid);

        var weekSnap = UsageAggregator.BuildSnapshot([conv], UsageTimeRange.ThisWeek, now);
        var monthSnap = UsageAggregator.BuildSnapshot([conv], UsageTimeRange.ThisMonth, now);
        Assert.Equal(3, weekSnap.Summary.CallCount);
        Assert.Equal(3, monthSnap.Summary.CallCount);

        var pickedDay = UsageAggregator.BuildSnapshotForDate([conv], new DateOnly(2026, 12, 25), now);
        var otherDay = UsageAggregator.BuildSnapshotForDate([conv], new DateOnly(2026, 12, 24), now);
        Assert.Equal(3, pickedDay.Summary.CallCount);
        Assert.Equal(0, otherDay.Summary.CallCount);
        Assert.Equal(24, otherDay.Trend.Count);

        // 2 个有效 TTFT (0.8s, 1.2s) 偶数中位数应精确为 1.0s
        Assert.Equal(1.0, snapshot.ModelCongestion[0].BaselineTtftSec!.Value, 6);
    }

    [Fact]
    public void StepRegressionMath_HandlesTenThousandSamplesFastAndAccurately()
    {
        const int n = 10_000;
        var xs = new double[n];
        var ys = new double[n];
        for (var i = 0; i < n; i++)
        {
            xs[i] = i + 1;
            ys[i] = 50.0 + 0.01 * xs[i];
        }

        var sw = Stopwatch.StartNew();
        var fit = StepRegressionMath.Compute(xs, ys);
        sw.Stop();

        output.WriteLine($"LOESS 10,000 samples elapsed: {sw.ElapsedMilliseconds} ms");
        Assert.Equal(1.0, fit.R, 6);
        Assert.Equal(1.0, fit.R2, 6);
        Assert.Equal(48, fit.Grid.Count);
        Assert.InRange(fit.Grid[0].Fit, 49.9, 50.1);
        Assert.InRange(fit.Grid[^1].Fit, 149.9, 150.1);
        Assert.True(sw.ElapsedMilliseconds < 200, $"Expected <200ms, got {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Formatters_FormatChineseWanAndYiUnits()
    {
        Assert.Equal("4,280", UsageFormatters.FormatTokens(4_280));
        Assert.Equal("16.85 万", UsageFormatters.FormatTokens(168_500));
        Assert.Equal("1,685.1 万", UsageFormatters.FormatTokens(16_850_740));
        Assert.Equal("1.28 亿", UsageFormatters.FormatTokens(128_400_000));
        Assert.Equal("94.5%", UsageFormatters.FormatPercent(94.52));
        Assert.Equal("850 ms", UsageFormatters.FormatDuration(0.85));
        Assert.Equal("68.4 tok/s", UsageFormatters.FormatSpeed(68.42));
    }

    [Fact]
    public void SyncJobAndLedgerQuery_DecoupledReadWriteAndArchivePreservation()
    {
        var tempLedger = Path.Combine(Path.GetTempPath(), $"usagelens-cqrs-{Guid.NewGuid():N}.db");
        try
        {
            var ledger = new UsageLedgerStore(tempLedger);
            using var syncJob = new AntigravitySyncJob(ledger);
            var changedFirst = syncJob.SyncOnce(TestContext.Current.CancellationToken);

            var allHeaders = ledger.QueryConversationHeaders(null, null);
            if (allHeaders.Count == 0)
            {
                return;
            }

            Assert.True(changedFirst);

            // 二次同步（无文件变动）：零重新解码、零写入
            var swNoop = Stopwatch.StartNew();
            var changedSecond = syncJob.SyncOnce(TestContext.Current.CancellationToken);
            swNoop.Stop();
            Assert.False(changedSecond);
            output.WriteLine($"SYNC_NOOP: {swNoop.ElapsedMilliseconds} ms");

            // 纯读侧查询（直接查 ledger.db）
            using var dataService = new UsageDataService(ledger, syncJob);
            var swQuery = Stopwatch.StartNew();
            var todaySummary = dataService.GetSummary(UsageTimeRange.Today);
            var todaySnapshot = dataService.GetStatistics(UsageTimeRange.Today);
            var allSnapshot = dataService.GetStatistics(UsageTimeRange.All);
            var monthly = dataService.GetMonthlySeries(DateTime.Now.Year);
            var years = dataService.GetAvailableYears();
            swQuery.Stop();

            // 轻量托盘摘要专线与完整快照必须完全一致
            Assert.Equal(todaySnapshot.Summary.ConversationCount, todaySummary.ConversationCount);
            Assert.Equal(todaySnapshot.Summary.CallCount, todaySummary.CallCount);
            Assert.Equal(todaySnapshot.Summary.TotalTokens, todaySummary.TotalTokens);
            Assert.Equal(todaySnapshot.Summary.CacheReadTokens, todaySummary.CacheReadTokens);
            Assert.Equal(todaySnapshot.Summary.SpeedSampleCount, todaySummary.SpeedSampleCount);
            Assert.Equal(todaySnapshot.Summary.AvgTokPerSec.HasValue, todaySummary.AvgTokPerSec.HasValue);
            if (todaySnapshot.Summary.AvgTokPerSec.HasValue)
            {
                Assert.Equal(todaySnapshot.Summary.AvgTokPerSec.Value, todaySummary.AvgTokPerSec!.Value, 9);
            }
            Assert.Equal(todaySnapshot.Summary.AvgTtftSec.HasValue, todaySummary.AvgTtftSec.HasValue);
            if (todaySnapshot.Summary.AvgTtftSec.HasValue)
            {
                Assert.Equal(todaySnapshot.Summary.AvgTtftSec.Value, todaySummary.AvgTtftSec!.Value, 9);
            }
            Assert.Contains(DateTime.Now.Year, years);

            output.WriteLine($"QUERY_TODAY+ALL+MONTHLY: {swQuery.ElapsedMilliseconds} ms");
            output.WriteLine($"TODAY: convs={todaySnapshot.Summary.ConversationCount} calls={todaySnapshot.Summary.CallCount} tok={todaySnapshot.Summary.TotalTokens} hit={todaySnapshot.Summary.CacheHitPercent:F1}%");
            output.WriteLine($"ALL:   convs={allSnapshot.Summary.ConversationCount} calls={allSnapshot.Summary.CallCount} tok={allSnapshot.Summary.TotalTokens}");
            Assert.True(allSnapshot.Summary.CallCount > 0);
            Assert.True(allSnapshot.Summary.TotalTokens > 0);
            Assert.NotEmpty(allSnapshot.ModelRankings);
            Assert.Equal(12, monthly.Count);

            var trace = syncJob.ReadSourceConversationTrace(allHeaders[0], TestContext.Current.CancellationToken);
            Assert.NotNull(trace);
            Assert.NotEmpty(trace!.Turns);
            Assert.Contains(trace.Turns, static t => t.Events.Any(static e => e.HasModelUsage));

            // 模拟源目录被清空：只查 ledger.db 的读侧服务仍完整保留全部统计与会话摘要
            var emptySourceDir = Path.Combine(Path.GetTempPath(), $"usagelens-empty-{Guid.NewGuid():N}");
            Directory.CreateDirectory(emptySourceDir);
            try
            {
                var archivedLedger = new UsageLedgerStore(tempLedger);
                using var archivedSync = new AntigravitySyncJob(archivedLedger, emptySourceDir);
                Assert.False(archivedSync.SyncOnce(TestContext.Current.CancellationToken));

                using var archivedReader = new UsageDataService(archivedLedger, archivedSync);
                var preservedAll = archivedReader.GetStatistics(UsageTimeRange.All);
                var preservedHeaders = archivedReader.QueryConversationHeaders(null, null);
                Assert.Equal(allHeaders.Count, preservedHeaders.Count);
                Assert.Equal(allSnapshot.Summary.CallCount, preservedAll.Summary.CallCount);
                Assert.Equal(allSnapshot.Summary.TotalTokens, preservedAll.Summary.TotalTokens);
                Assert.Equal(allSnapshot.Summary.CacheReadTokens, preservedAll.Summary.CacheReadTokens);
            }
            finally
            {
                Directory.Delete(emptySourceDir, recursive: true);
            }
        }
        finally
        {
            if (File.Exists(tempLedger)) File.Delete(tempLedger);
            if (File.Exists(tempLedger + "-wal")) File.Delete(tempLedger + "-wal");
            if (File.Exists(tempLedger + "-shm")) File.Delete(tempLedger + "-shm");
        }
    }

    [Fact]
    public void BuildSnapshotForDateRange_AggregatesMultiDayAndSingleDayCorrectly()
    {
        var d1 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(8));
        var d2 = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.FromHours(8));
        var d3 = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.FromHours(8));

        static ModelCallStep MakeStep(int idx, DateTimeOffset at, long input, long cache, long output) => new(
            "conv-range", idx, idx, at, "MODEL_TEST", "Test Model", "PLANNER_RESPONSE", "DONE",
            false, true, input, cache, output, 100, output - 100, 10000, 1000000, 3.0, 1.0, 2.0, 80.0, 80.0, true);

        var conv = new ConversationUsageRecord(
            "conv-range", "Range Test", "/ws", "ws", "Antigravity", d3,
            [MakeStep(1, d1, 1000, 9000, 500), MakeStep(2, d2, 2000, 18000, 600), MakeStep(3, d3, 4000, 36000, 700)],
            null);

        // 传入起止反转也应自动归一化并仅统计 [12-20, 12-22]
        var multi = UsageAggregator.BuildSnapshotForDateRange([conv], new DateOnly(2026, 12, 22), new DateOnly(2026, 12, 20));
        Assert.Equal(2, multi.Summary.CallCount);
        Assert.Equal(3000 + 27000 + 1100, multi.Summary.TotalTokens);
        Assert.Equal(3, multi.Trend.Count);
        Assert.Equal("12-20", multi.Trend[0].Label);
        Assert.Equal("12-21", multi.Trend[1].Label);
        Assert.Equal("12-22", multi.Trend[2].Label);

        // 起止为同一天时自动按小时分桶
        var single = UsageAggregator.BuildSnapshotForDateRange([conv], new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 20));
        Assert.Equal(1, single.Summary.CallCount);
        Assert.Equal(24, single.Trend.Count);
        Assert.Equal("00:00", single.Trend[0].Label);
    }

    [Fact]
    public void LedgerStore_MigratesV1SchemaAndBackfillsSummaryAndDecodeSpeed()
    {
        var tempLedger = Path.Combine(Path.GetTempPath(), $"usagelens-v1-mig-{Guid.NewGuid():N}.db");
        try
        {
            var t1 = new DateTimeOffset(2025, 6, 15, 10, 0, 0, TimeSpan.FromHours(8)).UtcTicks;
            var t2 = new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.FromHours(8)).UtcTicks;

            using (var conn = new SqliteConnection($"Data Source={tempLedger};Mode=ReadWriteCreate;Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE conversations (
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
                        bd_est INTEGER, bd_max INTEGER, bd_assist INTEGER, bd_tool INTEGER, bd_user INTEGER,
                        bd_sub INTEGER, bd_ckpt INTEGER, bd_sys_prompt INTEGER, bd_sys_tools INTEGER,
                        bd_mcp INTEGER, bd_skills INTEGER, bd_rules INTEGER
                    );
                    CREATE TABLE model_steps (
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
                    CREATE INDEX idx_model_steps_created ON model_steps(created_ticks);

                    INSERT INTO conversations VALUES (
                        'conv-legacy', 'Legacy Conv', '/ws/app', 'app', 'Antigravity', {t2},
                        100, 1, 0, 0,
                        NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL
                    );
                    INSERT INTO model_steps VALUES
                        ('conv-legacy', 1, 1, {t1}, 'M', 'Model A', 'PLANNER', 'DONE', 0, 1,
                         1000, 9000, 200, 50, 150, 10000, 256000, 2.0, 0.8, 1.2, 50.0, 166.7, 1),
                        ('conv-legacy', 2, 2, {t2}, 'M', 'Model A', 'PLANNER', 'DONE', 0, 1,
                         500, 1500, 400, 0, 400, 12000, 256000, 8.25, 8.0, 0.25, 999.0, 999.0, 1);
                    """;
                cmd.ExecuteNonQuery();
            }

            // 首次纯只读查询应自动触发 v1 -> v2 一次性迁移与回填
            var ledger = new UsageLedgerStore(tempLedger);
            var headers = ledger.QueryConversationHeaders(null, null);
            Assert.Single(headers);
            var h = headers[0];
            Assert.Equal("conv-legacy", h.ConversationId);
            Assert.Equal(2, h.CallCount);
            Assert.Equal(1500, h.InputTokens);
            Assert.Equal(10500, h.CacheReadTokens);
            Assert.Equal(600, h.OutputTokens);
            Assert.Equal(12000, h.PeakContextTokens);
            // step 2 是憋包突发被剔除，仅 step 1 有效：200 / (2.0 - 0.8) = 166.6667
            Assert.NotNull(h.AvgTokPerSec);
            Assert.Equal(200.0 / 1.2, h.AvgTokPerSec!.Value, 4);
            Assert.Equal(4.4, h.AvgTtftSec!.Value, 4);

            // 单会话主键查头与列表一致
            var byId = ledger.QueryConversationHeaderById("conv-legacy");
            Assert.Equal(h, byId);

            // 轻量汇总、流式月度、O(log N) 年份均正确
            var summary = ledger.QuerySummaryInWindow(null, null);
            Assert.Equal(1, summary.ConversationCount);
            Assert.Equal(2, summary.CallCount);
            Assert.Equal(1, summary.SpeedSampleCount);
            Assert.Equal(200.0 / 1.2, summary.AvgTokPerSec!.Value, 4);

            var years = ledger.QueryAvailableYears();
            Assert.Contains(2025, years);
            Assert.Contains(2026, years);

            var monthly2025 = ledger.QueryMonthlySeries(2025);
            Assert.Equal(1, monthly2025[5].CallCount);
            Assert.Equal(200.0 / 1.2, monthly2025[5].AvgTokPerSec!.Value, 4);
        }
        finally
        {
            if (File.Exists(tempLedger)) File.Delete(tempLedger);
            if (File.Exists(tempLedger + "-wal")) File.Delete(tempLedger + "-wal");
            if (File.Exists(tempLedger + "-shm")) File.Delete(tempLedger + "-shm");
        }
    }

    private static void WriteVarint(List<byte> target, ulong value)
    {
        while (value >= 0x80)
        {
            target.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        target.Add((byte)value);
    }
}
