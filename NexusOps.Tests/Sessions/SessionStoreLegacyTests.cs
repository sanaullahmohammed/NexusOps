using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using StackExchange.Redis;

namespace NexusOps.Tests.Sessions;

/// <summary>021 FR-008: legacy sessions and unreadable data read as expired, and are never refreshed.</summary>
public class SessionStoreLegacyTests
{
    private static readonly SessionOwner Owner = SessionOwner.For(TestCallers.Alice);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static string Current(SessionOwner owner, string id) => $"nexusops:session:v3:{owner}:{id}";
    private static string V2(string id) => $"nexusops:session:v2:{id}";
    private const string Valid = """{"role":"user","content":"SECRET-CONTENT","timestamp":"2026-12-08T00:00:00+00:00"}""";

    private static (RedisConversationStore Store, InMemorySessionListStore List, CapturingLoggerProvider Logs, ConversationSessionOptions Options) Create(int boundMs = 30000)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = boundMs };
        return (new RedisConversationStore(list, Options.Create(options), new Logger<RedisConversationStore>(logs)), list, logs, options);
    }

    private static object? Field(CapturingLoggerProvider.Entry e, string name) => e.State.First(p => p.Key == name).Value;

    private static void AssertSerialisationOnce(CapturingLoggerProvider logs, string id, bool loaded, int count)
    {
        var entry = Assert.Single(logs.Named("session.degraded"));
        Assert.Equal("serialisation", Field(entry, "ErrorCategory"));
        Assert.Equal(loaded, Field(entry, "HistoryLoadedBeforeFailure"));
        Assert.Equal(count, Field(entry, "TurnCountLoaded"));
        Assert.Equal(SessionLogToken.For(id), Field(entry, "SessionIdPrefix"));
        Assert.DoesNotContain("SECRET-CONTENT", entry.Message);
        Assert.DoesNotContain("not-json", entry.Message);
        Assert.All(entry.State, p => { Assert.DoesNotContain("SECRET-CONTENT", p.Value?.ToString() ?? ""); Assert.DoesNotContain("not-json", p.Value?.ToString() ?? ""); });
    }

    [Fact]
    public async Task ALegacySession_ReadsAsMissing_AndIsNeverTouched()
    {
        var (store, list, logs, _) = Create();
        var id = Guid.NewGuid().ToString();
        var legacy = $"nexusops:session:{id}";
        var v2 = V2(id);
        list.SeedRaw(legacy, TimeSpan.FromMinutes(2), """[{"role":"user","content":"x","timestamp":"2026-12-08T00:00:00+00:00"}]""");
        list.SeedRaw(v2, TimeSpan.FromMinutes(3), Valid);

        var result = await store.GetHistoryAsync(Owner, id);

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
        Assert.Empty(logs.Entries);
        Assert.DoesNotContain(list.Calls, c => c.Key == legacy || c.Key == v2);
        Assert.Equal(TimeSpan.FromMinutes(2), list.TtlOf(legacy));
        Assert.Equal(TimeSpan.FromMinutes(3), list.TtlOf(v2));
    }

    [Fact]
    public async Task AnUnreadableElement_ReadsAsMissing_AndLogsSerialisationOnce()
    {
        var (store, list, logs, _) = Create();
        var id = Guid.NewGuid().ToString();
        list.SeedRaw(Current(Owner, id), TimeSpan.FromMinutes(5), Valid, "not-json{");

        var result = await store.GetHistoryAsync(Owner, id);

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
        AssertSerialisationOnce(logs, id, loaded: true, count: 2);
    }

    [Fact]
    public async Task AnUnreadableSession_IsNeverRefreshed_AndIsDeleted()
    {
        var (store, list, _, _) = Create();
        var id = Guid.NewGuid().ToString();
        list.SeedRaw(Current(Owner, id), TimeSpan.FromMinutes(5), Valid, "not-json{");

        await store.GetHistoryAsync(Owner, id);

        Assert.Equal(0, list.CallCount(SessionListOp.Refresh));
        Assert.Equal(1, list.CallCount(SessionListOp.Delete));
        Assert.False(list.Exists(Current(Owner, id)));
    }

    [Fact]
    public async Task AnUnreadableSession_WhoseDeleteNeverAnswers_IsStillMissing_WithinTheBound()
    {
        var (store, list, logs, _) = Create(50);
        var id = Guid.NewGuid().ToString();
        list.SeedRaw(Current(Owner, id), TimeSpan.FromMinutes(5), "not-json{");
        list.HangOn(SessionListOp.Delete);

        var started = DateTime.UtcNow;
        var result = await store.GetHistoryAsync(Owner, id).WaitAsync(Guard);

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
        Assert.Single(logs.Named("session.degraded"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("""{"role":"system","content":"x","timestamp":"2026-12-08T00:00:00+00:00"}""")]
    [InlineData("""{"role":"user","timestamp":"2026-12-08T00:00:00+00:00"}""")]
    public async Task ElementsOfTheWrongShape_AreUnreadable(string element)
    {
        var (store, list, logs, _) = Create();
        var id = Guid.NewGuid().ToString();
        list.SeedRaw(Current(Owner, id), TimeSpan.FromMinutes(5), element);

        var result = await store.GetHistoryAsync(Owner, id);

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
        Assert.Equal("serialisation", Field(Assert.Single(logs.Named("session.degraded")), "ErrorCategory"));
    }

    [Fact]
    public async Task AWrongTypeKey_ReadsAsMissing()
    {
        var (store, list, logs, _) = Create();
        var id = Guid.NewGuid().ToString();
        list.SeedRaw(Current(Owner, id), TimeSpan.FromMinutes(5), Valid);
        list.FailOn(SessionListOp.Read, new RedisServerException("WRONGTYPE Operation against a key holding the wrong kind of value"));

        var result = await store.GetHistoryAsync(Owner, id);

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
        AssertSerialisationOnce(logs, id, loaded: false, count: 0);
        Assert.Equal(1, list.CallCount(SessionListOp.Delete));
        Assert.Equal(0, list.CallCount(SessionListOp.Refresh));
    }

    [Fact]
    public async Task AWrongTypeKey_OnSave_ReturnsUnconfirmed_AndLogsSerialisation()
    {
        var (store, list, logs, options) = Create();
        var id = Guid.NewGuid().ToString();
        list.FailOn(SessionListOp.Append, new RedisServerException("WRONGTYPE Operation against a key holding the wrong kind of value"));

        var confirmed = await store.AppendTurnsAsync(Owner, id, [new ConversationTurn("user", "SECRET-CONTENT", DateTimeOffset.UtcNow)], options);

        Assert.False(confirmed);
        AssertSerialisationOnce(logs, id, loaded: false, count: 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterALegacyOrUnreadableSession_TheNextTurnIsNormal(bool legacy)
    {
        var (store, list, logs, options) = Create();
        var oldId = Guid.NewGuid().ToString();
        if (legacy) list.SeedRaw($"nexusops:session:{oldId}", TimeSpan.FromMinutes(2), "[]");
        else list.SeedRaw(Current(Owner, oldId), TimeSpan.FromMinutes(2), "not-json{");
        var service = new AgentService(FakeAgent.Echoing("reply"), store, Options.Create(options),
            new Logger<AgentService>(logs), NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);

        var (_, newId, _, _) = await service.SendAsync("hello", oldId, TestCallers.Alice);

        Assert.NotEqual(oldId, newId);
        Assert.Equal(2, list.ElementsOf(Current(Owner, newId)).Count);
        Assert.DoesNotContain(list.Calls, c => c.Op == SessionListOp.Append && c.Key.EndsWith(oldId));
        var before = logs.Named("session.degraded").Count();

        var (_, again, _, _) = await service.SendAsync("second", newId, TestCallers.Alice);

        Assert.Equal(newId, again);
        Assert.Equal(before, logs.Named("session.degraded").Count());
        Assert.Equal(4, list.ElementsOf(Current(Owner, newId)).Count);
    }
}
