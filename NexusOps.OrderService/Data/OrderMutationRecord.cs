using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;

namespace NexusOps.OrderService.Data;

/// <summary>
/// What order-service knows about one action's reference (feature 030, data-model.md §1): the request
/// it decided, the answer it gave, the override it replaced and wrote, and, once decided, the first
/// reversal and its answer. <see cref="OrderMutationOverlay"/> holds one per reference and guards
/// them with the same lock as the overrides. The two reversal members are set once, with
/// <c>with</c>, under that lock.
/// </summary>
/// <param name="Reference">The action's reference, the saga's <c>CorrelationId</c>; the key.</param>
/// <param name="OrderId">The order the change named, compared case-insensitively.</param>
/// <param name="ActionType">Refund or cancellation.</param>
/// <param name="Amount">The refund amount, as requested.</param>
/// <param name="Applied"><c>true</c> if the change was applied; <c>false</c> for a recorded refusal.</param>
/// <param name="PriorOverride">The overlay entry before the change; <c>null</c> means none, so the seed.</param>
/// <param name="ResultingOverride">The entry the change wrote; <c>null</c> when it was refused.</param>
/// <param name="ExecuteAnswer">The answer sent, replayed unchanged.</param>
public sealed record OrderMutationRecord(
    Guid Reference,
    string OrderId,
    OrderActionType ActionType,
    decimal? Amount,
    bool Applied,
    OrderMutationOverride? PriorOverride,
    OrderMutationOverride? ResultingOverride,
    OrderMutationExecuted ExecuteAnswer)
{
    /// <summary>The first reversal decided for this reference; <c>null</c> until there is one.</summary>
    public (string OrderId, string RevertToStatus)? ReversalRequest { get; init; }

    /// <summary>The answer to <see cref="ReversalRequest"/>, replayed unchanged.</summary>
    public OrderMutationCompensated? ReversalAnswer { get; init; }

    /// <summary>
    /// Whether <paramref name="message"/> asks for what this record decided: the same order
    /// (case-insensitive), action type and amount.
    /// </summary>
    public bool IsSameRequest(ExecuteOrderMutation message) =>
        string.Equals(OrderId, message.OrderId, StringComparison.OrdinalIgnoreCase)
        && ActionType == message.ActionType
        && Amount == message.Amount;
}
