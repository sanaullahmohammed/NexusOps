using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.InventoryService.Consumers;
using NexusOps.InventoryService.Data;
using NexusOps.OrderService.Consumers;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Models;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 030, FR-005 and SC-001: a repeated, retried or half-lost execution of one action ends as
/// one execution would. These are cases H1a to H1d of the design spike's harness, with their
/// assertions inverted: at 418c036 each of them ended <c>Failed</c> (or faulted) while the order was
/// already changed.
/// <para>
/// One harness holds the real <see cref="OrderActionExecutionConsumer"/>, the two domain consumers
/// that answer its legs, and <see cref="OA.OrderActionSaga"/> on an in-memory repository, over the
/// in-memory bus with the orchestrator's retry policy. The saga's request and validation step is
/// driven by hand (its validation consumer is not registered), as <c>OrderActionSagaTests</c> does.
/// </para>
/// </summary>
public sealed class OrderActionRepeatTests
{
    private const decimal RefundAmount = 25m;

    private sealed class Rig(ServiceProvider provider, OrderMutationOverlay orders, InventoryMutationOverlay inventory, int[] publishFailures) : IAsyncDisposable
    {
        public ITestHarness Harness { get; } = provider.GetRequiredService<ITestHarness>();
        public ISagaStateMachineTestHarness<OA.OrderActionSaga, OA.OrderActionSagaState> Saga { get; } =
            provider.GetRequiredService<ITestHarness>().GetSagaStateMachineHarness<OA.OrderActionSaga, OA.OrderActionSagaState>();
        public OrderMutationOverlay Orders { get; } = orders;
        public InventoryMutationOverlay Inventory { get; } = inventory;

        /// <summary>How many times the injected publish failure has fired.</summary>
        public int PublishFailures => Volatile.Read(ref publishFailures[0]);

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    /// <param name="failFirstCompletionPublish">Makes the first publish of <see cref="OrderActionExecutionCompleted"/> throw, as a broker blip would.</param>
    private static async Task<Rig> StartAsync(bool failFirstCompletionPublish = false)
    {
        var orders = new OrderMutationOverlay();
        var inventory = new InventoryMutationOverlay();
        var failures = new int[1];

        var provider = new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddSingleton(orders)
            .AddSingleton(inventory)
            .AddLogging()
            .AddBusReplies(new ConfigurationBuilder().Build())
            .AddOrderActionMetrics()
            .AddOrderActionLifecycle(new ConfigurationBuilder().Build())
            .AddMassTransitTestHarness(x =>
            {
                x.AddSagaStateMachine<OA.OrderActionSaga, OA.OrderActionSagaState>().InMemoryRepository();
                x.AddConsumer<OrderActionExecutionConsumer>();
                x.AddConsumer<ExecuteOrderMutationConsumer>();
                x.AddConsumer<ExecuteInventoryRestockConsumer>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();

                x.UsingInMemory((context, cfg) =>
                {
                    if (failFirstCompletionPublish)
                    {
                        cfg.ConfigurePublish(p => p.UseExecute(ctx =>
                        {
                            if (ctx is PublishContext<OrderActionExecutionCompleted> && Interlocked.CompareExchange(ref failures[0], 1, 0) == 0)
                            {
                                throw new InvalidOperationException("simulated broker failure while publishing the completion");
                            }
                        }));
                    }

                    // The orchestrator's own policy (WorkflowOrchestratorBus.cs): retry the whole consumer.
                    cfg.UseMessageRetry(r => r.Intervals(50, 100, 200, 500));
                    cfg.ConfigureEndpoints(context);
                });
            })
            .BuildServiceProvider(true);

        var rig = new Rig(provider, orders, inventory, failures);
        await rig.Harness.Start();
        return rig;
    }

    private static OrderSummary Summary(string orderId, string status, decimal total) =>
        new(orderId, "CUST-TEST", status, total, DateOnly.FromDateTime(DateTime.UtcNow), null, []);

    /// <summary>Requests an action as alice and completes its validation, leaving it <c>AwaitingApproval</c>.</summary>
    private static async Task<Guid> RequestAsync(Rig rig, OrderActionType type, string orderId, string status, decimal total)
    {
        Task<Response<OrderActionRequestResult>> reply = type == OrderActionType.Refund
            ? rig.Harness.GetRequestClient<RequestOrderRefund>().GetResponse<OrderActionRequestResult>(
                new RequestOrderRefund(orderId, RefundAmount, null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10))
            : rig.Harness.GetRequestClient<RequestOrderCancellation>().GetResponse<OrderActionRequestResult>(
                new RequestOrderCancellation(orderId, null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10));

        var ids = await rig.Saga.Exists(x => x.OrderId == orderId, rig.Saga.StateMachine.Validating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        var id = ids[0];

        await rig.Harness.Bus.Publish(new ActionValidationCompleted(id, SourceFindingStatus.Succeeded, Summary(orderId, status, total)));
        await reply;
        return id;
    }

    private static async Task<OrderActionDecisionResult> ApproveAsync(Rig rig, Guid id) =>
        (await rig.Harness.GetRequestClient<ApproveOrderAction>().GetResponse<OrderActionDecisionResult>(
            new ApproveOrderAction(id, TestCallers.Bob), timeout: RequestTimeout.After(s: 20))).Message;

    /// <summary>Waits until <paramref name="count"/> completions for <paramref name="id"/> have been published, then lets the bus drain.</summary>
    private static async Task<List<OrderActionExecutionCompleted>> CompletionsAsync(Rig rig, Guid id, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        List<OrderActionExecutionCompleted> published;
        while (true)
        {
            published = Published(rig, id);
            if (published.Count >= count || DateTime.UtcNow > deadline)
            {
                break;
            }

            await Task.Delay(25);
        }

        await rig.Harness.InactivityTask;
        return Published(rig, id);
    }

    private static List<OrderActionExecutionCompleted> Published(Rig rig, Guid id) =>
        [.. rig.Harness.Published.Select<OrderActionExecutionCompleted>(m => m.Context.Message.CorrelationId == id).Select(m => m.Context.Message)];

    private static OrderMutationOverride OrderNow(Rig rig, string orderId)
    {
        Assert.True(rig.Orders.TryGet(orderId, out var order), $"{orderId} was never changed");
        return order;
    }

    private static Task RepeatAsync(Rig rig, Guid id, OrderActionType type, string orderId, decimal? amount) =>
        rig.Harness.Bus.Publish(new BeginOrderActionExecution(id, type, orderId, amount));

    // H1a: a refund's execution delivered again.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Refund_DeliveredAgain_EveryCompletionIsExecuted_AndTheOrderIsRefundedOnce(int deliveries)
    {
        await using var rig = await StartAsync();
        var id = await RequestAsync(rig, OrderActionType.Refund, "ORD-0004", "shipped", 134.97m);

        var decision = await ApproveAsync(rig, id);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);

        for (var i = 1; i < deliveries; i++)
        {
            await RepeatAsync(rig, id, OrderActionType.Refund, "ORD-0004", RefundAmount);
        }

        var completions = await CompletionsAsync(rig, id, deliveries);

        Assert.Equal(deliveries, completions.Count);
        Assert.All(completions, c =>
        {
            Assert.Equal(OrderActionExecutionOutcome.Executed, c.Outcome);
            Assert.Null(c.ReconciliationReason);
        });
        var order = OrderNow(rig, "ORD-0004");
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundAmount, order.RefundedAmount);
    }

    // H1b: a cancellation's execution delivered again.
    [Fact]
    public async Task Cancellation_DeliveredAgain_EveryCompletionIsExecuted_AndEachLineIsReleasedOnce()
    {
        await using var rig = await StartAsync();
        var id = await RequestAsync(rig, OrderActionType.Cancellation, "ORD-0003", "processing", 299.99m);

        var decision = await ApproveAsync(rig, id);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);
        var stockAfterFirst = rig.Inventory.GetDelta("SKU-ELEC-001");
        Assert.Equal(1, stockAfterFirst);

        await RepeatAsync(rig, id, OrderActionType.Cancellation, "ORD-0003", null);

        var completions = await CompletionsAsync(rig, id, 2);

        Assert.Equal(2, completions.Count);
        Assert.All(completions, c => Assert.Equal(OrderActionExecutionOutcome.Executed, c.Outcome));
        Assert.Equal(OrderStatus.Cancelled, OrderNow(rig, "ORD-0003").Status);
        Assert.Equal(1, rig.Inventory.GetDelta("SKU-ELEC-001"));
    }

    // H1c: a publish failure makes the whole executor retry.
    [Fact]
    public async Task PublishFailure_ThatRetriesTheWholeExecutor_EndsExecuted_WithTheOrderRefundedOnce()
    {
        await using var rig = await StartAsync(failFirstCompletionPublish: true);
        var id = await RequestAsync(rig, OrderActionType.Refund, "ORD-0004", "shipped", 134.97m);

        var decision = await ApproveAsync(rig, id);
        Assert.NotNull(await rig.Saga.Exists(id, rig.Saga.StateMachine.Completed, TimeSpan.FromSeconds(5)));
        await rig.Harness.InactivityTask;

        Assert.Equal(1, rig.PublishFailures);
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);
        var row = rig.Saga.Sagas.Contains(id)!;
        Assert.Equal("Completed", row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.Executed, row.ExecutionOutcome);
        var order = OrderNow(rig, "ORD-0004");
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(RefundAmount, order.RefundedAmount);
        Assert.All(Published(rig, id), c => Assert.Equal(OrderActionExecutionOutcome.Executed, c.Outcome));
    }

    // H1d: the saga, already finished, meets the repeat's completion.
    [Fact]
    public async Task Saga_AlreadyCompleted_IgnoresTheRepeatsCompletion_AndPublishesOneNotification()
    {
        await using var rig = await StartAsync();
        var id = await RequestAsync(rig, OrderActionType.Refund, "ORD-0004", "shipped", 134.97m);
        await ApproveAsync(rig, id);
        Assert.NotNull(await rig.Saga.Exists(id, rig.Saga.StateMachine.Completed, TimeSpan.FromSeconds(5)));

        await RepeatAsync(rig, id, OrderActionType.Refund, "ORD-0004", RefundAmount);
        var completions = await CompletionsAsync(rig, id, 2);

        Assert.Equal(2, completions.Count);
        Assert.Empty(rig.Harness.Published.Select<Fault<OrderActionExecutionCompleted>>());
        var row = rig.Saga.Sagas.Contains(id)!;
        Assert.Equal("Completed", row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.Executed, row.ExecutionOutcome);

        var notifications = rig.Harness.Published.Select<NotificationRequested>(m => m.Context.Message.CorrelationId == id).ToList();
        Assert.Single(notifications);
        Assert.Equal("Executed", notifications[0].Context.Message.Outcome);
    }

    // The lost answer: the first execution's completion never reaches the saga.
    [Theory]
    [InlineData(OrderActionType.Refund)]
    [InlineData(OrderActionType.Cancellation)]
    public async Task LostAnswer_TheOrderChangedButTheSagaNeverHeard_ARepeatStillRecordsExecuted(OrderActionType type)
    {
        await using var rig = await StartAsync();
        var (orderId, status, total, amount) = type == OrderActionType.Refund
            ? ("ORD-0004", "shipped", 134.97m, (decimal?)RefundAmount)
            : ("ORD-0003", "processing", 299.99m, null);
        var id = await RequestAsync(rig, type, orderId, status, total);

        // The first execution got as far as the order service's change, then its orchestrator died before
        // it could publish the completion: only the order leg ran, and nothing told the saga.
        var firstLeg = await rig.Harness.GetRequestClient<ExecuteOrderMutation>()
            .GetResponse<OrderMutationExecuted>(new ExecuteOrderMutation(id, type, orderId, amount));
        Assert.True(firstLeg.Message.Success);
        Assert.Empty(Published(rig, id));
        Assert.Equal("AwaitingApproval", rig.Saga.Sagas.Contains(id)!.CurrentState);

        // The approval then runs the whole execution again.
        var decision = await ApproveAsync(rig, id);

        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);
        // The approval is answered from inside the saga's transition, so the row settles a moment later.
        Assert.NotNull(await rig.Saga.Exists(id, rig.Saga.StateMachine.Completed, TimeSpan.FromSeconds(5)));
        var row = rig.Saga.Sagas.Contains(id)!;
        Assert.Equal("Completed", row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.Executed, row.ExecutionOutcome);
        Assert.Null(row.ReconciliationReason);
        if (type == OrderActionType.Refund)
        {
            var order = OrderNow(rig, orderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);
            Assert.Equal(RefundAmount, order.RefundedAmount);
        }
        else
        {
            Assert.Equal(OrderStatus.Cancelled, OrderNow(rig, orderId).Status);
            Assert.Equal(1, rig.Inventory.GetDelta("SKU-ELEC-001"));
        }
    }
}
