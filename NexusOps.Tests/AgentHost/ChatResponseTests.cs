using System.Net;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.Tests.Sessions;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 037 FR-014 (contracts/chat-response-and-marking.md): the JSON of <c>POST /api/chat</c>,
/// with the real endpoint, service, framework and reader, and a scripted model.
/// </summary>
public sealed class ChatResponseTests
{
    private static readonly Guid Reference = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301");

    /// <summary>A model that asks for the named tools on its first turn and then answers.</summary>
    private sealed class ScriptedChatClient(params string[] tools) : IChatClient
    {
        private int _calls;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var first = _calls++ == 0 && tools.Length > 0;
            var reply = first
                ? new ChatMessage(ChatRole.Assistant,
                    [.. tools.Select((t, i) => (AIContent)new FunctionCallContent($"c{i}", t, new Dictionary<string, object?>()))])
                : new ChatMessage(ChatRole.Assistant, "the answer");
            return Task.FromResult(new ChatResponse(reply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private static readonly AITool[] StandInTools =
    [
        AIFunctionFactory.Create(
            () => ToolResult<OrderActionRequestResult>.Ok(new("ORD-0004", OrderActionType.Refund, Reference, OrderActionStatus.AwaitingApproval, 25.00m)),
            ToolNames.RequestOrderRefund),
        AIFunctionFactory.Create(
            () => ToolResult<OrderActionRequestResult>.Fail("Order ORD-9998 was not found. No cancellation request was created."),
            ToolNames.RequestOrderCancellation),
    ];

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ChatAsync(IChatClient model)
    {
        var agent = new ChatClientAgent(model, instructions: null, name: "test", tools: [.. StandInTools]);
        await using var host = await ChatGuardrailTestHost.StartAsync(services: services =>
            services.AddSingleton<IAgentService>(new AgentService(
                agent,
                new FakeConversationStore(),
                Options.Create(new ConversationSessionOptions()),
                NullLogger<AgentService>.Instance,
                NoOpDailyTokenBudget.Instance,
                new CallerContext(),
                new OrderActionApprovalReader(NullLogger<OrderActionApprovalReader>.Instance))));

        using var response = await host.PostChatAsync();
        return (response.StatusCode, await ChatGuardrailTestHost.ReadJsonAsync(response));
    }

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(p => p.Name)];

    [Fact]
    public async Task ARequestOfThisTurn_IsListedAsData_WithEnumValuesAsText()
    {
        var (status, body) = await ChatAsync(new ScriptedChatClient(ToolNames.RequestOrderRefund, ToolNames.RequestOrderCancellation));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["response", "sessionId", "toolsInvoked", "pendingApprovals"], Names(body));
        Assert.Equal("the answer", body.GetProperty("response").GetString());
        Assert.True(Guid.TryParse(body.GetProperty("sessionId").GetString(), out _));
        Assert.Equal(
            [ToolNames.RequestOrderRefund, ToolNames.RequestOrderCancellation],
            body.GetProperty("toolsInvoked").EnumerateArray().Select(t => t.GetString()));

        // The failed cancellation has no entry.
        var entry = Assert.Single(body.GetProperty("pendingApprovals").EnumerateArray());
        Assert.Equal(["reference", "orderId", "actionType", "amount", "status"], Names(entry));
        Assert.Equal(Reference, entry.GetProperty("reference").GetGuid());
        Assert.Equal("ORD-0004", entry.GetProperty("orderId").GetString());
        Assert.Equal("Refund", entry.GetProperty("actionType").GetString());
        Assert.Equal(25.00m, entry.GetProperty("amount").GetDecimal());
        Assert.Equal("AwaitingApproval", entry.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ATurnWithoutARequest_HasAnEmptyList()
    {
        var (status, body) = await ChatAsync(new ScriptedChatClient());

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["response", "sessionId", "toolsInvoked", "pendingApprovals"], Names(body));
        var pending = body.GetProperty("pendingApprovals");
        Assert.Equal(JsonValueKind.Array, pending.ValueKind);
        Assert.Empty(pending.EnumerateArray());
    }

    [Fact]
    public async Task AFailedTurn_HasNoList()
    {
        await using var host = await ChatGuardrailTestHost.StartAsync();
        host.Agent.Throw = new AgentInvocationException(Guid.NewGuid().ToString(), new InvalidOperationException("boom"), true);

        using var response = await host.PostChatAsync();
        var body = await ChatGuardrailTestHost.ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(body.TryGetProperty("pendingApprovals", out _));
    }

    [Fact]
    public void TheToolRegistration_ProvidesTheReader()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddToolHandlers(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<OrderActionApprovalReader>(provider.GetRequiredService<IPendingApprovalReader>());
    }
}
