namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// The structured events of an investigation (feature 041, contracts/settings-and-signals.md). Each message
/// begins with its event name. None carries the customer, or the content of the order, the stock or the
/// products: an order id is a reference, not content.
/// </summary>
public static partial class OrderInvestigationLog
{
    [LoggerMessage(EventId = 4101, Level = LogLevel.Information, Message = "order_investigation.started {Reference} {OrderId}")]
    public static partial void Started(ILogger logger, Guid reference, string orderId);

    /// <summary>
    /// An investigation ended. The level is the caller's: <c>Information</c> for a complete one that a report
    /// ended, <c>Warning</c> for every other. <paramref name="missingSources"/> is <c>none</c> or a list such
    /// as <c>Order,Inventory</c>; <paramref name="endedBy"/> is <c>report</c> or <c>limit</c>. It is written
    /// before the row is saved, so an attempt that loses a conflict can repeat it (research D7).
    /// </summary>
    [LoggerMessage(EventId = 4102, Message = "order_investigation.ended {Reference} {OrderId} {Completeness} {MissingSources} {DurationMs} {EndedBy}")]
    public static partial void Ended(
        ILogger logger, LogLevel level, Guid reference, string orderId, string completeness, string missingSources, long durationMs, string endedBy);

    /// <summary>A check of the time limit did not finish. Carries the exception's type only: its message can hold a host name or a query.</summary>
    [LoggerMessage(EventId = 4103, Level = LogLevel.Warning, Message = "order_investigation.sweep_failed {ExceptionType}")]
    public static partial void SweepFailed(ILogger logger, string exceptionType);

    /// <summary>A clean-up deleted investigations whose retention time had passed.</summary>
    [LoggerMessage(EventId = 4104, Level = LogLevel.Information, Message = "order_investigation.deleted {Count}")]
    public static partial void Deleted(ILogger logger, int count);

    /// <summary>A clean-up did not finish. Carries the exception's type only.</summary>
    [LoggerMessage(EventId = 4105, Level = LogLevel.Warning, Message = "order_investigation.cleanup_failed {ExceptionType}")]
    public static partial void CleanupFailed(ILogger logger, string exceptionType);
}
