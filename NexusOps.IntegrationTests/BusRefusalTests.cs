using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;
using RabbitMQ.Client;

namespace NexusOps.IntegrationTests;

/// <summary>
/// What the broker refuses, with every participant connected as itself (feature 028): a refused
/// publish, bind, read or delete closes the channel with <c>403 ACCESS_REFUSED</c> naming the
/// resource, and nothing that was refused ever reaches a consumer. Each test that changes state uses
/// its own seed order, so none depends on another's data.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class BusRefusalTests(WorkflowOrchestratorFixture fixture)
{
    private static readonly CallerIdentity Alice = new("dotnet-user-jwts", "alice", "alice");
    private static readonly CallerIdentity Bob = new("dotnet-user-jwts", "bob", "bob");

    /// <summary>The exchange MassTransit publishes a contract type to: <c>Namespace:Name</c>, written out here rather than read from the declaration under test.</summary>
    private static string Exchange<T>() => $"{typeof(T).Namespace}:{typeof(T).Name}";

    // ---- helpers ---------------------------------------------------------------------------

    /// <summary>
    /// Publishes a small JSON body as <paramref name="participant"/> and asserts that the broker closes
    /// the channel with <c>403</c>, naming <paramref name="expectedResource"/> and the user.
    /// </summary>
    private async Task AssertPublishRefusedAsync(
        string participant, string exchange, string routingKey, string expectedResource, string? body = null)
    {
        var payload = Encoding.UTF8.GetBytes(body ?? Envelope(exchange, "{}"));
        await AssertRefusedAsync(
            participant,
            channel => channel.BasicPublishAsync(
                exchange, routingKey, mandatory: false, new BasicProperties { ContentType = "application/vnd.masstransit+json" }, payload).AsTask(),
            expectedResource);
    }

    /// <summary>Runs one raw channel operation as <paramref name="participant"/> and asserts the broker refused it.</summary>
    private async Task AssertRefusedAsync(string participant, Func<IChannel, Task> action, string expectedResource)
    {
        var connection = await RawBusClient.ConnectAsync(
            await fixture.GetBusConnectionStringAsync(participant), $"028-refusal-probe-{participant}");
        try
        {
            var close = await RawBusClient.ExpectChannelCloseAsync(connection, action);

            Assert.Equal(403, close.ReplyCode);
            Assert.Contains("ACCESS_REFUSED", close.ReplyText);
            Assert.Contains($"'{expectedResource}'", close.ReplyText);
            Assert.Contains($"refused for user '{participant}'", close.ReplyText);
        }
        finally
        {
            await RawBusClient.CloseQuietlyAsync(connection);
        }
    }

    /// <summary>A MassTransit JSON envelope for a message of the type named by <paramref name="exchange"/>.</summary>
    private static string Envelope(string exchange, string messageJson) =>
        $$"""{"messageId":"{{Guid.NewGuid()}}","message":{{messageJson}},"messageType":["urn:message:{{exchange}}"]}""";

    private async Task<OrderSummary> GetOrderAsync(string orderId)
    {
        using var client = fixture.CreateOrderServiceClient();
        return await client.GetFromJsonAsync<OrderSummary>($"/orders/{orderId}")
            ?? throw new InvalidOperationException($"{orderId} was not returned.");
    }

    // ---- Story 1: only the orchestrator can make a domain service change data (T027) ---------------

    public static TheoryData<string, string, string, string> RefusedPublishes() => new()
    {
        { BusParticipant.OrderService, Exchange<ExecuteOrderMutation>(), "", Exchange<ExecuteOrderMutation>() },
        { BusParticipant.AgentHost, Exchange<ExecuteOrderMutation>(), "", Exchange<ExecuteOrderMutation>() },
        { BusParticipant.InventoryService, Exchange<CompensateOrderMutation>(), "", Exchange<CompensateOrderMutation>() },
        { BusParticipant.OrderService, Exchange<ExecuteInventoryRestock>(), "", Exchange<ExecuteInventoryRestock>() },
        { BusParticipant.AgentHost, BusDeclaration.NotificationExchange, "", "notification-requested" },
        { BusParticipant.OrderService, Exchange<OrderActionExecutionCompleted>(), "", Exchange<OrderActionExecutionCompleted>() },
        { BusParticipant.InventoryService, Exchange<OrderFindingReported>(), "", Exchange<OrderFindingReported>() },
        // A publish to the default exchange with a queue's name as routing key would skip every exchange check.
        { BusParticipant.AgentHost, "", "ExecuteOrderMutation", "amq.default" },
    };

    [Theory]
    [MemberData(nameof(RefusedPublishes))]
    public Task Publish_IsRefused_ForEveryoneButTheOwner(string participant, string exchange, string routingKey, string expectedResource) =>
        AssertPublishRefusedAsync(participant, exchange, routingKey, expectedResource);

    [Fact]
    public async Task ForgedExecution_LeavesTheOrderUntouched_AndAnApprovedRefundStillExecutes()
    {
        // ORD-0002: an eligible order that no other integration test uses.
        const string orderId = "ORD-0002";
        const decimal forgedAmount = 25.00m;
        const decimal refundAmount = 10.00m;

        var before = await GetOrderAsync(orderId);
        Assert.Null(before.RefundedAmount);

        // A real refund command, as the orchestrator would send it, from two participants that must not.
        var forged = Envelope(
            Exchange<ExecuteOrderMutation>(),
            $$"""{"correlationId":"{{Guid.NewGuid()}}","actionType":0,"orderId":"{{orderId}}","amount":{{forgedAmount}}}""");
        await AssertPublishRefusedAsync(
            BusParticipant.OrderService, Exchange<ExecuteOrderMutation>(), "", Exchange<ExecuteOrderMutation>(), forged);
        await AssertPublishRefusedAsync(
            BusParticipant.AgentHost, Exchange<ExecuteOrderMutation>(), "", Exchange<ExecuteOrderMutation>(), forged);

        // Give a wrongly accepted command time to be consumed before looking, so "unchanged" means it.
        await Task.Delay(TimeSpan.FromSeconds(2));
        var afterForgery = await GetOrderAsync(orderId);
        Assert.Equal(before.Status, afterForgery.Status);
        Assert.Null(afterForgery.RefundedAmount);

        // The legitimate path is intact: requested by alice through agent-host, approved by bob.
        var request = (await fixture.RefundClient.GetResponse<OrderActionRequestResult>(
            new RequestOrderRefund(orderId, refundAmount, "integration test: bus refusal then refund", Alice))).Message;
        Assert.Equal(OrderActionStatus.AwaitingApproval, request.Status);

        var decision = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(
            new ApproveOrderAction(request.ApprovalReference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);

        var after = await GetOrderAsync(orderId);
        Assert.Equal("refunded", after.Status);
        Assert.Equal(refundAmount, after.RefundedAmount);
    }

    // ---- Story 2: only the agent host can request or decide an action (T030) ----------------------

    [Fact]
    public async Task ForgedRequestsAndDecisions_AreRefused_AndNeverSilent_WhileBobsApprovalStillWorks()
    {
        // ORD-0006: its own eligible order.
        const string orderId = "ORD-0006";
        const decimal refundAmount = 20.00m;

        var request = (await fixture.RefundClient.GetResponse<OrderActionRequestResult>(
            new RequestOrderRefund(orderId, refundAmount, "integration test: forged decisions", Alice))).Message;
        Assert.Equal(OrderActionStatus.AwaitingApproval, request.Status);
        var reference = request.ApprovalReference;

        // Raw publishes from participants that hold no write right on the human-authority types.
        await AssertPublishRefusedAsync(
            BusParticipant.OrderService, Exchange<ApproveOrderAction>(), "", Exchange<ApproveOrderAction>(),
            Envelope(Exchange<ApproveOrderAction>(), $$$"""{"approvalReference":"{{{reference}}}","decidedBy":{"issuer":"forged","subject":"carol","displayName":"carol"}}"""));
        await AssertPublishRefusedAsync(
            BusParticipant.InventoryService, Exchange<RejectOrderAction>(), "", Exchange<RejectOrderAction>(),
            Envelope(Exchange<RejectOrderAction>(), $$"""{"approvalReference":"{{reference}}","reason":"forged"}"""));
        // The orchestrator is the most privileged other participant, and still may not state a requester or open an investigation.
        await AssertPublishRefusedAsync(
            BusParticipant.WorkflowOrchestrator, Exchange<RequestOrderRefund>(), "", Exchange<RequestOrderRefund>());
        await AssertPublishRefusedAsync(
            BusParticipant.WorkflowOrchestrator, Exchange<InvestigateOrderRootCause>(), "", Exchange<InvestigateOrderRootCause>());

        // Not silent (FR-012, FR-013, SC-005): a real MassTransit client as order-service, approving.
        await AssertForgedApprovalFailsLoudlyAsync(reference);

        var pending = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(pending);
        Assert.Equal("AwaitingApproval", pending!.CurrentState);
        Assert.Null(pending.DecidedBySubject);
        Assert.Null(pending.DecidedByIssuer);
        Assert.Null(pending.DecidedAt);

        var decision = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(
            new ApproveOrderAction(reference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);

        var row = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(row);
        Assert.Equal(Alice.Issuer, row!.RequestedByIssuer);
        Assert.Equal("alice", row.RequestedBySubject);
        Assert.Equal(Bob.Issuer, row.DecidedByIssuer);
        Assert.Equal("bob", row.DecidedBySubject);
        Assert.NotNull(row.DecidedAt);

        var order = await GetOrderAsync(orderId);
        Assert.Equal("refunded", order.Status);
        Assert.Equal(refundAmount, order.RefundedAmount);
    }

    /// <summary>
    /// A MassTransit bus connected as <c>order-service</c> sends an approval. The publish is refused, and
    /// MassTransit does not throw from it, so the request ends as a timeout, but the refusal is logged
    /// with its reason and the exchange.
    /// </summary>
    private async Task AssertForgedApprovalFailsLoudlyAsync(Guid reference)
    {
        var connectionString = await fixture.GetBusConnectionStringAsync(BusParticipant.OrderService);
        var log = new CapturingLoggerProvider();

        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(log);
        builder.Services.AddMassTransit(x =>
        {
            x.AddRequestClient<ApproveOrderAction>(RequestTimeout.After(s: 5));
            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.OrderService, connectionString);
                cfg.ConfigureEndpoints(context);
            });
        });

        using var host = builder.Build();
        await host.StartAsync();
        try
        {
            var client = host.Services.GetRequiredService<IRequestClient<ApproveOrderAction>>();

            var clock = Stopwatch.StartNew();
            // MassTransit's own request timeout starts only after the send completes, and a refused send
            // retries until a token fires, so the bound has to cover the send too (T042a).
            await Assert.ThrowsAsync<RequestTimeoutException>(
                () => client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(
                    new ApproveOrderAction(reference, Bob), TimeSpan.FromSeconds(5), CancellationToken.None));
            clock.Stop();

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(7), $"The refused approval took {clock.Elapsed} to fail.");

            Assert.Contains(
                log.Lines,
                line => line.Contains("ACCESS_REFUSED", StringComparison.Ordinal)
                    && line.Contains(Exchange<ApproveOrderAction>(), StringComparison.Ordinal));
        }
        finally
        {
            // Bounded: a bus that cannot stop must not hold the whole run.
            using var stopBound = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await host.StopAsync(stopBound.Token);
        }
    }

    /// <summary>Keeps every log line, with its exception text, so a test can read what MassTransit said.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_lines);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{logLevel}: {formatter(state, exception)} {exception}");
        }
    }

    // ---- Story 3: each participant reads only its own messages and cannot change the bus (T033) ---

    [Fact]
    public Task OrderService_CannotBindItsQueueToAnotherParticipantsExchange() =>
        AssertRefusedAsync(
            BusParticipant.OrderService,
            channel => channel.QueueBindAsync("RequestOrderFinding", Exchange<ApproveOrderAction>(), routingKey: string.Empty),
            expectedResource: Exchange<ApproveOrderAction>());

    [Fact]
    public Task AgentHost_CannotReadTheSagasQueue() =>
        AssertRefusedAsync(
            BusParticipant.AgentHost,
            channel => channel.BasicGetAsync("OrderActionSagaState", autoAck: false),
            expectedResource: "OrderActionSagaState");

    [Fact]
    public Task OrderService_CannotDeleteAnotherParticipantsExchange() =>
        AssertRefusedAsync(
            BusParticipant.OrderService,
            channel => channel.ExchangeDeleteAsync("OrderActionSagaState"),
            expectedResource: "OrderActionSagaState");

    [Fact]
    public Task OrderService_CannotWriteIntoAnotherParticipantsReplyEndpoint() =>
        AssertPublishRefusedAsync(
            BusParticipant.OrderService, "agent-host_bus_probe", "", "agent-host_bus_probe");

    [Fact]
    public async Task InvestigationHappyPath_StillCompletes_UnderTheNewUsers()
    {
        // ORD-0008: a read-only fan-out across all three domain services. It does not look at the order's status,
        // so it does not matter that ApprovalLifecycleTests' case 4 refunds this order: it reads it either way.
        var result = (await fixture.RootCauseClient.GetResponse<RootCauseInvestigationResult>(
            new InvestigateOrderRootCause("ORD-0008"))).Message;

        Assert.Equal(InvestigationCompleteness.Complete, result.Completeness);
        Assert.Empty(result.DegradedSources);
        Assert.Equal(SourceFindingStatus.Succeeded, result.OrderFinding);
        Assert.Equal("ORD-0008", result.Order!.OrderId);
    }
}
