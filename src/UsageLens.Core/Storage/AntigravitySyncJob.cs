using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;
using UsageLens.Core.Analytics;
using UsageLens.Core.Formatting;
using UsageLens.Core.Models;

namespace UsageLens.Core.Storage;

/// <summary>
/// 写侧后台增量同步作业：通过轻量文件元数据签名（db + db-wal）发现新增/变更会话，
/// 仅解码变化会话并只向 UsageLedgerStore 增量写入新增步骤；无实质变化时零 SQLite 读写。
/// </summary>
public sealed class AntigravitySyncJob : IDisposable
{
    private const double MinStreamDurationSeconds = 0.5;

    private static readonly TimeSpan DefaultSyncInterval = TimeSpan.FromMinutes(5);

    private readonly UsageLedgerStore _ledger;
    private readonly string? _geminiBaseDirectory;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _sourceDbPathById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (SourceFileSignature Signature, Dictionary<string, SummaryEntry> Entries)> _summaryDbCache = new(StringComparer.Ordinal);

    private Dictionary<string, LedgerSyncCursor>? _cursors;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _lastSyncCompletedTickMs;
    private bool _disposed;

    static AntigravitySyncJob()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public AntigravitySyncJob(UsageLedgerStore ledger)
        : this(ledger, null)
    {
    }

    public AntigravitySyncJob(UsageLedgerStore ledger, string? geminiBaseDirectory)
    {
        _ledger = ledger;
        _geminiBaseDirectory = geminiBaseDirectory;
    }

    public event Action? LedgerUpdated;

    public void Start(TimeSpan? interval = null)
    {
        if (_disposed || _loopCts is not null)
        {
            return;
        }

        var period = interval ?? DefaultSyncInterval;
        var cts = new CancellationTokenSource();
        _loopCts = cts;
        _loopTask = Task.Run(() => RunLoopAsync(period, cts.Token), cts.Token);
    }

    public Task<bool> SyncIfStaleAsync(TimeSpan minInterval, CancellationToken ct = default)
    {
        var lastTick = Volatile.Read(ref _lastSyncCompletedTickMs);
        if (lastTick > 0 && Environment.TickCount64 - lastTick < (long)minInterval.TotalMilliseconds)
        {
            return Task.FromResult(false);
        }

        return SyncOnceAsync(ct);
    }

    public async Task<bool> SyncOnceAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return false;
        }

        await _syncGate.WaitAsync(ct);
        try
        {
            var changed = await Task.Run(() => SyncOnceCore(ct), ct);
            Volatile.Write(ref _lastSyncCompletedTickMs, Environment.TickCount64);
            if (changed)
            {
                LedgerUpdated?.Invoke();
            }
            return changed;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public bool SyncOnce(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return false;
        }

        _syncGate.Wait(ct);
        try
        {
            var changed = SyncOnceCore(ct);
            Volatile.Write(ref _lastSyncCompletedTickMs, Environment.TickCount64);
            if (changed)
            {
                LedgerUpdated?.Invoke();
            }
            return changed;
        }
        finally
        {
            _syncGate.Release();
        }
    }

    public ConversationTraceRecord? ReadSourceConversationTrace(ConversationLedgerHeader header, CancellationToken ct = default)
    {
        if (!_sourceDbPathById.TryGetValue(header.ConversationId, out var dbPath) || !File.Exists(dbPath))
        {
            foreach (var root in AntigravityDataRoots.Discover(_geminiBaseDirectory))
            {
                var candidate = Path.Combine(root.ConversationsDirectory, $"{header.ConversationId}.db");
                if (File.Exists(candidate))
                {
                    dbPath = candidate;
                    _sourceDbPathById[header.ConversationId] = dbPath;
                    break;
                }
            }
        }

        return !string.IsNullOrEmpty(dbPath) && File.Exists(dbPath)
            ? ConversationTraceReader.ReadTrace(dbPath, header, ct)
            : null;
    }

    private async Task RunLoopAsync(TimeSpan period, CancellationToken ct)
    {
        try
        {
            await SyncOnceAsync(ct);

            using var timer = new PeriodicTimer(period);
            while (await timer.WaitForNextTickAsync(ct))
            {
                await SyncOnceAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool SyncOnceCore(CancellationToken ct)
    {
        _cursors ??= _ledger.LoadSyncCursors();

        var roots = AntigravityDataRoots.Discover(_geminiBaseDirectory);
        if (roots.Count == 0)
        {
            return false;
        }

        var summariesById = LoadSummariesAcrossRoots(roots, out var blobBuffer);
        var dbFilesById = new Dictionary<string, (string DbPath, AntigravityDataRoot Root)>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root.ConversationsDirectory))
            {
                continue;
            }

            foreach (var dbPath in Directory.EnumerateFiles(root.ConversationsDirectory, "*.db"))
            {
                var id = Path.GetFileNameWithoutExtension(dbPath).Trim().ToLowerInvariant();
                if (Guid.TryParse(id, out _) && !dbFilesById.ContainsKey(id))
                {
                    dbFilesById[id] = (dbPath, root);
                    _sourceDbPathById[id] = dbPath;
                }
            }
        }

        List<LedgerConversationEntry>? toUpsert = null;
        List<(string ConversationId, string Title)>? titleUpdates = null;

        foreach (var (conversationId, (dbPath, root)) in dbFilesById)
        {
            ct.ThrowIfCancellationRequested();
            summariesById.TryGetValue(conversationId, out var summary);
            var sig = ComputeFileSignature(dbPath);

            if (_cursors.TryGetValue(conversationId, out var cursor) && cursor.Signature == sig)
            {
                if (summary is not null && !string.IsNullOrWhiteSpace(summary.Title) && cursor.Title != summary.Title)
                {
                    (titleUpdates ??= []).Add((conversationId, summary.Title));
                    _cursors[conversationId] = cursor with { Title = summary.Title };
                }
                continue;
            }

            blobBuffer ??= new byte[8192];
            var decoded = ReadSingleConversation(conversationId, dbPath, root, summary, ref blobBuffer);
            if (decoded is null)
            {
                continue;
            }

            long decodedTotalTokens = 0;
            for (var i = 0; i < decoded.Steps.Count; i++)
            {
                decodedTotalTokens += decoded.Steps[i].TotalTokens;
            }

            var hasBreakdown = decoded.LatestContextBreakdown is not null || (cursor?.HasBreakdown ?? false);
            var safeCompletedStepIndex = ComputeSafeCompletedStepIndex(decoded.Steps);

            // WAL 仅写入非模型步（工具日志/状态变更）且账本数据无实质变化时，仅更新内存签名，零写盘
            if (cursor is not null
                && decoded.Steps.Count == cursor.SyncedStepCount
                && decodedTotalTokens == cursor.SyncedTotalTokens
                && safeCompletedStepIndex == cursor.SafeCompletedStepIndex
                && string.Equals(decoded.Title, cursor.Title, StringComparison.Ordinal)
                && (decoded.LatestContextBreakdown is null || cursor.HasBreakdown))
            {
                _cursors[conversationId] = cursor with { Signature = sig };
                continue;
            }

            var skipStepsUpTo = cursor is not null && decoded.Steps.Count >= cursor.SyncedStepCount
                ? cursor.SafeCompletedStepIndex
                : -1;

            (toUpsert ??= []).Add(new LedgerConversationEntry(sig, decoded, skipStepsUpTo));
            _cursors[conversationId] = new LedgerSyncCursor(
                sig,
                decoded.Title,
                hasBreakdown,
                decoded.Steps.Count,
                decodedTotalTokens,
                safeCompletedStepIndex);
        }

        if (toUpsert is { Count: > 0 })
        {
            _ledger.UpsertBatch(toUpsert);
        }

        if (titleUpdates is { Count: > 0 })
        {
            _ledger.UpdateTitles(titleUpdates);
        }

        if (toUpsert is { Count: >= 10 })
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        }

        return toUpsert is { Count: > 0 } || titleUpdates is { Count: > 0 };
    }

    internal static SqliteConnection OpenReadOnly(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        };
        var connection = new SqliteConnection(csb.ToString());
        connection.Open();
        return connection;
    }

    internal static bool TableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    internal static ReadOnlySpan<byte> ReadBlobSpan(SqliteDataReader reader, int ordinal, ref byte[] buffer)
    {
        if (reader.IsDBNull(ordinal))
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var len = (int)reader.GetBytes(ordinal, 0, null, 0, 0);
        if (len <= 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        if (buffer.Length < len)
        {
            buffer = new byte[Math.Max(len, buffer.Length * 2)];
        }

        var read = (int)reader.GetBytes(ordinal, 0, buffer, 0, len);
        return buffer.AsSpan(0, read);
    }

    internal static string ResolveModelKey(string? c0, string? c1, string? c2, string? c3, string? c4)
    {
        if (TryAcceptModelKey(c0, out var m)) return m;
        if (TryAcceptModelKey(c1, out m)) return m;
        if (TryAcceptModelKey(c2, out m)) return m;
        if (TryAcceptModelKey(c3, out m)) return m;
        if (TryAcceptModelKey(c4, out m)) return m;
        return "unknown";
    }

    private static bool TryAcceptModelKey(string? candidate, out string resolved)
    {
        if (!string.IsNullOrWhiteSpace(candidate))
        {
            var trimmed = candidate.Trim();
            if (!trimmed.Equals("MODEL_UNSPECIFIED", StringComparison.OrdinalIgnoreCase)
                && !trimmed.Equals("MODEL_UNKNOWN", StringComparison.OrdinalIgnoreCase)
                && !trimmed.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                resolved = trimmed;
                return true;
            }
        }

        resolved = string.Empty;
        return false;
    }

    private Dictionary<string, SummaryEntry> LoadSummariesAcrossRoots(
        IReadOnlyList<AntigravityDataRoot> roots,
        out byte[]? blobBuffer)
    {
        blobBuffer = null;
        Dictionary<string, SummaryEntry>? singleRootMap = null;
        Dictionary<string, SummaryEntry>? merged = null;

        for (var i = 0; i < roots.Count; i++)
        {
            var entries = LoadSummaryDatabase(roots[i], ref blobBuffer);
            if (entries is null || entries.Count == 0)
            {
                continue;
            }

            if (singleRootMap is null && merged is null)
            {
                singleRootMap = entries;
                continue;
            }

            if (merged is null)
            {
                merged = new Dictionary<string, SummaryEntry>(singleRootMap!, StringComparer.OrdinalIgnoreCase);
                singleRootMap = null;
            }

            foreach (var (id, entry) in entries)
            {
                if (!merged.TryGetValue(id, out var existing) || entry.LastModifiedAt > existing.LastModifiedAt)
                {
                    merged[id] = entry;
                }
            }
        }

        return merged ?? singleRootMap ?? EmptySummaries;
    }

    private static readonly Dictionary<string, SummaryEntry> EmptySummaries = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, SummaryEntry>? LoadSummaryDatabase(
        AntigravityDataRoot root,
        ref byte[]? blobBuffer)
    {
        var path = root.SummaryDatabasePath;
        if (!File.Exists(path))
        {
            return null;
        }

        // 文件签名未变化时直接复用缓存，零 SQLite 打开与字典复制开销
        var sig = ComputeFileSignature(path);
        if (_summaryDbCache.TryGetValue(path, out var cached) && cached.Signature == sig)
        {
            return cached.Entries;
        }

        blobBuffer ??= new byte[8192];
        var localEntries = new Dictionary<string, SummaryEntry>(StringComparer.OrdinalIgnoreCase);
        using var conn = OpenReadOnly(path);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT conversation_id, title, preview, last_modified_time, workspace_uris, raw_summary
            FROM conversation_summaries
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            var sqlTitle = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            var preview = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
            var lastModRaw = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
            var workspaceRaw = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);

            var blobTitle = string.Empty;
            var blobSummary = string.Empty;
            DateTimeOffset blobLastMod = default;
            var rawSpan = ReadBlobSpan(reader, 5, ref blobBuffer);
            if (!rawSpan.IsEmpty)
            {
                var decoded = AntigravityProtoDecoder.DecodeSummaryBlob(rawSpan);
                blobTitle = decoded.Title;
                blobSummary = decoded.Summary;
                blobLastMod = decoded.LastModifiedAt;
            }

            var title = FirstNonEmpty(blobTitle, sqlTitle, blobSummary, preview);
            var workspacePath = AntigravityProtoDecoder.ExtractPrimaryWorkspacePath(workspaceRaw);
            var lastMod = blobLastMod != default ? blobLastMod : ParseSqliteDateTime(lastModRaw);

            localEntries[id] = new SummaryEntry(title, workspacePath, lastMod);
        }

        _summaryDbCache[path] = (sig, localEntries);
        return localEntries;
    }

    private static ConversationUsageRecord? ReadSingleConversation(
        string conversationId,
        string dbPath,
        AntigravityDataRoot root,
        SummaryEntry? summary,
        ref byte[] blobBuffer)
    {
        using var conn = OpenReadOnly(dbPath);

        var genByStep = new Dictionary<int, DecodedGeneratorMeta>();
        int? latestBreakdownIdx = null;

        if (TableExists(conn, "gen_metadata"))
        {
            using var genCmd = conn.CreateCommand();
            genCmd.CommandText = "SELECT idx, data FROM gen_metadata ORDER BY idx ASC";
            using var genReader = genCmd.ExecuteReader();
            while (genReader.Read())
            {
                var blobSpan = ReadBlobSpan(genReader, 1, ref blobBuffer);
                if (blobSpan.IsEmpty)
                {
                    continue;
                }

                var decoded = AntigravityProtoDecoder.DecodeGeneratorMeta(blobSpan, includeBreakdown: false);
                if (decoded is null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(decoded.CascadeId)
                    && !decoded.CascadeId.Equals(conversationId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (decoded.HasBreakdownPayload && !genReader.IsDBNull(0))
                {
                    latestBreakdownIdx = genReader.GetInt32(0);
                }

                foreach (var idx in decoded.StepIndices)
                {
                    genByStep[idx] = decoded;
                }
            }
        }

        ContextWindowBreakdown? latestBreakdown = null;
        if (latestBreakdownIdx.HasValue)
        {
            using var bdCmd = conn.CreateCommand();
            bdCmd.CommandText = "SELECT data FROM gen_metadata WHERE idx = $idx LIMIT 1";
            bdCmd.Parameters.AddWithValue("$idx", latestBreakdownIdx.Value);
            using var bdReader = bdCmd.ExecuteReader();
            if (bdReader.Read())
            {
                var bdSpan = ReadBlobSpan(bdReader, 0, ref blobBuffer);
                if (!bdSpan.IsEmpty)
                {
                    latestBreakdown = AntigravityProtoDecoder
                        .DecodeGeneratorMeta(bdSpan, includeBreakdown: true)?
                        .ContextBreakdown;
                }
            }
        }

        if (!TableExists(conn, "steps"))
        {
            return null;
        }

        var steps = new List<ModelCallStep>();
        var currentTurn = 0;

        using var stepCmd = conn.CreateCommand();
        stepCmd.CommandText = "SELECT idx, step_type, status, metadata FROM steps ORDER BY idx ASC";
        using var stepReader = stepCmd.ExecuteReader();
        while (stepReader.Read())
        {
            var rawIdx = stepReader.IsDBNull(0) ? steps.Count : stepReader.GetInt32(0);
            var stepTypeNum = stepReader.IsDBNull(1) ? 0 : stepReader.GetInt32(1);
            var statusNum = stepReader.IsDBNull(2) ? 3 : stepReader.GetInt32(2);

            if (stepTypeNum == 14)
            {
                currentTurn++;
            }

            var metaSpan = ReadBlobSpan(stepReader, 3, ref blobBuffer);
            if (metaSpan.IsEmpty)
            {
                continue;
            }

            var meta = AntigravityProtoDecoder.DecodeStepMeta(metaSpan, rawIdx, includeToolArgs: false);
            if (!string.IsNullOrEmpty(meta.OriginCascadeId)
                && !meta.OriginCascadeId.Equals(conversationId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 仅步骤自身包含 modelUsage 或 retryInfos[0].usage 才计为模型调用
            var usage = meta.ModelUsage ?? meta.FirstRetryUsage;
            if (usage is null || (usage.InputTokens == 0 && usage.CacheReadTokens == 0 && usage.OutputTokens == 0))
            {
                continue;
            }

            genByStep.TryGetValue(meta.StepIndex, out var gm);

            var stepStatus = AntigravityProtoDecoder.DecodeStepStatus(statusNum);
            var isCompaction = stepTypeNum == 23;
            var isCleared = stepStatus == "CLEARED";
            var isDone = stepStatus is "DONE" or "CLEARED";

            var endNanos = meta.FinishedGeneratingAtNanos > 0
                ? meta.FinishedGeneratingAtNanos
                : (isCleared ? 0L : meta.CompletedAtNanos);

            double? totalDurationSec = null;
            if (isDone && meta.CreatedAtNanos > 0 && endNanos >= meta.CreatedAtNanos)
            {
                totalDurationSec = (endNanos - meta.CreatedAtNanos) / 1_000_000_000.0;
            }

            var ttftSec = gm?.TimeToFirstTokenSec;
            var streamSec = gm?.StreamingDurationSec;
            var isComplete = isDone && totalDurationSec is > 0;

            var tokPerSec = UsageAggregator.ComputeDecodeTokPerSec(
                isCompaction,
                isComplete,
                usage.OutputTokens,
                totalDurationSec,
                ttftSec);
            var speedEligible = tokPerSec.HasValue;

            double? streamTokPerSec = isComplete
                && streamSec is >= MinStreamDurationSeconds
                && streamSec.Value <= totalDurationSec!.Value + 0.01
                && (!ttftSec.HasValue || ttftSec.Value <= totalDurationSec.Value + 0.01)
                ? usage.OutputTokens / streamSec.Value
                : null;

            var rawThinking = usage.ThinkingOutputTokens ?? gm?.Usage?.ThinkingOutputTokens ?? 0L;
            var rawResponse = usage.ResponseOutputTokens ?? gm?.Usage?.ResponseOutputTokens;
            var thinkingTokens = rawResponse.HasValue ? rawThinking : Math.Min(usage.OutputTokens, rawThinking);
            var responseTokens = rawResponse ?? Math.Max(0L, usage.OutputTokens - thinkingTokens);

            var estimatedCtx = gm?.EstimatedContextTokens is > 0
                ? gm.EstimatedContextTokens
                : usage.InputTokens + usage.CacheReadTokens;
            var maxCtx = gm?.MaxContextTokens is > 0 ? gm.MaxContextTokens : 256_000L;

            var modelKey = ResolveModelKey(usage.Model, gm?.Usage?.Model, gm?.Model, meta.GeneratorModel, gm?.ResponseModel);
            var displayName = UsageFormatters.FormatModelDisplayName(modelKey, gm?.ModelDisplayName, gm?.ResponseModel);

            steps.Add(new ModelCallStep(
                conversationId,
                meta.StepIndex,
                Math.Max(1, currentTurn),
                meta.CreatedAtUtc != default ? meta.CreatedAtUtc : (summary?.LastModifiedAt ?? DateTimeOffset.UtcNow),
                modelKey,
                displayName,
                AntigravityProtoDecoder.DecodeStepTypeLabel(stepTypeNum),
                stepStatus,
                isCompaction,
                isComplete,
                usage.InputTokens,
                usage.CacheReadTokens,
                usage.OutputTokens,
                thinkingTokens,
                responseTokens,
                estimatedCtx,
                maxCtx,
                totalDurationSec,
                ttftSec,
                streamSec,
                tokPerSec,
                streamTokPerSec,
                speedEligible));
        }

        if (steps.Count == 0)
        {
            return null;
        }

        InferCompactionStepModels(steps);

        var title = ResolveConversationTitle(conversationId, root, summary);
        var workspacePath = summary?.WorkspacePath ?? string.Empty;
        var workspaceName = string.IsNullOrEmpty(workspacePath)
            ? "未关联工作区"
            : Path.GetFileName(workspacePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        var lastModifiedAt = steps[0].CreatedAt;
        for (var i = 1; i < steps.Count; i++)
        {
            if (steps[i].CreatedAt > lastModifiedAt)
            {
                lastModifiedAt = steps[i].CreatedAt;
            }
        }
        if (summary is not null && summary.LastModifiedAt > lastModifiedAt)
        {
            lastModifiedAt = summary.LastModifiedAt;
        }

        return new ConversationUsageRecord(
            conversationId,
            title,
            workspacePath,
            workspaceName,
            root.ProductName,
            lastModifiedAt,
            steps,
            latestBreakdown);
    }

    private static void InferCompactionStepModels(List<ModelCallStep> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (!steps[i].IsCompactionStep || !string.Equals(steps[i].ModelKey, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? fallbackKey = null;
            string? fallbackDisplay = null;
            for (var j = i - 1; j >= 0; j--)
            {
                if (!string.Equals(steps[j].ModelKey, "unknown", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackKey = steps[j].ModelKey;
                    fallbackDisplay = steps[j].ModelDisplayName;
                    break;
                }
            }

            if (fallbackKey is null)
            {
                for (var j = i + 1; j < steps.Count; j++)
                {
                    if (!string.Equals(steps[j].ModelKey, "unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackKey = steps[j].ModelKey;
                        fallbackDisplay = steps[j].ModelDisplayName;
                        break;
                    }
                }
            }

            if (fallbackKey is not null)
            {
                steps[i] = steps[i] with
                {
                    ModelKey = fallbackKey,
                    ModelDisplayName = $"{fallbackDisplay} · 压缩"
                };
            }
        }
    }

    private static string ResolveConversationTitle(
        string conversationId,
        AntigravityDataRoot root,
        SummaryEntry? summary)
    {
        if (summary is not null && !string.IsNullOrWhiteSpace(summary.Title))
        {
            return summary.Title;
        }

        var pbtxtPath = Path.Combine(root.AnnotationsDirectory, $"{conversationId}.pbtxt");
        if (File.Exists(pbtxtPath))
        {
            var title = AntigravityProtoDecoder.ParseAnnotationTitle(File.ReadAllText(pbtxtPath));
            if (!string.IsNullOrWhiteSpace(title))
            {
                return title;
            }
        }

        return conversationId[..Math.Min(8, conversationId.Length)];
    }

    private static SourceFileSignature ComputeFileSignature(string dbPath)
    {
        var mainInfo = new FileInfo(dbPath);
        var walInfo = new FileInfo(dbPath + "-wal");
        return new SourceFileSignature(
            mainInfo.Exists ? mainInfo.Length : 0,
            mainInfo.Exists ? mainInfo.LastWriteTimeUtc.Ticks : 0,
            walInfo.Exists ? walInfo.Length : 0,
            walInfo.Exists ? walInfo.LastWriteTimeUtc.Ticks : 0);
    }

    private static DateTimeOffset ParseSqliteDateTime(string raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto
            : DateTimeOffset.MinValue;

    private static string FirstNonEmpty(string a, string b, string c, string d)
    {
        if (!string.IsNullOrWhiteSpace(a)) return a;
        if (!string.IsNullOrWhiteSpace(b)) return b;
        if (!string.IsNullOrWhiteSpace(c)) return c;
        if (!string.IsNullOrWhiteSpace(d)) return d;
        return string.Empty;
    }

    private static int ComputeSafeCompletedStepIndex(IReadOnlyList<ModelCallStep> steps)
    {
        var maxSafe = -1;
        for (var i = 0; i < steps.Count; i++)
        {
            var st = steps[i];
            if (!st.IsComplete || string.Equals(st.ModelKey, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                return st.StepIndex - 1;
            }

            if (st.StepIndex > maxSafe)
            {
                maxSafe = st.StepIndex;
            }
        }

        return maxSafe;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_loopCts is not null)
        {
            _loopCts.Cancel();
            _loopCts.Dispose();
            _loopCts = null;
        }

        if (_syncGate.Wait(200))
        {
            _syncGate.Release();
            _syncGate.Dispose();
        }
    }

    private sealed record SummaryEntry(string Title, string WorkspacePath, DateTimeOffset LastModifiedAt);
}
