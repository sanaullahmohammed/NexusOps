# Contract: HTTP endpoints

Every response not listed here is unchanged (FR-017).

## Common to every protected endpoint

| Condition | Status | Headers | Body |
|---|---|---|---|
| no credential, or a malformed, unsigned, expired or wrongly signed one, a wrong issuer or audience, or no subject claim | `401` | `WWW-Authenticate: Bearer`, exactly, with no `error` or `error_description` | empty |
| a valid credential without the endpoint's role | `403` | none added | empty |

- All the `401` cases are **identical**, so a caller cannot learn why a credential failed (FR-002). The
  credential is never echoed.
- Both refusals happen in middleware, before the per-caller limiter, any endpoint filter, the conversation
  store, the model and the bus (FR-001, FR-005; research D6).

| Endpoint | Policy | Chat guardrails (018) |
|---|---|---|
| `POST /api/chat` | `chat` | yes |
| `DELETE /api/chat/sessions/{sessionId}` | `chat` | **no** (D14) |
| `POST /api/approvals/{id}/approve` | `approver` | no (unchanged) |
| `POST /api/approvals/{id}/reject` | `approver` | no (unchanged) |
| `GET /health`, `GET /alive` (Development), `/openapi/v1.json` and `/scalar` (Development) | **anonymous** | no (unchanged, FR-003) |

## `POST /api/chat`

The request and response shapes are unchanged. Once authenticated, the caller's identity decides two
things:
- **which session a `sessionId` names.** A session started by someone else reads as missing, so a new
  `sessionId` is minted and returned, with no history (FR-011).
- **the per-caller allowance**, which is per identity rather than per address (FR-015).

| Status | When |
|---|---|
| `200` | as today |
| `400` | as today: a blank or over-long prompt |
| `401`, `403` | above |
| `429` | as today: the per-caller allowance, the concurrency ceiling or the daily budget |
| `500` | as today: an agent failure, with `sessionId` and 021's detail text |

## `DELETE /api/chat/sessions/{sessionId}` (new)

This ends the caller's own session (FR-014). There is no request body.

| Status | When | Body |
|---|---|---|
| `204` | The store confirmed the deletion. That includes an identifier that never existed, has expired, or belongs to another caller: all three get the same answer, and only the caller's own session is ever deleted | empty |
| `400` | `sessionId` is not a canonical hyphenated GUID, the same rule as chat. The store is not touched | ValidationProblem, `errors.sessionId` |
| `401`, `403` | above | empty |
| `503` | The store failed or timed out, so the deletion is unconfirmed | ProblemDetails, see below |

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.6.4",
  "title": "The session could not be confirmed as ended.",
  "status": 503,
  "detail": "The conversation store did not confirm the deletion in time. Retrying is safe: ending a session is idempotent."
}
```

Repeating a request gives the same result: `204` while the store is healthy (FR-014). A turn that was
already in flight may save its own messages after the deletion, which recreates the session for the same
owner with only that turn (spec Edge Cases).

## `POST /api/approvals/{id}/approve`

The decider is the authenticated caller. Nothing in the body, the query or the prompt can change that.

| Status | Outcome | Body |
|---|---|---|
| `200` | `Approved` (with `executionOutcome`), `AlreadyDecided`, `NotFound` | `OrderActionDecisionResult`, unchanged |
| `401`, `403` | above, the latter without approval rights | empty |
| **`403`** | `SelfApprovalRefused`: the caller requested this action. **It stays pending** | ProblemDetails, see below |
| **`409`** | `RequesterUnknown`: the action predates recorded requesters | ProblemDetails, see below |
| `504` | orchestrator timeout: unchanged wording, safe to retry | ProblemDetails (013) |

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "An approver may not approve their own request.",
  "status": 403,
  "detail": "This action was requested by the same caller. Another approver must decide it; it is still pending.",
  "outcome": "SelfApprovalRefused",
  "approvalReference": "3f0c…"
}
```

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "This action has no recorded requester.",
  "status": 409,
  "detail": "It was requested before requesters were recorded, so separation of duties cannot be checked. Reject it, and request it again.",
  "outcome": "RequesterUnknown",
  "approvalReference": "3f0c…"
}
```

**How a client tells the two 403s apart.** The role refusal has an empty body. The self-approval refusal
has a ProblemDetails body whose `outcome` is `SelfApprovalRefused`. A requester retrying their own
approval is refused again every time: a refusal applies nothing (FR-009).

## `POST /api/approvals/{id}/reject`

The decider is the authenticated caller. The requester may reject their own action, and an action with no
recorded requester can be rejected (FR-008, FR-010).

| Status | Outcome | Body |
|---|---|---|
| `200` | `Rejected`, `AlreadyDecided`, `NotFound` | `OrderActionDecisionResult`, unchanged |
| `401`, `403` | above | empty |
| `504` | unchanged | ProblemDetails (013) |

A rejection never produces `SelfApprovalRefused` or `RequesterUnknown`.

## OpenAPI

- The chat endpoint's description gains one sentence on authentication.
- The endpoints declare `401` and `403` through `.ProducesProblem`, or `Produces(401)` for an empty
  body, and the approve endpoint also declares `409`.
- No security-scheme document transformer is added in this feature.
