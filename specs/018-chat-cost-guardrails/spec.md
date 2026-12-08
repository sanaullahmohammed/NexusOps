# Feature Specification: Cost Guardrails for the Chat Endpoint

**Feature Branch**: `018-chat-cost-guardrails`

**Created**: 2026-12-08

**Status**: Implemented (branch `018-chat-cost-guardrails`, pending merge)

**Input**: User description: "Cost guardrails for AgentHost's billed POST /api/chat endpoint, closing ISSUES.md SEC-3 ("No rate limiting or prompt-size cap on a paid model endpoint", high, open): a maximum prompt length rejected before any session or model work, per-caller and global rate limiting, and a configurable daily token ceiling that fails closed. Limits configurable and validated at startup; clear 429 + Retry-After rejections; /health and the approval endpoints unaffected; credential-free unit-testable; no new 5xx when the session store is unavailable."

## Context

The chat endpoint is the system's only path to the paid model provider, and every accepted request is a billed model invocation. It is unauthenticated (authentication is ISSUES.md SEC-1, out of scope here). Today it rejects only empty or whitespace prompts. There is no limit on prompt size, on how often one caller may call it, on how many calls run at once, or on how much the system may spend in a day. A large prompt sent in a loop is therefore a cost-amplification attack with no defence, and a burst of traffic has no backpressure before it reaches the provider's quota.

## Clarifications

### Session 2026-12-08

- Q: Where is the daily token tally kept? → A: Shared in Redis, one tally across all AgentHost instances that survives restarts. While Redis is unreachable, keep serving and count locally: each instance continues from the last shared total it read, enforces the same ceiling, and adds the usage it accrued during the outage to the shared tally once Redis is reachable again.
- Q: How are callers told apart for the per-caller allowance? → A: By the connection's network address, except that a client address supplied by a proxy is honoured when the connection comes from a proxy listed in configuration (none listed by default).
- Q: What unit is the daily budget set in? → A: Model tokens, as reported by the provider (input plus output), with a default of 1,000,000 per day; operators convert a money budget to tokens themselves.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Oversized prompts are refused before they cost anything (Priority: P1)

A caller sends a prompt longer than the configured maximum. The system refuses it immediately with a clear validation error that states the limit. It does not invoke the model, create or extend a conversation session, or write anything to the conversation store, exactly as it already does for an empty prompt.

**Why this priority**: This is the cheapest and most direct defence: one oversized request is the unit of the amplification attack. It also bounds stored conversation history, because every stored user turn is then capped too.

**Independent Test**: Send a prompt exactly at the limit and one character over it, using a fake agent. The first reaches the agent. The second returns a validation error naming the prompt field and the limit, and the fake agent and conversation store record no call. Offline, no credentials.

**Acceptance Scenarios**:

1. **Given** a prompt longer than the configured maximum, **When** it is sent, **Then** the response is a validation error (400) on the prompt field that states the maximum length, and no model invocation, session creation or store write occurs.
2. **Given** a prompt exactly at the configured maximum, **When** it is sent, **Then** it is processed normally.
3. **Given** an empty or whitespace prompt, **When** it is sent, **Then** the existing "prompt is required" validation error is returned, unchanged.
4. **Given** an oversized prompt sent with an existing session identifier, **When** it is rejected, **Then** that session's stored history is unchanged.

---

### User Story 2 - One caller cannot monopolise the paid endpoint (Priority: P1)

A single caller sends chat requests faster than the configured per-caller allowance. Requests within the allowance are served normally. Requests beyond it are refused with "too many requests" and told how long to wait, without invoking the model. Other callers are unaffected.

**Why this priority**: Without a per-caller throttle, one client in a loop can drive unbounded spend even with small prompts. Together with Story 1, this closes the core of SEC-3.

**Independent Test**: With a small configured allowance (e.g. 3 per window) and a fake agent, send 5 requests from one caller and 1 from another. The first caller's first 3 reach the agent and the next 2 are refused with 429 and a wait time; the second caller's request is served. Offline.

**Acceptance Scenarios**:

1. **Given** a caller within the allowance, **When** it sends a request, **Then** the request is served normally.
2. **Given** a caller that has used its allowance for the current window, **When** it sends another request, **Then** the response is 429 with a problem description and a Retry-After value in whole seconds, and the model is not invoked.
3. **Given** caller A has exhausted its allowance, **When** caller B sends a request, **Then** B is served normally.
4. **Given** a refused caller waits for the indicated time, **When** it retries, **Then** the request is served.

---

### User Story 3 - The system's total model usage stays bounded (Priority: P2)

Two system-wide bounds apply across all callers combined: a ceiling on how many chat requests may invoke the model at the same moment, and a daily ceiling on model tokens consumed. When either is reached, further chat requests are refused with "too many requests" and a wait time, and the model is not invoked. When the daily ceiling is reached, the endpoint stays refused until the daily period resets, then resumes on its own.

**Why this priority**: Per-caller limits do not stop many callers, or one caller presenting many identities, from exceeding the provider quota or the budget. The daily ceiling is the backstop that fails closed when everything else is bypassed. It ranks P2 because Stories 1 and 2 already remove the cheapest attack.

**Independent Test**: With a fake agent that reports a fixed token usage per call, set the daily ceiling to just over two calls' worth. The first calls are served, and once recorded usage reaches the ceiling the next call is refused with 429 and a Retry-After pointing at the reset. Advancing a controllable clock past the reset lets calls through again. For concurrency, hold the fake agent open on N calls (N = the configured ceiling) and check that call N+1 is refused immediately. Offline.

**Acceptance Scenarios**:

1. **Given** the configured number of chat requests are already invoking the model, **When** another chat request arrives, **Then** it is refused with 429 and a short Retry-After, without waiting indefinitely.
2. **Given** recorded token usage for the current day has reached the daily ceiling, **When** any caller sends a chat request, **Then** it is refused with 429, a problem description saying the daily budget is exhausted, and a Retry-After that points at the next reset, and the model is not invoked.
3. **Given** the daily ceiling was reached, **When** the daily period resets, **Then** chat requests are served again without a restart.
4. **Given** usage is below the ceiling, **When** a request's own usage pushes the total over it, **Then** that request completes normally, and every later request that day is refused.

---

### User Story 4 - Operators can tune and observe the guardrails (Priority: P3)

An operator sets each limit in configuration, and the service refuses to start if any limit is invalid, naming the offending setting. When a guardrail refuses a request, the operator can see which guardrail fired and how much of the daily budget has been used, without the logs ever containing prompt text.

**Why this priority**: Limits that cannot be tuned get disabled or ignored, and limits that fire invisibly look like outages. It ranks below the guardrails themselves.

**Independent Test**: Start the service with each limit set to zero or a negative value and check that startup fails naming that setting. Trigger each guardrail and check that a log entry and a metric identify which one fired, with no prompt text. Offline.

**Acceptance Scenarios**:

1. **Given** any guardrail setting is zero, negative, or otherwise invalid, **When** the service starts, **Then** startup fails and names every invalid setting.
2. **Given** no guardrail settings are configured, **When** the service starts, **Then** it starts with documented defaults.
3. **Given** a guardrail refuses a request, **When** the operator inspects logs and metrics, **Then** they identify the guardrail (prompt length, per-caller, concurrency, or daily budget), and neither contains the prompt text or a raw caller address.
4. **Given** chat requests are being served, **When** the operator inspects metrics, **Then** the tokens consumed in the current daily period are visible.

---

### Edge Cases

- **Prompt length measurement**: length is counted in characters of the prompt as received, after the same whitespace check used today. A prompt that is all whitespace stays the "required" error, not a length error.
- **Rejected requests and the per-caller allowance**: every request to the chat endpoint counts against the caller's allowance, including ones later rejected for length or emptiness, because the allowance is checked first. A malformed-request flood is throttled as well.
- **Agent failure**: a request that invokes the model and fails still counts against the allowance. It is charged a size-based estimate of its input, because a failed provider call can still be billed and the error carries no usage report.
- **Missing usage data**: if a model response carries no token usage, the request is charged an estimate derived from the size of the text sent and received, never zero, so the daily ceiling cannot be bypassed by responses that omit usage.
- **Overshoot**: the daily ceiling is checked before a request invokes the model, and actual usage is known only afterwards. Requests already in flight when the ceiling is crossed complete, so the day's total can exceed the ceiling by at most the in-flight requests' usage. This is bounded by the concurrency ceiling.
- **Redis unavailable**: the existing stateless session degradation applies unchanged, and no guardrail produces a 5xx. The daily ceiling stays enforced: the instance counts locally from the last shared total it read, and adds the usage accrued meanwhile to the shared tally once Redis is reachable again. During an outage, instances do not see each other's new usage, so the combined total can exceed the ceiling by up to the other instances' outage-time usage.
- **Redis unavailable at startup**: an instance that has never read the shared tally counts locally from zero until Redis is reachable, then adds its accrued usage to the shared tally.
- **Daily reset during a Redis outage**: the local count follows the same UTC midnight reset. Usage accrued before midnight is not carried into the new day's shared tally.
- **Caller disconnects mid-request**: usage already reported by the provider is still recorded. A request cancelled while invoking the model is charged a size-based estimate of its input, as a failed one is. The provider may bill a call that is cut off mid-flight, and leaving it uncharged would let a client spend past the daily ceiling by disconnecting. A cancelled request does not refund its allowance.
- **Forwarded address from an untrusted sender**: ignored. The connection's own address is used, so a caller cannot get a fresh allowance by sending a different forwarded address on each request.
- **Clock and reset**: the daily period resets at midnight UTC. Retry-After for a budget refusal is the whole number of seconds until that reset, rounded up and never zero.
- **Health and approvals**: `/health`, `/alive`, and the approval endpoints are not subject to any guardrail in this feature.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The chat endpoint MUST reject a prompt whose length exceeds a configured maximum with a 400 validation problem on the `prompt` field that states the maximum. It MUST do so before resolving or minting a session, invoking the model, or writing to the conversation store.
- **FR-002**: The existing empty/whitespace prompt rejection MUST be unchanged in status, field and message.
- **FR-003**: The chat endpoint MUST enforce a per-caller request allowance over a configured time window. A request beyond it MUST be refused with 429, a problem description, and a `Retry-After` header in whole seconds, without invoking the model.
- **FR-004**: Callers MUST be distinguished by the network address of the connection. When the connection comes from a proxy listed in configuration, the client address that proxy forwards MUST be used instead. A forwarded address from any other sender MUST be ignored, so a caller cannot choose its own identity. No proxies are trusted by default. One caller's exhaustion MUST NOT affect another's allowance.
- **FR-005**: The chat endpoint MUST enforce a system-wide ceiling on concurrent chat requests. A request arriving while the ceiling is reached MUST be refused promptly with 429 and a `Retry-After` header, not queued indefinitely.
- **FR-006**: The system MUST track model tokens consumed by chat requests in the current daily period (midnight to midnight UTC) in a single tally shared by every AgentHost instance and kept in Redis, so it survives restarts. It MUST use provider-reported usage when present and a non-zero size-based estimate when not.
- **FR-007**: When tracked usage for the current period has reached a configured daily token ceiling, the chat endpoint MUST refuse every request with 429, a problem description stating the daily budget is exhausted, and a `Retry-After` header equal to the seconds until the next reset (rounded up, minimum 1). It MUST NOT invoke the model.
- **FR-008**: Daily usage tracking MUST resume serving automatically when the period resets, without a restart.
- **FR-009**: Every guardrail limit MUST be configurable and validated at startup. A zero, negative or otherwise invalid value, including a trusted-proxy entry that is not a valid address or network range, MUST prevent startup, and the failure MUST name every invalid setting.
- **FR-010**: Every guardrail MUST have a documented default, so the service starts protected with no guardrail configuration present.
- **FR-011**: Each refusal by a guardrail MUST be logged and counted in metrics, identifying which guardrail fired. Logs MUST NOT contain prompt text, and MUST NOT contain the raw caller address (a non-reversible token is acceptable).
- **FR-012**: Tokens consumed in the current daily period MUST be observable as a metric.
- **FR-013**: The guardrails MUST NOT apply to `/health`, `/alive`, or the approval endpoints, and MUST NOT change their behaviour.
- **FR-014**: No guardrail may introduce a 5xx when Redis is unavailable. While Redis is unreachable, an instance MUST keep enforcing the daily ceiling against the last shared total it read plus the usage it accrued locally since. When Redis is reachable again, it MUST add that locally accrued usage to the shared tally. Per-caller and concurrency limits MUST NOT depend on Redis.
- **FR-015**: A request within every limit MUST behave exactly as today: same response shape, session semantics and error handling.
- **FR-016**: The endpoint's API description MUST document the 400 length error and the 429 refusals.
- **FR-017**: All guardrail behaviour MUST be verifiable by automated tests that need no model credentials, network access to the provider, or a running Redis.
- **FR-018**: README, CLAUDE.md (Configuration) and ISSUES.md MUST describe the guardrails and their settings. SEC-3 is marked fixed once this feature merges, in the same way SEC-5 and REL-9 were.

### Key Entities

- **Guardrail settings**: the configured limits (maximum prompt length, per-caller allowance and window, concurrency ceiling, daily token ceiling), each with a default and startup validation.
- **Caller**: the party a per-caller allowance belongs to, identified by connection network address, or by the forwarded client address when the connection comes from a trusted proxy. Never logged raw.
- **Daily usage tally**: tokens consumed in the current UTC day, shared by all instances in Redis and keyed by that day, so it resets at midnight UTC. Each instance also holds a local view: the last shared total it read plus usage not yet added to the shared tally. That local view decides whether the budget is exhausted while Redis is unreachable.
- **Guardrail refusal**: a refused request, carrying the guardrail that fired, a 429 or 400 status, a problem description and, for 429, a Retry-After.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: 100% of prompts over the configured maximum are refused with zero model invocations and zero conversation-store writes.
- **SC-002**: For any single caller, the number of requests reaching the model within one window never exceeds the configured allowance.
- **SC-003**: Concurrent chat requests being processed (and so concurrent model invocations) never exceed the configured ceiling, and a request over the ceiling is answered within 1 second.
- **SC-004**: Once the daily ceiling is reached, zero further model invocations occur until the next UTC midnight, and service resumes on its own afterwards.
- **SC-005**: Every 429 carries a Retry-After value, and a caller that honours it is served on retry, unless a different limit has since been reached.
- **SC-006**: Every invalid guardrail setting prevents startup with a message naming it, and a service with no guardrail settings starts with the defaults.
- **SC-007**: The existing automated test suite passes unchanged, and requests within all limits see no change in response or behaviour.
- **SC-008**: Every guardrail behaviour above is demonstrated by automated tests that run without credentials or external services.

## Assumptions

- **Caller identity is the connection's network address**, because the endpoint has no authentication (SEC-1). A forwarded client address is honoured only from proxies listed in configuration (Clarifications, 2026-12-08). This lets a future front end (`NexusOps.Server`) or ingress sit in front of AgentHost without merging every user into one allowance, while an unlisted caller still cannot spoof its address. With no proxies listed, callers behind an unlisted proxy share its allowance; the documentation will say how to list one. The session identifier is not used as the caller identity, because callers choose it freely and can mint a new one per request.
- **The daily ceiling is measured in tokens, not money or requests** (Clarifications, 2026-12-08). A request's tokens are its input plus output tokens as the provider reports them, including any tool-calling round trips within that request. Money would need a hand-maintained price table that is wrong whenever prices or the model change. A request count would bound cost only loosely, since one long prompt or history costs far more than a short one. Operators convert their money budget to tokens.
- **The daily tally is shared in Redis** (Clarifications, 2026-12-08), the same Redis that already backs sessions. A restart does not reset it, and multiple instances share one budget. Redis outages are handled by local counting (FR-014) rather than by failing closed or open, which keeps the endpoint's existing guarantee that a Redis outage never errors a chat request. The accepted cost: during an outage, instances don't share new usage with each other.
- **Per-caller allowances and the concurrency ceiling are per instance**, held in memory. They protect each instance from bursts. With several instances, the effective per-caller and concurrency limits multiply by the instance count. Only the daily budget is shared.
- **Defaults**, all overridable:
  - maximum prompt length: 4,000 characters;
  - per-caller allowance: 10 requests per 60-second window;
  - concurrency ceiling: 10 concurrent chat requests;
  - daily token ceiling: 1,000,000 tokens.

  These are sized for a demo or single-team deployment, not production traffic.
- **429 for all throttling**, including the global and budget refusals. The caller sees a uniform "slow down / come back later" signal, and the problem description says which limit applied. 400 stays reserved for the malformed prompt.
- **Order of checks**: per-caller allowance, then concurrency, then daily budget, then prompt validation, then the existing session and model flow. This order means even malformed floods are throttled. Prompt validation still happens before any session or model work.
- **Out of scope**:
  - authentication and per-user quotas (SEC-1, SEC-2);
  - limiting the approval endpoints;
  - provider-side quota configuration;
  - per-session limits.
