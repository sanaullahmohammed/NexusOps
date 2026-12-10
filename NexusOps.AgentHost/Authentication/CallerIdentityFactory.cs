using System.Security.Claims;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// Builds a <see cref="CallerIdentity"/> from a principal the bearer handler has already validated
/// (feature 025, research D3), and from nothing else: never a body, a query string or a header.
/// </summary>
public sealed class CallerIdentityFactory(IOptions<CallerAuthenticationOptions> options)
{
    /// <summary>
    /// The caller behind <paramref name="principal"/>, or null when it is not authenticated or
    /// carries no issuer or no subject (a token without them identifies no one).
    /// </summary>
    public CallerIdentity? FromPrincipal(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var settings = options.Value;
        var issuer = principal.FindFirst("iss")?.Value;
        var subject = principal.FindFirst(settings.SubjectClaimType)?.Value;
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        var displayName = principal.FindFirst(settings.NameClaimType)?.Value;
        return new CallerIdentity(issuer, subject, string.IsNullOrWhiteSpace(displayName) ? null : displayName);
    }
}
