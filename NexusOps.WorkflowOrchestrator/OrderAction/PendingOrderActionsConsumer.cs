using MassTransit;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Answers <see cref="ListPendingOrderActions"/> (feature 032, FR-016 to FR-020, research D8): the
/// oldest 50 actions that wait for a decision and whose deadline has not passed, the total waiting, and
/// for each whether the asking caller may approve it.
/// <para>
/// The answer is made for one caller and never stored. A requester's issuer and subject never leave the
/// orchestrator: an item carries the display name and <c>CannotApprove</c> only. The consumer logs
/// nothing, because an entry could carry a name or a reason (FR-029). A failure, a request without a
/// caller included, faults, so the requester sees an error and never a false "nothing is waiting".
/// </para>
/// <para>
/// It answers with <c>RespondAsync</c>. Only <c>agent-host</c> may send this request, on an endpoint of its
/// own, so an address that cannot be answered harms nobody else.
/// </para>
/// </summary>
public sealed class PendingOrderActionsConsumer(
    IOrderActionReader reader,
    OrderActionDeadlines deadlines,
    TimeProvider clock) : IConsumer<ListPendingOrderActions>
{
    public async Task Consume(ConsumeContext<ListPendingOrderActions> context)
    {
        var caller = context.Message.Caller
            ?? throw new InvalidOperationException("The request for pending order actions has no caller.");

        // One reading of the clock for both reads.
        var now = clock.GetUtcNow();
        var page = await reader.ReadPendingAsync(now, context.CancellationToken).ConfigureAwait(false);

        // The page holds one row more than is shown. With no more than the cap, the rows are all there is,
        // so their number is the total. Otherwise the count is asked for, and never below the evidence of
        // the page itself: a queue that shrank between the two reads is still cut off.
        var total = page.Count <= OrderActionQueries.MaxListed
            ? page.Count
            : Math.Max(
                await reader.CountPendingAsync(now, context.CancellationToken).ConfigureAwait(false),
                OrderActionQueries.MaxListed + 1);

        var items = page
            .Take(OrderActionQueries.MaxListed)
            .Select(action => ToItem(action, caller))
            .ToList();

        await context.RespondAsync(new PendingOrderActionList(items, total)).ConfigureAwait(false);
    }

    private PendingOrderAction ToItem(OrderActionSagaState action, CallerIdentity caller) => new(
        ApprovalReference: action.CorrelationId,
        ActionType: action.ActionType,
        OrderId: action.OrderId,
        Amount: action.ActionType == OrderActionType.Refund ? action.Amount : null,
        RequestedByName: action.RequestedByName,
        Reason: action.Reason,
        RequestedAt: action.RequestedAt,
        ExpiresAt: deadlines.DeadlineOf(action)
            ?? throw new InvalidOperationException("A waiting action has no deadline."),
        CannotApprove: OrderActionApprovalRule.WhyNot(action, caller));
}
