namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Limits on the billed <c>POST /api/chat</c> endpoint (feature 018, ISSUES.md SEC-3). Every
/// setting is optional; the defaults protect a demo or single-team deployment, not production
/// traffic. Values are read once at startup — changing them needs a restart.
/// </summary>
public sealed class ChatGuardrailOptions
{
    public const string SectionName = "ChatGuardrails";

    /// <summary>Longest prompt accepted, in characters as received. Default 4000.</summary>
    public int MaxPromptLength { get; set; } = 4000;

    /// <summary>Chat requests one caller may make per window, per AgentHost instance. Default 10.</summary>
    public int PerCallerPermitLimit { get; set; } = 10;

    /// <summary>Length of the per-caller window, in seconds. Default 60.</summary>
    public int PerCallerWindowSeconds { get; set; } = 60;

    /// <summary>Chat requests processed at once, per AgentHost instance. Default 10.</summary>
    public int MaxConcurrentRequests { get; set; } = 10;

    /// <summary>
    /// Model tokens (input plus output) all instances together may consume per UTC day, tracked
    /// in Redis. Default 1,000,000.
    /// </summary>
    public long DailyTokenLimit { get; set; } = 1_000_000;

    /// <summary>
    /// Model tokens one caller may consume of <see cref="DailyTokenLimit"/> per UTC day, over all
    /// instances (feature 043, ISSUES.md SEC-7). Default: half of it, whatever it is set to.
    /// </summary>
    public long? PerCallerDailyTokenLimit { get; set; }

    /// <summary>The share that applies: the setting, or half of the shared budget, but at least one token.</summary>
    public long CallerShare => PerCallerDailyTokenLimit ?? Math.Max(1, DailyTokenLimit / 2);

    /// <summary>
    /// Proxies (IP addresses or CIDR networks) allowed to supply the caller's address through
    /// <c>X-Forwarded-For</c>. Empty by default: no proxy is trusted, including loopback.
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];
}
