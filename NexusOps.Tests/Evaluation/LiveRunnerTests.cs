using System.Net;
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

    private static HttpResponseMessage JsonResponse(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
    };
}
