using System.Collections.Concurrent;
using UsageLens.Core.Analytics;
using UsageLens.Core.Models;
using UsageLens.Core.Storage;

namespace UsageLens.Core.Services;

/// <summary>
/// 读侧纯账本查询服务：所有统计、趋势、月度与会话列表直接按需查 ledger.db，不在内存常驻全量历史步骤。
/// 订阅 AntigravitySyncJob 的写侧变更通知，仅在数据变动或跨午夜时失效轻量结果缓存并通知 UI。
/// </summary>
public sealed class UsageDataService : IDisposable
{
    private const int MaxCachedTraces = 4;

    private readonly UsageLedgerStore _ledger;
    private readonly AntigravitySyncJob _syncJob;
    private readonly ConcurrentDictionary<UsageTimeRange, UsageStatisticsSnapshot> _snapshotCache = new();
    private readonly ConcurrentDictionary<(DateOnly Start, DateOnly End), UsageStatisticsSnapshot> _dateSnapshotCache = new();
    private readonly ConcurrentDictionary<int, IReadOnlyList<MonthlyUsageBucket>> _monthlyCache = new();
    private readonly Lock _traceLock = new();
    private readonly LinkedList<(string Id, DateTimeOffset LastMod, ConversationTraceRecord Trace)> _traceLru = new();

    private IReadOnlyList<int>? _yearsCache;
    private DateOnly _cachedLocalDate = DateOnly.FromDateTime(DateTime.Now);
    private long _dataRevision = 1;
    private bool _disposed;

    public UsageDataService(UsageLedgerStore ledger, AntigravitySyncJob syncJob)
    {
        _ledger = ledger;
        _syncJob = syncJob;
        _syncJob.LedgerUpdated += OnLedgerUpdated;
    }

    public event Action? DataChanged;

    public long DataRevision => Volatile.Read(ref _dataRevision);

    public void StartBackgroundSync() => _syncJob.Start();

    public Task<bool> TriggerSyncAsync(CancellationToken ct = default) => _syncJob.SyncOnceAsync(ct);

    public Task<bool> TriggerSyncIfStaleAsync(TimeSpan? minInterval = null, CancellationToken ct = default) =>
        _syncJob.SyncIfStaleAsync(minInterval ?? TimeSpan.FromMinutes(3), ct);

    public UsageStatisticsSnapshot GetStatistics(UsageTimeRange range)
    {
        EnsureCurrentDateFresh();
        return _snapshotCache.GetOrAdd(range, r =>
        {
            var now = DateTimeOffset.Now;
            var start = ResolveWindowStart(r, now);
            var convs = _ledger.QueryConversationsInWindow(start?.UtcTicks, endUtcTicks: null);
            return UsageAggregator.BuildSnapshot(convs, r, now);
        });
    }

    public UsageStatisticsSnapshot GetStatisticsForDate(DateOnly date) =>
        GetStatisticsForDateRange(date, date);

    public UsageStatisticsSnapshot GetStatisticsForDateRange(DateOnly startDate, DateOnly endDate)
    {
        if (endDate < startDate)
        {
            (startDate, endDate) = (endDate, startDate);
        }

        EnsureCurrentDateFresh();
        return _dateSnapshotCache.GetOrAdd((startDate, endDate), key =>
        {
            var startLocal = new DateTime(key.Start.Year, key.Start.Month, key.Start.Day, 0, 0, 0, DateTimeKind.Local);
            var endNextLocal = new DateTime(key.End.Year, key.End.Month, key.End.Day, 0, 0, 0, DateTimeKind.Local).AddDays(1);
            var start = new DateTimeOffset(startLocal, TimeZoneInfo.Local.GetUtcOffset(startLocal));
            var end = new DateTimeOffset(endNextLocal, TimeZoneInfo.Local.GetUtcOffset(endNextLocal));
            var convs = _ledger.QueryConversationsInWindow(start.UtcTicks, end.UtcTicks);
            return UsageAggregator.BuildSnapshotForDateRange(convs, key.Start, key.End);
        });
    }

    public IReadOnlyList<int> GetAvailableYears() =>
        _yearsCache ??= _ledger.QueryAvailableYears();

    public IReadOnlyList<MonthlyUsageBucket> GetMonthlySeries(int year) =>
        _monthlyCache.GetOrAdd(year, y => _ledger.QueryMonthlySeries(y));

    public IReadOnlyList<ConversationLedgerHeader> QueryConversationHeaders(DateTimeOffset? windowStart, string? keyword) =>
        _ledger.QueryConversationHeaders(windowStart?.UtcTicks, keyword);

    public ConversationLedgerHeader? FindConversationHeader(string conversationId) =>
        _ledger.QueryConversationHeaderById(conversationId);

    public IReadOnlyList<ModelCallStep> QueryStepsInWindow(DateTimeOffset? windowStart, string? keyword) =>
        _ledger.QueryStepsInWindow(windowStart?.UtcTicks, keyword);

    public Task<ConversationTraceRecord?> LoadConversationTraceAsync(string conversationId, CancellationToken ct = default)
    {
        var header = FindConversationHeader(conversationId);
        if (header is null)
        {
            return Task.FromResult<ConversationTraceRecord?>(null);
        }

        lock (_traceLock)
        {
            for (var node = _traceLru.First; node is not null; node = node.Next)
            {
                if (node.Value.Id.Equals(conversationId, StringComparison.OrdinalIgnoreCase))
                {
                    if (node.Value.LastMod == header.LastModifiedAt)
                    {
                        _traceLru.Remove(node);
                        _traceLru.AddFirst(node);
                        return Task.FromResult<ConversationTraceRecord?>(node.Value.Trace);
                    }

                    _traceLru.Remove(node);
                    break;
                }
            }
        }

        return Task.Run(() =>
        {
            var trace = _syncJob.ReadSourceConversationTrace(header, ct);
            if (trace is not null)
            {
                lock (_traceLock)
                {
                    _traceLru.AddFirst((header.ConversationId, header.LastModifiedAt, trace));
                    while (_traceLru.Count > MaxCachedTraces)
                    {
                        _traceLru.RemoveLast();
                    }
                }
            }

            return trace;
        }, ct);
    }

    public void TrimForTrayMode()
    {
        _dateSnapshotCache.Clear();
        _monthlyCache.Clear();
        foreach (var key in _snapshotCache.Keys)
        {
            if (key is not (UsageTimeRange.Today or UsageTimeRange.ThisWeek or UsageTimeRange.ThisMonth))
            {
                _snapshotCache.TryRemove(key, out _);
            }
        }

        lock (_traceLock)
        {
            _traceLru.Clear();
        }
    }

    private void OnLedgerUpdated()
    {
        _cachedLocalDate = DateOnly.FromDateTime(DateTime.Now);
        _snapshotCache.Clear();
        _dateSnapshotCache.Clear();
        _monthlyCache.Clear();
        _yearsCache = null;
        Interlocked.Increment(ref _dataRevision);
        DataChanged?.Invoke();
    }

    private void EnsureCurrentDateFresh()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (today != _cachedLocalDate)
        {
            _cachedLocalDate = today;
            _snapshotCache.Clear();
            _dateSnapshotCache.Clear();
            Interlocked.Increment(ref _dataRevision);
        }
    }

    private static DateTimeOffset? ResolveWindowStart(UsageTimeRange range, DateTimeOffset nowLocal)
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _syncJob.LedgerUpdated -= OnLedgerUpdated;
        _syncJob.Dispose();
    }
}
