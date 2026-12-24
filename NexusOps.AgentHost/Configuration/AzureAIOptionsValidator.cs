using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Configuration;

/// <summary>
/// Startup validation for <see cref="AzureAIOptions"/> (feature 013, issues #111/#123/#115): the
/// single source of truth for "is Azure AI configured". Reports every offending key in one failure
/// and never echoes a value — the API key in particular.
/// </summary>
public sealed class AzureAIOptionsValidator : IValidateOptions<AzureAIOptions>
{
    /// <summary>
    /// True when a setting is effectively absent: null, whitespace, or a tracked placeholder of the
    /// form <c>&lt;…&gt;</c> (e.g. <c>&lt;your-endpoint&gt;</c>). A value merely containing angle
    /// brackets mid-string is not a placeholder.
    /// </summary>
    public static bool IsMissing(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>';
    }

    public ValidateOptionsResult Validate(string? name, AzureAIOptions options)
    {
        var failures = new List<string>();

        if (IsMissing(options.Endpoint))
        {
            failures.Add("AzureAI:Endpoint is required (missing or placeholder).");
        }
        // Parse the RAW value, exactly as AzureAIOptions.GetV1Endpoint does (new Uri(Endpoint)):
        // string.Trim() strips Unicode whitespace that System.Uri does not, so validating a trimmed
        // copy would accept an NBSP-padded endpoint that the factory then rejects at the first chat.
        else if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint)
                 || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add("AzureAI:Endpoint must be an absolute http or https URL.");
        }
        // The portal also shows the address of a single operation. Extended to a v1 address, it would
        // start and then fail every chat.
        else if (endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0
                 || ($"{endpoint.AbsolutePath.TrimEnd('/')}/".Contains("/openai/", StringComparison.OrdinalIgnoreCase)
                     && !endpoint.AbsolutePath.TrimEnd('/').EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("AzureAI:Endpoint must be the address of the resource, or end in /openai/v1, without a query string.");
        }

        if (IsMissing(options.DeploymentName))
        {
            failures.Add("AzureAI:DeploymentName is required (missing or placeholder).");
        }

        if (IsMissing(options.ApiKey))
        {
            failures.Add("AzureAI:ApiKey is required (missing or placeholder; set AzureAI__ApiKey, user-secrets, or the AZURE_AI_FOUNDRY_API_KEY fallback).");
        }

        // By name only: Enum.TryParse would also accept a number or a list of names.
        if (!string.IsNullOrWhiteSpace(options.ReasoningEffort)
            && !Enum.GetNames<ReasoningEffort>().Contains(options.ReasoningEffort.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            failures.Add($"AzureAI:ReasoningEffort must be empty or one of {string.Join(", ", Enum.GetNames<ReasoningEffort>())}.");
        }

        if (options.CallTimeoutSeconds is < AzureAIOptions.MinCallTimeoutSeconds or > AzureAIOptions.MaxCallTimeoutSeconds)
        {
            failures.Add($"AzureAI:CallTimeoutSeconds must be between {AzureAIOptions.MinCallTimeoutSeconds} and {AzureAIOptions.MaxCallTimeoutSeconds}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
