# Contract: Approval Across Providers, Procedure, Upgrade

## The approval gate

The order of the checks in the orchestrator, each of which leaves the action pending unless noted:

1. the deadline has passed: the action expires (unchanged);
2. no requester is recorded: `RequesterUnknown` (unchanged);
3. **the requester's issuer is not the approver's: `RequesterFromAnotherProvider` (new);**
4. the requester is the approver: `SelfApprovalRefused` (unchanged).

| Where | Answer |
|---|---|
| `POST /api/approvals/{id}/approve` | `409` ProblemDetails, `outcome: "RequesterFromAnotherProvider"`, title "This action was requested under another identity provider.", detail "It cannot be shown that the requester is somebody else, so it cannot be approved. It is still pending. Reject it, and request it again." |
| `GET /api/approvals?status=pending` | `cannotApprove: "other_provider"` |
| `POST …/reject` | unchanged: it can be rejected |
| the log | `approval.refused RequesterFromAnotherProvider`, with the approver's token, as for the other refusals |

An installation that accepts two issuers at once follows the same rule: requester and approver must come from the same one.

## The procedure in README.md ("Changing the identity provider")

It covers another `Authority`, another issuer, and another `CallerAuthentication:SubjectClaimType`.

1. **Before.** Announce it. Callers lose their open conversations, and their daily share starts again.
2. **Stop new requests.** Take the chat role away from everybody at the old provider, or stop AgentHost's public address. Tokens that are already
   issued stay valid until they expire.
3. **Empty the list.** Approve or reject everything in `GET /api/approvals?status=pending`, until `totalPending` is 0.
4. **Switch.** Change the settings and restart every instance of AgentHost.
5. **Check.** A token of the old provider gets `401`. A new one works. The list is empty.
6. **If something was left.** With another issuer, nobody can approve it: reject it, or let it expire (24 hours by default). **With the same issuer and
   another subject claim, the system cannot notice:** its requester could approve it. Reject it.

## Upgrade

| Point | Behaviour |
|---|---|
| settings | none is needed; every default is as before |
| the count of the day | goes on. The shares start at 0 on the day of the upgrade |
| conversations, pending actions | go on |
| order in production | AgentHost before the orchestrator. An older AgentHost would answer the new refusal with `200` and the number 7 |
| Redis in production | needs persistence of its own; README.md says why, and warns about switching on the append-only file over existing data |

**New refusals that an upgrade can bring:** a caller above half of the daily budget; approvals between two issuers that are both accepted; a
model call of more than 45 seconds. README.md names them.

## Going back

The previous version starts with the new settings present, ignores the counts per caller, and goes on with the shared count.
