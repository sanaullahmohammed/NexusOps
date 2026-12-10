# Data Model: Caller Authentication, Approver Identity and Session Ownership

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Research**: [research.md](research.md)

This file covers the shapes that are stored in Postgres and Redis, that travel on the bus, and that are
derived from a caller. The HTTP shapes are in [contracts/http-endpoints.md](contracts/http-endpoints.md),
and the settings are in [contracts/authentication-settings.md](contracts/authentication-settings.md).

## Caller identity

`NexusOps.Contracts.Identity.CallerIdentity`, a `sealed record`. `CallerIdentityFactory` builds it from a
**validated** principal, and from nothing else (research D3).

| Field | Type | Source claim | Notes |
|---|---|---|---|
| `Issuer` | `string` | `iss` | Always present on a validated token |
| `Subject` | `string` | `CallerAuthentication:SubjectClaimType`, default `sub` (`oid` for Entra) | A token without it is refused with the shared 401 (D2) |
| `DisplayName` | `string?` | `CallerAuthentication:NameClaimType`, default `name` (`unique_name` in Development) | Audit readability only. Never compared |

**Identity rule.** Two callers are the same when `Issuer` and `Subject` are both equal (ordinal).
`DisplayName` never takes part.

**Values derived from a caller.** Each is computed once per use, and none is reversible. The digest is
SHA-256 over UTF-8 `Issuer + "\n" + Subject`, written as uppercase hex (`Convert.ToHexString`). There is
one trusted issuer, so the separator cannot be ambiguous.

| Value | Form | Used for |
|---|---|---|
| `SessionOwner` | the first 32 hex characters of the digest | the owner part of the session key (D13) and the limiter partition, `p:{owner}` (D7) |
| `PrincipalLogToken` | the first 8 hex characters of the digest | logs (FR-016): `CallerToken` in `chat_guardrail.rejected` and `approval.refused` |

**Permissions** come from the role claim (`RoleClaimType`) and are never stored:
- chat rights, `ChatRole` (default `NexusOps.Chat`): chatting, and ending one's own session;
- approval rights, `ApproverRole` (default `NexusOps.Approver`): approving and rejecting.

## Order-action record: `OrderActionSagaState` (PostgreSQL)

The table `OrderActionSagaState` gains six columns through the migration `AddRequesterAndDecider`. Every
existing column is unchanged.

| Column | Type | Null | Written |
|---|---|---|---|
| `RequestedByIssuer` | `text` | yes | when the request is created, from `RequestedBy` |
| `RequestedBySubject` | `text` | yes | when the request is created |
| `RequestedByName` | `text` | yes | when the request is created; null when the token carried no name |
| `DecidedByIssuer` | `text` | yes | when an approval or rejection is **applied**, in the same transition as `DecidedAt` |
| `DecidedBySubject` | `text` | yes | as above |
| `DecidedByName` | `text` | yes | as above; null when the token carried no name |

**Invariants.**
- `RequestedByIssuer` and `RequestedBySubject` are both null or both set. Both null means **requester
  unknown**: the row was created before the feature, or from a message in flight at the cut-over
  (FR-010).
- For a decision applied after the deploy, the three `DecidedBy*` fields are set exactly when `DecidedAt`
  is set. A row decided before the deploy keeps its `DecidedAt` and has null `DecidedBy*`, which is
  history and is not backfilled.
- A refused approval (`SelfApprovalRefused`, `RequesterUnknown`) and a faulted decision with no decider
  change **nothing** on the row. `CurrentState` stays `AwaitingApproval`, and `DecidedAt` stays null.

### Decision table, `During(AwaitingApproval)` (research D10)

The conditions are checked top to bottom, and the first match applies.

| Message | Condition | Response | Row afterwards |
|---|---|---|---|
| `ApproveOrderAction` | `DecidedBy` is null | none; the message faults to `_error` | unchanged |
| `ApproveOrderAction` | requester unknown | `RequesterUnknown` | unchanged, still `AwaitingApproval` |
| `ApproveOrderAction` | `DecidedBy` is the requester (issuer + subject) | `SelfApprovalRefused` | unchanged, still `AwaitingApproval` |
| `ApproveOrderAction` | otherwise | the final outcome once execution finishes (unchanged) | `DecidedAt` and `DecidedBy*` set, then `Executing` |
| `RejectOrderAction` | `DecidedBy` is null | none; the message faults to `_error` | unchanged |
| `RejectOrderAction` | otherwise, the requester and requester-unknown rows included | `Rejected` (unchanged) | `DecidedAt`, `DecidedBy*` and `CompletedAt` set, then `Rejected` |

In every other state, `Approve` and `Reject` answer as today. `Executing`, `Completed` and `Rejected`
answer `AlreadyDecided`. `Failed` answers `NotFound` or `AlreadyDecided`, as 006 defined. That holds
whoever asks, the requester included: once a decision exists, who asks no longer matters.

### Decision outcomes: `OrderActionDecisionOutcome`

The values are appended, so the numbers on the bus stay stable:

| Value | Number | New | Meaning |
|---|---|---|---|
| `Approved` | 0 | | Approved and executed. The result carries the execution outcome |
| `Rejected` | 1 | | Rejected |
| `AlreadyDecided` | 2 | | A decision already exists |
| `NotFound` | 3 | | No actionable request has this reference |
| `SelfApprovalRefused` | 4 | yes | The approver is the requester. Still pending |
| `RequesterUnknown` | 5 | yes | No requester is recorded. Reject it, and request it again |

`OrderActionExecutionOutcome` is unchanged.

## Conversation session (Redis)

Everything 021 defined still holds: one list, one JSON message per element, oldest first, capped at
`Session:MaxTurns`, a sliding TTL, saved by one Lua script, every call bounded. Only the key changes.

| | Before (021) | After (025) |
|---|---|---|
| Key | `nexusops:session:v2:{sessionId}` | `nexusops:session:v3:{owner}:{sessionId}` |
| `owner` | none | `SessionOwner` of the caller: 32 hex characters |
| Who can read or write it | anyone who presents `sessionId` | only the caller whose identity hashes to `owner` |

**What the key implies.**
- **A session is identified by `(owner, sessionId)`.** The same `sessionId` under two owners is two
  unrelated sessions. That happens only when a turn ran while the store was unavailable and kept a
  presented identifier (021), and its later save then landed under the presenting caller's own owner
  (FR-013).
- **v2 keys are never read, written or deleted.** They expire within `SlidingExpirationMinutes` (FR-012),
  as 021's legacy hashes did.
- **Ending a session** deletes `nexusops:session:v3:{owner}:{sessionId}` for the caller's own `owner`
  only. A caller cannot name another owner's key (FR-014).

### Store interface (`IConversationStore`, inside AgentHost)

| Member | Before | After |
|---|---|---|
| `GetHistoryAsync` | `(sessionId, ct)` | `(SessionOwner owner, sessionId, ct)` |
| `AppendTurnsAsync` | `(sessionId, turns, options, ct)`, returns `Task<bool>` | `(SessionOwner owner, sessionId, turns, options, ct)`, returns `Task<bool>` |
| `DeleteSessionAsync` | `(sessionId, ct)`, returns `Task`; failures swallowed | `(SessionOwner owner, sessionId, ct)`, returns `Task<bool>`: **true** when the store confirmed the deletion, whether or not a key existed. Bounded and never retried. The endpoint passes `CancellationToken.None`, so a deletion runs off the request token (D14). A cancelled call is still not logged as a fault, as 021's `ACancelledDelete_IsNotLogged` pins |

`ISessionListStore.DeleteAsync` reports whether a key was removed. That feeds the `Removed` field of
`session.ended` and never reaches the HTTP response.

## Messages on the bus

Each message gains one trailing optional `CallerIdentity` field: `RequestedBy` on `RequestOrderRefund`
and `RequestOrderCancellation`, and `DecidedBy` on `ApproveOrderAction` and `RejectOrderAction`.
`NotificationRequested` is unchanged. The shapes and the compatibility rules are in
[contracts/order-action-messages.md](contracts/order-action-messages.md).

## Settings

There are two sections. `Authentication:Schemes:Bearer` is the framework's own, and `CallerAuthentication`
is new with five keys. Both are covered in
[contracts/authentication-settings.md](contracts/authentication-settings.md).
