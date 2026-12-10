# Research: Caller Authentication, Approver Identity and Session Ownership

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Date**: 2026-12-09

Three inputs feed this document:
- **A design spike.** An Opus 5.5 lane, read-only, on a worktree at master `3a6916d`, with scratch
  projects `jwtorder` and `ctxflow`. Its report compared the mechanisms and mapped the code path.
- **The clarification session of 2026-12-09.** Five decisions: the mechanism, the roles, the session
  mismatch, the Development default, and pending requests from before the feature.
- **A follow-up probe** on JwtBearer 10.0.16 and `dotnet user-jwts`. A Sonnet 5.5 lane ran it in scratch
  projects `jwtprobe` and `jwtfixed`, and the orchestrator reran it.

Every empirical claim cites an entry in [Evidence](#evidence). This document adopts the spike's
recommendations with five corrections:
- one `CallerIdentity` record type, where the spike used both a string and a record (D3);
- `IncludeErrorDetails` must be off for FR-002, which the spike did not test (D2);
- a token without a subject is refused (D2);
- a decision message without a decider faults (D10);
- the session-ending route gets its own group (D14).

## D1. The mechanism: JWT bearer tokens, validated by AgentHost, configured only

**Decision.**
- AgentHost references `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16 and registers one scheme,
  `Bearer`. Its settings come from the configuration section `Authentication:Schemes:Bearer`, which the
  framework binds by itself.
- **Production** sets `Authority`, the issuer's base URL, plus `ValidAudiences`. The handler discovers
  the issuer's metadata and signing keys from it. That covers any OIDC issuer: Entra
  (`https://login.microsoftonline.com/{tenant}/v2.0`), a Keycloak realm, Auth0, Okta.
- **Local development** uses `dotnet user-jwts`. It writes `ValidIssuer` and `ValidAudiences` into
  `appsettings.Development.json` and the signing key into AgentHost's user secrets (D18).
- **Tests** put the same shape in in-memory configuration (D16).

**Rationale.**
- It is the smallest change that yields a verifiable caller (issuer and subject), roles and an expiry.
- Every option except API keys needs this resource-server half anyway.
- It keeps CI credential-free with the real validation code in the test path.
- Its production story is "configure an issuer", not "adopt a product".

**Alternatives considered.**
- **Keycloak in the AppHost now.** Its Aspire packages are still `13.6.5-preview.1.26559.7` (E6). It
  needs a container, a realm file and a password-grant dev loop, and AgentHost would be no different. It
  belongs with the UI work, and it is additive, because this design is configuration only.
- **Entra through Microsoft.Identity.Web.** Every developer would need a tenant, and its extras (token
  acquisition, on-behalf-of) would go unused. A production Entra deployment is reachable from D1 by
  configuration alone.
- **Static API keys.** Shared secrets, no expiry, rotation by redeploy, and unusable from a browser.
- **ASP.NET Core Identity in AgentHost.** It would make AgentHost an identity provider, with passwords,
  account lifecycle and an open registration endpoint.

## D2. Four handler settings whose defaults break the spec

**Decision.** `AddCallerAuthentication` configures the `Bearer` `JwtBearerOptions` through the options
pipeline, as 018 configures `RateLimiterOptions`, with a `Configure` registered after `AddJwtBearer`.
Configuration actions run in registration order, after the framework's own binding of the section, so
these values are not overwritten. E1 (A2) verified this for the `AddJwtBearer` delegate, and a
`Configure` registered later runs later still.

| Setting | Value | Why |
|---|---|---|
| `MapInboundClaims` | `false` | The default renames `sub` to the long `nameidentifier` URI, so `FindFirst("sub")` returns null (E5) |
| `IncludeErrorDetails` | `false` | The default tells the caller **why** a token failed: `error_description="The token expired at '…'"`, "The issuer 'someone-else' is invalid", "The signature key was not found" (E1). FR-002 requires one identical response for every invalid credential. With `false`, all eight invalid cases give `401`, `WWW-Authenticate: Bearer`, no `Content-Type` and an empty body (E1) |
| `TokenValidationParameters.RoleClaimType`, `.NameClaimType` | from `CallerAuthentication` (D3, D4) | The roles and the display name come from configurable claims. A role array yields one claim per element, so both roles are recognised (E1, A4) |
| `Events.OnTokenValidated` | fails the token when the configured subject claim is missing or blank | A token that names no subject cannot be attributed, so it is not a credential the service accepts. It gets the same 401 as any other invalid token (E1, A5) |

Lifetime validation and the default 5-minute clock skew are kept.

**Alternatives considered.**
- **A custom `OnChallenge` to normalise the header.** Unnecessary, because the setting does it.
- **Requiring the subject claim in the authorization policy.** That would give a token without a subject
  a 403, which reads as "you are someone, but not permitted". Such a token identifies no one, so it
  belongs with the 401s.

## D3. One `CallerIdentity` record, matched on issuer and subject

**Decision.** `public sealed record CallerIdentity(string Issuer, string Subject, string? DisplayName)`,
in a new domain-neutral namespace, `NexusOps.Contracts.Identity`. The same type travels from the HTTP edge
to the tools and the saga, as the requester and as the decider. This settles the spike's inconsistency
between `string? RequestedBy` and a record.

| Field | Source (`CallerIdentityFactory`) | Use |
|---|---|---|
| `Issuer` | the validated token's `iss` claim | matching, audit |
| `Subject` | the claim named by `CallerAuthentication:SubjectClaimType`, default `sub` | matching, audit |
| `DisplayName` | the claim named by `NameClaimType`: default `name`, and `unique_name` in Development, which is what user-jwts emits (E2) | audit readability only, **never compared** |

Two identities are the same caller when **both** `Issuer` and `Subject` are equal (ordinal).

**The subject claim is configurable for one reason.** Entra issues `sub` as a pairwise identifier, unique
to each application ID. One person who reaches AgentHost through two client applications would carry two
subjects, and could approve their own request from the second. Entra's `oid` is the same for that person
across applications, so an Entra deployment sets `SubjectClaimType` to `oid`. This is documented Microsoft
identity platform behaviour (the access-token claims reference), not verified here. The same caution
applies to any issuer with pairwise subjects, and the docs say so (FR-022).

**Rationale.**
- A subject is unique only within its issuer (OIDC Core), so the pair is the identity.
- One record type removes a conversion step at every hop.
- A display name or e-mail address can change or be reassigned, so neither may decide who someone is.

**Alternatives considered.**
- **A string requester.** It loses the issuer.
- **Matching on name or e-mail.** These are mutable.
- **Matching on the subject alone.** Including the issuer costs nothing and survives an issuer change.

## D4. Two roles, two policies, and no fallback policy

**Decision.**
- `CallerAuthentication:ChatRole` (default `NexusOps.Chat`) and `ApproverRole` (default
  `NexusOps.Approver`) are read from the role claim `RoleClaimType`:
  - the default is `roles`, which is how Entra emits app roles;
  - Development uses `role`, which `dotnet user-jwts --role` emits, as a JSON array when repeated (E2);
  - Keycloak needs a flat role mapper.
- Two policies, `chat` and `approver`, each `RequireAuthenticatedUser().RequireRole(<name>)`. They are
  applied with `RequireAuthorization` to the chat group, the session-ending group (both `chat`) and the
  approvals group (`approver`).
- **No `FallbackPolicy`.** `/health`, `/alive`, `/openapi/v1.json` and `/scalar` stay anonymous (FR-003),
  and a test pins `/health`.
- A role refusal is `403` with an empty body and no `Content-Type`, even with `AddProblemDetails()`
  registered (E1, A3). That makes it distinct from the `401` (FR-005), and from the self-approval 403,
  which has a body (D12).

**Rationale.**
- "May approve refunds" is an attribute of a person, which is what a role describes. A scope describes
  what a client application was delegated.
- Configurable names let a deployment map its own identity provider's roles.

**Alternatives considered.**
- **Scopes.** They describe the wrong subject.
- **A fallback policy that requires authentication everywhere.** It inverts the opt-in. Every anonymous
  endpoint would need an exemption, and a missed one breaks FR-003.
- **Any authenticated caller may chat.** Rejected in clarification.

## D5. Settings, and validation at startup

**Decision.**
- `CallerAuthenticationOptions` binds the section `CallerAuthentication`. It has five keys, each with a
  default: `SubjectClaimType` (`sub`), `NameClaimType` (`name`), `RoleClaimType` (`roles`), `ChatRole`
  and `ApproverRole`.
- `CallerAuthenticationOptionsValidator` plus `ValidateOnStart` refuse startup. One exception names
  every failure, as 013 and 018 do. The validator reads the raw `Authentication:Schemes:Bearer` section,
  so its messages name configuration keys, not object properties. The full table is in
  [contracts/authentication-settings.md](contracts/authentication-settings.md). In outline:
  - **Audience:** at least one is required.
  - **`Authority` and `SigningKeys`:** exactly one of them.
    - **Neither:** the message adds the local command, `dotnet user-jwts create --project
      NexusOps.AgentHost --audience nexusops-agent-host --name <your-name> --role NexusOps.Chat --role
      NexusOps.Approver --valid-for 1d`.
    - **Both:** refused. A local signing key beside a production issuer would let anyone who holds the
      local key mint tokens that production accepts.
  - **`SigningKeys`:** every entry needs `Issuer` and a base64 `Value`, and `ValidIssuer` or
    `ValidIssuers` must include each entry's `Issuer`. Without that, the handler silently loads **no**
    key and refuses every token. A service that runs and refuses everyone is worse than one that does
    not start.
  - **Placeholders:** values of the form `<…>` count as missing (`AzureAIOptionsValidator.IsMissing`).
- **`https`:** `Authority`, and `MetadataAddress` when set, must be absolute `https` URLs unless
  `RequireHttpsMetadata` is `false`. The handler has the same rule, but applies it only when it first
  builds its options (`JwtBearerPostConfigureOptions`), on the first request. Nothing builds them at
  startup, so without this check an `http` `Authority` would start cleanly and fail at the first request.
- No setting turns authentication off. There is no such key, and the policies are attached in code
  (FR-004).

**Rationale.**
- 013's precedent: a configuration error stops startup, instead of a service that runs Healthy and fails
  every request.
- Under the AppHost, `agent-host` fails at startup until `dotnet user-jwts create` has run once, exactly
  as it does today until the Azure AI settings exist, and the message says what to run.

**Alternatives considered.**
- **Validating the effective `JwtBearerOptions`.** It is faithful to the binding, but an entry whose
  issuer doesn't match reads as "no keys", and the messages would name properties.
- **A Development bypass.** Rejected in clarification. With a bypass, the most-run configuration would
  never exercise authentication, self-approval would be untestable with one identity, and a bypass flag
  is one environment variable away from a shared host.

## D6. One method owns the middleware order

**Decision.** `UseExceptionHandler`, then `UseCallerPipeline()`, which runs `UseForwardedHeaders`,
`UseAuthentication`, `UseAuthorization` and `UseRateLimiter` in that order. 018's `UseChatGuardrails()`
is folded into it. Program.cs and every loopback test host call it. The concurrency gate and the daily
budget are endpoint filters, so they already run after authorization.

`AddCallerAuthentication` registers everything that pipeline needs: authentication, authorization, and
the rate limiter's services through `AddRateLimiter(_ => { })`, which is harmless beside
`AddChatGuardrails`'s own call. `UseRateLimiter` refuses to run without those services, so a host that
maps only the approval endpoints, such as `ApprovalTimeoutTests`, could not otherwise call
`UseCallerPipeline()`.

**Rationale.**
- **Order matters.** In E3, with authentication first, three anonymous chats got `401 401 401`, alice got
  `200 200 429`, and bob got `200`, so each caller had its own partition and anonymous calls spent nothing.
  With the limiter first, it partitioned before the principal existed, so everyone shared one anonymous
  partition: anonymous got `401 401 429`, alice `429 429 429` and bob `429`.
- **Forwarded headers stay first**, ahead of anything that reads the request's origin.
- **The calls are explicit**, because if `UseAuthentication` and `UseAuthorization` are omitted,
  `WebApplication` inserts them at the very start of the pipeline, ahead of the forwarded headers.
- **One method** stops the test hosts from drifting from production.

**Alternatives considered.** Adding the authentication calls to Program.cs only. The test hosts would
then run a different order from production without anyone noticing.

## D7. The per-caller limit is per identity (FR-015)

**Decision.**
- **Partition key:** `p:` plus the 32-hex caller hash of D13 when the principal is authenticated.
  Otherwise `ip:` plus the address. That fallback is defensive: behind the `chat` policy, no
  unauthenticated request reaches the limiter.
- **`CallerLogToken.For(CallerIdentity?, IPAddress?)`** returns the caller's 8-hex `PrincipalLogToken`
  when given an identity, and today's address token otherwise. `ChatGuardrailLog.Refuse` gets the
  identity from `CallerIdentityFactory` through the request's services, so the token reads the configured
  subject claim (`oid` on Entra), as the partition and `approval.refused` do. A static method given only
  the principal could not know that claim. `chat_guardrail.rejected` keeps its shape.
- **`TrustedProxies` and the forwarded headers stay.** They still set the connection's address for
  anything that reads it, the fallback included. 018's forwarded-header trust tests now check the
  rewritten address directly, since the limiter's partitions no longer show it.
- **The daily token budget stays global.**

**Rationale.**
- Per address, everyone behind one NAT or proxy shares one allowance, and one person on several
  addresses gets several.
- An identity is the caller 018 meant. US1 scenario 7 pins it.

**Alternatives considered.**
- **Keep the address.** Wrong unit, once identities exist.
- **Partition by address and identity together.** No gain while tokens can be revoked at the issuer.
- **A per-identity token budget.** An enhancement, and a register candidate.

## D8. The caller reaches the mutation tools through an `AsyncLocal` context

**Decision.**
- `ICallerContext` is a singleton over an `AsyncLocal<CallerIdentity?>`.
- `AgentService.SendAsync(prompt, sessionId, caller, ct)` sets it immediately before `_agent.RunAsync`
  and restores it afterwards.
- `OrderTools.RequestOrderRefundAsync` and `RequestOrderCancellationAsync` read it and set `RequestedBy`
  on the message.
- **Fail closed:** with no caller set, a mutation tool returns `ToolResult.Fail` ("could not be
  attributed to a caller") and publishes nothing.
- The tools' method signatures, and so their JSON schemas, are unchanged. They take no
  `AIFunctionArguments` parameter.

**Rationale (E4).**
- A value set before `RunAsync` was visible inside the tool.
- Two concurrent runs, alice and bob, each saw only their own.
- The generated schema contained only `orderId`.
- **The model can inject arguments the schema doesn't declare:** `requestedBy` and `nexusops.caller`
  arrived in `AIFunctionArguments`. So identity must never be read from arguments, and a test pins both
  schemas and injects a `requestedBy` that must not reach the message.
- It works with the singleton `OrderTools` and `AIAgent` as registered today, so no DI lifetime changes.

**Alternatives considered.**
- **`AgentRunOptions.AdditionalProperties`.** `ChatClientAgent` copied the key into the provider's
  `ChatOptions.AdditionalProperties`, which is the path to the model.
- **`AIFunctionArguments.Services` or `Context`.** `Services` is the root provider, and `Context` arrived
  null.
- **`IHttpContextAccessor` in the tools.** It couples tools to HTTP, and it is silently null off HTTP.
- **A per-request agent.** It rebuilds nine functions per chat.

**Risk.** `AsyncLocal` does not flow through `ExecutionContext.SuppressFlow` or
`UnsafeQueueUserWorkItem`. Failing closed turns that into a visible tool failure, never an unattributed
request.

## D9. The message contracts, the outcomes, and compatibility on the bus

**Decision.**
```csharp
RequestOrderRefund(string OrderId, decimal? Amount, string? Reason, CallerIdentity? RequestedBy = null)
RequestOrderCancellation(string OrderId, string? Reason, CallerIdentity? RequestedBy = null)
ApproveOrderAction(Guid ApprovalReference, CallerIdentity? DecidedBy = null)
RejectOrderAction(Guid ApprovalReference, string? Reason, CallerIdentity? DecidedBy = null)
```
- `OrderActionDecisionOutcome` gains `SelfApprovalRefused` and `RequesterUnknown`. They are **appended**,
  so no existing numeric value moves.
- `NotificationRequested` is unchanged (spec Assumptions).

**Compatibility.**
- MassTransit's System.Text.Json serializer gives a missing constructor parameter its default, so a
  message in the old shape deserializes with `null` identities.
- An old consumer ignores the new property.
- An old AgentHost sends no decider, so each decision it sends faults before any outcome is chosen (D10).
  It never receives a new outcome value. The two services therefore deploy together, as the AppHost
  runs them, or the orchestrator first (plan, Design notes).

**Rationale.** Trailing optional fields keep every producer compiling and every in-flight message
readable. Whether a field is present is enforced by the saga (D10), which it would have to do anyway: a
non-nullable parameter still arrives `null` from an old message.

**Alternatives considered.**
- **Required parameters.** The saga still sees `null` at runtime.
- **Versioned message types.** Twice the saga wiring for no gain.
- **Headers instead of body fields.** Invisible in the contract, and easy to lose.

## D10. Separation of duties lives in the saga

**Decision.** In `OrderActionSaga`:
- **On a request** (`Initially`), record the requester's three fields from the message. A request
  without one, which can only be in flight from before the deploy, is recorded with none.
- **`During(AwaitingApproval)`, on `Approve`**, the checks run in order:
  1. **No decider:** throw. MassTransit faults the message to `_error`, and nothing changes. FR-007
     allows no unattributed decision.
  2. **No recorded requester:** respond `RequesterUnknown`, stay in `AwaitingApproval`, and record
     nothing (FR-010).
  3. **The decider's issuer and subject equal the requester's:** respond `SelfApprovalRefused`, stay,
     and record nothing (FR-008).
  4. **Otherwise**, as today: record the decider and `DecidedAt`, publish the execution, and move to
     `Executing`.
- **`During(AwaitingApproval)`, on `Reject`:**
  - with no decider, throw;
  - otherwise record the decider and `DecidedAt`, and move to `Rejected`.

  Both a requester's own rejection and the rejection of a request with no requester are allowed
  (FR-008, FR-010).
- **Every other state is unchanged.** `AlreadyDecided` and `NotFound` are answered whoever asks.

**Rationale.**
- The check sits on the very transition that would start execution, on one row. That row is serialised
  by the `xmin` concurrency token and the endpoint's EF outbox, so 006's ten-way race still gave exactly
  one execution.
- The refusals write nothing, so they cannot conflict with a concurrent valid approval. FR-009 holds by
  construction.
- An AgentHost-side check would need to read saga state first: a time-of-check-to-time-of-use gap, and a
  workflow decision outside the orchestrator (Principle I).
- **Why a missing decider throws.** AgentHost never sends one, because the decider comes from the
  authenticated principal. Only a decision from an old AgentHost can lack one (one in flight at cut-over,
  or any decision while a staggered deploy runs the orchestrator ahead), or a forged message. A fault leaves it visible in `_error`, and adds no
  third outcome, which FR-017 does not allow.

**Alternatives considered.**
- **An endpoint check.** The time-of-check gap, and Principle I.
- **Allowing approval with an unknown requester and logging a warning.** Rejected in clarification.
- **Forbidding self-rejection.** No safety gain, since a rejection cannot cause a side effect.
- **A third outcome for a missing decider.** Not allowed by FR-017.

## D11. The durable record

**Decision.**
- `OrderActionSagaState` gains six nullable `text` columns: `RequestedByIssuer`, `RequestedBySubject`,
  `RequestedByName`, `DecidedByIssuer`, `DecidedBySubject` and `DecidedByName`.
- One migration, generated with 006's command: `dotnet ef migrations add AddRequesterAndDecider
  --project NexusOps.WorkflowOrchestrator --context OrderActionDbContext --output-dir
  OrderAction/Migrations`.
- There is no backfill. Rows from before the feature read as requester-unknown (FR-010).
- The migration order in Program.cs, `OrderAction` first, is unchanged.

**Rationale.**
- Flat nullable columns map directly, and the saga reads them field by field anyway.
- There is no length limit, because issuers are URLs and subjects are opaque.
- The record holds full identities for audit (FR-016).

**Alternatives considered.**
- **An owned or complex type.** More mapping for two optional groups.
- **A separate audit table.** A second write per decision, and a second thing to keep in step.

## D12. The approval endpoints' statuses (settles the self-approval status)

**Decision.** The approvals group requires the `approver` policy. The decider is built from the
principal, never from the body or the query.

| Saga outcome or condition | Status | Body |
|---|---|---|
| no valid credential | `401` (middleware) | empty, `WWW-Authenticate: Bearer` |
| valid, without approval rights | `403` (middleware) | empty |
| `Approved` (with `ExecutionOutcome`), `Rejected` | `200` | `OrderActionDecisionResult`, unchanged |
| `AlreadyDecided`, `NotFound` | `200`, unchanged | `OrderActionDecisionResult`. 013's retry guidance depends on these staying 200 |
| `SelfApprovalRefused` | **`403`** | ProblemDetails, `outcome: "SelfApprovalRefused"`, `approvalReference` |
| `RequesterUnknown` | **`409`** | ProblemDetails, `outcome: "RequesterUnknown"`, `approvalReference` |
| orchestrator timeout | `504`, unchanged | 013 wording |

The two refusals are logged as `approval.refused {Outcome} {CallerToken} {ApprovalReference}`.

**Rationale.**
- **403** means the request was understood but this caller may not do this to this resource, which is
  exactly a self-approval.
- It is told apart from the role 403 by its ProblemDetails body and its `outcome` (E1, A3).
- **409** fits the other case: the action's own state, with no requester recorded, blocks approval by
  anyone.

**Alternatives considered.**
- **200 with the outcome in the body,** like `AlreadyDecided`. That disguises a refusal as success, and a
  client that checks only the status would believe the refund went through.
- **409 for self-approval.** Nothing in the action's state conflicts. Who is asking does.
- **422.** The input is not malformed.

## D13. Session ownership through an owner-scoped key

**Decision.**
- The key becomes `nexusops:session:v3:{owner}:{id}`. `owner` (`SessionOwner`) is the first 32
  uppercase hex characters of SHA-256 over UTF-8 `issuer + "\n" + subject`, from `Convert.ToHexString`,
  as the existing log tokens are.
- Every store call takes the owner. The Lua save is unchanged, because it still touches one key.

**Consequences.**
- **Another caller presenting an identifier** computes a different key, finds nothing, and gets a newly
  minted session. Nothing reveals that the identifier exists, and the attempt is not logged (Clarify Q3,
  FR-011).
- **The original session** is never read, written or kept alive by anyone else (FR-011).
- **v2 keys** are never read again, and age out within the window (FR-012).
- **When the store is unavailable,** 021 keeps the presented identifier. The later save goes to the
  caller's own key, so it can never land in someone else's session (FR-013). The same identifier can then
  exist under two owners, as two unrelated sessions.
- **No Redis Cluster hash tag is needed**, because each operation touches one key.

**Rationale.** Atomicity and TTL handling are unchanged. There is no second key and no existence oracle.

**Alternatives considered.**
- **A companion owner key.** Two-key reads under the bound, two TTLs to align, and a mismatch branch to
  hide on purpose.
- **An owner header element at index 0.** `LTRIM` would trim it away.
- **A hash with an owner field.** It undoes 021.
- **The raw subject in the key.** Personal data in the key space.
- **A 403 on a mismatch.** An oracle telling the holder of a leaked identifier that it is live.

## D14. Ending a session (settles the route's place relative to the guardrails)

**Decision.** `DELETE /api/chat/sessions/{sessionId}` is mapped inside `MapChatEndpoints`, in its own
route group, `/api/chat/sessions`. That group requires the `chat` policy and sits **outside**
`WithChatGuardrails()`. There is no per-caller permit, no concurrency slot and no budget check.
- **`400` ValidationProblem** for an identifier that is not a canonical GUID: the same `IsWellFormed` rule
  as the chat endpoint. The store is not touched.
- **The deletion** targets the caller's own key. Like a save, it runs off the request token: the endpoint
  passes `CancellationToken.None`, while `DeleteSessionAsync` keeps its token parameter, as
  `AppendTurnsAsync` does. It is bounded by `Session:StoreTimeoutMilliseconds` and never retried.
- **`204`** when the store confirmed the deletion, whether or not the key existed. Someone else's
  identifier names no key of the caller's, so all three cases in FR-014 give the same response.
- **`503`** ProblemDetails when it is unconfirmed, after a fault or a timeout: "could not be confirmed as
  ended", and retrying is safe.
- **`DeleteSessionAsync`** returns `Task<bool>` (confirmed). A confirmed deletion is logged as
  `session.ended {SessionIdPrefix} {Removed}`.

**Rationale.**
- Ending a session costs no model call.
- It has to work when the daily budget is spent or the concurrency ceiling is full, which may be when a
  caller most wants to clean up. The ceiling exists to bound model calls, not deletions.
- Mapping it in `MapChatEndpoints` gives every chat test host the route.

**Alternatives considered.**
- **Inside the chat group.** A budget 429 would block a security action.
- **`POST …/end`.** `DELETE` is the idempotent verb.
- **`404` for an unknown identifier.** An existence oracle.

## D15. The evaluation runner (FR-018)

**Decision.**
- The token comes from the environment variable `AGENTHOST_BEARER_TOKEN` only, and is sent as
  `Authorization: Bearer` on each chat call. The anonymous `/health` probe is unchanged.
- **Reachable, no token:** a `SKIPPED` banner with the `dotnet user-jwts` steps, exit `0`.
- **A token is set, but a chat answers `401` or `403`:** stop, report the misconfiguration once, and exit
  `1`.
- `--validate-only` is unchanged.

**Rationale.** It keeps live mode's rule that "not set up" is never a failure, and it turns a wrong token
into one clear message instead of 24 failed cases.

**Alternatives considered.**
- **A `--token` flag.** It would land in shell history and in the process list.
- **Failing every case.** Noise.

## D16. Offline tests run the real handler (FR-019)

**Decision.** A `TestJwt` helper in `NexusOps.Tests`:
- in-memory configuration in exactly the shape user-jwts writes (`ValidIssuer`, `ValidAudiences:0`,
  `SigningKeys:0:{Id,Issuer,Value,Length}`), plus `CallerAuthentication`;
- the real `AddCallerAuthentication` and `UseCallerPipeline`;
- tokens minted with `JsonWebTokenHandler`, for every E1 case and each combination of roles.

Every loopback host uses it: `ChatGuardrailTestHost`, `ApprovalTimeoutTests`,
`ChatFailureResponseTests` and the new endpoint tests. There is no `Authority`, so there is no network.

**Rationale.** Real misconfigurations live in the handler's configuration. E1 and E5 show two defaults
that would break FR-002 and FR-006 while a fake handler stayed green.

**Alternatives considered.**
- **A header-driven fake `AuthenticationHandler`.** Validation would go untested.
- **`Microsoft.AspNetCore.Mvc.Testing`.** A new package, while the loopback hosts already exist.

## D17. The integration tests over the real bus (FR-020)

**Decision.**
- Every action message carries identities.
- **The approve test** has alice request a refund. Alice's approval gets `SelfApprovalRefused`, and the
  order is unchanged. Bob's approval gets `Executed`. The saga row, read from the `workfloworchestrator`
  database with `Npgsql`, shows requester alice, decider bob and a `DecidedAt`. The connection string
  comes from `GetConnectionStringAsync("workfloworchestrator")`.
- **The reject test** also checks the recorded decider.
- **A new test** sends a request without `RequestedBy`. Approving it gives `RequesterUnknown`, and
  rejecting it gives `Rejected`. The same test proves that a message in the old shape is still accepted.
- Each test uses its own seed order.

**Rationale.** Only Postgres proves the migration and the recorded identities end to end.

**Alternatives considered.** Echoing the identities in the decision result. FR-017 rules that out, and it
would show one party's identity to the other.

## D18. The local setup, and the tracked settings file (settles the user-jwts caveat)

**Decision.**
- `appsettings.Development.json` is committed with:
  - `Authentication:Schemes:Bearer`: `ValidAudiences` `["nexusops-agent-host"]` and `ValidIssuer`
    `"dotnet-user-jwts"`;
  - `CallerAuthentication`: `RoleClaimType` `"role"` and `NameClaimType` `"unique_name"`.
- It is committed in **exactly the bytes user-jwts writes**:
  - the placeholders' angle brackets escaped as `\u003C` and `\u003E`;
  - 2-space indentation and expanded arrays;
  - no trailing newline.
- A developer's one step:
  `dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name <name>
  --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token`. It stores a signing key in
  AgentHost's user secrets, as four `SigningKeys:0:*` keys (E2), and prints a token.
- The audience is fixed, because otherwise user-jwts derives it from `launchSettings.json`'s URLs.
- `--valid-for 1d` is documented, because the default is 90 days.

**Rationale (E2).**
- With literal `<` and `>`, the first run rewrites the tracked file and leaves it dirty.
- The escaped form, with the `CallerAuthentication` section included, is a byte-identical fixed point:
  same md5 before and after, and no newline added.

**Alternatives considered.**
- **`--appsettings-file` pointing at an ignored file.** One more flag to forget, and harmless once the
  file is a fixed point.
- **A hand-formatted file.** It turns dirty on the first run.

**Process note.** Agents never run `dotnet user-jwts` or `dotnet user-secrets` against
`NexusOps.AgentHost`, because its user-secrets store holds the real Azure AI key. Probes use scratch
projects with their own `UserSecretsId`, as E2 did.

## D19. The live drill and the documentation (FR-021, FR-022)

**Decision.**
- The live drill is in [quickstart.md](quickstart.md). It runs before (master `3a6916d`) and after,
  against the real AppHost and real Azure AI, and its transcript goes in `summary.md`.
- README and CLAUDE.md gain:
  - **Configuration:** the two sections;
  - **Running the Application:** the `dotnet user-jwts` step and curl with tokens;
  - **Current Build State:** this feature's entry;
  - the subject-claim caution for pairwise issuers (D3).
- The chat endpoint's OpenAPI description mentions authentication.
- ISSUES.md SEC-1 and SEC-2 are marked fixed in a follow-up after merge. Historical specs are not
  edited.
- The spike proposed three register entries: broker and service-to-service trust (high), approver
  discovery (low) and a per-identity token budget (low). They await the user's decision and are not
  part of this feature.

## Evidence

All scratch projects sit under `NexusOps.worktrees/_handoff/025-auth-spike-scratch/`, outside the
repository. Packages were restored into a scratch-local folder.

### E1. JwtBearer 10.0.16 behaviour (`jwtprobe`, `TRANSCRIPT.md`; rerun by the orchestrator)

The setup was the in-memory user-jwts shape. The delegate set `MapInboundClaims=false`,
`RoleClaimType="role"` and `NameClaimType="unique_name"`, plus `OnTokenValidated` failing a token without
`sub`. The policies were `RequireRole`, and `AddProblemDetails()` was registered.

| Case | `IncludeErrorDetails=false` | `IncludeErrorDetails=true` (the default) |
|---|---|---|
| `missing` | 401 `Bearer`, empty | 401 `Bearer`, empty |
| `malformed` | 401 `Bearer`, empty | 401 `Bearer error="invalid_token"` |
| `unsigned` (`alg: none`) | 401 `Bearer`, empty | 401 `… error_description="The signature is invalid"` |
| `wrong-key` | 401 `Bearer`, empty | 401 `… "The signature key was not found"` |
| `wrong-issuer` | 401 `Bearer`, empty | 401 `… "The issuer 'someone-else' is invalid"` |
| `wrong-audience` | 401 `Bearer`, empty | 401 `… "The audience '(null)' is invalid"` |
| `expired` (10 min past) | 401 `Bearer`, empty | 401 `… "The token expired at '12/09/2026 19:18:51'"` |
| `no-sub` (fails in `OnTokenValidated`) | 401 `Bearer`, empty | 401 `Bearer error="invalid_token"` |
| `chat` on `/api/chat` | 200 `{"sub":"user-123","iss":"probe-issuer","name":"alice","roles":["NexusOps.Chat"],…}` | same |
| `both` (role array) | 200 on `/api/chat` and `/approve`; `roles` has both; `IsInRole(Approver)` true | same |
| `approver-only` on `/api/chat`, `no-role`, `chat` on `/approve` | 403, no `Content-Type`, empty | same |
| `missing` on `/health` | 200 | 200 |

These rows answer the probe's five questions:
- **A1.** `false` makes every invalid case identical.
- **A2.** The role and name claim types set in the delegate survive the binding, and `sub` stays `sub`.
- **A3.** A role 403 has no body.
- **A4.** A role array yields two role claims.
- **A5.** A missing `sub` gets the shared 401.

### E2. `dotnet user-jwts` and the tracked file (`jwtfixed`, a scratch project with its own `UserSecretsId`)

The candidate settings file had the AzureAI placeholders, the `Authentication` section and the
`CallerAuthentication` section.
- **With literal `<` and `>`:** md5 `4ae8efc9…` became `9948e71b…`. The only change was `<` and `>`
  becoming `\u003C` and `\u003E`, and a second run was byte-identical.
- **With the escaped form:** md5 `9948e71b…` before and after. It is a fixed point, the last byte is
  `}`, and no newline is added.
- **The token's claims:** `unique_name`, `sub` (both from `--name`), `jti`, `role` (a JSON array when
  repeated), `aud` (one string), `iss` `dotnet-user-jwts`, and `nbf`, `iat`, `exp` 24 h apart for
  `--valid-for 1d`.
- **The user secrets it wrote**, names only: `Authentication:Schemes:Bearer:SigningKeys:0:{Value,Length,
  Issuer,Id}`. They were cleared afterwards.

### E3. Pipeline order (spike, `jwtorder/TRANSCRIPT.md`)

The scratch app had a per-caller limit of 2 per minute.
- **`auth-first`:** anonymous ×3 got `401 401 401`, alice ×3 `200 200 429`, and bob `200`.
- **`limiter-first`:** anonymous ×3 got `401 401 429`, alice ×3 `429 429 429`, and bob `429`.

### E4. The caller context and the tools (spike, `ctxflow/TRANSCRIPT.md`; `Microsoft.Agents.AI` 1.29.0, `Microsoft.Extensions.AI` 11.0.1)

```
schema: {"type":"object","properties":{"orderId":{"type":"string"}},"required":["orderId"]}
[bob]   tool saw asyncLocal=bob   runContext=bob   argsContext=null ficContext=set modelArgKeys=[orderId,requestedBy,nexusops.caller]
[alice] tool saw asyncLocal=alice runContext=alice argsContext=null ficContext=set modelArgKeys=[orderId,requestedBy,nexusops.caller]
provider saw ChatOptions.AdditionalProperties keys: nexusops.caller
```

### E5. The default claim mapping (spike, `jwtorder`)

With `MapInboundClaims` left at its default, bob's token read back as `"sub":null,"nameid":"bob"`.

### E6. Packages

- NuGet's index on 2026-12-09:
  - `microsoft.aspnetcore.authentication.jwtbearer` latest `10.0.16`;
  - `aspire.hosting.keycloak` and `aspire.keycloak.authentication` latest `13.6.5-preview.1.26559.7`;
  - `microsoft.identity.web` `4.18.0`.
- `jwtprobe`'s graph: JwtBearer 10.0.16, `Microsoft.IdentityModel.*` and `System.IdentityModel.Tokens.Jwt`
  8.19.2, and `Microsoft.Bcl.Cryptography` 10.0.2.
- No identity package is in AgentHost's, `NexusOps.Tests`' or `NexusOps.Evaluation`'s graph today.
- The orchestrator resolves `Npgsql` 10.0.4 and EF Core 10.0.16.

### E7. The code path today (spike Q1, re-read for this plan)

- **No authentication anywhere.** `grep` for
  `UseAuthentication|AddAuthentication|RequireAuthorization|[Authorize` finds nothing.
- **The chat and its session:**
  - `ChatEndpoints.cs:12` maps the chat group with `WithChatGuardrails()`;
  - `AgentService.SendAsync` has no caller parameter, and calls `_agent.RunAsync(messages, session:
    null, options: null, ct)` (`AgentService.cs:48`);
  - `RedisConversationStore.Key` is `nexusops:session:v2:{id}`, and `DeleteSessionAsync` swallows
    failures and has no endpoint.
- **The approval path:**
  - `OrderTools.RequestOrderRefundAsync` and `RequestOrderCancellationAsync` publish the messages with no
    requester;
  - `OrderActionSaga` sets `DecidedAt` in `During(AwaitingApproval)` and in `HandleRejectAsync`, and
    stores no identity;
  - `ApprovalEndpoints` sends `ApproveOrderAction(id)` and `RejectOrderAction(id, reason)`.
- **The guardrails:** `ChatGuardrailServiceExtensions.cs:48-50` partitions the limiter on
  `RemoteIpAddress`, and `UseChatGuardrails` is `UseForwardedHeaders` followed by `UseRateLimiter`.
