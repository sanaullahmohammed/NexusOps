# Feature 025: live verification record (T004, T061–T065)

**Date:** 2026-12-10.

**Topology:** `dotnet run --project NexusOps.AppHost` on WSL2, from the main worktree, with
Docker-provisioned Redis, RabbitMQ and PostgreSQL. Both runs used the same data volumes, so the after run
could act on state left by the before run. Real Azure AI Foundry settings came from user secrets. All
guardrails had their defaults, which allow 10 chats per caller per 60 s.

AgentHost was reached through the DCP proxy at `http://localhost:5186`. Its stdout came from DCP's capture
files, copied out before each shutdown. No secret or token was printed:
- `redis-cli` ran inside the Redis container, with `REDISCLI_AUTH` taken from the container's own
  environment;
- each token was read from `~/.nexusops-drill/<name>.jwt` into a mode-600 curl header file, in a private
  temporary directory that was deleted on exit.

**Identities.** There were four drill callers, minted by the developer with `dotnet user-jwts` (T064):

| Caller | Roles |
|---|---|
| alice | `NexusOps.Chat`, `NexusOps.Approver` |
| bob | `NexusOps.Chat`, `NexusOps.Approver` |
| carol | `NexusOps.Chat` |
| dave | none |

**Order.** Each run went:
1. steps 1–6;
2. step 8, whose state the before run set up;
3. a 70 s pause, so the rate-limit window could reset;
4. step 7, which spends the loopback caller's whole allowance.

## Before and after

The before run was today's code (`3a6916d`, T004), which ignores `Authorization`, so its tokens were
placeholders. The after run was the integrated feature branch (T065).

| # | Check | Before (`3a6916d`) | After (integrated branch) |
|---|---|---|---|
| 1 | chat with no token, then `GET /health` with no token | chat `200`, with no `WWW-Authenticate`; health `200` | chat **`401`**, `WWW-Authenticate: Bearer`, an empty body and no `Content-Type`; health `200 {"status":"healthy"}` |
| 2 | dave (no role) chats; carol (no approver role) approves | dave `200`. carol's approval of a pending ORD-0006 refund answered `200 Approved/Executed`, and the order was refunded 199.99 | dave **`403`**, empty body. carol **`403`**, empty body, for a random reference: the role check runs before any lookup |
| 3 | alice requests a refund of ORD-0004, then approves her own request | `200 Approved/Executed`: ORD-0004 refunded 134.97 by its own requester | the request answered `200` with `toolsInvoked=["request_order_refund"]`. Her approval: **`403`** `application/problem+json`, `"outcome":"SelfApprovalRefused"`, with the contract's title and detail. ORD-0004 was unchanged (`shipped`, no refund). Row: `AwaitingApproval`, requester alice, decider null, `DecidedAt` null |
| 4 | bob approves the same reference | `200 AlreadyDecided`, because alice's self-approval had already executed. No identity column existed | **`200 Approved/Executed`**: ORD-0004 refunded 134.97. Row: `Completed`, requester alice, decider bob, `DecidedAt` 07:20:20.81Z |
| 5 | alice starts session S and gives a code word; bob presents S | bob got `200` with the **same** S and the answer "The code word is teal-falcon". Alice's list went from 2 to 4 messages, and its TTL was refreshed (1794 → 1799) | bob got `200` with a **new** `sessionId`. He was not given alice's history: the model asked what "code word" meant. Alice's key `nexusops:session:v3:{owner}:{S}` was unchanged (LLEN 2 → 2, TTL 1795 → 1790, not refreshed). No key exists for bob with S's id, and no v2 key was created |
| 6 | bob ends S; alice ends S twice; alice ends `not-a-guid`; alice chats with S | `404 404 404`, and the session still existed (EXISTS 1). Alice kept S | bob **`204`**, and alice's key survived (EXISTS 1). alice **`204 204`**, and it was gone (EXISTS 0). `not-a-guid`: **`400`** ValidationProblem with `errors.sessionId`. Alice's next chat with S got a **new** `sessionId` |
| 7 | after the pause: 11 chats with no token, then alice | `10×200`, then `429` with `Retry-After: 60`. alice then got `429`: an anonymous caller on the same address had used up her allowance | `11×401`: an anonymous call is refused before the rate limiter and spends no allowance. alice **`200`** |
| 8 | REF8: a refund requested on `3a6916d`, so it has no requester. bob approves, then rejects | (state only) REF8 `15f472e7-…` was left `AwaitingApproval` | approve: **`409`**, `"outcome":"RequesterUnknown"`, with the contract's text. The row was unchanged (`AwaitingApproval`, requester, decider and `DecidedAt` all null). reject: **`200 Rejected`**. Row: `Rejected`, requester null, decider bob, `DecidedAt` set. The 6 columns were added by the migration to a row created before them, and they read back null |
| 8 | S0, a v2 session written on `3a6916d` (PERSIST, so TTL −1); alice presents it | (state only) LLEN 2, md5(`LRANGE 0 -1`) `8d6f8e5d…` | `200` with a **new** `sessionId`. The v2 key was untouched: EXISTS 1, TTL −1, LLEN 2, and the md5 was identical. It was deleted afterwards, as cleanup |

**Postgres.** Each identity column was read back from `"OrderActionSagaState"` by `CorrelationId`, as
the table in steps 3, 4 and 8 shows. Every value is a subject. The issuers and display names went to the
same row, and the drill did not print them.

**Sessions.** Every session check read the live Redis keys directly: LLEN, TTL, EXISTS, and an md5 of the
list. In step 5, bob's turn was saved under bob's own owner, with a new id. Nothing reached alice's key.

## Log grep (after run)

The log checked was agent-host's DCP capture: `after/`, 11 files, in the drill's handoff folder.

Events:
```
approval.refused SelfApprovalRefused 9E952CC4 94664a81-4294-474a-972d-f15f305577aa
session.ended 4E5FF093 False        # bob ends alice's S: his own key did not exist
session.ended 4E5FF093 True         # alice ends S
session.ended 4E5FF093 False        # alice ends it again
approval.refused RequesterUnknown 86FD0759 15f472e7-7403-4194-93b5-6b880fd6ff0d
```

`9E952CC4` is alice's `PrincipalLogToken`, the same test vector that `CallerIdentityFactoryTests` pins for
(`dotnet-user-jwts`, `alice`).

Leak checks across all 11 files:

| Text searched for | Lines found |
|---|---|
| `eyJ` (any JWT) | 0 |
| `alice` | 0 |
| `bob` | 0 |
| `dotnet-user-jwts` (the issuer) | 0 |
| `Authorization: Bearer` | 0 |

The only secret-shaped match was StackExchange.Redis's own `password=*****`, already masked, as in the
before run.

## Startup validation (T063)

This ran on the integrated branch, before any signing key existed for AgentHost. `agent-host` failed at
startup, read from its DCP capture:

```
Microsoft.Extensions.Options.OptionsValidationException: Authentication:Schemes:Bearer needs Authority (an OIDC issuer) or SigningKeys (local development). For local development, run: dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name <your-name> --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d
```

`/health` did not answer, and the AppHost was then stopped.

## user-jwts check (T064, developer-run)

The developer ran `_handoff/025-drill/mint-tokens.sh`. It minted alice, bob, carol and dave into
`~/.nexusops-drill/`, mode 600, without printing them. The first run also created the signing key in
AgentHost's user secrets.

The md5 of `NexusOps.AgentHost/appsettings.Development.json` stayed
`9948e71b98b96ff5e9ab55051c0e5c25`, so the committed bytes are `dotnet user-jwts`' fixed point (E2, D18).
With that key in user secrets, agent-host then started cleanly for the after run.

## Test totals

| Point | Unit (`NexusOps.deployable.slnf`) | Integration |
|---|---|---|
| T001 baseline (`3a6916d`) | 312/312 | not run |
| Foundation (T021) | 312/312 | not run |
| Lane E (T032) | 318/318 | not run |
| Lane A (T033) | 356/356 | not run |
| Lane B (T044) | 338/338 | 5/5 (`--it`, real RabbitMQ and Postgres) |
| Lane C (T058) | 342/342 | not run |
| **Integrated (T061)** | **418/418** (106 new) | **5/5** |

Every lane total and the integrated one were rerun in Release with `ci-dotnet.sh`: restore, build, test,
`--validate-only`, and the IntegrationTests build. Every step was green.

## Deviations

- **T064's `git status` check.** It was replaced by the md5 check alone.
  `appsettings.Development.json` is changed and uncommitted on this branch, so `git status` reports it
  as ` M` whatever `user-jwts` does. The md5 is the real check, and it held.
- **The before run used placeholder tokens.** Today's code ignores `Authorization`, so nothing was
  minted until T064, which was after T063, as T063 requires.
- **Step 2's approval target differs.** Before, carol approved a real pending ORD-0006 refund, to show
  the approval executing. After, she approved a random reference: the role check refuses her before
  any lookup, so the target cannot change the outcome.
- **Lane order.** Lane C did T051 and T053–T056 during US3, because T047 and T048 changed signatures
  that the store doubles and `AgentService` need in order to compile. T052 was still written red before
  T057.
- **Foundation's validator** also reports a blank or placeholder `CallerAuthentication:<Key>`, which is
  the contract's last row. With `RequireHttpsMetadata=false`, it accepts an `http` `Authority`.
  `OnTokenValidated` chains to any earlier handler before its own subject check. To check the frozen
  helpers, a temporary smoke-test file was used and deleted before the checkpoint.
- **Migration stamp.** `dotnet-ef` 10.0.11, running on runtime 10.0.16, stamped `ProductVersion`
  `10.0.16`. Lane B reset it to `10.0.11` in the snapshot and the Designer file, so the snapshot
  changes only by the six columns, as T041 requires.
- **Saga tests.** A request's fault goes to the requester's address, so the saga tests assert faults
  through `harness.Sent`, not `Published`. The approval `200` body still serialises `decisionStatus`
  as a number, unchanged, and T037 asserts that.
- **Docs.** The docs lane wrote T059 and most of T060. The orchestrator then fixed three README
  wordings:
  - which endpoints need a token;
  - the evaluation example, which now captures the token with `$(…)` rather than
    `export …=<token>`, so it stays out of shell history;
  - the order of the v2 and v3 keys in the legacy-session note.
- **Interruption.** The Claude Pro 5-hour usage limit stopped lanes A, B and C mid-task. They were
  resumed at 07:07 UTC, from their progress files, with no work lost.
- **Lockfile.** Each AppHost run rewrote `frontend/package-lock.json`. It was restored with
  `git checkout --` each time, and both lockfiles' md5 matched the pre-run copies.
