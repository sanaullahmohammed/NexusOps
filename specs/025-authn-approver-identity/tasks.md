---

description: "Task list for feature 025, caller authentication, approver identity and session ownership"
---

# Tasks: Caller Authentication, Approver Identity and Session Ownership

**Input**: Design documents from `/specs/025-authn-approver-identity/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-019, SC-008 and SC-009 demand automated tests that need no identity provider, no
network and no credential. Within each story, write the tests first and expect them to fail (a compile
failure counts) before the implementation lands. D-numbers refer to [research.md](research.md), and
E-numbers to its evidence.

**Organization**: Grouped by user story (spec.md), after a Foundation phase that is larger than usual on
purpose. The plan's work streams map onto the phases like this:

| Plan stream | Where |
|---|---|
| Foundation | Phase 2 |
| S1. Authentication | Phase 2 (the two policy attachments), then Phase 3 (US1) |
| S2. Identity | Phase 4 (US2) |
| S3. Sessions | Phase 5 (US3), then Phase 6 (US4) |
| Evaluation | Phase 3, in its own lane, depending on nothing |
| Docs, live drill | Phase 1 (the before half), then Phase 7 |

The plan left two shared files for tasks.md to settle: `AgentService.cs` (S2 and S3) and
`ChatEndpoints.cs` (S1 and S3). `ApprovalEndpoints.cs` turned out to be a third, shared by S1 and S2. Each
is settled the same way. Foundation makes the change every lane needs, and one lane owns the file after
that:
- **Both route groups' policies, with their OpenAPI declarations**, land in Foundation. US2 then owns
  `ApprovalEndpoints.cs`, and US3/US4 own `ChatEndpoints.cs`.
- **`SendAsync`'s caller parameter and the caller context around `RunAsync`** land in Foundation. US3
  then owns `AgentService.cs`, and US2 never touches it.
- **The token-presenting test hosts** land in Foundation, so every existing chat and approval test passes
  again the moment the policies do.
- **`SessionOwner` and `PrincipalLogToken`** land in Foundation, because US1's limiter partition and log
  token use the same digest as US3's session key.

After Phase 2, every source and test file has exactly one owning lane (see Lanes).

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: the user story the task belongs to (US1–US4)
- **Developer-run**: only the developer may run it, because it runs `dotnet user-jwts` against
  `NexusOps.AgentHost`, whose user secrets hold the real Azure AI key. Agents never run `dotnet user-jwts`
  or `dotnet user-secrets` against that project.

---

## Phase 1: Setup

- [X] T001 Baseline: in the foundation lane's fresh worktree at `3a6916d`, run
  `dotnet test NexusOps.deployable.slnf` and record the total for `summary.md`.
- [X] T002 [P] Add `Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.16 to
  `NexusOps.AgentHost/NexusOps.AgentHost.csproj` (D1):
  `dotnet add NexusOps.AgentHost package Microsoft.AspNetCore.Authentication.JwtBearer --version 10.0.16`.
  Then `dotnet list NexusOps.AgentHost package --include-transitive` must show `Microsoft.IdentityModel.*`
  at 8.19.2 and no second IdentityModel version (research E6).
- [X] T003 [P] Add `Npgsql` 10.0.4 to `NexusOps.IntegrationTests/NexusOps.IntegrationTests.csproj` (D17).
  It is the version the orchestrator already resolves.
- [X] T004 [P] Run the live **before** half of quickstart.md §4 on today's code, in the main worktree
  (`/home/sleipnir/projects/NexusOps`). Every lane works in its own worktree, so this runs alongside
  Phase 2, but it must finish before T061 brings the implementation into the main worktree.
  - **Why the main worktree.** The Docker volume names hash the AppHost's path, and the after half
    (T065) must reuse these volumes.
  - **Tokens.** Master ignores the `Authorization` header, so give the `chat` helper any placeholder as
    its token, and mint nothing.
  - **Steps 1–7.** Record every status and the key body excerpts in
    `NexusOps.worktrees/_handoff/025-drill/before-notes.md`:
    - step 2's "executes" needs a pending action: ask for "Refund order ORD-0006", then approve that
      reference;
    - step 4: `pg "SELECT column_name FROM information_schema.columns WHERE table_name='OrderActionSagaState'"`
      lists no identity column;
    - step 6: the `DELETE` answers `404`.
  - **Step 8's state**, which must survive the restart:
    - ask for "Refund order ORD-0002" and leave it pending. Record its `CorrelationId` as `REF8`, using
      step 3's `pg` query with `ORD-0002`;
    - send one more chat, and record its `sessionId` as `S0`. Then run
      `rcli PERSIST nexusops:session:v2:$S0`, so the key cannot expire before the after half. Record
      `rcli LLEN`, `rcli TTL` (now `-1`) and `rcli LRANGE nexusops:session:v2:$S0 0 -1 | md5sum`;
    - run `rcli SAVE`, so Redis writes the key to its data volume.
  - **Logs.** Copy every DCP `_out` file (`/tmp/aspire-dcp*/<guid>_out`, deleted when the AppHost
    stops) into `NexusOps.worktrees/_handoff/025-drill/before/`, then stop the AppHost. No other AppHost
    or integration-test run may be active, or their files mix in.
  - **Cleanup.** If the run rewrote `frontend/package-lock.json`, restore it with `git checkout --`.

---

## Phase 2: Foundational (blocks every story)

**Purpose**: the identity types, the authentication wiring, the caller parameter and the test hosts. At
the checkpoint, every existing test passes again, changed only to present a token or pass a caller
(SC-008).

### Contracts

- [X] T005 [P] Create `NexusOps.Contracts/Identity/CallerIdentity.cs` (D3): in namespace
  `NexusOps.Contracts.Identity`, `public sealed record CallerIdentity(string Issuer, string Subject, string? DisplayName)`.
  - Add `public bool IsSameCaller(CallerIdentity other)`. It is true when `Issuer` and `Subject` are both
    equal, compared ordinally. `DisplayName` never takes part.
  - The record's own equality (`==`) includes `DisplayName`, so it must never be used to compare callers
    (data-model.md, "Identity rule").
- [X] T006 [P] In `NexusOps.Contracts/Dtos/OrderAction.cs`, append two values to `OrderActionDecisionOutcome`
  after `NotFound`: `SelfApprovalRefused = 4` and `RequesterUnknown = 5`, each with a doc comment
  (data-model.md, "Decision outcomes"). No existing value may move, because enums travel as numbers on the
  bus.
- [X] T007 Add a trailing optional identity to the four messages (D9, contracts/order-action-messages.md):
  - `CallerIdentity? RequestedBy = null` on `RequestOrderRefund` and `RequestOrderCancellation`, in
    `NexusOps.Contracts/Messages/OrderActionRequestMessages.cs`;
  - `CallerIdentity? DecidedBy = null` on `ApproveOrderAction` and `RejectOrderAction`, in
    `NexusOps.Contracts/Messages/OrderActionDecisionMessages.cs`.

  Every existing producer keeps compiling. Depends on T005.

### AgentHost

- [X] T008 [P] Create `NexusOps.AgentHost/Authentication/CallerAuthenticationOptions.cs` (D4, D5,
  contracts/authentication-settings.md):
  - `SectionName = "CallerAuthentication"`;
  - five keys with their defaults: `SubjectClaimType` (`sub`), `NameClaimType` (`name`), `RoleClaimType`
    (`roles`), `ChatRole` (`NexusOps.Chat`) and `ApproverRole` (`NexusOps.Approver`);
  - the policy names as constants: `ChatPolicy = "chat"` and `ApproverPolicy = "approver"`.
- [X] T009 Create `NexusOps.AgentHost/Authentication/CallerAuthenticationOptionsValidator.cs` (D5). It is an
  `IValidateOptions<CallerAuthenticationOptions>` that also takes `IConfiguration`, and reads the raw
  `Authentication:Schemes:Bearer` section, so its messages name configuration keys.
  - It reports one failure per row of contracts/authentication-settings.md's "Startup validation"
    table, in that table's wording. All failures go into one `ValidateOptionsResult.Fail(IEnumerable<string>)`.
  - It accepts `ValidAudience` or `ValidAudiences:n`, and `ValidIssuer` or `ValidIssuers:n`.
  - `Authority`, and `MetadataAddress` when set, must be absolute `https` URLs, unless
    `RequireHttpsMetadata` parses as `false`.
  - A value of the form `<…>` counts as missing, through `AzureAIOptionsValidator.IsMissing`.
  - It never echoes a value, and least of all a signing key's `Value`.

  Depends on T008.
- [X] T010 [P] Create `NexusOps.AgentHost/Authentication/CallerIdentityFactory.cs` (D3). It is a singleton
  over `IOptions<CallerAuthenticationOptions>`, with `CallerIdentity? FromPrincipal(ClaimsPrincipal principal)`:
  - it returns null unless the principal is authenticated;
  - `Issuer` comes from the `iss` claim, `Subject` from the claim named by `SubjectClaimType`, and
    `DisplayName` from the claim named by `NameClaimType`, which is null when absent;
  - it returns null when the issuer or the subject is missing or blank.

  It never reads a body, a query string or a header. Depends on T005 and T008.
- [X] T011 [P] Create `NexusOps.AgentHost/Authentication/CallerContext.cs` (D8):
  - `public interface ICallerContext { CallerIdentity? Current { get; } IDisposable Begin(CallerIdentity caller); }`;
  - `public sealed class CallerContext : ICallerContext`, over a `static readonly AsyncLocal<CallerIdentity?>`.
    `Begin` sets the value, and returns a scope whose `Dispose` restores the previous value.

  Depends on T005.
- [X] T012 [P] Create `NexusOps.AgentHost/Services/SessionOwner.cs` and
  `NexusOps.AgentHost/Authentication/PrincipalLogToken.cs` (D7, D13; data-model.md, "Values derived from
  a caller"):
  - `SessionOwner.For(CallerIdentity caller)` computes SHA-256 over UTF-8 `Issuer + "\n" + Subject`,
    applies `Convert.ToHexString`, and keeps the first 32 characters. Make it a sealed type with no
    public constructor, so no empty owner can exist. `ToString()` returns the 32 characters;
  - `PrincipalLogToken.For(CallerIdentity caller)` returns the first 8 characters of the same digest;
  - the vector for the tests: issuer `dotnet-user-jwts` and subject `alice` give the owner
    `9E952CC405616020FE6198639A60168E` and the token `9E952CC4`.

  Depends on T005.
- [X] T013 Create `NexusOps.AgentHost/Authentication/CallerAuthenticationExtensions.cs` (D2, D4, D6).
  - **`AddCallerAuthentication(this IServiceCollection services, IConfiguration configuration)`:**
    - `AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer()`, so the framework binds
      `Authentication:Schemes:Bearer` itself;
    - **after** that, `services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IOptions<CallerAuthenticationOptions>>(…)`.
      It sets:
      - `MapInboundClaims = false` and `IncludeErrorDetails = false`;
      - `TokenValidationParameters.RoleClaimType` and `.NameClaimType`, from the options;
      - `Events.OnTokenValidated`, which calls `context.Fail(…)` when the subject claim is missing or
        blank.

      Lifetime validation and the default clock skew stay as they are;
    - `AddAuthorization`, with the policies `chat` and `approver`, each
      `RequireAuthenticatedUser().RequireRole(<the role from the options>)`. There is no
      `FallbackPolicy` (FR-003);
    - `AddOptions<CallerAuthenticationOptions>().Bind(configuration.GetSection(SectionName)).ValidateOnStart()`,
      with the validator registered as `IValidateOptions<CallerAuthenticationOptions>`;
    - `TryAddSingleton<CallerIdentityFactory>()`;
    - `AddRateLimiter(_ => { })`, because `UseRateLimiter` refuses to run without the limiter's services.
  - **`UseCallerPipeline(this WebApplication app)`** calls `UseForwardedHeaders()`, `UseAuthentication()`,
    `UseAuthorization()` and `UseRateLimiter()`, in that order, and nothing else.

  `ICallerContext` is not registered here. Its consumers register it (T015, T038). Depends on T008–T011.
- [X] T014 Wire up `NexusOps.AgentHost/Program.cs`:
  - add `builder.Services.AddCallerAuthentication(builder.Configuration)` beside `AddChatGuardrails`;
  - replace `app.UseChatGuardrails()` with `app.UseCallerPipeline()`, still directly after
    `app.UseExceptionHandler()`.

  Delete `UseChatGuardrails` from `NexusOps.AgentHost/Guardrails/ChatGuardrailServiceExtensions.cs`, since
  its two calls now live in `UseCallerPipeline`. Keep that file's `AddRateLimiter` and
  `ForwardedHeadersOptions` registrations. Depends on T013.
- [X] T015 [P] Thread the caller through `NexusOps.AgentHost/Services/IAgentService.cs` and
  `NexusOps.AgentHost/Services/AgentService.cs` (D8):
  - the signature becomes `SendAsync(string prompt, string? sessionId, CallerIdentity caller, CancellationToken cancellationToken = default)`;
  - the constructor takes `ICallerContext`;
  - the `_agent.RunAsync(…)` call (`AgentService.cs:48`) runs inside `using (_callerContext.Begin(caller)) { … }`,
    and nothing else is inside that scope.

  In `NexusOps.AgentHost/Extensions/AgentServiceExtensions.cs`, add
  `services.TryAddSingleton<ICallerContext, CallerContext>()` beside the `IAgentService` registration. The
  caller does not reach the store yet; US3 adds that. Depends on T011.
- [X] T016 Attach the policies (FR-001, FR-005, contracts/http-endpoints.md):
  - **`NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`:**
    - the `/api/chat` group gets `.RequireAuthorization(CallerAuthenticationOptions.ChatPolicy)`;
    - the handler takes `CallerIdentityFactory`, derives the caller from `httpContext.User`, and passes
      it to `SendAsync`. If the caller is null, which cannot happen behind the policy, it returns
      `Results.Challenge()`;
    - the endpoint declares `.Produces(StatusCodes.Status401Unauthorized)` and
      `.Produces(StatusCodes.Status403Forbidden)`;
    - its description gains one sentence: every call needs a bearer token whose role claim includes the
      chat role, and the answer is 401 without a valid token and 403 without the role.
  - **`NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`:**
    - the `/api/approvals` group gets `.RequireAuthorization(CallerAuthenticationOptions.ApproverPolicy)`;
    - both endpoints declare 401 and 403. Nothing else in this file changes in Phase 2.

  Depends on T010, T013 and T015.

### Test infrastructure and existing tests

- [X] T017 [P] Create the shared test identities and hosts (D16).
  - **`NexusOps.Tests/TestCallers.cs`:** `Alice`, `Bob`, `Carol` and `Dave` as `CallerIdentity` values,
    with `Issuer = TestJwt.Issuer`, and `Subject` and `DisplayName` set to each name in lower case.
  - **`NexusOps.Tests/AgentHost/Authentication/TestJwt.cs`:**
    - `Issuer = "dotnet-user-jwts"` and `Audience = "nexusops-agent-host"`. One random 32-byte key per
      process, with a fixed `Id`;
    - `Settings()`: in-memory configuration in exactly the shape user-jwts writes, meaning
      `Authentication:Schemes:Bearer:ValidIssuer`, `…:ValidAudiences:0` and
      `…:SigningKeys:0:{Id,Issuer,Value,Length}`. It adds `CallerAuthentication:RoleClaimType = role`
      and `CallerAuthentication:NameClaimType = unique_name`, which is the Development shape;
    - `Token(CallerIdentity caller, params string[] roles)`, minted with `JsonWebTokenHandler`. Its claims
      are `sub`, `unique_name`, `iss`, `aud`, `nbf`, `iat` and `exp` (one hour ahead), plus `role`, which
      is a JSON array when there are several roles, as user-jwts writes it (E2). The role names are in
      `Roles.Chat` and `Roles.Approver`. A caller whose `DisplayName` is null gets no `unique_name`;
    - `Token(CallerIdentity caller, string[] roles, Action<IDictionary<string, object>> claims)`: the same
      claims, handed to the callback before signing, so a test can add one (`oid`) or remove one. T022
      needs it, and TestJwt cannot change after Phase 2;
    - `TestCredential`: `None` sends no `Authorization` header, and `Bearer(string token)` sends that
      token;
    - `enum InvalidCredential { Missing, Malformed, Unsigned, WrongKey, WrongIssuer, WrongAudience, Expired, NoSubject }`,
      and `Credential(InvalidCredential)`, which builds each E1 case:
      - no header;
      - `not-a-jwt`;
      - `alg: none`;
      - signed by another key;
      - `iss` set to `someone-else`;
      - `aud` set to `someone-else`;
      - expired 10 minutes ago, which is past the 5-minute skew;
      - no `sub`.

      Every case otherwise carries both roles. Expose them as
      `public static TheoryData<InvalidCredential> AllInvalid`.
  - **`NexusOps.Tests/AgentHost/Authentication/AuthTestHost.cs`:** a minimal loopback host for the
    authentication tests. It has:
    - `CreateSlimBuilder` on `127.0.0.1:0`;
    - configuration cleared, then `TestJwt.Settings()` (with a switch to leave them out) plus extra
      settings;
    - a chosen environment name;
    - `AddCallerAuthentication`, and an optional services callback;
    - `UseCallerPipeline()`, then a mapping callback;
    - `SendAsync(HttpMethod method, string path, TestCredential? credential)`.

  Depends on T005 and T013.
- [X] T018 Migrate `NexusOps.Tests/AgentHost/ChatGuardrails/ChatGuardrailTestHost.cs` (D16):
  - merge `TestJwt.Settings()` into the cleared configuration, ahead of the test's own settings;
  - call `AddCallerAuthentication`, and `UseCallerPipeline()` in place of `UseChatGuardrails()`;
  - `PostChatAsync` gains a trailing `TestCredential? credential = null`:
    - null sends the host's default token, for `TestCallers.Alice` with the chat role only;
    - `TestCredential.None` sends no header;
  - add a general `SendAsync(HttpMethod method, string path, TestCredential? credential = null)` with
    the same default. US4's tests use it for `DELETE`;
  - `FakeChatAgentService.SendAsync` takes the caller and records it, in arrival order (`Callers`).

  Then `ChatFailureResponseTests`, `ConcurrencyGuardrailTests`, `DailyBudgetEndpointTests` and
  `PromptLengthTests` must pass without being edited. If one fails, fix the host, not the test.
  Depends on T014–T017.
- [X] T019 [P] Create `NexusOps.Tests/AgentHost/ApprovalTestHost.cs`, and move
  `NexusOps.Tests/AgentHost/ApprovalTimeoutTests.cs` onto it.
  - **The host:**
    - a loopback host on `127.0.0.1:0`, with `TestJwt.Settings()` and `AddCallerAuthentication`;
    - MassTransit in memory, with request clients for `ApproveOrderAction` and `RejectOrderAction` whose
      timeout is a parameter (default 5 s);
    - `UseRouting()`, `UseCallerPipeline()` and `MapApprovalEndpoints()`;
    - optional `Action<ILoggingBuilder>? logging` and `Action<IServiceCollection>? services` callbacks,
      as `ChatGuardrailTestHost.StartAsync` has. T037 adds its `CapturingLoggerProvider` through
      `logging`, and the host cannot change after Phase 2;
    - fake consumers for both messages, which record every message they receive (`Received`) and answer
      through optional responder functions. Without a responder they never answer, so the request
      times out;
    - `PostAsync(string action, Guid id, TestCredential? credential = null, string? query = null, HttpContent? body = null)`.
      A null credential sends an approver token for `TestCallers.Bob`.
  - **`ApprovalTimeoutTests`** uses the host with a 300 ms timeout and no responders. Its two 504
    assertions are unchanged.

  Depends on T016 and T017.
- [X] T020 [P] Pass a caller everywhere `AgentService` is built or called (FR-017). Every construction
  gets `new CallerContext()`, and every `SendAsync` gets `TestCallers.Alice` as its caller:
  - `NexusOps.Tests/Sessions/AgentServiceTests.cs`: 23 calls, plus its `Create` helpers;
  - `NexusOps.Tests/Sessions/AgentServiceToolsInvokedTests.cs`: 3 calls;
  - `NexusOps.Tests/Sessions/SessionStoreBoundTests.cs`: lines 173 and 177;
  - `NexusOps.Tests/Sessions/SessionStoreLegacyTests.cs`: lines 154, 157 and 164;
  - `NexusOps.Tests/AgentHost/ChatGuardrails/UsageAccountingTests.cs`: the constructor and 5 calls.

  No assertion changes. Depends on T015.
- [X] T021 Checkpoint:
  - `dotnet build NexusOps.deployable.slnf` succeeds, and `dotnet test NexusOps.deployable.slnf` is green
    with T001's count;
  - `AgentServicesStartupTests`, `AzureAIOptionsValidationTests` and `ChatGuardrailOptionsValidationTests`
    pass unedited.

  A test that needed more than a token or a caller is a regression, not a fix.

**Checkpoint**: Foundation ready. Lanes A, B and C start from it; lane E never needed it.

---

## Phase 3: User Story 1 — Only authenticated callers can chat or decide approvals (P1) 🎯 MVP

**Goal**:
- every invalid credential gets one identical 401 before anything else runs, and a missing role gets 403;
- the per-caller allowance belongs to an identity;
- bad settings stop startup;
- the evaluation runner can present a token.

**Independent test**: run this offline:
`dotnet test NexusOps.deployable.slnf --filter "FullyQualifiedName~Authentication|FullyQualifiedName~PerCallerRateLimit|FullyQualifiedName~GuardrailObservability|FullyQualifiedName~Evaluation"`.
Each E1 case gets `401` with `WWW-Authenticate: Bearer` and an empty body. The fakes record no agent call,
no tally write and no bus message.

### Tests (write first; T026 and T027 must fail before T028 and T029)

- [X] T022 [P] [US1] Create `NexusOps.Tests/AgentHost/Authentication/CallerIdentityFactoryTests.cs`. It
  runs through `AuthTestHost`, with a protected `GET /whoami` that returns
  `CallerIdentityFactory.FromPrincipal(User)`:
  - Alice's token gives issuer `dotnet-user-jwts`, subject `alice` and display name `alice`. `sub`
    arrives as `sub`, which proves `MapInboundClaims = false` (E5);
  - with `CallerAuthentication:SubjectClaimType = oid`, a token whose claims gain `oid` (through
    `TestJwt.Token`'s claims callback) gives that subject, and a token with `sub` but no `oid` gets the
    shared 401;
  - a token for `TestCallers.Alice with { DisplayName = null }`, which carries no name claim, gives a
    null display name;
  - `SessionOwner` and `PrincipalLogToken` match T012's vector. Another issuer with the same subject gives
    another owner, and the display name never changes the owner;
  - `IsSameCaller` compares ordinally, needs both the issuer and the subject to match, and ignores the
    display name.
- [X] T023 [P] [US1] Create `NexusOps.Tests/AgentHost/Authentication/CallerAuthenticationOptionsValidationTests.cs`
  (FR-004, SC-007). It validates in-memory configurations:
  - one case per row of contracts/authentication-settings.md's validation table, each asserting the key
    its message names. The cases include an `http` `Authority`, an `http` `MetadataAddress`, and
    `RequireHttpsMetadata = false` allowing `http`;
  - `ValidAudience` and `ValidIssuers:0` are accepted in place of the other forms;
  - an `Authority` of the form `<…>` counts as missing;
  - several faults are reported in one exception;
  - a signing key's `Value` never appears in a message;
  - the TestJwt shape and an `Authority`-only production shape both pass;
  - **at startup:** an `AuthTestHost` without the `Authentication` section throws
    `OptionsValidationException` from `StartAsync`. The message names `Authentication:Schemes:Bearer`
    and contains `dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host`.
- [X] T024 [P] [US1] Create `NexusOps.Tests/AgentHost/Authentication/UnauthenticatedRequestTests.cs`
  (FR-001 to FR-003, SC-001, SC-006):
  - every `InvalidCredential` is sent to `POST /api/chat` (on `ChatGuardrailTestHost`) and to
    `POST …/approve` and `POST …/reject` (on `ApprovalTestHost`). Each answers `401`, with
    `WWW-Authenticate` exactly `Bearer`, no `Content-Type` and an empty body, and the eight responses are
    identical;
  - nothing happened: `FakeChatAgentService.CallCount` is 0, the tally recorded no publish, and the
    approval host's `Received` is empty;
  - afterwards, a valid caller still has its whole allowance: `PerCallerPermitLimit` chats, all `200`;
  - `GET /health` and `GET /alive` answer `200` without a token. They run on an `AuthTestHost` in the
    Development environment that registers health checks and calls `MapDefaultEndpoints()`, beside a
    protected route that answers `401` in the same host.

  Session ending's E1 cases are in US4's `SessionEndingTests.cs` (T052), because that route belongs to
  lane C.
- [X] T025 [P] [US1] Create `NexusOps.Tests/AgentHost/Authentication/AuthorizationTests.cs` (FR-005, US1
  scenario 5, D6):
  - these get `403`, with an empty body, no `Content-Type` and no `WWW-Authenticate`:
    - a token without the chat role (approver-only, or no role at all) on the chat endpoint;
    - a chat-only token on approve, and on reject;
  - a 403 reaches nothing (SC-001, US2 scenario 5). Checked right after the 403s, before any allowed
    call in the same host: `Agent.CallCount` and `Tally.PublishCount` are 0, and the approval host's
    `Received` is empty;
  - a token with both roles gets `200` on the chat, and on approve (with a responder);
  - **order (E3):** with `PerCallerPermitLimit = 1`, three anonymous chats get `401 401 401`, and three
    chats by Dave, who has no role, get `403 403 403`. Alice then gets `200`, then `429`.
- [X] T026 [P] [US1] Rewrite `NexusOps.Tests/AgentHost/ChatGuardrails/PerCallerRateLimitTests.cs` for
  FR-015, and add an anonymous `GET /address` to `ChatGuardrailTestHost.cs` that returns
  `HttpContext.Connection.RemoteIpAddress`:
  - **new:** two identities on one address each get their own allowance (US1 scenario 7);
  - **new:** one identity that arrives through a trusted proxy from two `X-Forwarded-For` addresses
    shares one allowance;
  - `ThroughATrustedProxy_EachForwardedCallerHasItsOwnAllowance` becomes a check that `/address` returns
    the forwarded address through a trusted proxy;
  - `WithNoTrustedProxy_AForwardedAddressIsIgnored_EvenFromLoopback` becomes a check that `/address`
    returns the loopback address despite the header;
  - `BeyondTheAllowance…`, `EndpointsOutsideTheChatGroup_AreNeverLimited` and `AfterTheWindow…` stay as
    they are.
- [X] T027 [P] [US1] In `NexusOps.Tests/AgentHost/ChatGuardrails/GuardrailObservabilityTests.cs` lines
  86–87, the logged `CallerToken` becomes `PrincipalLogToken.For(TestCallers.Alice)` instead of the
  address token. Also assert that no captured log state contains `alice`, `dotnet-user-jwts` or `eyJ`
  (FR-016).

### Implementation

- [X] T028 [P] [US1] Partition the per-caller limiter by identity in
  `NexusOps.AgentHost/Guardrails/ChatGuardrailServiceExtensions.cs` (D7):
  - when `CallerIdentityFactory`, taken from `context.RequestServices`, returns a caller, the key is `p:`
    plus `SessionOwner.For(caller)`;
  - otherwise it is `ip:` plus the address, or `CallerLogToken.Unknown`.

  `TrustedProxies` and the forwarded-header options are unchanged, and the daily budget stays global.
- [X] T029 [P] [US1] Log the caller's token for guardrail refusals (D7):
  - `NexusOps.AgentHost/Guardrails/CallerLogToken.cs`: add `For(CallerIdentity? caller, IPAddress? address)`.
    It returns `PrincipalLogToken.For(caller)` when there is a caller, and the existing address token
    otherwise;
  - `NexusOps.AgentHost/Guardrails/ChatGuardrailLog.cs`: `Refuse` resolves `CallerIdentityFactory` from
    `context.RequestServices`, and logs `CallerLogToken.For(identity, context.Connection.RemoteIpAddress)`.

  `chat_guardrail.rejected` keeps its shape and its EventId, 1801.
- [X] T030 [P] [US1] Write `NexusOps.AgentHost/appsettings.Development.json` in user-jwts' own bytes (D18,
  contracts/authentication-settings.md). The AzureAI placeholders' `<` and `>` must be the literal JSON
  escapes `\u003C` and `\u003E`, so write the file **with Python from Bash, never with an editor or
  the Write tool**. Either of those would turn the escapes back into `<` and `>`. From the repository
  root:

  ```bash
  python3 -I - <<'PY'
  import json, hashlib, pathlib
  obj = {"AzureAI": {"Endpoint": "<your-endpoint>", "DeploymentName": "<your-deployment>"},
         "Authentication": {"Schemes": {"Bearer": {"ValidAudiences": ["nexusops-agent-host"], "ValidIssuer": "dotnet-user-jwts"}}},
         "CallerAuthentication": {"RoleClaimType": "role", "NameClaimType": "unique_name"}}
  text = json.dumps(obj, indent=2).replace("<", chr(92) + "u003C").replace(">", chr(92) + "u003E")
  p = pathlib.Path("NexusOps.AgentHost/appsettings.Development.json")
  p.write_bytes(text.encode())
  print(hashlib.md5(p.read_bytes()).hexdigest())
  PY
  ```

  Then check:
  - the printed md5 is `9948e71b98b96ff5e9ab55051c0e5c25`, research E2's fixed point;
  - `tail -c1` prints `}`, so there is no trailing newline;
  - `grep -c u003C` on the file prints `2`.

  No signing key goes into this file. T064, run by the developer, checks that `dotnet user-jwts` leaves
  it unchanged.

### Evaluation lane (depends on nothing)

- [X] T031 [P] [US1] Write the tests first, in `NexusOps.Tests/Evaluation/LiveRunnerTests.cs` (FR-018,
  contracts/evaluation-runner.md), using the existing fake `HttpMessageHandler`:
  - with a token, each `POST /api/chat` carries `Authorization: Bearer <token>`, and the `/health` probe
    carries none;
  - a chat that answers `401` or `403` throws `CredentialRejectedException` naming that status, rather
    than recording a failed case;
  - `LiveEvaluation.RunAsync`:
    - reachable with no token: exit `0`, and no `/api/chat` request;
    - the first chat answers `401`: exit `1`, and exactly one `/api/chat` request. Use a two-case
      dataset written to a temporary file;
    - unreachable: exit `0`, as today;
  - the existing cases still pass.
- [X] T032 [P] [US1] Implement it (D15):
  - **`NexusOps.Evaluation/LiveRunner.cs`:** the constructor becomes
    `LiveRunner(HttpClient httpClient, string? bearerToken = null)`. `RunCaseAsync` puts the header on its
    own request message, never in `DefaultRequestHeaders`, so the probe stays anonymous. On `401` or `403`
    it throws `CredentialRejectedException`, and its catch-all lets that exception through;
  - **`NexusOps.Evaluation/CredentialRejectedException.cs`:** it carries the `HttpStatusCode`;
  - **`NexusOps.Evaluation/LiveEvaluation.cs`:** `public static Task<int> RunAsync(CliOptions options, HttpClient httpClient, string? bearerToken)`,
    which holds the live flow moved out of `Program.cs`'s `RunLiveAsync`:
    - after the probe and before the dataset loads, no token means `ConsoleReport.WriteMissingToken(baseUrl)`
      and exit `0`;
    - a `CredentialRejectedException` means `ConsoleReport.WriteCredentialRejected(status)` and exit `1`;
  - **`NexusOps.Evaluation/Program.cs`:** reads `AGENTHOST_BEARER_TOKEN`, where blank counts as unset, and
    calls `LiveEvaluation.RunAsync`. The token is not a `CliOptions` member, so a record's generated
    `ToString` can never print it. There is no command-line flag;
  - **`NexusOps.Evaluation/ConsoleReport.cs`:**
    - `WriteSkipped` gains the token step;
    - `WriteMissingToken` prints `SKIPPED: live evaluation needs a bearer token.` and the contract's two
      steps;
    - `WriteCredentialRejected` prints one line: the token was not accepted (`401`), or lacks the chat
      role (`403`).

    Nothing prints the token.

  `--validate-only` is unchanged.
- [X] T033 [US1] Checkpoint: the US1 filter and the full suite are green.

**Checkpoint**: US1 works on its own. Anonymous chats and approvals are refused, and health stays open.

---

## Phase 4: User Story 2 — Every decision is attributable, and nobody approves their own request (P1)

**Goal**:
- the requester comes from the chat's authenticated caller, and the decider from the approval's;
- the saga records both, and refuses a self-approval (403) and the approval of an action with no
  recorded requester (409), leaving both pending.

**Independent test**: run this offline:
`dotnet test NexusOps.deployable.slnf --filter "FullyQualifiedName~OrderActionSaga|FullyQualifiedName~CallerContextTool|FullyQualifiedName~ApprovalEndpoint|FullyQualifiedName~ToolCancellation"`.
Then, with Docker, run `NexusOps.IntegrationTests` (FR-020).

### Tests (write first)

- [X] T034 [P] [US2] Create `NexusOps.Tests/Tools/CallerContextToolTests.cs` (FR-006, D8, E4).
  - **Setup.** Build a `ServiceCollection` with:
    - `AddToolHandlers`, logging and `AddHttpClient`;
    - MassTransit's in-memory test harness, with fake consumers for `RequestOrderRefund` and
      `RequestOrderCancellation`. They record the message and answer an `OrderActionRequestResult`.

    Resolve `IList<AITool>`, and find the two mutation tools by `ToolNames`.
  - **Cases:**
    - both `JsonSchema` values equal their schemas at `3a6916d`, so neither gains an identity property.
      Capture those schemas before T038 changes `OrderTools`;
    - invoked inside `CallerContext.Begin(TestCallers.Alice)`, each message's `RequestedBy` is Alice;
    - with injected `requestedBy` and `nexusops.caller` arguments, the message still carries the
      context's caller;
    - with no caller set, each tool returns a failed `ToolResult`, and no message reaches a consumer;
    - two concurrent invocations, one under Alice and one under Bob, each send their own caller.
- [X] T035 [P] [US2] In `NexusOps.Tests/Tools/ToolCancellationTests.cs` line 57, construct `OrderTools` with
  `new CallerContext()`.
- [X] T036 [P] [US2] Extend `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs` (FR-007 to FR-010,
  SC-002, SC-003; data-model.md's decision table).
  - **Existing tests.** Each of the 19 message constructions gains an identity: `RequestedBy: TestCallers.Alice`
    on the requests, and `DecidedBy: TestCallers.Bob` on the decisions. Without it, the existing
    approvals would answer `RequesterUnknown` or fault.
  - **New cases:**
    - on a request, the saga records Alice in `RequestedByIssuer`, `RequestedBySubject` and
      `RequestedByName`;
    - Alice approves her own request and gets `SelfApprovalRefused`. The state stays `AwaitingApproval`,
      `DecidedAt` and `DecidedBy*` stay null, and no `BeginOrderActionExecution` is published. Bob then
      approves: the action executes, with `DecidedBy*` set to Bob and `DecidedAt` set;
    - Alice rejects her own request: `Rejected`, with Alice as the decider;
    - a request without `RequestedBy`: Bob's approval gets `RequesterUnknown` and the action stays
      pending; Bob's rejection gets `Rejected`;
    - an approve and a reject without `DecidedBy` fault (`Fault<ApproveOrderAction>`,
      `Fault<RejectOrderAction>`), and the row is unchanged;
    - the identity rule: Alice under another display name is still refused, and Alice's subject under
      another issuer may approve;
    - Alice's and Bob's approvals sent concurrently give exactly one `BeginOrderActionExecution`, and the
      refusal never counts as the decision (FR-009);
    - once a decision exists, the requester's own approval gets `AlreadyDecided`, as anyone's does.
- [X] T037 [P] [US2] Create `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` (FR-007, D12), on
  `ApprovalTestHost` with responders:
  - **the decider is the token's caller:** with Bob's token, the received `ApproveOrderAction.DecidedBy`
    is Bob (issuer, subject, display name), and likewise for reject. A JSON body naming another
    `decidedBy`, and a `?decidedBy=` query, change nothing;
  - **mapping:**
    - `Approved`, `AlreadyDecided`, `NotFound` and `Rejected` answer `200`, with the body unchanged;
    - `SelfApprovalRefused` answers `403`, with a ProblemDetails carrying contracts/http-endpoints.md's
      title and detail, plus `outcome` and `approvalReference`;
    - `RequesterUnknown` answers `409` in the same way;
  - **the log:** both refusals log `approval.refused` with `{Outcome} {CallerToken} {ApprovalReference}`,
    where the token is `PrincipalLogToken.For(TestCallers.Bob)`. No log state contains `bob` or
    `dotnet-user-jwts` (checked with a `CapturingLoggerProvider`, added through the host's `logging`
    callback).

### Implementation

- [X] T038 [US2] Give the mutation tools their caller (D8):
  - **`NexusOps.AgentHost/Tools/OrderTools.cs`:** the primary constructor takes `ICallerContext callerContext`.
    `RequestOrderRefundAsync` and `RequestOrderCancellationAsync` read `callerContext.Current`:
    - when it is null, they return
      `ToolResult<OrderActionRequestResult>.Fail("The request could not be attributed to a caller, so it was not sent.")`
      without publishing anything;
    - otherwise they set `RequestedBy` on the message.

    The method signatures do not change;
  - **`NexusOps.AgentHost/Tools/ToolHandlerExtensions.cs`:** add
    `services.TryAddSingleton<ICallerContext, CallerContext>()`.
- [X] T039 [P] [US2] Add six nullable `string` properties to
  `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaState.cs` (D11): `RequestedByIssuer`,
  `RequestedBySubject`, `RequestedByName`, `DecidedByIssuer`, `DecidedBySubject` and `DecidedByName`.
  `OrderActionDbContext` needs no mapping change.
- [X] T040 [US2] Change `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs` (D10):
  - in both `Initially` branches, record the request's `RequestedBy`, or nothing when it is absent;
  - in `During(AwaitingApproval)`, replace
    `When(Approve).Then(…).Publish(…).TransitionTo(Executing)` with `.ThenAsync(HandleApproveAsync)`.
    It applies the decision table in order:
    1. no `DecidedBy`: throw `InvalidOperationException`;
    2. requester unknown: respond `RequesterUnknown`;
    3. `DecidedBy.IsSameCaller(requester)`: respond `SelfApprovalRefused`;
    4. otherwise: set `DecidedAt` and `DecidedBy*`, keep the response address and request id as today,
       publish `BeginOrderActionExecution` and transition to `Executing`.

    The two refusals change no property and stay in `AwaitingApproval`;
  - `HandleRejectAsync` throws when `DecidedBy` is null, and otherwise records `DecidedBy*` beside
    `DecidedAt`;
  - the two refusal messages are contracts/order-action-messages.md's, with `ExecutionOutcome` null;
  - every other state is unchanged.

  Depends on T039.
- [X] T041 [US2] Generate the migration from the repository root (D11):
  `DOTNET_ROOT=/home/sleipnir/.dotnet ~/.dotnet/tools/dotnet-ef migrations add AddRequesterAndDecider --project NexusOps.WorkflowOrchestrator --context OrderActionDbContext --output-dir OrderAction/Migrations`.
  - If design time asks for connection strings, set dummy `ConnectionStrings__workfloworchestrator` and
    `ConnectionStrings__rabbitmq`. `migrations add` never connects.
  - Check that `Up` adds exactly the six nullable `text` columns, that `Down` drops them, and that the
    model snapshot changes only by them.

  The files are `NexusOps.WorkflowOrchestrator/OrderAction/Migrations/<timestamp>_AddRequesterAndDecider.cs`,
  its `.Designer.cs`, and `OrderActionDbContextModelSnapshot.cs`. Depends on T040.
- [X] T042 [P] [US2] Change `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`, and create
  `NexusOps.AgentHost/Endpoints/ApprovalLog.cs` (D12):
  - both handlers take `HttpContext` and `CallerIdentityFactory`. They build `DecidedBy` from the
    principal only, and return `Results.Challenge()` when there is none;
  - approve maps:
    - `SelfApprovalRefused` to `403`;
    - `RequesterUnknown` to `409`.

    Each answers through `Results.Problem`, with the contract's `type`, title and detail, and the
    extensions `outcome` and `approvalReference`. Every other outcome stays `200`, with the unchanged
    body. The 504 path is untouched;
  - `ApprovalLog` is a `static partial` class in `ChatGuardrailLog`'s style, with the category
    `NexusOps.AgentHost.Approvals` and
    `[LoggerMessage(EventId = 2501, Level = LogLevel.Information, Message = "approval.refused {Outcome} {CallerToken} {ApprovalReference}")]`.
    Both refusals log it, with `PrincipalLogToken.For(caller)`;
  - OpenAPI: approve declares `.ProducesProblem(403)` and `.ProducesProblem(409)`, and its description
    names the two refusals.
- [X] T043 [US2] Extend `NexusOps.IntegrationTests` (FR-020, D17):
  - **`WorkflowOrchestratorFixture.cs`:** add a reader for one `OrderActionSagaState` row by
    `CorrelationId`, returning `CurrentState`, `RequestedBy*`, `DecidedBy*` and `DecidedAt`. It uses
    `Npgsql` and `GetConnectionStringAsync("workfloworchestrator")`;
  - **`WorkflowOrchestratorIntegrationTests.cs`:** every action message carries identities.
    - `ActionSaga_BlocksUntilApproval_ThenExecutesOnApprove` (ORD-0004): Alice requests. Her approval
      gets `SelfApprovalRefused`, and the order is unchanged. Bob's gets `Executed`. The row shows
      requester alice, decider bob, and a `DecidedAt`;
    - `ActionSaga_RejectsCleanly…` (ORD-0007): the row records the decider;
    - **new** (ORD-0005): a refund of 10.00 requested **without** `RequestedBy`. Approving it gets
      `RequesterUnknown`, and rejecting it gets `Rejected`. The test also proves that a message in the
      old shape is still accepted.

  Depends on T040 and T041.
- [X] T044 [US2] Checkpoint:
  - the US2 filter and the full suite are green;
  - `dotnet build NexusOps.IntegrationTests` compiles;
  - with Docker running, and no AppHost running, `dotnet test NexusOps.IntegrationTests` passes. CI runs
    it only on a push to master.

**Checkpoint**: US2 works on its own, over the in-memory harness and the real bus.

---

## Phase 5: User Story 3 — A conversation belongs to the caller who started it (P2)

**Goal**: the session key becomes `nexusops:session:v3:{owner}:{id}`. Another caller's identifier reads as
missing, and v2 keys are never touched.

**Independent test**: run this offline, over `InMemorySessionListStore`:
`dotnet test NexusOps.deployable.slnf --filter "FullyQualifiedName~Sessions"`.

### Tests (write first)

- [X] T045 [US3] In `NexusOps.Tests/Sessions/Doubles.cs`, `FakeConversationStore` implements the
  owner-taking signatures from T048, and records the owner of every call.
- [X] T046 [P] [US3] Create `NexusOps.Tests/Sessions/SessionOwnershipTests.cs` (FR-011 to FR-013, SC-004).
  It uses a real `AgentService` and `RedisConversationStore` over `InMemorySessionListStore`, built the
  way `SessionStoreLegacyTests` builds them:
  - Alice starts a session, and Bob presents its identifier:
    - Bob gets a new `sessionId`;
    - the model receives none of Alice's messages;
    - Alice's list (`ElementsOf`) and its TTL (`TtlOf`) are unchanged;
    - Alice's next turn sees her full history;
  - the store is unavailable (`HangOn`) when Bob presents Alice's identifier, and recovers before the
    save. Bob's turn lands under Bob's owner only, and Alice's key is untouched;
  - Alice and Bob saving on the same identifier at the same moment land in two different keys;
  - a v2 key with the same identifier is never read, written or deleted (`Calls`);
  - nothing is logged for the mismatch: no `session.degraded`, and no event naming it.
- [X] T047 [P] [US3] Move the existing store tests to the owner-scoped key (FR-017):
  - **`NexusOps.Tests/Sessions/RedisConversationStoreTests.cs`:** every `GetHistoryAsync`,
    `AppendTurnsAsync` and `DeleteSessionAsync` passes an owner. `Keys_UseTheV2Prefix` becomes
    `Keys_UseTheV3OwnerPrefix`, and the assertions at lines 208, 220 and 237 expect
    `nexusops:session:v3:{owner}:abc`;
  - **`NexusOps.Tests/Sessions/SessionStoreAtomicityTests.cs`:** `KeyOf` builds the v3 key, and the calls
    pass an owner;
  - **`NexusOps.Tests/Sessions/SessionStoreBoundTests.cs`:** the read, save and delete calls pass an
    owner;
  - **`NexusOps.Tests/Sessions/SessionStoreLegacyTests.cs`:** the store calls pass an owner, and the `V2`
    helper becomes a v3 helper, `Current(owner, id)`, for the unreadable and wrong-type cases.
    `ALegacySession_ReadsAsMissing_AndIsNeverTouched` seeds a v2 key beside 002's hash, and both stay
    untouched (FR-012);
  - **`NexusOps.Tests/Sessions/AgentServiceTests.cs`:** one new assertion, that every store call carries
    `SessionOwner.For(TestCallers.Alice)`.

  T048 gives `DeleteSessionAsync` its owner too, so the five existing deletions (one in
  `RedisConversationStoreTests`, four in `SessionStoreBoundTests`) take one here, or T050 cannot build.
  T053 changes only what they expect.

### Implementation

- [X] T048 [US3] Scope the store by owner, in `NexusOps.AgentHost/Services/IConversationStore.cs` and
  `NexusOps.AgentHost/Services/RedisConversationStore.cs` (D13):
  - `GetHistoryAsync`, `AppendTurnsAsync` and `DeleteSessionAsync` take `SessionOwner owner` as their
    first parameter;
  - `Key(owner, sessionId)` is `nexusops:session:v3:{owner}:{sessionId}`.

  The Lua save, the list shape, the cap, the TTL and the bound are unchanged.
- [X] T049 [US3] In `NexusOps.AgentHost/Services/AgentService.cs`, compute `SessionOwner.For(caller)` once
  per `SendAsync`, and pass it to `ResolveSessionAsync`'s read and `PersistAsync`'s save. The save's
  owner comes from the turn's caller, so a save after an outage can only land in the caller's own key
  (FR-013).
- [X] T050 [US3] Checkpoint: the Sessions filter and the full suite are green.

**Checkpoint**: US3 works on its own. A leaked identifier is useless to anyone else.

---

## Phase 6: User Story 4 — A caller can end their conversation (P3)

**Goal**: `DELETE /api/chat/sessions/{sessionId}` ends the caller's own session. It answers `204` when the
store confirms, `503` when it cannot, and `400` for a malformed identifier, and it sits outside the chat
guardrails.

**Independent test**: run this offline:
`dotnet test NexusOps.deployable.slnf --filter "FullyQualifiedName~SessionEnding|FullyQualifiedName~SessionStoreBound|FullyQualifiedName~RedisConversationStore"`.

### Tests (write first)

- [X] T051 [US4] Update the store doubles:
  - `NexusOps.Tests/Sessions/InMemorySessionListStore.cs`: `DeleteAsync` returns whether a key was
    removed;
  - `NexusOps.Tests/Sessions/Doubles.cs`: `FakeConversationStore.DeleteSessionAsync` returns a configurable
    `bool`, by default `true`.
- [X] T052 [P] [US4] Create `NexusOps.Tests/Sessions/SessionEndingTests.cs` (FR-014, SC-005,
  contracts/http-endpoints.md).
  - **At the store:**
    - Alice ends her session: `true`, the key is gone, and her next turn starts fresh;
    - Alice ends Bob's identifier: `true`, and Bob's key is intact;
    - an unknown identifier gives `true`, and so does a repeat;
    - `session.ended` is logged with the session token and `Removed` (true or false), never with the raw
      identifier.
  - **At the endpoint**, on `ChatGuardrailTestHost`, with a `RedisConversationStore` over
    `InMemorySessionListStore` registered through its `services` callback, sending with
    `SendAsync(HttpMethod.Delete, …)`:
    - Alice's own session: `204` with an empty body. Another caller's, an unknown one and a repeat: `204`,
      with the other caller's key intact;
    - a non-canonical identifier: `400` ValidationProblem with `errors.sessionId`, and no store call;
    - a hanging or failing store: `503`, with the contract's ProblemDetails;
    - every `TestJwt.AllInvalid` case: `401`, `WWW-Authenticate: Bearer`, an empty body. These moved here
      from T024;
    - a token without the chat role: `403`, and the list store recorded no call (`Calls` is empty);
    - outside the guardrails (D14): with the daily budget spent, with the concurrency ceiling full
      (`Hold`), and beyond `PerCallerPermitLimit` deletions, every deletion still answers `204`.
- [X] T053 [P] [US4] Update the existing deletion tests for the confirmed result. T047 already gave each
  call its owner, so only the expectations change. The tests are named, not numbered, because T047
  edits these files first:
  - `RedisConversationStoreTests.DeleteSession_RemovesHistory`: the deletion returns `true`;
  - in `NexusOps.Tests/Sessions/SessionStoreBoundTests.cs`:
    - `ADeleteThatNeverAnswers_IsBounded_AndLogged` and `ACutOffCall_IsNeverRetried`: the deletion times
      out and returns `false`. The first still logs one `session.degraded` timeout, as before;
    - `ACancelledDelete_IsNotLogged`: `false`, and still nothing logged;
    - `AHealthyStore_UnderALargeBound_CutsNothingOff`: the store is healthy, so the deletion returns
      `true`. Its closing `Assert.Empty(logs.Entries)` would now fail on T055's `session.ended`, so the
      only entry it allows is one `session.ended` with `Removed` true.

### Implementation

- [X] T054 [P] [US4] In `NexusOps.AgentHost/Services/ISessionListStore.cs` and
  `NexusOps.AgentHost/Services/RedisSessionListStore.cs`, `DeleteAsync` becomes `Task<bool>`: true when a
  key was removed. `KeyDeleteAsync` already returns that.
- [X] T055 [US4] In `NexusOps.AgentHost/Services/IConversationStore.cs` and
  `NexusOps.AgentHost/Services/RedisConversationStore.cs`, the signature becomes
  `Task<bool> DeleteSessionAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default)`:
  - **`true`** when the store confirmed the deletion, whether or not a key existed. It then logs
    `logger.LogInformation("session.ended {SessionIdPrefix} {Removed}", SessionLogToken.For(sessionId), removed)`;
  - **`false`** after a fault or a timeout, logged as `session.degraded`, as today;
  - **`false`, unlogged,** when the caller's token was cancelled.

  It stays bounded and is never retried. The read path's two `BestEffortAsync` deletions ignore the new
  result. Depends on T054.
- [X] T056 [P] [US4] Move `IsWellFormed` out of `NexusOps.AgentHost/Services/AgentService.cs` into a new
  `NexusOps.AgentHost/Services/SessionIds.cs`, as `public static bool IsWellFormed(string? sessionId)`,
  which accepts a canonical `D`-format GUID. `AgentService` calls it from there.
- [X] T057 [US4] In `MapChatEndpoints` (`NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`), map a second
  group, `/api/chat/sessions`, with `.WithTags("Chat")` and
  `.RequireAuthorization(CallerAuthenticationOptions.ChatPolicy)`, and **without** `WithChatGuardrails()`
  (D14). It holds `MapDelete("/{sessionId}", …)`:
  - its parameters are `string sessionId`, `HttpContext`, `CallerIdentityFactory`, and
    `[FromServices] IConversationStore store`. The attribute lets a host with no store still build the
    endpoint, instead of inferring a body;
  - a malformed identifier gets `Results.ValidationProblem` on `sessionId`, and the store is not touched;
  - it calls `store.DeleteSessionAsync(SessionOwner.For(caller), sessionId, CancellationToken.None)`.
    `true` gets `Results.NoContent()`, and `false` gets a `503` `Results.Problem` with the contract's
    type, title and detail;
  - OpenAPI: the name `EndSession`, a summary and a description, `.Produces(204)`,
    `.ProducesValidationProblem()`, `.Produces(401)`, `.Produces(403)` and `.ProducesProblem(503)`.

  Depends on T055 and T056.
- [X] T058 [US4] Checkpoint: the US4 filter and the full suite are green.

**Checkpoint**: every story works on its own.

---

## Phase 7: Polish & verification

- [X] T059 [P] Update README.md (FR-022, D19), where each topic already lives:
  - **`### 2. Configure Azure AI Foundry credentials`** gains a sibling step for the local identity:
    - the `dotnet user-jwts create` command, with `--valid-for 1d`;
    - the signing key lives in user secrets beside the Azure AI key, and the issuer and audience are
      committed;
    - `git status` stays clean afterwards;
    - `agent-host` refuses to start until the command has run;
  - **`### 5. Send a query`:** every curl carries `Authorization: Bearer $TOKEN`, and a missing token
    gets `401`;
  - **`### Conversation sessions`:** a session belongs to its caller, and another caller's identifier
    starts a new session. Document `DELETE /api/chat/sessions/{sessionId}` with its `204`, `400` and
    `503`;
  - **`### Chat cost guardrails`:** the per-caller allowance is per identity;
  - **`## Saga Designs` → `### OrderActionSaga`:** the requester and the decider are recorded. A
    self-approval gets `403 SelfApprovalRefused`. An action from before the upgrade gets
    `409 RequesterUnknown`, and must be rejected and requested again;
  - **configuration tables** for `Authentication:Schemes:Bearer` (production: `Authority` and
    `ValidAudiences`) and `CallerAuthentication` (five keys, their defaults, the Development values),
    with the `oid` advice for Entra and other issuers with pairwise subjects (D3);
  - **`## Evaluation`:** `AGENTHOST_BEARER_TOKEN`, the SKIPPED banner without it, and exit `1` on a
    `401` or `403`.
- [X] T060 [P] Update CLAUDE.md (FR-022, D19):
  - **Configuration:** the two sections, their environment-variable forms, their validation, and the
    `oid` advice;
  - **Running the Application:** the `dotnet user-jwts create` step, and curl examples with
    `Authorization: Bearer`;
  - **the Session Management bullet:** sessions are bound to their caller, through the owner-scoped v3
    key, and can be ended with the DELETE route;
  - **the Health endpoints bullet:** health stays anonymous, while chat, session ending and approvals
    need a token;
  - **the Architecture line and the Key Design Decisions line on the approval gate:** the approver must
    be someone other than the requester;
  - **Current Build State:** a feature 025 entry in the 021 entry's shape, written after T066. It gives
    the test total from T061 and the drill's results, plus the non-obvious findings: `IncludeErrorDetails`
    (E1), `MapInboundClaims` (E5), the middleware order (E3), the caller context and injected arguments
    (E4), the user-jwts fixed point (E2), and the lazy `https` check (D5). Update the `NexusOps.Tests`
    bullet's total and coverage list too.

  Do not edit historical `specs/`.
- [X] T061 Integrate the lanes into the main worktree (see Lanes), only after T004 has finished: first
  Foundation, then lanes A, E, B and C. After Phase 2 their files are disjoint, so each applies cleanly.
  Then run:
  - `dotnet build NexusOps.deployable.slnf`;
  - `dotnet test NexusOps.deployable.slnf`, and record the total;
  - `dotnet build NexusOps.IntegrationTests`;
  - `dotnet run --project NexusOps.Evaluation -- --validate-only`.
- [X] T062 Sweep the diff for security (FR-016). Workers never commit, so the feature's new files are
  still untracked here, and plain `git grep` skips untracked files. Every search therefore passes
  `--untracked`:
  - `git grep --untracked -nE "IncludeErrorDetails|ShowPII|UseHttpLogging|AddHttpLogging" -- '*.cs'`
    finds only `IncludeErrorDetails = false`;
  - no log call takes a `CallerIdentity`, a subject, an issuer, a display name, a token or an
    `Authorization` header;
  - `git grep --untracked -n -A4 SigningKeys -- ':!specs'` shows no key material. Every `Value` it shows
    is computed at run time, as in `TestJwt`, or is a placeholder such as `<base64>`;
  - the md5 of `NexusOps.AgentHost/appsettings.Development.json` is still
    `9948e71b98b96ff5e9ab55051c0e5c25`.
- [X] T063 Prove startup validation live (SC-007), before any signing key exists for AgentHost: start
  `dotnet run --project NexusOps.AppHost` on the integrated branch. `agent-host` must fail at startup,
  with a message that names `Authentication:Schemes:Bearer` and gives the `dotnet user-jwts create`
  command. Read it from agent-host's DCP `_out` file, not from the AppHost's terminal. Then stop the
  AppHost.
- [X] T064 **Developer-run.** Mint the drill's tokens, and check the tracked file (D18; quickstart.md §1
  and §4):
  - run `mkdir -p ~/.nexusops-drill && chmod 700 ~/.nexusops-drill`;
  - run `dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name alice --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token > ~/.nexusops-drill/alice.jwt`,
    and likewise for `bob` (both roles), `carol` (`--role NexusOps.Chat` only) and `dave` (no `--role`).
    Then run `chmod 600 ~/.nexusops-drill/*.jwt`;
  - `git status --short NexusOps.AgentHost/appsettings.Development.json` must print nothing, and the
    file's md5 must still be `9948e71b98b96ff5e9ab55051c0e5c25`. If it prints ` M`, user-jwts rewrote the
    file: restore it with `git checkout --`, and record the deviation for `summary.md`.

  From here on, the agent reads each token with `$(cat ~/.nexusops-drill/<name>.jwt)`, and never prints
  one.
- [X] T065 Run the live **after** half of quickstart.md §4 on the integrated branch, from the main
  worktree, so it reuses T004's volumes:
  - **Before anything else:** start the AppHost, and check that `rcli EXISTS nexusops:session:v2:$S0` is
    `1` and that `pg` still shows `REF8` in `AwaitingApproval`;
  - **steps 1–8, in order:**
    - step 2: Carol's approval uses a random reference and must get `403`. A request that reached the
      saga would answer `200 NotFound`;
    - step 8 uses `REF8` and `S0` from T004. `S0`'s `TTL` must still be `-1`, and its `LRANGE` md5 must
      match T004's;
  - **logs:** copy the DCP `_out` files into `NexusOps.worktrees/_handoff/025-drill/after/` before
    stopping the AppHost;
  - **pass criteria:** every "After" cell holds, and
    `grep -E 'alice|bob|dotnet-user-jwts|eyJ'` over agent-host's and workflow-orchestrator's `_out`
    files finds nothing;
  - **cleanup:** `rcli DEL nexusops:session:v2:$S0`. If the run rewrote `frontend/package-lock.json`,
    restore it with `git checkout --`. The developer may delete `~/.nexusops-drill/`.
- [X] T066 Write `specs/025-authn-approver-identity/summary.md`, as 021's was written. It holds:
  - the before and after table, with statuses and key body excerpts;
  - the identity columns read back from Postgres, and the session checks;
  - the result of the log grep;
  - the test totals from T001 and T061;
  - the startup failure message from T063, and the user-jwts check from T064;
  - every deviation.
- [X] T067 Final review:
  - re-read every changed `.cs` file for TODOs and leftover debugging;
  - `/health` still answers anonymously, and its readiness semantics are unchanged;
  - `git status` shows only this feature's files, with `.vscode/` untracked and never staged.

**Post-merge, not in this branch:** in a plain-git `###-` follow-up branch, mark ISSUES.md SEC-1 and SEC-2
`fixed-in-#NN` and fix their echoes (FR-022), as #156 did for SEC-3. The spike proposed three register
entries: broker and service-to-service trust (high), approver discovery (low), and a per-identity token
budget (low). They await the user's decision.

---

## Dependencies & Execution Order

### Phase dependencies

- **Setup (Phase 1):** T001–T003 come first, in the foundation lane. T004 touches no source file. It runs
  in the main worktree at any time before T061.
- **Foundational (Phase 2):** T005–T021, after T002. They block US1 to US4. Within the phase:
  - T005 comes before T007, T010, T011, T012 and T017;
  - T008 comes before T009, T010 and T013;
  - T013 comes before T014, T016, T017 and T019;
  - T015 comes before T016 and T020;
  - T014 to T017 come before T018, and T016 and T017 before T019.
- **US1 (Phase 3):** after Phase 2, except the evaluation tasks T031–T032. Those depend on nothing, and can
  start at once.
- **US2 (Phase 4):** after Phase 2. It is independent of US1.
- **US3 (Phase 5):** after Phase 2. It is independent of US1 and US2.
- **US4 (Phase 6):** after US3, in the same lane, because it changes the same store files (T048 before
  T055).
- **Polish (Phase 7):**
  - T059 and T060 can be drafted during the stories, but T060's build-state entry waits for T066;
  - T061 needs every story, and T004;
  - T062 to T066 follow T061, in order.

### Story dependencies

- US1, US2 and US3 need only Phase 2. None of them reads another's code.
- US4 needs US3's owner-scoped store.
- The MVP is Phase 2 plus US1. Authentication alone closes the anonymous path to the model and to the
  approval gate.
- In a deployment, US2's AgentHost and orchestrator ship together, or the orchestrator first (plan,
  Design notes).

### Lanes (herdr, one worktree each; workers never commit)

| Lane | Worktree | Tasks | Files owned |
|---|---|---|---|
| Live | main | T004, later T063–T065 | none: it runs the AppHost and the drill |
| Foundation | `impl-025-foundation` | T001–T003, T005–T021 | both `.csproj` changes; `NexusOps.Contracts/{Identity/CallerIdentity,Dtos/OrderAction,Messages/OrderActionRequestMessages,Messages/OrderActionDecisionMessages}.cs`; `NexusOps.AgentHost/Authentication/*`, `Services/SessionOwner.cs`, `Program.cs`, `Extensions/AgentServiceExtensions.cs`; the Phase 2 edits to `Services/{IAgentService,AgentService}.cs`, `Endpoints/{ChatEndpoints,ApprovalEndpoints}.cs` and `Guardrails/ChatGuardrailServiceExtensions.cs`; `NexusOps.Tests/TestCallers.cs`, `AgentHost/Authentication/{TestJwt,AuthTestHost}.cs`, `AgentHost/{ApprovalTestHost,ApprovalTimeoutTests}.cs`; the Phase 2 edits to `ChatGuardrailTestHost.cs`, `UsageAccountingTests.cs` and four `Sessions/*Tests.cs` |
| A: authentication | `impl-025-auth` | T022–T030, T033 | `NexusOps.AgentHost/Guardrails/{ChatGuardrailServiceExtensions,CallerLogToken,ChatGuardrailLog}.cs`, `appsettings.Development.json`; `NexusOps.Tests/AgentHost/Authentication/*Tests.cs`; `NexusOps.Tests/AgentHost/ChatGuardrails/{ChatGuardrailTestHost,PerCallerRateLimitTests,GuardrailObservabilityTests}.cs` |
| E: evaluation | `impl-025-eval` | T031–T032 | `NexusOps.Evaluation/{Program,LiveRunner,LiveEvaluation,CredentialRejectedException,ConsoleReport}.cs`, `NexusOps.Tests/Evaluation/LiveRunnerTests.cs` |
| B: identity | `impl-025-identity` | T034–T044 | `NexusOps.AgentHost/Tools/{OrderTools,ToolHandlerExtensions}.cs`, `Endpoints/{ApprovalEndpoints,ApprovalLog}.cs`; `NexusOps.WorkflowOrchestrator/OrderAction/{OrderActionSaga,OrderActionSagaState}.cs` and `OrderAction/Migrations/*`; `NexusOps.Tests/Tools/{CallerContextToolTests,ToolCancellationTests}.cs`, `WorkflowOrchestrator/OrderActionSagaTests.cs`, `AgentHost/ApprovalEndpointTests.cs`; `NexusOps.IntegrationTests/{WorkflowOrchestratorFixture,WorkflowOrchestratorIntegrationTests}.cs` |
| C: sessions | `impl-025-sessions` | T045–T058 | `NexusOps.AgentHost/Services/{IConversationStore,RedisConversationStore,ISessionListStore,RedisSessionListStore,AgentService,SessionIds}.cs`, `Endpoints/ChatEndpoints.cs`; `NexusOps.Tests/Sessions/*` |
| Docs | main, after integration | T059, T060, T066 | README.md, CLAUDE.md, `summary.md` |

- Lane E starts from `3a6916d`. Lanes A, B and C start from Foundation's result, applied to each worktree
  as a patch, as 021 did with `021-foundation.patch`.
- After Phase 2, `TestJwt.cs`, `AuthTestHost.cs`, `TestCallers.cs`, `ApprovalTestHost.cs` and
  `CapturingLoggerProvider.cs` are read, never changed. Lane C uses `ChatGuardrailTestHost` only through
  its `services` callback and its `SendAsync` helper, and never edits it.
- Each lane runs `dotnet test NexusOps.deployable.slnf` in its own worktree. Only lane B runs
  `NexusOps.IntegrationTests`, and never while an AppHost runs.

---

## Parallel Example

```text
# Phase 2, inside the foundation lane, once T005 and T008 exist:
T009 validator   T010 CallerIdentityFactory   T011 CallerContext   T012 SessionOwner + PrincipalLogToken
# then, once T013 exists:
T014 Program.cs   T015 AgentService   T017 TestJwt + AuthTestHost
# then, once T016 and T017 exist:
T018 ChatGuardrailTestHost   T019 ApprovalTestHost   T020 callers in the session tests

# After Phase 2, four lanes run at once (lane E may start even before Phase 2):
Lane A: T022, T023, T024, T025, T026, T027 (tests) → T028, T029, T030 → T033
Lane E: T031 → T032
Lane B: T034, T035, T036, T037 (tests) → T038, T039, T042 → T040 → T041 → T043 → T044
Lane C: T045, T046, T047 (tests) → T048 → T049 → T050 → T051, T052, T053 (tests) → T054, T056 → T055 → T057 → T058

# Meanwhile, the live lane runs T004 in the main worktree.
```

---

## Implementation Strategy

### MVP first (US1)

1. Setup and Foundational, with T004 running in the main worktree.
2. US1. The anonymous path to the model and to the approval gate is closed here.
3. **Stop and validate:** the US1 filter and the full suite.

### Incremental delivery

1. Foundation and US1 close SEC-1's anonymous path.
2. US2 records the requester and the decider, and refuses self-approval. That closes the rest of SEC-1.
3. US3 binds each session to its caller, which closes SEC-2's disclosure path.
4. US4 lets a caller end a session, which closes SEC-2's revocation gap.
5. Polish: the docs, the after half of the drill, and `summary.md`.

US2 ships its migration with it. Its AgentHost and orchestrator deploy together, as the AppHost runs them.

---

## Notes

- [P] tasks touch different files, and have no dependency on an incomplete task.
- Commit nothing until the user triggers `/conventional-commit`. Workers never commit, and never write
  memory.
- Agents never run `dotnet user-jwts` or `dotnet user-secrets` against `NexusOps.AgentHost`. T064 is the
  developer's. No token is ever printed, or put on a command line in a transcript.
- Never write `NexusOps.AgentHost/appsettings.Development.json` with an editor or the Write tool (T030).
- Never put the Redis or Postgres password on a command line. The `rcli` and `pg` helpers read it inside
  the container.
- Never read the AppHost's terminal wholesale, because it prints the dashboard's login token. Read the DCP
  `_out` files instead.
- Live runs can rewrite `frontend/package-lock.json`. Restore it with `git checkout`.
