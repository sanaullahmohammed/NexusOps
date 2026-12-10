namespace NexusOps.AgentHost.Endpoints;

/// <summary>
/// Structured log events for the approval endpoints (feature 025 FR-016), in the style of
/// <c>ChatGuardrailLog</c>. A caller appears only as a <c>PrincipalLogToken</c>: never an issuer,
/// a subject, a display name or a token.
/// </summary>
public static partial class ApprovalLog
{
    /// <summary>Logger category for the approval endpoints.</summary>
    public const string Category = "NexusOps.AgentHost.Approvals";

    [LoggerMessage(EventId = 2501, Level = LogLevel.Information,
        Message = "approval.refused {Outcome} {CallerToken} {ApprovalReference}")]
    public static partial void Refused(ILogger logger, string outcome, string callerToken, Guid approvalReference);
}
