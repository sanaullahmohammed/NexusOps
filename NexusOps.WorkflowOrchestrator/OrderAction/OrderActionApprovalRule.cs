using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Whether a caller may approve an action (feature 032, FR-020). The approval gate and the list both
/// ask it, so the list never shows "you can approve" for an action the gate would refuse.
/// </summary>
public static class OrderActionApprovalRule
{
    /// <summary>Null if <paramref name="caller"/> may approve; otherwise one of <see cref="CannotApproveReasons"/>.</summary>
    public static string? WhyNot(OrderActionSagaState action, CallerIdentity caller)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(caller);

        if (action.RequestedByIssuer is null || action.RequestedBySubject is null)
            return CannotApproveReasons.RequesterUnknown;

        // Subjects can only be compared within one provider: after a change of provider, the same person has a
        // new identity and could otherwise approve their own older request (feature 043, FR-022).
        if (!string.Equals(action.RequestedByIssuer, caller.Issuer, StringComparison.Ordinal))
            return CannotApproveReasons.OtherProvider;

        var requester = new CallerIdentity(action.RequestedByIssuer, action.RequestedBySubject, action.RequestedByName);
        return requester.IsSameCaller(caller) ? CannotApproveReasons.OwnRequest : null;
    }
}
