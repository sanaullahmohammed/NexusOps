using System.Net;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>Feature 025 FR-005, US1 scenario 5, research D6: a missing role is a 403 that reaches nothing.</summary>
public class AuthorizationTests
{
    private static async Task AssertEmpty403(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
    }

    private static TestCredential Token(Contracts.Identity.CallerIdentity who, params string[] roles) =>
        TestCredential.Bearer(TestJwt.Token(who, roles));

    [Fact]
    public async Task WithoutTheRequiredRole_ChatApproveAndReject_Get403_AndReachNothing()
    {
        await using var chat = await ChatGuardrailTestHost.StartAsync();
        await using var approvals = await ApprovalTestHost.StartAsync();

        await AssertEmpty403(await chat.PostChatAsync(credential: Token(TestCallers.Alice, Roles.Approver)));
        await AssertEmpty403(await chat.PostChatAsync(credential: Token(TestCallers.Dave)));
        await AssertEmpty403(await approvals.PostAsync("approve", Guid.NewGuid(), Token(TestCallers.Alice, Roles.Chat)));
        await AssertEmpty403(await approvals.PostAsync("reject", Guid.NewGuid(), Token(TestCallers.Alice, Roles.Chat)));

        Assert.Equal(0, chat.Agent.CallCount);
        Assert.Equal(0, chat.Tally.PublishCount);
        Assert.Empty(approvals.Received);
    }

    [Fact]
    public async Task WithBothRoles_ChatAndApproveAreAllowed()
    {
        await using var chat = await ChatGuardrailTestHost.StartAsync();
        await using var approvals = await ApprovalTestHost.StartAsync(
            approve: m => new OrderActionDecisionResult(m.ApprovalReference, OrderActionDecisionOutcome.Approved, OrderActionExecutionOutcome.Executed, "ok"));
        var both = Token(TestCallers.Carol, Roles.Chat, Roles.Approver);

        Assert.Equal(HttpStatusCode.OK, (await chat.PostChatAsync(credential: both)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approvals.PostAsync("approve", Guid.NewGuid(), both)).StatusCode);
    }

    [Fact]
    public async Task AuthenticationAndAuthorization_RunBeforeTheLimiter()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync(new Dictionary<string, string?>
        {
            ["ChatGuardrails:PerCallerPermitLimit"] = "1"
        });

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.PostChatAsync(credential: TestCredential.None)).StatusCode);
        }
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await host.PostChatAsync(credential: Token(TestCallers.Dave))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.PostChatAsync()).StatusCode);
    }
}
