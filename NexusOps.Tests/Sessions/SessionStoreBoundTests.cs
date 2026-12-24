using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Sessions;

/// <summary>021 FR-004, FR-005: every store call is bounded and never retried.</summary>
public class SessionStoreBoundTests
{
    private static readonly SessionOwner Owner = SessionOwner.For(TestCallers.Alice);
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private static (RedisConversationStore Store, InMemorySessionListStore List, CapturingLoggerProvider Logs, ConversationSessionOptions Options) Create(int boundMs)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = boundMs };
        var store = new RedisConversationStore(list, Options.Create(options), new Logger<RedisConversationStore>(logs));
        return (store, list, logs, options);
    }

    private static ConversationTurn T(string c) => new("user", c, DateTimeOffset.UtcNow);

    private static void AssertOneTimeout(CapturingLoggerProvider logs, int expected = 1)
    {
        var entries = logs.Named("session.degraded").ToList();
        Assert.Equal(expected, entries.Count);
        Assert.All(entries, e => Assert.Contains(e.State, p => p.Key == "ErrorCategory" && (string?)p.Value == "timeout"));
    }

    [Fact]
    public async Task AReadThatNeverAnswers_ReportsUnavailable_WithinTheBound()
    {
        var (store, list, logs, _) = Create(50);
        list.HangOn(SessionListOp.Read);

        var started = DateTime.UtcNow;
        var result = await store.GetHistoryAsync(Owner, "s").WaitAsync(Guard);

        Assert.Equal(HistoryOutcome.Unavailable, result.Outcome);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        AssertOneTimeout(logs);
        Assert.Equal(1, list.CallCount(SessionListOp.Read));
    }

    [Fact]
    public async Task ASaveThatNeverAnswers_ReturnsUnconfirmed_WithinTheBound()
    {
        var (store, list, logs, options) = Create(50);
        list.HangOn(SessionListOp.Append);

        var started = DateTime.UtcNow;
        var confirmed = await store.AppendTurnsAsync(Owner, "s", [T("u")], options).WaitAsync(Guard);

        Assert.False(confirmed);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        AssertOneTimeout(logs);
        Assert.Equal(1, list.CallCount(SessionListOp.Append));
    }

    [Fact]
    public async Task ADeleteThatNeverAnswers_IsBounded_AndLogged()
    {
        var (store, list, logs, _) = Create(50);
        list.HangOn(SessionListOp.Delete);

        var started = DateTime.UtcNow;
        var confirmed = await store.DeleteSessionAsync(Owner, "s").WaitAsync(Guard);

        Assert.False(confirmed);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        AssertOneTimeout(logs);
        Assert.Equal(1, list.CallCount(SessionListOp.Delete));
    }

    [Fact]
    public async Task ACutOffCall_IsNeverRetried()
    {
        var (store, list, _, options) = Create(50);
        list.HangOn(SessionListOp.Read);
        list.HangOn(SessionListOp.Append);
        list.HangOn(SessionListOp.Delete);

        await store.GetHistoryAsync(Owner, "s").WaitAsync(Guard);
        await store.AppendTurnsAsync(Owner, "s", [T("u")], options).WaitAsync(Guard);
        Assert.False(await store.DeleteSessionAsync(Owner, "s").WaitAsync(Guard));
        await Task.Delay(100);

        Assert.Equal(1, list.CallCount(SessionListOp.Read));
        Assert.Equal(1, list.CallCount(SessionListOp.Append));
        Assert.Equal(1, list.CallCount(SessionListOp.Delete));
    }

    [Fact]
    public async Task AnAbandonedCall_ThatFaultsLater_IsObservedAndRaisesNothing()
    {
        var marker = new InvalidOperationException("late-" + Guid.NewGuid());
        var unobserved = 0;
        void Handler(object? _, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(x => ReferenceEquals(x, marker)))
                Interlocked.Increment(ref unobserved);
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            await AbandonThenFaultAsync(marker);

            // Nothing in this frame keeps the faulted task reachable, so a finalizer can report it
            // if BoundedStoreCall did not observe its exception.
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Equal(0, unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task AbandonThenFaultAsync(Exception marker)
    {
        var (store, list, _, options) = Create(50);
        list.HangOn(SessionListOp.Append);

        Assert.False(await store.AppendTurnsAsync(Owner, "s", [T("u")], options).WaitAsync(Guard));
        list.FaultHung(marker);
        await Task.Delay(50);
    }

    [Fact]
    public async Task AFoundRead_WhoseRefreshNeverAnswers_IsStillFound_WithinOneBound()
    {
        var (store, list, logs, options) = Create(50);
        await store.AppendTurnsAsync(Owner, "s", [T("u")], options);
        list.HangOn(SessionListOp.Refresh);

        var started = DateTime.UtcNow;
        var result = await store.GetHistoryAsync(Owner, "s").WaitAsync(Guard);

        Assert.Equal(HistoryOutcome.Found, result.Outcome);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        Assert.Empty(logs.Entries);
    }

    [Fact]
    public async Task AHealthyStore_UnderALargeBound_CutsNothingOff()
    {
        var (store, _, logs, options) = Create(30000);

        Assert.True(await store.AppendTurnsAsync(Owner, "s", [T("u")], options).WaitAsync(Guard));
        Assert.Equal(HistoryOutcome.Found, (await store.GetHistoryAsync(Owner, "s").WaitAsync(Guard)).Outcome);
        Assert.True(await store.DeleteSessionAsync(Owner, "s").WaitAsync(Guard));

        // The one entry a healthy store may log: the confirmed deletion (025 D14).
        var ended = Assert.Single(logs.Entries);
        Assert.Equal("session.ended", ended.Message.Split(' ')[0]);
        Assert.Equal(true, ended.State.First(p => p.Key == "Removed").Value);
    }

    [Fact]
    public async Task AChatOnAStalledStore_CompletesNormally_KeepingTheCallersId()
    {
        var (store, list, logs, options) = Create(50);
        foreach (var op in Enum.GetValues<SessionListOp>()) list.HangOn(op);
        var agent = FakeAgent.Echoing("hello");
        var service = new AgentService(agent, store, Options.Create(options), NullLogger<AgentService>.Instance, NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);
        var id = Guid.NewGuid().ToString();

        var started = DateTime.UtcNow;
        var (response, sessionId, _, _) = await service.SendAsync("hi", id, TestCallers.Alice).WaitAsync(Guard);

        Assert.Equal("hello", response);
        Assert.Equal(id, sessionId);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        AssertOneTimeout(logs, 2);
    }

    [Fact]
    public async Task ACancelledRead_Propagates_AndIsNotLogged()
    {
        var (store, list, logs, _) = Create(30000);
        list.HangOn(SessionListOp.Read);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        var started = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetHistoryAsync(Owner, "s", cts.Token).WaitAsync(Guard));

        Assert.True(DateTime.UtcNow - started < Ceiling);
        Assert.Empty(logs.Entries);
    }

    [Fact]
    public async Task ACancelledDelete_IsNotLogged()
    {
        // FR-009: a caller's cancellation is not a store fault, on a delete as on a read.
        var (store, list, logs, _) = Create(30000);
        list.HangOn(SessionListOp.Delete);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        var started = DateTime.UtcNow;
        var confirmed = await store.DeleteSessionAsync(Owner, "s", cts.Token).WaitAsync(Guard);

        Assert.False(confirmed);
        Assert.True(DateTime.UtcNow - started < Ceiling);
        Assert.Empty(logs.Entries);
    }
}
