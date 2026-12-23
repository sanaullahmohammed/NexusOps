using MassTransit;
using NexusOps.Contracts.Dtos;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Durable record of one refund or cancellation request, from creation through its terminal
/// outcome. Order-action-specific — never referenced outside the <c>OrderAction</c> namespace.
/// </summary>
public sealed class OrderActionSagaState : SagaStateMachineInstance
{
    public Guid CorrelationId { get; set; }

    public string CurrentState { get; set; } = default!;

    public OrderActionType ActionType { get; set; }

    public string OrderId { get; set; } = default!;

    /// <summary>Refund amount, defaulted to the order's total once validation confirms the order. <c>null</c> for cancellation.</summary>
    public decimal? Amount { get; set; }

    public string? Reason { get; set; }

    /// <summary>Captured from <c>RequestOrderRefund</c>/<c>RequestOrderCancellation</c>'s headers; cleared once responded.</summary>
    public Uri? RequestResponseAddress { get; set; }
    public Guid? RequestRequestId { get; set; }

    /// <summary>Captured from <c>ApproveOrderAction</c>'s headers at the moment of approval; cleared once responded.</summary>
    public Uri? ApprovalResponseAddress { get; set; }
    public Guid? ApprovalRequestId { get; set; }

    /// <summary>The order's status immediately before execution began — required input to a compensating reversal.</summary>
    public string? PriorStatus { get; set; }

    public OrderActionExecutionOutcome? ExecutionOutcome { get; set; }

    /// <summary>
    /// The execution's description, as the completion carried it: what the approval reply said, and
    /// what a later "already decided" answer repeats. <c>null</c> until execution finishes, and for
    /// a row written before feature 030.
    /// </summary>
    public string? ExecutionDetail { get; set; }

    /// <summary>
    /// Why the outcome is <see cref="OrderActionExecutionOutcome.RequiresReconciliation"/>: one of
    /// <see cref="ReconciliationReasons"/>. <c>null</c> for every other outcome.
    /// </summary>
    public string? ReconciliationReason { get; set; }

    /// <summary>
    /// Who requested the action: the authenticated caller whose chat produced it (feature 025). All
    /// three are null for a request created before requesters were recorded, which can be rejected
    /// but not approved. <see cref="RequestedByName"/> is for audit readability only.
    /// </summary>
    public string? RequestedByIssuer { get; set; }
    public string? RequestedBySubject { get; set; }
    public string? RequestedByName { get; set; }

    /// <summary>
    /// Who decided the action, set in the same transition as <see cref="DecidedAt"/> and never by a
    /// refused approval (feature 025).
    /// </summary>
    public string? DecidedByIssuer { get; set; }
    public string? DecidedBySubject { get; set; }
    public string? DecidedByName { get; set; }

    /// <summary>
    /// The deadline for a decision (feature 032): the moment the action started waiting plus the
    /// approval window. Written when the action enters <c>AwaitingApproval</c>, and never moved. Null
    /// for an action that started waiting before the upgrade, which follows the current window until it
    /// expires and has it stored then.
    /// </summary>
    public DateTimeOffset? ApprovalExpiresAt { get; set; }

    /// <summary>
    /// The approver's reason, word for word. Written only by the rejection that takes effect, and only
    /// when it carries a reason that is not blank; null otherwise (feature 032).
    /// </summary>
    public string? RejectionReason { get; set; }

    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>EF Core optimistic concurrency token; Npgsql maps a <c>uint</c> row-version property onto the <c>xmin</c> system column.</summary>
    public uint RowVersion { get; set; }
}
