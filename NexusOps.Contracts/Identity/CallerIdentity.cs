namespace NexusOps.Contracts.Identity;

/// <summary>
/// Who a caller is: the issuer that vouched for them and their subject within that issuer, plus a
/// display name for audit readability (feature 025, research D3). Built from a validated token and
/// from nothing else; it travels from the HTTP edge to the tools and the saga as the requester and
/// as the decider.
/// </summary>
/// <remarks>
/// Never compare two identities with <c>==</c>: the record's own equality includes
/// <see cref="DisplayName"/>, which can change and must never decide who someone is. Use
/// <see cref="IsSameCaller"/>.
/// </remarks>
/// <param name="Issuer">The token's <c>iss</c> claim.</param>
/// <param name="Subject">The claim named by <c>CallerAuthentication:SubjectClaimType</c> (default <c>sub</c>).</param>
/// <param name="DisplayName">The claim named by <c>CallerAuthentication:NameClaimType</c>; null when absent. Audit only.</param>
public sealed record CallerIdentity(string Issuer, string Subject, string? DisplayName)
{
    /// <summary>
    /// True when <paramref name="other"/> is the same caller: <see cref="Issuer"/> and
    /// <see cref="Subject"/> are both equal, compared ordinally. <see cref="DisplayName"/> never takes part.
    /// </summary>
    public bool IsSameCaller(CallerIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(Issuer, other.Issuer, StringComparison.Ordinal)
            && string.Equals(Subject, other.Subject, StringComparison.Ordinal);
    }
}
