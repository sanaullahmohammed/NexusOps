namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// How AgentHost reads a caller from a validated bearer token (feature 025, research D3–D5).
/// Every key is optional and its default applies when absent. This is AgentHost's own section;
/// the token's validation settings live in the framework's <c>Authentication:Schemes:Bearer</c>.
/// </summary>
public sealed class CallerAuthenticationOptions
{
    public const string SectionName = "CallerAuthentication";

    /// <summary>The authorization policy that permits chatting and ending one's own session.</summary>
    public const string ChatPolicy = "chat";

    /// <summary>The authorization policy that permits approving and rejecting.</summary>
    public const string ApproverPolicy = "approver";

    /// <summary>
    /// The claim holding the caller's stable identifier, matched together with <c>iss</c>. Default
    /// <c>sub</c>. Entra issues <c>sub</c> per client application, so an Entra deployment sets <c>oid</c>.
    /// </summary>
    public string SubjectClaimType { get; set; } = "sub";

    /// <summary>The claim holding a display name. Recorded for audit, never compared. Default <c>name</c>.</summary>
    public string NameClaimType { get; set; } = "name";

    /// <summary>The claim holding role names. Default <c>roles</c> (Entra); <c>dotnet user-jwts</c> emits <c>role</c>.</summary>
    public string RoleClaimType { get; set; } = "roles";

    /// <summary>The role that permits chatting and ending one's own session.</summary>
    public string ChatRole { get; set; } = "NexusOps.Chat";

    /// <summary>The role that permits approving and rejecting.</summary>
    public string ApproverRole { get; set; } = "NexusOps.Approver";
}
