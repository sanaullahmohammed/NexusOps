using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using StackExchange.Redis;

namespace NexusOps.Tests.Sessions;

/// <summary>
/// Covers the turn-trimming and graceful-degradation behaviour specified by
/// 002 FR-008 and FR-010, against an in-memory cache rather than a live Redis.
/// </summary>
public class RedisConversationStoreTests
{
    private static readonly SessionOwner Owner = SessionOwner.For(TestCallers.Alice);
    private static readonly IOptions<ConversationSessionOptions> StoreOptions =
        Options.Create(new ConversationSessionOptions { StoreTimeoutMilliseconds = 30000 });

    private static RedisConversationStore CreateStore(InMemorySessionListStore list) =>
        new(list, StoreOptions, NullLogger<RedisConversationStore>.Instance);

    private static InMemorySessionListStore CreateCache() => new();

    private static InMemorySessionListStore Failing()
    {
        var list = new InMemorySessionListStore();
        var boom = new InvalidOperationException("simulated store outage");
        foreach (var op in Enum.GetValues<SessionListOp>())
            list.FailOn(op, boom);
        return list;
    }

    private static ConversationSessionOptions Options_(int maxTurns = 20) =>
        new() { MaxTurns = maxTurns, SlidingExpirationMinutes = 30 };

    private static ConversationTurn Turn(string content, string role = "user") =>
        new(role, content, DateTimeOffset.UtcNow);

    [Fact]
    public async Task GetHistory_ForUnknownSession_ReturnsEmpty()
    {
        var store = CreateStore(CreateCache());

        var history = (await store.GetHistoryAsync(Owner, "does-not-exist")).Turns;

        Assert.Empty(history);
    }

    [Fact]
    public async Task AppendTurns_RoundTripsContentAndOrder()
    {
        var store = CreateStore(CreateCache());

        await store.AppendTurnsAsync(Owner, "s1", [Turn("first"), Turn("second", "assistant")], Options_());
        var history = (await store.GetHistoryAsync(Owner, "s1")).Turns;

        Assert.Collection(history,
            t => { Assert.Equal("user", t.Role); Assert.Equal("first", t.Content); },
            t => { Assert.Equal("assistant", t.Role); Assert.Equal("second", t.Content); });
    }

    [Fact]
    public async Task AppendTurns_TrimsOldestFirst_WhenExceedingMaxTurns()
    {
        var store = CreateStore(CreateCache());
        var options = Options_(maxTurns: 4);

        for (var i = 1; i <= 6; i++)
        {
            await store.AppendTurnsAsync(Owner, "s1", [Turn($"turn-{i}")], options);
        }

        var history = (await store.GetHistoryAsync(Owner, "s1")).Turns;

        Assert.Equal(4, history.Count);
        Assert.Equal(["turn-3", "turn-4", "turn-5", "turn-6"], history.Select(t => t.Content));
    }

    [Fact]
    public async Task AppendTurns_TrimsInOnePass_WhenASingleAppendOverflows()
    {
        var store = CreateStore(CreateCache());
        var options = Options_(maxTurns: 3);

        await store.AppendTurnsAsync(Owner, 
            "s1",
            [Turn("a"), Turn("b"), Turn("c"), Turn("d"), Turn("e")],
            options);

        var history = (await store.GetHistoryAsync(Owner, "s1")).Turns;

        Assert.Equal(3, history.Count);
        Assert.Equal(["c", "d", "e"], history.Select(t => t.Content));
    }

    [Fact]
    public async Task AppendTurns_AtExactlyMaxTurns_DoesNotTrim()
    {
        var store = CreateStore(CreateCache());
        var options = Options_(maxTurns: 3);

        await store.AppendTurnsAsync(Owner, "s1", [Turn("a"), Turn("b"), Turn("c")], options);

        var history = (await store.GetHistoryAsync(Owner, "s1")).Turns;

        Assert.Equal(["a", "b", "c"], history.Select(t => t.Content));
    }

    [Fact]
    public async Task Sessions_AreIsolatedFromOneAnother()
    {
        var store = CreateStore(CreateCache());

        await store.AppendTurnsAsync(Owner, "s1", [Turn("belongs to s1")], Options_());
        await store.AppendTurnsAsync(Owner, "s2", [Turn("belongs to s2")], Options_());

        Assert.Equal("belongs to s1", (await store.GetHistoryAsync(Owner, "s1")).Turns.Single().Content);
        Assert.Equal("belongs to s2", (await store.GetHistoryAsync(Owner, "s2")).Turns.Single().Content);
    }

    [Fact]
    public async Task DeleteSession_RemovesHistory()
    {
        var store = CreateStore(CreateCache());
        await store.AppendTurnsAsync(Owner, "s1", [Turn("a")], Options_());

        Assert.True(await store.DeleteSessionAsync(Owner, "s1"));

        Assert.Empty((await store.GetHistoryAsync(Owner, "s1")).Turns);
    }

    [Fact]
    public async Task GetHistory_WhenStoreThrows_DoesNotPropagate()
    {
        var store = CreateStore(Failing());

        var history = (await store.GetHistoryAsync(Owner, "s1")).Turns;

        Assert.NotNull(history);
    }

    [Fact]
    public async Task AppendTurns_WhenStoreThrows_DoesNotPropagate()
    {
        var store = CreateStore(Failing());

        await store.AppendTurnsAsync(Owner, "s1", [Turn("a")], Options_());
    }

    // ---- 003 FR-009: a miss and an outage must be distinguishable ----

    [Fact]
    public async Task GetHistory_ForUnknownSession_ReportsMissing()
    {
        var store = CreateStore(CreateCache());

        var result = await store.GetHistoryAsync(Owner, "does-not-exist");

        Assert.Equal(HistoryOutcome.Missing, result.Outcome);
    }

    [Fact]
    public async Task GetHistory_ForKnownSession_ReportsFound()
    {
        var store = CreateStore(CreateCache());
        await store.AppendTurnsAsync(Owner, "s1", [Turn("a")], Options_());

        var result = await store.GetHistoryAsync(Owner, "s1");

        Assert.Equal(HistoryOutcome.Found, result.Outcome);
    }

    [Fact]
    public async Task GetHistory_WhenStoreThrows_ReportsUnavailableRatherThanMissing()
    {
        var store = CreateStore(Failing());

        var result = await store.GetHistoryAsync(Owner, "s1");

        // The whole of finding 12: an unreachable store must not look like an absent session,
        // or every request during an outage mints a new one.
        Assert.Equal(HistoryOutcome.Unavailable, result.Outcome);
        Assert.NotEqual(HistoryOutcome.Missing, result.Outcome);
    }

    [Fact]
    public async Task AppendingNothing_CreatesNoSession_AndReportsConfirmed()
    {
        var list = CreateCache();
        var store = CreateStore(list);

        Assert.True(await store.AppendTurnsAsync(Owner, "s1", [], Options_()));

        Assert.Equal(0, list.CallCount(SessionListOp.Append));
        Assert.Equal(HistoryOutcome.Missing, (await store.GetHistoryAsync(Owner, "s1")).Outcome);
    }

    [Fact]
    public async Task Keys_UseTheV3OwnerPrefix()
    {
        var list = CreateCache();
        var store = CreateStore(list);

        await store.AppendTurnsAsync(Owner, "abc", [Turn("a")], Options_());

        Assert.Equal([$"nexusops:session:v3:{Owner}:abc"], list.Calls.Select(c => c.Key).Distinct());
    }

    [Fact]
    public async Task EachMessage_IsOneWebJsonElement()
    {
        var list = CreateCache();
        var store = CreateStore(list);
        var turn = new ConversationTurn("user", "hello", new DateTimeOffset(2026, 12, 8, 18, 0, 0, TimeSpan.Zero));

        await store.AppendTurnsAsync(Owner, "abc", [turn], Options_());

        var element = Assert.Single(list.ElementsOf($"nexusops:session:v3:{Owner}:abc"));
        using var doc = JsonDocument.Parse(element);
        Assert.Equal(["role", "content", "timestamp"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("user", doc.RootElement.GetProperty("role").GetString());
        Assert.Equal(turn, JsonSerializer.Deserialize<ConversationTurn>(element, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task AFoundRead_RestartsTheWindow()
    {
        var list = CreateCache();
        var store = CreateStore(list);
        await store.AppendTurnsAsync(Owner, "abc", [Turn("a")], Options_());

        await store.GetHistoryAsync(Owner, "abc");

        Assert.Equal(1, list.CallCount(SessionListOp.Refresh));
        Assert.Equal(TimeSpan.FromMinutes(30), list.TtlOf($"nexusops:session:v3:{Owner}:abc"));
    }

    // ---- 021 FR-009: the degraded log tells the causes apart ----

    public static TheoryData<string, string> FaultCategories => new()
    {
        { "timeout", "timeout" },
        { "auth", "configuration" },
        { "noauth", "configuration" },
        { "wrongpass", "configuration" },
        { "noperm", "configuration" },
        { "down", "connection" },
        { "other", "connection" },
    };

    private static Exception Fault(string kind) => kind switch
    {
        "timeout" => new RedisTimeoutException("t", CommandStatus.Sent),
        "auth" => new RedisConnectionException(ConnectionFailureType.AuthenticationFailure, "auth"),
        "noauth" => new RedisServerException("NOAUTH Authentication required."),
        "wrongpass" => new RedisServerException("WRONGPASS invalid username-password pair"),
        "noperm" => new RedisServerException("NOPERM this user has no permissions"),
        "down" => new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"),
        _ => new InvalidOperationException("x"),
    };

    [Theory]
    [MemberData(nameof(FaultCategories))]
    public async Task AFailedRead_IsClassified_AndLoggedOnce(string kind, string category)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var store = new RedisConversationStore(list, StoreOptions, new Logger<RedisConversationStore>(logs));
        await store.AppendTurnsAsync(Owner, "s1", [Turn("SECRET-CONTENT")], Options_());
        list.FailOn(SessionListOp.Read, Fault(kind));

        var result = await store.GetHistoryAsync(Owner, "s1");

        Assert.Equal(HistoryOutcome.Unavailable, result.Outcome);
        AssertLogged(logs, "s1", category);
    }

    [Theory]
    [MemberData(nameof(FaultCategories))]
    public async Task AFailedSave_IsClassified_AndLoggedOnce(string kind, string category)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var store = new RedisConversationStore(list, StoreOptions, new Logger<RedisConversationStore>(logs));
        list.FailOn(SessionListOp.Append, Fault(kind));

        var confirmed = await store.AppendTurnsAsync(Owner, "s1", [Turn("SECRET-CONTENT")], Options_());

        Assert.False(confirmed);
        AssertLogged(logs, "s1", category);
    }

    private static void AssertLogged(CapturingLoggerProvider logs, string id, string category)
    {
        var entry = Assert.Single(logs.Named("session.degraded"));
        Assert.Equal(category, entry.State.First(p => p.Key == "ErrorCategory").Value);
        Assert.Equal(SessionLogToken.For(id), entry.State.First(p => p.Key == "SessionIdPrefix").Value);
        Assert.DoesNotContain("SECRET-CONTENT", entry.Message);
        Assert.All(entry.State, p => Assert.DoesNotContain("SECRET-CONTENT", p.Value?.ToString() ?? ""));
    }
}
