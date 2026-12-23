using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;

namespace NexusOps.Contracts.Messages;

/// <summary>
/// Published by <c>GET /api/approvals</c> (feature 032). <paramref name="Caller"/> comes from the
/// authenticated token and nothing else; a request without one faults.
/// </summary>
public sealed record ListPendingOrderActions(CallerIdentity Caller);

/// <summary>
/// The response to <see cref="ListPendingOrderActions"/>. A <paramref name="TotalPending"/> above the
/// number of <paramref name="Items"/> means the list was cut off.
/// </summary>
public sealed record PendingOrderActionList(IReadOnlyList<PendingOrderAction> Items, int TotalPending);
