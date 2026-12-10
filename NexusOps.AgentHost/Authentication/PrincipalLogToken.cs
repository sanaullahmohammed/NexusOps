using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// The token that identifies a caller in logs (feature 025 FR-016, research D7): the first 8 hex
/// characters of the digest behind <see cref="SessionOwner"/>. Never the issuer, the subject, the
/// display name or the token, and not reversible from the log.
/// </summary>
public static class PrincipalLogToken
{
    private const int TokenLength = 8;

    /// <summary>A short, stable, non-reversible token for <paramref name="caller"/>.</summary>
    public static string For(CallerIdentity caller) => SessionOwner.For(caller).ToString()[..TokenLength];
}
