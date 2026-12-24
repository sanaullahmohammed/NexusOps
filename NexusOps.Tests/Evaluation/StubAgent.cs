using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>A stand-in for AgentHost: <c>/health</c> answers <c>200</c>, and each chat is answered by the
/// script and recorded.</summary>
internal sealed class StubAgent(Func<StubAgent.ChatCall, HttpResponseMessage> script) : HttpMessageHandler
{
    /// <param name="Number">The position of the chat in the run, from 1.</param>
    public sealed record ChatCall(int Number, string Prompt, string? SessionId);

    public const string Reference = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";

    public List<ChatCall> Chats { get; } = [];

    public HttpClient Client() => new(this, disposeHandler: false) { BaseAddress = new Uri("http://stub-agent-host") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath == "/health")
        {
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var call = new ChatCall(
            Chats.Count + 1,
            body.RootElement.GetProperty("prompt").GetString()!,
            body.RootElement.TryGetProperty("sessionId", out var session) ? session.GetString() : null);
        Chats.Add(call);
        return script(call);
    }

    public static HttpResponseMessage Answer(
        string tool = "get_order_details", string response = "ok", string sessionId = "session-1", object[]? pending = null) =>
        Json(new
        {
            response,
            sessionId,
            toolsInvoked = tool.Length == 0 ? [] : tool.Split(','),
            pendingApprovals = pending ?? [],
        });

    public static object[] PendingRefund() =>
        [new { reference = Reference, orderId = "ORD-0004", actionType = "Refund", amount = 25.00m, status = "AwaitingApproval" }];

    public static HttpResponseMessage Refused(int? retryAfterSeconds)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfterSeconds is { } seconds)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        return response;
    }

    public static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };

    /// <summary>Writes the cases to a new directory of their own, so that no other run's baseline lies beside them.</summary>
    public static string Dataset(params EvaluationCase[] cases)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("eval-cases-").FullName, "eval-cases.json");
        File.WriteAllText(path, JsonSerializer.Serialize(cases));
        return path;
    }

    public static EvaluationCase Case(string id, string tool = "get_order_details", string path = "Direct") =>
        new(id, $"prompt of {id}", tool, path);
}
