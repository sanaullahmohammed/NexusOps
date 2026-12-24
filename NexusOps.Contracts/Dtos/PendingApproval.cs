namespace NexusOps.Contracts.Dtos;

/// <summary>
/// One action that was requested in a chat turn and now awaits approval (feature 037, FR-014). The
/// values come from the tool's result, never from the agent's text.
/// </summary>
/// <param name="Reference">The reference that approvers use.</param>
/// <param name="Amount">The refund amount; null for a cancellation.</param>
public sealed record PendingApproval(
    Guid Reference,
    string OrderId,
    OrderActionType ActionType,
    decimal? Amount,
    OrderActionStatus Status);
