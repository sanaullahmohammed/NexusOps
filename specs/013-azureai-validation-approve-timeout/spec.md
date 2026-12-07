# Feature Specification: Fail-Fast Azure AI Configuration and Honest Approval Timeout

**Feature Branch**: `013-azureai-validation-approve-timeout`

**Created**: 2026-12-07

**Status**: Draft

**Input**: User description: "Fail fast on misconfigured Azure AI settings, and stop the approval timeout from claiming an unconfirmed approval was recorded (GitHub issues #109, #111, #123; entry-point halves of #115, #117)."

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Misconfigured agent service refuses to start (Priority: P1)

An operator or developer launches the system without valid Azure AI settings — a setting is missing, is still the tracked placeholder text (e.g. `<your-endpoint>`), or the endpoint is not a real web address. Today the agent service starts, reports itself Healthy, and every chat request later fails as an opaque generic server error. Instead, the agent service must refuse to start and say, in one message, exactly which settings are wrong.

**Why this priority**: This is the core defect (#111, #123). A service that reports Healthy while unable to serve its only purpose misleads operators and wastes debugging time; it is also the most common first-run failure, because the tracked development settings ship placeholders.

**Independent Test**: Start the agent service with (a) no Azure AI settings, (b) the shipped placeholder values, (c) a non-URL endpoint, and (d) a valid set of settings. Cases (a)–(c) must exit at startup naming every offending setting; (d) must start normally. Fully testable offline with fake values — no real credentials.

**Acceptance Scenarios**:

1. **Given** no Azure AI settings are configured, **When** the agent service starts, **Then** startup fails and the message names all three settings (endpoint, deployment name, API key).
2. **Given** a setting's value is placeholder text of the form `<…>`, **When** the agent service starts, **Then** that setting is treated as missing and named in the startup failure.
3. **Given** the endpoint is not an absolute http or https address, **When** the agent service starts, **Then** startup fails naming the endpoint setting.
4. **Given** two or more settings are invalid at once, **When** the agent service starts, **Then** a single failure names every invalid setting, not just the first.
5. **Given** the API key is absent from normal configuration but supplied through the established `AZURE_AI_FOUNDRY_API_KEY` environment variable, **When** the agent service starts, **Then** it starts normally (existing fallback preserved).
6. **Given** the API key is placeholder text and the fallback variable is unset, **When** the agent service starts, **Then** startup fails naming the API key setting.
7. **Given** all three settings are valid, **When** the agent service starts, **Then** it starts and behaves exactly as before.

---

### User Story 2 - Approval timeout does not claim a recorded approval (Priority: P1)

An operator approves a pending refund or cancellation and the request times out. Today the response says the approval "was recorded", which is false when the workflow orchestrator is down, restarting, or backlogged: the approval message can expire unread and the request remains awaiting approval. The response must instead say the outcome could not be confirmed and that retrying is safe.

**Why this priority**: An incorrect "recorded" claim can lead an operator to believe a refund or cancellation is in flight when nothing happened, or to avoid a retry that is entirely safe. It is a correctness-of-information defect on a money-affecting path (#109).

**Independent Test**: Simulate a request timeout on the approve endpoint and on the reject endpoint using a fake request client; assert both return a 504 whose text says the outcome could not be confirmed and that retrying is safe, and that approve's text no longer says the approval "was recorded". Offline, no broker.

**Acceptance Scenarios**:

1. **Given** the approve request times out, **When** the endpoint responds, **Then** it returns 504 with wording that the approval could not be confirmed, that it is safe to retry because a decision applies at most once, and that does not assert the approval was recorded or promise that a retry returns the execution outcome.
2. **Given** the reject request times out, **When** the endpoint responds, **Then** it returns 504 with its existing "could not be confirmed / safe to retry" wording (pinned by a test so it cannot regress).
3. **Given** an approval was already decided, **When** the operator retries after a timeout, **Then** the existing already-decided response is returned (behaviour unchanged).

---

### User Story 3 - Every setup instruction prescribes all three settings (Priority: P2)

A new developer follows any setup entry point — the project guide's run/configuration/CI sections, the README, or the evaluation runner's "skipped" banner — and is told to set all three Azure AI settings (endpoint, deployment name, API key), including the environment-variable forms, and that the service now refuses to start without them. No surface may suggest that endpoint or deployment name can be left to the tracked placeholders, or claim the tracked settings file contains an API key.

**Why this priority**: Without this, the new fail-fast behaviour would trip first-time users following incomplete instructions (#117). It is documentation/text only, so it ranks below the behaviour fixes.

**Independent Test**: Read each named surface and confirm it lists all three settings with env-var forms, and contains no false claim about placeholder keys.

**Acceptance Scenarios**:

1. **Given** the project guide's "Running the Application", "Configuration" and "Azure AI credentials in CI" sections, **When** read, **Then** each prescribes all three settings accurately and none claims the tracked development settings contain a placeholder API key.
2. **Given** the evaluation runner finds no reachable agent service, **When** it prints its SKIPPED banner, **Then** the setup steps name all three settings.
3. **Given** the README's setup section, **When** read, **Then** it lists all three settings, the `AzureAI__Endpoint` / `AzureAI__DeploymentName` / `AzureAI__ApiKey` environment-variable forms, and the fail-fast behaviour.

---

### Edge Cases

- A setting that is whitespace-only is treated as missing.
- A padded Endpoint is accepted only if `System.Uri` accepts it as given (ASCII padding); otherwise (e.g. Unicode whitespace such as NBSP) it is rejected at startup, so startup validation and client construction always agree. A padded DeploymentName or ApiKey passes through unchanged, as before.
- Placeholder detection applies to all three settings; a value merely containing angle brackets in the middle of a real value is not the placeholder form (the placeholder form is a value wrapped in `<` and `>`).
- An endpoint using a non-web scheme (e.g. `ftp://`, `file://`) or a relative address is rejected.
- Credentials supplied only via the standard double-underscore environment form (`AzureAI__ApiKey`) count as configured.
- Validation messages must never echo the API key value.
- Approve timing out because the execution step is slow (decision was in fact made) uses the same "could not be confirmed" wording. A retry then answers AlreadyDecided; that answer carries the execution outcome only once execution has finished (completed or failed) and carries none while the action is still executing. Neither the timeout wording nor any requirement promises that a retry returns the outcome.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The agent service MUST validate its Azure AI settings (endpoint, deployment name, API key) at startup and MUST refuse to start when any is invalid.
- **FR-002**: A startup failure MUST name every invalid setting in a single message, and MUST NOT include the API key's value.
- **FR-003**: A value that is empty, whitespace-only, or placeholder text of the form `<…>` MUST be treated as missing, for all three settings.
- **FR-004**: The endpoint MUST be an absolute http or https address; anything else MUST be rejected.
- **FR-005**: The existing `AZURE_AI_FOUNDRY_API_KEY` environment-variable fallback for the API key MUST be preserved and applied before validation. No new fallback variable names MAY be introduced for endpoint or deployment name; the standard `AzureAI__*` environment binding is the supported route.
- **FR-006**: Validation MUST have a single source of truth: the now-redundant per-setting guards inside the Azure client construction MUST be removed.
- **FR-007**: A timeout on the approve endpoint MUST respond 504 with wording that the outcome could not be confirmed and that retrying is safe because a decision applies at most once, and MUST NOT state or imply the approval was recorded, nor that a retry will return the execution outcome (if the first approval was applied, a retry answers AlreadyDecided, carrying the outcome only once execution has finished; if it expired unread, a retry applies the decision normally).
- **FR-008**: The approve endpoint's timeout wording MUST parallel the reject endpoint's, and the misleading in-code comment explaining the approve timeout MUST be corrected to state the true reason (the request may have expired unread, leaving the request awaiting approval).
- **FR-009**: The project guide's "Running the Application", "Configuration" and "Azure AI credentials in CI" sections, the evaluation runner's SKIPPED banner, and the README setup section MUST each prescribe all three settings, and the README MUST also mention the fail-fast behaviour and the `AzureAI__*` environment-variable forms.
- **FR-010**: The project guide MUST no longer claim the tracked development settings file contains a placeholder API key.
- **FR-011**: New automated tests MUST run offline with no Azure credentials, covering: each validation rule, multi-error reporting, the API-key fallback, that startup validation is actually wired (a host built with the agent service registration refuses to start with invalid settings), and both approval endpoints' 504 responses.
- **FR-012**: No behaviour change beyond the above: valid configurations, chat, session, and approval success/already-decided paths MUST behave exactly as before.
- **FR-013**: The existing statements in the project guide (line 68), `ROADMAP.md` (line 67) and the integration-test fixture (line 21) that the agent service "fails its own `ValidateOnStart()`" without credentials MUST be verified true after this feature and MUST NOT be rewritten.

### Key Entities

- **Azure AI settings**: endpoint (absolute http/https address), deployment name, API key (with environment fallback); each has a valid/missing/placeholder/malformed state.
- **Approval decision request**: a pending refund/cancellation reference; a decision applies at most once, later attempts answer already-decided.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: With any of the three settings missing, placeholder, or (for endpoint) malformed, 100% of agent-service launches fail before accepting any request, and the failure message names 100% of the offending settings.
- **SC-002**: A launch with valid settings starts and serves exactly as before (no regression in existing tests).
- **SC-003**: Zero instances of the approve timeout response asserting the approval was recorded; both approve and reject timeout responses state the outcome is unconfirmed and retry is safe.
- **SC-004**: A first-time developer following any one setup surface supplies all three settings and reaches a working agent service without consulting another source (every named surface lists all three).
- **SC-005**: All new tests pass in CI with no Azure credentials and without starting the real service host from a network-dependent state.

## Assumptions

- The placeholder form is a value that, after trimming, begins with `<` and ends with `>`.
- The API-key fallback variable is applied before validation, so a placeholder key plus a valid fallback variable passes.
- Observable side effect, accepted: running the full local topology without configured Azure AI settings now shows the agent service failing at startup with a clear message, rather than running Healthy and returning a generic error on every chat request.
- The integration-test suite is unaffected: it removes the agent service from the topology before boot.
- Issue #115's code half is satisfied by *not* adding new fallback names (standard binding already works); #117's remaining halves outside the listed surfaces and `ISSUES.md` are out of scope.
- Out of scope: `ISSUES.md`, saga/orchestrator code, constitution changes, and resolving open Constitution Tension 4.
