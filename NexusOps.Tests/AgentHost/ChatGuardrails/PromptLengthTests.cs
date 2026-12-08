using System.Net;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US1 (FR-001/FR-002, SC-001): a prompt over the cap is refused with a 400 before any
/// session or model work; the existing empty-prompt rule is unchanged.
/// </summary>
public class PromptLengthTests : IAsyncLifetime
{
    private ChatGuardrailTestHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await ChatGuardrailTestHost.StartAsync(new Dictionary<string, string?>
        {
            ["ChatGuardrails:MaxPromptLength"] = "10"
        });

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task APromptAtTheLimit_IsServed()
    {
        var response = await _host.PostChatAsync(new string('a', 10));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, _host.Agent.CallCount);
    }

    [Fact]
    public async Task APromptOverTheLimit_Is400_AndNeverReachesTheAgent()
    {
        var response = await _host.PostChatAsync(new string('a', 11));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(response);
        var error = body.GetProperty("errors").GetProperty("prompt")[0].GetString();
        Assert.Contains("at most 10 characters", error);
        Assert.Equal(0, _host.Agent.CallCount);
    }

    [Fact]
    public async Task AnOversizedPromptWithASession_NeverReachesTheAgent()
    {
        var response = await _host.PostChatAsync(new string('a', 11), sessionId: Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        // The agent service is where sessions are resolved and stored: no call, no session touched.
        Assert.Equal(0, _host.Agent.CallCount);
    }

    [Fact]
    public async Task AWhitespacePromptOverTheLimit_StillGetsTheRequiredMessage()
    {
        var response = await _host.PostChatAsync(new string(' ', 50));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ChatGuardrailTestHost.ReadJsonAsync(response);
        var error = body.GetProperty("errors").GetProperty("prompt")[0].GetString();
        Assert.Equal("A prompt is required and must not be empty or whitespace.", error);
    }
}
