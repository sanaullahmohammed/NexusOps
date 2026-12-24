using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.Sessions;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US3 (FR-006, research D5): what each model call charges to the daily budget, and the
/// framework behaviour the rule relies on — usage summed across tool-calling round trips.
/// </summary>
public class UsageAccountingTests
{
    private readonly RecordingDailyTokenBudget _budget = new();

    private AgentService Create(AIAgent agent) =>
        new(agent,
            new FakeConversationStore(),
            Options.Create(new ConversationSessionOptions()),
            NullLogger<AgentService>.Instance,
            _budget,
            new CallerContext(),
            NoOpPendingApprovalReader.Instance);

    [Fact]
    public async Task TheProvidersTotal_IsCharged_WhenReported()
    {
        var agent = new FakeAgent(_ => "ok") { UsageToReport = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20, TotalTokenCount = 125 } };

        await Create(agent).SendAsync("hello", null, TestCallers.Alice);

        Assert.Equal([125L], _budget.Charges);
        Assert.Equal([SessionOwner.For(TestCallers.Alice)], _budget.ChargedTo);
    }

    [Fact]
    public async Task InputPlusOutput_IsCharged_WhenNoTotalIsReported()
    {
        var agent = new FakeAgent(_ => "ok") { UsageToReport = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20 } };

        await Create(agent).SendAsync("hello", null, TestCallers.Alice);

        Assert.Equal([120L], _budget.Charges);
    }

    [Fact]
    public async Task ASizeEstimate_IsCharged_WhenNoUsageIsReported_NeverZero()
    {
        // 40 prompt characters + 8 response characters = 48, at ~4 per token = 12.
        var agent = new FakeAgent(_ => "12345678");

        await Create(agent).SendAsync(new string('p', 40), null, TestCallers.Alice);

        Assert.Equal([12L], _budget.Charges);
    }

    [Fact]
    public async Task AFailedCall_IsChargedAnInputEstimate_AndStillFailsAsBefore()
    {
        var agent = FakeAgent.Failing();

        var ex = await Assert.ThrowsAsync<AgentInvocationException>(() => Create(agent).SendAsync(new string('p', 41), null, TestCallers.Alice));

        Assert.NotNull(ex.SessionId);
        Assert.Equal([11L], _budget.Charges); // ceil(41 / 4)
    }

    [Fact]
    public async Task ACallTheCallerCancels_IsChargedAnInputEstimate_AndStillSurfacesAsCancellation()
    {
        // Analyze finding U1: an uncharged hang-up would let a client spend billed tokens while
        // bypassing the daily budget — send, disconnect mid-call, repeat.
        using var cts = new CancellationTokenSource();
        var agent = new FakeAgent(_ => throw new OperationCanceledException(cts.Token));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create(agent).SendAsync(new string('p', 41), null, TestCallers.Alice, cts.Token));

        Assert.Equal([11L], _budget.Charges); // ceil(41 / 4)
    }

    [Fact]
    public async Task ARealChatClientAgent_SumsUsageAcrossToolCallingRoundTrips()
    {
        // Pins research D5's assumption against the real framework: the first model turn asks for a
        // tool (usage 10 in / 5 out), the second answers (20 in / 7 out); the response must carry 42.
        var chatClient = new ScriptedChatClient(
            new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-1", "lookup", new Dictionary<string, object?>())]))
            {
                Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5, TotalTokenCount = 15 }
            },
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "done"))
            {
                Usage = new UsageDetails { InputTokenCount = 20, OutputTokenCount = 7, TotalTokenCount = 27 }
            });
        var agent = new ChatClientAgent(chatClient, instructions: null, name: "test",
            tools: [AIFunctionFactory.Create(() => "found", "lookup")]);

        var response = await agent.RunAsync([new ChatMessage(ChatRole.User, "go")]);

        Assert.Equal(2, chatClient.Calls);
        Assert.Equal(42, response.Usage?.TotalTokenCount);
    }

    /// <summary>An <see cref="IChatClient"/> that returns canned responses in order.</summary>
    private sealed class ScriptedChatClient(params ChatResponse[] responses) : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(responses[Calls++]);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
