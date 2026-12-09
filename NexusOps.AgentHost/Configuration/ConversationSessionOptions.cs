using System.ComponentModel.DataAnnotations;

namespace NexusOps.AgentHost.Configuration;

public sealed class ConversationSessionOptions
{
    public const string SectionName = "Session";

    /// <summary>
    /// Maximum number of stored messages retained per session (a user message and an assistant
    /// message each count one); the oldest are dropped first.
    /// </summary>
    [Range(1, int.MaxValue, ErrorMessage = "Session:MaxTurns must be a positive integer.")]
    public int MaxTurns { get; set; } = 20;

    /// <summary>
    /// Sliding inactivity expiry window in minutes.
    /// </summary>
    /// <remarks>
    /// Must be positive. Every save sets the session's expiry to this window in the same atomic step
    /// (021 FR-003), and Redis deletes a key whose expiry is zero or negative, so a non-positive value
    /// would erase each session as it is saved. Before 021 it made every write throw instead, and the
    /// failure was logged as a Redis connection fault. Validated at startup so the application refuses
    /// to run in either state.
    /// </remarks>
    [Range(1, int.MaxValue, ErrorMessage = "Session:SlidingExpirationMinutes must be a positive integer.")]
    public int SlidingExpirationMinutes { get; set; } = 30;

    /// <summary>
    /// The most time, in milliseconds, that any one session store call (read, save or delete) may take
    /// before it is abandoned (021 FR-004, FR-006). Default 1000.
    /// </summary>
    /// <remarks>
    /// Per call, never retried. A read cut off by it reports the store unavailable; a save cut off by it
    /// is logged and reported unconfirmed, and may still land later. A healthy local round trip is under
    /// a millisecond: raise the value for a store on another host, and keep it above a few hundred
    /// milliseconds, or healthy calls on a cold start get cut off. StackExchange.Redis's own
    /// <c>AsyncTimeout</c> (5 s) stays the backstop that frees an abandoned call.
    /// </remarks>
    [Range(1, 60000, ErrorMessage = "Session:StoreTimeoutMilliseconds must be an integer between 1 and 60000.")]
    public int StoreTimeoutMilliseconds { get; set; } = 1000;
}
