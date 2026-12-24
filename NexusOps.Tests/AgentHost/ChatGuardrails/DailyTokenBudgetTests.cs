using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US3 (FR-006/FR-008/FR-014, data-model.md state transitions): the local view of the
/// shared daily tally — enforcement, Redis outage and recovery, midnight rollover, and the staleness
/// refresh. Unit level: a fake tally and a manual clock.
/// </summary>
public class DailyTokenBudgetTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 6, 15);

    private static readonly SessionOwner Caller = SessionOwner.For(TestCallers.Alice);

    private readonly FakeTokenTallyStore _store = new();
    private readonly ManualTimeProvider _clock = new(Noon);
    private readonly CapturingLoggerProvider _logs = new();

    private DailyTokenBudget Create(long limit = 100) =>
        new(_store,
            Options.Create(new ChatGuardrailOptions { DailyTokenLimit = limit }),
            _clock,
            new ChatGuardrailMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>()),
            _logs);

    [Fact]
    public async Task BelowTheLimit_IsOpen_AtTheLimit_IsExhausted()
    {
        var budget = Create(limit: 100);

        await budget.RecordAsync(60, Caller);
        Assert.False(budget.IsExhausted());

        await budget.RecordAsync(40, Caller);
        Assert.True(budget.IsExhausted());
        Assert.Equal(100, _store.Total(Today));
    }

    [Fact]
    public async Task ARecord_AdoptsTheSharedTotal_IncludingOtherInstancesUsage()
    {
        _store.Set(Today, 500);
        var budget = Create(limit: 1000);

        await budget.RecordAsync(10, Caller);

        Assert.Equal(510, budget.TotalToday);
    }

    [Fact]
    public async Task WhileTheTallyIsUnreachable_UsageIsCountedLocally_AndTheLimitStillHolds()
    {
        _store.Failing = true;
        var budget = Create(limit: 50);

        await budget.RecordAsync(30, Caller);
        Assert.False(budget.IsExhausted());
        await budget.RecordAsync(30, Caller);

        Assert.Equal(60, budget.TotalToday);
        Assert.True(budget.IsExhausted());
        Assert.Empty(_store.Published);
    }

    [Fact]
    public async Task AHangingTally_IsAbandonedQuickly_AndCountedLocally()
    {
        _store.Hanging = true;
        var budget = Create();

        var stopwatch = Stopwatch.StartNew();
        await budget.RecordAsync(30, Caller);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"record took {stopwatch.Elapsed}");
        Assert.Equal(30, budget.TotalToday);
    }

    [Fact]
    public async Task OnRecovery_TheNextWriteCarriesTheBacklog()
    {
        _store.Failing = true;
        var budget = Create(limit: 1000);
        await budget.RecordAsync(30, Caller);
        await budget.RecordAsync(5, Caller);

        _store.Failing = false;
        await budget.RecordAsync(10, Caller);
        await budget.RecordAsync(1, Caller);

        // Each write carries this instance's cumulative total, so the backlog rides along.
        Assert.Equal([45L, 46L], _store.Published);
        Assert.Equal(46, _store.Total(Today));
        Assert.Equal(46, budget.TotalToday);
    }

    [Fact]
    public async Task DegradedAndRecovered_AreEachLoggedOncePerTransition()
    {
        _store.Failing = true;
        var budget = Create(limit: 1000);
        await budget.RecordAsync(1, Caller);
        await budget.RecordAsync(1, Caller);
        await budget.RecordAsync(1, Caller);

        _store.Failing = false;
        await budget.RecordAsync(1, Caller);
        await budget.RecordAsync(1, Caller);

        Assert.Single(_logs.Named("chat_guardrail.tally_degraded"));
        var recovered = Assert.Single(_logs.Named("chat_guardrail.tally_recovered"));
        Assert.Contains("added 3 locally counted tokens", recovered.Message);
    }

    [Fact]
    public async Task AtMidnight_TheViewResets_AndYesterdaysBacklogIsDropped()
    {
        _store.Failing = true;
        var budget = Create(limit: 100);
        await budget.RecordAsync(100, Caller);
        Assert.True(budget.IsExhausted());

        _clock.Advance(TimeSpan.FromHours(12));

        Assert.False(budget.IsExhausted());
        Assert.Equal(0, budget.TotalToday);

        _store.Failing = false;
        await budget.RecordAsync(1, Caller);
        Assert.Equal([1L], _store.Published);
        Assert.Equal(1, _store.Total(Today.AddDays(1)));
    }

    [Fact]
    public async Task AStaleView_IsRefreshedFromTheSharedTally_AFreshOneIsNot()
    {
        var budget = Create(limit: 1000);
        await budget.RecordAsync(10, Caller);
        _store.Set(Today, 1000); // another instance spent the rest meanwhile

        await budget.RefreshIfStaleAsync(Caller);
        Assert.Equal(1, _store.PublishCount); // only the record's own write
        Assert.False(budget.IsExhausted());

        _clock.Advance(TimeSpan.FromSeconds(11));
        await budget.RefreshIfStaleAsync(Caller);

        Assert.Equal(2, _store.PublishCount);
        Assert.True(budget.IsExhausted());
    }

    [Fact]
    public async Task WhileExhausted_ARefreshAfterRecovery_FlushesTheBacklog()
    {
        // Found live (2026-12-08): once the local count exhausts the budget during an outage, every
        // chat is refused before it is charged, so RecordAsync never runs again. The refresh, which
        // the filter still calls on every request, must carry the backlog to the shared tally.
        _store.Failing = true;
        var budget = Create(limit: 100);
        await budget.RecordAsync(70, Caller);
        await budget.RecordAsync(40, Caller);
        Assert.True(budget.IsExhausted());

        _store.Failing = false;
        _clock.Advance(TimeSpan.FromSeconds(11));
        await budget.RefreshIfStaleAsync(Caller);

        Assert.Equal([110L], _store.Published);
        Assert.Equal(110, _store.Total(Today));
        Assert.Equal(110, budget.TotalToday);
        var recovered = Assert.Single(_logs.Named("chat_guardrail.tally_recovered"));
        Assert.Contains("added 110 locally counted tokens", recovered.Message);
    }

    [Fact]
    public async Task AWriteThatLandsAfterItWasAbandoned_IsNeverCountedTwice()
    {
        // Regression for the live drill (2026-12-08): with INCRBY deltas, writes abandoned during a
        // Redis stall landed on recovery alongside their re-sends, over-counting 2.6x.
        _store.Hanging = true;
        _store.HangFor = TimeSpan.FromMilliseconds(400);
        var budget = Create(limit: 1000);
        await budget.RecordAsync(30, Caller);
        await budget.RecordAsync(40, Caller);

        _store.Hanging = false;
        await budget.RecordAsync(5, Caller);
        await Task.Delay(TimeSpan.FromMilliseconds(600)); // let the abandoned writes land

        Assert.Equal(75, _store.Total(Today));
        Assert.Equal(75, budget.TotalToday);
    }

    [Fact]
    public async Task AFailedRefresh_KeepsTheViewAndNeverThrows()
    {
        var budget = Create(limit: 1000);
        await budget.RecordAsync(10, Caller);
        _store.Failing = true;
        _clock.Advance(TimeSpan.FromSeconds(11));

        await budget.RefreshIfStaleAsync(Caller);

        Assert.Equal(10, budget.TotalToday);
    }

    [Theory]
    [InlineData(12, 0, 0, 0, 43200)]
    [InlineData(23, 0, 0, 0, 3600)]
    [InlineData(23, 59, 59, 500, 1)]
    [InlineData(23, 59, 59, 999, 1)]
    public void SecondsUntilReset_RoundsUp_AndIsAtLeastOne(int hour, int minute, int second, int millisecond, int expected)
    {
        _clock.UtcNow = new DateTimeOffset(2026, 6, 15, hour, minute, second, millisecond, TimeSpan.Zero);

        Assert.Equal(expected, Create().SecondsUntilReset());
    }
}
