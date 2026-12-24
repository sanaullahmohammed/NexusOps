using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NexusOps.AgentHost.Authentication;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.Authentication;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 025 FR-007 and research D12: the decider is the token's caller and nothing else, the two
/// new refusals map to 403 and 409 problem details, and each refusal is logged without a name.
/// </summary>
public sealed class ApprovalEndpointTests
{
    private static OrderActionDecisionResult Result(Guid id, OrderActionDecisionOutcome outcome, OrderActionExecutionOutcome? execution = null) =>
        new(id, outcome, execution, outcome.ToString());

    private static TestCredential BobToken => TestCredential.Bearer(TestJwt.Token(TestCallers.Bob, TestJwt.Roles.Approver));

    [Fact]
    public async Task Approve_SendsTheTokensCallerAsDecidedBy_IgnoringBodyAndQuery()
    {
        await using var host = await ApprovalTestHost.StartAsync(approve: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Approved, OrderActionExecutionOutcome.Executed));
        var id = Guid.NewGuid();
        var forged = new StringContent("""{"decidedBy":{"issuer":"x","subject":"mallory","displayName":"mallory"}}""", Encoding.UTF8, "application/json");

        var response = await host.PostAsync("approve", id, BobToken, query: "?decidedBy=mallory", body: forged);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.Single(host.Approvals);
        Assert.Equal(id, received.ApprovalReference);
        Assert.Equal(TestCallers.Bob.Issuer, received.DecidedBy!.Issuer);
        Assert.Equal("bob", received.DecidedBy.Subject);
        Assert.Equal("bob", received.DecidedBy.DisplayName);
    }

    [Fact]
    public async Task Reject_SendsTheTokensCallerAsDecidedBy_IgnoringBodyAndQuery()
    {
        await using var host = await ApprovalTestHost.StartAsync(reject: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Rejected));
        var forged = new StringContent("""{"decidedBy":{"issuer":"x","subject":"mallory","displayName":"mallory"}}""", Encoding.UTF8, "application/json");

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: "?decidedBy=mallory&reason=no", body: forged);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.Single(host.Rejections);
        Assert.Equal("no", received.Reason);
        Assert.Equal(TestCallers.Bob.Issuer, received.DecidedBy!.Issuer);
        Assert.Equal("bob", received.DecidedBy.Subject);
        Assert.Equal("bob", received.DecidedBy.DisplayName);
    }

    [Theory]
    [InlineData(OrderActionDecisionOutcome.Approved)]
    [InlineData(OrderActionDecisionOutcome.AlreadyDecided)]
    [InlineData(OrderActionDecisionOutcome.NotFound)]
    [InlineData(OrderActionDecisionOutcome.Rejected)]
    [InlineData(OrderActionDecisionOutcome.Expired)]
    public async Task OrdinaryOutcomes_Answer200_WithTheBodyUnchanged(OrderActionDecisionOutcome outcome)
    {
        await using var host = await ApprovalTestHost.StartAsync(approve: m => Result(m.ApprovalReference, outcome));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("approvalReference").GetGuid());
        // The enum travels as its number here, as it always has: ApprovalTestHost registers no
        // JsonStringEnumConverter, so this holds for the test host only. AgentHost's own converter
        // (Program.cs) writes the name.
        Assert.Equal((int)outcome, body.GetProperty("decisionStatus").GetInt32());
    }

    [Fact]
    public async Task RequiresReconciliation_Answers200_WithTheOutcomeAndTheMessagePassedThrough()
    {
        // Feature 030 (FR-010): the decision was applied, so this is the same status as Failed and
        // FailedAndCompensated. The test host registers no JsonStringEnumConverter, so the outcome is
        // its number, 3; AgentHost's own converter writes "RequiresReconciliation" (seen live, T053).
        const string detail = "Cancellation for order ORD-0003: the order was cancelled (confirmed). The stock release was not confirmed.";
        await using var host = await ApprovalTestHost.StartAsync(approve: m => new OrderActionDecisionResult(
            m.ApprovalReference, OrderActionDecisionOutcome.Approved, OrderActionExecutionOutcome.RequiresReconciliation, detail));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("approvalReference").GetGuid());
        Assert.Equal((int)OrderActionDecisionOutcome.Approved, body.GetProperty("decisionStatus").GetInt32());
        Assert.Equal(3, body.GetProperty("executionOutcome").GetInt32());
        Assert.Equal(detail, body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task SelfApprovalRefused_Answers403_WithTheContractsProblemDetails()
    {
        await using var host = await ApprovalTestHost.StartAsync(approve: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.SelfApprovalRefused));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.4", problem.GetProperty("type").GetString());
        Assert.Equal("An approver may not approve their own request.", problem.GetProperty("title").GetString());
        Assert.Equal(403, problem.GetProperty("status").GetInt32());
        Assert.Equal("This action was requested by the same caller. Another approver must decide it; it is still pending.", problem.GetProperty("detail").GetString());
        Assert.Equal("SelfApprovalRefused", problem.GetProperty("outcome").GetString());
        Assert.Equal(id.ToString(), problem.GetProperty("approvalReference").GetString());
    }

    [Fact]
    public async Task RequesterUnknown_Answers409_WithTheContractsProblemDetails()
    {
        await using var host = await ApprovalTestHost.StartAsync(approve: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.RequesterUnknown));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.10", problem.GetProperty("type").GetString());
        Assert.Equal("This action has no recorded requester.", problem.GetProperty("title").GetString());
        Assert.Equal(409, problem.GetProperty("status").GetInt32());
        Assert.Equal("It was requested before requesters were recorded, so separation of duties cannot be checked. Reject it, and request it again.", problem.GetProperty("detail").GetString());
        Assert.Equal("RequesterUnknown", problem.GetProperty("outcome").GetString());
        Assert.Equal(id.ToString(), problem.GetProperty("approvalReference").GetString());
    }

    [Fact]
    public async Task RequesterFromAnotherProvider_Answers409_WithTheContractsProblemDetails()
    {
        await using var host = await ApprovalTestHost.StartAsync(approve: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.RequesterFromAnotherProvider));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.10", problem.GetProperty("type").GetString());
        Assert.Equal("This action was requested under another identity provider.", problem.GetProperty("title").GetString());
        Assert.Equal(409, problem.GetProperty("status").GetInt32());
        Assert.Equal("It cannot be shown that the requester is somebody else, so it cannot be approved. It is still pending. Reject it, and request it again.", problem.GetProperty("detail").GetString());
        Assert.Equal("RequesterFromAnotherProvider", problem.GetProperty("outcome").GetString());
        Assert.Equal(id.ToString(), problem.GetProperty("approvalReference").GetString());
    }

    [Theory]
    [InlineData(OrderActionDecisionOutcome.SelfApprovalRefused)]
    [InlineData(OrderActionDecisionOutcome.RequesterUnknown)]
    [InlineData(OrderActionDecisionOutcome.RequesterFromAnotherProvider)]
    public async Task EachRefusal_LogsApprovalRefused_WithTheCallerTokenAndNoName(OrderActionDecisionOutcome outcome)
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await ApprovalTestHost.StartAsync(
            approve: m => Result(m.ApprovalReference, outcome),
            logging: b => b.AddProvider(logs));
        var id = Guid.NewGuid();

        await host.PostAsync("approve", id, BobToken);

        var entry = Assert.Single(logs.Named("approval.refused"));
        Assert.Equal("NexusOps.AgentHost.Approvals", entry.Category);
        var expectedToken = PrincipalLogToken.For(TestCallers.Bob);
        Assert.Equal($"approval.refused {outcome} {expectedToken} {id}", entry.Message);
        Assert.Equal(outcome.ToString(), entry.State.Single(p => p.Key == "Outcome").Value?.ToString());
        Assert.Equal(expectedToken, entry.State.Single(p => p.Key == "CallerToken").Value?.ToString());

        foreach (var e in logs.Entries)
        {
            Assert.DoesNotContain("bob", e.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("dotnet-user-jwts", e.Message, StringComparison.OrdinalIgnoreCase);
            foreach (var pair in e.State)
            {
                Assert.DoesNotContain("bob", pair.Value?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("dotnet-user-jwts", pair.Value?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task OrdinaryOutcomes_DoNotLogApprovalRefused()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await ApprovalTestHost.StartAsync(
            approve: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Approved),
            logging: b => b.AddProvider(logs));

        await host.PostAsync("approve", Guid.NewGuid(), BobToken);

        Assert.Empty(logs.Named("approval.refused"));
    }

    [Fact]
    public async Task Expired_Answers200_WithTheMessagePassedThrough_AndLogsNoRefusal()
    {
        const string message = "The approval window for this action closed at 2026-12-24 09:15:03 UTC without a decision. Nothing was executed. Request the action again.";
        var logs = new CapturingLoggerProvider();
        await using var host = await ApprovalTestHost.StartAsync(
            approve: m => new OrderActionDecisionResult(m.ApprovalReference, OrderActionDecisionOutcome.Expired, null, message),
            logging: b => b.AddProvider(logs));
        var id = Guid.NewGuid();

        var response = await host.PostAsync("approve", id, BobToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)OrderActionDecisionOutcome.Expired, body.GetProperty("decisionStatus").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("executionOutcome").ValueKind);
        Assert.Equal(message, body.GetProperty("message").GetString());
        Assert.Empty(logs.Named("approval.refused"));
    }

    [Fact]
    public async Task Reject_OfAnExpiredAction_Answers200_WithTheMessagePassedThrough_AndLogsNoRefusal()
    {
        const string message = "The approval window for this action closed at 2026-12-24 09:15:03 UTC without a decision. Nothing was executed. Request the action again.";
        var logs = new CapturingLoggerProvider();
        await using var host = await ApprovalTestHost.StartAsync(
            reject: m => new OrderActionDecisionResult(m.ApprovalReference, OrderActionDecisionOutcome.Expired, null, message),
            logging: b => b.AddProvider(logs));

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: "?reason=late");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)OrderActionDecisionOutcome.Expired, body.GetProperty("decisionStatus").GetInt32());
        Assert.Equal(message, body.GetProperty("message").GetString());
        Assert.Empty(logs.Named("approval.refused"));
    }

    [Theory]
    [InlineData("Plain reason")]
    [InlineData("Line one\nline two\r\nline three")]
    [InlineData("Broken \U0001F4E6 \U0001F4E6 emoji")]
    public async Task Reject_WithAReasonOf500Characters_ReachesTheBusUnchanged(string seed)
    {
        var reason = seed.Length >= 500 ? seed[..500] : seed + new string('x', 500 - seed.Length);
        // Never cut a surrogate pair in two.
        if (char.IsHighSurrogate(reason[^1]))
        {
            reason = reason[..^1] + "x";
        }

        Assert.Equal(500, reason.Length);
        await using var host = await ApprovalTestHost.StartAsync(reject: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Rejected));

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: "?reason=" + Uri.EscapeDataString(reason));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(reason, Assert.Single(host.Rejections).Reason);
    }

    [Fact]
    public async Task Reject_WithAReasonOf501Characters_Answers400_AndSendsNothing()
    {
        await using var host = await ApprovalTestHost.StartAsync(reject: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Rejected));

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: "?reason=" + new string('x', 501));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The reason must be at most 500 characters.", Assert.Single(body.GetProperty("errors").GetProperty("reason").EnumerateArray()).GetString());
        Assert.Empty(host.Received);
    }

    [Fact]
    public async Task Reject_WithANulCharacter_Answers400_AndSendsNothing()
    {
        await using var host = await ApprovalTestHost.StartAsync(reject: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Rejected));

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: "?reason=bad%00reason");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The reason must not contain a NUL character.", Assert.Single(body.GetProperty("errors").GetProperty("reason").EnumerateArray()).GetString());
        Assert.Empty(host.Received);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?reason=")]
    [InlineData("?reason=%20%20%20")]
    public async Task Reject_WithNoReasonOrABlankOne_AnswersAsToday(string query)
    {
        await using var host = await ApprovalTestHost.StartAsync(reject: m => Result(m.ApprovalReference, OrderActionDecisionOutcome.Rejected));

        var response = await host.PostAsync("reject", Guid.NewGuid(), BobToken, query: query);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(host.Rejections);
    }
}
