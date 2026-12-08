using System.Diagnostics;
using System.Net;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US3 (FR-005, SC-003): at most MaxConcurrentRequests chats are processed at once; the
/// next is refused promptly with 429 and Retry-After: 1, and a finished or failed request frees its
/// slot.
/// </summary>
public class ConcurrencyGuardrailTests
{
    private static Dictionary<string, string?> Settings() => new()
    {
        ["ChatGuardrails:MaxConcurrentRequests"] = "2",
        ["ChatGuardrails:PerCallerPermitLimit"] = "100"
    };

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for held requests");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task OverTheCeiling_Is429Promptly_ThenServedOnceASlotFrees()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings());
        host.Agent.Hold();
        var first = host.PostChatAsync();
        var second = host.PostChatAsync();
        await WaitForAsync(() => host.Agent.Waiting == 2);

        var stopwatch = Stopwatch.StartNew();
        var refused = await host.PostChatAsync();
        stopwatch.Stop();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("The agent is busy.", (await ChatGuardrailTestHost.ReadJsonAsync(refused)).GetProperty("title").GetString());
        Assert.Equal(1, ChatGuardrailTestHost.RetryAfterSeconds(refused));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"refusal took {stopwatch.Elapsed}");
        Assert.Equal(2, host.Agent.CallCount);

        host.Agent.Release();
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
    }

    [Fact]
    public async Task AFailedRequest_StillReleasesItsSlot()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings());
        host.Agent.Throw = new InvalidOperationException("boom");

        // Two failures (unhandled in this slim host, so 500s) must not leave both slots taken.
        await host.PostChatAsync();
        await host.PostChatAsync();

        host.Agent.Throw = null;
        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
    }
}
