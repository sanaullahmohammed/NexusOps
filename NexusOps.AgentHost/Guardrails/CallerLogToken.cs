using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Derives the token used to identify a caller in logs (feature 018 FR-011): never the raw
/// address. Same derivation as <see cref="Services.SessionLogToken"/>, but a separate type so a
/// query on session tokens can never silently match caller tokens, or the reverse.
/// </summary>
public static class CallerLogToken
{
    public const string Unknown = "unknown";

    private const int TokenLength = 8;

    /// <summary>A short, stable, non-reversible token for <paramref name="address"/>.</summary>
    public static string For(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(address.ToString()));
        return Convert.ToHexString(hash)[..TokenLength];
    }
}
