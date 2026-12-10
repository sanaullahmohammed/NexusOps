using NexusOps.AgentHost.Configuration;

namespace NexusOps.AgentHost.Services;

/// <remarks>
/// Every call is scoped by the caller's <see cref="SessionOwner"/> (feature 025, research D13): the
/// same identifier under two owners is two unrelated sessions.
/// </remarks>
public interface IConversationStore
{
    /// <summary>
    /// Retrieves a session's history, reporting whether the session was found, is genuinely absent,
    /// or could not be read. Callers MUST distinguish the last two: an absent session may be replaced,
    /// an unreachable store must not cause one.
    /// </summary>
    Task<HistoryResult> GetHistoryAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends a turn's messages to a session. Never throws.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the store confirmed the save, or there was nothing to append;
    /// <see langword="false"/> when the save failed or its time bound expired. The outcome is then
    /// unknown: a save abandoned at the bound may still land later (021 FR-013, research D5).
    /// </returns>
    Task<bool> AppendTurnsAsync(SessionOwner owner, string sessionId, IReadOnlyList<ConversationTurn> newTurns, ConversationSessionOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the owner's session (feature 025, research D14). Bounded and never retried.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the store confirmed the deletion, whether or not a key existed;
    /// <see langword="false"/> after a fault or a timeout (logged as <c>session.degraded</c>), or,
    /// unlogged, when <paramref name="cancellationToken"/> was cancelled.
    /// </returns>
    Task<bool> DeleteSessionAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default);
}
