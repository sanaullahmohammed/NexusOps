using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.Authentication;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 032 (FR-015, FR-019, SC-005, contracts/approval-endpoints.md): <c>GET /api/approvals?status=pending</c>
/// sends the token's caller to the orchestrator and passes its list through, and refuses a bad status,
/// a bad credential and a missing role before anything goes on the bus.
/// </summary>
public sealed class ApprovalListEndpointTests
{
    private static readonly DateTimeOffset Requested = new(2026, 12, 23, 9, 15, 2, TimeSpan.Zero);

    private static TestCredential BobToken => TestCredential.Bearer(TestJwt.Token(TestCallers.Bob, TestJwt.Roles.Approver));

    private static PendingOrderAction Item(Guid id, decimal? amount = 25.00m, string? cannotApprove = null, string? name = "alice", string? reason = "Arrived damaged") =>
        new(id, amount is null ? OrderActionType.Cancellation : OrderActionType.Refund, "ORD-0004", amount, name, reason,
            Requested, Requested.AddDays(1), cannotApprove);

    [Fact]
    public async Task Pending_Answers200_WithTheListAsTheOrchestratorSentIt()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList(
            [Item(first), Item(second, amount: null, cannotApprove: CannotApproveReasons.OwnRequest, name: null, reason: null)], 7));

        var response = await host.GetAsync("?status=pending", BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(7, body.GetProperty("totalPending").GetInt32());
        var items = body.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        var a = items[0];
        Assert.Equal(first, a.GetProperty("approvalReference").GetGuid());
        // The test host writes enums as numbers; AgentHost's own converter writes the name.
        Assert.Equal((int)OrderActionType.Refund, a.GetProperty("actionType").GetInt32());
        Assert.Equal("ORD-0004", a.GetProperty("orderId").GetString());
        Assert.Equal(25.00m, a.GetProperty("amount").GetDecimal());
        Assert.Equal("alice", a.GetProperty("requestedByName").GetString());
        Assert.Equal("Arrived damaged", a.GetProperty("reason").GetString());
        Assert.Equal(Requested, a.GetProperty("requestedAt").GetDateTimeOffset());
        Assert.Equal(Requested.AddDays(1), a.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("cannotApprove").ValueKind);

        var b = items[1];
        Assert.Equal((int)OrderActionType.Cancellation, b.GetProperty("actionType").GetInt32());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("amount").ValueKind);
        Assert.Equal(JsonValueKind.Null, b.GetProperty("requestedByName").ValueKind);
        Assert.Equal(JsonValueKind.Null, b.GetProperty("reason").ValueKind);
        Assert.Equal("own_request", b.GetProperty("cannotApprove").GetString());
    }

    [Fact]
    public async Task Pending_WithNothingWaiting_Answers200_WithAnEmptyListAndTotalZero()
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList([], 0));

        var response = await host.GetAsync("status=pending", BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(0, body.GetProperty("items").GetArrayLength());
        Assert.Equal(0, body.GetProperty("totalPending").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("?status=")]
    [InlineData("?status=pending&status=pending")]
    [InlineData("?status=Pending")]
    [InlineData("?status=all")]
    [InlineData("?other=pending")]
    public async Task AStatusThatIsNotExactlyPending_Answers400_AndSendsNothing(string query)
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList([], 0));

        var response = await host.GetAsync(query, BobToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var messages = body.GetProperty("errors").GetProperty("status");
        Assert.Equal("The only supported status is 'pending'.", Assert.Single(messages.EnumerateArray()).GetString());
        Assert.Empty(host.Lists);
    }

    [Theory]
    [InlineData(InvalidCredential.Missing)]
    [InlineData(InvalidCredential.Malformed)]
    [InlineData(InvalidCredential.Unsigned)]
    [InlineData(InvalidCredential.WrongKey)]
    [InlineData(InvalidCredential.WrongIssuer)]
    [InlineData(InvalidCredential.WrongAudience)]
    [InlineData(InvalidCredential.Expired)]
    [InlineData(InvalidCredential.NoSubject)]
    public async Task AnInvalidCredential_Answers401_WithAnEmptyBody_AndSendsNothing(InvalidCredential kind)
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList([], 0));

        var response = await host.GetAsync("?status=pending", TestJwt.Credential(kind));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Empty(host.Lists);
    }

    [Fact]
    public async Task ACallerWithOnlyTheChatRole_Answers403_WithAnEmptyBody_AndSendsNothing()
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList([], 0));
        var chatOnly = TestCredential.Bearer(TestJwt.Token(TestCallers.Alice, TestJwt.Roles.Chat));

        var response = await host.GetAsync("?status=pending", chatOnly);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Empty(host.Lists);
    }

    [Fact]
    public async Task WhenNobodyAnswers_Answers504_WithTheContractsTitleAndDetail()
    {
        await using var host = await ApprovalTestHost.StartAsync(timeout: TimeSpan.FromMilliseconds(300));

        var response = await host.GetAsync("?status=pending", BobToken);

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Timed out waiting for the workflow orchestrator.", problem.GetProperty("title").GetString());
        Assert.Equal("The pending actions could not be read within the timeout. This does not mean that nothing is waiting. It is safe to retry.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task WhenTheConsumerFaults_Answers503_WithTheContractsTitleAndDetail()
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => throw new InvalidOperationException("boom"));

        var response = await host.GetAsync("?status=pending", BobToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("The pending actions could not be read.", problem.GetProperty("title").GetString());
        Assert.Equal("The workflow orchestrator reported a failure. This does not mean that nothing is waiting. It is safe to retry.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TheCallerSent_IsTheTokensCaller_WhateverTheQuerySays()
    {
        await using var host = await ApprovalTestHost.StartAsync(list: _ => new PendingOrderActionList([], 0));

        var response = await host.GetAsync("?status=pending&caller=mallory&decidedBy=mallory", BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.Single(host.Lists);
        Assert.Equal(TestCallers.Bob.Issuer, received.Caller.Issuer);
        Assert.Equal("bob", received.Caller.Subject);
        Assert.Equal("bob", received.Caller.DisplayName);
    }

    [Fact]
    public async Task NoLogEntry_HoldsANameASubjectOrAReason()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await ApprovalTestHost.StartAsync(
            list: _ => new PendingOrderActionList([Item(Guid.NewGuid(), name: "zelda", reason: "secret-reason")], 1),
            logging: b => b.AddProvider(logs));

        await host.GetAsync("?status=pending", BobToken);
        await host.GetAsync("?status=nope", BobToken);

        foreach (var e in logs.Entries)
        {
            foreach (var text in e.State.Select(p => p.Value?.ToString() ?? "").Append(e.Message))
            {
                Assert.DoesNotContain("zelda", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret-reason", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("bob", text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
