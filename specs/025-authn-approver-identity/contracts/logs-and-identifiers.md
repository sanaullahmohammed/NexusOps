# Contract: identities in logs, metrics and records

FR-016: logs identify callers only by one-way tokens and never contain credential material. The durable
action record holds the full identities for audit.

## Where a caller's identity may appear

| Place | Issuer and subject | Display name | Token |
|---|---|---|---|
| Postgres `OrderActionSagaState` (audit of record) | yes | yes | no |
| Bus messages (internal) | yes, needed for the check | yes | no |
| AgentHost and orchestrator logs | **no** | **no** | `PrincipalLogToken` only |
| Redis session keys | no | no | `SessionOwner` (32 hex) inside the key |
| Metrics (tags and values) | no | no | no: never a tag (cardinality) |
| HTTP responses | no | no | no |
| `NotificationRequested`, and notification-service's log | no | no | no |

A bearer token, a signing key and an `Authorization` header are **never** logged. ASP.NET Core's HTTP
logging stays off. IdentityModel's `ShowPII` stays `false`, so the handler's own failure logs show no
token contents.

## Tokens

| Token | Derivation | Since |
|---|---|---|
| `PrincipalLogToken` | the first 8 hex characters of SHA-256 over UTF-8 `issuer + "\n" + subject` | **new** |
| `SessionLogToken` | unchanged (002/021): a hash of the session identifier | 002 |
| `CallerLogToken` | **changed:** the `PrincipalLogToken` when the request is authenticated, otherwise the address hash, as before | 018 |

The types stay distinct, as in 018, so a query on one kind of token can never match another.

## Log events

| Event | Level | Fields | Status |
|---|---|---|---|
| `chat_guardrail.rejected` | Information | `{Guardrail} {CallerToken}` | **Changed meaning:** for an authenticated caller, `CallerToken` is now the caller's token rather than the address's. The shape is unchanged |
| `approval.refused` | Information | `{Outcome} {CallerToken} {ApprovalReference}` | **New.** Logged by the approval endpoint for `SelfApprovalRefused` and `RequesterUnknown` |
| `session.ended` | Information | `{SessionIdPrefix} {Removed}` | **New.** Logged when the store confirms a deletion. `Removed` says whether a key existed. It is never returned to the caller |
| `session.degraded` | Warning | unchanged | A delete that fails or times out logs it, as today, and the endpoint answers 503 |
| `session.created`, `session.history_loaded`, `session.history_saved` | unchanged | unchanged | Unchanged |

There is deliberately no event for "a caller presented someone else's session identifier". The owner-scoped
key makes that indistinguishable from an unknown identifier (Clarify Q3, FR-011).

## Metrics

No new meter, instrument or tag. `nexusops.chat.guardrail.rejections` keeps its `guardrail` tag.
Authentication failures appear in ASP.NET Core's built-in `aspnetcore.authentication` and
`aspnetcore.authorization` meters, which the default instrumentation collects.
