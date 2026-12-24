using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Sessions;

/// <summary>
/// Covers 003 FR-009 to FR-012: which session a request belongs to, and what survives a store outage.
/// </summary>
public class AgentServiceTests
{
    private const string CallerSessionId = "11111111-2222-3333-4444-555555555555";

    private static AgentService Create(FakeConversationStore store, FakeAgent? agent = null) =>
        new(agent ?? FakeAgent.Echoing(),
            store,
            Options.Create(new ConversationSessionOptions()),
            NullLogger<AgentService>.Instance,
            NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);

    private static ConversationTurn Turn(string content, string role = "user") =>
        new(role, content, DateTimeOffset.UtcNow);

    // ---- FR-009: a store outage must not rotate the caller's session ----

    [Fact]
    public async Task WhenStoreIsUnavailable_TheCallersSessionIdIsPreserved()
    {
        var store = new FakeConversationStore { IsUnavailable = true };

        var (_, sessionId, _, _) = await Create(store).SendAsync("hello", CallerSessionId, TestCallers.Alice);

        Assert.Equal(CallerSessionId, sessionId);
    }

    [Fact]
    public async Task WhenStoreIsUnavailable_TheSessionIdIsStableAcrossManyRequests()
    {
        var store = new FakeConversationStore { IsUnavailable = true };
        var service = Create(store);

        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var (_, id, _, _) = await service.SendAsync($"message {i}", CallerSessionId, TestCallers.Alice);
            ids.Add(id);
        }

        Assert.All(ids, id => Assert.Equal(CallerSessionId, id));
    }

    [Fact]
    public async Task WhenStoreIsUnavailable_TheTurnIsProcessedWithoutHistory()
    {
        var store = new FakeConversationStore { IsUnavailable = true };
        store.Seed(CallerSessionId, Turn("an earlier turn"));
        var agent = FakeAgent.Echoing();

        await Create(store, agent).SendAsync("hello", CallerSessionId, TestCallers.Alice);

        // Only the new user message reaches the agent — history could not be read.
        Assert.Single(agent.LastMessages);
    }

    [Fact]
    public async Task WhenSessionIsGenuinelyMissing_ANewIdIsMinted()
    {
        var store = new FakeConversationStore();   // reachable, holds nothing

        var (_, sessionId, _, _) = await Create(store).SendAsync("hello", CallerSessionId, TestCallers.Alice);

        Assert.NotEqual(CallerSessionId, sessionId);
        Assert.True(Guid.TryParse(sessionId, out _));
    }

    [Fact]
    public async Task WhenSessionExists_TheIdAndHistoryAreBothPreserved()
    {
        var store = new FakeConversationStore();
        store.Seed(CallerSessionId, Turn("first"), Turn("second", "assistant"));
        var agent = FakeAgent.Echoing();

        var (_, sessionId, _, _) = await Create(store, agent).SendAsync("third", CallerSessionId, TestCallers.Alice);

        Assert.Equal(CallerSessionId, sessionId);
        Assert.Equal(3, agent.LastMessages.Count);   // two restored turns plus the new one
    }

    // ---- 025 FR-013: every store call carries the caller's owner ----

    [Fact]
    public async Task EveryStoreCall_CarriesTheCallersOwner()
    {
        var store = new FakeConversationStore();
        store.Seed(CallerSessionId, Turn("first"), Turn("second", "assistant"));

        await Create(store).SendAsync("third", CallerSessionId, TestCallers.Alice);

        Assert.True(store.Owners.Count >= 2);   // the read and the save
        Assert.All(store.Owners, o => Assert.Equal(SessionOwner.For(TestCallers.Alice), o));
    }

    // ---- FR-010: a new session must not perform a guaranteed-miss read ----

    [Fact]
    public async Task WhenNoSessionIdIsSupplied_TheStoreIsNotQueried()
    {
        var store = new FakeConversationStore();

        var (_, sessionId, _, _) = await Create(store).SendAsync("hello", sessionId: null, caller: TestCallers.Alice);

        Assert.Equal(0, store.GetCallCount);
        Assert.True(Guid.TryParse(sessionId, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnAbsentOrBlankSessionId_MintsWithoutReading(string? supplied)
    {
        var store = new FakeConversationStore();

        var (_, sessionId, _, _) = await Create(store).SendAsync("hello", supplied, TestCallers.Alice);

        Assert.Equal(0, store.GetCallCount);
        Assert.False(string.IsNullOrWhiteSpace(sessionId));
    }

    // ---- FR-011: the failure path must return the session the turn was written under ----

    [Fact]
    public async Task WhenTheAgentFails_TheExceptionCarriesTheSessionId()
    {
        var store = new FakeConversationStore();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("hello", sessionId: null, caller: TestCallers.Alice));

        Assert.False(string.IsNullOrWhiteSpace(ex.SessionId));
        Assert.True(Guid.TryParse(ex.SessionId, out _));
    }

    [Fact]
    public async Task WhenTheAgentFails_TheUserTurnIsReachableUnderTheReturnedSessionId()
    {
        var store = new FakeConversationStore();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("the prompt worth keeping", sessionId: null, caller: TestCallers.Alice));

        // 002 FR-005: the user turn is persisted. It is only useful if the caller learns where.
        var persisted = store.TurnsFor(ex.SessionId);
        Assert.Equal("the prompt worth keeping", Assert.Single(persisted).Content);
    }

    [Fact]
    public async Task WhenTheAgentFails_TheFailedAssistantTurnIsNotPersisted()
    {
        var store = new FakeConversationStore();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("hello", sessionId: null, caller: TestCallers.Alice));

        Assert.DoesNotContain(store.TurnsFor(ex.SessionId), t => t.Role == "assistant");
    }

    [Fact]
    public async Task WhenTheAgentFails_TheOriginalCauseIsPreserved()
    {
        var store = new FakeConversationStore();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing("upstream exploded")).SendAsync("hello", sessionId: null, caller: TestCallers.Alice));

        Assert.Equal("upstream exploded", ex.InnerException?.Message);
    }

    // ---- Cancellation must not be laundered into a session or an agent failure ----

    [Fact]
    public async Task WhenTheCallerDisconnects_TheUserTurnIsStillPersisted()
    {
        // Regression: the failure-path write used the request's token. On a client disconnect that
        // token is already cancelled, so the write was silently dropped — 002 FR-005 did nothing,
        // and the swallowed cancellation surfaced as a session.degraded warning blaming Redis.
        var store = new FakeConversationStore();
        using var cts = new CancellationTokenSource();
        var agent = new FakeAgent(_ => throw new InvalidOperationException("boom"));

        await cts.CancelAsync();
        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, agent).SendAsync("must survive", null, TestCallers.Alice, cts.Token));

        Assert.Equal("must survive", Assert.Single(store.TurnsFor(ex.SessionId)).Content);
    }

    [Fact]
    public async Task WhenTheCallerDisconnectsMidRun_CancellationIsNotReportedAsAnAgentFailure()
    {
        var store = new FakeConversationStore();
        using var cts = new CancellationTokenSource();
        var agent = new FakeAgent(_ => throw new OperationCanceledException(cts.Token));
        await cts.CancelAsync();

        // A hang-up is not a 500-worthy agent failure; it must surface as cancellation.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create(store, agent).SendAsync("hello", null, TestCallers.Alice, cts.Token));
    }

    [Fact]
    public async Task WhenTheCallerDisconnectsAfterTheModelReplies_BothTurnsAreStillPersisted()
    {
        // The model call has already been paid for; discarding the exchange because the caller
        // stopped listening loses it for no benefit.
        var store = new FakeConversationStore();
        using var cts = new CancellationTokenSource();

        var (_, sessionId, _, _) = await Create(store, FakeAgent.Echoing("answer"))
            .SendAsync("question", null, TestCallers.Alice, cts.Token);
        await cts.CancelAsync();

        Assert.Equal(2, store.TurnsFor(sessionId).Count);
    }

    // ---- Malformed identifiers (002 FR-007) ----

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("../../etc/passwd")]
    [InlineData("nexusops:session:*")]
    [InlineData("11111111222233334444555555555555")]          // unhyphenated — not the published format
    [InlineData("{11111111-2222-3333-4444-555555555555}")]     // braced — not the published format
    public async Task AMalformedSessionId_StartsAFreshSessionAndIsNeverEchoedBack(string malformed)
    {
        var store = new FakeConversationStore();

        var (_, sessionId, _, _) = await Create(store).SendAsync("hello", malformed, TestCallers.Alice);

        Assert.NotEqual(malformed, sessionId);
        Assert.True(Guid.TryParseExact(sessionId, "D", out _));
    }

    [Fact]
    public async Task AMalformedSessionId_NeverReachesTheStore()
    {
        var store = new FakeConversationStore();

        await Create(store).SendAsync("hello", "'; DROP TABLE sessions; --", TestCallers.Alice);

        Assert.Equal(0, store.GetCallCount);
        Assert.DoesNotContain(store.AppendedTo, id => id.Contains("DROP TABLE"));
    }

    // ---- Happy path ----

    [Fact]
    public async Task OnSuccess_BothTurnsArePersistedUnderTheActiveSession()
    {
        var store = new FakeConversationStore();

        var (response, sessionId, _, _) = await Create(store, FakeAgent.Echoing("the answer")).SendAsync("the question", null, TestCallers.Alice);

        Assert.Equal("the answer", response);
        var turns = store.TurnsFor(sessionId);
        Assert.Equal(2, turns.Count);
        Assert.Equal("user", turns[0].Role);
        Assert.Equal("assistant", turns[1].Role);
    }

    // ---- 021 FR-013: report only a confirmed save ----

    private static AgentService Create(FakeConversationStore store, FakeAgent agent, ILogger<AgentService> logger, IDailyTokenBudget? budget = null) =>
        new(agent, store, Options.Create(new ConversationSessionOptions()), logger, budget ?? NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task OnSuccess_HistorySavedIsLogged_OnlyWhenTheStoreConfirms(bool confirm, int expected)
    {
        var provider = new CapturingLoggerProvider();
        var store = new FakeConversationStore { ConfirmSaves = confirm };

        await Create(store, FakeAgent.Echoing(), new Logger<AgentService>(provider)).SendAsync("hello", null, TestCallers.Alice);

        Assert.Equal(expected, provider.Named("session.history_saved").Count());
    }

    [Fact]
    public async Task WhenTheAgentFails_AndTheSaveIsConfirmed_PromptRecordedIsTrue()
    {
        var store = new FakeConversationStore();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("hello", null, TestCallers.Alice));

        Assert.True(ex.PromptRecorded);
    }

    [Fact]
    public async Task WhenTheAgentFails_AndTheSaveIsNotConfirmed_PromptRecordedIsFalse()
    {
        var provider = new CapturingLoggerProvider();
        var store = new FakeConversationStore { ConfirmSaves = false };

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing(), new Logger<AgentService>(provider)).SendAsync("hello", CallerSessionId, TestCallers.Alice));

        Assert.False(ex.PromptRecorded);
        Assert.Empty(provider.Named("session.history_saved"));
        Assert.NotNull(ex.SessionId);   // the id is still returned, whatever the save did
    }

    [Fact]
    public async Task WhenTheAgentFails_AndTheSaveIsNotConfirmed_TheCallersSessionIdIsUnchanged()
    {
        var store = new FakeConversationStore { ConfirmSaves = false };
        store.Seed(CallerSessionId, Turn("earlier"));

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("hello", CallerSessionId, TestCallers.Alice));

        Assert.Equal(CallerSessionId, ex.SessionId);
    }

    [Fact]
    public async Task WhenTheAgentFails_AndTheStoreIsUnavailable_PromptRecordedIsFalse()
    {
        var store = new FakeConversationStore { IsUnavailable = true };

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(
            () => Create(store, FakeAgent.Failing()).SendAsync("hello", CallerSessionId, TestCallers.Alice));

        Assert.False(ex.PromptRecorded);
        Assert.Equal(CallerSessionId, ex.SessionId);
    }

    [Fact]
    public async Task ACancelledHistoryRead_EndsTheTurn_ChargingAndSavingNothing()
    {
        var store = new FakeConversationStore { HonourCancellation = true };
        store.Seed(CallerSessionId, Turn("earlier"));
        var agent = FakeAgent.Echoing();
        var budget = new RecordingDailyTokenBudget();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create(store, agent, NullLogger<AgentService>.Instance, budget).SendAsync("hello", CallerSessionId, TestCallers.Alice, cts.Token));

        Assert.Equal(0, agent.CallCount);
        Assert.Empty(budget.Charges);
        Assert.Empty(store.AppendedTo);
    }
}
