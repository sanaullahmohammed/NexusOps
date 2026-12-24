# NexusOps — Issues & Enhancements

A self-audit of known defects, gaps, and proposed improvements. Recorded so they are explicit and
ranked rather than discovered later.

**Audited against, by pass:** - **First pass:** `424edfc` (2026-09-04) · audit date 2026-09-09 -
**Second pass** ([SEC-5](#sec-5), [REL-7](#rel-7), [REL-8](#rel-8), [QUA-7](#qua-7), added in #90):
written against `afc1541` (#89), the master tip after #88's SEC-4 fix - **Third pass** (corrections
to the second pass, plus [REL-9](#rel-9)): `87ab634` (2026-12-07) - **Fourth pass**
([REL-10](#rel-10), [QUA-8](#qua-8), from #155's live verification): `0735100` (2026-12-08) -
**Fifth pass** ([SEC-6](#sec-6), [SEC-7](#sec-7), [QUA-9](#qua-9), [QUA-10](#qua-10), left out by
feature 025's #164): `6e22ddd` (2026-12-10) - **Sixth pass** ([SEC-8](#sec-8), [SEC-9](#sec-9),
[REL-11](#rel-11), left out by feature 028's #166): `93c0710` (2026-12-10) - **Seventh pass**
([REL-12](#rel-12), from feature 030's #177): `04ddef8` (2026-12-23) - **Acceptance pass** (fifteen
entries accepted, [QUA-11](#qua-11) added): `b6571b7` (2026-12-23) - **Eighth pass**
([QUA-12](#qua-12) added; feature 032's #179 closes the last four open entries): `2868046` (2026-12-23) - **Ninth pass**
([REL-13](#rel-13), [QUA-13](#qua-13), from unticked tasks in old specs): `036c0bf` (2026-12-23) - **Tenth pass**
([SEC-10](#sec-10), [REL-14](#rel-14), [REL-15](#rel-15), from unticked checklist questions in old
specs): `fea3b76` (2026-12-23) - **Eleventh pass**
([QUA-14](#qua-14) added; feature 037's #185 closes four entries, and [QUA-2](#qua-2) in part): `890bdd1` (2026-12-24) - **Twelfth pass**
([QUA-15](#qua-15) added; feature 039's #187 closes four entries): `d0310bd` (2026-12-24) - **Thirteenth pass**
(feature 041's #189 closes three entries): `0817813` (2026-12-24) - **Fourteenth pass**
(feature 043's #190 closes five entries): `74e0949` (2026-12-24)

**Verification at first-pass audit time:** `dotnet build` clean · unit tests 174/174 · integration
tests 4/4 · live evaluation 24/24 (100%) against the full Aspire stack on `gpt-5.4-nano`. Not
re-run for the second or third pass; the third pass re-read the cited code at `87ab634` and built
`NexusOps.WorkflowOrchestrator` after its comment-only edits. The fourth pass's two entries come from
#155's live verification run (unit tests 249/249 at that merge), not from a re-audit. The fifth
pass's four come from feature 025's design spike and its second `/speckit-analyze`, each re-read
against the code at `6e22ddd` (unit tests 418/418 at that merge); that is not a re-audit either. The
sixth pass's three come from feature 028's design spike and implementation, read against the code at
`93c0710` (unit tests 530/530 and integration tests 26/26 at that merge). The seventh pass's one new
entry comes from feature 030's design and live drill, read against the code at `04ddef8` (unit tests
635/635 and integration tests 30/30 at that merge). The acceptance pass checked, at `b6571b7`, the
facts its reasons rest on, and nothing else. The eighth pass's one new entry comes from feature 032's
operations checklist, read against the code at `2868046` (unit tests 863/863 and integration tests 35/35 on
that content, before the merge). The ninth pass's two entries come from tasks left unticked in features 001
and 006, read against the code at `036c0bf`; nothing was run for them. The tenth pass's three come from the
checklist questions left unticked in eight specs, read against the code at `fea3b76`. REL-14 was reproduced
on a separate RabbitMQ container; the other two were not run. The eleventh pass's one new entry was found by the agent itself in
feature 037's live evaluation, and checked against the seed data at `890bdd1` (unit tests 1278/1278 and integration tests 35/35 on
that content, before the merge). The twelfth pass's one new entry is a test that failed once during feature 039 (unit tests 1303/1303,
and integration tests 34/35 and then 35/35, on the content of `d0310bd`, before the merge). The thirteenth pass adds no entry (unit tests
1397/1397 and integration tests 41/41 on the content of `0817813`, before the merge). Nor does the fourteenth (unit tests 1540/1540 and
integration tests 43/43 on the content of `74e0949`, before the merge).

Each finding cites `file:line` against the tree of the pass that last revised it: `424edfc` unless
the entry says otherwise, and `87ab634` for entries the third pass rewrote (SEC-4's note, SEC-5,
REL-6 to REL-9, QUA-7, ACC-1), `0735100` for the fourth pass's two additions, `6e22ddd` for the
fifth pass's four, `93c0710` for the sixth pass's three, `04ddef8` for the seventh pass's one,
`2868046` for the eighth pass's one, `036c0bf` for the ninth pass's two, `fea3b76` for the tenth pass's three, `890bdd1` for the eleventh pass's one, and `d0310bd` for the twelfth pass's one. Entries not revised since
the first pass were not re-verified in the third. Line numbers drift; the named symbols do not. SEC-5 in particular **cannot be reproduced at `424edfc`**,
whose tracked `appsettings.Development.json` still held a real endpoint and deployment name; it is
true only after #88.

## How to read this

| Field | Meaning |
|---|---|
| **Severity** | `high` — blocks any real deployment · `medium` — correctness or reliability gap · `low` — quality, cost, or ergonomics |
| **Status** | `open` — unaddressed · `accepted` — known and deliberately not fixed, with a reason · `fixed-in-#NN` — closed by that PR |

> Closed entries are referenced by PR number rather than commit SHA: every merge in this
> repository's history is PR-numbered, and a squash-merge dangles the pre-merge SHA while the PR
> number survives.

This is a **findings register, not a feature spec.** These are independent items to be picked off or
consciously deferred, not one unit of work. When an item graduates to implementation it earns its
own `specs/0NN-<name>/` under the normal spec-kit workflow — which is what keeps that convention
meaningful for the work it actually governs.

**Scope note.** NexusOps is a proof-of-concept. Several items below are inherent to that scope and
are listed as `accepted` with the reasoning, not as defects. The distinction between *scoped* and
*incomplete* is maintained deliberately throughout. Since the acceptance pass, `accepted` also covers
real gaps that a demo can live with; each says why, and when to reopen it.

---

## Summary

| ID | Severity | Status | Title |
|---|---|---|---|
| [SEC-1](#sec-1) | high | **fixed-in-#164** | Nothing was authenticated, and the approval gate recorded no decider |
| [SEC-2](#sec-2) | high | **fixed-in-#164** | Session identifiers were unauthenticated, unrevocable bearer tokens |
| [SEC-3](#sec-3) | high | **fixed-in-#155** | The paid model endpoint had no rate limiting or prompt-size cap |
| [SEC-4](#sec-4) | low | **fixed-in-#88** | Tracked `appsettings.Development.json` had drifted from its documented placeholder shape |
| [SEC-5](#sec-5) | medium | **fixed-in-#150** | AzureAI configuration was never validated at startup; the lazy guards missed the placeholders |
| [SEC-6](#sec-6) | high | **fixed-in-#166** | Anything that could publish to the bus could forge a requester or a decider |
| [SEC-7](#sec-7) | low | **fixed-in-#190** | One identity could spend the whole shared daily token budget |
| [SEC-8](#sec-8) | medium | accepted | The domain services' HTTP reads are anonymous inside the network |
| [SEC-9](#sec-9) | medium | accepted | The broker is reachable from the whole network, over plain AMQP |
| [SEC-10](#sec-10) | low | **fixed-in-#190** | Changing the identity provider let people approve their own requests, and no document described the change |
| [REL-1](#rel-1) | medium | accepted | Retry coverage stops exactly at the network legs |
| [REL-2](#rel-2) | medium | **fixed-in-#159** | The session store had a lost-update race |
| [REL-3](#rel-3) | medium | **fixed-in-#179** | Approval sagas parked in `AwaitingApproval` forever |
| [REL-4](#rel-4) | medium | **fixed-in-#177** | Compensation failure was silent — no dead-letter, no alert |
| [REL-5](#rel-5) | medium | **fixed-in-#177** | Mutation legs had no idempotency keys |
| [REL-6](#rel-6) | medium | **fixed-in-#190** | No signal said that the model provider failed |
| [REL-7](#rel-7) | medium | accepted | The model provider is an unmitigated single point of failure for the chat surface |
| [REL-8](#rel-8) | — | accepted | Approval and tool calls block an HTTP request on a saga round-trip |
| [REL-9](#rel-9) | medium | **fixed-in-#150** | `/approve`'s timeout response claimed an unconfirmed approval was recorded |
| [REL-10](#rel-10) | low | **fixed-in-#159** | A stalled Redis added its client timeout to every chat, on the request path |
| [REL-11](#rel-11) | low | **fixed-in-#177** | `CompensateOrderMutation` accepted any target status |
| [REL-12](#rel-12) | medium | **fixed-in-#179** | An approved action whose execution never completed stayed `Executing` forever |
| [REL-13](#rel-13) | low | **fixed-in-#187** | A notification that could not be read was discarded |
| [REL-14](#rel-14) | low | **fixed-in-#187** | `notification-service` could stop without a sign, or crash, when the broker cancelled or refused it |
| [REL-15](#rel-15) | low | **fixed-in-#189** | An investigation had no time limit, was never deleted, and logged no progress |
| [QUA-1](#qua-1) | medium | **fixed-in-#185** | Nothing tested the system prompt's behavioural constraints |
| [QUA-2](#qua-2) | medium | accepted, partly fixed in #185 | Evaluation dataset is saturated |
| [QUA-3](#qua-3) | low | **fixed-in-#190** | Nine timeouts were hardcoded, and none was configurable |
| [QUA-4](#qua-4) | low | accepted | History trimming is turn-counted, not token-counted |
| [QUA-5](#qua-5) | low | **fixed-in-#187** | `notification-service` had no tests (`frontend/`: see [ACC-2](#acc-2)) |
| [QUA-6](#qua-6) | low | **fixed-in-#185** | Tool results entered model context undelimited |
| [QUA-7](#qua-7) | medium | accepted | The orchestration core is not domain-agnostic; Constitution Principle V required it until 2.0.0 |
| [QUA-8](#qua-8) | low | **fixed-in-#190** | The first daily-tally write after startup could log a false warning, and a stop lost the last counts |
| [QUA-9](#qua-9) | low | **fixed-in-#179** | Approvers had no way to find pending actions |
| [QUA-10](#qua-10) | low | **fixed-in-#185** | Live evaluation sent more chats than one caller's default allowance, and counted the refused ones as failures |
| [QUA-11](#qua-11) | low | **fixed-in-#179** | `/reject` accepted a reason and dropped it |
| [QUA-12](#qua-12) | low | **fixed-in-#189** | Ended actions, with the names and reasons in them, were kept forever |
| [QUA-13](#qua-13) | low | **fixed-in-#185** | Orders could not be listed by status, which feature 001 required |
| [QUA-14](#qua-14) | low | **fixed-in-#187** | One seed order named a product that did not match its SKU |
| [QUA-15](#qua-15) | low | **fixed-in-#189** | The integration test of 100 approvals could fail on a slow machine |
| [ACC-1](#acc-1) | — | accepted | Domain services are in-memory |
| [ACC-2](#acc-2) | — | accepted | `NexusOps.Server` and `frontend/` are scaffold |

---

## Security

### SEC-1
**Nothing was authenticated, and the approval gate recorded no decider.** · `high` · `fixed-in-#164`

*Fixed in #164 (feature 025, `specs/025-authn-approver-identity/`). The entry below describes the
defect as it stood at `424edfc`.*

`grep -rn "Authorize|Authentication"` returns nothing across the solution.
`POST /api/approvals/{id}/approve` (`NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`) accepts a
GUID and executes a financial mutation. `OrderActionSagaState` records `DecidedAt` but has no
approver identity field, and nothing checks that the approver is not the requester.

**Impact.** Approval-gated side effects are Constitution Principle III, and the *architectural* half
holds: approval is deliberately not an agent tool, so no model output can reach it. The
*operational* half does not. The system is maker-checker in shape and cannot enforce it — there is
no identity, no authorisation, and no audit answer to "who approved this refund?"

The reference GUID being unguessable is obfuscation, not access control, and should not be presented
as one.

**Proposed fix.** Authentication on the approval endpoints; an `ApprovedBy` identity captured into
`OrderActionSagaState` at decision time; a separation-of-duties check rejecting an approver who
matches the requester. Requires a requester identity too, which means authenticating `/api/chat`.

Feature 025 implemented this in #164, as proposed:
- AgentHost validates JWT bearer tokens from one configured issuer (`Authentication:Schemes:Bearer`).
  `/api/chat` needs the `NexusOps.Chat` role, and `/approve` and `/reject` need `NexusOps.Approver`.
- The requester is taken from the chat turn's authenticated caller, through an `AsyncLocal` caller
  context, never from a tool argument. The decider is taken from the approval request's principal.
- Both are recorded on `OrderActionSagaState`, in six nullable columns added by the migration
  `AddRequesterAndDecider`. The proposal's `ApprovedBy` became `DecidedBy*`, which rejections
  record too.
- The separation-of-duties check refuses a self-approval with `403 SelfApprovalRefused`, and the
  action stays pending for another approver. A requester may still reject their own request.
- An action requested before the upgrade has no recorded requester. Approving it answers
  `409 RequesterUnknown`, so it has to be rejected and requested again.

The check trusts the identities carried on the bus. That boundary is [SEC-6](#sec-6), fixed in #166
except against a compromised AgentHost.

In #164's live drill, before the fix alice's approval of her own refund executed. After it, the
approval was refused and the order was untouched until bob approved it, and the row recorded alice as
requester and bob as decider.

**Effort.** Medium — touches the endpoint, saga state, a migration, and the chat surface.

> This is the single most significant gap in the project. It undercuts the claim the architecture is
> built around, and it is listed first for that reason.

---

### SEC-2
**Session identifiers were unauthenticated, unrevocable bearer tokens.** · `high` · `fixed-in-#164`

*Fixed in #164 (feature 025, `specs/025-authn-approver-identity/`). The entry below describes the
defect as it stood at `424edfc`.*

`POST /api/chat` accepts any well-formed GUID as `sessionId` and resumes that conversation
(`AgentService.ResolveSessionAsync`). Session identifiers are not bound to any user identity, so
possession is authorisation.

There is no history-read endpoint — `ChatEndpoints` maps only `MapPost("/")` — so this is not a bulk
disclosure vector. But continuing another party's session places their history in the model's
context, and the response is derived from it.

**It cannot be revoked.** `DeleteSessionAsync` is implemented in `RedisConversationStore`, declared
on `IConversationStore`, and unit-tested — and no endpoint exposes it. Combined with the 30-minute
*sliding* expiration, a leaked identifier that is actively used never expires. The only remedy is
waiting out thirty minutes of the holder not using it.

**Impact.** Guessing a v4 GUID is impractical. Leaking one — a log, a URL, a screenshot, a support
ticket — is not, and there is no response available when it happens.

**Proposed fix.** Bind sessions to an authenticated principal and reject mismatches (depends on
SEC-1). Independently and much cheaper: expose the existing `DeleteSessionAsync` as an endpoint so
revocation is possible at all, and consider an absolute lifetime alongside the sliding one.

Feature 025 implemented the identity binding and the revocation in #164, together with
[SEC-1](#sec-1):
- Sessions are stored at `nexusops:session:v3:{owner}:{id}`. The owner is a digest of the caller's
  issuer and subject.
- Another caller's `sessionId` reads as missing. That caller gets a new session, and the owner's
  session is neither read nor kept alive. The proposal's "reject mismatches" became "treat as
  missing", which reveals nothing about whose identifier it was. The price is that the attempt cannot
  be logged.
- `DELETE /api/chat/sessions/{sessionId}` ends the caller's own session. It answers `204` whether or
  not the session existed, `400` for a malformed identifier, and `503` when the store cannot confirm
  the deletion.
- The absolute lifetime was considered and deferred. Once a leaked identifier is useless to anyone
  else, what remains is a leaked credential, and its lifetime is set by the issuer.

In #164's live drill, before the fix bob resumed alice's session and read her code word. After it,
bob got a new session and hers was untouched. Ending a session went from `404` to `204`.

**Effort.** Low for revocation; medium for identity binding.

---

### SEC-3
**The paid model endpoint had no rate limiting or prompt-size cap.** · `high` · `fixed-in-#155`

*Fixed in #155 (feature 018, `specs/018-chat-cost-guardrails/`). The entry below describes the
defect as it stood at `424edfc`.*

`grep -rn "RateLimit"` returns nothing. `ChatEndpoints.cs` rejects null/whitespace prompts before
minting a session or invoking the model — deliberately, so a malformed request costs nothing — but
enforces **no maximum length**.

**Impact.** `/api/chat` is unauthenticated and every call is a billed model invocation. There is no
per-caller throttle, no global ceiling, and no cost circuit-breaker. A large prompt in a loop is a
cost-amplification attack with no defence. Cost aside, unbounded concurrency also has no backpressure
toward Azure AI Foundry quota.

**Proposed fix.** ASP.NET Core rate limiting (`AddRateLimiter`) per caller and globally; a maximum
prompt length validated alongside the existing empty check; a configurable daily token or spend
ceiling that fails closed.

Feature 018 implemented this in #155, scoped to the chat route group (`/health`, `/alive` and the
approval endpoints are untouched). It adds four guardrails:
- a prompt-length cap (400);
- a per-caller fixed-window allowance, honouring `X-Forwarded-For` only from configured trusted
  proxies (429 with `Retry-After`);
- a no-queue concurrency ceiling (429);
- a daily model-*token* ceiling shared across instances through Redis, which resets at 00:00 UTC
  (429 until midnight).

The proposal's "globally" became the concurrency ceiling, which is per instance, plus the shared
token budget. The budget is denominated in tokens rather than money, because a money ceiling would
need a price table that goes stale.

The budget fails closed without failing the request: while Redis is unreachable, each instance
counts locally and keeps enforcing the ceiling, with no 5xx. Failed and cancelled model calls are
charged an input estimate, so disconnecting mid-call does not escape it.

**Effort.** Low.

---

### SEC-4
**Tracked `appsettings.Development.json` had drifted from its own documented shape.** · `low` · `fixed-in-#88`

`NexusOps.AgentHost/appsettings.Development.json` is tracked and contained
`https://nexus-ops-resource.cognitiveservices.azure.com/` and a real deployment name.

**This was never a credential leak, and the distinction matters.** No key has ever been committed:
the only `ApiKey` value in the file's entire history is the literal `<your-api-key>` placeholder.
There was nothing to rotate and no history to rewrite. Credential handling is otherwise correct —
user secrets, an `AZURE_AI_FOUNDRY_API_KEY` fallback for CI, a `UserSecretsId`, and an explanatory
comment in the `.csproj`.

**The actual defect was documentation drift.** README §2 states that this file "ships with
placeholders showing the shape" and prints exactly `<your-endpoint>` and `<your-deployment>`. The
tracked file held real values instead. So the repository documented one thing and shipped another,
and the exposure — a resource hostname and deployment name — was an accident of that drift rather
than a decision anyone made.

**Fix applied.** The file now contains the placeholders README already documents. The real values
belong in user secrets alongside the key:

```bash
cd NexusOps.AgentHost
dotnet user-secrets set "AzureAI:Endpoint"       "<your-endpoint>"
dotnet user-secrets set "AzureAI:DeploymentName" "<your-deployment>"
```

> **Note for existing clones.** All three settings bind from the environment through standard
> configuration (`AzureAI__Endpoint`, `AzureAI__DeploymentName`, `AzureAI__ApiKey`); `ApiKey`
> additionally has the unprefixed alias `AZURE_AI_FOUNDRY_API_KEY`. A working checkout that relied on
> the tracked values must set the two user secrets above (or those environment variables), or
> AgentHost will start and then fail on the first model call. That was the behaviour when this was
> fixed; since [SEC-5](#sec-5)'s fix (#150) it fails at startup instead.

**Why this is an improvement beyond closing the drift.** A fresh clone previously needed one secret
and now needs three. That is the right direction: README §2 already documented all three, so the
tracked file and the setup instructions now agree where they had silently diverged. The failure mode
moves from "works by accident on the author's machine, and fails confusingly for everyone else" to
"fails the same way for everyone, against instructions that are already written."

**Effort.** Trivial — applied in #88, the same change that filed this register.

---

### SEC-5 **AzureAI configuration was never validated at startup, and the lazy guards missed the
placeholders it ships.** · `medium` · `fixed-in-#150`

*Fixed in #150 (feature 013, `specs/013-azureai-validation-approve-timeout/`). The entry below
describes the defect as it stood at `87ab634`.*

There is no startup validation of `AzureAIOptions`. The only `ValidateOnStart` in AgentHost covers
`ConversationSessionOptions` (`NexusOps.AgentHost/Program.cs:48-51`). The `AzureAI` guards live inside
the singleton factory for `AzureOpenAIClient` (`Extensions/AgentServiceExtensions.cs:29-51`), which
runs only when something first resolves the client, and nothing does at boot. So a bad setting
surfaces at the first `POST /api/chat` as a 500, while `/health` reports `Healthy` (readiness is
the `self` check alone).

Since [SEC-4](#sec-4)'s fix, the tracked `NexusOps.AgentHost/appsettings.Development.json` ships
`<your-endpoint>` and `<your-deployment>`. Neither is whitespace, so both pass the
`string.IsNullOrWhiteSpace` guards (`AgentServiceExtensions.cs:33-46`).

**Impact.** A fresh clone that sets only `AzureAI:ApiKey` fails at the first chat request with:

```
UriFormatException: Invalid URI: The format of the URI could not be determined.
```

rather than the `"AzureAI:Endpoint is required."` the guard exists to produce (`new Uri(opts.Endpoint)`
at `:49`). The `<your-deployment>` placeholder passes every guard and is handed to
`GetChatClient`; by reading the code (not reproduced) it fails only on the first call to Azure. An
operator sees a healthy service and a 500 on the first real request.

`ApiKey` is not covered either, despite the `<your-api-key>` comparison at `:19`. That comparison
only decides whether to read the `AZURE_AI_FOUNDRY_API_KEY` fallback and rejects nothing; with the
variable unset the placeholder passes the whitespace guard and fails later as a 401 from Azure.

All three settings already bind from the environment through standard configuration
(`AzureAI__Endpoint`, `AzureAI__DeploymentName`, `AzureAI__ApiKey`), so there is no missing
environment-variable fallback to add.

**This is a direct consequence of SEC-4's fix**, and worth stating plainly: making the tracked file
honest was correct, and validation did not keep up with it. The lazy-guard gap predates it, though;
SEC-4's fix only made it reachable on a fresh clone.

**Where the incomplete setup comes from.** Not only "muscle memory": README §2 lists all three
secrets. The entry points that prescribe the incomplete one are CLAUDE.md's "Running the
Application" (`CLAUDE.md:96-98`, loaded into every agent session, sets only the key and says
Endpoint and DeploymentName "may live in appsettings", where they are placeholders) and the
Evaluation runner's SKIPPED banner (`NexusOps.Evaluation/ConsoleReport.cs:26`, step 1 sets only the
key). Fixing the README alone would not have closed it.

**Proposed fix.** Options validation with `ValidateOnStart`: treat a placeholder as absent for all
three settings, require `Endpoint` to be an absolute URI, and fail startup naming the offending key.
A `Uri.TryCreate` inside the factory would improve the message but keep the deferral (the process
would still start healthy and fail on the first chat), so it is not the fix. Correct the two entry
points above in the same change. Feature 013 implemented this in #150.

**Effort.** Low.

*Verified by execution 2026-09-09: `new Uri("<your-endpoint>")` throws
`UriFormatException: Invalid URI: The format of the URI could not be determined.` The deferral
and the entry-point sources were re-read at `87ab634` in the third pass.*

---

### SEC-6
**Anything that could publish to the bus could forge a requester or a decider.** · `high` · `fixed-in-#166`

*Fixed in #166 (feature 028, `specs/028-bus-trust/`). The entry below describes the defect as it stood
at `6e22ddd`.*

*Added in the fifth pass (2026-12-10, against `6e22ddd`), from feature 025's design spike, which
recommended registering what #164 leaves out.*

Since #164, `OrderActionSaga` takes:
- the requester from `RequestedBy` on `RequestOrderRefund` and `RequestOrderCancellation`
  (`OrderActionSaga.cs:74`, `:87`);
- the decider from `DecidedBy` on `ApproveOrderAction` and `RejectOrderAction` (`:198`, `:239`).

Its separation-of-duties check compares the two (`:211`), but the saga cannot tell whether AgentHost
sent either message. The AppHost provisions one RabbitMQ resource (`AppHost.cs:6`) and gives the same
connection string, and so the same broker credentials, to every service that references it (`:17`,
`:22`, `:27`, `:32`, `:44`). Any process holding those credentials can publish `ApproveOrderAction`
with any `DecidedBy` that differs from the requester, and the saga executes the refund. The domain
services' HTTP endpoints (for example `OrderEndpoints.cs:11`, `:43`) are unauthenticated too.

**Impact.** The HTTP policies and the separation-of-duties check hold only for traffic that enters
through AgentHost. Constitution Principle III's gate is sound against the model and against anonymous
HTTP callers. It is not sound against a compromised or misconfigured internal service. The approval
itself was already exposed this way before #164: #164 did not create the gap, but more now rests on
it.

**Proposed fix.**
- Per-service broker credentials, with RabbitMQ permissions that let only AgentHost publish the
  request and decision messages.
- Network policy that isolates the broker.
- Optionally, signed identity. For example, AgentHost could attach a short-lived signed assertion of
  the caller, and the saga would verify it.

Service-to-service authentication for the domain services' HTTP reads, by mutual TLS or workload
identity, belongs to the same work.

**Effort.** Medium-large. It touches the broker topology and credentials in the AppHost and in each
service's MassTransit setup. Signing adds a key-distribution question.

**Fix (#166).** Each of the six bus participants now connects as its own RabbitMQ user, with no tag and
one permission entry generated from a single declaration (`NexusOps.Contracts/Bus/`, generator in
`NexusOps.Messaging`). Only `agent-host` may publish the request and decision messages, and only
`workflow-orchestrator` may publish the execution, compensation, restock and notification messages.
The domain services and notification-service publish nothing; the domain services only reply, and only
to the orchestrator's reply names. No participant may read, bind to or configure another's names, and
the default exchange is closed to all of them. The admin user is the AppHost's and the operator's only.
In the live drill on the same volumes, all five forgeries that the shared credential had allowed were
refused with `403 ACCESS_REFUSED`, the broker logged one `access_refused` per attempt naming the user,
and the normal approval flow still executed (`specs/028-bus-trust/summary.md`).

Of the proposed fix, the per-service credentials are done. Network policy for the broker is deferred
to [SEC-9](#sec-9), signed identity was not needed for this threat, and the domain services' HTTP reads
are [SEC-8](#sec-8).

**Residual risk.** Separation of duties now holds against every participant except a compromised
AgentHost or a leak of AgentHost's broker credential: either can still submit requests and decisions in
any caller's name, because the saga trusts the identities AgentHost states.

**Correction (#177, feature 030).** #166's rights were measured against application publishes. They
missed two broker operations that MassTransit performs for a failed message, so failed messages looped
instead of being set aside:
- **Publishing the fault.** MassTransit publishes a `Fault<T>`, or a `ReceiveFault` for a message it
  cannot deserialise. No participant may configure those exchanges, so the broker refused the publish
  with `access_refused` and closed the channel. The message stayed in its queue and was redelivered
  about every 20 to 26 s. In the live drill, one undeserialisable `BeginOrderActionExecution` made an
  approval answer `504`.
- **Moving it to `<endpoint>_error`.** The move binds the queue to the `_error` exchange, and RabbitMQ
  allows a bind only with read on its source exchange. No participant had that right, so a failed
  request looped until its time-to-live expired, and ended in neither queue.

#177 fixed both, with no new publisher and no right on another participant's names. The four MassTransit
participants that own consumer endpoints (`workflow-orchestrator`, `order-service`, `inventory-service`,
`product-service`) gained read on their own `<endpoint>_error` and `<endpoint>_skipped` names, and each of
their receive endpoints sets `PublishFaults = false`. A request's fault still reaches its caller, because
it carries a response address. In the same drill after the fix, the message was set aside in
`OrderActionExecution_error`, the approval answered `Executed` in 0.19 s, and the broker logged no
`access_refused` in the whole run.

---

### SEC-7
**One identity could spend the whole shared daily token budget.** · `low` · `fixed-in-#190`

*Fixed in #190 (feature 043, `specs/043-limits-and-operations/`). The entry below describes the defect as it stood at `6e22ddd`.*

*Added in the fifth pass (2026-12-10, against `6e22ddd`), from feature 025's design spike, which
recommended registering what #164 leaves out.*

The daily model-token budget from #155 is one ceiling shared by every caller and every instance:
- `DailyTokenLimit` defaults to 1,000,000 (`ChatGuardrailOptions.cs:28`);
- the tally is one Redis hash per UTC day (`RedisTokenTallyStore.cs:34`);
- once it is reached, `DailyTokenBudget.IsExhausted` refuses every chat (`DailyTokenBudget.cs:78`).

Since #164, callers are authenticated and the per-caller rate limit is per identity, but the budget
is still global. One identity working within its rate allowance can therefore exhaust the day's
budget, and then every caller gets `429` until 00:00 UTC. The allowance is 10 chats per 60 s by
default, and a prompt may be up to 4,000 characters. A chat that uses a tool costs about 5,000 to 6,000
tokens (4,958 measured in feature 018, about 5,800 on average in feature 037's evaluation), so one identity spends 1,000,000 tokens
in about 20 minutes.

**Impact.** Cost stays capped, so [SEC-3](#sec-3)'s purpose holds. Availability is not protected per
caller: one heavy or compromised account denies chat to everyone for the rest of the UTC day.
Severity is `low`, because this needs an authenticated caller with the chat role, and since #164 that
caller can be identified in the logs by its principal token.

**Proposed fix.** A per-identity daily allowance beside the global ceiling, with its own configurable
limit. It could be a field per caller in the same daily hash, checked at admission like the global
total. The global ceiling stays as the hard cost cap.

**Effort.** Small-medium.

**Accepted (2026-12-23).** Not needed for a demo, because the presenter mints every token, so there is
nobody else to lock out. The shared limit still caps the cost. **Reopen if** several people share one
instance.

**Fix (#190).** Each caller has a share of the daily budget, half of it by default (`ChatGuardrails:PerCallerDailyTokenLimit`). It is counted in Redis under a
digest of the caller, across instances and restarts. A caller who has used it up gets a `429` of their own, and the others go on. The shared limit stays
above it. Live, before: one caller's chats refused everybody. After: only that caller, and approvals still worked for them.

**Residual risk.** Two callers together can still use up the whole budget. A smaller share helps.

---

### SEC-8
**The domain services' HTTP reads are anonymous inside the network.** · `medium` · `accepted`

*Added in the sixth pass (against `93c0710`), split out of SEC-6's proposed fix when #166 closed the bus
side.*

`NexusOps.OrderService`, `NexusOps.InventoryService` and `NexusOps.ProductService` serve their reads
(`GET /orders/{id}`, `/orders/anomalies`, `/inventory/{sku}`, `/inventory/alerts`, `/products/...`)
with no authentication. AgentHost reaches them through named HTTP clients with no credential. Any
process that can reach those ports can read every order, including amounts and customer IDs.

**Impact.** Read-only: the mutations moved behind the bus, which #166 locked down. But the reads expose
order data to anything on the network, and an attacker inside it learns exactly which orders to target.

**Proposed fix.** Service-to-service authentication for the reads: mutual TLS or workload identity, with
each domain service accepting only AgentHost and the orchestrator's consumers.

**Effort.** Medium. It touches each domain service and AgentHost's HTTP clients, and needs a local story
that keeps `dotnet run --project NexusOps.AppHost` setup-free.

**Accepted (2026-12-23).** Not needed for a demo, because the services listen only on the presenter's
own machine and serve made-up data ([ACC-1](#acc-1)). On the integration tests' topology, all three
listened on `127.0.0.1` and `[::1]` and nowhere else. **Reopen if** they run anywhere else, or hold real
data.

---

### SEC-9
**The broker is reachable from the whole network, over plain AMQP.** · `medium` · `accepted`

*Added in the sixth pass (against `93c0710`), from SEC-6's "network policy" bullet, which #166 deferred.*

Since #166 each participant has its own broker user, but every connection is plain `amqp://` on port 5672,
and nothing restricts which hosts may reach the broker. The passwords and every message, including the
requester and decider identities, cross the network in clear text. A credential sniffed from the wire
carries its participant's rights.

**Impact.** It weakens the separation #166 added: AgentHost's credential, the one that can request and
decide in any caller's name (SEC-6's residual risk), is exposed to anyone who can observe its traffic.

**Proposed fix.** TLS on the broker (`amqps`) with each participant verifying the broker's certificate,
and network policy so that only the six participants and the operator can reach it. Production can take
both from the platform (a Kubernetes `NetworkPolicy`, a managed broker's TLS endpoint).

**Effort.** Medium. TLS for the local AppHost needs a development certificate flow, as the HTTPS
health checks already do.

**Accepted (2026-12-23).** Not needed for a demo, because the broker's traffic never leaves the
presenter's machine. On the integration tests' topology, the RabbitMQ container's ports were published
on `127.0.0.1` only. **Reopen if** the broker or any participant runs on another machine.

---

### SEC-10
**Changing the identity provider let people approve their own requests, and no document described the change.** · `low` · `fixed-in-#190`

*Fixed in #190 (feature 043, `specs/043-limits-and-operations/`). The entry below describes the defect as it stood at `fea3b76`.*

*Added in the tenth pass (2026-12-23, against `fea3b76`), from feature 025's checklist (CHK027), which the
fifth pass named and did not register. Read from the code, not reproduced.*

A caller is an issuer and a subject, and two callers are the same only if both match
(`NexusOps.Contracts/Identity/CallerIdentity.cs:23-28`). A new `Authority`, or another
`CallerAuthentication:SubjectClaimType`, changes one or both, so the service sees the same person as somebody
else. No document says what that does to open sessions and pending actions.

**Impact.** Two things follow from a change:
- everybody loses their open conversations, because a session's key holds a digest of its owner
  (`SessionOwner.cs:25`). The old ones expire after 30 minutes;
- a person can approve an action that they requested before the change, because the check for self-approval
  (`OrderActionApprovalRule.cs:21-22`) compares the new identity with the old one. Since #179 this lasts only
  as long as the approval window, 24 hours by default.

**Proposed fix.** Document the change as a procedure: stop new requests, decide or reject everything in
`GET /api/approvals?status=pending`, then switch. Alternatively, the approval gate could refuse a requester
from an issuer that is no longer configured. That would not catch a changed `SubjectClaimType`.

**Effort.** Small for the procedure.

**Accepted (2026-12-23).** Not needed for a demo, because its one local issuer does not change. **Reopen
before** an instance that people use moves to another identity provider or subject claim.

**Fix (#190).** The approval gate refuses a requester from another issuer than the approver with `409` (`RequesterFromAnotherProvider`), and the list of pending
actions says `other_provider`. Such an action can only be rejected. README.md has the procedure ("Changing the identity provider"). Live, before: a
requester approved their own refund through a second issuer, and it was executed. After: refused.

**Residual risk.** If the issuer stays and only the subject claim changes, the service cannot notice. Then only the procedure protects: empty the list before the
switch. Open conversations are still lost, and the procedure says so.

---

## Reliability

### REL-1
**Retry coverage stops exactly at the network legs.** · `medium` · `accepted`

`NexusOps.WorkflowOrchestrator/Program.cs:27` configures
`cfg.UseMessageRetry(r => r.Intervals(50, 100, 200, 500))`, and it is aimed deliberately — the
comment names its target as "a transient failure (including a saga optimistic-concurrency conflict,
which surfaces as a `DbUpdateConcurrencyException` from the EF Core repository)". Those exceptions
originate in the saga repository and do propagate, so the policy is live and does the job it was
written for. `Program.cs:47` reasons about a retried `DbUpdateConcurrencyException` as a real event
when justifying the receive-endpoint outbox.

The gap is where that coverage **ends**. `InvestigationFanOutConsumer` and
`OrderActionExecutionConsumer` catch every exception from their `IRequestClient` calls and convert it
to a status (`TimedOut` / `Unavailable`, or an `InventoryLegResult`). They never throw. So the retry
policy structurally cannot reach the outbound request/response legs — the network calls a reader
would most expect it to cover.

Additionally there is **no circuit breaker anywhere** on the AMQP path. `AddStandardResilienceHandler`
in `ServiceDefaults` covers outbound HTTP only.

**Impact.** A single transient blip on any leg degrades a whole investigation to `Degraded`, or
fails an execution, with no second attempt — even though one retry would very often succeed. Under
sustained downstream failure every call burns its full 5-second timeout with no fast-fail.

**Design tension, stated plainly.** The catch-all is not a mistake: converting failures to statuses
is what makes partial degradation work at all, and it is load-bearing for the `NotFound` vs
`Unavailable` distinction. A retry cannot simply be introduced by removing the catch. The fix is a
bounded retry *inside* the leg helpers, before the exception is converted to a status.

**Since #177 (feature 030), the mutation legs are idempotent.** The order and stock legs recognise a
repeat by the action's reference ([REL-5](#rel-5)), so asking an uncertain leg again is safe: it answers
what the first run did. #177 deliberately did not add the retry. A leg that times out ends the action
`RequiresReconciliation`. What remains here is the retry itself and its budget, because every extra
attempt lengthens the worst case that [QUA-3](#qua-3)'s hardcoded timeouts allow for. Since #179 (feature
032), an execution that never reports back at all is ended and reported too ([REL-12](#rel-12)). It is not
repaired either.

**Proposed fix.** Retry with jitter inside `GetOrderFindingAsync` / `GetInventoryFindingAsync` /
`GetProductFindingAsync` and the execution-leg equivalents, bounded so the outer client timeout still
dominates (see QUA-3 — the timeout budget must be re-derived if retries are added). Consider a
circuit breaker per downstream service.

**Effort.** Medium — the timeout budget is the harder half.

**Since #190 (feature 043), the timeouts are settings** ([QUA-3](#qua-3)), and a start is refused if a wait is shorter than one run of the steps it contains. The check
does not count retries. So adding one still means changing the relations.

**Accepted (2026-12-23).** Not needed for a demo, because a brief network failure is unlikely on one
machine, and a leg that fails is reported, not hidden: an investigation answers `Degraded` and names the
source, and an action whose leg got no answer ends `RequiresReconciliation`. A retry would also mean
working out the timeout budget in [QUA-3](#qua-3) again. **Reopen if** the services run on separate
machines, or these outcomes appear in normal use.

---

### REL-2
**The session store had a lost-update race.** · `medium` · `fixed-in-#159`

*Fixed in #159 (feature 021, `specs/021-session-store-hardening/`). The entry below describes the
defect as it stood at `424edfc`.*

`RedisConversationStore.AppendTurnsAsync` reads the session JSON, deserialises, appends, trims, and
writes back. There is no atomicity, no optimistic concurrency, and no CAS.

**Impact.** Two concurrent turns in the same session can interleave so that one is lost. Benign for
a single operator typing sequentially — the current usage — and wrong under any real concurrency,
including a user with two tabs or a retried client request.

**Not observed.** This is read from the code, not reproduced. There is no load or concurrency test
in the suite that would surface it (see QUA-5's neighbourhood).

**Proposed fix.** Model history as a Redis list — `RPUSH` the new turns, `LTRIM` to the cap, `EXPIRE`
to refresh the sliding window. All atomic server-side, and it removes the read-modify-write entirely.
The trade is that `IDistributedCache` does not expose list operations, so this needs
`IConnectionMultiplexer` directly.

Feature 021 implemented this in #159, as proposed. A save is now one Lua script on a list at
`nexusops:session:v2:{id}`: `RPUSH`, `LTRIM` to `Session:MaxTurns` messages, then `EXPIRE`, so
overlapping turns both land, each pair adjacent. It is a script rather than `MULTI`/`EXEC`, because in
a transaction `EXPIRE` still ran after `RPUSH` failed with `WRONGTYPE`. `AddRedisClient` replaced
`AddRedisDistributedCache`, giving the store `IConnectionMultiplexer` directly. A session in the old
format reads as missing and starts afresh under a new `sessionId`.

"Not observed" above stays as the record. 021's before drill reproduced the race live on `1171afb`
(`messages=4 expected=6`, with no `session.degraded`), and the after drill lost nothing
(`messages=6 expected=6`, both pairs intact).

**Effort.** Low-medium.

---

### REL-3
**Approval sagas parked in `AwaitingApproval` forever.** · `medium` · `fixed-in-#179`

*Fixed in #179 (feature 032, `specs/032-approval-lifecycle/`). The entry below describes the defect as it
stood at `c8a253c`.*

`OrderActionSaga` has no timeout, expiry, escalation, or reminder on the `AwaitingApproval` state. A
request that is never decided remains there for the life of the database.

**Impact.** An undecided refund is an unreconciled financial liability with no expiry and no
operational signal. Nothing reports how many are pending or how old the oldest is. At any real
volume this accumulates silently.

**Proposed fix.** A MassTransit scheduled message (`Schedule<OrderActionSagaState, ExpireApproval>`)
armed on entry to `AwaitingApproval` and unscheduled on decision, transitioning to a terminal
`Expired` state and publishing a `NotificationRequested` on fire. The expiry window should be
configurable. A pending-approval age metric would pair with it.

Since #164, an action requested before that upgrade has no recorded requester. It can only be
rejected (approving it answers `409 RequesterUnknown`), so with no expiry it stays pending until
someone does reject it. That adds a reason to fix this entry.

**Effort.** Medium.

> This is also the gap that would matter most if approval windows lengthened — see the "three-day
> approval" scenario, where it becomes the primary constraint.

**Fix (#179).** An action that nobody decides within `OrderAction:ApprovalWindowMinutes` (24 hours by
default) ends in a new terminal state, `Expired`. Nothing is executed, and one notification says so. The
saga checks the deadline itself when a decision arrives, so a late approval can never execute the action:
`/approve` and `/reject` answer `Expired` with the time at which the window closed. An action from before
the upgrade, with no stored deadline, expires at its request time plus the window, so the old actions
without a recorded requester end too.

The expiry is not the scheduled message proposed above. That is armed only when an action enters a state,
so the actions that were already waiting would have needed a check anyway, and a durable schedule adds a job
store or a broker plugin. Instead the orchestrator checks for overdue actions at start and every 15 s, and
sends each one to its saga, which decides.

Two gauges show the queue, `nexusops.order_action.pending` and `nexusops.order_action.pending.oldest_age`,
and the counter `nexusops.order_action.expired` counts expiries. In the live drill, four actions had waited
about 2,500 hours before; they and a fifth one had expired by the time the new version's stack was ready,
with one notification each.

Not done, by design: reminders, escalation, a window per kind of action, and telling the requester.
**Residual risk.** A crash between the commit and the sending, followed by an outage longer than the
triggering message lives (one hour for the periodic check's), loses that one notification. The record is
right either way.

---

### REL-4
**Compensation failure was silent — no dead-letter, no alert.** · `medium` · `fixed-in-#177`

*Fixed in #177 (feature 030, `specs/030-mutation-leg-integrity/`). The entry below describes the defect
as it stood at `418c036`.*

`OrderActionExecutionConsumer.CompensateOrderMutationAsync` catches and discards its exception. The
comment is honest about why: the reported outcome already reflects failure, and a compensation that
cannot even be attempted because the order service is also down is a rarer, harder failure this POC
does not retry indefinitely.

**Impact.** The judgement is defensible; the *silence* is the defect. When compensation fails, the
system is in a state it knows is inconsistent — an order mutated, its inventory leg failed, and the
reversal also failed — and emits no signal beyond the caller's response. There is no dead-letter
queue, no alert, no metric, and no runbook. This is the single path where money is provably
inconsistent and it is the least observable one.

**Proposed fix.** At minimum log at `Error` with the correlation id and publish a distinct
`CompensationFailed` event for alerting. Better: persist it to a reconciliation queue an operator can
work, and document the manual procedure.

**Effort.** Low for the signal; medium for the reconciliation surface.

**Fix (#177).** A change the workflow cannot confirm was completed or reverted now ends as a fourth
outcome, `RequiresReconciliation`, never as `Failed` or `FailedAndCompensated`. The reversal's result is
no longer discarded: a refused, a faulted and an unanswered reversal each have their own reason
(`compensation_refused`, `compensation_failed`, `compensation_unconfirmed`), beside `order_unconfirmed`
and `restock_unconfirmed` for the two forward legs. The description says which legs were confirmed, which
failed and which are unconfirmed. When the saga records the outcome it:
- logs `order_action.reconciliation_required` at `Error`;
- counts `nexusops.order_action.reconciliation_required` (tags `action_type` and `reason`, no identity);
- stores the reason and the description on its row (`ReconciliationReason`, `ExecutionDetail`).

README's OrderActionSaga section holds the runbook: two queries and a per-reason table. In the live drill,
a cancellation whose stock release timed out answered `Failed` with no signal before, and
`RequiresReconciliation` / `restock_unconfirmed` after, with one `Error` log, the counter at 1, and the
row returned by the first query (`specs/030-mutation-leg-integrity/summary.md`).

Not done, by design: an operator endpoint, a "reconciled" state, and a second ask of a timed-out leg
([REL-1](#rel-1)). Reconciliation is by hand. The signal is at-least-once: a saga retry after a
concurrency conflict can repeat the log and the count. An execution that never reports back at all is
[REL-12](#rel-12).

---

### REL-5
**Mutation legs had no idempotency keys.** · `medium` · `fixed-in-#177`

*Fixed in #177 (feature 030, `specs/030-mutation-leg-integrity/`). The entry below describes the defect
as it stood at `418c036`.*

`ExecuteOrderMutationConsumer` and `ExecuteInventoryRestockConsumer` carry no deduplication key on
the mutation itself. They are *effectively* idempotent today because each operation sets a status to
a fixed target value rather than accumulating — a redelivered refund re-sets `Refunded`, and the
eligibility check then rejects it as already refunded.

**Impact.** That safety is a property of the operations happening to be set-to-constant, not a
mechanism. Any accumulating operation — "add 5 to stock", a partial refund applied twice — would be
genuinely unsafe under at-least-once delivery. The inventory restock is closer to that shape than the
order mutation is.

**A second-order benefit worth noting.** Real idempotency keys would dissolve the compensate-on-
timeout dilemma in `OrderActionExecutionConsumer`: an uncertain leg could simply be retried until a
confirmed answer arrives, instead of being reported as unreconciled. REL-5 and REL-1 are the same
fix viewed from two directions.

**Proposed fix.** Carry the saga `CorrelationId` as an idempotency key into the mutation consumers
and record applied mutations, so a redelivery is recognised rather than merely harmless.

**Effort.** Medium.

**Fix (#177).** As proposed. Every mutation leg recognises a repeat by the action's reference, the saga
`CorrelationId` it already carried. The order and inventory services each keep a per-reference record of
what was applied, under the same lock as their overlay. A repeat gets the first run's answer and changes
nothing; the same reference with a different request is refused. The impact was worse than described
above: "harmless" redeliveries were misreported. In the live drill, a `BeginOrderActionExecution`
redelivered after the orchestrator was killed mid-action recorded `Failed` for an order that had been
refunded. After the fix it recorded `Executed`, with the order refunded once.

The second-order benefit, retrying an uncertain leg until it confirms, is now possible and not taken
([REL-1](#rel-1)). The records are in memory like the orders ([ACC-1](#acc-1)): a domain-service restart
resets both, and a repeat from before the restart applies again.

---

### REL-6
**No signal said that the model provider failed.** · `medium` · `fixed-in-#190`

*Fixed in #190 (feature 043, `specs/043-limits-and-operations/`). The entry below describes the defect as it stood at `890bdd1`.*

`NexusOps.AgentHost/Program.cs` calls a bare `MapDefaultEndpoints()`. AgentHost's readiness is
therefore the `self` check alone. Nothing anywhere health-checks Azure AI Foundry reachability.

**Impact.** AgentHost reports `Healthy` while the model provider is unreachable. In that state
`/api/chat` and all ten tools fail, but the approval endpoints do not (see [REL-7](#rel-7)). The
Aspire dashboard shows green and every chat request returns 500, and nothing says why.

**This is an inconsistency with the project's own stated principle, with a constraint on the fix.**
`ServiceDefaults/Extensions.cs` argues, correctly, that readiness should reflect what a host
structurally requires: `WorkflowOrchestrator` opts into bus-inclusive readiness because it cannot
function without the bus, and `notification-service` gates its readiness on AMQP connectivity for the
same reason. The bus is *excluded* from AgentHost's readiness because "the bus is one of several
capabilities, not the reason they exist", and a broker blip must not pull working endpoints out of
rotation.

The same reasoning applies to the model provider. It is not the one dependency AgentHost cannot
operate without: the approval endpoints depend only on `IRequestClient<…>` and keep working through a
Foundry outage. A probe tagged `ready` would take them out of rotation exactly when an operator may
most need to decide pending approvals. The earlier version of this entry proposed that probe and was
wrong to.

**Proposed fix.** Surface provider reachability without gating readiness. Note how the endpoints are
wired: `MapDefaultEndpoints` (`ServiceDefaults/Extensions.cs:88-116`) serves `/health` with
`ready`-tagged checks only (AgentHost also excludes `masstransit`) and `/alive`, Development only,
with `live`-tagged checks only. A check tagged neither is served by *no* endpoint, so it would not
reach the dashboard, which polls `/health` through the AppHost's `WithHttpHealthCheck("/health")`.
Options that would actually surface:
- a `ready`-tagged check capped at `Degraded`. ASP.NET Core maps `Degraded` to HTTP 200 by default,
  so readiness holds and the JSON body (`WriteHealthResponse`) says `degraded`. Consumers that read
  only the status code (the AppHost probe, Kubernetes) will not see it;
- a separately tagged and separately mapped endpoint for the provider check;
- a metric/alert on the chat client's failures.

Whichever is chosen, it must not return a failing status from the readiness path. Cache the probe
briefly so health polling does not amplify into provider calls. Configuration problems are a
separate, startup-time matter: since #150, startup validation fails fast on missing or placeholder
configuration (see [SEC-5](#sec-5)), so this entry covers only the running case.

**Effort.** Low.

**Accepted (2026-12-23).** Not needed for a demo, because the presenter sees the chat fail and can find
the cause in the Aspire dashboard's trace. Checked with a stub provider that refused one call and
dropped the next. Both chats answered `500`, and the exported trace held the failing call with its error
(`401`, then `response_ended`). The health check stayed green, and the log had no entry for either
failure. So "nothing says why" above holds for the health check and the log, but not for the trace.
**Reopen if** anyone other than the presenter depends on the chat, or it runs without the dashboard.

*Update (2026-12-24, against `890bdd1`):* feature 037 met this for real. The deployed model refused every chat with a `400`, and the log
showed only `session.created`. The gap is unchanged. A log line needs the kind of failure and the HTTP status, but not the provider's
message, which can quote the prompt.

**Fix (#190).** Every failed call to the model is logged once (`chat.model_failed`) and counted by one of six kinds, with the status code and never the provider's text.
`/health` answers `degraded`, still with `200`, until a call succeeds or 5 minutes have passed. It learns this from real chats only and never calls the
provider. One call ends after 45 s (`AzureAI:CallTimeoutSeconds`), because a silent model held a chat for up to 400 s. Live, before: nine ways
to fail left nothing in the log. After: one line each. README.md says what to do about each kind.

**Residual risk.** After a start, or without chats, the health says `healthy` without knowing.

---

### REL-7 **The model provider is an unmitigated single point of failure for the chat surface.** ·
`medium` · `accepted`

Every request through `/api/chat` is a call to a single Azure AI Foundry deployment. There is no
second deployment, no degraded response, no cached-response path, no circuit breaker, and no
application-configured retry or timeout policy on the chat client. Only the OpenAI SDK's own
default retry policy applies: AgentHost builds a `ResponsesClient` (`AzureOpenAIClient` until #185) with default options and
transport, so `ServiceDefaults`' `AddStandardResilienceHandler` (an `IHttpClientFactory` handler)
does not reach it.

**Impact.** Foundry unavailable means `/api/chat` and all ten tools are unavailable. The product is
**degraded, not entirely down**: `POST /api/approvals/{id}/approve|reject`
(`NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`) depend only on `IRequestClient<…>`, never on
`IAgentService` or `AIAgent`, so pending approvals can still be decided, and the sagas and domain
services keep running. What is lost is the ability to *start* anything (no agent to receive or route a
request), not the ability to finish what is already pending. This is a sharper dependency than Redis,
whose failure *is* explicitly designed for (the store distinguishes `Missing` from `Unavailable`,
keeps the caller's session id, and runs stateless), and sharper than RabbitMQ, whose failure leaves
the Direct path serving.

**The contrast is the point.** Redis got a designed failure mode because someone asked what absent
versus unreachable should mean. The model dependency never had that question asked of it, and it is
the hardest dependency to mitigate. Compounds with [REL-6](#rel-6): nothing reports the provider as
unreachable.

**Constraint on the fix.** `constitution.md`'s Tech Stack Constraints fix the Model Provider as Azure
AI Foundry (Responses API, OpenAI SDK; since version 2.1.1) and say it "MUST NOT be substituted without a constitution
amendment". A non-Foundry fallback provider is therefore not a contained code change: it needs an
amendment first. (An earlier version of this entry, and E-3, called it one.)

**Proposed fix.** Mitigations that stay inside the constitution: a second Foundry deployment
(another region or resource, with its own endpoint, so a second `ResponsesClient`); a circuit breaker on the chat client, so an outage fails fast (the SDK's default retry
means each failing request retries before it fails, so retry alone does not do that), with an
explicit retry/timeout budget if the defaults are wrong for chat; and an explicit, honest degraded
response from `/api/chat` that says the agent is unavailable and points at the approval endpoints. A
second *model* still routes differently, so any failover needs its own evaluation baseline (see
[QUA-2](#qua-2)). Keep the judgement explicit: a *worse but available* agent probably beats an error
for reads; for anything approaching a mutation, failing is safer than routing unpredictably. If a
non-Foundry provider is wanted regardless, amend the constitution first.

**Severity.** Lowered from `high`. The legend reserves `high` for "blocks any real deployment", and a
single-provider dependency with a working approval path and available mitigations does not; it is a
reliability gap (`medium`).

**Effort.** Medium — small structurally, real work to do responsibly.

*This is the single home for provider-fallback analysis; see [E-3](#enhancements).*

**Accepted (2026-12-23).** Not needed for a demo, because a demo can wait out an outage or be run again,
while a second deployment costs money and needs its own evaluation baseline ([QUA-2](#qua-2)). Pending
actions can still be approved or rejected during an outage. **Reopen if** the chat needs an availability
target.

*Update (2026-12-24, against `74e0949`):* #190 reports a failing provider ([REL-6](#rel-6)) and ends one call after 45 s, the SDK's retries included. There is still no
second deployment and no circuit breaker.

---

### REL-8 **Approval and tool calls block an HTTP request on a saga round-trip — deliberate,
accepted.** · `accepted`

*Retitled and reclassified in the third pass; the original filed this as a `low` defect.*

`POST /api/approvals/{id}/approve` holds the connection until the execution consumer reports a final
outcome, up to the 25s client timeout (`Program.cs:69`); `/reject` waits up to 5s (`Program.cs:70`).
This is the standard AgentHost-to-saga pattern in this codebase, not an exception to it:
`investigate_order_root_cause` waits up to 12s (`Tools/OrderTools.cs:22,101-103`) and the refund and
cancellation request tools up to 10s (`OrderTools.cs:29`). Feature 006's `research.md` Decision 3
records `/approve` as directly mirroring feature 005's Decision 2, the original request-client design.

**Reasoning.** An operator approving a refund wants to know it *happened*, so the response carries the
real `OrderActionExecutionOutcome` rather than an acknowledgement, and it forced the two
carefully-distinguished 504 messages (but see [REL-9](#rel-9)). Decision 3 rejected the alternative,
"approve/reject publish fire-and-forget commands and the caller polls", for two recorded reasons: it
adds a second HTTP surface plus poll-interval latency "for no benefit over a bounded
request/response", and it breaks the "one curl call, one true answer" verification story. A
202-plus-webhook design pays the first cost too (a webhook adds a surface and a receiver) and does
not answer the second, so it is not proposed here.

An earlier version of this entry called the blocking "precisely the coupling the rest of the
architecture exists to avoid" and said it "does not survive the longer approval windows [REL-3]
contemplates". Both were wrong. The pattern is the architecture's own, and `/approve` blocks only for
*post-decision* execution (`OrderActionSaga.cs`: `During(AwaitingApproval, When(Approve)…)` →
`Executing`, a three-leg chain of about 15s under the 25s client), however long the request sat
pending. A request pending for three days blocks for the same time as one approved at once.

**Costs, stated honestly.**
- A connection is held for up to the timeout (25s worst case on `/approve`).
- A timeout leaves the outcome ambiguous, so the wording of each timeout response must be exact.
  [REL-9](#rel-9) shows it once was not.
- The budget was enforced only by comments; changing one leg silently invalidated the outer figure. Since #190 the waits are settings, and
  the start checks them ([QUA-3](#qua-3)).

**Reopen if** [REL-1](#rel-1)'s retries or extra legs push the worst case past what a request can
reasonably hold, or volume testing shows connection pressure. Reopening means answering Decision 3's
two recorded reasons, not only proposing 202-plus-webhook.

---

### REL-9
**`/approve`'s timeout response claimed an unconfirmed approval was recorded.** · `medium` · `fixed-in-#150`

*Fixed in #150 (feature 013, `specs/013-azureai-validation-approve-timeout/`). The entry below
describes the defect as it stood at `87ab634`.*

On a `RequestTimeoutException`, `ApprovalEndpoints.cs:27-34` returns a 504 whose detail says "The
approval for reference {id} was recorded, but execution did not finish within the timeout". The
comment at `:29-30` asserts "the decision was recorded (the saga transitioned out of
`AwaitingApproval`…)". That is only true if the saga consumed the message. `/reject`'s wording at
`:52-59` is correct by contrast: it says the rejection "could not be confirmed" and is safe to retry.

MassTransit's request `TimeToLive` defaults to the request timeout (the XML doc on
`IRequestPipeConfigurator.TimeToLive`: "by default is equal to the request timeout"). The `/approve`
client's timeout is 25s (`Program.cs:69`). So if `ApproveOrderAction` is not consumed within 25s
(orchestrator down, restarting, running its pre-bus `MigrateAsync`, or backlogged), the broker
expires it unread. Nothing is approved and the saga stays in `AwaitingApproval`, yet the operator is
told the approval was recorded.

**Impact.** A false confirmation on the path that moves money. The operator believes a refund is
approved and will not retry; the request sits pending, and under [REL-3](#rel-3) nothing ever
expires it. The timeout also cannot distinguish "never consumed" from "consumed, execution slow".

**Proposed fix.** Word the `/approve` 504 like `/reject`'s: the outcome could not be confirmed;
check the order, or retry. Retrying `/approve` is safe (006's Decision 4): if the first attempt did
run, the retry answers `AlreadyDecided`, carrying the execution outcome only once execution has
finished (`Completed`/`Failed`); while the saga is still `Executing` that outcome is null
(`OrderActionSaga.AlreadyDecidedResult`, `OrderActionSaga.cs:227-247`). Feature 013 made the
wording change in #150.

**Effort.** Trivial.

---

### REL-10
**A stalled Redis added its client timeout to every chat, on the request path.** · `low` · `fixed-in-#159`

*Fixed in #159 (feature 021, `specs/021-session-store-hardening/`). The entry below describes the
defect as it stood at `0735100`.*

*Added in the fourth pass (2026-12-08, against `0735100`), from #155's live verification
(`specs/018-chat-cost-guardrails/summary.md`).*

The session store's Redis calls have no time limit of their own:
- The turns are persisted before the response is returned (`AgentService.cs:79`, and `:74` on the
  failure path). This goes through `RedisConversationStore.AppendTurnsAsync`, a read followed by a
  write (`RedisConversationStore.cs:39`, `:50`), with `CancellationToken.None`
  (`AgentService.cs:185`).
- For a supplied session ID, the history read (`AgentService.cs:144`, then
  `RedisConversationStore.cs:17`) is awaited before the model call.

Neither is bounded except by StackExchange.Redis's own timeout. The store does degrade correctly: it
catches the failure and logs `session.degraded … timeout`. But it does so only after that timeout
has elapsed.

**Evidence.** In #155's drill, Redis was stalled with `docker pause`. New-session chats took 7–10 s,
against 4.5 s with Redis up, and each logged one `session.degraded … timeout`. The timestamps put the
wait after the model reply:
- chat B's guardrail tally write, which runs right after the model call and is cut off at 250 ms,
  logged at 17:30:39.1;
- its session write's `session.degraded` followed at 17:30:45.0, about 5.9 s later.

That is consistent with StackExchange.Redis's default 5 s timeout. Two cases were not measured: a
continuing session, which would wait twice (on the read and on the write), and a *stopped* Redis
that refuses connections rather than stalling.

**Impact.** No request fails: this is the graceful degradation working as designed, only slowly. But
for those extra seconds, every chat during a stall also holds its concurrency permit
(`ChatGuardrailFilter.cs:32`, released after `:48`). Under load, the stall therefore surfaces as
`429 "The agent is busy."` well below the provider's capacity. The daily-tally calls already bound
their Redis round trips at 250 ms (`DailyTokenBudget.cs:30`, `:141`); the session store's calls do
not. Severity is `low`: the cost is latency during a Redis stall only, with no failure or data loss.
It should rise if stalls prove common in deployment.

**Proposed fix.** Bound the session store's calls the way the tally's are: a short timeout around
the history read and the append, treating expiry as `Unavailable` or as a degraded write. Persisting
after the response would also take the write off the request path, but it changes when a stored turn
becomes visible to the caller's next request, so it is a design decision rather than a fix. The
bound should be configurable rather than another hardcoded value ([QUA-3](#qua-3)). See also
[REL-2](#rel-2), which covers the same store.

Feature 021 implemented this in #159, together with [REL-2](#rel-2). Every session store call (read,
save and delete) is awaited under `Session:StoreTimeoutMilliseconds`, default 1000 ms, valid 1–60000,
per call, and is never retried. The bound is configurable, as proposed, and persisting after the
response was not adopted. An abandoned call's task is still observed, so a late fault never surfaces
as an unobserved task exception. An abandoned save usually still lands, once, so a timed-out save is
reported unconfirmed rather than lost.
In the live drill with Redis paused, a stalled chat took 12–16 s before and 3.6–3.8 s after (healthy
baseline 3.1 s before, 1.7 s after), and four concurrent chats under a ceiling of 3 had a slowest of
8.96 s before and 3.49 s after. The continuing-session case the entry left unmeasured is covered by
the drill: the added 2 s is one bound for the read plus one for the save.

**Effort.** Small.

---

### REL-11
**`CompensateOrderMutation` accepted any target status.** · `low` · `fixed-in-#177`

*Fixed in #177 (feature 030, `specs/030-mutation-leg-integrity/`). The entry below describes the defect
as it stood at `93c0710`.*

*Added in the sixth pass (against `93c0710`), found by feature 028's design spike.*

The compensation consumer sets the order to whatever status the message names. It does not check that
the status is the one the order had before the mutation it reverts. Since #166 only
`workflow-orchestrator` may publish the message, so this is no longer reachable by forgery. It remains
a correctness gap: a saga bug, or a compensation replayed out of order, can move an order to an
arbitrary status.

**Impact.** Low while the orchestrator is the only publisher and is correct.

**Proposed fix.** Carry the expected current status (or the mutation's correlation id) on the message
and refuse a compensation that does not match, as part of [REL-5](#rel-5)'s idempotency keys.

**Effort.** Small, alongside REL-5.

**Fix (#177).** The order service decides a reversal from its own record for the action's reference, not
from the status the message names. It refuses, with `Success: false` and a `FailureReason`, and changes
nothing when:
- no change is recorded for the reference, or the recorded attempt applied nothing;
- the reference changed a different order;
- the named status is not the one the order had before the change;
- the order has changed since.

A repeat of a reversal that was already decided gets the first answer. The orchestrator reports a refused
reversal as `RequiresReconciliation` with the reason `compensation_refused`, not as
`FailedAndCompensated`. In the live drill, a reversal for a change never made moved ORD-0006 from
`delivered` to `pending` before, and was refused with the order still `delivered` after.

---

### REL-12
**An approved action whose execution never completed stayed `Executing` forever.** · `medium` ·
`fixed-in-#179`

*Fixed in #179 (feature 032, `specs/032-approval-lifecycle/`). The entry below describes the defect as it
stood at `04ddef8`.*

*Added in the seventh pass (against `04ddef8`), from feature 030's design and live drill.*

On approval, `OrderActionSaga` moves to `Executing` and waits for `OrderActionExecutionCompleted`. If the
execution message is lost or set aside, nothing arrives: for example, a `BeginOrderActionExecution` moved
to `OrderActionExecution_error` after its retries, or a queue purge. The saga then stays `Executing` for
the life of the database. The approver gets a `504`, a later `/approve` or `/reject` answers
`AlreadyDecided` with no outcome, and no log, counter or notification reports it.

**Impact.** Nobody is told, and the order may or may not have changed. Since #177 a set-aside message is
at least visible in the queue, and the README's second runbook query lists actions in `Executing` for more
than two minutes, but an operator has to go looking. The live drill left one such row: the action for
ORD-0005 whose message was purged.

**Proposed fix.** Schedule a message on entry to `Executing`, due after the legs' worst case (15 s) with a
margin. If it fires first, end the action as `RequiresReconciliation` with a new reason, so the existing
log, counter and runbook cover it. [REL-3](#rel-3) needs the same machinery for `AwaitingApproval`, so
the two belong in one change.

**Effort.** Small to medium, with REL-3.

**Fix (#179).** An approved action that has not reported back within `OrderAction:ExecutionTimeoutSeconds`
(120 s by default, above the longest execution with its retries) ends as `RequiresReconciliation` with the
new reason `execution_unconfirmed`, so the existing log, counter and runbook cover it. It is never executed
again. If the real result still arrives, it corrects the record once, logs `order_action.outcome_corrected`
and sends a second notification. The limit starts again when the orchestrator starts, so a result that was
waiting in the queue is not overtaken. A request whose validation never reports back is ended too, as
`Failed`, after 30 s.

The live drill's row from feature 030 (ORD-0005, stuck since its message was purged) ended that way
about two minutes after the new version's first start, with one `Error` log and one notification, and query 2
was empty.

Not done, by design: a lost execution is reported, not repaired ([REL-1](#rel-1)).

---

### REL-13
**A notification that could not be read was discarded.** · `low` · `fixed-in-#187`

*Fixed in #187 (feature 039, `specs/039-notification-service/`). The entry below describes the defect as it stood at `036c0bf`.*

*Added in the ninth pass (2026-12-23, against `036c0bf`), from feature 006's task T082, which was left
undone on purpose. Read from the code, not reproduced.*

When `notification-service` cannot read a message, it logs `notification.parse-failed` and calls
`channel.nack(msg, false, false)` (`notification-service/src/amqpConsumer.ts:77-83`). The comment there
leaves the message to "the broker's own dead-letter handling (if configured)". None is configured: the
queue is declared with no dead-letter exchange (`:49`), and the AppHost's broker definitions set no policy.
RabbitMQ therefore drops the message. The log line holds the error, but not the action's reference.

The .NET services do not have this gap. Since #177 their failed messages are set aside in
`<endpoint>_error`, and integration tests cover it for the orchestrator's two action queues. Constitution Principle IV requires dead-letter
handling on "all saga-to-service queues"; whether this queue counts as one is open to argument.

**Impact.** That one notification is lost, and nobody can say which action it was about. The action's
record is not affected. Since #166 only the orchestrator can publish to this queue, so the likely cause is a
change to the message that the service does not follow.

**Proposed fix.** Give the queue a dead-letter exchange and queue. A broker policy in the generated
definitions is safer than an argument on the queue: RabbitMQ refuses to redeclare an existing queue with
different arguments, so an upgraded volume would stop the service. Log the message ID as well.

**Effort.** Small.

**Accepted (2026-12-23).** Not needed for a demo, because a notification is only a simulated email, written
to the log, and the action's record stays right without it. **Reopen if** notifications are really sent, or
another service starts to publish them.

**Fix (#187).** The service copies a notification it cannot read, unchanged, to `notification-service.notification-requested_error`, and
acknowledges the original only after the broker has confirmed the copy. It does this itself, because trials showed that a rule in the broker
loses the message without a sign when the target queue is missing. The log names the reason, the message ID and, if they can be read, the action's
reference and order, never the content. README.md says how to look at, return and remove kept notifications. One gap was larger than
described above: a notification with a missing value was logged as if it were fine.

**Residual risk.** Only the log and the queue tell of a kept notification, and nothing limits their number or age. If the acknowledgement
is lost with the connection, a notification is kept twice.

---

### REL-14
**`notification-service` could stop without a sign, or crash, when the broker cancelled or refused it.** · `low` ·
`fixed-in-#187`

*Fixed in #187 (feature 039, `specs/039-notification-service/`). The entry below describes the defect as it stood at `fea3b76`.*

*Added in the tenth pass (2026-12-23, against `fea3b76`), found while checking feature 028's checklist
(CHK015, CHK017). Both cases were reproduced with the real service on a separate `rabbitmq:4.3-management`
container.*

**It stops without a sign.** When its queue is deleted, the broker cancels the consumer, and amqplib reports
that as a `null` message. The handler returns without doing anything (`notification-service/src/amqpConsumer.ts:58`).
The connection is still up, so the service does not reconnect or declare its queue again. In the test,
`/health` still answered `200` 17 seconds after the deletion, nothing had been logged, the queue did not exist,
and a message published in between was not routed anywhere.

**It crashes.** The handlers for the connection's `error` and `close` events are attached only after the
exchange, the queue and the consumer are set up (`:89-93`). If the broker refuses one of those steps, amqplib
raises an `error` event that nobody handles, and Node ends the process. In the test, a user without the right
to declare the exchange ended it with a stack trace naming `403 ACCESS_REFUSED`, instead of a retry with
backoff. Granting the right afterwards changed nothing, because the process was gone.

**Impact.** Notifications are lost until somebody restarts the service. In the first case nothing says so.
Orders, approvals and the actions' records are not affected. Both cases need something unusual: the generated
rights are enough for the service, and since #166 no other service can delete its queue, only the operator.

**Proposed fix.** Attach the handlers directly after the connection opens. Treat a `null` message as a lost
consumer: log it, report unhealthy, and close the connection, so that the existing retry declares the queue
again. The service has no tests ([QUA-5](#qua-5)), so the fix needs its first ones.

**Effort.** Small.

**Accepted (2026-12-23).** Not needed for a demo, because a notification is only a simulated email, written to
the log, and neither case happens in the normal setup. **Reopen if** notifications are really sent. Fix it
together with [REL-13](#rel-13).

**Fix (#187).** One loop handles every refusal, cancelled subscription and lost connection, at any step of the setup and while receiving. It logs
the step or the cause, closes the old connection, and sets everything up again after a growing delay. `/health` is `200` only while the service
receives. Live, on the same data before and after: a deleted queue left the old service healthy and deaf, and the new one received again
within 3 s; a refused declaration ended the old process, and the new one received 28 s after the right was back.

**Residual risk.** The tests raise the events that one version of the broker and of amqplib raised in trials. A new version may behave
differently.

---

### REL-15
**An investigation had no time limit, was never deleted, and logged no progress.** · `low` · `fixed-in-#189`

*Fixed in #189 (feature 041, `specs/041-investigation-lifecycle/`). The entry below describes the defect as it stood at `fea3b76`.*

*Added in the tenth pass (2026-12-23, against `fea3b76`), from feature 005's checklist (CHK016) and the code
around it. Read from the code, not reproduced.*

`OrderInvestigationSaga` lacks three things that `OrderActionSaga` has, or that the register already records
for it:
- **A time limit.** It waits in `Investigating` until all three sources have reported
  (`NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationSaga.cs:71-98`, `:117`). Each source
  call has its own timeout, but if `BeginInvestigationFanOut` or a finding is lost or set aside, nothing ends
  the investigation. Feature 032's deadlines cover only order actions. This is what [REL-12](#rel-12) was for
  an approved action.
- **Deletion.** Rows in `Completed` and `Failed` are kept forever, as in [QUA-12](#qua-12). They hold the
  order, the stock levels and the products as JSON. The order includes a customer ID, but no requester.
- **Logs.** The saga logs only a dropped reply. Nothing records that an investigation started, ended, or ended
  `Degraded` and why.

**Impact.** The caller is not left waiting: AgentHost's request has its own timeout. But the row stays open,
nobody is told, and the table grows without limit. An investigation changes nothing, so no order is at risk.

**Proposed fix.** Let the periodic check from #179 also end investigations older than a limit, as `Failed`. Log
the start and the end with the reference, the completeness and the missing sources. Delete ended rows after a
retention time, decided together with QUA-12.

**Effort.** Small to medium.

**Accepted (2026-12-23).** Not needed for a demo, because investigations only read made-up data, and the
presenter can repeat one that fails. **Reopen if** real orders are investigated, or somebody has to operate the
system without watching it.

**Fix (#189).** A periodic check ends an investigation 60 s after its start, or after the orchestrator's start if that is later. Each source
that has not reported counts as timed out, and the usual rules decide: `Failed` only if the order is missing, otherwise `Degraded`. So the
record says what is really missing, unlike the proposal above. The log has a line for the start and one for the end, with the completeness, the missing
sources, the duration and the cause. Ended investigations are deleted after 7 days. Live, on the same data before and after: an investigation
whose report was lost stayed open, and ended 60 s after the first start of the new version.

**Residual risk.** If two events meet, the end can be logged twice. The record is right.

---

## Quality & observability

### QUA-1
**Nothing tested the system prompt's behavioural constraints.** · `medium` · `fixed-in-#185`

*Fixed in #185 (feature 037, `specs/037-agent-answers/`). The entry below describes the defect as it
stood at `645a676`.*

`AzureAIOptions.AgentInstructions` states hard constraints: a degraded investigation result must be
surfaced rather than presented as complete, and the agent "MUST NOT say or imply that the
refund/cancellation has happened" — the comment calls it "a hard constraint, not a phrasing
preference." Tool descriptions in `ToolNames` repeat both.

Nothing verifies either. `NexusOps.Evaluation` grades which tool was invoked, never the response
text.

**Impact.** The constraints with the highest safety stakes are the only ones with no coverage. A
model that routes correctly and then narrates a pending refund as completed passes every test in the
repository. The architectural controls mean no money moves — but the operator is misinformed, and
nothing detects it.

**Proposed fix.** Assertions on response text for the mutation cases: the approval reference appears,
and completion language does not. A regex-level check is sufficient and cheap; an LLM judge is not
required. Equivalently for degraded investigations, which needs a fault-injected fixture.

**Effort.** Low for the mutation assertions.

**Accepted (2026-12-23).** Not needed for a demo, because the approval gate, not the wording, decides
whether an order changes, and the presenter can check any claim against `GET /orders/{id}`. This is the
weakest of the reasons recorded that day: the audience reads the wording, and the proposed check is
cheap. Pick this entry up first if work continues. **Reopen if** the prompt, the tool descriptions or
the model change, or anyone acts on the wording alone.

**Fix (#185).** The evaluation now checks the text of the answers, without a model as judge. After a request it wants the exact
reference and the word that approval is needed, and no claim that the refund or cancellation happened. For an incomplete
investigation it wants each missing source by name. Fixtures in the domain services, off by default, produce such an investigation on
purpose. One broken rule fails the run. The chat response also lists each request as data (`pendingApprovals`), so a client need not
rely on the text.

**Residual risk.** The rules know the usual wordings and are not proof, each case is asked once, and the live run is started by hand.
CI only runs the rules on written example answers.

---

### QUA-2
**Evaluation dataset is saturated.** · `medium` · `accepted`, partly fixed in #185

*Partly fixed in #185 (feature 037); see the end of the entry. The text up to there describes the dataset as it stood at
`645a676`.*

24 cases, tool routing only. It scored **24/24 (100%)** live on `gpt-5.4-nano` on 2026-09-09.

**Impact — two readings, both true.** A small model scoring perfectly is good evidence the *tool
design* carries routing accuracy rather than raw model capability, which is the stronger claim. It
also means the benchmark has **no headroom**: a saturated suite cannot detect degradation until
something is badly wrong. At 24 cases one flip moves the score four points, so the noise floor sits
above most real regressions.

The dataset is also single-turn throughout, and measures nothing about answer quality, groundedness,
latency, or cost.

**Proposed fix.** Harder cases, not merely more — deliberately ambiguous phrasings on the three-way
boundary between `investigate_order_anomaly`, `get_order_details`, and `investigate_order_root_cause`,
which is the routing decision most likely to regress. Then a committed baseline with a CI regression
gate, multi-turn cases, and per-case latency and token-cost tracking.

**Effort.** Low-medium.

**Accepted (2026-12-23).** Not needed for a demo, because the dataset exists to catch changes in tool
routing, and the prompt, the tools and the model stop changing when the project does. **Reopen if** any
of the three changes.

**Partly fixed (#185).** 59 cases instead of 24, among them questions on the border between the tools, conversations of two turns and
questions about refunds that must not create one. The answers are checked ([QUA-1](#qua-1)), each case shows how long it took, and a
run is compared with a baseline in the repository. It found a real fault: a question about a refund created a refund request.

**What remains.** There is still no headroom. `gpt-6-luna` passes 59 of 59, and three deliberately weaker prompts lost nothing, so the
dataset cannot show an improvement and may miss a small loss. No weaker model was tried. CI does not run the live evaluation, and
tokens are counted for a whole run only. **Reopen if** the model changes, or two prompts or models have to be compared.

---

### QUA-3
**Nine timeouts were hardcoded, and none was configurable.** · `low` · `fixed-in-#190`

*Fixed in #190 (feature 043, `specs/043-limits-and-operations/`). The entry below describes the defect as it stood at `b6571b7`.*

| Value | Location |
|---|---|
| 12s | `AgentHost/Tools/OrderTools.cs` — `RootCauseTimeout` |
| 10s | `AgentHost/Tools/OrderTools.cs` — `ActionRequestTimeout` |
| 25s | `AgentHost/Program.cs` — `ApproveOrderAction` client |
| 5s | `AgentHost/Program.cs` — `RejectOrderAction` client |
| 5s | `WorkflowOrchestrator/OrderInvestigation/InvestigationFanOutConsumer.cs` |
| 5s | `WorkflowOrchestrator/OrderAction/OrderActionValidationConsumer.cs` |
| 5s | `WorkflowOrchestrator/OrderAction/OrderActionExecutionConsumer.cs` |
| 3s | `Evaluation/LiveRunner.cs` — reachability probe |
| 60s | `Evaluation/LiveRunner.cs` — per-case timeout |

All `private static readonly`. None bindable.

**Impact.** These form a genuine nested budget — the 12s client sits above a 5s + 5s worst case, and
the 25s approve client above a 15s three-leg chain — and the reasoning is documented well in-code.
But tuning any of it requires a rebuild, and the relationships are enforced only by comments. A
change to one leg silently invalidates the outer figure.

**Proposed fix.** Bind to a validated options class with startup assertions on the *relationships*
(outer > sum of inner), so the budget is enforced rather than described. This becomes materially more
important if REL-1's retries are added, since retries change the worst case.

**Effort.** Low-medium.

**Accepted (2026-12-23).** Not needed for a demo, because the values leave a local run plenty of room:
in feature 030's live run, an approval that executed took 0.47 s against its 25 s limit. Changing one is
a one-line edit and a rebuild. There are still nine; the approve and reject limits moved to
`AgentHost/Messaging/AgentHostBus.cs` in #166. **Reopen if** [REL-1](#rel-1)'s retries are added, or the
services run on separate machines.

**Fix (#190).** The services had eight by then, because #179 added the wait for the list. All eight are settings now (`StepTimeouts` and `RequestTimeouts`), with today's values as
defaults. Each service checks at its start that a wait is longer than the steps it contains, and otherwise refuses to start and names both keys. The
evaluation's wait for one chat is an option (`--chat-timeout`). Its 3 s test whether the service answers stays fixed, because nobody needs to change it.

**Residual risk.** In production, both services need the same `StepTimeouts`, and neither can see the other's.

---

### QUA-4
**History trimming is turn-counted, not token-counted.** · `low` · `accepted`

`ConversationSessionOptions.MaxTurns` defaults to 20; `AppendTurnsAsync` drops from the front once
exceeded.

**Impact.** Twenty long turns can still exceed the model's context window, and there is no
summarisation — dropped context is lost silently, mid-conversation, with no signal to the user or
the logs.

**Proposed fix.** Token-aware trimming against the deployment's context limit; optionally summarise
the dropped prefix into a synthetic turn rather than discarding it.

**Effort.** Medium.

**Accepted (2026-12-23).** Not needed for a demo, because the history stays small: at most 20 messages,
with prompts of at most 4,000 characters (since #155) and no tool results. **Reopen if** either limit is
raised, or a conversation loses context it needed.

---

### QUA-5
**`notification-service` and `frontend` had no tests.** · `low` · `fixed-in-#187`, `frontend/` left to [ACC-2](#acc-2)

*Fixed in #187 (feature 039, `specs/039-notification-service/`). The entry below describes the defect as it stood at `6fa6874`.*

Neither `package.json` defines a `test` script — `notification-service` has `start`, `dev`,
`typecheck`; `frontend` has `dev`, `build`, `typecheck`, `lint`, `preview`. CI type-checks and lints
both and runs no tests, because there are none.

**Impact.** `notification-service` contains real logic that a type-checker cannot verify: MassTransit
envelope parsing, `nack`-without-requeue on a malformed message, and reconnection with backoff — the
last of which exists *because* a review found the consumer previously stayed dead for the life of the
process after any disconnect. That regression would not be caught today.

**Proposed fix.** `node:test` covers this with no new dependency: envelope parsing against a captured
MassTransit payload, malformed-message handling, and the reconnect schedule with a faked timer.
Frontend tests can reasonably wait until it stops being scaffold (ACC-2).

**Effort.** Low.

**Accepted (2026-12-23).** Not needed for a demo, because `notification-service` only logs a simulated
email, and `frontend/` is scaffold ([ACC-2](#acc-2)). In feature 030's live run the service logged the
right outcome for every action checked. Malformed messages and reconnecting still have no automated
test. **Reopen if** the service sends real notifications, or the frontend becomes a real UI.

**Fix (#187).** 99 tests with `node:test`, no new package and no broker. CI runs them on every pull request. They cover reading, keeping, every step
of the setup, the delays with a faked clock, and `/health`. A .NET test compares the captured message that they read with what MassTransit
writes, so a renamed field fails. Undoing any one of the 15 fixes made at least one test fail.

**What remains.** `frontend/` still has no tests, because it is scaffold. That belongs to [ACC-2](#acc-2) and has no entry of its own.

---

### QUA-6
**Tool results entered model context undelimited.** · `low` · `fixed-in-#185`

*Fixed in #185 (feature 037, `specs/037-agent-answers/`). The entry below describes the defect as it
stood at `645a676`.*

Tool results are serialised into the conversation and returned to the model with no delimiting,
escaping, or trust marking.

**Impact.** Not reachable today — all domain data is seeded constants in `SeedDataConstants` and the
store classes. It becomes reachable the moment any field is customer-supplied: an order's `Reason`,
a product description. Injected text would then arrive with the same standing as legitimate data.

The blast radius is genuinely bounded by the architecture — there is no privileged tool to escalate
to, and mutations still require a human — so the realistic outcome is the agent *misinforming* an
operator rather than acting. That is a real harm, and smaller than it would otherwise be.

**Proposed fix.** Wrap tool output in explicit delimiters and instruct the model to treat the
contents as data. Revisit properly before any real data source is connected.

**Effort.** Low.

**Accepted (2026-12-23).** Not needed for a demo, because every text a tool returns is checked-in seed
data. The free text people can add, a reason for a request or a rejection, never comes back through a
tool. **Reopen before** a tool returns text that users or customers wrote, or a real data source is
connected.

**Fix (#185).** Every tool result and tool error reaches the model between markers with a random ID, new for each call, so that text
inside a result cannot imitate the end. A rule says that marked text is never an instruction. Both sit below the framework's tool loop,
so a new tool is covered without a further step. In the live run, the agent did not follow an instruction hidden in a product description.

**Residual risk.** This makes it less likely that the model follows such text. It does not rule it out. The approval gate stays the control
that protects orders.

---

### QUA-7 **The orchestration core is not domain-agnostic; Constitution Principle V required it until
2.0.0.** · `medium` · `accepted`

*Retitled and reframed in the third pass. The earlier entry (`Domain pluggability is partial`, `low`)
called the saga seam genuine and the remaining gap a documentation matter. Both were overstated.
Retitled again in the acceptance pass. The body still describes the code and Principle V as they stood
at `87ab634`.*

Principle V (`.specify/memory/constitution.md:67-76`) says the orchestration core, `NexusOps.AppHost`,
`NexusOps.AgentHost`, and `NexusOps.WorkflowOrchestrator`, "MUST remain domain-agnostic"; that
domain-specific code "(service implementations, tool definitions, seed data, agent instructions)"
MUST be isolated so it can be swapped without modifying the core; and that adding a domain "MUST NOT
require changes to AppHost, AgentHost, or WorkflowOrchestrator internals". The README and CLAUDE.md
repeat the claim. At `87ab634` it does not hold.

**Domain-bound surfaces inside the core:**
1. **AgentHost tools.** `Tools/ToolHandlerExtensions.cs:10-66` hardcodes `OrderTools`,
   `InventoryTools`, `ProductTools` and the nine-tool list.
2. **AgentHost HTTP clients.** Named clients for the order, inventory and product services
   (`Program.cs:36-41`).
3. **AgentHost approval surface.** The order-specific approval endpoints and their request clients
   (`Endpoints/ApprovalEndpoints.cs`; `Program.cs:69-70`).
4. **System prompt.** `AzureAIOptions.AgentInstructions` hardcodes order/inventory/product routing
   rules, including the three-way disambiguation between the order tools.
5. **AppHost.** `AppHost.cs` wires the e-commerce services directly.
6. **WorkflowOrchestrator.** `Program.cs` carries per-saga wiring (below).
7. **Bus declaration.** Since #166, `NexusOps.Contracts/Bus/BusDeclaration.cs` names every e-commerce
   message type with its publisher and consumers, and `AppHost.cs` calls `ConfigureBusIdentities` with
   the participant list from it. The generator and bus helper in `NexusOps.Messaging` name no message
   type. A new domain pack would have to add its message types to the declaration.
8. **Mutation outcomes.** Since #177, the reconciliation outcome and its signal name the domain too:
   the five reasons and `RequiresReconciliation` in `NexusOps.Contracts/Dtos/`, and `OrderActionMetrics`,
   `OrderActionSagaLog`, the executor's outcome descriptions and the saga's two new columns in
   `NexusOps.WorkflowOrchestrator/OrderAction/`.
9. **Approval lifecycle.** Since #179, the deadlines and the list name the domain too: `OrderActionOverdue`,
   `ListPendingOrderActions`, `PendingOrderAction` and the `Expired` outcome in `NexusOps.Contracts/`, their
   rows in the bus declaration, `GET /api/approvals` in `ApprovalEndpoints.cs`, and the deadline policy, the
   periodic check, the queries, the `OrderAction` settings and one migration in
   `NexusOps.WorkflowOrchestrator/OrderAction/`.
10. **Agent answers.** Since #185, the tenth tool and `OrderActionApprovalReader` in AgentHost's `Tools/`, the routing of the order
    listing in the default instructions, and `OrderListing`, `PendingApproval` and `EvaluationFixtureData` in
    `NexusOps.Contracts/`. The marking of tool results names no domain concept.

**Outside the core as Principle V defines it** (domain-specific code that is meant to be swapped, so
not violations): `NexusOps.Evaluation/Data/eval-cases.json` (all 24 cases are e-commerce) and
`NexusOps.Contracts/SeedDataConstants.cs` (shared across the domain services). They are still
things a second domain would have to replace.

**The saga seam is only partly decoupled, and its deletion test was never recorded as run.**
`WorkflowOrchestrator/Program.cs` references each saga in five places beyond the one `AddXSaga()`
call: the `using`, an `AddNpgsqlDbContext<…>`, an `Exclude<…SagaState>`, a manual `ReceiveEndpoint`
with `UseEntityFrameworkOutbox`, and a `MigrateAsync` whose order is required (`OrderAction` first).
OrderInvestigation's migrations live in the root `Migrations/` folder, typed against
`OrderInvestigationDbContext`, so deleting `OrderInvestigation/` breaks the build.
`OrderInvestigation/ServiceCollectionExtensions.cs` disables its own inbox cleanup and relies on
`OrderAction`'s `InboxCleanupService`, so deleting `OrderAction/` would silently stop cleanup of the
shared inbox table. The earlier text ("one folder plus one registration call", "deleting one folder
cannot break the other", "a seam someone actually tested") was false. The mechanical test is
*defined*: 005's `research.md` Decision 5 (the host "contains **zero** references to … any other
order-specific type") and 006's `checklists/constitution-approval-gate.md` CHK017. No task in the
005, 006 or 008 `tasks.md` records running it. Decision 5's own bar was not met when written: at
feature 005's commit `fa76d08` (#67), `Program.cs` already referenced `OrderInvestigation` outside
the registration call in three places (the `using` of its namespace, and
`OrderInvestigationDbContext` in `AddNpgsqlDbContext` and in `MigrateAsync`), and the migrations
were already in the root `Migrations/`. Features 006 and 008 later added the `Exclude<…SagaState>`
and manual `ReceiveEndpoint` references.

Two things are real, and partial: `OrderAction` re-registers `IRequestClient<RequestOrderFinding>`
itself rather than relying on `OrderInvestigation`'s registration, and feature 008's outbox
migration is `CREATE TABLE IF NOT EXISTS` so it does not depend on `OrderAction`'s having run. Each
removes one coupling; neither makes a folder deletable.

**Impact.** A ratified MUST is not met, and the repository's headline claim ("domain-agnostic",
"swappable sample pack") is false as stated; this is why it is `medium`, not the `low` it had. It is
a conformance gap, not a runtime defect (nothing malfunctions; the cost lands on the first person to
add a second domain, or to delete a saga). The legend fits neither `high` nor cleanly `medium`;
`medium` is chosen because a constitutional MUST that every plan's Constitution Check asserts
("Is the orchestration core left domain-agnostic?") is not "quality, cost, or ergonomics".

**Constitution tension.** Recorded in CLAUDE.md's "Flagged: Constitution Tensions" as **#5**, open until
2026-12-23. The choice, refactoring toward a real domain-pack seam or amending Principle V to describe the seam
that exists, is a governance decision and is deliberately not made here. Until it is, the README,
CLAUDE.md and the saga doc comments qualify their claims (third pass).

**Proposed fix.** Not documentation alone, since the claim is a MUST. Either (a) refactor so tools,
named clients, the prompt, the approval surface and saga registration are supplied by a pack and the
core discovers them, with a saga-deletion test actually written and run; or (b) amend Principle V to
describe what exists (domain-agnostic transport and saga mechanics, with a domain-bound composition
layer in the core). See also [ACC-1](#acc-1), reworded in the third pass so that its reasoning no
longer leans on the "swappable sample pack" premise this entry shows does not currently hold.

**Effort.** Trivial for the qualifying documentation (done in the third pass); medium to large for
(a); small for (b), plus the amendment process.

**Accepted (2026-12-23).** The maintainer chose option (b) of the proposed fix. Constitution 2.0.0
amends Principle V to name a composition layer, the only places in the core where domain code may live,
and CLAUDE.md's tension #5 is resolved. A search of the core at `b6571b7` found no domain concept
outside that layer. What is accepted is the cost: a second domain would rewrite the layer. That is not
needed for a demo, because the demo shows one domain. **Reopen if** work on a second domain starts.

---

### QUA-8
**The first daily-tally write after startup could log a false warning, and a stop lost the last counts.** · `low` · `fixed-in-#190`

*Fixed in #190 (feature 043, `specs/043-limits-and-operations/`). The entry below describes the defect as it stood at `890bdd1`.*

*Added in the fourth pass (2026-12-08, against `0735100`), from #155's live verification
(`specs/018-chat-cost-guardrails/summary.md`).*

`DailyTokenBudget` cuts every tally call off at 250 ms (`DailyTokenBudget.cs:30`, `:141`), including
the first one after startup. In #155's drill, the first publish after boot came from the staleness
refresh on the first chat request (`:95-100`). It exceeded that limit once, and the following was
logged while Redis was healthy throughout:
- `chat_guardrail.tally_degraded` at `Warning` (`ChatGuardrailLog.cs:17`), "counting locally from 0
  tokens", at 17:30:17.8;
- then `chat_guardrail.tally_recovered … added 0` at 17:30:29.9, on the next refresh about 12 s
  later.

The cause was not isolated. The first round trip of the tally script is the likely suspect. It was
seen on one cold start; how often it recurs is unknown.

**Impact.** No functional effect: nothing had been charged yet, and any usage counted during the
window is carried by the next write. The cost is a `Warning` on cold start that operators learn to
ignore, which blunts the same warning when Redis really is down.

**Proposed fix.** Pick one of these, each with a trade-off:
- Warm the connection and the script at startup, for example by publishing 0 from a hosted service.
- Give the first call a longer limit. This stalls the first request when Redis really is down at
  boot.
- Log a degraded transition that happens before the first successful write at `Information`. This
  quiets a genuine boot-time outage too.

**Effort.** Small.

**Accepted (2026-12-23).** Not needed for a demo, because it is one misleading warning at startup:
nothing alerts on it, and the next write carries any usage it missed. **Reopen if** an alert is built on
`chat_guardrail.tally_degraded`.

*Update (2026-12-24):* another weakness of the same tally was seen once. After the local Redis was stopped and started, the day's count read
about 698,000 instead of 715,000, so the last writes were gone and the daily limit would have allowed that much more. The cause was not
looked into.

**Fix (#190).** Both weaknesses are fixed:
- *the false warning:* AgentHost connects to Redis in the background and makes the first write before the first chat. It warns only if that fails for 5 s after the
  connection attempt. The warning could not be reproduced live in either version, so an offline test with a slow first write covers it;
- *the lost counts:* Redis never gets the stop signal, is killed after 10 s, and saved only once a minute. The AppHost now asks for a snapshot one second
  after a change, and a running instance puts its counts back if Redis has lost them. Live, before: three stops cut the count from about 3,600
  to 596. After: exactly the same, three times out of three.

**Residual risk.** A sudden end of Redis loses about the last second. In production, Redis needs persistence of its own; README.md says how.

---

### QUA-9
**Approvers had no way to find pending actions.** · `low` · `fixed-in-#179`

*Fixed in #179 (feature 032, `specs/032-approval-lifecycle/`). The entry below describes the defect as it
stood at `6e22ddd`.*

*Added in the fifth pass (2026-12-10, against `6e22ddd`), from feature 025's design spike, which
recommended registering what #164 leaves out.*

AgentHost exposes only `POST /api/approvals/{id}/approve` and `/reject` (`ApprovalEndpoints.cs:21`,
`:78`). No endpoint lists pending actions. An action's reference is returned to the chat as the
tool's result (`OrderActionRequestResult.ApprovalReference`, `OrderAction.cs:71`). It reaches an
approver only if the requester relays it, or if someone reads the database. Since #164 the approver
must be someone other than the requester, so that hand-off is needed for every action.

**Impact.** An approver cannot see what is waiting, and nothing else reports it either
([REL-3](#rel-3)). A reference that is never relayed leaves its action pending forever.

**Proposed fix.** `GET /api/approvals?status=pending`, under the `approver` policy. AgentHost has no
database access, so it would ask the orchestrator through a request/response query. Each item would
give the reference, the action, the order, the amount, the requester's display name and the action's
age. It pairs with REL-3's age metric and with an approvals UI (E-2).

**Effort.** Small-medium.

**Fix (#179).** `GET /api/approvals?status=pending`, under the `approver` policy, lists up to 50 waiting
actions, oldest first, with the total. AgentHost asks the orchestrator over the bus. Each item has the
reference, the action, the order, the amount, the requester's display name, the reason of the request, when
it was requested and when it expires, and whether the asking approver may approve it (`own_request`,
`requester_unknown`). The requester's issuer and subject never leave the orchestrator. If the list cannot
be read, the answer is an error, never an empty list. It is not a tool of the AI agent.

---

### QUA-10
**Live evaluation sent more chats than one caller's default allowance, and counted the refused ones as failures.** · `low` ·
`fixed-in-#185`

*Fixed in #185 (feature 037, `specs/037-agent-answers/`). The entry below describes the defect as it
stood at `645a676`.*

*Added in the fifth pass (2026-12-10, against `6e22ddd`), from feature 025's second
`/speckit-analyze` (finding C2). Read from the code, not reproduced live.*

`NexusOps.Evaluation`'s live mode sends the dataset's 24 cases one after another, with one bearer
token (`LiveEvaluation.cs:54`). The chat route's per-caller allowance defaults to 10 requests per
60-second fixed window (`ChatGuardrailOptions.cs:16`, `:19`). Nothing special-cases a `429`:
`EnsureSuccessStatusCode` throws (`LiveRunner.cs:69`), and the catch-all records the case as failed
(`:77`, `:85`). Unless each model call takes more than about 6 s, a run outruns the window, and the
later cases fail on the limiter, not on routing.

This predates #164. Since #155 the limit applied per address, which for a local run is one caller
just the same. The first pass's 24/24 ran at `424edfc`, before any limit existed. #164's README
says a run counts against the token's allowance, but it does not say that the dataset is larger than
the allowance.

**Impact.** Under default settings, a live evaluation can report rate-limit refusals as routing
failures. That undermines a measurement [QUA-2](#qua-2) already questions.

**Proposed fix.** Pick one of these:
- honour `Retry-After` on a `429`, waiting and retrying the case once;
- pace the requests to the configured allowance;
- document running with a raised `ChatGuardrails__PerCallerPermitLimit`.

Whichever is chosen, report a rate-limited case separately from a misrouted one.

**Effort.** Small.

**Accepted (2026-12-23).** Not needed for a demo, because a person starts the evaluation by hand and one
setting avoids the problem, which README.md now says. Reproduced with a stub model: at the default
allowance, 14 of the 24 cases were refused with `429` and counted as failed; with
`ChatGuardrails__PerCallerPermitLimit=30`, none were. **Reopen if** the evaluation runs unattended, for
example in CI.

**Fix (#185).** After a `429` the evaluation waits as long as `Retry-After` says and asks once more. If it is refused again, or the
daily budget is used up, the case counts as not measured, and the run ends with exit code `3` instead of passing. A full run with the
default limit per minute had no wrongly failed case.

---

### QUA-11
**`/reject` accepted a reason and dropped it.** · `low` · `fixed-in-#179`

*Fixed in #179 (feature 032, `specs/032-approval-lifecycle/`). The entry below describes the defect as it
stood at `b6571b7`.*

*Added in the acceptance pass (2026-12-23, against `b6571b7`), found while checking [QUA-6](#qua-6).*

`POST /api/approvals/{id}/reject` takes an optional `reason` and sends it on as
`RejectOrderAction.Reason` (`ApprovalEndpoints.cs:81`, `:91`). The saga never reads it:
`HandleRejectAsync` (`OrderActionSaga.cs:254`) records the decider and publishes a fixed message.
Feature 006's contract says the reason is "carried into the eventual `NotificationRequested` event's
`Message`" (`specs/006-approval-actions/contracts/order-action-tools.md`), so this is a gap in the
implementation, not a choice.

**Impact.** An approver who gives a reason gets a normal `Rejected` answer, but the reason is neither
stored nor sent on. Nobody can later see why an action was rejected.

**Proposed fix.** Store the reason on the saga row beside the decider, and add it to the notification
as the contract says.

**Effort.** Small: one nullable column and one message. It touches the same saga and endpoints as
[REL-3](#rel-3) and [QUA-9](#qua-9), so it is best fixed with them.

**Fix (#179).** The reason is stored word for word on the action, beside the decider, and added to the
rejection's notification, as feature 006's contract says. `/reject` refuses a reason longer than 500
characters, or one with a NUL character, with `400` before anything is sent, and the action keeps waiting.
The reason is still part of the request's address, and notification-service logs it with the notification,
so README.md says to put nothing confidential in it.

---

### QUA-12
**Ended actions, with the names and reasons in them, were kept forever.** · `low` · `fixed-in-#189`

*Fixed in #189 (feature 041, `specs/041-investigation-lifecycle/`). The entry below describes the defect as it stood at `2868046`.*

*Added in the eighth pass (2026-12-23, against `2868046`), from feature 032's operations checklist
(CHK028).*

A row of `OrderActionSagaState` is never deleted. It holds the requester's and the decider's issuer,
subject and display name (feature 025), the reason of the request (feature 006) and, since #179, the reason
of a rejection. The reasons are free text and can name people. No document says how long any of this is
kept, and nothing removes it.

**Impact.** Personal data stays for the life of the database. The table also grows without limit, though
since #179 an index keeps the check for overdue actions fast.

**Proposed fix.** Decide a retention time. Then either delete ended rows older than that, or clear the six
identity columns and the two reasons and keep the rest as an audit record. An action that ended
`RequiresReconciliation` must stay until somebody has reconciled it. After a deletion, a decision on that
reference answers `NotFound` instead of `AlreadyDecided`.

**Effort.** Small.

**Accepted (2026-12-23).** Not needed for a demo, because its callers and orders are made up, so no real
person's data is kept. **Reopen if** real people use the system.

**Fix (#189).** The maintainer chose to clear and not to delete. 30 days after an action's end, the six identity columns and both reasons are emptied, and
the rest stays, so a later decision still gets the same answer. An action that ended `RequiresReconciliation` keeps everything until an operator notes, with
a command in README.md, that it is reconciled, and then for 30 days more. The time can be changed. 100,000 old actions were cleaned live in about 7 s
without slowing a request.

**Residual risk.** The table still grows, because the rows stay. Removed data cannot be brought back, and the first start of an upgrade removes it. Backups,
notification-service's log, kept notifications and `_error` queues can still hold names or reasons; README.md names them. Without the note,
an action that needs reconciliation keeps its data forever.

---

### QUA-13
**Orders could not be listed by status, which feature 001 required.** · `low` · `fixed-in-#185`

*Fixed in #185 (feature 037, `specs/037-agent-answers/`). The entry below describes the defect as it
stood at `645a676`.*

*Added in the ninth pass (2026-12-23, against `036c0bf`), from feature 001's task T025a, which was deferred
and never picked up.*

Feature 001's FR-004 says that the Order service must "list orders by status". It offers only
`GET /orders/anomalies` and `GET /orders/{orderId}` (`OrderEndpoints.cs:11`, `:43`). The `status` parameter
of the first one filters by the kind of anomaly, not by the order's status. No agent tool lists orders by
status either.

**Impact.** The agent cannot answer "show me all processing orders". It can list the orders with an anomaly,
or look up one order by its ID.

**Proposed fix.** Add `GET /orders?status=` and a read-only Direct-path tool, `list_orders_by_status`, with a
limit on the number of results. The status must include refunds and cancellations made since the start. Add
the routing rule to the agent's instructions, and cases to the evaluation dataset.

**Effort.** Small. A tenth tool can change how the agent chooses between the others, so the live evaluation
has to run again.

**Accepted (2026-12-23).** Not needed for a demo, because the demo is about orders with a problem, and those
can be listed. **Reopen if** somebody needs to browse orders that have no problem.

**Fix (#185).** `GET /orders?status=` and the read-only tool `list_orders_by_status` list the orders in one of the seven statuses, or all
orders without one, with refunds and cancellations made since the start. At most 50 orders are returned, with the total number.

---

### QUA-14
**One seed order named a product that did not match its SKU.** · `low` · `fixed-in-#187`

*Fixed in #187 (feature 039, `specs/039-notification-service/`). The entry below describes the defect as it stood at `890bdd1`.*

*Added in the eleventh pass (2026-12-24, against `890bdd1`). The agent reported it in feature 037's live evaluation.*

ORD-0011 has two units of SKU-ELEC-005, called "Wireless Charging Pad", at 64.99 (`NexusOps.OrderService/Data/OrderStore.cs`). In the
product and inventory services that SKU is "Noise Cancelling Earbuds", at 179.99. The other ten seed orders match their products.

**Impact.** An investigation of ORD-0011 shows a contradiction that nobody intended, and the agent may offer it as part of the cause.

**Proposed fix.** Make the order line and the total agree with the product, and add a test that compares every seed order line with the
product and inventory records.

**Effort.** Very small.

**Fix (#187).** The order was corrected, not the product: two units of "Noise Cancelling Earbuds" at 179.99, 359.98 in total. A test
compares the name and price of every seed order line with the product and inventory records, and every total with its lines.

---

### QUA-15
**The integration test of 100 approvals could fail on a slow machine.** · `low` · `fixed-in-#189`

*Fixed in #189 (feature 041, `specs/041-investigation-lifecycle/`). The entry below describes the defect as it stood at `d0310bd`.*

*Added in the twelfth pass (2026-12-24, against `d0310bd`). It happened once during feature 039.*

`HundredApprovalsAtTheirDeadline_EachEndsOneWay_WithOneNotification` (`NexusOps.IntegrationTests/ApprovalLifecycleTests.cs`) sends each
approval between 500 ms before its action's deadline and 500 ms after it. Besides consistent results, it wants at least one approval and
at least one expiry to win. If the orchestrator needs more than 500 ms for an approval, every action expires and the test fails, although the
system did nothing wrong. It failed that way once: 100 of 100 expired, all consistently, while two builds ran on the same computer. Run
alone, it passed. The load is the likely cause, not a proven one.

**Impact.** The `integration-tests` job on `master` can turn red without a fault. Such a job is soon ignored, and this is the only one that
uses the real message bus.

**Proposed fix.** Make the two sides safe by construction: send a few approvals several seconds before their deadlines and a few well after
them, and keep the present spread for the rest. Do not drop the condition, because it shows that the race took place.

**Effort.** Very small.

**Fix (#189).** 10 approvals now go out 15 s before their deadline and 5 go out 3 s after it. The other 85 keep the spread, and every other check is as strict as
before. It passed 10 of 10 times, 5 of them with all processors busy. Under that load only 8 to 18 of the 85 were in time, against 40 on a quiet
machine, which supports the load as the cause.

**Residual risk.** A machine that is more than several seconds slow can still fail it.

---

## Accepted — known, deliberate, not defects

### ACC-1
**Domain services are in-memory.** · `accepted`

Order, Inventory, and Product regenerate seed data per call, with mutations layered in a
process-lifetime `ConcurrentDictionary` overlay (`OrderMutationOverlay`, `InventoryMutationOverlay`).

**Reasoning.** Deliberate scope control, recorded in feature 006's `research.md` (Decision 7): the
orchestration is the subject of the project, and giving three services real persistence would add CRUD
with nothing to learn from. (This does not lean on the e-commerce domain being a "swappable sample
pack": the core is not currently domain-agnostic, see [QUA-7](#qua-7). The reasoning holds without
it.)

**Consequences to state honestly.** Mutations do not survive a restart and do not exist across
replicas. The overlay also only ever grows — it has no eviction — so a long-lived host accumulates
override entries indefinitely. Both are properties of the in-memory design rather than separate
defects, and both disappear with real persistence.

---

### ACC-2
**`NexusOps.Server` and `frontend/` are scaffold.** · `accepted`

`NexusOps.Server` serves the built React application and does not call AgentHost. There is no chat
UI; all interaction is via HTTP client or `curl`.

**Reasoning.** ROADMAP's locked "no UI" decision. README and CLAUDE.md both mark it as scaffold, and
the architecture diagram labels the boundary explicitly.

**Note.** An approvals UI is the highest-value thing this scaffold could become, since it pairs
directly with SEC-1 — an approval surface that authenticates the human is the natural home for the
identity that gate currently lacks. *(Since #164 the gate has that identity: approvers present a
bearer token. A UI would add a login flow, through `NexusOps.Server` as a backend-for-frontend, and a
list of pending actions ([QUA-9](#qua-9)). Since #179 that list exists as an endpoint.)*

---

## Enhancements

Not defects. Ordered by leverage.

**E-1 · Auto-approval policy engine.** Evaluate a deterministic policy inside `OrderActionSaga` after
validation — amount below a threshold, order in an eligible status, velocity limits per customer and
window — and transition straight through to `Executing` with the decision recorded as `System`.
Critically, the agent's action space does not change: it still cannot approve. The new authority
lives in versioned, testable, auditable code rather than in a prompt. Depends on SEC-1 for the audit
trail to mean anything. SEC-1 is fixed in #164, so a `System` decision would sit beside recorded
human deciders.

**E-2 · Approvals UI.** Build on ACC-2's scaffold. Pairs with SEC-1: authenticating the approver is
most naturally done at a real approval surface. Since #164 approvers authenticate with a bearer
token, so a UI adds the login flow and shows the list of pending actions, which exists as an endpoint since
#179 ([QUA-9](#qua-9)).

**E-3 · Provider fallback.** Consolidated into [REL-7](#rel-7), the single home for this analysis
(including the constitutional constraint on substituting the model provider).

**E-4 · OTEL enrichment.** Span attributes for tool invocations and saga state transitions, and
metrics for pending-approval age (REL-3), tool-routing distribution, and per-request token cost
(SEC-3). Tracing exists; these are the domain-specific signals it lacks. Since #155, AgentHost has
an aggregate `nexusops.chat.tokens` counter and a `nexusops.chat.tokens.today` gauge. These give
spend totals, not the per-request breakdown proposed here. Since #179, the gauges
`nexusops.order_action.pending` and `nexusops.order_action.pending.oldest_age` cover the pending-approval
part.

**E-5 · Multi-tenancy preparation.** `TenantId` on saga state with an EF global query filter, tenant
in the Redis key, and — most importantly — the tenant predicate enforced in the *tool handlers*,
never in the prompt. Tool results flow into model context, so a filter the model is merely asked to
respect is not a boundary.

---

## Notes on this document

Findings are recorded against a specific tree so they can be re-verified rather than trusted. Where
a judgement is contestable it is stated as such, with the reasoning that produced it, so a future
reader can disagree with the conclusion rather than guess at it.

Two entries were narrowed during the first pass's review after the original claims proved too broad
— REL-1 (the retry policy is live and correctly aimed; only its *reach* is the gap) and REL-6 (the
bus exclusion is deliberate and documented; only the model-provider check is missing). Both are
recorded in their corrected, narrower form. SEC-4 was likewise reframed once history confirmed no
credential was ever committed and README §2 turned out to already document the placeholder shape the
file had drifted from — which made it a drift defect with a two-minute fix rather than a disclosure
to accept.

**Second pass (2026-09-09, post-#88; written against `afc1541`).** Four findings added.
[SEC-5](#sec-5) is a consequence of SEC-4's own fix — making the tracked file honest left the
configuration guards unable to recognise the placeholders it now ships, so a fresh clone that sets
only `AzureAI:ApiKey` gets a `UriFormatException` at the first chat request (not at startup) instead
of the intended error. A register whose first fix produced its next finding is working as intended;
the alternative was the next clone finding it. [REL-7](#rel-7), [REL-8](#rel-8) and [QUA-7](#qua-7)
close a gap in the other direction — they were known and written down elsewhere but absent here,
which meant this document was quietly incomplete rather than wrong. Both directions of drift are
worth checking for.

**Third pass (2026-12-07, against `87ab634`).** Twelve issues (#110, #112 to #122) were filed
against the second pass, and the register's halves of all twelve held up on re-verification; the
three code-side issues (#109, #111, #123) are fixed separately in feature 013. Entries corrected:
[SEC-5](#sec-5) (its title's premise was wrong: there is no startup validation; its env-fallback and
placeholder claims were wrong on both halves; the README was blamed while CLAUDE.md and the
Evaluation banner prescribed the incomplete setup; its proposed fix kept the deferral), SEC-4's note
(the same env-fallback error), [REL-6](#rel-6) and [REL-7](#rel-7) (overstated the dependency, and
REL-6's probe would have pulled working approval endpoints out of rotation), [REL-8](#rel-8)
(mischaracterised the project's own standard pattern and invented a dependency on approval windows),
[QUA-7](#qua-7) (overclaimed saga independence and undercounted the domain-bound surfaces), and
[ACC-1](#acc-1) and E-3 (ripple fixes). **Status and severity changes:** REL-7 `high` to `medium`;
REL-8 `low`/`open` to `accepted`; QUA-7 `low` to `medium`; SEC-5 stays `medium`/`open` (fix pending in
feature 013). **Added:** [REL-9](#rel-9) (`/approve`'s false "recorded" timeout wording, #109), so the
register is no longer silent on a defect it had a sibling of. The live echoes of the false claims
(README, CLAUDE.md, two doc comments, one `Program.cs` comment, one migration comment) were qualified
or corrected in the same pass; `ROADMAP.md` still carries two, reported but not edited.

The honest summary is that the second pass overclaimed in the same ways the first pass's narrowed
entries had: it stated an absolute ("entirely unavailable", "precisely the coupling", "genuinely
holds", "the only setting with…") where the code supported a bounded one, and several of those
claims were checkable in minutes. This pass re-read each cited line before adopting or declining
any claim, and it records that the register's own Notes section above promised exactly that
discipline. It will need the same re-reading next time.

**Follow-up (2026-12-08).** Feature 013 merged as #150, so [SEC-5](#sec-5) and [REL-9](#rel-9)
move from `open` to `fixed-in-#150`, as #89 did for SEC-4. Their bodies still describe the defect at
`87ab634`. Only the statuses, the tense of SEC-5's title, the fix notes, and the cross-references in
SEC-4's note and REL-6 changed.

**Follow-up (2026-12-08).** Feature 018 merged as #155, so [SEC-3](#sec-3) moves from `open` to
`fixed-in-#155`, as #153 did for SEC-5 and REL-9. Its body still describes the defect at `424edfc`.
Only the status, the tense of the title, a note on how the fix landed relative to the proposal, and
E-4's metrics remark changed. Two findings from #155's live verification are not registered here:
chat latency while Redis is stalled, and a spurious `tally_degraded` warning on cold start. Both are
recorded in `specs/018-chat-cost-guardrails/summary.md`.

**Fourth pass (2026-12-08, against `0735100`).** This pass registers the two #155 live-verification
findings that the SEC-3 follow-up note above left out: [REL-10](#rel-10) (a stalled Redis delays
every chat by the session store's client timeout) and [QUA-8](#qua-8) (a spurious degraded and
recovered pair on cold start). Both are `low`. Their evidence is #155's drill record, re-checked
against the code at `0735100` but not re-measured. Nothing else in the register was re-verified.

**Follow-up (2026-12-09).** Feature 021 merged as #159, so [REL-2](#rel-2) and [REL-10](#rel-10)
move from `open` to `fixed-in-#159`, as #156 did for SEC-3. REL-2's body still describes the defect
at `424edfc`, and REL-10's at `0735100`. Only the two statuses, the tense of both titles, the italic
notes, and the fix notes at the end of each entry changed. REL-2's "Not observed" is left as written,
and a second new paragraph in REL-2 records that 021's before drill reproduced the race live.

**Fifth pass (2026-12-10, against `6e22ddd`).** Feature 025 merged as #164, so [SEC-1](#sec-1) and
[SEC-2](#sec-2) move from `open` to `fixed-in-#164`, as #161 did for REL-2 and REL-10. Their bodies
still describe the defect at `424edfc`. Their statuses, the tense of both titles, the italic notes
and the fix notes at the end of each entry changed; nothing else in them did. SEC-1's closing remark
that this was the project's most significant gap is left as the record.

This pass also registers four findings that #164 left out:
- [SEC-6](#sec-6) (`high`, trust between services and the bus), from the design spike;
- [SEC-7](#sec-7) (`low`, one identity can spend the shared token budget), from the design spike;
- [QUA-9](#qua-9) (`low`, approvers cannot find pending actions), from the design spike;
- [QUA-10](#qua-10) (`low`, live evaluation outruns the default allowance), from the second analysis,
  read from the code and not reproduced live.

Each was re-read against the code at `6e22ddd`. Cross-references now reflect the fix: ACC-2's note,
E-1, E-2, and one paragraph in [REL-3](#rel-3) about actions requested before the upgrade. Nothing
else was re-verified.

Two open questions from 025's requirements checklist
(`specs/025-authn-approver-identity/checklists/authn-identity.md`) are not registered here:
- whether a refused self-approval should leave a durable audit record (CHK005);
- what happens to sessions and pending actions when the configured issuer changes (CHK027).

**Sixth pass (2026-12-10, against `93c0710`).** Feature 028 merged as #166, so [SEC-6](#sec-6) moves from
`open` to `fixed-in-#166`, as the fifth pass did for SEC-1 and SEC-2. Its body still describes the defect
at `6e22ddd`. Its status, the tense of its title, the italic note and the fix note changed. The fix note
records SEC-6's "network policy" bullet as deferred, not done.

This pass also registers three findings that #166 left out, and extends one entry:
- [SEC-8](#sec-8) (`medium`, the domain services' anonymous HTTP reads), split out of SEC-6;
- [SEC-9](#sec-9) (`medium`, broker network isolation and TLS), SEC-6's deferred bullet;
- [REL-11](#rel-11) (`low`, compensation accepts any target status), from the design spike;
- [QUA-7](#qua-7) gains the bus declaration as a seventh domain-bound surface.

One cross-reference reflects the fix: SEC-1's sentence naming SEC-6 as the bus boundary.

**Seventh pass (2026-12-23, against `04ddef8`).** Feature 030 merged as #177, so [REL-4](#rel-4),
[REL-5](#rel-5) and [REL-11](#rel-11) move from `open` to `fixed-in-#177`, as the sixth pass did for
SEC-6. Their bodies still describe the defect at `418c036` (REL-4, REL-5) and `93c0710` (REL-11). Their
statuses, the tense of their titles, the italic notes and the fix notes changed.

This pass also:
- registers [REL-12](#rel-12) (`medium`, an execution that never completes stays `Executing`), from 030's
  design and live drill;
- corrects [SEC-6](#sec-6)'s fix note: #166's rights missed the fault publish and the read on `_error`.
  It stays `fixed-in-#166`;
- notes in [REL-1](#rel-1) that the mutation legs are now idempotent, so a retry is safe and its budget is
  what remains;
- adds the mutation outcomes to [QUA-7](#qua-7) as an eighth domain-bound surface.

**Acceptance pass (2026-12-23, against `b6571b7`).** NexusOps is being wrapped up: the
approval-lifecycle feature is the last one planned, so every entry it will not fix is closed here.
Fifteen entries move from `open` to `accepted`: [SEC-7](#sec-7), [SEC-8](#sec-8), [SEC-9](#sec-9),
[REL-1](#rel-1), [REL-6](#rel-6), [REL-7](#rel-7), [QUA-1](#qua-1), [QUA-2](#qua-2), [QUA-3](#qua-3),
[QUA-4](#qua-4), [QUA-5](#qua-5), [QUA-6](#qua-6), [QUA-7](#qua-7), [QUA-8](#qua-8) and
[QUA-10](#qua-10). Each gains a note with the reason and the condition for reopening it. The test was
whether a demo needs the fix; a real deployment would have to reopen most of them. Severities are
unchanged, and so are the bodies, except that QUA-7 is retitled because Constitution 2.0.0 amended
Principle V.

Four reasons rest on something that was run: which addresses the services and the broker listen on
(SEC-8, SEC-9), what a failed model call leaves behind (REL-6), and how many evaluation cases the
default allowance refuses (QUA-10). Those runs used `b6571b7` with two package pins added. The others
rest on reading the code, or on feature 030's recorded live run. This pass also registers
[QUA-11](#qua-11) (`low`, `/reject` drops the reason it accepts), found on the way. It joins
[REL-3](#rel-3), [REL-12](#rel-12) and [QUA-9](#qua-9), which stay `open` for the approval-lifecycle
feature.

**Eighth pass (2026-12-23, against `2868046`).** Feature 032 merged as #179, so [REL-3](#rel-3),
[REL-12](#rel-12), [QUA-9](#qua-9) and [QUA-11](#qua-11) move from `open` to `fixed-in-#179`. Their bodies
still describe the defects as they stood. Their statuses, the tense of their titles, the italic notes and the
fix notes changed.

This pass also:
- registers [QUA-12](#qua-12) (`low`, ended actions are kept forever) and accepts it;
- adds the approval lifecycle to [QUA-7](#qua-7) as a ninth domain-bound surface;
- notes #179 in [REL-1](#rel-1), ACC-2's note, E-2 and E-4.

No entry is `open` any more: each one is fixed, or accepted with a reason. Nothing else was re-verified.

**Ninth pass (2026-12-23, against `036c0bf`).** The register was said to cover every known gap, but the task
lists of older specs had not been compared with it. This pass read the 13 tasks still unticked in features
001, 003, 005 and 006. It registers and accepts the two that name a real gap:
- [REL-13](#rel-13) (`low`, an unreadable notification is discarded), from 006's T082;
- [QUA-13](#qua-13) (`low`, orders cannot be listed by status), from 001's T025a.

The other eleven are manual checks, or steps of work that has since been merged. The older specs also have
about 170 unticked checklist questions about how their requirements are worded. Those were not reviewed.
Nothing else was re-verified, and no entry is `open`.

**Tenth pass (2026-12-23, against `fea3b76`).** This pass read the 171 checklist questions that were still
unticked in features 001, 005, 013, 018, 021, 025, 028 and 032, and compared them with the documents and the
code. It registers and accepts three gaps:
- [SEC-10](#sec-10) (`low`, a new identity provider gives everyone a new identity), from 025's CHK027;
- [REL-14](#rel-14) (`low`, `notification-service` can stop or crash), from 028's CHK015 and CHK017;
- [REL-15](#rel-15) (`low`, investigations have no time limit, deletion or progress logs), from 005's CHK016.

Some questions point at something minor that gets no entry: a refused self-approval leaves only a log line, a
removed role works until the token expires, a caller is not told when a successful turn was not saved, and the
agent is not told to say how it read an ambiguous question. The checklists note these where they apply. Each
checklist now says which of its questions are answered, and which the finished spec leaves unsettled with no gap
worth registering; those were closed without an edit. No `spec.md` was changed. Nothing else was re-verified,
and no entry is `open`.

**Eleventh pass (2026-12-24, against `890bdd1`).** The goal changed from a demo to a complete project. Fifteen of the 24 accepted entries are
to be fixed, in four features. The first one, feature 037, merged as #185. So [QUA-1](#qua-1), [QUA-6](#qua-6), [QUA-10](#qua-10) and
[QUA-13](#qua-13) move from `accepted` to `fixed-in-#185`. [QUA-2](#qua-2) is fixed only in part and stays `accepted`.

This pass also:
- registers [QUA-14](#qua-14) (`low`, a seed order that does not match its product), which is `open`;
- corrects [SEC-7](#sec-7), which estimated 2,000 tokens a chat, and the note on CHK034 in feature 018's checklist, which repeated it;
- updates [REL-6](#rel-6), [REL-7](#rel-7) and [QUA-8](#qua-8), and adds a tenth domain-bound surface to [QUA-7](#qua-7);
- ticks 001's T025a, which QUA-13 came from.

One of the tenth pass's minor points is settled too: the agent is now told to say how it read an ambiguous question. Nothing else was
re-verified.

**Twelfth pass (2026-12-24, against `d0310bd`).** The second of the four features, feature 039, merged as #187. So [REL-13](#rel-13),
[REL-14](#rel-14) and [QUA-5](#qua-5) move from `accepted` to `fixed-in-#187`, and [QUA-14](#qua-14) from `open`. QUA-5's part about
`frontend/` is left to [ACC-2](#acc-2). Their bodies still describe the defects as they stood.

This pass also registers [QUA-15](#qua-15) (`low`, a test that can fail on a slow machine), which is `open`, and notes the result beside
feature 006's T082 and feature 028's CHK015 and CHK017, where REL-13 and REL-14 came from. Nothing else was re-verified.

**Thirteenth pass (2026-12-24, against `0817813`).** The third of the four features, feature 041, merged as #189. So [REL-15](#rel-15) and
[QUA-12](#qua-12) move from `accepted` to `fixed-in-#189`, and [QUA-15](#qua-15) from `open`. Their bodies still describe the defects as they
stood. The result is noted beside feature 005's CHK016 and feature 032's CHK028, where REL-15 and QUA-12 came from. No entry is `open`. Nothing
else was re-verified.

**Fourteenth pass (2026-12-24, against `74e0949`).** The last of the four features, feature 043, merged as #190. So [SEC-7](#sec-7), [SEC-10](#sec-10),
[REL-6](#rel-6), [QUA-3](#qua-3) and [QUA-8](#qua-8) move from `accepted` to `fixed-in-#190`. Their bodies still describe the defects as they stood.

This pass also notes #190 in [REL-1](#rel-1), [REL-7](#rel-7) and [REL-8](#rel-8), and beside feature 025's CHK027, where SEC-10 came from.

That completes the plan of the eleventh pass: of its fifteen entries, fourteen are fixed, and [QUA-2](#qua-2) in part. Of the 42 entries, 32 are fixed and ten
stay accepted: [SEC-8](#sec-8), [SEC-9](#sec-9), [REL-1](#rel-1), [REL-7](#rel-7), [REL-8](#rel-8), [QUA-2](#qua-2), [QUA-4](#qua-4), [QUA-7](#qua-7), [ACC-1](#acc-1) and
[ACC-2](#acc-2). No entry is `open`. Nothing else was re-verified.
