using System.Diagnostics.CodeAnalysis;

namespace NexusOps.AgentHost.Services;

/// <summary>The one rule for what a session identifier may be, shared by chat and session ending.</summary>
public static class SessionIds
{
    /// <summary>
    /// A session identifier is well formed only if this service could have minted it: a UUID in the
    /// canonical hyphenated form, matching the opaque-token format the chat contract publishes. It
    /// keeps caller-controlled text out of the Redis key space and out of anything echoed back.
    /// </summary>
    public static bool IsWellFormed([NotNullWhen(true)] string? sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId) && Guid.TryParseExact(sessionId, "D", out _);
}
