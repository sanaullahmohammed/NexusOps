using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Enforces the daily token budget against a local view of the shared Redis tally
/// (feature 018 research D4, data-model.md).
/// </summary>
/// <remarks>
/// <para>
/// The view is <c>others + mine</c>. <c>mine</c> is every token this instance has charged today,
/// whether or not Redis has acknowledged it yet. <c>others</c> is the rest of the day's total as of
/// the last acknowledged write. The admission check reads memory only.
/// </para>
/// <para>
/// Every write sends the whole of <c>mine</c>, and the store keeps the highest value it has seen for
/// this instance (<see cref="ITokenTallyStore"/>). So an outage needs no backlog bookkeeping. The
/// instance keeps counting locally and keeps enforcing the limit, and the next successful write, from
/// a new charge or the staleness refresh, carries everything (clarification 2026-12-08, FR-014).
/// A write that timed out here but still lands later, or is sent twice, changes nothing.
/// </para>
/// <para>
/// Every store call is cut off after <see cref="StoreTimeout"/>, because StackExchange.Redis queues
/// commands while reconnecting until its own multi-second timeout, which must not stall every chat
/// during an outage.
/// </para>
/// </remarks>
public sealed class DailyTokenBudget : IDailyTokenBudget
{
    internal static readonly TimeSpan StoreTimeout = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(10);

    private readonly ITokenTallyStore _store;
    private readonly long _limit;
    private readonly TimeProvider _clock;
    private readonly ChatGuardrailMetrics _metrics;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();

    /// <summary>This process's field in the day's tally. A restart starts a new one; the old one still counts.</summary>
    private readonly string _instance = Guid.NewGuid().ToString("N");

    private DateOnly _day;
    private long _mine;
    private long _confirmed;
    private long _others;
    private DateTimeOffset _lastRefreshed = DateTimeOffset.MinValue;
    private bool _degraded;

    public DailyTokenBudget(
        ITokenTallyStore store,
        IOptions<ChatGuardrailOptions> options,
        TimeProvider clock,
        ChatGuardrailMetrics metrics,
        ILoggerFactory loggerFactory)
    {
        _store = store;
        _limit = options.Value.DailyTokenLimit;
        _clock = clock;
        _metrics = metrics;
        _logger = loggerFactory.CreateLogger(ChatGuardrailLog.Category);
        _day = Today();
        metrics.ObserveTokensToday(() => TotalToday);
    }

    public long TotalToday
    {
        get
        {
            lock (_lock)
            {
                RollOver();
                return _others + _mine;
            }
        }
    }

    public bool IsExhausted() => TotalToday >= _limit;

    public int SecondsUntilReset()
    {
        var now = _clock.GetUtcNow();
        var midnight = new DateTimeOffset(DateOnly.FromDateTime(now.UtcDateTime).AddDays(1), TimeOnly.MinValue, TimeSpan.Zero);
        return Math.Max(1, (int)Math.Ceiling((midnight - now).TotalSeconds));
    }

    public async Task RefreshIfStaleAsync()
    {
        DateOnly day;
        long mine;
        lock (_lock)
        {
            RollOver();
            var now = _clock.GetUtcNow();
            if (now - _lastRefreshed < RefreshAfter)
            {
                return;
            }
            // Claimed before the call, so concurrent requests don't all refresh at once.
            _lastRefreshed = now;
            day = _day;
            mine = _mine;
        }

        // Publishing doubles as the read, and it also carries any outage backlog. Once the local count
        // exhausts the budget, every chat is refused before it is charged, so this is the only write.
        await PublishAsync(day, mine, freshTokens: 0);
    }

    public async Task RecordAsync(long tokens)
    {
        if (tokens <= 0)
        {
            return;
        }

        _metrics.RecordTokens(tokens);

        DateOnly day;
        long mine;
        lock (_lock)
        {
            RollOver();
            _mine += tokens;
            day = _day;
            mine = _mine;
        }

        await PublishAsync(day, mine, tokens);
    }

    /// <summary>
    /// Sends this instance's cumulative count and adopts the reply. Never throws.
    /// <paramref name="freshTokens"/> is the part of <paramref name="mine"/> charged by this call, so
    /// the recovery log reports only what was counted during the outage.
    /// </summary>
    private async Task PublishAsync(DateOnly day, long mine, long freshTokens)
    {
        try
        {
            var reading = await _store.PublishAsync(day, _instance, mine).WaitAsync(StoreTimeout);
            bool recovered;
            long flushed = 0;
            lock (_lock)
            {
                if (_day == day)
                {
                    // Within a day both only grow, and replies can arrive out of order.
                    _others = Math.Max(_others, reading.DayTotal - reading.InstanceTotal);
                    flushed = Math.Max(0, mine - freshTokens - _confirmed);
                    _confirmed = Math.Max(_confirmed, reading.InstanceTotal);
                    _lastRefreshed = _clock.GetUtcNow();
                }
                recovered = _degraded;
                _degraded = false;
            }
            if (recovered)
            {
                ChatGuardrailLog.TallyRecovered(_logger, flushed);
            }
        }
        catch (Exception ex)
        {
            bool degradedNow;
            long lastShared;
            lock (_lock)
            {
                degradedNow = !_degraded;
                _degraded = true;
                lastShared = _others + _confirmed;
            }
            if (degradedNow)
            {
                ChatGuardrailLog.TallyDegraded(_logger, lastShared, ex);
            }
        }
    }

    /// <summary>Resets the view at 00:00 UTC, dropping yesterday's unsent usage. Call under the lock.</summary>
    private void RollOver()
    {
        var today = Today();
        if (today != _day)
        {
            _day = today;
            _mine = 0;
            _confirmed = 0;
            _others = 0;
            _lastRefreshed = DateTimeOffset.MinValue;
        }
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
}
