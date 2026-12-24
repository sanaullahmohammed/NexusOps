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

    /// <summary>An action expired (feature 032, FR-026). <paramref name="by"/> is <c>sweep</c> or <c>gate</c>.</summary>
    [LoggerMessage(EventId = 3201, Level = LogLevel.Information, Message = "order_action.expired {Reference} {ActionType} {By}")]
    public static partial void Expired(ILogger logger, Guid reference, string actionType, string by);

    /// <summary>The validation limit ended an action that never got a validation result.</summary>
    [LoggerMessage(EventId = 3202, Level = LogLevel.Warning, Message = "order_action.validation_expired {Reference} {ActionType}")]
    public static partial void ValidationExpired(ILogger logger, Guid reference, string actionType);

    /// <summary>A validation result arrived for an action that is no longer validating.</summary>
    [LoggerMessage(EventId = 3203, Level = LogLevel.Information, Message = "order_action.validation_ignored {Reference} {State}")]
    public static partial void ValidationIgnored(ILogger logger, Guid reference, string state);

    /// <summary>A late real result replaced an unconfirmed record.</summary>
    [LoggerMessage(EventId = 3204, Level = LogLevel.Warning, Message = "order_action.outcome_corrected {Reference} {RecordedOutcome} {ArrivingOutcome}")]
    public static partial void OutcomeCorrected(ILogger logger, Guid reference, string recordedOutcome, string arrivingOutcome);

    /// <summary>A check of the deadlines did not finish. Carries the exception's type only: its message can hold a host name or a query.</summary>
    [LoggerMessage(EventId = 3205, Level = LogLevel.Warning, Message = "order_action.sweep_failed {ExceptionType}")]
    public static partial void SweepFailed(ILogger logger, string exceptionType);

    /// <summary>A check found overdue actions.</summary>
    [LoggerMessage(EventId = 3206, Level = LogLevel.Debug, Message = "order_action.sweep {Due}")]
    public static partial void Sweep(ILogger logger, int due);

    /// <summary>A clean-up removed the personal data of ended actions whose retention time had passed (feature 041).</summary>
    [LoggerMessage(EventId = 4111, Level = LogLevel.Information, Message = "order_action.personal_data_removed {Count}")]
    public static partial void PersonalDataRemoved(ILogger logger, int count);

    /// <summary>A clean-up did not finish. Carries the exception's type only.</summary>
    [LoggerMessage(EventId = 4112, Level = LogLevel.Warning, Message = "order_action.cleanup_failed {ExceptionType}")]
    public static partial void CleanupFailed(ILogger logger, string exceptionType);

    /// <summary>The saga recorded a <c>RequiresReconciliation</c> outcome (FR-011): an operator must act.</summary>
    [LoggerMessage(EventId = 3021, Level = LogLevel.Error, Message = "order_action.reconciliation_required {Reference} {OrderId} {ActionType} {Reason}")]
    public static partial void ReconciliationRequired(ILogger logger, Guid reference, string orderId, string actionType, string reason);
}
