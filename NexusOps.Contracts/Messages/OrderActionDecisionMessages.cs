using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;

namespace NexusOps.Contracts.Messages;

/// <summary>
/// Published by <c>POST /api/approvals/{id}/approve</c>. Blocks until the saga's execution
/// consumer reports a final outcome — the response carries the real result, not an interim
/// acknowledgment (research.md Decision 3). <paramref name="DecidedBy"/> is the authenticated
/// approver (feature 025); the saga faults a decision that carries none.
/// </summary>
public sealed record ApproveOrderAction(Guid ApprovalReference, CallerIdentity? DecidedBy = null);

/// <summary>
/// Published by <c>POST /api/approvals/{id}/reject</c>. Responds immediately.
/// <paramref name="DecidedBy"/> is as on <see cref="ApproveOrderAction"/>.
/// A <paramref name="Reason"/> that is not blank is stored with the decision and added to the
/// notification (feature 032).
/// </summary>
public sealed record RejectOrderAction(Guid ApprovalReference, string? Reason, CallerIdentity? DecidedBy = null);

/// <summary>
/// The response to both <see cref="ApproveOrderAction"/> and <see cref="RejectOrderAction"/>.
/// <see cref="ExecutionOutcome"/> is set only when <see cref="DecisionStatus"/> is
/// <see cref="OrderActionDecisionOutcome.Approved"/>, and also for
/// <see cref="OrderActionDecisionOutcome.AlreadyDecided"/> once an execution has finished.
/// <see cref="OrderActionDecisionOutcome.Expired"/> has none: nothing was executed.
/// </summary>
public sealed record OrderActionDecisionResult(
    Guid ApprovalReference,
    OrderActionDecisionOutcome DecisionStatus,
    OrderActionExecutionOutcome? ExecutionOutcome,
    string Message);
