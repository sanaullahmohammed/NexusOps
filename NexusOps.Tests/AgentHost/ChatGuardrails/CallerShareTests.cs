using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.Sessions;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 043 US1 (FR-001 to FR-007, FR-021): the count of each caller beside the shared one. A stand-in
/// for the store that keeps values like the Redis script, and a clock that the test moves.
/// </summary>
public class CallerShareTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly SessionOwner Alice = SessionOwner.For(TestCallers.Alice);
    private static readonly SessionOwner Bob = SessionOwner.For(TestCallers.Bob);
    private static readonly SessionOwner Carol = SessionOwner.For(TestCallers.Carol);

    private readonly FakeTokenTallyStore _store = new();
    private readonly ManualTimeProvider _clock = new(Noon);
    private readonly CapturingLoggerProvider _logs = new();

    /// <summary>One AgentHost instance: a share of 100 of a shared budget of 1000.</summary>
    private DailyTokenBudget Create(long limit = 1000, long? share = 100) =>
        new(_store,
            Options.Create(new ChatGuardrailOptions { DailyTokenLimit = limit, PerCallerDailyTokenLimit = share }),
            _clock,
            new ChatGuardrailMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>()),
            _logs);

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"not within 10 s: {what}");
            await Task.Delay(10);
        }
    }

    // ---- the share ----

    [Fact]
    public async Task ACallerIsExhaustedAtTheirShare_AndNobodyElseIs()
    {
        var budget = Create();

        await budget.RecordAsync(99, Alice);
        Assert.False(budget.IsCallerExhausted(Alice));
        await budget.RecordAsync(1, Alice);

        Assert.True(budget.IsCallerExhausted(Alice));
        Assert.False(budget.IsCallerExhausted(Bob));
        Assert.False(budget.IsExhausted());
        Assert.Equal(100, _store.Total(Today));
        Assert.Equal(100, _store.Total(Today, Alice));
        Assert.Equal(0, _store.Total(Today, Bob));
    }

    [Fact]
    public async Task WithoutASetting_TheShareIsHalfOfTheBudget()
    {
        var budget = Create(limit: 80, share: null);

        await budget.RecordAsync(39, Alice);
        Assert.False(budget.IsCallerExhausted(Alice));
        await budget.RecordAsync(1, Alice);
        Assert.True(budget.IsCallerExhausted(Alice));
    }

    [Fact]
    public async Task EveryKindOfChat_IsChargedToItsCaller()
    {
        var budget = new RecordingDailyTokenBudget();
        AgentService Service(FakeAgent agent) => new(agent, new FakeConversationStore(),
            Options.Create(new NexusOps.AgentHost.Configuration.ConversationSessionOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentService>.Instance, budget,
            new NexusOps.AgentHost.Authentication.CallerContext(), NoOpPendingApprovalReader.Instance);

        await Service(FakeAgent.Echoing()).SendAsync("hello", null, TestCallers.Alice);
        await Assert.ThrowsAsync<AgentInvocationException>(() => Service(FakeAgent.Failing()).SendAsync("hello", null, TestCallers.Bob));
        using var hungUp = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(new FakeAgent(_ => { hungUp.Cancel(); throw new OperationCanceledException(hungUp.Token); }))
                .SendAsync("hello", null, TestCallers.Carol, hungUp.Token));

        Assert.Equal([Alice, Bob, Carol], budget.ChargedTo);
        Assert.All(budget.Charges, c => Assert.True(c > 0));
    }

    // ---- several instances, a restart, a new day ----

    [Fact]
    public async Task TwoInstances_CountOneCallerTogether()
    {
        var first = Create();
        var second = Create();
        await first.RecordAsync(60, Alice);

        await second.RecordAsync(40, Alice);
        Assert.True(second.IsCallerExhausted(Alice));

        // The first instance learns it at its next look, 10 seconds after its last one.
        Assert.False(first.IsCallerExhausted(Alice));
        _clock.Advance(TimeSpan.FromSeconds(10));
        await first.RefreshIfStaleAsync(Alice);
        Assert.True(first.IsCallerExhausted(Alice));
        Assert.Equal(100, _store.Total(Today, Alice));
    }

    [Fact]
    public async Task ANewInstance_KnowsTheUseBeforeTheFirstChat_ForEachCaller()
    {
        await Create().RecordAsync(100, Alice);
        var restarted = Create();

        await restarted.RefreshIfStaleAsync(Bob);
        Assert.False(restarted.IsCallerExhausted(Bob));

        // Alice is new to this instance, although it has just looked at the shared count.
        await restarted.RefreshIfStaleAsync(Alice);
        Assert.True(restarted.IsCallerExhausted(Alice));
    }

    [Fact]
    public async Task AFreshView_IsNotReadAgain_ForTheSameCaller()
    {
        var budget = Create();
        await budget.RefreshIfStaleAsync(Alice);
        await budget.RefreshIfStaleAsync(Alice);

        Assert.Equal(1, _store.CallerPublishCount);
        Assert.Equal(1, _store.PublishCount);
    }

    [Fact]
    public async Task ANewUtcDay_StartsAtZero_AndAChatThatEndsAfterMidnightCountsForIt()
    {
        var budget = Create();
        await budget.RecordAsync(100, Alice);

        _clock.Advance(TimeSpan.FromHours(12));
        Assert.False(budget.IsCallerExhausted(Alice));

        await budget.RecordAsync(30, Alice);
        Assert.Equal(100, _store.Total(Today, Alice));
        Assert.Equal(30, _store.Total(Today.AddDays(1), Alice));
        Assert.Equal(30, _store.Total(Today.AddDays(1)));
    }

    [Fact]
    public async Task AReplyThatArrivesAfterMidnight_ChangesNothingInTheNewDay()
    {
        _store.Set(Today, 900);
        _store.Set(Today, Alice, 90);
        var budget = Create();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.BeforeReply = _ => hold.Task;

        var charge = budget.RecordAsync(10, Alice);
        _clock.Advance(TimeSpan.FromHours(12));
        Assert.Equal(0, budget.TotalToday);
        hold.SetResult();
        await charge;

        Assert.Equal(0, budget.TotalToday);
        Assert.False(budget.IsCallerExhausted(Alice));
    }

    // ---- an outage ----

    [Fact]
    public async Task DuringAnOutage_EachCallerIsCountedLocally_AndAllCountsAreWrittenAfterIt()
    {
        var budget = Create();
        _store.Failing = true;
        await budget.RecordAsync(100, Alice);
        await budget.RecordAsync(20, Bob);
        Assert.True(budget.IsCallerExhausted(Alice));
        Assert.False(budget.IsCallerExhausted(Bob));

        // Alice is refused now and charges nothing more. Carol's chat finds the store working again.
        _store.Failing = false;
        await budget.RecordAsync(5, Carol);

        await Eventually(() => _store.Total(Today, Alice) == 100 && _store.Total(Today, Bob) == 20, "the callers' counts are written");
        Assert.Equal(5, _store.Total(Today, Carol));
        Assert.Equal(125, _store.Total(Today));
    }

    [Fact]
    public async Task AHangingStore_CostsOneLimit_NotTwo()
    {
        _store.Hanging = true;
        var budget = Create();

        var watch = Stopwatch.StartNew();
        await budget.RefreshIfStaleAsync(Alice);

        // Two calls of 250 ms each, sent together.
        Assert.InRange(watch.ElapsedMilliseconds, 200, 450);
    }

    [Fact]
    public async Task IfOneOfTheTwoWritesFails_ItIsReportedOnce_NotBackAndForth()
    {
        var budget = Create();
        _store.FailingForCallers = true;
        await budget.RecordAsync(1, Alice);
        await budget.RecordAsync(1, Alice);
        await budget.RecordAsync(1, Bob);

        Assert.Single(_logs.Named("chat_guardrail.tally_degraded"));
        Assert.Empty(_logs.Named("chat_guardrail.tally_recovered"));
        // The part that worked is used.
        Assert.Equal(3, _store.Total(Today));

        _store.FailingForCallers = false;
        await budget.RecordAsync(1, Bob);

        Assert.Single(_logs.Named("chat_guardrail.tally_degraded"));
        Assert.Single(_logs.Named("chat_guardrail.tally_recovered"));
        await Eventually(() => _store.Total(Today, Alice) == 2, "Alice's count is written");
        Assert.Equal(2, _store.Total(Today, Bob));
    }

    // ---- a store that lost its data ----

    [Fact]
    public async Task AfterTheStoreLostItsData_EveryCountOfThisInstanceIsPutBack()
    {
        var budget = Create();
        await budget.RecordAsync(100, Alice);
        await budget.RecordAsync(20, Bob);
        _store.LoseEverything();

        await budget.RecordAsync(5, Carol);

        Assert.Equal(125, _store.Total(Today));
        await Eventually(() => _store.Total(Today, Alice) == 100 && _store.Total(Today, Bob) == 20, "the callers' counts are back");
        Assert.True(budget.IsCallerExhausted(Alice));
    }

    [Fact]
    public async Task PuttingTheCountsBack_HoldsUpNoChat()
    {
        var budget = Create();
        await budget.RecordAsync(100, Alice);
        for (var i = 0; i < 20; i++)
        {
            await budget.RecordAsync(1, SessionOwner.For(TestCallers.Bob with { Subject = "caller-" + i }));
        }
        _store.LoseEverything();
        // From now on every reply for a caller other than Carol takes a while.
        _store.BeforeReply = caller => caller is null || caller.Equals(Carol) ? Task.CompletedTask : Task.Delay(100);

        var watch = Stopwatch.StartNew();
        await budget.RecordAsync(5, Carol);

        Assert.True(watch.ElapsedMilliseconds < 100, $"the chat waited {watch.ElapsedMilliseconds} ms");
        await Eventually(() => _store.Total(Today, Alice) == 100, "Alice's count is back");
    }

    [Fact]
    public async Task TwoChargesThatOverlap_AreNotTakenForALoss()
    {
        var budget = Create();
        await budget.RecordAsync(10, Bob);
        await budget.RecordAsync(10, Alice);

        // The first charge is applied, but its reply is held back until the second one is done.
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.BeforeReply = _ => hold.Task;
        var slow = budget.RecordAsync(10, Alice);
        _store.BeforeReply = null;
        await budget.RecordAsync(10, Alice);
        var before = _store.CallerPublishCount;
        hold.SetResult();
        await slow;
        await Task.Delay(100);

        Assert.Equal(before, _store.CallerPublishCount); // Bob's count was not written again
        Assert.Equal(30, _store.Total(Today, Alice));
    }

    [Fact]
    public async Task RepliesOutOfOrder_NeverLowerACount()
    {
        var budget = Create();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Set(Today, Alice, 10);
        _store.BeforeReply = _ => hold.Task;
        var early = budget.RecordAsync(1, Alice); // reads 10 of the other instances
        _store.BeforeReply = null;
        _store.Set(Today, Alice, 98);
        await budget.RecordAsync(1, Alice); // reads 98
        Assert.True(budget.IsCallerExhausted(Alice));

        hold.SetResult();
        await early;

        Assert.True(budget.IsCallerExhausted(Alice));
    }

    // ---- nothing names a caller ----

    [Fact]
    public async Task KeysFieldsAndLog_HoldNoNameIssuerOrSubject()
    {
        var caller = TestCallers.Alice with { Issuer = "https://issuer.example", Subject = "subject-7", DisplayName = "Alice Example" };
        var budget = Create();
        await budget.RecordAsync(10, SessionOwner.For(caller));
        _store.Failing = true;
        await budget.RecordAsync(10, SessionOwner.For(caller));
        _store.Failing = false;
        await budget.RecordAsync(10, SessionOwner.For(caller));

        var written = _store.Contents() + string.Join('\n', _logs.Entries.Select(e => e.Message + e.Exception + string.Join(' ', e.State)));

        Assert.Contains($"nexusops:chat-tokens:2026-06-15:{SessionOwner.For(caller)}", written);
        foreach (var secret in new[] { "issuer.example", "subject-7", "Alice", "Example" })
        {
            Assert.DoesNotContain(secret, written);
        }
        // The digest is for the store only.
        Assert.All(_logs.Entries, e => Assert.DoesNotContain(SessionOwner.For(caller).ToString(), e.Message));
    }

    [Fact]
    public void TheSharedKey_IsUnchanged() =>
        Assert.Equal("nexusops:chat-tokens:2026-06-15", RedisTokenTallyStore.KeyFor(Today, null).ToString());
}
