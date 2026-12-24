using System.Globalization;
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
/// the <c>AwaitingApproval</c> → (<c>Approve</c>) → <c>Executing</c> path; a <c>Reject</c>, a
/// not-found validation and an expiry (feature 032: nobody decided within the approval window) are
/// all dead ends that never publish <see cref="BeginOrderActionExecution"/>.
/// <para>
/// Feature 032 gives every open state a deadline (<see cref="OrderActionDeadlines"/>, the only place
/// that computes one). <see cref="Overdue"/>, sent by the periodic check, and a decision that arrives
/// after the approval deadline both go through this saga, which compares the action's own deadline
/// with its own clock: a validation that never reports back ends as <c>Failed</c>, an undecided action
/// ends as <c>Expired</c>, and an execution that never reports back ends as
/// <c>RequiresReconciliation</c>. A real execution result that still arrives corrects that last record
/// once.
/// </para>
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

    /// <summary>Nobody decided within the approval window (feature 032). Nothing was executed.</summary>
    public State Expired { get; private set; } = null!;

    public Event<RequestOrderRefund> RefundRequested { get; private set; } = null!;
    public Event<RequestOrderCancellation> CancellationRequested { get; private set; } = null!;
    public Event<ActionValidationCompleted> ValidationCompleted { get; private set; } = null!;
    public Event<ApproveOrderAction> Approve { get; private set; } = null!;
    public Event<RejectOrderAction> Reject { get; private set; } = null!;
    public Event<OrderActionExecutionCompleted> ExecutionCompleted { get; private set; } = null!;

    /// <summary>
    /// The periodic check's nudge (feature 032): look at your own deadline. It carries none, and the saga acts
    /// only if the deadline of its current state has passed.
    /// </summary>
    public Event<OrderActionOverdue> Overdue { get; private set; } = null!;

    private readonly TimeSpan _replyTimeout;
    private readonly ILogger<OrderActionSaga> _logger;
    private readonly OrderActionMetrics _metrics;
    private readonly OrderActionDeadlines _deadlines;
    private readonly TimeProvider _clock;

    public OrderActionSaga(
        IOptions<BusRepliesOptions> replies,
        ILogger<OrderActionSaga> logger,
        OrderActionMetrics metrics,
        OrderActionDeadlines deadlines,
        TimeProvider clock)
    {
        _replyTimeout = TimeSpan.FromSeconds(replies.Value.SendTimeoutSeconds);
        _logger = logger;
        _metrics = metrics;
        _deadlines = deadlines;
        _clock = clock;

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

        Event(() => Overdue, x =>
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
                    context.Saga.RequestedAt = _clock.GetUtcNow();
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
                    context.Saga.RequestedAt = _clock.GetUtcNow();
                })
                .Publish(context => new BeginActionValidation(context.Saga.CorrelationId, context.Saga.OrderId))
                .TransitionTo(Validating));

        During(Validating,
            When(ValidationCompleted)
                .ThenAsync(HandleValidationCompletedAsync),
            // The validation never reported back (feature 032, D7). The requester's own wait ended long
            // before, so there is nobody to answer, and nothing was ever pending a decision.
            When(Overdue)
                .ThenAsync(HandleValidationOverdueAsync));

        During(AwaitingApproval,
            When(Approve)
                .ThenAsync(HandleApproveAsync),
            When(Reject)
                .ThenAsync(HandleRejectAsync),
            When(Overdue)
                .ThenAsync(HandleApprovalOverdueAsync));

        During(Executing,
            When(ExecutionCompleted)
                .ThenAsync(HandleExecutionCompletedAsync),
            When(Overdue)
                .ThenAsync(HandleExecutionOverdueAsync));

        // The other states have no deadline: an overdue message for an ended action changes nothing and
        // does not fault, and none of them is left to a catch-all (feature 032, the state table).
        During(Completed, Rejected, Expired, Failed,
            Ignore(Overdue));

        // A validation result that arrives once validation is over changes nothing (feature 032, D7).
        // Validating takes it as usual; every other state logs it with the state's name.
        During(new[] { AwaitingApproval, Executing, Completed, Rejected, Expired, Failed },
            When(ValidationCompleted).Then(LogIgnoredValidation));

        // A completion that arrives once the action has an outcome changes nothing: the recorded
        // outcome stands, and the log says whether the late one agreed (feature 030 FR-013, D7). An
        // expired action never executed, so a completion for it has no outcome to agree with, and is
        // logged at Warning.
        During(Completed, Expired,
            When(ExecutionCompleted).Then(LogIgnoredCompletion));

        // Failed takes a late real result once, if the record is the one a limit wrote (D6). The marker
        // is the reason itself: after the correction the reason is another one, or null, so a second
        // result is ignored with no further state.
        During(Failed,
            When(ExecutionCompleted).ThenAsync(HandleCompletionForFailedAsync));

        // An expired action answers every later decision as the first one that met the deadline did,
        // from the deadline it stored (feature 032, FR-005).
        During(Expired,
            When(Approve).ThenAsync(context => ReplyAsync(context, ExpiredResult(context.Saga), context.Message.ApprovalReference)),
            When(Reject).ThenAsync(context => ReplyAsync(context, ExpiredResult(context.Saga), context.Message.ApprovalReference)));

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
            // The window starts when the action starts waiting, which is now (feature 032, D4). The
            // stored deadline never moves, whatever the setting becomes.
            saga.ApprovalExpiresAt = _clock.GetUtcNow() + _deadlines.ApprovalWindow;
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
    /// The decision table for <c>Approve</c> in <c>AwaitingApproval</c>, checked top to bottom
    /// (contracts/deadlines-and-outcomes.md, "The approval gate"): no decider faults; a passed deadline
    /// expires the action (feature 032), also for the requester and for an action with no requester;
    /// then the refusals of features 025 and 043, which respond and change nothing, so the action stays pending
    /// and a refusal can never count as the decision.
    /// </summary>
    private async Task HandleApproveAsync(BehaviorContext<OrderActionSagaState, ApproveOrderAction> context)
    {
        var saga = context.Saga;
        var decidedBy = context.Message.DecidedBy
            ?? throw new InvalidOperationException(
                $"ApproveOrderAction for {context.Message.ApprovalReference} carries no DecidedBy, so no decider can be recorded.");

        // The clock is read once for the whole message, so that the check and the record agree.
        var now = _clock.GetUtcNow();
        if (_deadlines.IsOverdue(saga, now))
        {
            await ExpireAsync(context, now, "gate", answer: true);
            return;
        }

        switch (OrderActionApprovalRule.WhyNot(saga, decidedBy))
        {
            case CannotApproveReasons.RequesterUnknown:
                await ReplyAsync(context, new OrderActionDecisionResult(
                    saga.CorrelationId, OrderActionDecisionOutcome.RequesterUnknown, null,
                    "This action was requested before requesters were recorded. Reject it, and request it again."), saga.CorrelationId);
                return;
            case CannotApproveReasons.OtherProvider:
                await ReplyAsync(context, new OrderActionDecisionResult(
                    saga.CorrelationId, OrderActionDecisionOutcome.RequesterFromAnotherProvider, null,
                    "This action was requested under another identity provider, so it cannot be shown that the requester is somebody else. The action is still pending. Reject it, and request it again."), saga.CorrelationId);
                return;
            case CannotApproveReasons.OwnRequest:
                await ReplyAsync(context, new OrderActionDecisionResult(
                    saga.CorrelationId, OrderActionDecisionOutcome.SelfApprovalRefused, null,
                    "An approver may not approve their own request; another approver must decide it. The action is still pending."), saga.CorrelationId);
                return;
        }

        saga.DecidedAt = now;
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

        var now = _clock.GetUtcNow();
        if (_deadlines.IsOverdue(saga, now))
        {
            // A reason sent with it is dropped: the action was never rejected (FR-024).
            await ExpireAsync(context, now, "gate", answer: true);
            return;
        }

        saga.DecidedAt = now;
        RecordDecider(saga, decidedBy);
        saga.CompletedAt = now;

        // The reason is the approver's own words, kept as they came (FR-021). It is stored and added to
        // the notification only; the answer to the approver, who wrote it, keeps today's text, and no
        // log line carries it (FR-029).
        var reason = context.Message.Reason;
        saga.RejectionReason = string.IsNullOrWhiteSpace(reason) ? null : reason;

        var actionLabel = ActionLabel(saga);
        var message = $"The {actionLabel} for order {saga.OrderId} was rejected.";
        var notification = saga.RejectionReason is null ? message : $"{message} Reason: {saga.RejectionReason}";

        await ReplyAsync(context, new OrderActionDecisionResult(
            saga.CorrelationId, OrderActionDecisionOutcome.Rejected, null, message), saga.CorrelationId);

        await context.Publish(new NotificationRequested(
            saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), "Rejected", notification));

        await context.TransitionToState(Rejected);
    }

    private async Task HandleExecutionCompletedAsync(BehaviorContext<OrderActionSagaState, OrderActionExecutionCompleted> context)
    {
        var saga = context.Saga;
        saga.ExecutionOutcome = context.Message.Outcome;
        saga.ExecutionDetail = context.Message.Detail;
        saga.ReconciliationReason = context.Message.ReconciliationReason;
        // A note that somebody reconciled the action belonged to the outcome this one replaces (feature 041, FR-018).
        saga.ReconciledAt = null;
        saga.PriorStatus = context.Message.PriorStatus;
        saga.CompletedAt = _clock.GetUtcNow();

        // The operator signal (FR-011): one error log and one count, before the reply, so that an
        // approval whose reply is dropped is still signalled. A saga retry after a concurrency
        // conflict can repeat both.
        if (context.Message.Outcome == OrderActionExecutionOutcome.RequiresReconciliation)
        {
            SignalReconciliation(saga, context.Message.ReconciliationReason ?? "unknown");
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

        // A correction in Failed that stays Failed needs no transition: only Executed moves the action.
        var nextState = saga.ExecutionOutcome == OrderActionExecutionOutcome.Executed ? Completed : Failed;
        if (context.Saga.CurrentState != nextState.Name)
        {
            await context.TransitionToState(nextState);
        }
    }

    /// <summary>
    /// The one error log and one count for an outcome the workflow could not confirm. Shared by a real
    /// result and by the execution limit, which has no event of its own (feature 032, D5).
    /// </summary>
    private void SignalReconciliation(OrderActionSagaState saga, string reason)
    {
        OrderActionSagaLog.ReconciliationRequired(_logger, saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), reason);
        _metrics.ReconciliationRequired(saga.ActionType, reason);
    }

    /// <summary>
    /// An execution result for an action that is already in <c>Failed</c> (feature 032, D6). If the record
    /// is the execution limit's guess (<c>execution_unconfirmed</c>), the first real result replaces it,
    /// with a warning that names both outcomes and one more notification. Every other record stands.
    /// </summary>
    private async Task HandleCompletionForFailedAsync(BehaviorContext<OrderActionSagaState, OrderActionExecutionCompleted> context)
    {
        var saga = context.Saga;
        if (saga.ReconciliationReason != ReconciliationReasons.ExecutionUnconfirmed)
        {
            LogIgnoredCompletion(context);
            return;
        }

        OrderActionSagaLog.OutcomeCorrected(
            _logger, saga.CorrelationId, saga.ExecutionOutcome?.ToString() ?? "none", context.Message.Outcome.ToString());
        await HandleExecutionCompletedAsync(context);
    }

    /// <summary>
    /// The execution limit (feature 032, D5): an approved action that has not reported back by its
    /// deadline ends as <c>RequiresReconciliation</c>, because none, some or all of the change may have
    /// been made. Nobody is answered, so an approver who still waits gets a timeout, and nothing is executed.
    /// </summary>
    private async Task HandleExecutionOverdueAsync(BehaviorContext<OrderActionSagaState, OrderActionOverdue> context)
    {
        var saga = context.Saga;
        var now = _clock.GetUtcNow();
        if (!_deadlines.IsOverdue(saga, now))
        {
            return;
        }

        var seconds = (int)_deadlines.ExecutionTimeout.TotalSeconds;
        var description = saga.ActionType == OrderActionType.Refund
            ? $"Refund for order {saga.OrderId}: the execution did not report back within its limit ({seconds} s), so none, some or all of the change may have been made. Check the order before acting."
            : $"Cancellation for order {saga.OrderId}: the execution did not report back within its limit ({seconds} s), so none, some or all of the change may have been made. Check the order and the stock before acting.";

        saga.ExecutionOutcome = OrderActionExecutionOutcome.RequiresReconciliation;
        saga.ExecutionDetail = description;
        saga.ReconciliationReason = ReconciliationReasons.ExecutionUnconfirmed;
        saga.CompletedAt = now;
        saga.ApprovalResponseAddress = null;

        SignalReconciliation(saga, ReconciliationReasons.ExecutionUnconfirmed);

        await context.Publish(new NotificationRequested(
            saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(),
            nameof(OrderActionExecutionOutcome.RequiresReconciliation), description));

        await context.TransitionToState(Failed);
    }

    /// <summary>The validation limit (feature 032, D7): no notification, no answer, no signal.</summary>
    private async Task HandleValidationOverdueAsync(BehaviorContext<OrderActionSagaState, OrderActionOverdue> context)
    {
        var saga = context.Saga;
        var now = _clock.GetUtcNow();
        if (!_deadlines.IsOverdue(saga, now))
        {
            return;
        }

        saga.CompletedAt = now;
        saga.RequestResponseAddress = null;
        OrderActionSagaLog.ValidationExpired(_logger, saga.CorrelationId, saga.ActionType.ToString());
        await context.TransitionToState(Failed);
    }

    /// <summary>The periodic check found the action waiting past its approval deadline.</summary>
    private async Task HandleApprovalOverdueAsync(BehaviorContext<OrderActionSagaState, OrderActionOverdue> context)
    {
        var now = _clock.GetUtcNow();
        if (!_deadlines.IsOverdue(context.Saga, now))
        {
            return;
        }

        await ExpireAsync(context, now, "sweep", answer: false);
    }

    /// <summary>
    /// The only place that expires an action (feature 032, D3). The deadline is stored before the state
    /// changes, because the policy reads the current state; an action from before the upgrade has none
    /// stored and gets it now. Then, in this order: the record, the log and the count, the answer if a
    /// decision is waiting for one, the notification, and the new state.
    /// </summary>
    private async Task ExpireAsync<TMessage>(BehaviorContext<OrderActionSagaState, TMessage> context, DateTimeOffset now, string by, bool answer)
        where TMessage : class
    {
        var saga = context.Saga;
        saga.ApprovalExpiresAt = _deadlines.DeadlineOf(saga)
            ?? throw new InvalidOperationException($"Action {saga.CorrelationId} is expiring in a state with no deadline.");
        saga.CompletedAt = now;

        OrderActionSagaLog.Expired(_logger, saga.CorrelationId, saga.ActionType.ToString(), by);
        _metrics.Expired(saga.ActionType);

        if (answer)
        {
            await ReplyAsync(context, ExpiredResult(saga), AlreadyDecidedReference(context));
        }

        await context.Publish(new NotificationRequested(
            saga.CorrelationId, saga.OrderId, saga.ActionType.ToString(), nameof(OrderActionSaga.Expired),
            $"The {ActionLabel(saga)} for order {saga.OrderId} expired without a decision. Nothing was executed."));

        await context.TransitionToState(Expired);
    }

    /// <summary>The answer to a decision on an expired action, now and later, from the stored deadline (FR-005).</summary>
    private static OrderActionDecisionResult ExpiredResult(OrderActionSagaState saga)
    {
        var closed = (saga.ApprovalExpiresAt ?? saga.CompletedAt ?? saga.RequestedAt).UtcDateTime;
        return new OrderActionDecisionResult(
            saga.CorrelationId, OrderActionDecisionOutcome.Expired, null,
            $"The approval window for this action closed at {closed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC without a decision. Nothing was executed. Request the action again.");
    }

    private static string ActionLabel(OrderActionSagaState saga) =>
        saga.ActionType == OrderActionType.Refund ? "refund" : "cancellation";

    /// <summary>A validation result for an action that is no longer validating (feature 032, D7).</summary>
    private void LogIgnoredValidation(BehaviorContext<OrderActionSagaState, ActionValidationCompleted> context) =>
        OrderActionSagaLog.ValidationIgnored(_logger, context.Saga.CorrelationId, context.Saga.CurrentState);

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
