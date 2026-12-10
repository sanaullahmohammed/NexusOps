using NexusOps.AgentHost.Authentication;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Structured log events for the chat guardrails (feature 018 FR-011), following the
/// <c>session.*</c> naming already used in AgentHost. Never logs the prompt or a raw caller address:
/// callers appear only as a <see cref="CallerLogToken"/> (their principal's token when authenticated).
/// </summary>
public static partial class ChatGuardrailLog
{
    /// <summary>Logger category shared by every guardrail component.</summary>
    public const string Category = "NexusOps.AgentHost.Guardrails";

    [LoggerMessage(EventId = 1801, Level = LogLevel.Information,
        Message = "chat_guardrail.rejected {Guardrail} {CallerToken}")]
    public static partial void Rejected(ILogger logger, string guardrail, string callerToken);

    [LoggerMessage(EventId = 1802, Level = LogLevel.Warning,
        Message = "chat_guardrail.tally_degraded The shared token tally is unreachable; counting locally from {LastSharedTotal} tokens")]
    public static partial void TallyDegraded(ILogger logger, long lastSharedTotal, Exception? exception);

    [LoggerMessage(EventId = 1803, Level = LogLevel.Information,
        Message = "chat_guardrail.tally_recovered The shared token tally is reachable again; added {FlushedTokens} locally counted tokens")]
    public static partial void TallyRecovered(ILogger logger, long flushedTokens);

    /// <summary>Records a refusal in both the log and the rejection counter.</summary>
    public static void Refuse(HttpContext context, string guardrail)
    {
        var services = context.RequestServices;
        services.GetRequiredService<ChatGuardrailMetrics>().RecordRejection(guardrail);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        var identity = services.GetService<CallerIdentityFactory>()?.FromPrincipal(context.User);
        Rejected(logger, guardrail, CallerLogToken.For(identity, context.Connection.RemoteIpAddress));
    }
}
