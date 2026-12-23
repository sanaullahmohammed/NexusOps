using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.WorkflowOrchestrator.Messaging;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// This system's first mutating, approval-gated saga (constitution Principle III). Owns persisted
/// state and finalization only — validation and execution are done by
/// <see cref="OrderActionValidationConsumer"/> and <see cref="OrderActionExecutionConsumer"/>
/// respectively, mirroring feature 005's saga/consumer split. Nothing is ever mutated except via
/// the <c>AwaitingApproval</c> → (<c>Approve</c>) → <c>Executing</c> path; a <c>Reject</c> or a
/// not-found validation are both dead ends that never publish <see cref="BeginOrderActionExecution"/>.
/// Every reply goes through <see cref="BoundedReply"/> (feature 028, research D8), so a reply
/// address the orchestrator may not use is dropped after <c>BusReplies:SendTimeoutSeconds</c>
/// instead of pinning the endpoint, and the transition and outbox publishes still commit.
/// </summary>
public sealed class OrderActionSaga : MassTransitStateMachine<OrderActionSagaState>
{
    public State Validating { get; private set; } = null!;
    public State AwaitingApproval { get; private set; } = null!;
    public State Executing { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Rejected { get; private set; } = null!;
    public State Failed { get; private set; } = null!;

    public Event<RequestOrderRefund> RefundRequested { get; private set; } = null!;
    public Event<RequestOrderCancellation> CancellationRequested { get; private set; } = null!;
    public Event<ActionValidationCompleted> ValidationCompleted { get; private set; } = null!;
    public Event<ApproveOrderAction> Approve { get; private set; } = null!;
    public Event<RejectOrderAction> Reject { get; private set; } = null!;
    public Event<OrderActionExecutionCompleted> ExecutionCompleted { get; private set; } = null!;

    private readonly TimeSpan _replyTimeout;
    private readonly ILogger<OrderActionSaga> _logger;
    private readonly OrderActionMetrics _metrics;

    public OrderActionSaga(IOptions<BusRepliesOptions> replies, ILogger<OrderActionSaga> logger, OrderActionMetrics metrics)
    {
        _replyTimeout = TimeSpan.FromSeconds(replies.Value.SendTimeoutSeconds);
        _logger = logger;
        _metrics = metrics;

        InstanceState(x => x.CurrentState);

        // Neither request carries a correlation id of its own -- every request starts a brand-new
        // action, so a fresh CorrelationId is minted right here (matches 005's InvestigateOrderRootCause).
        Event(() => RefundRequested, x => x.CorrelateById(context => Guid.NewGuid()));
        Event(() => CancellationRequested, x => x.CorrelateById(context => Guid.NewGuid()));

        Event(() => ValidationCompleted, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            x.OnMissingInstance(m => m.Discard());
        });

        Event(() => ExecutionCompleted, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            x.OnMissingInstance(m => m.Discard());
        });

        // Approve/Reject are request/response -- a missing instance still owes the caller a reply,
        // so OnMissingInstance responds NotFound rather than discarding (unlike the two events above).
        Event(() => Approve, x =>
        {
            x.CorrelateById(context => context.Message.ApprovalReference);
            x.OnMissingInstance(m => m.ExecuteAsync(RespondNotFoundAsync));
        });
        Event(() => Reject, x =>
        {
            x.CorrelateById(context => context.Message.ApprovalReference);
            x.OnMissingInstance(m => m.ExecuteAsync(RespondNotFoundAsync));
        });

        Initially(
            When(RefundRequested)
                .Then(context =>
                {
                    context.Saga.ActionType = OrderActionType.Refund;
                    context.Saga.OrderId = context.Message.OrderId;
                    context.Saga.Amount = context.Message.Amount;
                    context.Saga.Reason = context.Message.Reason;
                    RecordRequester(context.Saga, context.Message.RequestedBy);
                    context.Saga.RequestResponseAddress = context.ResponseAddress;
                    context.Saga.RequestRequestId = context.RequestId;
                    context.Saga.RequestedAt = DateTimeOffset.UtcNow;
                })
                .Publish(context => new BeginActionValidation(context.Saga.CorrelationId, context.Saga.OrderId))
                .TransitionTo(Validating),
            When(CancellationRequested)
                .Then(context =>
                {
                    context.Saga.ActionType = OrderActionType.Cancellation;
                    context.Saga.OrderId = context.Message.OrderId;
                    context.Saga.Reason = context.Message.Reason;
                    RecordRequester(context.Saga, context.Message.RequestedBy);
                    context.Saga.RequestResponseAddress = context.ResponseAddress;
                    context.Saga.RequestRequestId = context.RequestId;
                    context.Saga.RequestedAt = DateTimeOffset.UtcNow;
                })
                .Publish(context => new BeginActionValidation(context.Saga.CorrelationId, context.Saga.OrderId))
                .TransitionTo(Validating));

        During(Validating,
            When(ValidationCompleted)
                .ThenAsync(HandleValidationCompletedAsync));

        During(AwaitingApproval,
            When(Approve)
                .ThenAsync(HandleApproveAsync),
            When(Reject)
                .ThenAsync(HandleRejectAsync));

        During(Executing,
            When(ExecutionCompleted)
                .ThenAsync(HandleExecutionCompletedAsync));

        // A completion that arrives once the action has an outcome changes nothing: the recorded
        // outcome stands, and the log says whether the late one agreed (feature 030 FR-013, D7).
        During(Completed, Failed,
            When(ExecutionCompleted).Then(LogIgnoredCompletion));

        // Once approved (Executing) or resolved (Completed/Rejected), a second Approve/Reject is
        // unconditionally "already decided" -- the decision, whatever it was, cannot be revisited
        // (spec.md FR-008/FR-009, SC-008).
        During(Executing, Completed, Rejected,
            When(Approve).ThenAsync(context => ReplyAsync(context, AlreadyDecidedResult(context), AlreadyDecidedReference(context))),
            When(Reject).ThenAsync(context => ReplyAsync(context, AlreadyDecidedResult(context), AlreadyDecidedReference(context))));

        // Failed is reached two different ways that must answer a later Approve/Reject differently:
        // (a) the order was never found at validation -- ExecutionOutcome is still null, nothing was
        //     ever decided, so the reference was never really approvable (respond NotFound, matching
        //     "this reference doesn't exist as an actionable one" rather than claiming a decision
        //     that never happened); (b) execution itself failed after a real approval -- ExecutionOutcome
        //     is set, so this *was* decided (respond AlreadyDecided, same as every other terminal state).
        During(Failed,
            When(Approve).ThenAsync(context => ReplyAsync(context, context.Saga.ExecutionOutcome is null
                ? NotFoundResult(context.Message.ApprovalReference)
                : AlreadyDecidedResult(context), context.Message.ApprovalReference)),
            When(Reject).ThenAsync(context => ReplyAsync(context, context.Saga.ExecutionOutcome is null
                ? NotFoundResult(context.Message.ApprovalReference)
                : AlreadyDecidedResult(context), context.Message.ApprovalReference)));
    }

    private async Task HandleValidationCompletedAsync(BehaviorContext<OrderActionSagaState, ActionValidationCompleted> context)
    {
        var saga = context.Saga;
        var found = context.Message.Status == SourceFindingStatus.Succeeded && context.Message.Order is not null;

        OrderActionRequestResult result;
        if (found)
        {
            if (saga.ActionType == OrderActionType.Refund && saga.Amount is null)
            {
                saga.Amount = context.Message.Order!.TotalAmount;
            }

            result = new OrderActionRequestResult(saga.OrderId, saga.ActionType, saga.CorrelationId, OrderActionStatus.AwaitingApproval, saga.Amount);
        }
        else
        {
            // A confirmed NotFound is a completed, trustworthy validation result; Unavailable/TimedOut
            // means the question was never actually answered and the caller should retry, not be told
            // the order doesn't exist (mirrors 005's SourceFindingStatus distinction; regression found
            // in code review -- this used to collapse both into NotFound).
            var status = context.Message.Status == SourceFindingStatus.NotFound
                ? OrderActionStatus.NotFound
                : OrderActionStatus.Unavailable;
            result = new OrderActionRequestResult(saga.OrderId, saga.ActionType, saga.CorrelationId, status, null);
        }

        // The saga responds from whatever consume context happens to finalize validation -- never
        // the original request's context -- so the reply is sent explicitly to the address and
        // RequestId captured when RequestOrderRefund/RequestOrderCancellation was first consumed
        // (mirrors 005's research.md Decision 2).
        if (saga.RequestResponseAddress is not null)
        {
            await BoundedReply.SendAsync(
                context, saga.RequestResponseAddress, result, saga.RequestRequestId, _replyTimeout, _logger, saga.CorrelationId);
            saga.RequestResponseAddress = null;
        }

        if (found)
        {
            await context.TransitionToState(AwaitingApproval);
        }
        else
        {
            // No notification is published here: nothing was ever pending a human decision, and the
            // requester already received the NotFound answer synchronously above.
            await context.TransitionToState(Failed);
        }
    }

    private static void RecordRequester(OrderActionSagaState saga, CallerIdentity? requestedBy)
    {
        // A request without a requester (a message in flight from before feature 025) is recorded
        // as "requester unknown": it can be rejected, never approved (data-model.md, FR-010).
        saga.RequestedByIssuer = requestedBy?.Issuer;
        saga.RequestedBySubject = requestedBy?.Subject;
        saga.RequestedByName = requestedBy?.DisplayName;
    }

    /// <summary>
    /// The decision table for <c>Approve</c> in <c>AwaitingApproval</c> (feature 025, research D10),
    /// checked top to bottom. The two refusals respond and change nothing, so the action stays
    /// pending and a refusal can never count as the decision.
    /// </summary>
    private async Task HandleApproveAsync(BehaviorContext<OrderActionSagaState, ApproveOrderAction> context)
    {
        var saga = context.Saga;
        var decidedBy = context.Message.DecidedBy
            ?? throw new InvalidOperationException(
                $"ApproveOrderAction for {context.Message.ApprovalReference} carries no DecidedBy, so no decider can be recorded.");

        if (saga.RequestedByIssuer is null || saga.RequestedBySubject is null)
        {
            await ReplyAsync(context, new OrderActionDecisionResult(
                saga.CorrelationId, OrderActionDecisionOutcome.RequesterUnknown, null,
                "This action was requested before requesters were recorded. Reject it, and request it again."), saga.CorrelationId);
            return;
        }

        var requester = new CallerIdentity(saga.RequestedByIssuer, saga.RequestedBySubject, saga.RequestedByName);
        if (decidedBy.IsSameCaller(requester))
        {
            await ReplyAsync(context, new OrderActionDecisionResult(
                saga.CorrelationId, OrderActionDecisionOutcome.SelfApprovalRefused, null,
                "An approver may not approve their own request; another approver must decide it. The action is still pending."), saga.CorrelationId);
            return;
        }

        saga.DecidedAt = DateTimeOffset.UtcNow;
        RecordDecider(saga, decidedBy);
        saga.ApprovalResponseAddress = context.ResponseAddress;
        saga.ApprovalRequestId = context.RequestId;

        await context.Publish(new BeginOrderActionExecution(
            saga.CorrelationId, saga.ActionType, saga.OrderId, saga.Amount));
        await context.TransitionToState(Executing);
    }

    private static void RecordDecider(OrderActionSagaState saga, CallerIdentity decidedBy)
    {
        saga.DecidedByIssuer = decidedBy.Issuer;
        saga.DecidedBySubject = decidedBy.Subject;
        saga.DecidedByName = decidedBy.DisplayName;
    }

    private async Task HandleRejectAsync(BehaviorContext<OrderActionSagaState, RejectOrderAction> context)
    {
        var saga = context.Saga;
        var decidedBy = context.Message.DecidedBy
            ?? throw new InvalidOperationException(
                $"RejectOrderAction for {context.Message.ApprovalReference} carries no DecidedBy, so no decider can be recorded.");

        saga.DecidedAt = DateTimeOffset.UtcNow;
        RecordDecider(saga, decidedBy);
        saga.CompletedAt = DateTimeOffset.UtcNow;

        var actionLabel = saga.ActionType == OrderActionType.Refund ? "refund" : "cancellation";
        var message = $"The {actionLabel} for order {saga.OrderId} was rejected.";

        await ReplyAsync(context, new OrderActionDecisionResult(
            saga.CorrelationId, OrderActionDecisionOutcome.Rejected, null, message), saga.CorrelationId);

        await context.Publish(new NotificationRequested(
            saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), "Rejected", message));

        await context.TransitionToState(Rejected);
    }

    private async Task HandleExecutionCompletedAsync(BehaviorContext<OrderActionSagaState, OrderActionExecutionCompleted> context)
    {
        var saga = context.Saga;
        saga.ExecutionOutcome = context.Message.Outcome;
        saga.ExecutionDetail = context.Message.Detail;
        saga.ReconciliationReason = context.Message.ReconciliationReason;
        saga.PriorStatus = context.Message.PriorStatus;
        saga.CompletedAt = DateTimeOffset.UtcNow;

        // The operator signal (FR-011): one error log and one count, before the reply, so that an
        // approval whose reply is dropped is still signalled. A saga retry after a concurrency
        // conflict can repeat both.
        if (context.Message.Outcome == OrderActionExecutionOutcome.RequiresReconciliation)
        {
            var reason = context.Message.ReconciliationReason ?? "unknown";
            OrderActionSagaLog.ReconciliationRequired(_logger, saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), reason);
            _metrics.ReconciliationRequired(saga.ActionType, reason);
        }

        if (saga.ApprovalResponseAddress is not null)
        {
            await BoundedReply.SendAsync(
                context, saga.ApprovalResponseAddress,
                new OrderActionDecisionResult(saga.CorrelationId, OrderActionDecisionOutcome.Approved, saga.ExecutionOutcome, context.Message.Detail),
                saga.ApprovalRequestId, _replyTimeout, _logger, saga.CorrelationId);
            saga.ApprovalResponseAddress = null;
        }

        await context.Publish(new NotificationRequested(
            saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), saga.ExecutionOutcome.ToString()!, context.Message.Detail));

        var nextState = saga.ExecutionOutcome == OrderActionExecutionOutcome.Executed ? Completed : Failed;
        await context.TransitionToState(nextState);
    }

    private void LogIgnoredCompletion(BehaviorContext<OrderActionSagaState, OrderActionExecutionCompleted> context)
    {
        var recorded = context.Saga.ExecutionOutcome;
        var arriving = context.Message.Outcome;
        OrderActionSagaLog.CompletionIgnored(
            _logger,
            recorded == arriving ? LogLevel.Information : LogLevel.Warning,
            context.Saga.CorrelationId,
            recorded?.ToString() ?? "none",
            arriving.ToString());
    }

    /// <summary>
    /// Answers the request's own response address, under the same bound as every other reply, and
    /// with the request's <c>RequestId</c> so the requester's client still correlates it. A request
    /// with no response address was never a request/response call; it is answered as
    /// <c>RespondAsync</c> always did.
    /// </summary>
    private Task ReplyAsync<TResponse>(ConsumeContext context, TResponse response, Guid reference)
        where TResponse : class =>
        context.ResponseAddress is { } address
            ? BoundedReply.SendAsync(context, address, response, context.RequestId, _replyTimeout, _logger, reference)
            : context.RespondAsync(response);

    private static Guid AlreadyDecidedReference<TMessage>(BehaviorContext<OrderActionSagaState, TMessage> context)
        where TMessage : class =>
        context.Message switch
        {
            ApproveOrderAction approve => approve.ApprovalReference,
            RejectOrderAction reject => reject.ApprovalReference,
            _ => context.Saga.CorrelationId
        };

    private static OrderActionDecisionResult AlreadyDecidedResult<TMessage>(BehaviorContext<OrderActionSagaState, TMessage> context)
        where TMessage : class
    {
        var reference = AlreadyDecidedReference(context);

        // A retried Approve that lands after the first attempt already finished (Completed/Failed)
        // has a real outcome sitting right here on the saga -- surface it instead of always
        // responding null, which previously left a legitimate retry no better informed than a
        // decision made by someone else entirely (code review finding). Still null while genuinely
        // Executing (no outcome exists yet) or Rejected (no execution ever happened).
        // A RequiresReconciliation outcome also repeats the stored description, which says what to
        // check (feature 030 FR-010). A row from before the upgrade has none, and keeps the short text.
        var executionOutcome = context.Saga.ExecutionOutcome;
        var message = executionOutcome is null
            ? "This action has already been decided."
            : string.IsNullOrEmpty(context.Saga.ExecutionDetail)
                ? $"This action has already been decided. Outcome: {executionOutcome}."
                : $"This action has already been decided. Outcome: {executionOutcome}. {context.Saga.ExecutionDetail}";
        return new OrderActionDecisionResult(reference, OrderActionDecisionOutcome.AlreadyDecided, executionOutcome, message);
    }

    private static OrderActionDecisionResult NotFoundResult(Guid approvalReference) =>
        new(approvalReference, OrderActionDecisionOutcome.NotFound, null, "No pending action exists for this reference.");

    private Task RespondNotFoundAsync<TMessage>(ConsumeContext<TMessage> context) where TMessage : class
    {
        var reference = context.Message switch
        {
            ApproveOrderAction approve => approve.ApprovalReference,
            RejectOrderAction reject => reject.ApprovalReference,
            _ => Guid.Empty
        };
        return ReplyAsync(context, NotFoundResult(reference), reference);
    }
}
