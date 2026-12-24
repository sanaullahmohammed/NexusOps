using System.Diagnostics;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Services;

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
/// Since feature 043 the same is kept for each caller, whose share is a part of the budget. Both counts are
/// written and read together. If the store has lost its data, every count of this instance is written again.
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

    /// <summary>How long the first write at the start may take, once there is a connection, before an outage is reported.</summary>
    public static readonly TimeSpan WarmUpLimit = TimeSpan.FromSeconds(5);

    private readonly ITokenTallyStore _store;
    private readonly long _limit;
    private readonly long _callerShare;
    private readonly TimeProvider _clock;
    private readonly ChatGuardrailMetrics _metrics;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();

    /// <summary>This process's field in the tally. A restart is a new instance, and starts at zero.</summary>
    private readonly string _instance = Guid.NewGuid().ToString("N");

    private DateOnly _day;
    private TallyCount _shared = new();
    private readonly Dictionary<SessionOwner, TallyCount> _callers = [];

    // Why the last write failed, or null; whether the log has said so; and whether it may, which it may not
    // while the service starts (feature 043 D4).
    private Exception? _outage;
    private bool _outageLogged;
    private bool _starting;
    private bool _puttingBack;

    /// <summary>One count to send: what it was, and what the store had confirmed, when it was sent.</summary>
    private readonly record struct Write(SessionOwner? Caller, TallyCount Count, long Mine, long Confirmed);

    public DailyTokenBudget(
        ITokenTallyStore store,
        IOptions<ChatGuardrailOptions> options,
        TimeProvider clock,
        ChatGuardrailMetrics metrics,
        ILoggerFactory loggerFactory)
    {
        _store = store;
        _limit = options.Value.DailyTokenLimit;
        _callerShare = options.Value.CallerShare;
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
                return _shared.Total;
            }
        }
    }

    public bool IsExhausted() => TotalToday >= _limit;

    public bool IsCallerExhausted(SessionOwner caller)
    {
        lock (_lock)
        {
            RollOver();
            return _callers.TryGetValue(caller, out var count) && count.Total >= _callerShare;
        }
    }

    public int SecondsUntilReset()
    {
        var now = _clock.GetUtcNow();
        var midnight = new DateTimeOffset(DateOnly.FromDateTime(now.UtcDateTime).AddDays(1), TimeOnly.MinValue, TimeSpan.Zero);
        return Math.Max(1, (int)Math.Ceiling((midnight - now).TotalSeconds));
    }

    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        lock (_lock) { _starting = true; }
        try
        {
            await _store.ConnectAsync().WaitAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The write below tries the connection again.
        }

        var watch = Stopwatch.StartNew();
        while (true)
        {
            DateOnly day;
            List<Write> writes;
            lock (_lock)
            {
                RollOver();
                day = _day;
                writes = WritesFor(null);
            }
            var left = WarmUpLimit - watch.Elapsed;
            if (left <= TimeSpan.Zero || await PublishAsync(day, writes, freshTokens: 0, left, cancellationToken))
            {
                break;
            }
            await Task.Delay(StoreTimeout, cancellationToken);
        }

        Exception? outage;
        long lastShared;
        lock (_lock)
        {
            _starting = false;
            outage = _outageLogged ? null : _outage;
            _outageLogged = _outage is not null;
            lastShared = _shared.Others + _shared.Confirmed;
        }
        if (outage is not null)
        {
            ChatGuardrailLog.TallyDegraded(_logger, lastShared, outage);
        }
    }

    public async Task RefreshIfStaleAsync(SessionOwner? caller)
    {
        DateOnly day;
        List<Write> writes;
        lock (_lock)
        {
            RollOver();
            var now = _clock.GetUtcNow();
            var own = caller is null ? null : CountOf(caller);
            if (now - _shared.Refreshed < RefreshAfter && (own is null || now - own.Refreshed < RefreshAfter))
            {
                return;
            }
            // Claimed before the call, so concurrent requests don't all refresh at once.
            _shared.Refreshed = now;
            own?.Refreshed = now;
            day = _day;
            writes = WritesFor(caller);
        }

        // Publishing doubles as the read, and it also carries any outage backlog. Once the local count
        // exhausts the budget, every chat is refused before it is charged, so this is the only write.
        await PublishAsync(day, writes, freshTokens: 0);
    }

    public async Task RecordAsync(long tokens, SessionOwner caller)
    {
        if (tokens <= 0)
        {
            return;
        }

        _metrics.RecordTokens(tokens);

        DateOnly day;
        List<Write> writes;
        lock (_lock)
        {
            RollOver();
            _shared.Charge(tokens);
            CountOf(caller).Charge(tokens);
            day = _day;
            writes = WritesFor(caller);
        }

        await PublishAsync(day, writes, tokens);
    }

    /// <summary>The shared count and the caller's, sent together so that a chat waits for one limit and not two.</summary>
    private List<Write> WritesFor(SessionOwner? caller)
    {
        List<Write> writes = [new(null, _shared, _shared.Mine, _shared.Confirmed)];
        if (caller is not null)
        {
            var own = CountOf(caller);
            writes.Add(new(caller, own, own.Mine, own.Confirmed));
        }
        return writes;
    }

    /// <summary>
    /// Sends <paramref name="writes"/> at the same time under one limit. They give one result: the tally is
    /// degraded if any of them failed, and recovered once all of them work (research D1).
    /// </summary>
    private async Task<bool> PublishAsync(DateOnly day, IReadOnlyList<Write> writes, long freshTokens, TimeSpan? limit = null, CancellationToken cancellationToken = default)
    {
        var calls = new Task<TallyReading>[writes.Count];
        Exception? failure = null;
        try
        {
            for (var i = 0; i < calls.Length; i++)
            {
                calls[i] = _store.PublishAsync(day, writes[i].Caller, _instance, writes[i].Mine);
            }
            await BoundedStoreCall.RunAsync(Task.WhenAll(calls), limit ?? StoreTimeout, cancellationToken);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        var recovered = false;
        var degradedNow = false;
        var putBack = false;
        long flushed = 0;
        long lastShared;
        lock (_lock)
        {
            // What worked is used even if the other write failed. A new day has new counts, so a late
            // reply changes only counts that nobody reads any more.
            for (var i = 0; i < calls.Length; i++)
            {
                if (calls[i] is not { IsCompletedSuccessfully: true } done)
                {
                    continue;
                }
                var write = writes[i];
                if (write.Caller is null)
                {
                    flushed = Math.Max(0, write.Mine - freshTokens - write.Count.Confirmed);
                }
                write.Count.Apply(done.Result, _clock.GetUtcNow());

                // Compared with what was confirmed when the write was sent: two charges can overlap, and
                // the reply of the first may come after that of the second (research D2).
                if (done.Result.Found < write.Confirmed && _day == day)
                {
                    ForgetAllBut(writes);
                    putBack = true;
                }
            }

            if (failure is null)
            {
                putBack |= _outage is not null;
                recovered = _outageLogged;
                _outage = null;
                _outageLogged = false;
            }
            else
            {
                _outage = failure;
                degradedNow = !_starting && !_outageLogged;
                _outageLogged |= degradedNow;
            }
            lastShared = _shared.Others + _shared.Confirmed;
        }

        if (recovered)
        {
            ChatGuardrailLog.TallyRecovered(_logger, flushed);
        }
        if (degradedNow)
        {
            ChatGuardrailLog.TallyDegraded(_logger, lastShared, failure);
        }
        if (putBack)
        {
            PutBackInBackground();
        }
        return failure is null;
    }

    /// <summary>
    /// The store has lost its data, so nothing it confirmed before counts, except what was just written.
    /// </summary>
    private void ForgetAllBut(IReadOnlyList<Write> writes)
    {
        foreach (var count in _callers.Values.Append(_shared))
        {
            if (!writes.Any(w => ReferenceEquals(w.Count, count)))
            {
                count.Forget();
            }
        }
    }

    /// <summary>
    /// Writes every count that the store does not have in full, one after the other, without holding up
    /// the chat that noticed it. A failure ends it: the next success after an outage starts it again.
    /// </summary>
    private void PutBackInBackground()
    {
        lock (_lock)
        {
            if (_puttingBack)
            {
                return;
            }
            _puttingBack = true;
        }

        _ = Task.Run(async () =>
        {
            while (true)
            {
                DateOnly day;
                Write next;
                lock (_lock)
                {
                    RollOver();
                    day = _day;
                    next = Missing().FirstOrDefault();
                    if (next.Count is null)
                    {
                        _puttingBack = false;
                        return;
                    }
                }
                if (!await PublishAsync(day, [next], freshTokens: 0))
                {
                    lock (_lock) { _puttingBack = false; }
                    return;
                }
            }
        });
    }

    private IEnumerable<Write> Missing()
    {
        if (_shared.Mine > _shared.Confirmed)
        {
            yield return new(null, _shared, _shared.Mine, _shared.Confirmed);
        }
        foreach (var (caller, count) in _callers)
        {
            if (count.Mine > count.Confirmed)
            {
                yield return new(caller, count, count.Mine, count.Confirmed);
            }
        }
    }

    private TallyCount CountOf(SessionOwner caller)
    {
        if (!_callers.TryGetValue(caller, out var count))
        {
            _callers[caller] = count = new TallyCount();
        }
        return count;
    }

    private void RollOver()
    {
        var today = Today();
        if (today != _day)
        {
            _day = today;
            _shared = new TallyCount();
            _callers.Clear();
        }
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
}
