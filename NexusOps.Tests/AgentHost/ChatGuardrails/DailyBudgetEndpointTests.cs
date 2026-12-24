using System.Net;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US3 (FR-007/FR-008/FR-014, SC-004): once the shared daily tally reaches the limit,
/// every chat is refused with 429 and a Retry-After pointing at 00:00 UTC; it resumes after midnight
/// without a restart; an unreachable tally never produces a 5xx.
/// </summary>
public class DailyBudgetEndpointTests
{
    private static readonly DateTimeOffset ElevenPm = new(2026, 6, 15, 23, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 6, 15);

    private static Dictionary<string, string?> Settings() => new()
    {
        ["ChatGuardrails:DailyTokenLimit"] = "1000",
        ["ChatGuardrails:PerCallerPermitLimit"] = "100"
    };

    [Fact]
    public async Task AnExhaustedBudget_Is429UntilMidnight_ThenServedAgain()
    {
        var tally = new FakeTokenTallyStore();
        tally.Set(Today, 1000);
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(), ElevenPm, tally);

        var refused = await host.PostChatAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(refused);
        Assert.Equal("Daily model budget exhausted.", body.GetProperty("title").GetString());
        Assert.Contains("00:00 UTC", body.GetProperty("detail").GetString());
        Assert.Equal(3600, ChatGuardrailTestHost.RetryAfterSeconds(refused));
        Assert.Equal(0, host.Agent.CallCount);

        host.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
        Assert.Equal(1, host.Agent.CallCount);
    }

    [Fact]
    public async Task AnUnreachableTally_NeverProducesA5xx()
    {
        var tally = new FakeTokenTallyStore { Failing = true };
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(), ElevenPm, tally);

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
    }

    // ---- a caller's share (feature 043 US1) ----

    private static readonly TestCredential Bob = TestCredential.Bearer(TestJwt.Token(TestCallers.Bob, Roles.Chat));

    [Fact]
    public async Task AUsedUpShare_IsRefusedInItsOwnWords_WhileAnotherCallerGoesOn()
    {
        var tally = new FakeTokenTallyStore();
        tally.Set(Today, 500);
        tally.Set(Today, SessionOwner.For(TestCallers.Alice), 500);
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(), ElevenPm, tally);

        var refused = await host.PostChatAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(refused);
        Assert.Equal("Your daily share of the model budget is used up.", body.GetProperty("title").GetString());
        Assert.Equal(
            "You have used your share of today's model tokens. Your chat requests resume at 00:00 UTC. Other callers are not affected.",
            body.GetProperty("detail").GetString());
        Assert.Equal(3600, ChatGuardrailTestHost.RetryAfterSeconds(refused));
        Assert.Equal(0, host.Agent.CallCount);

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(credential: Bob)).StatusCode);

        host.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
    }

    [Fact]
    public async Task IfBothAreUsedUp_TheAnswerNamesTheSharedBudget()
    {
        var tally = new FakeTokenTallyStore();
        tally.Set(Today, 1000);
        tally.Set(Today, SessionOwner.For(TestCallers.Alice), 1000);
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(), ElevenPm, tally);

        var body = await ChatGuardrailTestHost.ReadJsonAsync(await host.PostChatAsync());

        Assert.Equal("Daily model budget exhausted.", body.GetProperty("title").GetString());
        Assert.Equal("The daily model token budget is used up. Chat requests resume at 00:00 UTC.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task OnlyTheChatItself_HasTheGuardrails()
    {
        await using var chat = await ChatGuardrailTestHost.StartAsync(Settings(), ElevenPm);
        await using var approvals = await ApprovalTestHost.StartAsync();

        // The guardrails are applied as one: the rate-limit policy is the part of them that shows on an endpoint.
        Assert.Equal(["Chat"], Limited(chat.Services));
        Assert.Contains("EndSession", Names(chat.Services));
        Assert.Empty(Limited(approvals.Services));
        Assert.Equal(["ApproveOrderAction", "ListPendingOrderActions", "RejectOrderAction"], Names(approvals.Services).Order());
    }

    private static IEnumerable<RouteEndpoint> Endpoints(IServiceProvider services) =>
        services.GetRequiredService<IEnumerable<EndpointDataSource>>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>();

    private static List<string> Names(IServiceProvider services) =>
        [.. Endpoints(services).Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName).OfType<string>()];

    private static List<string?> Limited(IServiceProvider services) =>
        [.. Endpoints(services).Where(e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not null)
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)];
}
