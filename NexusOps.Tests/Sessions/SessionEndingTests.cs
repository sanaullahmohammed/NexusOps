using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Identity;
using NexusOps.Tests.AgentHost.Authentication;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Sessions;

/// <summary>
/// 025 FR-014, SC-005, research D14: a caller can end their own session, the answer never says
/// whether the identifier existed or was someone else's, and the route sits outside the chat guardrails.
/// </summary>
public class SessionEndingTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly SessionOwner Alice = SessionOwner.For(TestCallers.Alice);
    private static readonly SessionOwner Bob = SessionOwner.For(TestCallers.Bob);

    private static string KeyOf(SessionOwner owner, string id) => $"nexusops:session:v3:{owner}:{id}";
    private static string NewId() => Guid.NewGuid().ToString();

    private static ConversationTurn T(string c) => new("user", c, DateTimeOffset.UtcNow);

    private static (RedisConversationStore Store, InMemorySessionListStore List, CapturingLoggerProvider Logs, ConversationSessionOptions Options) CreateStore(int boundMs = 30000)
    {
        var list = new InMemorySessionListStore();
        var logs = new CapturingLoggerProvider();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = boundMs };
        return (new RedisConversationStore(list, Options.Create(options), new Logger<RedisConversationStore>(logs)), list, logs, options);
    }

    // ---- at the store ----

    [Fact]
    public async Task AliceEndsHerSession_TheKeyIsGone_AndHerNextTurnStartsFresh()
    {
        var (store, list, logs, options) = CreateStore();
        var agent = FakeAgent.Echoing("reply");
        var service = new AgentService(agent, store, Options.Create(options), new Logger<AgentService>(logs), NoOpDailyTokenBudget.Instance, new CallerContext(), NoOpPendingApprovalReader.Instance);
        var (_, id, _, _) = await service.SendAsync("first", null, TestCallers.Alice);
        Assert.True(list.Exists(KeyOf(Alice, id)));

        Assert.True(await store.DeleteSessionAsync(Alice, id).WaitAsync(Guard));

        Assert.False(list.Exists(KeyOf(Alice, id)));
        var (_, next, _, _) = await service.SendAsync("second", id, TestCallers.Alice);
        Assert.NotEqual(id, next);
        Assert.Single(agent.LastMessages);
    }

    [Fact]
    public async Task AliceEndingBobsIdentifier_ConfirmsTrue_AndBobsKeyIsIntact()
    {
        var (store, list, _, options) = CreateStore();
        var id = NewId();
        await store.AppendTurnsAsync(Bob, id, [T("bob")], options);
        var before = list.ElementsOf(KeyOf(Bob, id));

        Assert.True(await store.DeleteSessionAsync(Alice, id));

        Assert.Equal(before, list.ElementsOf(KeyOf(Bob, id)));
        Assert.DoesNotContain(list.Calls, c => c.Op == SessionListOp.Delete && c.Key == KeyOf(Bob, id));
    }

    [Fact]
    public async Task AnUnknownIdentifier_AndARepeat_AreBothConfirmed()
    {
        var (store, _, _, options) = CreateStore();
        var id = NewId();
        await store.AppendTurnsAsync(Alice, id, [T("a")], options);

        Assert.True(await store.DeleteSessionAsync(Alice, NewId()));
        Assert.True(await store.DeleteSessionAsync(Alice, id));
        Assert.True(await store.DeleteSessionAsync(Alice, id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SessionEnded_IsLoggedWithTheTokenAndRemoved_NeverTheRawIdentifier(bool exists)
    {
        var (store, _, logs, options) = CreateStore();
        var id = NewId();
        if (exists) await store.AppendTurnsAsync(Alice, id, [T("a")], options);

        await store.DeleteSessionAsync(Alice, id);

        var entry = Assert.Single(logs.Named("session.ended"));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(SessionLogToken.For(id), entry.State.First(p => p.Key == "SessionIdPrefix").Value);
        Assert.Equal(exists, entry.State.First(p => p.Key == "Removed").Value);
        Assert.DoesNotContain(id, entry.Message);
        Assert.All(entry.State, p => Assert.DoesNotContain(id, p.Value?.ToString() ?? ""));
    }

    // ---- at the endpoint ----

    private sealed class Rig(ChatGuardrailTestHost host, InMemorySessionListStore list, RedisConversationStore store, ConversationSessionOptions options) : IAsyncDisposable
    {
        public ChatGuardrailTestHost Host { get; } = host;
        public InMemorySessionListStore List { get; } = list;
        public RedisConversationStore Store { get; } = store;
        public ConversationSessionOptions Options { get; } = options;
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task<Rig> StartAsync(Dictionary<string, string?>? settings = null, FakeTokenTallyStore? tally = null, int boundMs = 30000)
    {
        var list = new InMemorySessionListStore();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = boundMs };
        RedisConversationStore? store = null;
        var host = await ChatGuardrailTestHost.StartAsync(settings, tally: tally, services: s =>
        {
            s.AddSingleton(list);
            s.AddSingleton<IOptions<ConversationSessionOptions>>(Options.Create(options));
            s.AddSingleton<IConversationStore>(sp => store = new RedisConversationStore(list, Options.Create(options), sp.GetRequiredService<ILogger<RedisConversationStore>>()));
        });
        store ??= (RedisConversationStore)host.Services.GetRequiredService<IConversationStore>();
        return new Rig(host, list, store, options);
    }

    private static TestCredential As(CallerIdentity caller, string role = Roles.Chat) =>
        TestCredential.Bearer(TestJwt.Token(caller, role));

    private static readonly CallerIdentity AliceC = TestCallers.Alice;

    [Fact]
    public async Task OwnSession_Is204WithAnEmptyBody_AndTheKeyIsGone()
    {
        await using var rig = await StartAsync();
        var id = NewId();
        await rig.Store.AppendTurnsAsync(Alice, id, [T("a")], rig.Options);

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{id}", As(AliceC));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.False(rig.List.Exists(KeyOf(Alice, id)));
    }

    [Fact]
    public async Task AnotherCallersUnknownAndRepeatedIdentifiers_Are204_AndTheOtherCallersKeyIsIntact()
    {
        await using var rig = await StartAsync();
        var bobsId = NewId();
        await rig.Store.AppendTurnsAsync(Bob, bobsId, [T("bob")], rig.Options);
        var alicesId = NewId();
        await rig.Store.AppendTurnsAsync(Alice, alicesId, [T("a")], rig.Options);

        var others = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{bobsId}", As(AliceC));
        var unknown = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC));
        var first = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{alicesId}", As(AliceC));
        var repeat = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{alicesId}", As(AliceC));

        Assert.All(new[] { others, unknown, first, repeat }, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Single(rig.List.ElementsOf(KeyOf(Bob, bobsId)));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("11111111222233334444555555555555")]
    [InlineData("%7B11111111-2222-3333-4444-555555555555%7D")]
    public async Task ANonCanonicalIdentifier_Is400WithAnError_AndTheStoreIsNotTouched(string id)
    {
        await using var rig = await StartAsync();

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{id}", As(AliceC));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(response);
        Assert.True(body.GetProperty("errors").TryGetProperty("sessionId", out _));
        Assert.Empty(rig.List.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHangingOrFailingStore_Is503WithTheContractsProblem(bool hang)
    {
        await using var rig = await StartAsync(boundMs: 50);
        if (hang) rig.List.HangOn(SessionListOp.Delete);
        else rig.List.FailOn(SessionListOp.Delete, new InvalidOperationException("down"));

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC)).WaitAsync(Guard);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(response);
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.6.4", body.GetProperty("type").GetString());
        Assert.Equal("The session could not be confirmed as ended.", body.GetProperty("title").GetString());
        Assert.Equal(503, body.GetProperty("status").GetInt32());
        Assert.Equal("The conversation store did not confirm the deletion in time. Retrying is safe: ending a session is idempotent.", body.GetProperty("detail").GetString());
    }

    [Theory]
    [MemberData(nameof(InvalidCredentials))]
    public async Task EveryInvalidCredential_Is401WithBearerAndAnEmptyBody(InvalidCredential kind)
    {
        await using var rig = await StartAsync();

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", TestJwt.Credential(kind));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Empty(rig.List.Calls);
    }

    public static TheoryData<InvalidCredential> InvalidCredentials => TestJwt.AllInvalid;

    [Fact]
    public async Task ATokenWithoutTheChatRole_Is403_AndTheStoreIsNeverCalled()
    {
        await using var rig = await StartAsync();

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC, Roles.Approver));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(rig.List.Calls);
    }

    // ---- outside the guardrails (D14) ----

    [Fact]
    public async Task WithTheDailyBudgetSpent_EndingStillAnswers204()
    {
        var tally = new FakeTokenTallyStore();
        tally.Set(DateOnly.FromDateTime(ChatGuardrailTestHost.DefaultNow.UtcDateTime), 1000);
        await using var rig = await StartAsync(new() { ["ChatGuardrails:DailyTokenLimit"] = "1000" }, tally);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await rig.Host.PostChatAsync()).StatusCode);

        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task WithTheConcurrencyCeilingFull_EndingStillAnswers204()
    {
        await using var rig = await StartAsync(new()
        {
            ["ChatGuardrails:MaxConcurrentRequests"] = "1",
            ["ChatGuardrails:PerCallerPermitLimit"] = "100"
        });
        rig.Host.Agent.Hold();
        var held = rig.Host.PostChatAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (rig.Host.Agent.Waiting < 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the held chat");
            await Task.Delay(10);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await rig.Host.PostChatAsync()).StatusCode);
        var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        rig.Host.Agent.Release();
        await held;
    }

    [Fact]
    public async Task BeyondThePerCallerPermitLimit_EveryDeletionStillAnswers204()
    {
        await using var rig = await StartAsync(new()
        {
            ["ChatGuardrails:PerCallerPermitLimit"] = "1",
            ["ChatGuardrails:PerCallerWindowSeconds"] = "60"
        });

        Assert.Equal(HttpStatusCode.OK, (await rig.Host.PostChatAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await rig.Host.PostChatAsync()).StatusCode);

        for (var i = 0; i < 5; i++)
        {
            var response = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/chat/sessions/{NewId()}", As(AliceC));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }
}
