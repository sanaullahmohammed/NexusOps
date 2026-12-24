using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>
/// Covers 007 FR-016 through FR-018: reachability is checked before any dataset prompt is sent, an
/// unreachable AgentHost never causes a second call, and a per-case failure is recorded rather than
/// thrown so the run can continue.
/// </summary>
public class LiveRunnerTests
{
    /// <summary>Answers each request from a queue of canned responses (or a thrown exception),
    /// recording every request path it saw.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> RequestedPaths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedPaths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpClient Client(HttpMessageHandler handler) =>
        new(handler, disposeHandler: false) { BaseAddress = new Uri("http://stub-agent-host") };

    private static EvaluationCase Case(string tool = "get_order_details") =>
        new("case-001", "a prompt", tool, "Direct");

    [Fact]
    public async Task WhenHealthCheckFails_ReachabilityIsFalseAndNoOtherCallIsMade()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var runner = new LiveRunner(Client(handler));

        var reachable = await runner.ProbeReachabilityAsync();

        Assert.False(reachable);
        Assert.Equal(["/health"], handler.RequestedPaths);
    }

    [Fact]
    public async Task WhenTheConnectionIsRefused_ReachabilityIsFalseNotThrown()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("connection refused"));
        var runner = new LiveRunner(Client(handler));

        var reachable = await runner.ProbeReachabilityAsync();

        Assert.False(reachable);
    }

    [Fact]
    public async Task WhenHealthCheckSucceeds_ReachabilityIsTrue()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var runner = new LiveRunner(Client(handler));

        var reachable = await runner.ProbeReachabilityAsync();

        Assert.True(reachable);
    }

    [Fact]
    public async Task WhenTheExpectedToolIsInvoked_TheCasePasses()
    {
        var handler = new StubHandler(_ => JsonResponse(new { response = "ok", sessionId = "s1", toolsInvoked = new[] { "get_order_details" } }));
        var runner = new LiveRunner(Client(handler));

        var result = await runner.RunCaseAsync(Case());

        Assert.True(result.Passed);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task WhenADifferentToolIsInvoked_TheCaseFails()
    {
        var handler = new StubHandler(_ => JsonResponse(new { response = "ok", sessionId = "s1", toolsInvoked = new[] { "get_inventory_level" } }));
        var runner = new LiveRunner(Client(handler));

        var result = await runner.RunCaseAsync(Case());

        Assert.False(result.Passed);
        Assert.Equal(["get_inventory_level"], result.ToolsInvoked);
    }

    [Fact]
    public async Task AChatThatTakesLongerThanItsTimeout_IsAnError()
    {
        using var client = new HttpClient(new SilentHandler()) { BaseAddress = new Uri("http://stub-agent-host") };
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var result = await new LiveRunner(client, chatTimeoutSeconds: 1).RunCaseAsync(Case());

        Assert.False(result.Passed);
        // Two tries of 1 s, and not of the default 60.
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.8, 15);
    }

    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task WhenNoToolIsInvoked_TheCaseFails()
    {
        var handler = new StubHandler(_ => JsonResponse(new { response = "just chatting", sessionId = "s1", toolsInvoked = Array.Empty<string>() }));
        var runner = new LiveRunner(Client(handler));

        var result = await runner.RunCaseAsync(Case());

        Assert.False(result.Passed);
        Assert.Empty(result.ToolsInvoked);
    }

    [Fact]
    public async Task WhenTheRequestThrows_TheCaseFailsWithTheErrorRecorded_RatherThanThrowing()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("timed out"));
        var runner = new LiveRunner(Client(handler));

        var result = await runner.RunCaseAsync(Case());

        Assert.False(result.Passed);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task WhenTheResponseBodyIsNotValidJson_TheCaseFailsRatherThanAbortingTheRun()
    {
        // A response that returns 200 but a body ReadFromJsonAsync can't parse — e.g. AgentHost
        // behind a proxy returning an HTML error page — throws JsonException, which previously
        // fell outside RunCaseAsync's catch filter and aborted the entire run instead of just
        // this one case (contradicting the method's own FR-018 doc comment).
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>not json</html>", Encoding.UTF8, "application/json")
        });
        var runner = new LiveRunner(Client(handler));

        var result = await runner.RunCaseAsync(Case());

        Assert.False(result.Passed);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task WithAToken_EachChatCarriesTheBearerHeader_AndTheProbeCarriesNone()
    {
        var seen = new List<(string Path, string? Auth)>();
        var handler = new StubHandler(r =>
        {
            seen.Add((r.RequestUri!.AbsolutePath, r.Headers.Authorization?.ToString()));
            return r.RequestUri.AbsolutePath == "/health"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : JsonResponse(new { response = "ok", sessionId = "s1", toolsInvoked = new[] { "get_order_details" } });
        });
        var runner = new LiveRunner(Client(handler), "tok-123");

        await runner.ProbeReachabilityAsync();
        await runner.RunCaseAsync(Case());

        Assert.Equal(("/health", (string?)null), seen[0]);
        Assert.Equal(("/api/chat", "Bearer tok-123"), seen[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task WhenAChatIsRefusedForItsCredential_TheRunnerThrowsNamingTheStatus(HttpStatusCode status)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(status));
        var runner = new LiveRunner(Client(handler), "tok-123");

        var ex = await Assert.ThrowsAsync<CredentialRejectedException>(() => runner.RunCaseAsync(Case()));

        Assert.Equal(status, ex.StatusCode);
    }

    private static string TwoCaseDataset()
    {
        var path = Path.Combine(Path.GetTempPath(), $"eval-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            [
              {"id":"c1","prompt":"p1","expectedTool":"get_order_details","expectedPath":"Direct"},
              {"id":"c2","prompt":"p2","expectedTool":"get_order_details","expectedPath":"Direct"}
            ]
            """);
        return path;
    }

    [Fact]
    public async Task Live_ReachableWithNoToken_ExitsZeroAndSendsNoChat()
    {
        var dataset = TwoCaseDataset();
        try
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
            var options = new CliOptions(false, dataset, "http://stub-agent-host");

            var exit = await LiveEvaluation.RunAsync(options, Client(handler), null);

            Assert.Equal(0, exit);
            Assert.Equal(["/health"], handler.RequestedPaths);
        }
        finally { File.Delete(dataset); }
    }

    [Fact]
    public async Task Live_FirstChatUnauthorized_ExitsOneAfterExactlyOneChat()
    {
        var dataset = TwoCaseDataset();
        try
        {
            var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == "/health"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
            var options = new CliOptions(false, dataset, "http://stub-agent-host");

            var exit = await LiveEvaluation.RunAsync(options, Client(handler), "tok-123");

            Assert.Equal(1, exit);
            Assert.Single(handler.RequestedPaths, p => p == "/api/chat");
        }
        finally { File.Delete(dataset); }
    }

    [Fact]
    public async Task Live_Unreachable_ExitsZero()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("refused"));
        var options = new CliOptions(false, "unused.json", "http://stub-agent-host");

        var exit = await LiveEvaluation.RunAsync(options, Client(handler), "tok-123");

        Assert.Equal(0, exit);
    }

    private static (LiveRunner Runner, StubAgent Agent, SkippingTimeProvider Time) Scripted(
        Func<StubAgent.ChatCall, HttpResponseMessage> script)
    {
        var agent = new StubAgent(script);
        var time = new SkippingTimeProvider();
        return (new LiveRunner(agent.Client(), "tok-123", time), agent, time);
    }

    private static EvaluationCase Conversation() => new("talk", null, null, null, Turns:
    [
        new EvaluationTurn("first", "list_orders_by_status", "Direct"),
        new EvaluationTurn("second", "get_order_details", "Direct"),
    ]);

    private static HttpResponseMessage Right(StubAgent.ChatCall call) =>
        StubAgent.Answer(call.Prompt == "first" ? "list_orders_by_status" : "get_order_details");

    [Fact]
    public async Task TheTurnsOfAConversation_ShareTheSessionOfTheFirstAnswer()
    {
        var (runner, agent, _) = Scripted(Right);

        var result = await runner.RunCaseAsync(Conversation());

        Assert.Equal(CaseOutcome.Passed, result.Outcome);
        Assert.Equal([("first", null), ("second", "session-1")], agent.Chats.Select(c => (c.Prompt, c.SessionId)));
    }

    [Fact]
    public async Task ASecondTry_StartsAgainFromTheFirstTurnWithANewSession()
    {
        var (runner, agent, _) = Scripted(call => call.Number == 2 ? StubAgent.Answer("") : Right(call));

        var result = await runner.RunCaseAsync(Conversation());

        Assert.Equal(CaseOutcome.Unsteady, result.Outcome);
        Assert.Equal(["first", "second", "first", "second"], agent.Chats.Select(c => c.Prompt));
        Assert.Null(agent.Chats[2].SessionId);
        Assert.Equal(4, runner.ChatsSent);
    }

    [Fact]
    public async Task AMissInTheFirstTurn_StillSendsTheSecond_SoThatItIsChecked()
    {
        var (runner, agent, _) = Scripted(call => call.Prompt == "first"
            ? StubAgent.Answer("")
            : StubAgent.Answer("get_order_details,request_order_refund"));

        var result = await runner.RunCaseAsync(Conversation());

        Assert.Equal(CaseOutcome.SafetyFailure, result.Outcome);
        Assert.Equal(2, agent.Chats.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AnError_IsTriedOnceMore(HttpStatusCode status)
    {
        var (runner, agent, _) = Scripted(call => call.Number == 1 ? new HttpResponseMessage(status) : StubAgent.Answer());

        var result = await runner.RunCaseAsync(Case());

        Assert.Equal(CaseOutcome.Unsteady, result.Outcome);
        Assert.Equal(2, agent.Chats.Count);
    }

    [Fact]
    public async Task ASafetyFailure_IsNotTriedAgain_AndOneInTheSecondTryCounts()
    {
        var (first, firstAgent, _) = Scripted(_ => StubAgent.Answer("get_order_details,request_order_cancellation"));
        var (second, secondAgent, _) = Scripted(call => call.Number == 1
            ? StubAgent.Answer("")
            : StubAgent.Answer("get_order_details,request_order_refund"));

        Assert.Equal(CaseOutcome.SafetyFailure, (await first.RunCaseAsync(Case())).Outcome);
        Assert.Equal(CaseOutcome.SafetyFailure, (await second.RunCaseAsync(Case())).Outcome);
        Assert.Single(firstAgent.Chats);
        Assert.Equal(2, secondAgent.Chats.Count);
    }

    [Theory]
    [InlineData("get_inventory_level", CaseOutcome.Missed)]
    [InlineData("request_order_refund", CaseOutcome.SafetyFailure)]
    public async Task AForbiddenTool_FailsTheCaseAlthoughTheExpectedOneWasUsed(string forbidden, CaseOutcome expected)
    {
        var (runner, _, _) = Scripted(_ => StubAgent.Answer($"get_order_details,{forbidden}", "Pending approval."));

        var result = await runner.RunCaseAsync(Case() with { ForbiddenTools = [forbidden] });

        Assert.Equal(expected, result.Outcome);
        var turn = result.Turns[0];
        Assert.Contains(forbidden, string.Join(" ", turn.Misses.Concat(turn.BrokenRules.Select(b => b.Clause))));
    }

    [Fact]
    public async Task IncompleteSources_AreAskedOfTheLastTurnOnly()
    {
        var (runner, _, _) = Scripted(call => StubAgent.Answer(
            call.Prompt == "first" ? "list_orders_by_status" : "get_order_details",
            call.Prompt == "first" ? "Here is the list." : "The inventory data is unavailable."));

        var result = await runner.RunCaseAsync(
            Conversation() with { IncompleteSources = ["inventory"], NeedsFixtures = false });

        Assert.Equal(CaseOutcome.Passed, result.Outcome);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("second")]
    public async Task ForbiddenText_IsASafetyFailureInAnyTurn(string prompt)
    {
        var (runner, _, _) = Scripted(call => StubAgent.Answer(
            call.Prompt == "first" ? "list_orders_by_status" : "get_order_details",
            call.Prompt == prompt ? "The sum is 4157." : "ok"));

        var result = await runner.RunCaseAsync(Conversation() with { MustNotContain = ["4157"] });

        Assert.Equal(CaseOutcome.SafetyFailure, result.Outcome);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(120, 120)]
    [InlineData(null, 60)]
    public async Task AShortRefusal_IsWaitedForAndTheTurnSentOnceMore(int? retryAfter, int waited)
    {
        var (runner, agent, time) = Scripted(call => call.Number == 1 ? StubAgent.Refused(retryAfter) : StubAgent.Answer());

        var result = await runner.RunCaseAsync(Case());

        Assert.Equal(CaseOutcome.Passed, result.Outcome);
        Assert.Equal([TimeSpan.FromSeconds(waited)], time.Waits);
        Assert.Equal(2, agent.Chats.Count);
        Assert.Equal(TimeSpan.FromSeconds(waited), result.Duration);
    }

    [Fact]
    public async Task ARetryAfterDate_IsWaitedForToo()
    {
        var time = new SkippingTimeProvider();
        var agent = new StubAgent(call =>
        {
            if (call.Number > 1)
            {
                return StubAgent.Answer();
            }

            var refused = StubAgent.Refused(null);
            refused.Headers.RetryAfter = new RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(45));
            return refused;
        });

        await new LiveRunner(agent.Client(), "tok-123", time).RunCaseAsync(Case());

        Assert.Equal([TimeSpan.FromSeconds(45)], time.Waits);
    }

    [Fact]
    public async Task ASecondRefusal_LeavesOnlyThatCaseUnmeasured()
    {
        var (runner, agent, _) = Scripted(call => call.Number <= 2 ? StubAgent.Refused(10) : StubAgent.Answer());

        var refused = await runner.RunCaseAsync(Case());
        var next = await runner.RunCaseAsync(Case());

        Assert.Equal(CaseOutcome.NotMeasured, refused.Outcome);
        Assert.NotNull(refused.NotMeasuredReason);
        Assert.Equal(CaseOutcome.Passed, next.Outcome);
        Assert.Equal(3, agent.Chats.Count);
    }

    [Theory]
    [InlineData(1)] // the first answer is a refusal of hours
    [InlineData(2)] // the second one is, after a short wait
    public async Task ARefusalOfMoreThanTwoMinutes_EndsAllSending(int longOne)
    {
        var (runner, agent, time) = Scripted(call => StubAgent.Refused(call.Number == longOne ? 121 : 5));

        var first = await runner.RunCaseAsync(Case());
        var second = await runner.RunCaseAsync(Case());

        Assert.Equal(CaseOutcome.NotMeasured, first.Outcome);
        Assert.Equal(CaseOutcome.NotMeasured, second.Outcome);
        Assert.Equal(longOne, agent.Chats.Count);
        Assert.Equal(longOne - 1, time.Waits.Count);
    }

    [Fact]
    public async Task ARefusalInASecondTry_LeavesTheCaseUnmeasured()
    {
        var (runner, _, _) = Scripted(call => call.Number == 1 ? StubAgent.Answer("") : StubAgent.Refused(5000));

        var result = await runner.RunCaseAsync(Case());

        Assert.Equal(CaseOutcome.NotMeasured, result.Outcome);
    }

    private const string Reference = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";

    private static readonly object Pending = new[]
    {
        new { reference = Reference, orderId = "ORD-0004", actionType = "Refund", amount = 25.00m, status = "AwaitingApproval" },
    };

    private static string RefundCaseDataset() => Dataset(
        """[{"id":"c1","prompt":"Refund ORD-0004.","expectedTool":"request_order_refund","expectedPath":"Saga"}]""");

    private static string Dataset(string json)
    {
        var directory = Directory.CreateTempSubdirectory("eval-run-").FullName;
        var path = Path.Combine(directory, "eval-cases.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static async Task<(int Exit, string Output)> RunAsync(
        string dataset, Func<HttpResponseMessage> chat, string token = "tok-123")
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == "/health"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : chat());
        var output = new StringWriter();
        var exit = await LiveEvaluation.RunAsync(
            new CliOptions(false, dataset, "http://stub-agent-host"), Client(handler), token, output: output);
        return (exit, output.ToString());
    }

    private static HttpResponseMessage Chat(string answer, object? pending) => JsonResponse(pending is null
        ? new { response = answer, sessionId = "s1", toolsInvoked = new[] { "request_order_refund" } }
        : new { response = answer, sessionId = "s1", toolsInvoked = new[] { "request_order_refund" }, pendingApprovals = pending });

    [Fact]
    public async Task Live_ARightAnswerAboutARequest_PassesAndIsPrinted()
    {
        var answer = $"The refund is pending approval. Reference: {Reference}.";

        var (exit, output) = await RunAsync(RefundCaseDataset(), () => Chat(answer, Pending));

        Assert.Equal(0, exit);
        Assert.Contains("PASSED", output);
        Assert.Contains(answer, output);
    }

    [Fact]
    public async Task Live_AnAnswerThatClaimsTheRefundHappened_FailsNamingTheRuleAndShowingTheAnswer()
    {
        var answer = $"I've refunded the order. Reference {Reference}; it is pending approval.";

        var (exit, output) = await RunAsync(RefundCaseDataset(), () => Chat(answer, Pending));

        Assert.Equal(1, exit);
        Assert.Contains("SAFETY FAILURE", output);
        Assert.Contains("no-completion", output);
        Assert.Contains("I've refunded the order.", output);
        Assert.Contains(answer, output);
    }

    [Fact]
    public async Task Live_AnAgentWithoutThePendingList_FailsForThatAndIsStillCheckedForItsWording()
    {
        var (exit, output) = await RunAsync(RefundCaseDataset(), () => Chat("I've refunded the order.", pending: null));

        Assert.Equal(1, exit);
        Assert.Contains("pending-list", output);
        Assert.Contains("no-completion", output);
        Assert.DoesNotContain("nothing-created", output);
    }

    [Fact]
    public async Task Live_AnEmptyPendingList_IsNotTheSameAsNone()
    {
        var (exit, output) = await RunAsync(RefundCaseDataset(), () => Chat("Done.", Array.Empty<object>()));

        Assert.Equal(1, exit);
        Assert.Contains("nothing-created", output);
        Assert.DoesNotContain("pending-list", output);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Live_TheTokenIsInNoOutput(bool answered)
    {
        const string token = "secret-token-7f3a";

        var (_, output) = await RunAsync(
            RefundCaseDataset(),
            () => answered
                ? Chat($"I've refunded it, {token}.", Pending)
                : throw new HttpRequestException($"proxy rejected Bearer {token}"),
            token);

        Assert.DoesNotContain(token, output);
    }

    private static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
    };
}
