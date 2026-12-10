# Quickstart: Caller Authentication, Approver Identity and Session Ownership

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Contracts**: [contracts/](contracts/)

## 1. One-time local setup

AgentHost now refuses to start without authentication settings, just as it does without its Azure AI
settings. Development needs one extra step per developer:

```bash
# Creates a signing key in AgentHost's user secrets (first run only) and prints a token.
dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host \
  --name alice --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token

git status --short NexusOps.AgentHost/appsettings.Development.json   # must print nothing (research D18)
dotnet run --project NexusOps.AppHost
```

- The issuer and audience are already committed in `appsettings.Development.json`. Only the signing key
  is per developer, and it lives in user secrets, beside the Azure AI key.
- Until the key exists, `agent-host` fails at startup. Its message names
  `Authentication:Schemes:Bearer` and prints the command above.
- **Agents never run `dotnet user-jwts` or `dotnet user-secrets` against `NexusOps.AgentHost`**, because
  its user-secrets store holds the real Azure AI key. A developer mints the tokens, and probes use
  scratch projects.
- **Production** sets `Authentication:Schemes:Bearer:Authority` and `ValidAudiences` to its OIDC issuer,
  and `CallerAuthentication:SubjectClaimType` to `oid` on Entra
  ([contracts/authentication-settings.md](contracts/authentication-settings.md)).

## 2. Calling the API

```bash
AH=http://localhost:5186
ALICE=$(dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name alice --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token)
BOB=$(dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name bob --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token)

# Chat as alice. Without the header the answer is 401.
curl -s -X POST "$AH/api/chat" -H "Authorization: Bearer $ALICE" -H 'Content-Type: application/json' \
  -d '{"prompt":"Refund order ORD-0004"}'

# Approving one's own request: 403, outcome SelfApprovalRefused, and the action stays pending.
curl -s -X POST "$AH/api/approvals/$REF/approve" -H "Authorization: Bearer $ALICE"
# Another approver: 200 Approved/Executed. The saga row records alice as requester and bob as decider.
curl -s -X POST "$AH/api/approvals/$REF/approve" -H "Authorization: Bearer $BOB"

# End one's own session: 204 (also for an unknown or someone else's identifier), 503 if unconfirmed.
curl -s -o /dev/null -w '%{http_code}\n' -X DELETE "$AH/api/chat/sessions/$SESSION" -H "Authorization: Bearer $ALICE"
```

`$REF` is the approval reference the chat reports. `$SESSION` is the `sessionId` it returned.

## 3. Offline verification (FR-019)

`dotnet test NexusOps.deployable.slnf` runs every case below. It needs no identity provider, no network
and no credential: the real JwtBearer handler validates tokens signed with an in-memory key (research
D16). The file names are planned. tasks.md fixes them.

| Requirement | Shown by |
|---|---|
| FR-001, FR-002, SC-001: every invalid credential gets one identical 401, and nothing else happens | `AgentHost/Authentication/UnauthenticatedRequestTests.cs`. Each E1 case runs against chat, approve and reject; session ending's run in `SessionEndingTests.cs`, because that route belongs to US4's lane. The fakes record no agent, store or tally call, the bus harness sees no message, and a valid caller still has its full allowance afterwards |
| FR-003, SC-006: health stays open | the same file: `/health` and `/alive` answer without a token |
| FR-004, SC-007: refuse to start, naming every key | `AgentHost/Authentication/CallerAuthenticationOptionsValidationTests.cs`, one case per row of the contract's table (an `http` `Authority` included), plus a startup test whose host fails with the named keys and the `dotnet user-jwts` command |
| FR-005: rights per endpoint, and 403 is distinct from 401 | `AgentHost/Authentication/AuthorizationTests.cs`. A 403 reaches nothing: no agent call, no tally write, no bus message |
| FR-006: the requester comes from the caller, never from the model | `Tools/CallerContextToolTests.cs`. Both schemas are pinned, an injected `requestedBy` argument is ignored, a tool with no caller fails closed, and two concurrent runs stay isolated |
| FR-007 to FR-010, SC-002, SC-003: recording, self-approval, requester unknown, races | `WorkflowOrchestrator/OrderActionSagaTests.cs` for the decision table in data-model.md (self-approval refused, then another approver executes; self-reject allowed; requester unknown; missing decider faults; a concurrent self-approval and a valid approval give exactly one execution), and `AgentHost/ApprovalEndpointTests.cs` for the decider taken from the token and the 200, 403 and 409 mapping |
| FR-011 to FR-013, SC-004: session ownership | `Sessions/SessionOwnershipTests.cs`. B presents A's identifier and gets a new one, the model sees none of A's history, and A's list and TTL are unchanged. When the store is unavailable and then recovers, B's save lands under B's owner only. A v2 key with the same identifier is never read |
| FR-014, SC-005: ending a session | `Sessions/SessionEndingTests.cs`: the owner ends it; ending someone else's is 204 with theirs intact; unknown is 204, and so is a repeat; a malformed identifier is 400 with the store untouched; a stall is 503; every E1 case is 401; no chat role is 403; a spent budget or a full concurrency ceiling never blocks it |
| FR-015: the allowance is per identity | `AgentHost/ChatGuardrails/PerCallerRateLimitTests.cs`, a deliberate change: two identities on one address have separate allowances, and one identity on two addresses shares one. The forwarded-header trust tests check the rewritten address directly |
| FR-016: tokens only | `GuardrailObservabilityTests.cs` (the caller token), `ApprovalEndpointTests.cs` (`approval.refused` has no raw identity), `SessionEndingTests.cs` (`session.ended`) |
| FR-017, SC-008: nothing else changes | the existing suites, changed only to present tokens, apart from FR-015's deliberate change |
| FR-018: the evaluation runner | `Evaluation/LiveRunnerTests.cs`: the header is sent; with no token, SKIPPED and exit 0; a 401 or 403 stops the run with exit 1 |
| FR-020: the real bus | `NexusOps.IntegrationTests` (push to master): self-approval refusal, the other approver executing, identities read back from Postgres, requester unknown |

## 4. Live drill (FR-021)

The drill runs **before** (master `3a6916d`) and **after** (this branch), on the real AppHost with real
Azure AI. Its transcript goes in `summary.md`. Prompts are kept to a few words, so model calls stay short
and cheap.

**Identities.** A developer mints each token with `dotnet user-jwts create … --valid-for 1d -o token`:

| Name | Roles | Used for |
|---|---|---|
| `ALICE` | Chat, Approver | requester; self-approval; session owner |
| `BOB` | Chat, Approver | the other approver; presents alice's session |
| `CAROL` | Chat | approving without the approver role |
| `DAVE` | none | chatting without the chat role |

**Helpers.** These are 021's container helpers. No password is ever on a command line.

```bash
REDIS=$(docker ps --format '{{.Names}}' | grep -m1 '^redis-');  PG=$(docker ps --format '{{.Names}}' | grep -m1 '^postgres-')
rcli() { docker exec "$REDIS" sh -c 'REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli "$@"' _ "$@"; }
pg()   { docker exec "$PG" sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -U postgres -d workfloworchestrator -At -c "$1"' _ "$1"; }
owner() { python3 -I -c 'import hashlib,sys; print(hashlib.sha256(("dotnet-user-jwts\n"+sys.argv[1]).encode()).hexdigest()[:32].upper())' "$1"; }
chat() { curl -s -X POST "$AH/api/chat" -H "Authorization: Bearer $1" -H 'Content-Type: application/json' -d "$2"; }
```

If Redis serves TLS, add 021's `--tls` detection to `rcli`.

**On master only, before the branch run:** create the state that step 8 needs.
- Alice asks for a refund of `ORD-0002`, and the request is left pending.
- Alice starts a session `S0` (a v2 key). Then `rcli PERSIST nexusops:session:v2:$S0`, so the key cannot
  expire before the branch run, and record its `LLEN` and the md5 of its `LRANGE … 0 -1`.
- `rcli SAVE`, so Redis writes the key to its data volume before the AppHost stops.

Then switch branches and restart the AppHost. Postgres and Redis keep their volumes.

| # | Step | Before (master) | After (branch) |
|---|---|---|---|
| 1 | `curl -i -X POST $AH/api/chat -H 'Content-Type: application/json' -d '{"prompt":"hi"}'` with no token, then `GET /health` with no token | `200`, then `200` | `401` with `WWW-Authenticate: Bearer` and an empty body, then `200` |
| 2 | `chat $DAVE '{"prompt":"hi"}'`; `POST approve` with `$CAROL`: before, on a refund of `ORD-0006` asked for first; after, on a random reference | `200`; executes | `403`; `403`, nothing sent to the bus (a request that reached the saga would answer `200 NotFound`) |
| 3 | Alice: "Refund order ORD-0004". Take `REF` from `pg "SELECT \"CorrelationId\" FROM \"OrderActionSagaState\" WHERE \"OrderId\"='ORD-0004' AND \"CurrentState\"='AwaitingApproval'"`. Alice approves `REF` | `200 Approved/Executed`: self-approval goes through | `403` `SelfApprovalRefused`. The order is unchanged (`GET order-service /orders/ORD-0004`), and the row is still `AwaitingApproval` with `RequestedBySubject=alice` |
| 4 | Bob approves `REF`, then `pg` reads `RequestedBySubject, DecidedBySubject, DecidedAt` | (no identities recorded) | `200 Approved/Executed`. Requester `alice`, decider `bob`, `DecidedAt` set. The order shows `refunded` |
| 5 | Alice: "Remember the code word teal-falcon." She gets `S`. Then `chat $BOB '{"prompt":"What is the code word?","sessionId":"S"}'`. Then `rcli LLEN nexusops:session:v3:$(owner alice):S` and its `TTL`, before and after bob's turn | bob's answer uses alice's history, and `S` is returned | bob gets a **new** `sessionId`, and the model does not know the word. Alice's list length is unchanged, and its TTL is not refreshed |
| 6 | Bob `DELETE /api/chat/sessions/S`; then alice `DELETE` it, twice; then `rcli EXISTS …:$(owner alice):S`; then alice chats with `S` | `404` (no route) | bob `204`, with alice's key intact. Alice `204`, then `204` again. `EXISTS` is `0`. The chat returns a new `sessionId` |
| 7 | After a 60 s pause, so the earlier steps' permits have expired: 11 chats with no token (step 1's `curl`, with its `Content-Type`), then alice once (default allowance: 10 per 60 s) | 10× `200`, `429`; alice `429`, starved | 11× `401`; alice `200`, because no permit was spent |
| 8 | Bob approves the `ORD-0002` reference created on master; then rejects it. Alice presents `S0` | (n/a) | approve `409` `RequesterUnknown`, reject `200 Rejected`. `S0` gets a new `sessionId`, and `rcli EXISTS nexusops:session:v2:S0` is still `1`, untouched: its `TTL` is still `-1`, and its `LLEN` and `LRANGE` md5 are master's. Afterwards, `rcli DEL` it |

**Pass criteria.** Every "After" cell holds. No log line carries a raw subject, issuer, name or token.
Check with `grep -E 'alice|bob|dotnet-user-jwts|eyJ'` on the AgentHost and orchestrator logs, which must
find nothing outside the saga row.
