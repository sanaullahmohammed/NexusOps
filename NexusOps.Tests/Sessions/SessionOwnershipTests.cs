using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Sessions;

/// <summary>
/// 025 FR-011 to FR-013, SC-004: a session belongs to the caller who started it. Another caller's
/// identifier reads as missing, and a v2 key is never touched.
/// </summary>
public class SessionOwnershipTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly SessionOwner Alice = SessionOwner.For(TestCallers.Alice);
    private static readonly SessionOwner Bob = SessionOwner.For(TestCallers.Bob);

    private static string KeyOf(SessionOwner owner, string id) => $"nexusops:session:v3:{owner}:{id}";

    private sealed record Rig(AgentService Service, FakeAgent Agent, InMemorySessionListStore List, CapturingLoggerProvider Logs, RedisConversationStore Store, ConversationSessionOptions Options);

    private static Rig Create(int boundMs = 30000)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = boundMs };
        var store = new RedisConversationStore(list, Options.Create(options), new Logger<RedisConversationStore>(logs));
        var agent = FakeAgent.Echoing("reply");
        var service = new AgentService(agent, store, Options.Create(options), new Logger<AgentService>(logs), NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);
        return new Rig(service, agent, list, logs, store, options);
    }

    [Fact]
    public async Task ABobWhoPresentsAlicesIdentifier_GetsANewSession_AndAliceIsUntouched()
    {
        var r = Create();
        var (_, aliceId, _, _) = await r.Service.SendAsync("alice secret", null, TestCallers.Alice);
        var key = KeyOf(Alice, aliceId);
        var before = r.List.ElementsOf(key);
        var ttl = r.List.TtlOf(key);
        var callsBefore = r.List.Calls.Count;

        var (_, bobId, _, _) = await r.Service.SendAsync("bob asks", aliceId, TestCallers.Bob);

        Assert.NotEqual(aliceId, bobId);
        // The model got only Bob's own prompt.
        var only = Assert.Single(r.Agent.LastMessages);
        Assert.Equal("bob asks", only.Text);
        Assert.DoesNotContain(r.Agent.LastMessages, m => m.Text.Contains("alice secret"));
        // Alice's list and its TTL are unchanged, and nothing Bob did touched her key.
        Assert.Equal(before, r.List.ElementsOf(key));
        Assert.Equal(ttl, r.List.TtlOf(key));
        Assert.DoesNotContain(r.List.Calls.Skip(callsBefore), c => c.Key == key && c.Op != SessionListOp.Read);
        Assert.Equal(2, r.List.ElementsOf(KeyOf(Bob, bobId)).Count);

        // Alice's next turn sees her full history.
        var (_, again, _, _) = await r.Service.SendAsync("alice again", aliceId, TestCallers.Alice);
        Assert.Equal(aliceId, again);
        Assert.Equal(3, r.Agent.LastMessages.Count);
        Assert.Equal("alice secret", r.Agent.LastMessages[0].Text);
    }

    [Fact]
    public async Task WhenTheStoreIsDown_ThenRecovers_BobsTurnLandsUnderBobOnly()
    {
        var r = Create(boundMs: 50);
        var aliceId = Guid.NewGuid().ToString();
        r.List.SeedRaw(KeyOf(Alice, aliceId), TimeSpan.FromMinutes(7),
            """{"role":"user","content":"alice earlier","timestamp":"2026-12-08T00:00:00+00:00"}""");
        var aliceBefore = r.List.ElementsOf(KeyOf(Alice, aliceId));
        r.List.HangOn(SessionListOp.Read);

        // The read is cut off, so the presented identifier is kept and the turn runs statelessly.
        var task = r.Service.SendAsync("bob asks", aliceId, TestCallers.Bob);
        // The save happens after the model call; recover before it by recovering as soon as the model has run.
        while (r.Agent.CallCount == 0) await Task.Delay(1);
        r.List.Recover(SessionListOp.Read);
        var (_, id, _, _) = await task.WaitAsync(Guard);

        Assert.Equal(aliceId, id);
        Assert.Single(r.Agent.LastMessages);
        Assert.Equal(2, r.List.ElementsOf(KeyOf(Bob, aliceId)).Count);
        Assert.Equal(aliceBefore, r.List.ElementsOf(KeyOf(Alice, aliceId)));
        Assert.Equal(TimeSpan.FromMinutes(7), r.List.TtlOf(KeyOf(Alice, aliceId)));
        Assert.DoesNotContain(r.List.Calls, c => c.Op == SessionListOp.Append && c.Key == KeyOf(Alice, aliceId));
    }

    [Fact]
    public async Task TwoCallersSavingOnTheSameIdentifier_LandInTwoDifferentKeys()
    {
        var r = Create();
        var id = Guid.NewGuid().ToString();
        ConversationTurn T(string c) => new("user", c, DateTimeOffset.UtcNow);

        await Task.WhenAll(
            r.Store.AppendTurnsAsync(Alice, id, [T("a1"), T("a2")], r.Options),
            r.Store.AppendTurnsAsync(Bob, id, [T("b1"), T("b2")], r.Options));

        Assert.Equal(2, r.List.ElementsOf(KeyOf(Alice, id)).Count);
        Assert.Equal(2, r.List.ElementsOf(KeyOf(Bob, id)).Count);
        Assert.All(r.List.ElementsOf(KeyOf(Alice, id)), e => Assert.Contains("a", e));
        Assert.All(r.List.ElementsOf(KeyOf(Bob, id)), e => Assert.Contains("b", e));
    }

    [Fact]
    public async Task AV2KeyWithTheSameIdentifier_IsNeverReadWrittenOrDeleted()
    {
        var r = Create();
        var id = Guid.NewGuid().ToString();
        var v2 = $"nexusops:session:v2:{id}";
        r.List.SeedRaw(v2, TimeSpan.FromMinutes(4), """{"role":"user","content":"old","timestamp":"2026-12-08T00:00:00+00:00"}""");

        var (_, newId, _, _) = await r.Service.SendAsync("hello", id, TestCallers.Alice);
        await r.Service.SendAsync("again", newId, TestCallers.Alice);
        await r.Store.DeleteSessionAsync(Alice, id);

        Assert.DoesNotContain(r.List.Calls, c => c.Key == v2);
        Assert.Single(r.List.ElementsOf(v2));
        Assert.Equal(TimeSpan.FromMinutes(4), r.List.TtlOf(v2));
    }

    [Fact]
    public async Task ATurnOnSomeoneElsesIdentifier_LogsNothingAboutTheMismatch()
    {
        var r = Create();
        var (_, aliceId, _, _) = await r.Service.SendAsync("hi", null, TestCallers.Alice);
        var entriesBefore = r.Logs.Entries.Count;

        await r.Service.SendAsync("bob asks", aliceId, TestCallers.Bob);

        var added = r.Logs.Entries.Skip(entriesBefore).ToList();
        Assert.DoesNotContain(added, e => e.Message.StartsWith("session.degraded", StringComparison.Ordinal));
        Assert.DoesNotContain(added, e => e.Message.Contains(SessionLogToken.For(aliceId), StringComparison.Ordinal)
                                          && !e.Message.StartsWith("session.", StringComparison.Ordinal));
        // Bob's turn logs only what any new session logs: it minted one.
        Assert.DoesNotContain(added, e => e.Message.Contains("mismatch", StringComparison.OrdinalIgnoreCase)
                                          || e.Message.Contains("owner", StringComparison.OrdinalIgnoreCase)
                                          || e.Message.Contains("foreign", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(added, e => e.Message.Contains(SessionLogToken.For(aliceId), StringComparison.Ordinal));
    }
}
