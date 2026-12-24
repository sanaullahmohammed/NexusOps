using NexusOps.Contracts.Configuration;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Reflection;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.Bus;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Covers spec 006 User Story 4 at the execution-consumer level: a refund's single dependency, a
/// cancellation's two dependencies (order then inventory), and the compensation trigger when the
/// second dependency fails after the first already succeeded. Each test wires the real
/// <see cref="OA.OrderActionExecutionConsumer"/> against small stand-in consumers for the two
/// domain services, using MassTransit's in-memory test harness — mirrors
/// <c>InvestigationFanOutConsumerTests.cs</c>'s (feature 005) shape exactly.
/// </summary>
public sealed class OrderActionExecutionConsumerTests
{
    private static readonly OrderLineItem[] SampleLineItems = [new("SKU-ELEC-001", "Wireless Headphones Pro", 1, 299.99m)];

    private sealed class SucceedingOrderMutationConsumer : IConsumer<ExecuteOrderMutation>
    {
        public Task Consume(ConsumeContext<ExecuteOrderMutation> context) =>
            context.RespondAsync(new OrderMutationExecuted(context.Message.CorrelationId, true, null, "Processing", SampleLineItems));
    }

    private sealed class FailingOrderMutationConsumer : IConsumer<ExecuteOrderMutation>
    {
        public Task Consume(ConsumeContext<ExecuteOrderMutation> context) =>
            context.RespondAsync(new OrderMutationExecuted(context.Message.CorrelationId, false, "Order is already refunded.", "Refunded", []));
    }

    private sealed class SucceedingInventoryRestockConsumer : IConsumer<ExecuteInventoryRestock>
    {
        public Task Consume(ConsumeContext<ExecuteInventoryRestock> context) =>
            context.RespondAsync(new InventoryRestockExecuted(context.Message.CorrelationId, true, null));
    }

    private sealed class FailingInventoryRestockConsumer : IConsumer<ExecuteInventoryRestock>
    {
        public Task Consume(ConsumeContext<ExecuteInventoryRestock> context) =>
            context.RespondAsync(new InventoryRestockExecuted(context.Message.CorrelationId, false, "Inventory service is having a bad day."));
    }

    private sealed class SucceedingCompensateConsumer : IConsumer<CompensateOrderMutation>
    {
        public Task Consume(ConsumeContext<CompensateOrderMutation> context) =>
            context.RespondAsync(new OrderMutationCompensated(context.Message.CorrelationId, true));
    }

    [Fact]
    public async Task Refund_OrderMutationSucceeds_PublishesExecuted()
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OA.OrderActionExecutionConsumer>();
                x.AddConsumer<SucceedingOrderMutationConsumer>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var correlationId = Guid.NewGuid();
        await harness.Bus.Publish(new BeginOrderActionExecution(correlationId, OrderActionType.Refund, "ORD-0003", 299.99m));

        Assert.True(await harness.Published.Any<OrderActionExecutionCompleted>(m => m.Context.Message.Outcome == OrderActionExecutionOutcome.Executed));
        Assert.False(await harness.Consumed.Any<ExecuteInventoryRestock>());
    }

    [Fact]
    public async Task Cancellation_BothDependenciesSucceed_PublishesExecutedWithNoCompensation()
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OA.OrderActionExecutionConsumer>();
                x.AddConsumer<SucceedingOrderMutationConsumer>();
                x.AddConsumer<SucceedingInventoryRestockConsumer>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var correlationId = Guid.NewGuid();
        await harness.Bus.Publish(new BeginOrderActionExecution(correlationId, OrderActionType.Cancellation, "ORD-0003", null));

        Assert.True(await harness.Published.Any<OrderActionExecutionCompleted>(m => m.Context.Message.Outcome == OrderActionExecutionOutcome.Executed));
        Assert.False(await harness.Consumed.Any<CompensateOrderMutation>());
    }

    [Fact]
    public async Task Cancellation_InventoryFailsAfterOrderSucceeds_CompensatesAndPublishesFailedAndCompensated()
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OA.OrderActionExecutionConsumer>();
                x.AddConsumer<SucceedingOrderMutationConsumer>();
                x.AddConsumer<FailingInventoryRestockConsumer>();
                x.AddConsumer<SucceedingCompensateConsumer>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var correlationId = Guid.NewGuid();
        await harness.Bus.Publish(new BeginOrderActionExecution(correlationId, OrderActionType.Cancellation, "ORD-0003", null));

        Assert.True(await harness.Consumed.Any<CompensateOrderMutation>(m => m.Context.Message.RevertToStatus == "Processing"));
        Assert.True(await harness.Published.Any<OrderActionExecutionCompleted>(m => m.Context.Message.Outcome == OrderActionExecutionOutcome.FailedAndCompensated));
    }

    [Fact]
    public async Task Cancellation_OrderMutationItselfFails_PublishesFailedWithoutAttemptingInventoryOrCompensation()
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OA.OrderActionExecutionConsumer>();
                x.AddConsumer<FailingOrderMutationConsumer>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var correlationId = Guid.NewGuid();
        await harness.Bus.Publish(new BeginOrderActionExecution(correlationId, OrderActionType.Cancellation, "ORD-0003", null));

        Assert.True(await harness.Published.Any<OrderActionExecutionCompleted>(m => m.Context.Message.Outcome == OrderActionExecutionOutcome.Failed));
        Assert.False(await harness.Consumed.Any<ExecuteInventoryRestock>());
        Assert.False(await harness.Consumed.Any<CompensateOrderMutation>());
    }
    // ---- Feature 030: every row of the outcome table (FR-009, SC-003, FR-015, SC-007) ----------

    private sealed class ThrowingOrderMutationConsumer : IConsumer<ExecuteOrderMutation>
    {
        public Task Consume(ConsumeContext<ExecuteOrderMutation> context) => throw new InvalidOperationException("order fault");
    }

    private sealed class ThrowingInventoryRestockConsumer : IConsumer<ExecuteInventoryRestock>
    {
        public Task Consume(ConsumeContext<ExecuteInventoryRestock> context) => throw new InvalidOperationException("restock fault");
    }

    private sealed class RefusingCompensateConsumer : IConsumer<CompensateOrderMutation>
    {
        public const string Refusal = "the order is not in the state this reversal expects";

        public Task Consume(ConsumeContext<CompensateOrderMutation> context) =>
            context.RespondAsync(new OrderMutationCompensated(context.Message.CorrelationId, false, Refusal));
    }

    private sealed class ThrowingCompensateConsumer : IConsumer<CompensateOrderMutation>
    {
        public Task Consume(ConsumeContext<CompensateOrderMutation> context) => throw new InvalidOperationException("reversal fault");
    }

    /// <summary>Answers after about 4.5 s: just inside the 5 s per-leg bound.</summary>
    private sealed class SlowSucceedingOrderMutationConsumer : IConsumer<ExecuteOrderMutation>
    {
        public async Task Consume(ConsumeContext<ExecuteOrderMutation> context)
        {
            await Task.Delay(TimeSpan.FromSeconds(4.5));
            await context.RespondAsync(new OrderMutationExecuted(context.Message.CorrelationId, true, null, "Processing", SampleLineItems));
        }
    }

    /// <summary>Faults after about 4.5 s: just inside the 5 s per-leg bound.</summary>
    private sealed class SlowThrowingInventoryRestockConsumer : IConsumer<ExecuteInventoryRestock>
    {
        public async Task Consume(ConsumeContext<ExecuteInventoryRestock> context)
        {
            await Task.Delay(TimeSpan.FromSeconds(4.5));
            throw new InvalidOperationException("slow restock fault");
        }
    }

    private sealed record Run(OrderActionExecutionCompleted Completed, bool ReversalSent, bool RestockSent, TimeSpan Elapsed);

    /// <summary>Runs the real consumer against whichever stand-in service consumers the test registers; a leg with none times out.</summary>
    private static async Task<Run> RunAsync(OrderActionType actionType, Action<IBusRegistrationConfigurator> services)
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OA.OrderActionExecutionConsumer>();
                services(x);
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var clock = Stopwatch.StartNew();
        await harness.Bus.Publish(new BeginOrderActionExecution(Guid.NewGuid(), actionType, "ORD-0003", actionType == OrderActionType.Refund ? 299.99m : null));
        Assert.True(await harness.Published.Any<OrderActionExecutionCompleted>());
        clock.Stop();

        var completed = Assert.Single(await harness.Published.SelectAsync<OrderActionExecutionCompleted>().ToListAsync()).Context.Message;
        return new Run(
            completed,
            await harness.Published.Any<CompensateOrderMutation>(),
            await harness.Published.Any<ExecuteInventoryRestock>(),
            clock.Elapsed);
    }

    private const string CancelledAndReleaseFailed =
        "Cancellation for order ORD-0003: the order was cancelled (confirmed) and the stock release failed (Inventory service is having a bad day.).";

    [Fact]
    public async Task Row_OrderLegTimesOut_RequiresReconciliation_OrderUnconfirmed_NoStockRelease()
    {
        var run = await RunAsync(OrderActionType.Cancellation, _ => { });

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.OrderUnconfirmed, run.Completed.ReconciliationReason);
        Assert.Equal("unknown", run.Completed.PriorStatus);
        Assert.Equal(
            "Cancellation for order ORD-0003: the order change was sent but not confirmed (the order service did not answer in time), so it may have been applied. " +
            "No stock was released. Check the order before acting.",
            run.Completed.Detail);
        Assert.False(run.RestockSent);
        Assert.False(run.ReversalSent);
    }

    [Fact]
    public async Task Row_RefundOrderLegTimesOut_TheDetailOmitsTheStockSentence()
    {
        var run = await RunAsync(OrderActionType.Refund, _ => { });

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.OrderUnconfirmed, run.Completed.ReconciliationReason);
        Assert.Equal(
            "Refund for order ORD-0003: the order change was sent but not confirmed (the order service did not answer in time), so it may have been applied. " +
            "Check the order before acting.",
            run.Completed.Detail);
    }

    [Fact]
    public async Task Row_OrderLegFaults_Failed_WithNoReason()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x => x.AddConsumer<ThrowingOrderMutationConsumer>());

        Assert.Equal(OrderActionExecutionOutcome.Failed, run.Completed.Outcome);
        Assert.Null(run.Completed.ReconciliationReason);
        Assert.Equal("The order service reported a failure for order ORD-0003; nothing was changed.", run.Completed.Detail);
        Assert.False(run.RestockSent);
        Assert.False(run.ReversalSent);
    }

    [Fact]
    public async Task Row_OrderLegRefuses_Failed_WithTheServicesOwnReason_Unchanged()
    {
        var run = await RunAsync(OrderActionType.Refund, x => x.AddConsumer<FailingOrderMutationConsumer>());

        Assert.Equal(OrderActionExecutionOutcome.Failed, run.Completed.Outcome);
        Assert.Null(run.Completed.ReconciliationReason);
        Assert.Equal("Order is already refunded.", run.Completed.Detail);
        Assert.Equal("Refunded", run.Completed.PriorStatus);
    }

    [Fact]
    public async Task Row_RestockTimesOutAfterASuccessfulCancellation_RestockUnconfirmed_AndNoReversal()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x => x.AddConsumer<SucceedingOrderMutationConsumer>());

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.RestockUnconfirmed, run.Completed.ReconciliationReason);
        Assert.Equal("Processing", run.Completed.PriorStatus);
        Assert.Equal(
            "Cancellation for order ORD-0003: the order was cancelled (confirmed). The stock release was not confirmed " +
            "(the inventory service did not answer in time) and may still land. The order was not reverted.",
            run.Completed.Detail);
        Assert.False(run.ReversalSent);
    }

    [Fact]
    public async Task Row_RestockRefusedAndReversalConfirmed_FailedAndCompensated_WithTheNewDetail()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SucceedingOrderMutationConsumer>();
            x.AddConsumer<FailingInventoryRestockConsumer>();
            x.AddConsumer<SucceedingCompensateConsumer>();
        });

        Assert.Equal(OrderActionExecutionOutcome.FailedAndCompensated, run.Completed.Outcome);
        Assert.Null(run.Completed.ReconciliationReason);
        Assert.True(run.ReversalSent);
        Assert.Equal(
            "Cancellation for order ORD-0003 could not complete: the stock release failed (Inventory service is having a bad day.). " +
            "The order was reverted (confirmed).",
            run.Completed.Detail);
    }

    [Fact]
    public async Task Row_RestockFaults_AReversalIsSent_AndTheFaultTextIsQuoted()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SucceedingOrderMutationConsumer>();
            x.AddConsumer<ThrowingInventoryRestockConsumer>();
            x.AddConsumer<SucceedingCompensateConsumer>();
        });

        Assert.True(run.ReversalSent);
        Assert.Equal(OrderActionExecutionOutcome.FailedAndCompensated, run.Completed.Outcome);
        Assert.Equal(
            "Cancellation for order ORD-0003 could not complete: the stock release failed (the inventory service reported a failure). " +
            "The order was reverted (confirmed).",
            run.Completed.Detail);
    }

    [Fact]
    public async Task Row_ReversalRefused_CompensationRefused_AndTheDetailQuotesTheFailureReason()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SucceedingOrderMutationConsumer>();
            x.AddConsumer<FailingInventoryRestockConsumer>();
            x.AddConsumer<RefusingCompensateConsumer>();
        });

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.CompensationRefused, run.Completed.ReconciliationReason);
        Assert.Equal(
            CancelledAndReleaseFailed + $" The reversal was refused: {RefusingCompensateConsumer.Refusal}. The order is still cancelled.",
            run.Completed.Detail);
    }

    [Fact]
    public async Task Row_ReversalFaults_CompensationFailed()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SucceedingOrderMutationConsumer>();
            x.AddConsumer<FailingInventoryRestockConsumer>();
            x.AddConsumer<ThrowingCompensateConsumer>();
        });

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.CompensationFailed, run.Completed.ReconciliationReason);
        Assert.Equal(CancelledAndReleaseFailed + " The reversal failed. The order is still cancelled.", run.Completed.Detail);
    }

    [Fact]
    public async Task Row_ReversalTimesOut_CompensationUnconfirmed()
    {
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SucceedingOrderMutationConsumer>();
            x.AddConsumer<FailingInventoryRestockConsumer>();
        });

        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.CompensationUnconfirmed, run.Completed.ReconciliationReason);
        Assert.Equal(
            CancelledAndReleaseFailed + " The reversal was not confirmed (the order service did not answer the reversal in time); " +
            "the order may or may not have been reverted.",
            run.Completed.Detail);
    }

    [Fact]
    public async Task WorstCase_ThreeLegsAtAboutTheBound_PublishesTheCompletionInUnderTwentySeconds()
    {
        // FR-015, SC-007: the order leg and the restock leg each answer at about 4.5 s (the restock
        // with a fault), and the reversal has no consumer, so it waits its whole 5 s bound.
        var run = await RunAsync(OrderActionType.Cancellation, x =>
        {
            x.AddConsumer<SlowSucceedingOrderMutationConsumer>();
            x.AddConsumer<SlowThrowingInventoryRestockConsumer>();
        });

        Assert.True(run.Elapsed < TimeSpan.FromSeconds(20), $"Took {run.Elapsed}.");
        Assert.True(run.Elapsed > TimeSpan.FromSeconds(13), $"Took only {run.Elapsed}: a leg was not waited for.");
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, run.Completed.Outcome);
        Assert.Equal(ReconciliationReasons.CompensationUnconfirmed, run.Completed.ReconciliationReason);
        Assert.True(run.ReversalSent);
    }

    // ---- Another transport exception is unconfirmed, like a timeout; a consume's own cancellation is not classed ----

    /// <summary>A consume context that only carries what the consumer reads: the message, the token and a publish that records.</summary>
    private class ContextProxy : DispatchProxy
    {
        private BeginOrderActionExecution _message = null!;
        private CancellationToken _token;

        public List<object> Published { get; } = [];

        public static (ConsumeContext<BeginOrderActionExecution> Context, ContextProxy State) Create(
            BeginOrderActionExecution message, CancellationToken token = default)
        {
            var proxy = Create<ConsumeContext<BeginOrderActionExecution>, ContextProxy>();
            var state = (ContextProxy)(object)proxy;
            state._message = message;
            state._token = token;
            return (proxy, state);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_Message": return _message;
                case "get_CancellationToken": return _token;
                case "Publish":
                    Published.Add(args![0]!);
                    return Task.CompletedTask;
            }

            return targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : targetMethod?.ReturnType == typeof(Task) ? Task.CompletedTask : null;
        }
    }

    private static readonly OrderMutationExecuted OrderChanged = new(Guid.Empty, true, null, "Processing", SampleLineItems);
    private static readonly InventoryRestockExecuted RestockRefused = new(Guid.Empty, false, "out of luck");

    private static IRequestClient<ExecuteOrderMutation> OrderAnswers() =>
        FakeRequestClient.Responding<ExecuteOrderMutation, OrderMutationExecuted>(OrderChanged);

    private static IRequestClient<ExecuteInventoryRestock> RestockRefuses() =>
        FakeRequestClient.Responding<ExecuteInventoryRestock, InventoryRestockExecuted>(RestockRefused);

    private static IRequestClient<CompensateOrderMutation> NoReversal() =>
        FakeRequestClient.Throwing<CompensateOrderMutation>(new ReversalSentException());

    private sealed class ReversalSentException() : Exception("A reversal must not be sent in this case.");

    private static BeginOrderActionExecution Cancellation => new(Guid.NewGuid(), OrderActionType.Cancellation, "ORD-0003", null);

    [Fact]
    public async Task AnotherExceptionOnTheOrderLeg_IsUnconfirmed_LikeATimeout()
    {
        var consumer = new OA.OrderActionExecutionConsumer(
            FakeRequestClient.Throwing<ExecuteOrderMutation>(new InvalidOperationException("socket closed")),
            RestockRefuses(), NoReversal(), Options.Create(new StepTimeoutOptions()));
        var (context, state) = ContextProxy.Create(Cancellation);

        await consumer.Consume(context);

        var completed = Assert.IsType<OrderActionExecutionCompleted>(Assert.Single(state.Published));
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, completed.Outcome);
        Assert.Equal(ReconciliationReasons.OrderUnconfirmed, completed.ReconciliationReason);
        Assert.Equal("unknown", completed.PriorStatus);
        Assert.Contains("(the request to the order service could not be completed)", completed.Detail);
        Assert.DoesNotContain("socket closed", completed.Detail);
    }

    [Fact]
    public async Task AnotherExceptionOnTheRestockLeg_IsUnconfirmed_AndSendsNoReversal()
    {
        var consumer = new OA.OrderActionExecutionConsumer(
            OrderAnswers(), FakeRequestClient.Throwing<ExecuteInventoryRestock>(new InvalidOperationException("socket closed")), NoReversal(), Options.Create(new StepTimeoutOptions()));
        var (context, state) = ContextProxy.Create(Cancellation);

        await consumer.Consume(context);

        var completed = Assert.IsType<OrderActionExecutionCompleted>(Assert.Single(state.Published));
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, completed.Outcome);
        Assert.Equal(ReconciliationReasons.RestockUnconfirmed, completed.ReconciliationReason);
        Assert.Contains("(the request to the inventory service could not be completed)", completed.Detail);
    }

    [Fact]
    public async Task AnotherExceptionOnTheReversal_IsUnconfirmed()
    {
        var consumer = new OA.OrderActionExecutionConsumer(
            OrderAnswers(), RestockRefuses(), FakeRequestClient.Throwing<CompensateOrderMutation>(new InvalidOperationException("socket closed")), Options.Create(new StepTimeoutOptions()));
        var (context, state) = ContextProxy.Create(Cancellation);

        await consumer.Consume(context);

        var completed = Assert.IsType<OrderActionExecutionCompleted>(Assert.Single(state.Published));
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, completed.Outcome);
        Assert.Equal(ReconciliationReasons.CompensationUnconfirmed, completed.ReconciliationReason);
        Assert.Contains("(the request to the order service could not be completed)", completed.Detail);
    }

    [Fact]
    public async Task TheConsumesOwnCancellation_IsRethrown_AndNothingIsPublished()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var consumer = new OA.OrderActionExecutionConsumer(
            FakeRequestClient.Throwing<ExecuteOrderMutation>(new OperationCanceledException(cancelled.Token)),
            RestockRefuses(), NoReversal(), Options.Create(new StepTimeoutOptions()));
        var (context, state) = ContextProxy.Create(Cancellation, cancelled.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consumer.Consume(context));

        Assert.Empty(state.Published);
    }
}
