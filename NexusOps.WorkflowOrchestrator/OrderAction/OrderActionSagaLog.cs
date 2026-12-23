namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The saga's structured events (feature 030, contracts/outcomes-and-signal.md). Each message begins with
/// its event name. None carries a requester, a decider, a name, a subject or a token (SC-008): an order
/// id is business data, not a caller's identity.
/// </summary>
public static partial class OrderActionSagaLog
{
    /// <summary>
    /// A completion arrived for an action that already has an outcome (FR-013). The level is the caller's:
    /// <c>Information</c> when the outcomes match, <c>Warning</c> when they differ.
    /// </summary>
    [LoggerMessage(EventId = 3022, Message = "order_action.completion_ignored {Reference} {RecordedOutcome} {ArrivingOutcome}")]
    public static partial void CompletionIgnored(ILogger logger, LogLevel level, Guid reference, string recordedOutcome, string arrivingOutcome);

    /// <summary>The saga recorded a <c>RequiresReconciliation</c> outcome (FR-011): an operator must act.</summary>
    [LoggerMessage(EventId = 3021, Level = LogLevel.Error, Message = "order_action.reconciliation_required {Reference} {OrderId} {ActionType} {Reason}")]
    public static partial void ReconciliationRequired(ILogger logger, Guid reference, string orderId, string actionType, string reason);
}
