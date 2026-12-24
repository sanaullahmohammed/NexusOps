# Contract: Settings and Signals

## Settings

All are optional. A bad value stops the start. The message names every wrong key, and for a relation both keys and what must be longer. It
shows no value, with one exception: for text in place of a number, .NET itself writes the message, one key at a time, and it quotes the text.
None of these settings is a secret.

### AgentHost

| Key | Default | Valid | Meaning |
|---|---|---|---|
| `ChatGuardrails:PerCallerDailyTokenLimit` | half of `DailyTokenLimit` | 1 to `DailyTokenLimit` | one caller's share of a UTC day |
| `AzureAI:CallTimeoutSeconds` | 45 | 5–600 | the longest one call to the model may take, with the client's own repeats |
| `RequestTimeouts:InvestigationSeconds` | 12 | 1–300 | the agent's wait for an investigation |
| `RequestTimeouts:ActionRequestSeconds` | 10 | 1–300 | the agent's wait for a refund or cancellation request |
| `RequestTimeouts:ApproveSeconds` | 25 | 1–300 | the wait of `/approve` |
| `RequestTimeouts:RejectSeconds` | 5 | 1–60 | the wait of `/reject` |
| `RequestTimeouts:ListSeconds` | 5 | 1–60 | the wait of `GET /api/approvals` |

### AgentHost and the orchestrator (the same values for both)

| Key | Default | Valid | Meaning |
|---|---|---|---|
| `StepTimeouts:InvestigationSourceSeconds` | 5 | 1–60 | one source of an investigation |
| `StepTimeouts:RequestCheckSeconds` | 5 | 1–60 | the check of a request before it waits for approval |
| `StepTimeouts:ExecutionStepSeconds` | 5 | 1–60 | one step of an execution |

Locally, set them once in the AppHost's environment, for example `StepTimeouts__ExecutionStepSeconds=10`. Every service inherits it.

### Relations

| Checked by | Must be longer | Than |
|---|---|---|
| AgentHost | `RequestTimeouts:InvestigationSeconds` | 2 × `StepTimeouts:InvestigationSourceSeconds` |
| AgentHost | `RequestTimeouts:ActionRequestSeconds` | `StepTimeouts:RequestCheckSeconds` |
| AgentHost | `RequestTimeouts:ApproveSeconds` | 3 × `StepTimeouts:ExecutionStepSeconds` |
| Orchestrator | `OrderInvestigation:TimeLimitSeconds` | 2 × `StepTimeouts:InvestigationSourceSeconds` |
| Orchestrator | `OrderAction:ValidationTimeoutSeconds` | `StepTimeouts:RequestCheckSeconds` |
| Orchestrator | `OrderAction:ExecutionTimeoutSeconds` | 3 × `StepTimeouts:ExecutionStepSeconds` |

README.md advises a wider margin for `OrderAction:ExecutionTimeoutSeconds`: above 15 × the step + 1, which covers the message's four repeats.

### Evaluation

`--chat-timeout <seconds>`, default 60, valid 1–600.

## The refusal of a caller whose share is used up

`429` with `Retry-After` = seconds until 00:00 UTC, as ProblemDetails:

| Field | Shared budget (unchanged) | Own share (new) |
|---|---|---|
| title | Daily model budget exhausted. | Your daily share of the model budget is used up. |
| detail | The daily model token budget is used up. Chat requests resume at 00:00 UTC. | You have used your share of today's model tokens. Your chat requests resume at 00:00 UTC. Other callers are not affected. |

If both are used up, the answer names the shared budget.

## Log events (AgentHost)

| Event | Level | Values |
|---|---|---|
| `chat.model_failed` | Error; Warning for `prompt_refused` | kind, status code or none, token of the conversation |
| `chat.model_recovered` | Information, once | kind of the last failure, seconds since it |
| `chat_guardrail.rejected` | Information (unchanged) | the guardrail is `caller_daily_budget` for the new refusal |
| `chat_guardrail.tally_degraded` | Warning (unchanged) | at the start: only after the first write has failed for 5 seconds |

No event holds the prompt, the answer, the provider's message or address, a key, a name or an identity. The exception itself is never logged,
because its text quotes the provider. The standard metric `http.client.request.duration` and the trace of the call name the provider's server, as today.

## Metrics

| Meter | Name | Tags |
|---|---|---|
| `NexusOps.AgentHost.Model` (new) | `nexusops.chat.model_failures`, a counter, `{failure}` | `kind` |
| `NexusOps.AgentHost.ChatGuardrails` | `nexusops.chat.guardrail.rejections` | `guardrail` = `caller_daily_budget` |

## Health

`GET /health` of AgentHost:

| State | Status | Body |
|---|---|---|
| the model works, or no failure in the last 5 minutes | 200 | `{"status":"healthy"}` |
| the last call failed, less than 5 minutes ago | **200** | `{"status":"degraded"}` |

The check can never make the service not ready. It reads the state in memory and calls nobody.
