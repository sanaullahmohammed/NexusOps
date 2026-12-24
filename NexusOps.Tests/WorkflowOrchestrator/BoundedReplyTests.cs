using System.Diagnostics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;
using OI = NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 028 (FR-003, research D8): a saga reply to an address the orchestrator may not use is
/// bounded by <c>BusReplies:SendTimeoutSeconds</c>, logged as <c>bus.reply_dropped</c>, and never
/// stalls the saga's transition or its endpoint; a reply that does go through still correlates.
/// </summary>
public sealed class BoundedReplyTests
{
    private static readonly Uri ReplyAddress = new("rabbitmq://broker/%2F/reply-exchange?temporary=true");

    // ---- BoundedReply on its own (T038 a and b) ----------------------------------------------

    /// <summary>
    /// An endpoint whose Send never completes: <paramref name="honoursToken"/> models the broker
    /// client (the send ends when its token is cancelled), the other models one that ignores it.
    /// </summary>
    private sealed class HangingEndpoint(bool honoursToken) : ISendEndpoint, ISendEndpointProvider
    {
        public Task<ISendEndpoint> GetSendEndpoint(Uri address) => Task.FromResult<ISendEndpoint>(this);

        public Task Send<T>(T message, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public Task Send<T>(T message, IPipe<SendContext<T>> pipe, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public Task Send<T>(T message, IPipe<SendContext> pipe, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public Task Send(object message, CancellationToken cancellationToken = default) => Hang(cancellationToken);

        public Task Send(object message, Type messageType, CancellationToken cancellationToken = default) => Hang(cancellationToken);

        public Task Send(object message, IPipe<SendContext> pipe, CancellationToken cancellationToken = default) => Hang(cancellationToken);

        public Task Send(object message, Type messageType, IPipe<SendContext> pipe, CancellationToken cancellationToken = default) => Hang(cancellationToken);

        public Task Send<T>(object values, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public Task Send<T>(object values, IPipe<SendContext<T>> pipe, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public Task Send<T>(object values, IPipe<SendContext> pipe, CancellationToken cancellationToken = default) where T : class => Hang(cancellationToken);

        public ConnectHandle ConnectSendObserver(ISendObserver observer) => throw new NotSupportedException();

        private Task Hang(CancellationToken cancellationToken) =>
            honoursToken ? Task.Delay(Timeout.Infinite, cancellationToken) : new TaskCompletionSource().Task;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASendThatNeverCompletes_ReturnsWithinTheTimeout_AndLogsTheDrop(bool honoursToken)
    {
        var logs = new CapturingLoggerProvider();
        var reference = Guid.NewGuid();
        var endpoint = new HangingEndpoint(honoursToken);

        var clock = Stopwatch.StartNew();
        await BoundedReply.SendAsync(
            endpoint, CancellationToken.None, ReplyAddress, new OrderActionDecisionResult(reference, OrderActionDecisionOutcome.Rejected, null, "x"),
            Guid.NewGuid(), TimeSpan.FromSeconds(1), logs.CreateLogger("test"), reference);
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");

        var entry = Assert.Single(logs.Named("bus.reply_dropped"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        var fields = entry.State.Where(kv => kv.Key != "{OriginalFormat}").ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(["Destination", "Reference", "TimeoutSeconds"], fields.Keys.Order());
        Assert.Equal(reference, fields["Reference"]);
        Assert.Equal("reply-exchange", fields["Destination"]);
        Assert.Equal(1, Convert.ToInt32(fields["TimeoutSeconds"]));
    }

    [Fact]
    public async Task ACancelledConsumeContext_IsNotADrop_ItPropagates()
    {
        var logs = new CapturingLoggerProvider();
        using var consumeCancelled = new CancellationTokenSource();
        var send = BoundedReply.SendAsync(
            new HangingEndpoint(honoursToken: true), consumeCancelled.Token, ReplyAddress, new OrderActionDecisionResult(Guid.NewGuid(), OrderActionDecisionOutcome.Rejected, null, "x"),
            null, TimeSpan.FromSeconds(30), logs.CreateLogger("test"), Guid.NewGuid());

        await consumeCancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Empty(logs.Named("bus.reply_dropped"));
    }

    public sealed record ReplyProbe(string Text);

    public sealed class ReplyProbeConsumer(TaskCompletionSource<Guid?> seen) : IConsumer<ReplyProbe>
    {
        public Task Consume(ConsumeContext<ReplyProbe> context)
        {
            seen.TrySetResult(context.RequestId);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ANormalSend_PreservesTheRequestId()
    {
        var seen = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = new ServiceCollection()
            .AddSingleton(seen)
            .AddMassTransitTestHarness(x => x.AddConsumer<ReplyProbeConsumer>().Endpoint(e => e.Name = "reply-probe"))
            .BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var requestId = Guid.NewGuid();
        await BoundedReply.SendAsync(
            harness.Bus, CancellationToken.None, new Uri("loopback://localhost/reply-probe"), new ReplyProbe("hi"),
            requestId, TimeSpan.FromSeconds(5), new CapturingLoggerProvider().CreateLogger("test"), Guid.NewGuid());

        Assert.Equal(requestId, await seen.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // ---- The two sagas on the in-memory harness (T038 c and d) -------------------------------

    private sealed class SagaHarness : IAsyncDisposable
    {
        /// <summary>A reply address whose name contains this is one the bus never completes a send to.</summary>
        public const string Unreachable = "unreachable-reply";

        public static readonly Uri UnreachableAddress = new($"loopback://localhost/{Unreachable}");

        public CapturingLoggerProvider Logs { get; } = new();
        public ServiceProvider Provider { get; }
        public ITestHarness Harness { get; }
        public ISagaStateMachineTestHarness<OA.OrderActionSaga, OA.OrderActionSagaState> Action { get; }
        public ISagaStateMachineTestHarness<OI.OrderInvestigationSaga, OI.OrderInvestigationSagaState> Investigation { get; }

        public SagaHarness()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["BusReplies:SendTimeoutSeconds"] = "1" })
                .Build();

            Provider = new ServiceCollection()
                .AddLogging(b => b.AddProvider(Logs))
                .AddBusReplies(configuration)
                .AddOrderActionMetrics()
                .AddOrderActionLifecycle(configuration)
                .AddOrderInvestigationLifecycle(configuration)
                .AddMassTransitTestHarness(x =>
                {
                    // One message at a time per saga endpoint: a reply that pinned its consumer
                    // would stall the next message, which is exactly what must not happen.
                    x.AddSagaStateMachine<OA.OrderActionSaga, OA.OrderActionSagaState>()
                        .InMemoryRepository()
                        .Endpoint(e => e.ConcurrentMessageLimit = 1);
                    x.AddSagaStateMachine<OI.OrderInvestigationSaga, OI.OrderInvestigationSagaState>()
                        .InMemoryRepository()
                        .Endpoint(e => e.ConcurrentMessageLimit = 1);

                    x.UsingInMemory((context, cfg) =>
                    {
                        cfg.ConfigureSend(s => s.UseExecuteAsync(async sendContext =>
                        {
                            if (sendContext.DestinationAddress?.AbsolutePath.Contains(Unreachable, StringComparison.Ordinal) == true)
                            {
                                await Task.Delay(Timeout.Infinite, sendContext.CancellationToken);
                            }
                        }));
                        cfg.ConfigureEndpoints(context);
                    });
                })
                .BuildServiceProvider(true);

            Harness = Provider.GetRequiredService<ITestHarness>();
            Action = Harness.GetSagaStateMachineHarness<OA.OrderActionSaga, OA.OrderActionSagaState>();
            Investigation = Harness.GetSagaStateMachineHarness<OI.OrderInvestigationSaga, OI.OrderInvestigationSagaState>();
        }

        public async Task<Guid> RequestRefundAwaitingApprovalAsync(string orderId)
        {
            var client = Harness.GetRequestClient<RequestOrderRefund>();
            var response = client.GetResponse<OrderActionRequestResult>(
                new RequestOrderRefund(orderId, null, null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10));

            var ids = await Action.Exists(x => x.OrderId == orderId, Action.StateMachine.Validating, TimeSpan.FromSeconds(5));
            Assert.NotNull(ids);
            var correlationId = ids[0];

            await Harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.Succeeded, SampleOrder(orderId)));
            Assert.NotNull(await Action.Exists(correlationId, Action.StateMachine.AwaitingApproval, TimeSpan.FromSeconds(5)));
            Assert.Equal(OrderActionStatus.AwaitingApproval, (await response).Message.Status);
            return correlationId;
        }

        public async ValueTask DisposeAsync() => await Provider.DisposeAsync();
    }

    private static OrderSummary SampleOrder(string orderId) => new(
        orderId, "CUST-003", "processing", 299.99m, DateOnly.FromDateTime(DateTime.UtcNow), null,
        [new OrderLineItem("SKU-ELEC-001", "Wireless Headphones Pro", 1, 299.99m)]);

    [Fact]
    public async Task ARejectWhoseReplyAddressIsUnreachable_StillCommitsTheTransition_AndTheNextMessageIsConsumed()
    {
        await using var h = new SagaHarness();
        await h.Harness.Start();
        var correlationId = await h.RequestRefundAwaitingApprovalAsync("ORD-0003");

        await h.Harness.Bus.Publish(new RejectOrderAction(correlationId, null, TestCallers.Bob), c =>
        {
            c.ResponseAddress = SagaHarness.UnreachableAddress;
            c.RequestId = Guid.NewGuid();
        });

        // The very next message on the same, one-at-a-time endpoint.
        await h.Harness.Bus.Publish(new RequestOrderRefund("ORD-0004", null, null, TestCallers.Alice));
        var started = await h.Action.Exists(x => x.OrderId == "ORD-0004", h.Action.StateMachine.Validating, TimeSpan.FromSeconds(8));
        Assert.NotNull(started);

        Assert.NotNull(await h.Action.Exists(correlationId, h.Action.StateMachine.Rejected, TimeSpan.FromSeconds(8)));
        Assert.True(await h.Harness.Published.Any<NotificationRequested>(m => m.Context.Message.Outcome == "Rejected"));
        var entry = Assert.Single(h.Logs.Named("bus.reply_dropped"));
        Assert.Contains(entry.State, kv => kv.Key == "Reference" && Equals(kv.Value, correlationId));
    }

    [Fact]
    public async Task AnExecutionOutcomeWhoseStoredReplyAddressIsUnreachable_StillCompletesTheSaga()
    {
        await using var h = new SagaHarness();
        await h.Harness.Start();
        var correlationId = await h.RequestRefundAwaitingApprovalAsync("ORD-0003");

        await h.Harness.Bus.Publish(new ApproveOrderAction(correlationId, TestCallers.Bob), c =>
        {
            c.ResponseAddress = SagaHarness.UnreachableAddress;
            c.RequestId = Guid.NewGuid();
        });
        Assert.NotNull(await h.Action.Exists(correlationId, h.Action.StateMachine.Executing, TimeSpan.FromSeconds(5)));

        await h.Harness.Bus.Publish(new OrderActionExecutionCompleted(correlationId, OrderActionExecutionOutcome.Executed, "done", "processing"));

        Assert.NotNull(await h.Action.Exists(correlationId, h.Action.StateMachine.Completed, TimeSpan.FromSeconds(8)));
        Assert.True(await h.Harness.Published.Any<NotificationRequested>(m => m.Context.Message.Outcome == "Executed"));
        Assert.Single(h.Logs.Named("bus.reply_dropped"));
    }

    [Fact]
    public async Task AnAlreadyDecidedAnswerToAnUnreachableAddress_IsDropped_NotPinned()
    {
        await using var h = new SagaHarness();
        await h.Harness.Start();
        var correlationId = await h.RequestRefundAwaitingApprovalAsync("ORD-0003");
        await h.Harness.Bus.Publish(new RejectOrderAction(correlationId, null, TestCallers.Bob));
        Assert.NotNull(await h.Action.Exists(correlationId, h.Action.StateMachine.Rejected, TimeSpan.FromSeconds(5)));

        await h.Harness.Bus.Publish(new RejectOrderAction(correlationId, null, TestCallers.Bob), c =>
        {
            c.ResponseAddress = SagaHarness.UnreachableAddress;
            c.RequestId = Guid.NewGuid();
        });
        await h.Harness.Bus.Publish(new RejectOrderAction(Guid.NewGuid(), null, TestCallers.Bob), c =>
        {
            c.ResponseAddress = SagaHarness.UnreachableAddress;
            c.RequestId = Guid.NewGuid();
        });

        // Both answers (AlreadyDecided, then NotFound for an unknown reference) are dropped after
        // the bound; the endpoint then takes a fresh request.
        await h.Harness.Bus.Publish(new RequestOrderCancellation("ORD-0005", null, TestCallers.Alice));
        Assert.NotNull(await h.Action.Exists(x => x.OrderId == "ORD-0005", h.Action.StateMachine.Validating, TimeSpan.FromSeconds(8)));
        Assert.Equal(2, h.Logs.Named("bus.reply_dropped").Count());
    }

    [Fact]
    public async Task TheInvestigationResultToAnUnreachableAddress_IsDropped_AndTheSagaStillCompletes()
    {
        await using var h = new SagaHarness();
        await h.Harness.Start();

        await h.Harness.Bus.Publish(new InvestigateOrderRootCause("ORD-0003"), c =>
        {
            c.ResponseAddress = SagaHarness.UnreachableAddress;
            c.RequestId = Guid.NewGuid();
        });
        var ids = await h.Investigation.Exists(x => x.OrderId == "ORD-0003", h.Investigation.StateMachine.Investigating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        var correlationId = ids[0];

        await h.Harness.Bus.Publish(new OrderFindingReported(correlationId, SourceFindingStatus.Succeeded, SampleOrder("ORD-0003")));
        await h.Harness.Bus.Publish(new InventoryFindingReported(correlationId, SourceFindingStatus.Succeeded, [], []));
        await h.Harness.Bus.Publish(new ProductFindingReported(correlationId, SourceFindingStatus.Succeeded, [], []));

        Assert.NotNull(await h.Investigation.Exists(correlationId, h.Investigation.StateMachine.Completed, TimeSpan.FromSeconds(8)));
        var entry = Assert.Single(h.Logs.Named("bus.reply_dropped"));
        Assert.Contains(entry.State, kv => kv.Key == "Reference" && Equals(kv.Value, correlationId));
    }

    // ---- Correlation after the RespondAsync rewrite (T038 d) ---------------------------------

    [Fact]
    public async Task ARequestClient_StillReceivesEverySagaResponse()
    {
        await using var h = new SagaHarness();
        await h.Harness.Start();

        // Rejected: an in-context reply.
        var rejectRef = await h.RequestRefundAwaitingApprovalAsync("ORD-0003");
        var rejected = await h.Harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(rejectRef, "no", TestCallers.Bob), timeout: RequestTimeout.After(s: 5));
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejected.Message.DecisionStatus);

        // AlreadyDecided and NotFound.
        var again = await h.Harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(rejectRef, null, TestCallers.Bob), timeout: RequestTimeout.After(s: 5));
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, again.Message.DecisionStatus);
        var missing = await h.Harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(Guid.NewGuid(), TestCallers.Bob), timeout: RequestTimeout.After(s: 5));
        Assert.Equal(OrderActionDecisionOutcome.NotFound, missing.Message.DecisionStatus);

        // Refused self-approval: an in-context reply that leaves the action pending.
        var pendingRef = await h.RequestRefundAwaitingApprovalAsync("ORD-0004");
        var refused = await h.Harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(pendingRef, TestCallers.Alice), timeout: RequestTimeout.After(s: 5));
        Assert.Equal(OrderActionDecisionOutcome.SelfApprovalRefused, refused.Message.DecisionStatus);

        // Approved: the reply goes to the stored address once execution reports.
        var approval = h.Harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(pendingRef, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        Assert.NotNull(await h.Action.Exists(pendingRef, h.Action.StateMachine.Executing, TimeSpan.FromSeconds(5)));
        await h.Harness.Bus.Publish(new OrderActionExecutionCompleted(pendingRef, OrderActionExecutionOutcome.Executed, "done", "processing"));
        var approved = await approval;
        Assert.Equal(OrderActionDecisionOutcome.Approved, approved.Message.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, approved.Message.ExecutionOutcome);

        // The investigation result, through its stored address.
        var investigation = h.Harness.GetRequestClient<InvestigateOrderRootCause>()
            .GetResponse<RootCauseInvestigationResult>(new InvestigateOrderRootCause("ORD-0001"), timeout: RequestTimeout.After(s: 10));
        var ids = await h.Investigation.Exists(x => x.OrderId == "ORD-0001", h.Investigation.StateMachine.Investigating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        await h.Harness.Bus.Publish(new OrderFindingReported(ids[0], SourceFindingStatus.Succeeded, SampleOrder("ORD-0001")));
        await h.Harness.Bus.Publish(new InventoryFindingReported(ids[0], SourceFindingStatus.Succeeded, [], []));
        await h.Harness.Bus.Publish(new ProductFindingReported(ids[0], SourceFindingStatus.Succeeded, [], []));
        Assert.Equal("ORD-0001", (await investigation).Message.OrderId);

        Assert.Empty(h.Logs.Named("bus.reply_dropped"));
    }
}
