# Implementation Plan: Caller Authentication, Approver Identity and Session Ownership

**Branch**: `025-authn-approver-identity` | **Date**: 2026-12-09 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/025-authn-approver-identity/spec.md`

## Summary

This closes ISSUES.md SEC-1 (no authentication, no decider, no separation of duties) and SEC-2 (sessions
are bearer tokens). It is delivered in three slices that build on each other ([research.md](research.md)
D1–D19):

1. **Authentication (S1).** AgentHost validates JWT bearer tokens with ASP.NET Core's own JwtBearer
   handler, configured entirely from `Authentication:Schemes:Bearer`. Production points `Authority` at
   any OIDC issuer. Developers mint local tokens with `dotnet user-jwts`, and tests sign tokens with an
   in-memory key (D1).
   - Every invalid credential gets one identical 401, because `IncludeErrorDetails` is `false` (D2).
   - Two roles, `NexusOps.Chat` and `NexusOps.Approver`, are read from a configurable role claim and
     required per route group (D4).
   - Missing or bad settings stop AgentHost at startup. Every offending key is named, together with the
     `dotnet user-jwts` command for a local setup. There is no bypass (D5).
   - The middleware order is forwarded headers, authentication, authorization, then the rate limiter, so
     401 and 403 win over 429 (D6).
   - The per-caller limit is partitioned by identity instead of by address (D7).
2. **Requester and approver identity (S2).**
   - The caller reaches the two mutation tools through an `AsyncLocal` caller context, never through
     model-visible arguments (D8).
   - One `CallerIdentity(Issuer, Subject, DisplayName)` record travels on the four order-action
     messages (D3, D9).
   - The saga records the requester and the decider. It refuses a self-approval (403) and the approval of
     a request with no recorded requester (409), and leaves both pending (D10–D12).
   - Six nullable columns and one migration hold the identities (D11).
3. **Session ownership and ending (S3).**
   - Sessions move to an owner-scoped key, `nexusops:session:v3:{owner}:{id}`, so another caller's
     identifier simply reads as missing (D13).
   - `DELETE /api/chat/sessions/{id}` ends one's own session: 204 when confirmed, 503 when not. It sits
     outside the chat cost guardrails (D14).

Around the slices: the evaluation runner reads `AGENTHOST_BEARER_TOKEN` (D15). The tests run the real
JwtBearer handler offline (D16), and the integration tests check the recorded identities in Postgres
(D17). The local setup is one `dotnet user-jwts create` (D18), and a before/after live drill runs on the
real AppHost (D19).

## Technical Context

**Language/Version**: C# / .NET 10; Markdown; bash and curl for the live drill.

**Primary Dependencies**:
- **New:** `Microsoft.AspNetCore.Authentication.JwtBearer` **10.0.16** in AgentHost. It is the same patch
  as the `Microsoft.AspNetCore.OpenApi` 10.0.16 already referenced, and it brings
  `Microsoft.IdentityModel.*` 8.19.2. No identity package is in any project's graph today, so there is
  no version mix (research E6).
- **New:** `Npgsql` **10.0.4** in `NexusOps.IntegrationTests`, the version the orchestrator already
  resolves through `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 (D17).
- The tests mint tokens with `Microsoft.IdentityModel.JsonWebTokens`, which reaches them transitively
  through the AgentHost reference. No test package is added.
- MassTransit 8.5.12, EF Core 10.0.16 and StackExchange.Redis are unchanged. The migration is generated
  with the installed `dotnet-ef` 10.0.11, as 006 did.

**Storage**:
- **Redis:** sessions move from `nexusops:session:v2:{id}` to `nexusops:session:v3:{owner}:{id}`. The
  Lua save, the list shape, the cap and the TTL are unchanged ([data-model.md](data-model.md)).
- **PostgreSQL:** `OrderActionSagaState` gains six nullable `text` columns, through one migration
  (`AddRequesterAndDecider`).

**Testing**:
- xUnit in `NexusOps.Tests`, offline and credential-free (FR-019):
  - the real JwtBearer handler, with an in-memory symmetric key in the same configuration shape that
    `dotnet user-jwts` writes;
  - the existing loopback hosts, migrated to present tokens;
  - MassTransit's in-memory harness for the saga;
  - `InMemorySessionListStore` for the store.
- `NexusOps.IntegrationTests` over the real bus and Postgres, on push to master (FR-020).
- The live drill in [quickstart.md](quickstart.md) (FR-021).

**Target Platform**: Linux containers and dev hosts; GitHub runners for CI.

**Project Type**: The existing multi-project .NET solution. This changes `NexusOps.Contracts`,
`NexusOps.AgentHost`, `NexusOps.WorkflowOrchestrator`, `NexusOps.Evaluation`, `NexusOps.Tests` and
`NexusOps.IntegrationTests`, plus docs. The AppHost and the domain services are unchanged.

**Performance Goals**:
- A token is validated locally: an HMAC check with a local key, or a signature check against signing
  keys cached from the issuer's metadata (refreshed daily).
- Each request adds one SHA-256 hash of the caller, used for the owner key, the limiter partition and the
  log token.
- An `Authority` deployment fetches the issuer's metadata on its first authenticated request.

**Constraints**:
- FR-017: for an authenticated caller, nothing else changes.
  - The chat request and response shapes, session minting and 021's store semantics stay.
  - The approval responses gain only two outcomes. 018's guardrails change only in the limiter's
    partition.
- There is no anonymous or bypass mode in any environment (FR-004).
- The bus stays compatible both ways during a deploy: new message fields are trailing and optional, and
  new enum values are appended (D9).
- CI stays credential-free, and no constitution amendment is needed.

**Scale/Scope**: One issuer, two roles, four messages, six columns, one new endpoint, and one new settings
section with five keys.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- [x] **I. Cognition/Durability boundary.** The separation-of-duties decision lives in the saga, in the
  same transition that would start execution (D10). AgentHost only authenticates, checks the role, and
  forwards the identity as data. The caller context never reaches the model: not through the prompt, not
  through a tool schema, and not through the provider options (D8).
- [x] **II. Curated tool boundaries.** No tool is added, and the two mutation tools' parameter schemas are
  unchanged. The identity is not a tool parameter, and a test pins both schemas (D8, D16).
- [x] **III. Approval-gated side effects.** Which operations are gated is unchanged. This feature
  completes the gate's human half: a named approver, distinct from the requester, approves (D10).
- [x] **IV. Message-driven service integration.** The saga still talks to services over AMQP only. Four
  messages gain an optional field. Broker trust, meaning that anyone who can publish can forge a decider,
  is a pre-existing gap. It is recorded as out of scope and not created here (spec Assumptions).
- [x] **V. Domain pluggability.** Authentication, policies, the caller context and session ownership are
  domain-neutral, and `CallerIdentity` sits in its own `NexusOps.Contracts.Identity` namespace. The
  identity fields land on the order-specific messages and approval endpoints, which adds a little to
  QUA-7's surface. Open tension 5 is neither resolved nor materially changed.
- [x] **VI. Observability first.** No new service, and no new health check. `/health` stays anonymous,
  and its readiness semantics are unchanged (FR-003). New logs carry hashed tokens only (FR-016,
  [contracts/logs-and-identifiers.md](contracts/logs-and-identifiers.md)).

**Tech Stack.** Identity is not in the Tech Stack table. Adding a concern is not a substitution: Redis
entered the core the same way. JwtBearer is ASP.NET Core's own handler, and no identity product is
mandated, so no amendment is needed. Mandating Keycloak or Entra would merit one (research D1).

**Development Workflow.** The branch follows `###-short-name` and was created with `/speckit-git-feature`.
The script proposed `022`, because the merged plain-git branches 022–024 are gone and it undercounts, so
the branch was renamed to `025`.

**Post-design re-check (after Phase 1):** all six gates still pass. The design adds one package and one
settings section, both in AgentHost, six nullable columns, two appended enum values, one endpoint, and one
optional field on each of four messages. Nothing crosses a boundary in a new direction. Complexity
Tracking stays empty.

## Project Structure

### Documentation (this feature)

```text
specs/025-authn-approver-identity/
├── spec.md, checklists/requirements.md
├── plan.md                         # this file
├── research.md                     # Phase 0: D1–D19, evidence E1–E7
├── data-model.md                   # Phase 1
├── quickstart.md                   # Phase 1: local setup, test map, live drill (FR-021)
├── contracts/
│   ├── authentication-settings.md  # the Authentication and CallerAuthentication sections, validation
│   ├── http-endpoints.md           # chat, session ending, approvals: statuses and bodies
│   ├── order-action-messages.md    # CallerIdentity on the bus, outcomes, saga decision table
│   ├── logs-and-identifiers.md     # where identities may appear; tokens; new log events
│   └── evaluation-runner.md        # AGENTHOST_BEARER_TOKEN, SKIPPED, exit codes
└── tasks.md                        # Phase 2 (/speckit-tasks)
```

### Source Code (repository root)

```text
NexusOps.Contracts/
├── Identity/CallerIdentity.cs                  # NEW: record CallerIdentity(Issuer, Subject, DisplayName?) (D3)
├── Messages/OrderActionRequestMessages.cs      # + CallerIdentity? RequestedBy = null (D9)
├── Messages/OrderActionDecisionMessages.cs     # + CallerIdentity? DecidedBy = null (D9)
└── Dtos/OrderAction.cs                         # OrderActionDecisionOutcome: + SelfApprovalRefused, RequesterUnknown (appended)
NexusOps.AgentHost/
├── NexusOps.AgentHost.csproj                   # + Microsoft.AspNetCore.Authentication.JwtBearer 10.0.16
├── appsettings.Development.json                # + Authentication:Schemes:Bearer and CallerAuthentication, in user-jwts' form (D18)
├── Program.cs                                  # AddCallerAuthentication; UseCallerPipeline (replaces UseChatGuardrails)
├── Authentication/                             # NEW folder
│   ├── CallerAuthenticationOptions.cs          # claim types and role names (D3, D4)
│   ├── CallerAuthenticationOptionsValidator.cs # FR-004: every bad key named, plus the user-jwts command (D5)
│   ├── CallerAuthenticationExtensions.cs       # AddCallerAuthentication (JwtBearer, policies, CallerIdentityFactory, limiter services); UseCallerPipeline (D6)
│   ├── CallerIdentityFactory.cs                # validated ClaimsPrincipal → CallerIdentity (D3)
│   ├── CallerContext.cs                        # ICallerContext over AsyncLocal (D8); registered (TryAdd) by AddAgentServices and AddToolHandlers, beside its consumers
│   └── PrincipalLogToken.cs                    # 8-hex log token for a caller (FR-016)
├── Guardrails/
│   ├── ChatGuardrailServiceExtensions.cs       # limiter partition by identity (D7); UseChatGuardrails moves into UseCallerPipeline
│   ├── CallerLogToken.cs                       # + For(CallerIdentity?, IPAddress?): principal token when there is a caller (D7)
│   └── ChatGuardrailLog.cs                     # Refuse resolves the caller through CallerIdentityFactory and logs its token
├── Endpoints/
│   ├── ChatEndpoints.cs                        # chat policy; passes the caller; + /api/chat/sessions group (DELETE) (D14)
│   └── ApprovalEndpoints.cs                    # approver policy; DecidedBy from the principal; 403/409 mapping (D12)
├── Services/
│   ├── IAgentService.cs, AgentService.cs       # SendAsync(prompt, sessionId, caller, ct); sets the caller context; owner-scoped store calls
│   ├── SessionOwner.cs                         # NEW: the owner component of the session key (D13)
│   ├── IConversationStore.cs                   # every call takes a SessionOwner; DeleteSessionAsync → Task<bool>
│   ├── RedisConversationStore.cs               # v3 key; delete reports confirmation; session.ended
│   └── ISessionListStore.cs, RedisSessionListStore.cs  # DeleteAsync reports whether a key was removed
└── Tools/OrderTools.cs                         # reads ICallerContext; sets RequestedBy; fails closed without a caller (D8)
NexusOps.WorkflowOrchestrator/OrderAction/
├── OrderActionSagaState.cs                     # + RequestedBy{Issuer,Subject,Name}, DecidedBy{Issuer,Subject,Name} (D11)
├── OrderActionSaga.cs                          # records the requester; separation-of-duties check; records the decider (D10)
└── Migrations/<timestamp>_AddRequesterAndDecider.cs (+ .Designer.cs, model snapshot)   # dotnet ef (D11)
NexusOps.Evaluation/
├── Program.cs, LiveRunner.cs, ConsoleReport.cs # AGENTHOST_BEARER_TOKEN; SKIPPED guidance; 401/403 → exit 1 (D15)
NexusOps.Tests/
├── AgentHost/Authentication/TestJwt.cs         # NEW: real JwtBearer settings with an in-memory key; token minting (D16)
├── AgentHost/Authentication/*Tests.cs          # NEW: US1 matrix, settings validation, pipeline order, health stays open
├── AgentHost/ApprovalEndpointTests.cs          # NEW: decider from the token; outcome → status mapping
├── AgentHost/ApprovalTimeoutTests.cs           # registers caller authentication and calls UseCallerPipeline; presents an approver token; 504s unchanged
├── AgentHost/ChatFailureResponseTests.cs       # presents a chat token
├── AgentHost/ChatGuardrails/*                  # test host gains auth; per-caller tests partition by identity (FR-015); UsageAccountingTests builds AgentService with the caller context and passes a caller
├── Tools/CallerContextToolTests.cs             # NEW: requester from context; schema pin; injected args ignored; fail closed; isolation
├── Tools/ToolCancellationTests.cs              # constructs OrderTools with the caller context
├── WorkflowOrchestrator/OrderActionSagaTests.cs # identities on every message; self-approval, requester-unknown, missing-decider cases
├── Sessions/SessionOwnershipTests.cs           # NEW: US3
├── Sessions/SessionEndingTests.cs              # NEW: US4 (store level and endpoint level)
├── Sessions/*                                  # existing tests: every AgentService gets the caller context, every SendAsync a caller, every store call the owner
├── Sessions/{RedisConversationStore,SessionStoreAtomicity,SessionStoreLegacy}Tests.cs  # v2 key helpers and assertions become v3:{owner}
├── Sessions/Doubles.cs, InMemorySessionListStore.cs  # the new signatures: the owner; DeleteSessionAsync → Task<bool>; DeleteAsync reports removal
└── Evaluation/*                                # token header, SKIPPED without a token, 401 → exit 1
NexusOps.IntegrationTests/
├── NexusOps.IntegrationTests.csproj            # + Npgsql 10.0.4
├── WorkflowOrchestratorFixture.cs              # + a reader for one OrderActionSagaState row
└── WorkflowOrchestratorIntegrationTests.cs     # identities on every message; self-approval refusal; requester-unknown (D17)
README.md, CLAUDE.md                            # FR-022 (D19)
```

**Structure Decision**: Everything stays in the existing projects, and no project is added. The
authentication wiring gets its own `Authentication/` folder in AgentHost, beside `Guardrails/`, so that a
future domain-pack seam can reuse it unchanged. The identity record gets its own Contracts namespace for
the same reason.

## Design notes

- **One method owns the pipeline order.** `UseCallerPipeline()` runs `UseForwardedHeaders`,
  `UseAuthentication`, `UseAuthorization` and `UseRateLimiter`, in that order. Program.cs and every
  loopback test host call it, so the tests cannot drift from production. If `UseAuthentication` is not
  called explicitly, `WebApplication` inserts it at the very start of the pipeline, before the
  forwarded headers. `AddCallerAuthentication` registers the services the pipeline needs, the rate
  limiter's included: `UseRateLimiter` refuses to run without them, and the approval test host has no
  chat guardrails (D6).
- **Where the caller comes from.** `CallerIdentityFactory` derives the caller from the validated
  principal:
  - the issuer is the `iss` claim;
  - the subject is the configured subject claim;
  - the display name is the configured name claim.

  The same helper backs the subject check in `OnTokenValidated`, the limiter partition, the log token,
  the chat handler and the approval handlers. Request bodies and query strings are never consulted.
- **Deploy order.** AgentHost and the orchestrator ship together, as the AppHost runs them. If they ever
  have to be staggered, ship the orchestrator first. Approvals and rejections from an old AgentHost then
  fail closed until AgentHost catches up: a decision without a decider faults, nothing changes, and the
  old AgentHost answers 500, because it maps only timeouts. Shipping AgentHost first would
  leave an old saga that ignores identities, so no separation-of-duties check (D9).
- **Pending actions at deploy time.** Rows from before the migration have no requester. They can be
  rejected but not approved (FR-010). REL-3, approvals that stay pending forever, is unchanged.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| Foundation | `CallerIdentity`; the message fields and enum values; JwtBearer package; `CallerAuthenticationOptions` and validator; `AddCallerAuthentication`, `UseCallerPipeline`; `TestJwt` helper | none |
| S1. Authentication [P] | chat and approval route groups require their policies; limiter by identity; `CallerLogToken`; existing loopback hosts present tokens; US1 tests; `appsettings.Development.json` | Foundation |
| S2. Identity [P] | caller context and tool wiring; saga, state, migration; approval endpoint mapping; saga, tool and endpoint tests; IntegrationTests | Foundation |
| S3. Sessions [P] | `SessionOwner`; owner-scoped store; `AgentService` threading; session-ending endpoint; US3 and US4 tests | Foundation |
| Evaluation [P] | `AGENTHOST_BEARER_TOKEN`, SKIPPED guidance, exit codes, tests | none |
| Docs | README, CLAUDE.md (Configuration, Running the Application, Current Build State), endpoint descriptions | S1–S3 final |
| Live drill | **before** on master `3a6916d`, any time; **after** once S1–S3 are integrated | S1–S3 |

S1, S2 and S3 touch disjoint files once the foundation has landed. The exceptions are `AgentService`,
which S2 and S3 both change, and `ChatEndpoints`, which S1 and S3 both change. Each of those two files has
to be owned by one lane. tasks.md decides how.

## Complexity Tracking

None. No constitution gate is violated.
