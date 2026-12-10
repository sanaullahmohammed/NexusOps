using System.Net;
using NexusOps.Tests.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US2 (FR-003/FR-004/FR-013, SC-002): a per-caller fixed-window allowance, a 429 with
/// Retry-After beyond it, caller identity that only a configured proxy can forward, and no effect on
/// endpoints outside the chat group.
/// </summary>
public class PerCallerRateLimitTests
{
    private static Dictionary<string, string?> Settings(int permits = 3, int windowSeconds = 60, params string[] trustedProxies)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ChatGuardrails:PerCallerPermitLimit"] = permits.ToString(),
            ["ChatGuardrails:PerCallerWindowSeconds"] = windowSeconds.ToString()
        };
        for (var i = 0; i < trustedProxies.Length; i++)
        {
            settings[$"ChatGuardrails:TrustedProxies:{i}"] = trustedProxies[i];
        }
        return settings;
    }

    [Fact]
    public async Task BeyondTheAllowance_Is429WithRetryAfter_AndNeverReachesTheAgent()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings());

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
        }
        var refused = await host.PostChatAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(refused);
        Assert.Equal("Too many chat requests.", body.GetProperty("title").GetString());
        Assert.Contains("3 requests for the current 60-second window", body.GetProperty("detail").GetString());
        Assert.True(ChatGuardrailTestHost.RetryAfterSeconds(refused) >= 1);
        Assert.Equal(3, host.Agent.CallCount);
    }

    [Fact]
    public async Task TwoIdentitiesOnOneAddress_EachGetTheirOwnAllowance()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(permits: 2));
        var alice = TestCredential.Bearer(TestJwt.Token(TestCallers.Alice, Roles.Chat));
        var bob = TestCredential.Bearer(TestJwt.Token(TestCallers.Bob, Roles.Chat));

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(credential: alice)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync(credential: alice)).StatusCode);

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(credential: bob)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync(credential: bob)).StatusCode);
    }

    [Fact]
    public async Task OneIdentityThroughATrustedProxy_FromTwoForwardedAddresses_SharesOneAllowance()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(3, 60, "127.0.0.1"));

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(forwardedFor: "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(forwardedFor: "203.0.113.2")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync(forwardedFor: "203.0.113.1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync(forwardedFor: "203.0.113.2")).StatusCode);
    }

    [Fact]
    public async Task ThroughATrustedProxy_TheForwardedAddressIsTheCallersAddress()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(3, 60, "127.0.0.1"));
        var request = new HttpRequestMessage(HttpMethod.Get, "/address");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");

        var response = await host.Http.SendAsync(request);

        Assert.Equal("203.0.113.7", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WithNoTrustedProxy_AForwardedAddressIsIgnored_EvenFromLoopback()
    {
        // ASP.NET Core trusts loopback proxies by default; the guardrails clear that (research D6),
        // so a caller cannot claim another address by sending a header.
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings());
        var request = new HttpRequestMessage(HttpMethod.Get, "/address");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");

        var response = await host.Http.SendAsync(request);

        Assert.Equal("127.0.0.1", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task EndpointsOutsideTheChatGroup_AreNeverLimited()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(permits: 1));

        await host.PostChatAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync()).StatusCode);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Http.GetAsync("/ping")).StatusCode);
        }
    }

    [Fact]
    public async Task AfterTheWindow_TheCallerIsServedAgain()
    {
        // The framework's fixed-window limiter keeps its own clock, so this waits for real.
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(permits: 1, windowSeconds: 1));

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync()).StatusCode);

        await Task.Delay(TimeSpan.FromMilliseconds(1300));

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
    }
}
