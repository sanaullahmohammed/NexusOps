namespace NexusOps.Contracts.Dtos;

/// <summary>
/// One action that waits for a decision (feature 032, FR-016). It is made for one caller and never
/// stored. The requester's issuer and subject are deliberately not in it (FR-020): only a display
/// name, and <paramref name="CannotApprove"/>, which says whether this caller may decide it.
/// </summary>
/// <param name="Amount">The refund amount; null for a cancellation.</param>
/// <param name="RequestedByName">The requester's display name; null if none is recorded.</param>
/// <param name="Reason">The reason the request gave.</param>
/// <param name="ExpiresAt">The action's deadline.</param>
/// <param name="CannotApprove">Null if the caller can approve it; otherwise one of <see cref="CannotApproveReasons"/>.</param>
public sealed record PendingOrderAction(
    Guid ApprovalReference,
    OrderActionType ActionType,
    string OrderId,
    decimal? Amount,
    string? RequestedByName,
    string? Reason,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    string? CannotApprove);

/// <summary>Why a caller cannot approve a listed action.</summary>
public static class CannotApproveReasons
{
    /// <summary>The caller is the requester.</summary>
    public const string OwnRequest = "own_request";

    /// <summary>No requester is recorded, so separation of duties cannot be checked.</summary>
    public const string RequesterUnknown = "requester_unknown";

    /// <summary>The requester comes from another identity provider, so it cannot be shown that they are somebody else (feature 043).</summary>
    public const string OtherProvider = "other_provider";
}
