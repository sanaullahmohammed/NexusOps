using MassTransit;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Does the actual execution work the saga itself never blocks on: a refund is one dependency
/// (the order); a cancellation is two (the order, then the inventory it reserved) — and, if the
/// second fails after the first succeeded, a reversal of the first (spec.md User Story 4). Holds no
/// state of its own; a crash mid-execution is covered by ordinary message redelivery of
/// <see cref="BeginOrderActionExecution"/>, backed by the saga's transactional outbox (research.md
/// Decision 6), and each leg recognises a replay by the action's reference (feature 030).
/// <para>
/// Each leg is asked once, under one 5 s bound, and its result is classed (feature 030, D5) by one
/// rule: a response is an answer; a <see cref="RequestFaultException"/> is a confirmed failure, since
/// a domain consumer faults only before it applies anything; a timeout, or any other exception while
/// sending or waiting, is unconfirmed. The consume's own cancellation is not classed: it is rethrown,
/// so that the message is redelivered and the legs replay. The result maps to an outcome, and an
/// outcome the workflow cannot confirm is <see cref="OrderActionExecutionOutcome.RequiresReconciliation"/>
/// with a reason, never a claim that a change or a reversal happened when it was not confirmed. The
/// worst case is three legs of 5 s, so 15 s.
/// </para>
/// </summary>
public sealed class OrderActionExecutionConsumer(
    IRequestClient<ExecuteOrderMutation> orderMutationClient,
    IRequestClient<ExecuteInventoryRestock> inventoryRestockClient,
    IRequestClient<CompensateOrderMutation> compensateClient) : IConsumer<BeginOrderActionExecution>
{
    /// <summary>The longest one leg is awaited.</summary>
    public static readonly TimeSpan LegTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The most legs one execution asks: the order, the stock, and a reversal.</summary>
    public const int MaxLegs = 3;

    private static readonly RequestTimeout PerLegTimeout = RequestTimeout.After(s: (int)LegTimeout.TotalSeconds);

    private const string OrderService = "order service";
    private const string InventoryService = "inventory service";

    /// <summary>How a leg ended: an answer, a confirmed failure, or no confirmation either way.</summary>
    private enum LegClass { Answered, Faulted, Unconfirmed }

    /// <summary>One leg's classed result. <see cref="Why"/> is the failure text of an unconfirmed leg.</summary>
    private readonly record struct Leg<TResponse>(LegClass Class, TResponse? Answer, string? Why) where TResponse : class;

    public async Task Consume(ConsumeContext<BeginOrderActionExecution> context)
    {
        var correlationId = context.Message.CorrelationId;
        var orderId = context.Message.OrderId;
        var actionType = context.Message.ActionType;
        var label = actionType == OrderActionType.Refund ? "Refund" : "Cancellation";
        var cancellationToken = context.CancellationToken;

        var orderLeg = await AskAsync<ExecuteOrderMutation, OrderMutationExecuted>(
            orderMutationClient, new ExecuteOrderMutation(correlationId, actionType, orderId, context.Message.Amount),
            OrderService, "the order service did not answer in time", cancellationToken);

        switch (orderLeg.Class)
        {
            case LegClass.Unconfirmed:
                // The change was sent and may have been applied; nothing can be said about the order,
                // so there is no prior status to reverse to, and no stock is touched.
                await Publish(context, OrderActionExecutionOutcome.RequiresReconciliation,
                    $"{label} for order {orderId}: the order change was sent but not confirmed ({orderLeg.Why}), so it may have been applied. " +
                    (actionType == OrderActionType.Cancellation ? "No stock was released. " : string.Empty) +
                    "Check the order before acting.",
                    "unknown", ReconciliationReasons.OrderUnconfirmed);
                return;

            case LegClass.Faulted:
                await Publish(context, OrderActionExecutionOutcome.Failed,
                    $"The order service reported a failure for order {orderId}; nothing was changed.", "unknown");
                return;
        }

        var mutation = orderLeg.Answer!;
        if (!mutation.Success)
        {
            await Publish(context, OrderActionExecutionOutcome.Failed,
                mutation.FailureReason ?? "The order could not be updated.", mutation.PriorStatus);
            return;
        }

        if (actionType != OrderActionType.Cancellation)
        {
            await Publish(context, OrderActionExecutionOutcome.Executed, $"Refund for order {orderId} executed.", mutation.PriorStatus);
            return;
        }

        var lines = mutation.LineItems.Select(li => new InventoryRestockLine(li.Sku, li.Quantity)).ToArray();
        var restockLeg = await AskAsync<ExecuteInventoryRestock, InventoryRestockExecuted>(
            inventoryRestockClient, new ExecuteInventoryRestock(correlationId, orderId, lines),
            InventoryService, "the inventory service did not answer in time", cancellationToken);

        if (restockLeg.Class == LegClass.Answered && restockLeg.Answer!.Success)
        {
            await Publish(context, OrderActionExecutionOutcome.Executed,
                $"Cancellation for order {orderId} executed; inventory released.", mutation.PriorStatus);
            return;
        }

        if (restockLeg.Class == LegClass.Unconfirmed)
        {
            // Do NOT reverse: the release may still land after our timeout. Reverting the order now
            // and having the release succeed moments later would leave stock released for an order
            // that is not cancelled, a worse, silently inconsistent state than an honest
            // "could not confirm".
            await Publish(context, OrderActionExecutionOutcome.RequiresReconciliation,
                $"Cancellation for order {orderId}: the order was cancelled (confirmed). The stock release was not confirmed ({restockLeg.Why}) " +
                "and may still land. The order was not reverted.",
                mutation.PriorStatus, ReconciliationReasons.RestockUnconfirmed);
            return;
        }

        // The inventory *confirmed* it released nothing (a refusal or a fault), after the order change
        // succeeded: reverse the order, rather than leave a cancellation the stock does not corroborate (FR-011).
        var releaseFailure = restockLeg.Class == LegClass.Answered
            ? restockLeg.Answer!.FailureReason ?? "the inventory service reported a failure"
            : "the inventory service reported a failure";
        var cancelledAndReleaseFailed =
            $"Cancellation for order {orderId}: the order was cancelled (confirmed) and the stock release failed ({releaseFailure}).";

        var reversalLeg = await AskAsync<CompensateOrderMutation, OrderMutationCompensated>(
            compensateClient, new CompensateOrderMutation(correlationId, orderId, mutation.PriorStatus),
            OrderService, "the order service did not answer the reversal in time", cancellationToken);

        switch (reversalLeg.Class)
        {
            case LegClass.Answered when reversalLeg.Answer!.Success:
                await Publish(context, OrderActionExecutionOutcome.FailedAndCompensated,
                    $"Cancellation for order {orderId} could not complete: the stock release failed ({releaseFailure}). The order was reverted (confirmed).",
                    mutation.PriorStatus);
                break;

            case LegClass.Answered:
                await Publish(context, OrderActionExecutionOutcome.RequiresReconciliation,
                    $"{cancelledAndReleaseFailed} The reversal was refused: {reversalLeg.Answer!.FailureReason ?? "no reason was given"}. The order is still cancelled.",
                    mutation.PriorStatus, ReconciliationReasons.CompensationRefused);
                break;

            case LegClass.Faulted:
                await Publish(context, OrderActionExecutionOutcome.RequiresReconciliation,
                    $"{cancelledAndReleaseFailed} The reversal failed. The order is still cancelled.",
                    mutation.PriorStatus, ReconciliationReasons.CompensationFailed);
                break;

            default:
                await Publish(context, OrderActionExecutionOutcome.RequiresReconciliation,
                    $"{cancelledAndReleaseFailed} The reversal was not confirmed ({reversalLeg.Why}); the order may or may not have been reverted.",
                    mutation.PriorStatus, ReconciliationReasons.CompensationUnconfirmed);
                break;
        }
    }

    private static Task Publish(
        ConsumeContext<BeginOrderActionExecution> context, OrderActionExecutionOutcome outcome, string detail, string? priorStatus,
        string? reconciliationReason = null) =>
        context.Publish(new OrderActionExecutionCompleted(
            context.Message.CorrelationId, outcome, detail, priorStatus, reconciliationReason));

    /// <summary>
    /// Asks one leg once and classes the result. <paramref name="timeoutWhy"/> is the failure text of
    /// a timeout; any other exception reads "the request to the {service} could not be completed",
    /// without the exception's own text, which can carry addresses.
    /// </summary>
    private static async Task<Leg<TResponse>> AskAsync<TRequest, TResponse>(
        IRequestClient<TRequest> client, TRequest request, string service, string timeoutWhy, CancellationToken cancellationToken)
        where TRequest : class
        where TResponse : class
    {
        try
        {
            var response = await client.GetResponse<TResponse>(request, cancellationToken, PerLegTimeout);
            return new Leg<TResponse>(LegClass.Answered, response.Message, null);
        }
        catch (RequestFaultException)
        {
            return new Leg<TResponse>(LegClass.Faulted, null, null);
        }
        catch (RequestTimeoutException)
        {
            return new Leg<TResponse>(LegClass.Unconfirmed, null, timeoutWhy);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping: not an outcome of the leg. The message is redelivered and the legs replay.
            throw;
        }
        catch (Exception)
        {
            return new Leg<TResponse>(LegClass.Unconfirmed, null, $"the request to the {service} could not be completed");
        }
    }
}
