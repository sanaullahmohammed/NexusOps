# Contract: `POST /api/chat` guardrail responses

The success response (200 `ChatResponse`), the empty-prompt 400, and the agent-failure 500 are **unchanged**. The responses below are new. Every 429 is an RFC 9457 ProblemDetails body (`application/problem+json`) with a `Retry-After` header in whole seconds, never below 1.

Checks run in this order. The first failure wins.

| # | Guardrail | Status | `title` | `detail` (template) | `Retry-After` |
|---|---|---|---|---|---|
| 1 | Per-caller allowance | 429 | `Too many chat requests.` | `This caller has used its {PerCallerPermitLimit} requests for the current {PerCallerWindowSeconds}-second window. Retry after the interval in the Retry-After header.` | seconds until the window frees a permit (from the limiter) |
| 2 | Concurrency ceiling | 429 | `The agent is busy.` | `The maximum number of chat requests is already being processed. Retry shortly.` | `1` |
| 3 | Daily token budget | 429 | `Daily model budget exhausted.` | `The daily model token budget is used up. Chat requests resume at 00:00 UTC.` | seconds until the next 00:00 UTC, rounded up |
| 4 | Prompt length | 400 | (validation problem) | `errors.prompt: ["The prompt must be at most {MaxPromptLength} characters long."]` | none |

Notes:
- Check 4 runs after the existing empty/whitespace check, so a whitespace-only prompt still gets `"A prompt is required and must not be empty or whitespace."`.
- A request refused at any step invokes no model, mints or resolves no session, and writes nothing to the conversation store.
- Refusals never include the prompt text or the caller address.
- `/health`, `/alive`, `/api/approvals/{id}/approve` and `/api/approvals/{id}/reject` are not subject to any of these checks.
- OpenAPI: the chat endpoint declares `ProducesProblem(429)` alongside its existing 200, 400 and 500.
