using Microsoft.Extensions.Logging;

namespace NexusOps.InventoryService.Consumers;

/// <summary>
/// Signals of the restock leg (feature 030, data-model.md §6). Each message begins with its event
/// name; none carries a caller's identity, only the action's reference.
/// </summary>
internal static partial class InventoryRestockLog
{
    [LoggerMessage(EventId = 3011, Level = LogLevel.Information, Message = "inventory_restock.replayed {Reference}")]
    public static partial void Replayed(ILogger logger, Guid reference);

    [LoggerMessage(EventId = 3012, Level = LogLevel.Error, Message = "inventory_restock.key_conflict {Reference}")]
    public static partial void KeyConflict(ILogger logger, Guid reference);

    [LoggerMessage(EventId = 3013, Level = LogLevel.Warning, Message = "inventory_restock.reply_failed {Reference}")]
    public static partial void ReplyFailed(ILogger logger, Guid reference, Exception exception);
}
