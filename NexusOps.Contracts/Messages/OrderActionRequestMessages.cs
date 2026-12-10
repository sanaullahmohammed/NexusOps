using NexusOps.Contracts.Identity;

namespace NexusOps.Contracts.Messages;

/// <summary>
/// Published by AgentHost's <c>request_order_refund</c> tool handler as a MassTransit request; the
/// response is <see cref="Dtos.OrderActionRequestResult"/>. Never executes anything by itself — it
/// only ever produces a pending, approval-gated reference (spec.md FR-003).
/// <paramref name="RequestedBy"/> is the authenticated caller whose chat produced the request
/// (feature 025); null only for a message in flight from before it, which the saga records as
/// "requester unknown".
/// </summary>
public sealed record RequestOrderRefund(string OrderId, decimal? Amount, string? Reason, CallerIdentity? RequestedBy = null);

/// <summary>
/// Published by AgentHost's <c>request_order_cancellation</c> tool handler as a MassTransit
/// request; the response is <see cref="Dtos.OrderActionRequestResult"/>.
/// <paramref name="RequestedBy"/> is as on <see cref="RequestOrderRefund"/>.
/// </summary>
public sealed record RequestOrderCancellation(string OrderId, string? Reason, CallerIdentity? RequestedBy = null);
