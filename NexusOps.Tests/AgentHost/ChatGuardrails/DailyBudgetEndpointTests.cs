using System.Net;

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
}
