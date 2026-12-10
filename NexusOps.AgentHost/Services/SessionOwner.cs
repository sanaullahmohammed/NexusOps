using System.Security.Cryptography;
using System.Text;
using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Services;

/// <summary>
/// The part of a session's key that says whose it is (feature 025, research D13): the first 32 hex
/// characters of SHA-256 over <c>Issuer + "\n" + Subject</c>. Non-reversible, stable, and never
/// derived from the display name. The same digest partitions the per-caller rate limit.
/// </summary>
/// <remarks>There is no public constructor, so no empty or hand-made owner can exist.</remarks>
public sealed class SessionOwner : IEquatable<SessionOwner>
{
    internal const int Length = 32;

    private readonly string _value;

    private SessionOwner(string value) => _value = value;

    /// <summary>The owner of <paramref name="caller"/>'s sessions.</summary>
    public static SessionOwner For(CallerIdentity caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(caller.Issuer + "\n" + caller.Subject));
        return new SessionOwner(Convert.ToHexString(hash)[..Length]);
    }

    public bool Equals(SessionOwner? other) => other is not null && string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as SessionOwner);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_value);

    /// <summary>The 32 hex characters.</summary>
    public override string ToString() => _value;
}
