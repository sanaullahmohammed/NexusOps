# NexusOps

An AI agent orchestrator that separates cognition from durable workflow execution. An AI agent handles natural language understanding and tool selection. A message-driven saga orchestrator handles long-running workflows, approval gates, failure recovery, and compensation. The two meet at a clean boundary — the agent publishes commands to a message bus when work needs durability, and queries workflow status when results are needed.

Ships with one domain, **E-Commerce Operations**. The orchestration core names that domain only in its composition layer: the tools, agent instructions, approval endpoints, sagas, and service wiring. Another domain would replace that layer as well as the domain services (see [ISSUES.md QUA-7](ISSUES.md#qua-7)).

---

## Why this project

NexusOps is a proof-of-concept that translates patterns from fintech operations engineering into agentic-AI workflow design. Three patterns carry over directly:

- **Multi-source aggregation → investigation fan-out.** Reconciling an incident across trading, settlement, and reference-data systems maps to `OrderInvestigationSaga` fanning out reads across Order, Inventory, and Product services in parallel and returning partial results under degradation.
- **Maker-checker approval → the human approval gate.** Financial operations rarely let one actor both propose and execute a state-changing action. `OrderActionSaga` encodes the same discipline: any mutation (refund, cancel) pauses in an `AwaitingApproval` state until a human approves it — the notification that reports the outcome afterward isn't a second approval step of its own, it inherits that same decision as its consent (see [Key Design Decisions](#key-design-decisions)). An action that nobody decides in time expires, and nothing is executed.
- **Compensation on partial failure → saga compensation.** Reversing a partially-applied write when a downstream leg fails is the same shape whether the leg is a trade settlement or a refund whose confirmation notification never sent.

The AI agent supplies the natural-language front end; the saga orchestrator supplies the durability guarantees an operations team would expect from any system that touches money or inventory. Curated tools stand in for a governed API surface — the agent gets named capabilities, never raw database or endpoint access.

---

## Architecture

```mermaid
graph TD
    %% Define Nodes
    Foundry[Azure AI Foundry<br/><i>LLM Inference, Eval, Tracing</i>]
    Client([API Client<br/><i>curl / future chat UI</i>])
    Redis[(Redis<br/>session cache)]

    subgraph Host [Agent Host]
        AH[ASP.NET Core + Agent Framework]
        AH_D[• Session & context management<br/>• Tool selection & reasoning<br/>• Middleware redaction, telemetry]
    end

    subgraph Direct [Direct Tools - HTTP]
        Prod[Product Service]
        Order[Order Service]
        Inv[Inv. Svc]
    end

    subgraph Async [Workflow Tools - AMQP]
        RMQ[[RabbitMQ]]@{ "type" : "queue" }
        subgraph Orch [Workflow Orchestrator]
            MT[MassTransit Sagas]
            MT_D[• OrderInvestigation<br/>• OrderAction]
        end
        PG[(PostgreSQL<br/>saga state)]
    end

    Notify[Notification Service<br/><i>Node.js/TS</i>]

    subgraph Scaffold [Scaffold — Server does not yet call Agent Host]
        WebUI([Browser])
        FE[Frontend<br/><i>React + Vite</i>]
        Server[NexusOps.Server<br/><i>ASP.NET Core BFF</i>]
    end

    %% Connections
    Foundry <==> |HTTPS| AH
    Client <==> |HTTP| AH
    AH <==> |Session cache| Redis

    AH ==> |Direct Tools HTTP| Prod
    AH ==> |Direct Tools HTTP| Order
    AH ==> |Direct Tools HTTP| Inv

    AH ==> |Workflow Tools AMQP| RMQ
    RMQ ==> MT
    MT -.-> |PostgreSQL| PG
    
    %% Async Back-channel
    MT ==> |AMQP| Prod
    MT ==> |AMQP| Order
    MT ==> |AMQP| Inv
    MT ==> |AMQP| Notify

    %% Scaffold — Server serves the built frontend today (dev proxy + published static files);
    %% it does not yet call Agent Host
    WebUI --> FE
    FE <==> |dev proxy / serves built files| Server
    Server -.-> |planned| AH

    %% Styles
    style AH fill:#2d3436,color:#fff,stroke:#fff
    style Foundry fill:#0984e3,color:#fff,stroke:#74b9ff
    style RMQ fill:#e67e22,color:#fff,stroke:#d35400
    style MT fill:#2d3436,color:#fff,stroke:#fff
    style Redis fill:#c0392b,color:#fff,stroke:#e74c3c
```

### Two Communication Paths

Every request follows one of two paths, decided by the AI agent:

**Direct Path** — Simple, single-service read queries. Agent Host calls a domain service via HTTP, LLM synthesizes the answer. Fast, synchronous.

**Saga Path** — Complex multi-service investigations or actions with side effects. Agent Host publishes a command to RabbitMQ. A MassTransit saga coordinates the work durably across services, handles partial failure, and gates side effects behind human approval.

---

## Tech Stack

| Component | Technology | Status |
|---|---|---|
| AI Reasoning | Microsoft Agent Framework | Implemented |
| Durable Orchestration | MassTransit + RabbitMQ | Implemented |
| Model Provider | Azure AI Foundry | Implemented |
| Evaluation | Dependency-light console runner (`NexusOps.Evaluation`) | Implemented |
| App Orchestration & Observability | Aspire | Implemented |
| Agent Host | ASP.NET Core | Implemented |
| Workflow Orchestrator | ASP.NET Core + Entity Framework Core | Implemented |
| Domain Services (Product, Order, Inventory) | ASP.NET Core Minimal APIs | Implemented |
| Notification Service | Node.js + TypeScript + amqplib (no framework) | Implemented |
| Saga Persistence | PostgreSQL | Implemented |
| Message Broker | RabbitMQ | Implemented |

---

## Sample Domain: E-Commerce Operations

The sample domain simulates the backend systems of an e-commerce platform. A user types natural language queries and the agent handles everything — from simple lookups to multi-service investigations with approval-gated actions.

### Domain Services

**Product Service** — Product catalog: name, description, price, category, weight. Read-only.

**Order Service** — Orders and order items with lifecycle statuses: pending, processing, shipped, delivered, delayed, cancelled, refunded. Anomalous orders additionally carry an anomaly reason — delayed, missing, or payment-failed — which is what `investigate_order_anomaly` filters on.

**Inventory Service** — Stock levels per product. Supports investigation queries like "why was this order delayed" (stock was zero at time of order).

**Notification Service** — Consumes `NotificationRequested`, published on every `OrderActionSaga` terminal outcome that follows a human decision (rejected; executed, failed, failed-and-compensated or requires-reconciliation after approval), and when an action expires undecided. The expiry is the only outcome notified without a decision; a pre-approval validation failure publishes none. The service logs one structured JSON line per notification. One that it cannot read is [kept for a person to look at](#kept-notifications), and after any broker failure it reconnects and says so in its log. Built in Node.js/TypeScript (no framework, just `amqplib`) to demonstrate polyglot interop with MassTransit's wire protocol.

### Example Queries

| Query | Path |
|---|---|
| "What's the status of order ORD-0001?" | Direct → Order Service |
| "Which orders have been shipped?" | Direct → Order Service |
| "What's the current stock for SKU-ELEC-001?" | Direct → Inventory Service |
| "Why was order ORD-0001 delayed?" | Saga → OrderInvestigationSaga fans out to Order + Inventory + Product services |
| "Refund order ORD-0004" | Saga → OrderActionSaga with approval gate |

---

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (or current supported version)
- [Node.js 24+](https://nodejs.org/)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)
- Azure AI Foundry credentials (endpoint URL, API key, deployment name)

---

## Getting Started

### 1. Clone the repository

```bash
git clone https://github.com/<your-username>/NexusOps.git
cd NexusOps
```

### 2. Configure Azure AI Foundry credentials

**Use user secrets.** `appsettings.Development.json` is tracked by Git, so a key placed there is one
`git commit -a` away from being published. User secrets live outside the repository entirely:

```bash
cd NexusOps.AgentHost
dotnet user-secrets set "AzureAI:ApiKey"         "<your-api-key>"
dotnet user-secrets set "AzureAI:Endpoint"       "<your-endpoint>"
dotnet user-secrets set "AzureAI:DeploymentName" "<your-deployment>"
```

All three settings are required. AgentHost validates them at startup and **refuses to start**,
naming every offending key, if any is missing, still a `<…>` placeholder, or (for the endpoint) not
an absolute http(s) URL — so `dotnet run --project NexusOps.AppHost` without them shows `agent-host`
failing at startup with a clear message rather than running Healthy and failing every chat request.

The endpoint is the address of your resource, `https://<resource>.openai.azure.com/` or
`https://<resource>.services.ai.azure.com/`. AgentHost uses the **Responses API** at its `/openai/v1/` address, which it
appends when it is missing. The model must be available on that API.

`AzureAI:ReasoningEffort` is optional: `None`, `Low`, `Medium`, `High` or `ExtraHigh`. Without it the model's own default
applies. Tools work with every effort the model supports. AgentHost asks the provider not to store the responses.

`AzureAI:CallTimeoutSeconds` is the longest that one call to the model may take, with the client's own repeats: 45 by default, 5–600.
A chat with tools makes several calls, and each has this limit. Raise it if you use a high reasoning effort: a longer answer than that now ends as a
`500`. See [When the AI model fails](#when-the-ai-model-fails).

**Rolling back:** some models, such as `gpt-6-luna`, refuse tools with reasoning on the older Chat Completions API. An AgentHost from
before feature 037 then answers every chat with a `500`. Change the model first.

For CI and containers, use the standard environment-variable forms instead:
`AzureAI__Endpoint`, `AzureAI__DeploymentName`, and `AzureAI__ApiKey` (the key may alternatively come
from the `AZURE_AI_FOUNDRY_API_KEY` fallback alias).

The non-secret values may also be set in `appsettings.Development.json`, which ships with
placeholders showing the shape (the placeholders themselves count as *missing* — replace them, or
override them with user secrets or environment variables):

```json
{
  "AzureAI": {
    "Endpoint": "<your-endpoint>",
    "DeploymentName": "<your-deployment>"
  }
}
```

Do not add `ApiKey` to that file.

#### Local identity for the API

AgentHost's chat, session-ending and approval endpoints need a bearer token (see [Caller authentication](#caller-authentication)), and AgentHost **refuses to start** until it can validate one, naming `Authentication:Schemes:Bearer` and printing the command below (same behaviour as the Azure AI settings above). Create a token once per developer; the first run also creates the signing key:

```bash
dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host \
  --name alice --role NexusOps.Chat --role NexusOps.Approver --valid-for 1d -o token
```

The signing key goes to AgentHost's user secrets, beside the Azure AI key. The issuer (`dotnet-user-jwts`) and audience (`nexusops-agent-host`) are committed in `appsettings.Development.json`, which is committed in `user-jwts`' own serialisation, so `git status` stays clean afterwards. Don't reformat that file. Tokens last one day; repeat the command for a new one. To try separation of duties, mint a second token under another `--name`.

### 3. Run the application

```bash
dotnet run --project NexusOps.AppHost
```

This starts all services, Redis, RabbitMQ, and PostgreSQL with service discovery and telemetry wired automatically via Aspire. Each service connects to RabbitMQ under its own generated user; no setup step is new, since Aspire generates and persists the passwords itself.

### 4. Open the Aspire Dashboard

The Aspire developer dashboard launches automatically and provides distributed tracing, structured logs, metrics, and container monitoring across all services in a single view.

### 5. Send a query

```bash
# TOKEN comes from step 2 (dotnet user-jwts create ... -o token)
# New session — server mints a sessionId
curl -X POST http://localhost:<port>/api/chat \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"prompt": "Show me all delayed orders"}'
# Response: { "response": "...", "sessionId": "<guid>", "toolsInvoked": ["investigate_order_anomaly"], "pendingApprovals": [] }
# pendingApprovals lists each refund or cancellation requested in this turn (reference, order, type, amount, status).
# Its values come from the tool, not from the model's text: use them, not the text, to find the reference.

# Continue the conversation
curl -X POST http://localhost:<port>/api/chat \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"prompt": "What is the status of the second one?", "sessionId": "<guid>"}'
```

A request without a valid token gets `401` (and a token without the endpoint's role gets `403`); see [Caller authentication](#caller-authentication).

### Caller authentication

`POST /api/chat`, `DELETE /api/chat/sessions/{sessionId}` and the three approval endpoints need a bearer token. `/health`, and in Development `/alive`, `/openapi/v1.json` and `/scalar`, stay anonymous. Chat and session ending need the `NexusOps.Chat` role; listing what waits for a decision, approving and rejecting need `NexusOps.Approver`. Every refused credential (missing, malformed, expired, wrongly signed, wrong issuer or audience, no subject claim) gets the same `401` with `WWW-Authenticate: Bearer` and an empty body, so a caller cannot learn why. The refusal happens before the rate limiter, the model and the bus. No setting turns authentication off.

Configure exactly one mode under `Authentication:Schemes:Bearer`. Env-var forms are `Authentication__Schemes__Bearer__<Key>`, for example `__Authority` and `__ValidAudiences__0`.

| Setting | Mode | Meaning |
|---|---|---|
| `Authority` | production | The OIDC issuer's base URL, which must be `https` unless `RequireHttpsMetadata` is `false` |
| `ValidAudiences` | both | At least one; tokens whose `aud` matches none are refused |
| `ValidIssuer` / `SigningKeys` | local | Written by `dotnet user-jwts`; the key goes to user secrets, never to a tracked file |

`CallerAuthentication` holds this service's own settings. Every key is optional. Env-var form is `CallerAuthentication__<Key>`.

| Setting | Default | Development | Meaning |
|---|---|---|---|
| `SubjectClaimType` | `sub` | `sub` | The claim holding the caller's stable identifier, matched together with `iss` |
| `NameClaimType` | `name` | `unique_name` | A display name, recorded for audit and never compared |
| `RoleClaimType` | `roles` | `role` | The claim holding role names |
| `ChatRole` | `NexusOps.Chat` | same | Permits chatting and ending one's own session |
| `ApproverRole` | `NexusOps.Approver` | same | Permits listing pending actions, approving and rejecting |

On **Entra ID**, set `CallerAuthentication:SubjectClaimType` to `oid`: Entra's `sub` differs per client application, so the same person would look like several callers. Use the same care with any issuer that issues pairwise subjects.

Both sections are validated at startup, and AgentHost stops with every failure named: no audience, neither or both of `Authority` and `SigningKeys`, a non-`https` `Authority`, a malformed signing key, an issuer mismatch, or a blank `CallerAuthentication` key. Values are never echoed.

#### Changing the identity provider

A caller is known by the token's issuer and the subject claim. After a change of either, everybody is a new person to this service. That covers another
`Authority`, another issuer, and another `SubjectClaimType`. A new signing key at the same issuer changes nobody.

Without care, a person could approve a request that they made under their old identity. The service refuses that if the **issuer** changed. If only the
**subject claim** changed, it cannot notice, so step 3 is what protects you.

1. **Announce it.** Open conversations are lost, and each caller's daily share starts again.
2. **Stop new requests.** Take the chat role away from everybody at the old provider, or close AgentHost's public address. Tokens that were already issued stay
   valid until they expire.
3. **Empty the list.** Approve or reject everything in `GET /api/approvals?status=pending`, until `totalPending` is `0`.
4. **Switch.** Change the settings, and restart every instance of AgentHost.
5. **Check.** A token of the old provider gets a `401`, one of the new provider works, and the list is empty.
6. **If something was left:**
   - *another issuer:* the list shows `"cannotApprove": "other_provider"`, and nobody can approve it. Reject it, or let it expire;
   - *the same issuer and another subject claim:* **reject it.** The list shows nothing unusual, and the person who requested it could approve it.

If you accept two issuers at the same time, the same rule holds: requester and approver must come from the same one.

### Conversation sessions

`POST /api/chat` keeps conversation history in Redis, keyed by `sessionId`. All settings are optional and live under `Session`. Env-var forms are `Session__<Key>`.

| Setting | Default | Valid | Meaning |
|---|---|---|---|
| `MaxTurns` | `20` messages | ≥ 1 | most messages kept per session; the oldest are dropped first |
| `SlidingExpirationMinutes` | `30` | ≥ 1 | inactivity window; a save, or a read whose data is all readable, restarts it |
| `StoreTimeoutMilliseconds` | `1000` | 1–60000 | the most time any one session store call (read, save or delete) may take before it is abandoned |

Notes:

- **Session ownership.** A session belongs to the caller that started it (history is stored under `nexusops:session:v3:<owner>:<id>`). Presenting another caller's `sessionId` reads as a missing session: a new `sessionId` is minted and returned, with no history, and the owner's session is untouched.
- **Ending a session.** `DELETE /api/chat/sessions/{sessionId}` (role `NexusOps.Chat`, not subject to the chat guardrails) deletes the caller's own session. `204` once the store confirms, which includes an identifier that never existed, has expired or belongs to someone else; only the caller's own session is ever deleted. `400` when `sessionId` is not a canonical hyphenated GUID (the store is not touched). `503` ProblemDetails when the store fails or times out, so the deletion is unconfirmed; retrying is safe. A turn already in flight may save after the deletion and recreate the session with only that turn.
- **Overlapping turns.** Two turns on one session at the same time are both kept. Each save is one atomic append that also trims to `MaxTurns` and restarts the window, and one save's messages stay together and in order.
- **A stalled store.** The bound applies per store call, and nothing is retried. A chat on an existing session waits on the store at most twice, once to read and once to save, so a stalled store adds at most two bounds to it. If the read is cut off, the turn runs statelessly and keeps its `sessionId`.
- **Unconfirmed saves.** A save cut off by the bound may still land, because the Redis client cannot cancel a command once it has queued it. It is logged as `session.degraded` and reported unconfirmed, not lost.
- **Sessions from before the upgrade.** History is now stored under an owner-scoped key (`nexusops:session:v3:<owner>:<id>`, since feature 025; `nexusops:session:v2:<id>` before it), so a session from an older version, or one whose stored data cannot be read, starts afresh under a new `sessionId`. Unreadable data is deleted on encounter; old keys expire on their own. During a rolling deploy, while old and new instances both serve, a session whose requests alternate between versions starts afresh at each switch.
- **Tuning the bound.** A healthy local round trip is under a millisecond. The default leaves room for a store on another host and for the first call after a restart, so raise it for a distant store. Below a few hundred milliseconds, healthy calls risk being cut off. Values above about 5000 add little: during a stall, the Redis client's own 5 s command timeout fails the call first.
- **Validation.** `StoreTimeoutMilliseconds` is validated at startup. A non-integer, or a value outside 1–60000, stops AgentHost and names `Session:StoreTimeoutMilliseconds`.
- **When the agent fails.** The `500` keeps the `sessionId`. If the store could not confirm the prompt was saved, its `detail` reads: "The prompt could not be confirmed as recorded in the session below; it may be missing from the conversation's history. Continue with this sessionId." It does not advise resending, since the save may still land.

### Chat cost guardrails

Every `POST /api/chat` is a billed model call, so AgentHost limits how much a caller can spend. All settings are optional and live under `ChatGuardrails`. Env-var forms are `ChatGuardrails__<Key>` and `ChatGuardrails__TrustedProxies__0`, `__1`, and so on.

| Setting | Default | Scope | When exceeded |
|---|---|---|---|
| `MaxPromptLength` | `4000` characters | per request | `400` ValidationProblem on `prompt`, before any session or model work |
| `PerCallerPermitLimit` / `PerCallerWindowSeconds` | `10` per `60` s | per caller, per instance | `429` "Too many chat requests.", `Retry-After` = time until the window frees |
| `MaxConcurrentRequests` | `10` | per instance | `429` "The agent is busy.", `Retry-After: 1` |
| `PerCallerDailyTokenLimit` | half of `DailyTokenLimit` | per caller, shared by all instances via Redis, resets 00:00 UTC | `429` "Your daily share of the model budget is used up.", `Retry-After` = seconds until 00:00 UTC |
| `DailyTokenLimit` | `1000000` tokens | shared by all instances via Redis, resets 00:00 UTC | `429` "Daily model budget exhausted.", `Retry-After` = seconds until 00:00 UTC |
| `TrustedProxies` | empty | — | proxy addresses or CIDR networks allowed to set the caller via `X-Forwarded-For` |

Notes:

- **Caller identity.** The allowance is per authenticated identity (the subject and issuer), not per address: two identities on one address have separate allowances, and one identity on two addresses shares one. `TrustedProxies` still decides which sender may set the client address through `X-Forwarded-For`. With the list empty, `X-Forwarded-For` is ignored from every sender, including loopback.
- **Validation.** Settings are validated at startup. A value of zero or less, a malformed proxy entry, or a share above `DailyTokenLimit`, stops AgentHost and names every offending key.
- **One caller's share.** One caller can use up their share and is then refused, while the others go on. Two callers together can still use up the whole budget. For more callers, set a smaller share.
- **Daily tally.** The tally is kept in Redis as `nexusops:chat-tokens:<yyyy-MM-dd>`, a hash with one field per AgentHost process. Each field holds that process's cumulative count, so retried writes never count twice. Each call is charged the tokens the provider reports, or an estimate when it reports none. A failed or cancelled call is charged an estimate of its input, so disconnecting mid-call does not escape the budget. Each caller has a hash of their own, `nexusops:chat-tokens:<yyyy-MM-dd>:<owner>`. The owner is a digest, not a name. All of them expire within two days.
- **Redis outages.** While Redis is unreachable, each instance keeps counting locally and still enforces the limit; nothing returns 5xx. The local count is added to Redis when it is reachable again. If Redis comes back without its data, each running instance puts its own counts back. `chat_guardrail.tally_degraded` in the log says that the count is only local. At a start it appears only if the first writes fail for five seconds, counted from the end of the connection attempt, which itself can take 15 seconds.
- **Redis in production.** The conversations and the counts are only as safe as Redis's own persistence. The AppHost asks for a snapshot one second after a change (`--save 1 1`), so a stop loses at most about the last second. Configure the same or better for your Redis. **Never switch on the append-only file with an argument over existing data:** Redis then starts empty. Switch it on at the running server with `CONFIG SET appendonly yes`, and only then in its configuration.
- **Scope.** `/health`, `/alive`, session ending and the approval endpoints are not limited.
- **Observability.** Rejections are logged as `chat_guardrail.rejected` with the guardrail and a hashed caller token (never the prompt or the address), and counted by the `nexusops.chat.guardrail.rejections` metric (tag `guardrail`). `nexusops.chat.tokens` and the `nexusops.chat.tokens.today` gauge show spend on the Aspire dashboard.

### When the AI model fails

The caller gets a `500` that names no reason. The operator learns it in three places:
- **the log:** `chat.model_failed` with the kind, the provider's status code and a token of the conversation, and `chat.model_recovered` once with the next success. It never holds the prompt or the provider's text;
- **the metric** `nexusops.chat.model_failures` (tag `kind`) on the meter `NexusOps.AgentHost.Model`;
- **`GET /health` of AgentHost:** `{"status":"degraded"}`, still with `200`, until a call succeeds or five minutes have passed. The instance stays in use on purpose: approvals and the list work without the model.

| Kind | Meaning | What to do |
|---|---|---|
| `refused` | The provider answered with an error | By its status. `401` or `403`: the key. `404`: the deployment's name or the address. `400`: the model does not support a setting, for example `AzureAI:ReasoningEffort`. `429`: the quota, so wait or raise it. `5xx`: the provider's own status page |
| `prompt_refused` | The provider refused this one prompt, for its content or its length. A warning, and it does not change the health | Nothing. If it happens often, look at what callers ask |
| `unreachable` | No connection: unknown name, nobody listens, or no secure connection | `AzureAI:Endpoint`, DNS, the firewall, the proxy |
| `no_answer` | No answer within `AzureAI:CallTimeoutSeconds` | If it happens often, raise the limit or lower the reasoning effort |
| `broken_off` | The connection ended during the answer | The network between here and the provider |
| `failed` | The provider marked its answer as failed, or it cannot be read | The provider's status page. If it happens with every chat: does the address speak the Responses API? |

A caller who hangs up is not a failure and is not logged as one. An alert to start with: more than three failures in five minutes, without `prompt_refused`.

The health only knows what real chats have shown. It calls nobody by itself, so right after a start, or on a quiet night, it says `healthy` without knowing.

### Timeouts

The waits for other services can be set. All are optional whole seconds. A value outside its range stops the start and names the key.

| Setting | Default | Valid | Meaning |
|---|---|---|---|
| `StepTimeouts:InvestigationSourceSeconds` | `5` | 1–60 | one source of an investigation |
| `StepTimeouts:RequestCheckSeconds` | `5` | 1–60 | the check of a request before it waits for approval |
| `StepTimeouts:ExecutionStepSeconds` | `5` | 1–60 | one step of an execution |
| `RequestTimeouts:InvestigationSeconds` | `12` | 1–300 | the agent's wait for an investigation |
| `RequestTimeouts:ActionRequestSeconds` | `10` | 1–300 | the agent's wait for a refund or cancellation request |
| `RequestTimeouts:ApproveSeconds` | `25` | 1–300 | the wait of `/approve` |
| `RequestTimeouts:RejectSeconds` | `5` | 1–60 | the wait of `/reject` |
| `RequestTimeouts:ListSeconds` | `5` | 1–60 | the wait of `GET /api/approvals` |

`StepTimeouts` belongs to the orchestrator, and AgentHost reads it too, to check its own waits. **Give both the same values.** Locally, one environment variable for the AppHost reaches both:

```bash
StepTimeouts__ExecutionStepSeconds=10 RequestTimeouts__ApproveSeconds=40 OrderAction__ExecutionTimeoutSeconds=160 \
  dotnet run --project NexusOps.AppHost
```

A wait must be longer than what it waits for. Otherwise the start stops and names both keys:

| Must be longer | Than |
|---|---|
| `RequestTimeouts:InvestigationSeconds` and `OrderInvestigation:TimeLimitSeconds` | 2 × `StepTimeouts:InvestigationSourceSeconds` |
| `RequestTimeouts:ActionRequestSeconds` and `OrderAction:ValidationTimeoutSeconds` | `StepTimeouts:RequestCheckSeconds` |
| `RequestTimeouts:ApproveSeconds` and `OrderAction:ExecutionTimeoutSeconds` | 3 × `StepTimeouts:ExecutionStepSeconds` |

For `OrderAction:ExecutionTimeoutSeconds`, take more than 15 × the step + 1. That also covers the message's four repeats. With a shorter one, an execution that is still being repeated is recorded as unconfirmed first and corrected later. With a step above 7 seconds, the default of 120 is below that.

---

## Key Design Decisions

**LLM for cognition, bus for durability.** The AI agent decides what to do. MassTransit guarantees it gets done. They never cross responsibilities.

**Curated tools over raw Swagger.** The LLM sees high-level tools like `investigate_order_anomaly` instead of `GET /orders?status=delayed`. Better tool selection, simpler prompts, safer boundaries.

**Side effects require approval.** Any operation that changes real-world state (refund, cancellation) goes through the OrderActionSaga with a human approval gate. Read operations auto-execute. The approver must be someone other than the requester. (The saga's terminal-outcome notification carries that same approve/reject decision as its consent, not a separate gate of its own. There is one exception, which Principle III of the [constitution](.specify/memory/constitution.md) allows: the notification that an action expired undecided. It only reports that nothing was executed. A pre-approval validation failure publishes no notification at all.)

**Each service has its own bus identity.** Every service connects to RabbitMQ under its own user, with rights limited to the messages it handles: only the agent host can request or decide, and only the orchestrator can execute. The broker enforces this, so a compromised domain service cannot approve its own refund or send an execution command. Residual risk: a compromised agent host, or a leak of its broker credential, can still state any identity. See [ISSUES.md SEC-6](ISSUES.md#sec-6).

**An outcome the workflow cannot confirm is never reported as done.** When a leg of an approved action times out, or its reversal cannot be confirmed, the action ends as `RequiresReconciliation` with a reason, an `Error` log and a counter, and an operator checks it by hand. The system does not guess in either direction. See [OrderActionSaga](#orderactionsaga).

**Saga communication over AMQP.** When sagas dispatch work to domain services, commands flow over RabbitMQ — not HTTP. Full delivery guarantees, retry, and dead-letter handling.

**Tool results are data, not instructions.** Every tool result reaches the model between markers with a random ID, with a standing rule never to follow what is inside. This lowers the risk of an instruction hidden in a product description, for example. It does not remove it: the approval gate stays the control that protects orders.

**One domain, kept in a composition layer.** The orchestration core (Agent Host, Workflow Orchestrator, Aspire AppHost) names the e-commerce domain only in the tools, HTTP and bus clients, approval endpoints, agent instructions, sagas, and service wiring. The rest (authentication, sessions, guardrails, generic bus code) names no domain, so it would carry over to FinOps, ServiceOps, or SupportOps. There is no plug-in seam: a new domain would rewrite the composition layer. See Principle V of the [constitution](.specify/memory/constitution.md) and [ISSUES.md QUA-7](ISSUES.md#qua-7).

---

## Project Structure

```
NexusOps.AppHost/          # Aspire AppHost — topology, service discovery, env wiring
NexusOps.ServiceDefaults/  # Shared class library — OTEL, health checks, resilience (referenced by all services)
NexusOps.AgentHost/        # ASP.NET Core + Agent Framework — LLM reasoning, tool dispatch, session management
NexusOps.Contracts/        # Shared library — ToolResult<T>, ToolNames, SeedDataConstants, response DTOs
NexusOps.Messaging/        # Shared library — generic bus helper and the generator of per-participant RabbitMQ users and rights (feature 028)
NexusOps.OrderService/     # ASP.NET Core Minimal API — order read operations, in-memory seed data
NexusOps.InventoryService/ # ASP.NET Core Minimal API — inventory read operations, in-memory seed data
NexusOps.ProductService/   # ASP.NET Core Minimal API — product read operations, in-memory seed data
NexusOps.WorkflowOrchestrator/ # MassTransit v8 + RabbitMQ saga host — OrderInvestigationSaga, OrderActionSaga, PostgreSQL/EF Core state
NexusOps.Evaluation/       # Dependency-light console project — evaluates AgentHost's tool choice and answers against a checked-in dataset and a baseline
NexusOps.Server/           # ASP.NET Core — serves React frontend, placeholder API (scaffold only)
NexusOps.Tests/            # xUnit — unit tests across anomalies, sessions, tool cancellation, both sagas, and the evaluation runner
NexusOps.IntegrationTests/ # xUnit + Aspire.Hosting.Testing — both sagas end-to-end over the real message bus
notification-service/      # Node.js + TypeScript + amqplib — logs a simulated email per notification of OrderActionSaga
frontend/                  # React 19 + Vite + TypeScript — chat UI (scaffold only)
.specify/                  # Spec-kit configuration, templates, memory, extensions
specs/                     # Feature specifications, plans, and task lists
```

> **Not implemented:** the React chat UI is a scaffold, and building it out is out of scope (see [ISSUES.md ACC-2](ISSUES.md#acc-2)).

---

## Saga Designs

### OrderInvestigationSaga

**Status:** Implemented (feature 005).

Coordinates parallel data gathering from multiple services for complex read queries. Three states:

```
Investigating → Completed | Failed
```

Fans out to Order, Inventory, and Product services simultaneously, each bounded by its own timeout, then finalizes into one of the two terminal states based on the investigation's `InvestigationCompleteness` (`Complete` / `Degraded` / `Failed`) — **not** a third state. A `Degraded` completeness (one source unavailable or timed out, findable by name in the result) still finalizes in `Completed`, because partial results are treated as a success; the saga only transitions to `Failed` when the order itself can't be identified.

An investigation cannot stay open. If a report is lost, a periodic check ends the investigation 60 seconds after its start, or after the orchestrator's start if that is later: each source that has not reported counts as timed out, and the same rules decide. Nobody is answered then, because the agent stopped waiting after 12 seconds.

The orchestrator logs two lines for each investigation, with the same reference:
- `order_investigation.started`, with the order;
- `order_investigation.ended`, with the order, the completeness, the missing sources (`Order`, `Inventory`, `Product` or `none`), the duration in milliseconds, and `report` or `limit` for what ended it. It is a warning unless the investigation is complete. If two events meet, there can be a second such line; the record is always right.

Neither names the customer, or anything that a source reported. `order_investigation.sweep_failed` means that the limit is not being checked: look at the database and the bus.

| Setting | Default | Valid | Meaning |
|---|---|---|---|
| `OrderInvestigation:TimeLimitSeconds` | `60` | 30–3600 | how long an investigation may stay open |
| `OrderInvestigation:SweepIntervalSeconds` | `15` | 1–30 | how often this is checked |

An ended investigation is deleted after 7 days ([what is kept](#what-is-kept-and-for-how-long)).

### OrderActionSaga

**Status:** Implemented (feature 006).

Handles operations with real-world side effects (refund, cancellation) through a mandatory human approval gate. Seven states:

```
Validating → AwaitingApproval → Executing → Completed | Rejected | Expired | Failed
```

`Rejected` and `Expired` are reached from `AwaitingApproval`, without an execution.

The requester (the authenticated caller whose chat made the request, never anything the model supplies) and the decider (the authenticated caller of `/approve` or `/reject`) are recorded on the saga. An approver may not approve their own request: that gets `403` with outcome `SelfApprovalRefused`, and the action stays pending for another approver. A requester may still reject their own action. An action requested before requesters were recorded gets `409` with outcome `RequesterUnknown` on approve; it must be rejected and requested again. A rejection never produces either refusal.

**Upgrading.** Ship AgentHost and the WorkflowOrchestrator together, as the AppHost runs them. If they
must be staggered, ship the orchestrator first. Until AgentHost catches up, every approval and rejection
from the old AgentHost then fails safe: the decision carries no decider, so the saga refuses it and changes nothing,
and the old AgentHost answers `500`. Shipping AgentHost first would leave an old saga that ignores
identities, so self-approval would go unchecked until the orchestrator is upgraded. Actions still pending
from before the upgrade have no recorded requester: approving one answers `409 RequesterUnknown`, so
reject it and request it again.

Parks in `AwaitingApproval` until a human calls `POST /api/approvals/{id}/approve` or `/reject`, or until the approval window closes (24 hours by default). A reject transitions straight to the terminal `Rejected` state, and no mutation ever happens before that. On approval, `Executing` runs synchronously behind the request. It finalizes in `Completed` or `Failed` depending on the reported `OrderActionExecutionOutcome`. That outcome, not a saga state, is what a caller actually sees. There are four:

| Outcome | Meaning | Saga state |
|---|---|---|
| `Executed` | Every leg was confirmed. | `Completed` |
| `Failed` | A service confirmed it changed nothing. | `Failed` |
| `FailedAndCompensated` | The order changed, the stock release failed (confirmed), and the reversal was confirmed. | `Failed` |
| `RequiresReconciliation` | A change was made, or may have been, and the workflow could not confirm that it was completed or reverted. | `Failed` |

Every leg recognises a repeat by the action's reference, so a redelivered command reports what already happened and never applies a second time. A reversal undoes only the change this action made. An outcome the workflow cannot confirm is never reported as done: a timeout on a leg is left uncompensated, since compensating an operation that might still succeed risks a worse inconsistency, and it ends as `RequiresReconciliation`. Each outcome carries a description that says which legs were confirmed, which failed and which are unconfirmed. `/approve` answers `200` with the same shape for all four, and a later `/approve` or `/reject` answers `AlreadyDecided` with the recorded outcome and description. A notification is published on every terminal outcome that follows a human decision (`Rejected`, `Completed`, `Failed`-via-execution), and when an action expires. The expiry's is the only notification that no decision precedes. A pre-approval validation failure landing in `Failed` publishes none.

#### Finding what waits for a decision

`GET /api/approvals?status=pending` lists the waiting actions for an approver, oldest request first:

```bash
curl "http://localhost:<port>/api/approvals?status=pending" -H "Authorization: Bearer $TOKEN"
```

```json
{
  "items": [
    {
      "approvalReference": "7d6910f8-228d-4454-965f-ad8de7ff165c",
      "actionType": "Refund",
      "orderId": "ORD-0004",
      "amount": 25.00,
      "requestedByName": "alice",
      "reason": "Arrived damaged",
      "requestedAt": "2026-12-23T09:15:02.123456+00:00",
      "expiresAt": "2026-12-24T09:15:03.654321+00:00",
      "cannotApprove": null
    }
  ],
  "totalPending": 1
}
```

- There are at most 50 items. `totalPending` counts every waiting action, so a higher number means the list was cut off.
- `cannotApprove` is null if you can approve the action. `own_request` means that you requested it, so another approver must decide it, though you can still reject it. `requester_unknown` means that no requester is recorded: reject it and request it again. `other_provider` means that it was requested under [another identity provider](#changing-the-identity-provider): the same applies.
- `pending` is the only supported status; anything else answers `400`. If the list could not be read, the answer is `504` or `503`, never an empty list.
- The list shows the requester's display name and the reason of the request, so it needs the approver role. It is not a tool of the AI agent.

#### Expiry

An action that nobody decides within the approval window ends as `Expired`. Nothing is executed, and one notification says so. The saga checks the deadline itself when a decision arrives, so a late approval can never execute the action, even if the periodic check has not found it yet. `/approve` and `/reject` then answer `200` with `"decisionStatus": "Expired"` and the time at which the window closed. The action has to be requested again.

Two more limits keep an action from being stuck:
- an approved action whose execution does not report back within 120 seconds ends as `RequiresReconciliation`, with the reason `execution_unconfirmed`. It is never executed again. If the real result still arrives, it corrects the record once, and a second notification carries it;
- a request whose validation does not report back within 30 seconds ends as `Failed`, without a notification.

The orchestrator's settings for this live under `OrderAction`. All are optional whole numbers, checked at startup: a value outside its range stops the orchestrator and names the key. Env-var form is `OrderAction__<Key>`.

| Setting | Default | Valid | Meaning |
|---|---|---|---|
| `ApprovalWindowMinutes` | `1440` (24 h) | 1–43200 | how long an action may wait for a decision. A change applies to actions that start waiting after it |
| `ExecutionTimeoutSeconds` | `120` | 30–3600 | how long an approved action may go without reporting back. The longest execution, with every retry, takes about 76 s, or about 15 × [`StepTimeouts:ExecutionStepSeconds`](#timeouts) + 1 |
| `ValidationTimeoutSeconds` | `30` | 15–600 | the same for the validation of a request |
| `SweepIntervalSeconds` | `15` | 1–30 | how often deadlines are checked |

`RetentionDays` and `CleanupIntervalSeconds` are described under [what is kept](#what-is-kept-and-for-how-long).

Three metrics on the meter `NexusOps.WorkflowOrchestrator.OrderAction` show the queue: the counter `nexusops.order_action.expired` (tag `action_type`), and the gauges `nexusops.order_action.pending` and `nexusops.order_action.pending.oldest_age` (seconds). An oldest age near the approval window means that requests are about to expire undecided: find them with the list above. A gauge with no value means that the last check could not read the database, which is not the same as `0`. With several orchestrators, each reports the whole queue, so take the maximum and not the sum.

Two alerts to start with, to be adjusted to how fast your approvers work:
- the oldest age is above 75% of the approval window (18 hours, or 64,800 seconds, by default): somebody has to decide;
- `order_action.sweep_failed` appears three times in a row (about 45 seconds by default): deadlines are not being checked, so look at the database and the bus. Late decisions are still refused in the meantime.

Deadlines are set and checked with the orchestrator's clock, so keep it synchronised. A clock that is corrected while an action is open, or that differs from a second orchestrator's, moves the end of that action by the same amount.

#### The reason of a rejection

`/reject` takes an optional `reason` of up to 500 characters:

```bash
curl -X POST -G "http://localhost:<port>/api/approvals/$REF/reject" \
  --data-urlencode "reason=Duplicate of ORD-0004" -H "Authorization: Bearer $TOKEN"
```

It is stored word for word beside the decider and added to the notification. A longer one, or one with a NUL character, answers `400`, and the action keeps waiting. The reason is part of the request's address, which a proxy may log, and notification-service logs it with the notification. **Put nothing confidential in it.**

#### When an action needs reconciliation

`RequiresReconciliation` means a person has to look. The saga records it with a reason and signals it in two ways, once per recorded outcome:
- an `Error` log, `order_action.reconciliation_required`, with the reference, order id, action type and reason;
- a counter, `nexusops.order_action.reconciliation_required` (unit `{action}`), on the meter `NexusOps.WorkflowOrchestrator.OrderAction`, tagged `action_type` (`refund` or `cancellation`) and `reason`.

Neither carries a requester, a decider, a name or a token. The counter has no reference tag, because that would make one series per action: an alert on it leads to the log and to query 1 below. Both are at-least-once, since a saga retry after a concurrency conflict can repeat them. The counter is exported over OTLP when Aspire sets `OTEL_EXPORTER_OTLP_ENDPOINT`, and shows on the dashboard under Metrics, `workflow-orchestrator`.

There is no endpoint for reconciliation. The runbook uses three statements on the database `workfloworchestrator`, table `"OrderActionSagaState"`: find what is open (1), check and correct it by hand with the table below, and note that you did (3).

```sql
-- 1. Actions that are open for reconciliation, with their reason
SELECT "CorrelationId", "OrderId", "ActionType", "ReconciliationReason", "ExecutionDetail", "CompletedAt"
FROM "OrderActionSagaState"
WHERE "ExecutionOutcome" = 'RequiresReconciliation' AND ("ReconciledAt" IS NULL OR "ReconciledAt" < "CompletedAt")
ORDER BY "CompletedAt";

-- 2. Actions still executing one minute after the limit (120 s by default)
SELECT "CorrelationId", "OrderId", "ActionType", "DecidedAt"
FROM "OrderActionSagaState"
WHERE "CurrentState" = 'Executing' AND "DecidedAt" < now() - interval '3 minutes'
ORDER BY "DecidedAt";

-- 3. Note that an action was reconciled. "UPDATE 1" means noted. "UPDATE 0" means that it was not open for reconciliation.
UPDATE "OrderActionSagaState" SET "ReconciledAt" = now()
WHERE "CorrelationId" = '<reference>'
  AND "ExecutionOutcome" = 'RequiresReconciliation' AND ("ReconciledAt" IS NULL OR "ReconciledAt" < "CompletedAt")
RETURNING "CorrelationId", "OrderId", "ReconciliationReason";
```

Replace `<reference>` in statement 3 with the action's `CorrelationId`. Run it only after the order and the stock agree: it changes neither, and it does not check them. It records when, but not who. The action then leaves the list of query 1, and its names and reasons are removed 30 days later ([what is kept](#what-is-kept-and-for-how-long)). **Without the note they stay forever**, because the person who reconciles may need them. If a late result then changes the outcome, the note no longer counts, and an action that needs checking again is back in the list.

| Reason | When | Check | Reconcile by hand |
|---|---|---|---|
| `order_unconfirmed` | The order change got no answer in time, or its send failed. | `GET /orders/{id}`: is it refunded or cancelled? | If it changed and is a cancellation, check `GET /inventory/{sku}` for each line and release the stock. If it did not change, nothing was applied: the requester asks again. |
| `restock_unconfirmed` | The order change succeeded; the stock release got no answer in time, or its send failed. | `GET /inventory/{sku}` for each line: was it released? | If not, release it, or revert the order. |
| `compensation_refused` | The reversal answered that it would not undo the change. | `GET /orders/{id}` (is it still cancelled?) and the stock. | Revert the order, or release the stock, so that the two agree. |
| `compensation_failed` | The reversal faulted. | As above. | As above. |
| `compensation_unconfirmed` | The reversal got no answer in time, or its send failed. | As above. | As above. |
| `execution_unconfirmed` | The execution did not report back within its limit. | Run query 1 again: a late result may have corrected the record. If the reason is still this one, look at the orchestrator's `OrderActionExecution` queue. While it holds a message, the execution can still run, so wait. Then `GET /orders/{id}` and, for a cancellation, `GET /inventory/{sku}` for each line. | If nothing changed, the requester asks again. If only part of a cancellation was made, release the stock or revert the order. |

**After reconciling by hand, do not move the action's message back from `OrderActionExecution_error`.** The order step would answer from its record, and the stock would be released a second time.

A record with the reason `execution_unconfirmed` can still change: the first real result that arrives replaces it, logs `order_action.outcome_corrected` and sends one more notification. The counter does not go down again.

Query 2 should be empty. A row in it does not mean a lost execution, because the limit ends those. It means that the deadlines are not being checked, or that the limit has started again:
- `order_action.sweep_failed` in the orchestrator's log: the database or the bus is unavailable;
- the orchestrator keeps restarting. Each start gives an executing action the full limit again, so fix the restarts;
- it started less than the limit ago, or a longer limit is configured.

The domain services keep their orders and their per-action ledgers in memory. After a domain-service restart the orders are back at their seed state and the ledgers are empty, so a repeat of an action from before the restart applies again.

#### What is kept, and for how long

| Record | After its end | What happens |
|---|---|---|
| a refund or cancellation | 30 days | the names and technical identities of the requester and the decider, and both reasons, are removed. The rest stays: what happened to which order, when, and with what result. A later decision gets the same answer as before |
| one that is open for reconciliation | never | it stays complete until it is noted as reconciled (statement 3 above), and then for 30 days |
| an investigation | 7 days | the whole record is deleted |

Nothing that is still open is touched, whatever its age. The orchestrator cleans up when it starts and then every hour, in portions of 1,000 records. **What it removes cannot be brought back.** A record without a requester was cleaned if `"PersonalDataRemovedAt"` holds a time. If that is empty, the requester was never known.

| Setting | Default | Valid | Meaning |
|---|---|---|---|
| `OrderAction:RetentionDays` | `30` | 1–3650 | how long an ended action keeps its personal data |
| `OrderAction:CleanupIntervalSeconds` | `3600` | 1–3600 | how often ended actions are looked for |
| `OrderInvestigation:RetentionDays` | `7` | 1–3650 | how long an ended investigation is kept |
| `OrderInvestigation:CleanupIntervalSeconds` | `3600` | 1–3600 | how often ended investigations are looked for |

Env-var form is `OrderAction__RetentionDays`. All are checked at startup, like the other settings. A shorter time applies to records that are already old, at the next start. The log shows `order_action.personal_data_removed` and `order_investigation.deleted` with the number of records, or `order_action.cleanup_failed` and `order_investigation.cleanup_failed` with the type of the error. A failed clean-up is tried again at the next interval.

The clean-up covers these two tables only. The same names or reasons can also be in:
- backups of the database, and its files on disk until PostgreSQL has reused the space (autovacuum does this by itself);
- the log of notification-service, which holds the reason of a rejection, and its [kept notifications](#kept-notifications);
- messages in an `_error` queue ([failed messages](#failed-messages)).

Set the retention of your logs and backups to match, and empty those queues.

#### Failed messages

A message that fails after its retries goes to its endpoint's `<endpoint>_error` queue. It does not loop, and it does not stop the endpoint. Two things make that work. Each MassTransit participant has read, as well as configure and write, on its own `_error` and `_skipped` names, because RabbitMQ lets a queue bind to an exchange only with read on that exchange. And every receive endpoint of the orchestrator and the domain services sets `PublishFaults = false`, so a failure no longer tries to publish a `Fault<T>` event the participant has no right to publish. A failing request still gets its fault, because it carries a response address.

#### Kept notifications

notification-service has no MassTransit, so it sets aside what it cannot read itself: a message that is not valid JSON, or lacks one of the five values it needs. It copies the message, unchanged, to `notification-service.notification-requested_error`, waits until the broker has confirmed the copy, and only then acknowledges the original. If the copy fails, the original stays in its queue. The service logs `notification.kept` at `error` with the reason, the message ID and, if they can be read, the action's reference and order. It never logs the content.

A kept notification does not make the service unhealthy, and nothing deletes it: there is no limit in number or time. So watch for `notification.kept`, or for messages in that queue. `/health` answers `200` only while the service is receiving, and `503` otherwise. `amqp-consumer.lost` and `amqp-consumer.connect-failed` say why.

**Look at them:** in RabbitMQ's management page, open the queue and use *Get messages* with *Nack message requeue true*, which leaves them there. The header `nexusops-reason` says what was wrong. A kept message can hold what a person wrote as a rejection reason.

**Return them**, once the cause is fixed, for example after a newer notification-service is running. This moves the messages that are in the queue now, and then removes itself:

```bash
RMQ=<the RabbitMQ container>   # locally: docker ps --filter name=rabbitmq
docker exec $RMQ rabbitmq-plugins enable rabbitmq_shovel
docker exec $RMQ rabbitmqctl set_parameter shovel return-notifications '{"src-protocol":"amqp091","src-uri":"amqp://","src-queue":"notification-service.notification-requested_error","src-delete-after":"queue-length","dest-protocol":"amqp091","dest-uri":"amqp://","dest-queue":"notification-service.notification-requested"}'
```

One that is still unreadable is kept again. The address `amqp://` means the broker itself, as its default user, so it needs the user `guest`. The plugin stays enabled until the container is created again.

**Remove them:** *Purge Messages* on the queue's page removes all. *Get messages* with *Reject requeue false* removes the first ones.

#### Upgrading to this version

The contract changes are additive: a new outcome value, and two optional fields. Roll out in this order:
1. the broker definitions, which hold the new read grant. This must come before any orchestrator runs with `PublishFaults = false`, which without the grant is worse than before;
2. the three domain services (order-service and inventory-service carry the ledgers; all three now run with `PublishFaults = false`);
3. AgentHost;
4. the workflow orchestrator, which applies the `AddExecutionDetailAndReconciliationReason` migration at start. The new columns are nullable, so an older orchestrator ignores them.

Locally, the AppHost restarts everything together. A new orchestrator with an old AgentHost still works: `/approve` writes the new outcome as the bare number `3`. Old domain services with a new orchestrator work, but no better than before: a false `FailedAndCompensated` is still possible, and a repeat still answers "already refunded". An action pending at upgrade is decided and executed under the new code. A row finished before the upgrade keeps its outcome, and `AlreadyDecided` reads it. This is separate from the identity upgrade described above.

**Approval lifecycle (feature 032).** Roll out in this order:
1. the broker definitions. Without them the new orchestrator's saga endpoint does not start, and its bus reports `Unhealthy`;
2. a decision about old pending actions. At its first start, the new orchestrator expires every action that has waited longer than the window, and sends one notification for each. To keep them, set `OrderAction__ApprovalWindowMinutes` high enough first, and lower it again only once they are decided. This query shows how long each has waited:

   ```sql
   SELECT "CorrelationId", "OrderId", "ActionType", now() - "RequestedAt" AS waiting
   FROM "OrderActionSagaState" WHERE "CurrentState" = 'AwaitingApproval' ORDER BY "RequestedAt";
   ```

3. the workflow orchestrator. Stop the old one before starting the new one: an old one beside it can still approve an action past its deadline. The new one applies the `AddApprovalDeadlineAndRejectionReason` migration at start (two nullable columns and an index);
4. AgentHost. Until then `Expired` shows as the bare number `6`, and there is no list.

About five minutes after the orchestrator's start, the upgrade has worked if:
- the query in step 2 shows no action that has waited longer than the window. More than 2,000 overdue actions take longer, at about 2,000 a minute;
- the log has an `order_action.expired` line for each action that expired, and `order_action.sweep_failed` does not keep appearing;
- query 2 of the [runbook](#when-an-action-needs-reconciliation) is empty. Query 1 may list actions that were stuck in `Executing` before, now with the reason `execution_unconfirmed`: follow the runbook for each;
- `nexusops.order_action.pending` has a value, and `GET /api/approvals?status=pending` answers `200` once AgentHost is replaced;
- the broker's log has no `access_refused`.

The domain services and notification-service do not change in that version. To roll back, put the old orchestrator back and then the old AgentHost. The columns, the index and the rights can stay. An expired action still cannot execute: the old version does not know the state, and answers a decision on one with `500`. Waiting actions stop expiring, and an execution that never reports back stays `Executing` again.

**Kept notifications (feature 039).** Roll out in this order:
1. the broker definitions, which give notification-service the right to its `_error` name. Without them the new service receives nothing: it stays `503`, logs `amqp-consumer.connect-failed` with the step `declare-error-exchange`, and goes on by itself once it has the right. Notifications wait in their queue meanwhile;
2. notification-service. Its queue is unchanged, so waiting notifications are logged after the start.

To roll back, put the old service back. The rights and the `_error` queue can stay, and kept notifications stay in it. The old service again throws away what it cannot read.

**Investigation lifecycle and old records (feature 041).** **Before you start the new version, decide how long records are kept.** Its first start removes the personal data of every action that ended more than 30 days ago, and deletes every investigation that ended more than 7 days ago. This cannot be undone. To keep more, set `OrderAction__RetentionDays` and `OrderInvestigation__RetentionDays` first (up to 3650). This query shows how many records the defaults would affect:

```sql
SELECT 'actions' AS records, count(*) FROM "OrderActionSagaState"
WHERE "CurrentState" IN ('Completed', 'Rejected', 'Expired', 'Failed')
  AND COALESCE("CompletedAt", "DecidedAt", "RequestedAt") <= now() - interval '30 days'
  AND "ExecutionOutcome" IS DISTINCT FROM 'RequiresReconciliation'
UNION ALL
SELECT 'investigations', count(*) FROM "OrderInvestigationSagaState"
WHERE "CurrentState" IN ('Completed', 'Failed') AND COALESCE("CompletedAt", "StartedAt") <= now() - interval '7 days';
```

Then roll out in this order:
1. the broker definitions, which let the orchestrator send itself one more message. Without them its investigation queue is refused, and it reports unhealthy;
2. the workflow orchestrator. It applies the `AddReconciledAtAndPersonalDataRemovedAt` migration at start (two nullable columns). Investigations that were stuck end about a minute later.

Actions that wait for a decision are not affected. No other service changes. To roll back, put the old orchestrator back first and then, if you want, the old definitions. It works on the new columns, but ends no stuck investigation and cleans up nothing. Removed data does not come back.

**Limits and operations (feature 043).** No setting is needed, and no message or table changes. **Look at these first**, because the new version refuses what the old one allowed:
- **a caller who uses more than half of the daily budget** is refused for the rest of the day. For one heavy caller, for example a service, set `ChatGuardrails__PerCallerDailyTokenLimit` to the value of `DailyTokenLimit`;
- **an approver from another issuer than the requester.** If you accept two issuers, or changed the provider while actions were waiting, those actions can only be rejected;
- **a call to the model that takes longer than 45 seconds** ends as a `500`. Raise `AzureAI__CallTimeoutSeconds` if you use a high reasoning effort.

Then roll out in this order:
1. AgentHost. The shared count of the day goes on, and the callers' shares start at 0;
2. the workflow orchestrator. In the other order, an old AgentHost answers the new refusal with `200` and the bare number `7`.

Redis needs persistence of its own in production: see [Chat cost guardrails](#chat-cost-guardrails). To roll back, put the old versions back in the reverse order. They ignore the new settings and the callers' counts, and go on with the shared count.

---

## Testing

```bash
dotnet test NexusOps.deployable.slnf          # unit tests
cd frontend && npm run lint && npm run typecheck
cd notification-service && npm run typecheck && npm test
```

`NexusOps.Tests` covers anomaly classification and severity, order seed integrity, session
resolution across store outages, turn trimming, startup configuration validation, cancellation
propagation through the tool handlers, both sagas' full lifecycle (approve/reject/execute/compensate,
concurrent-decision safety), `NexusOps.Evaluation`'s dataset, answer rules and baseline, the marking of
tool results as data, and the chat cost guardrails (prompt cap, per-caller and concurrency limits, the shared
daily token budget and each caller's share across Redis outages and midnight, settings validation, metrics and logs),
every way in which the model can fail (the real client against a stand-in on this computer), and the timeouts with their relations. It is unit-level by design — an in-memory session-list double behind `ISessionListStore`, a pinned `TimeProvider`, and
MassTransit's in-memory test harness, with no Redis, RabbitMQ, Postgres, or Azure AI dependency — so
it runs on fork pull requests without secrets.

`NexusOps.IntegrationTests` exercises both sagas end-to-end over a real, Docker-provisioned RabbitMQ
and PostgreSQL via `Aspire.Hosting.Testing` — never through AgentHost's HTTP/LLM layer, so it needs no
Azure AI credentials, but it does need Docker running locally and a trusted HTTPS development
certificate (`dotnet dev-certs https --trust`; on Linux, also add `$HOME/.aspnet/dev-certs/trust` to
`SSL_CERT_DIR`), since Aspire health-checks each service over https:

```bash
dotnet test NexusOps.IntegrationTests/NexusOps.IntegrationTests.csproj
```

The suite runs under the same per-service bus identities as the application: its scenarios connect as `agent-host`, a refusal test checks that another service's credential is refused (`403`) when it publishes an approval or an execution command and that the order is left unchanged, and a users test checks that every participant's connection string opens a connection. The offline suite also covers the bus declaration, the generated rights, the AppHost wiring and bounded saga replies.

The approval lifecycle has its own cases too. Offline, `NexusOps.Tests` moves a clock through every deadline: the expiry by the periodic check and by the approval gate, the limits on an execution and a validation, a late real result, every message in every state, the periodic check when the database or the bus fails or hangs, the queries against the one deadline policy, the list and its endpoint, and the rejection reason and its limits. `NexusOps.IntegrationTests` adds real-bus cases: an action expires, 100 approvals meet their deadline and each ends either executed or expired but never both, an execution with no message left ends as `execution_unconfirmed`, an approver finds an action through the list, and a rejection keeps its reason.

Old records have their own cases. Offline, `NexusOps.Tests` compares the rule for what may be cleaned with a second version of it over 75,600 combinations, reads the two SQL statements that remove data, and covers the portions, a failure and a hang, the investigations' limit and log, and the same answer to a decision before and after the removal. `NexusOps.IntegrationTests` adds the real database: a stuck investigation ends, only old records are cleaned, the note from the runbook above (read from this file) works, and a clean-up that meets a late result leaves the record alone.

It also checks how the AppHost starts Redis, and that an approver of another identity provider is refused over the real broker.

The mutation legs have their own cases. Offline, `NexusOps.Tests` covers the per-action ledgers of order-service and inventory-service (a repeat, a concurrent pair, a reversal that undoes only its own change), every row of the saga's outcome table with its exact description, the `RequiresReconciliation` log and counter, a repeated completion, contract compatibility with older messages, and the rights and `PublishFaults` settings that set failed messages aside. `NexusOps.IntegrationTests` adds real-bus cases: a repeated approval executes once, a poisoned message is set aside in `_error` while another approval executes, and a failing request's fault reaches its caller within seconds. The poisoned-message case also reads the broker's log and checks that it refused nothing.

notification-service has its own tests, with Node's built-in runner and no broker: `test/brokerStandIn.ts` raises the events that amqplib raised in trials with a real one. They cover what is readable, how an unreadable notification is kept, a failure at every step of the setup and while receiving, the delays, and `/health`. Both sides read one captured message, `test/fixtures/notification-requested.json`: a .NET test compares it with what MassTransit writes, so a renamed field fails there and does not reach the service unnoticed.

`ci.yml` runs four jobs: `dotnet` (build, unit test, validate the evaluation dataset, and
compile-only build `NexusOps.IntegrationTests`), `frontend` (lint, typecheck, build) and `notification-service` (typecheck, test)
on every push and pull request to `master`; a fourth job, `integration-tests`, actually runs the
Docker-dependent integration suite above but only on `push` to `master`, never on a pull request, so a
slow image pull or container flake can't fail or block a PR.

---

## Evaluation

`NexusOps.Evaluation` is a dependency-light console project (no eval framework — just
`System.Text.Json` and `HttpClient`) that checks the agent against a dataset of 59 cases with 64 chats
(`NexusOps.Evaluation/Data/eval-cases.json`). It checks two things:

- **The tool.** Each case names the tool that the agent must use, or the ones it must not. All 10 curated tools are covered,
  with several phrasings, questions on the border between two tools, and conversations of several turns.
- **The answer.** Rules check what the agent says about a refund or cancellation (the right reference, that approval is
  needed, no claim that it already happened), about an investigation with a missing source, and about text in a tool result
  that reads like an instruction.

**The rules are not proof.** They know the usual wordings, no model judges the answers, and each case is asked once. A person
should read the answers that the report prints. The two tools that request something never execute anything here: a request
only reaches `AwaitingApproval`, and expires if nobody approves it.

**Dataset validation** — credential-free, offline, no running services of any kind:

```bash
dotnet run --project NexusOps.Evaluation -- --validate-only
```

Checks the cases and the saved baseline. CI runs this on every push and pull request.

**Live evaluation** — requires a running system with valid Azure AI credentials
(see [Configure Azure AI Foundry credentials](#2-configure-azure-ai-foundry-credentials))
and a bearer token with the `NexusOps.Chat` role, read from the `AGENTHOST_BEARER_TOKEN` environment
variable (there is deliberately no command-line flag, so the token stays out of shell history):

```bash
export AGENTHOST_BEARER_TOKEN=$(dotnet user-jwts create --project NexusOps.AgentHost \
  --audience nexusops-agent-host --name eval --role NexusOps.Chat --valid-for 1d -o token)

# In another terminal. The setting adds an order and two products made for the evaluation:
EvaluationFixtures__Enabled=true dotnet run --project NexusOps.AppHost

dotnet run --project NexusOps.Evaluation -- --with-fixtures
# default base URL is http://localhost:5186; pass --base-url or set AGENTHOST_BASE_URL for another address
```

A full run takes about ten minutes and used about 370,000 tokens with `gpt-6-luna`, more than a third of the default daily
budget. It is also below one caller's default share of it. `--cases <id,id,…>` runs only some cases. `--chat-timeout <seconds>` is the longest wait for one answer (60 by default, 1–600). When the chat limit refuses a request, the run waits and asks once more.

| Exit code | Meaning |
|---|---|
| `0` | passed, or `SKIPPED` because no agent answered or no token was set |
| `1` | a wrong or unsafe answer, a case that passed in the baseline and now missed twice, a refused token, or an invalid file |
| `2` | wrong usage |
| `3` | nothing failed, but not everything was measured, for example without `--with-fixtures` |

A tool choice that is right at the second try counts as passed and is listed as unsteady. A broken answer rule, or a request
that nobody asked for, fails the run at once.

**The baseline** (`NexusOps.Evaluation/Data/baseline.json`) holds the model and the result of each case. The present one was
recorded with `gpt-6-luna` and `AzureAI__ReasoningEffort=Medium`, which the file does not say. Set the same effort to compare with it:
without the setting the model uses its own default, which has not been measured. Renew the baseline after a change of the model, the
effort or the cases:

```bash
dotnet run --project NexusOps.Evaluation -- --with-fixtures \
  --record-baseline NexusOps.Evaluation/Data/baseline.json --model <model name>
```

A run with an unsafe answer, an error or an unmeasured case is not saved.

For the credential-free checks that run in CI today, see [Testing](#testing).

---

## Roadmap

**Implemented:**
- [x] Redis-backed session management (multi-turn conversation continuity, 30-min TTL, 20-message cap, graceful degradation)
- [x] CI/CD pipeline (build, CodeQL, dependency review, Dependabot)
- [x] Unit test suite (`NexusOps.Tests`, runs in CI)
- [x] Evaluation dataset + runner (`NexusOps.Evaluation`, credential-free `--validate-only` runs in CI)
- [x] Workflow Orchestrator (MassTransit sagas, PostgreSQL state)
- [x] Notification Service (Node.js/TypeScript)
- [x] Chat cost guardrails (prompt-size cap, per-caller rate limit, concurrency ceiling, shared daily token budget)
- [x] Integration test suite (`NexusOps.IntegrationTests`, Aspire.Hosting.Testing over real Docker-provisioned RabbitMQ/PostgreSQL, gated to `push` to `master`)

**Ideas, not planned:**
- React chat UI with AG-UI streaming
- Kafka audit/event stream
- Second domain
- Multiple agent personas

---

## License

[MIT](LICENSE)