using NexusOps.AgentHost.Configuration;

namespace NexusOps.AgentHost.Services;

public interface IConversationStore
{
    /// <summary>
    /// Retrieves a session's history, reporting whether the session was found, is genuinely absent,
    /// or could not be read. Callers MUST distinguish the last two: an absent session may be replaced,
    /// an unreachable store must not cause one.
    /// </summary>
    Task<HistoryResult> GetHistoryAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends a turn's messages to a session. Never throws.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the store confirmed the save, or there was nothing to append;
    /// <see langword="false"/> when the save failed or its time bound expired. The outcome is then
    /// unknown: a save abandoned at the bound may still land later (021 FR-013, research D5).
    /// </returns>
    Task<bool> AppendTurnsAsync(string sessionId, IReadOnlyList<ConversationTurn> newTurns, ConversationSessionOptions options, CancellationToken cancellationToken = default);

    Task DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}
