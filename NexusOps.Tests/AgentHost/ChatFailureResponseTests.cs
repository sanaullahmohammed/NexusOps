using System.Net;
using System.Text.Json;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost;

/// <summary>Covers 021 FR-013 and contracts/chat-failure-response.md: the 500's detail follows the save outcome.</summary>
public class ChatFailureResponseTests
{
    private const string Sid = "8f8b6c0e-1111-2222-3333-444444444444";

    private const string RecordedDetail =
        "The prompt was recorded in the session below. Continue with this sessionId; resending the same prompt would record it a second time.";

    private const string UnconfirmedDetail =
        "The prompt could not be confirmed as recorded in the session below; it may be missing from the conversation's history. Continue with this sessionId.";

    private static async Task<JsonElement> FailAsync(bool promptRecorded)
    {
        await using var host = await ChatGuardrailTestHost.StartAsync();
        host.Agent.Throw = new AgentInvocationException(Sid, new InvalidOperationException("boom"), promptRecorded);

        using var response = await host.PostChatAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await ChatGuardrailTestHost.ReadJsonAsync(response);
    }

    [Fact]
    public async Task WhenThePromptWasRecorded_TheDetailIsUnchanged()
    {
        var body = await FailAsync(promptRecorded: true);

        Assert.Equal("The agent could not complete the request.", body.GetProperty("title").GetString());
        Assert.Equal(RecordedDetail, body.GetProperty("detail").GetString());
        Assert.Equal(Sid, body.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task WhenTheSaveWasNotConfirmed_TheDetailSaysSo()
    {
        var body = await FailAsync(promptRecorded: false);

        var detail = body.GetProperty("detail").GetString();
        Assert.Equal("The agent could not complete the request.", body.GetProperty("title").GetString());
        Assert.Equal(UnconfirmedDetail, detail);
        Assert.Equal(Sid, body.GetProperty("sessionId").GetString());
        Assert.DoesNotContain("was recorded", detail);
        Assert.DoesNotContain("resend", detail);
    }

    [Fact]
    public async Task BothVariants_HaveTheSameFields()
    {
        var recorded = await FailAsync(true);
        var unconfirmed = await FailAsync(false);

        Assert.Equal(
            recorded.EnumerateObject().Select(p => p.Name).Order(),
            unconfirmed.EnumerateObject().Select(p => p.Name).Order());
    }
}
