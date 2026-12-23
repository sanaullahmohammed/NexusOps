namespace NexusOps.OrderService.Consumers;

/// <summary>
/// Structured log events of order-service's two mutation legs (feature 030, data-model.md §6). Each
/// message begins with its event name. Only references, operations and refusal codes appear: never
/// a requester, a decider, a name, a subject or a token (SC-008).
/// </summary>
public static partial class OrderMutationLog
{
    /// <summary>The <c>Operation</c> of an order change.</summary>
    public const string Execute = "execute";

    /// <summary>The <c>Operation</c> of a reversal.</summary>
    public const string Reverse = "reverse";

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "order_mutation.replayed {Reference} {Operation}")]
    public static partial void Replayed(ILogger logger, Guid reference, string operation);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Error, Message = "order_mutation.key_conflict {Reference} {Operation}")]
    public static partial void KeyConflict(ILogger logger, Guid reference, string operation);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Warning, Message = "order_mutation.compensation_refused {Reference} {Refusal}")]
    public static partial void CompensationRefused(ILogger logger, Guid reference, string refusal);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Error, Message = "order_mutation.compensation_mismatch {Reference}")]
    public static partial void CompensationMismatch(ILogger logger, Guid reference);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Warning, Message = "order_mutation.reply_failed {Reference} {Operation}")]
    public static partial void ReplyFailed(ILogger logger, Exception exception, Guid reference, string operation);
}
