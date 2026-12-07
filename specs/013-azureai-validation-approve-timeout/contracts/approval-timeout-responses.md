# Contract: approval endpoints — 504

Both: `application/problem+json`, status `504`, title `Timed out waiting for the workflow orchestrator.` (approve's previous title, "Timed out waiting for execution to finish.", is replaced).

| Endpoint | Detail (normative content) |
|---|---|
| `POST /api/approvals/{id}/approve` | Approval for `{id}` could not be confirmed within the timeout; safe to retry — a decision is only ever applied once. MUST NOT say "recorded"; MUST NOT promise a retry returns the execution outcome. |
| `POST /api/approvals/{id}/reject` | unchanged: rejection for `{id}` could not be confirmed within the timeout; safe to retry — a rejection is only ever applied once. |

A retry after either timeout answers `AlreadyDecided` (200, `OrderActionDecisionOutcome.AlreadyDecided`) if a decision was in fact applied — with `ExecutionOutcome` populated only once execution has finished — or applies the decision normally if the first message never arrived.
