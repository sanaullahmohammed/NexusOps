using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Configuration;

namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// Startup validation for caller authentication (feature 025 FR-004, research D5): every fault in
/// <see cref="CallerAuthenticationOptions"/> and in the framework's raw
/// <c>Authentication:Schemes:Bearer</c> section is reported in one failure, named by its
/// configuration key, following contracts/authentication-settings.md. No value is ever echoed, and
/// least of all a signing key's.
/// </summary>
/// <remarks>
/// It reads the raw section, not the effective <c>JwtBearerOptions</c>, so its messages name
/// configuration keys, and so an entry the handler would silently skip reads as the mistake it is.
/// </remarks>
public sealed class CallerAuthenticationOptionsValidator(IConfiguration configuration) : IValidateOptions<CallerAuthenticationOptions>
{
    /// <summary>The framework's own section, bound by <c>AddJwtBearer()</c>.</summary>
    public const string BearerSection = "Authentication:Schemes:Bearer";

    private const string LocalCommand =
        "dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name <your-name> --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d";

    public ValidateOptionsResult Validate(string? name, CallerAuthenticationOptions options)
    {
        var failures = new List<string>();

        RequireSet(options.SubjectClaimType, nameof(options.SubjectClaimType), failures);
        RequireSet(options.NameClaimType, nameof(options.NameClaimType), failures);
        RequireSet(options.RoleClaimType, nameof(options.RoleClaimType), failures);
        RequireSet(options.ChatRole, nameof(options.ChatRole), failures);
        RequireSet(options.ApproverRole, nameof(options.ApproverRole), failures);

        ValidateBearer(configuration.GetSection(BearerSection), failures);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateBearer(IConfigurationSection bearer, List<string> failures)
    {
        var audiences = Values(bearer, "ValidAudience", "ValidAudiences");
        if (audiences.Count == 0)
        {
            failures.Add($"{BearerSection}:ValidAudiences is required (at least one audience).");
        }

        var hasAuthority = !AzureAIOptionsValidator.IsMissing(bearer["Authority"]);
        var signingKeys = bearer.GetSection("SigningKeys").GetChildren().ToList();
        var hasSigningKeys = signingKeys.Count > 0;

        if (!hasAuthority && !hasSigningKeys)
        {
            failures.Add($"{BearerSection} needs Authority (an OIDC issuer) or SigningKeys (local development). For local development, run: {LocalCommand}");
        }
        else if (hasAuthority && hasSigningKeys)
        {
            failures.Add($"{BearerSection} must set Authority or SigningKeys, not both: a local signing key must never be trusted next to a production issuer.");
        }

        // The framework applies its own https rule on the first request, not at startup, so it is
        // repeated here: an http Authority would otherwise start cleanly and fail the first call.
        var requireHttps = !(bool.TryParse(bearer["RequireHttpsMetadata"], out var requireHttpsValue) && !requireHttpsValue);
        if (hasAuthority)
        {
            RequireUrl(bearer["Authority"], "Authority", requireHttps, failures);
        }

        if (!AzureAIOptionsValidator.IsMissing(bearer["MetadataAddress"]))
        {
            RequireUrl(bearer["MetadataAddress"], "MetadataAddress", requireHttps, failures);
        }

        var issuers = Values(bearer, "ValidIssuer", "ValidIssuers");
        if (hasSigningKeys && issuers.Count == 0)
        {
            failures.Add($"{BearerSection}:ValidIssuer is required with SigningKeys.");
        }

        foreach (var key in signingKeys)
        {
            var issuer = key["Issuer"];
            if (AzureAIOptionsValidator.IsMissing(issuer) || !IsBase64(key["Value"]))
            {
                failures.Add($"{BearerSection}:SigningKeys:{key.Key} needs Issuer and a base64 Value.");
            }
            else if (issuers.Count > 0 && !issuers.Contains(issuer!, StringComparer.Ordinal))
            {
                failures.Add($"{BearerSection}:SigningKeys:{key.Key}:Issuer must be one of the valid issuers; otherwise no key is loaded and every token is refused.");
            }
        }
    }

    /// <summary>The non-blank, non-placeholder values of a single key and its array form.</summary>
    private static List<string> Values(IConfigurationSection section, string single, string array)
    {
        var values = new List<string>();
        if (!AzureAIOptionsValidator.IsMissing(section[single]))
        {
            values.Add(section[single]!);
        }

        foreach (var child in section.GetSection(array).GetChildren())
        {
            if (!AzureAIOptionsValidator.IsMissing(child.Value))
            {
                values.Add(child.Value!);
            }
        }

        return values;
    }

    private static void RequireUrl(string? value, string key, bool requireHttps, List<string> failures)
    {
        var ok = Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (!requireHttps && uri.Scheme == Uri.UriSchemeHttp));
        if (!ok)
        {
            failures.Add($"{BearerSection}:{key} must be an absolute https URL, unless RequireHttpsMetadata is false.");
        }
    }

    private static bool IsBase64(string? value)
    {
        if (AzureAIOptionsValidator.IsMissing(value))
        {
            return false;
        }

        var buffer = new byte[value!.Length];
        return Convert.TryFromBase64String(value, buffer, out var written) && written > 0;
    }

    private static void RequireSet(string? value, string key, List<string> failures)
    {
        if (AzureAIOptionsValidator.IsMissing(value))
        {
            failures.Add($"{CallerAuthenticationOptions.SectionName}:{key} must not be empty.");
        }
    }
}
