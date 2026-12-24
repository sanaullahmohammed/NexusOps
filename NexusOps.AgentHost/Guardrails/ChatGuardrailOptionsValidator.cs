using System.Net;
using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Startup validation for <see cref="ChatGuardrailOptions"/> (feature 018 FR-009): every invalid
/// setting is reported in one failure, named by its configuration key, so an operator fixes them all
/// in one pass. Messages follow contracts/chat-guardrail-settings.md and echo no values.
/// </summary>
public sealed class ChatGuardrailOptionsValidator : IValidateOptions<ChatGuardrailOptions>
{
    public ValidateOptionsResult Validate(string? name, ChatGuardrailOptions options)
    {
        var failures = new List<string>();

        RequirePositive(options.MaxPromptLength, nameof(options.MaxPromptLength), failures);
        RequirePositive(options.PerCallerPermitLimit, nameof(options.PerCallerPermitLimit), failures);
        RequirePositive(options.PerCallerWindowSeconds, nameof(options.PerCallerWindowSeconds), failures);
        RequirePositive(options.MaxConcurrentRequests, nameof(options.MaxConcurrentRequests), failures);
        RequirePositive(options.DailyTokenLimit, nameof(options.DailyTokenLimit), failures);
        if (options.PerCallerDailyTokenLimit is { } share)
        {
            RequirePositive(share, nameof(options.PerCallerDailyTokenLimit), failures);
            // A larger share would have no effect, so nobody should believe in it (feature 043).
            if (options.DailyTokenLimit > 0 && share > options.DailyTokenLimit)
            {
                failures.Add($"{ChatGuardrailOptions.SectionName}:{nameof(options.DailyTokenLimit)} must be at least " +
                    $"{ChatGuardrailOptions.SectionName}:{nameof(options.PerCallerDailyTokenLimit)}.");
            }
        }

        var proxies = options.TrustedProxies ?? [];
        for (var i = 0; i < proxies.Length; i++)
        {
            if (!IPAddress.TryParse(proxies[i], out _) && !System.Net.IPNetwork.TryParse(proxies[i], out _))
            {
                failures.Add($"{ChatGuardrailOptions.SectionName}:{nameof(options.TrustedProxies)}:{i} must be an IP address or a CIDR network (e.g. 10.0.0.0/8).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void RequirePositive(long value, string key, List<string> failures)
    {
        if (value <= 0)
        {
            failures.Add($"{ChatGuardrailOptions.SectionName}:{key} must be greater than zero.");
        }
    }
}
