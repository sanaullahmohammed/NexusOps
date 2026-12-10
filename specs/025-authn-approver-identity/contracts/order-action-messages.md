# Contract: order-action messages on the bus

The messages are MassTransit messages, serialised with System.Text.Json, with camelCase property names on
the wire. Each gains one trailing optional field ([research.md](../research.md) D9). The saga's behaviour
for each case is in [data-model.md](../data-model.md#decision-table-duringawaitingapproval-research-d10).

## `CallerIdentity`

```csharp
namespace NexusOps.Contracts.Identity;

public sealed record CallerIdentity(string Issuer, string Subject, string? DisplayName);
```

```json
{ "issuer": "dotnet-user-jwts", "subject": "alice", "displayName": "alice" }
```

## The four messages

```csharp
// NexusOps.Contracts.Messages
public sealed record RequestOrderRefund(string OrderId, decimal? Amount, string? Reason, CallerIdentity? RequestedBy = null);
public sealed record RequestOrderCancellation(string OrderId, string? Reason, CallerIdentity? RequestedBy = null);
public sealed record ApproveOrderAction(Guid ApprovalReference, CallerIdentity? DecidedBy = null);
public sealed record RejectOrderAction(Guid ApprovalReference, string? Reason, CallerIdentity? DecidedBy = null);
```

| Message | Producer | Field | Producer's rule |
|---|---|---|---|
| `RequestOrderRefund`, `RequestOrderCancellation` | AgentHost's mutation tools | `RequestedBy` | Always the chat turn's authenticated caller, read from `ICallerContext`. With no caller, the tool fails and publishes nothing. Never taken from tool arguments or model output (FR-006) |
| `ApproveOrderAction`, `RejectOrderAction` | AgentHost's approval endpoints | `DecidedBy` | Always the HTTP request's authenticated caller (FR-007) |

`NexusOps.IntegrationTests` publishes these messages directly, and sets the fields itself (FR-020).

## Responses

- `OrderActionRequestResult` is unchanged.
- `OrderActionDecisionResult(ApprovalReference, DecisionStatus, ExecutionOutcome, Message)` keeps its
  shape. `DecisionStatus` can now also be:
  - `SelfApprovalRefused` (4), with `ExecutionOutcome` null and the message "An approver may not approve
    their own request; another approver must decide it. The action is still pending.";
  - `RequesterUnknown` (5), with `ExecutionOutcome` null and the message "This action was requested
    before requesters were recorded. Reject it, and request it again."
- A decision message without `DecidedBy` gets **no** result. It faults, MassTransit moves it to `_error`,
  and a requester waiting on it receives a `Fault<T>` (D10).

`NotificationRequested` is **unchanged**. The audit answer is the saga row (spec Assumptions).

## Compatibility during a deploy

| Situation | Effect |
|---|---|
| New orchestrator, request message in the old shape (no `RequestedBy`) | Accepted, and recorded with an unknown requester. It can be rejected, but approving it answers `RequesterUnknown` (FR-010) |
| New orchestrator, decision message in the old shape (no `DecidedBy`) | Faults, and nothing changes. The approver retries through the new AgentHost |
| Old orchestrator, new message | The extra field is ignored: no identity is recorded and there is no separation-of-duties check. This is why the orchestrator must never lag AgentHost |
| Old AgentHost, new orchestrator | Every approve and reject it sends lacks `DecidedBy`, so it faults and nothing changes. The old AgentHost maps only timeouts, so its caller gets a 500. It never receives a new outcome value, because the missing decider is checked first. Decisions work again once AgentHost is upgraded |
| Saga rows from before the migration | Requester unknown: rejectable, not approvable |

## Trust

The bus is a trusted internal boundary (spec Assumptions): AgentHost authenticates callers, the saga
trusts `RequestedBy` and `DecidedBy` as published, and anyone who can publish to the broker can forge
them. This feature does not create that gap, which already let anyone approve. Closing it means
service-to-service authentication, which is out of scope and a proposed register entry.
