# Data Model: Limits and Operations

No database table changes. The orchestrator's rows, messages and queues keep their form.

## Counts in Redis (AgentHost)

| Key | Type | Fields | Kept |
|---|---|---|---|
| `nexusops:chat-tokens:{yyyy-MM-dd}` | hash | one per AgentHost process, its own total | 2 days, **unchanged** |
| `nexusops:chat-tokens:{yyyy-MM-dd}:{owner}` | hash | the same, for one caller | 2 days, **new** |

- `{owner}` is `SessionOwner`: a SHA-256 digest of issuer and subject, as in the session keys. No name or identity is stored.
- Both keys use the same script. It writes a field only if the new total is larger, so a repeated write counts once. It now also returns the
  value that it found, which shows a lost store (research D2).
- The two keys are written by two calls sent together, because a Redis cluster can hold them on different nodes.
- A number of callers per day equals a number of small hashes per day. Nothing lists them.

## Counts in memory (one set for the shared budget, one for each caller seen today)

| Field | Meaning |
|---|---|
| mine | what this process has charged today |
| confirmed | how much of it the store has confirmed |
| others | the largest total of the other processes that was seen today |
| refreshed at | when the store was last read |

Used today = mine + others. A new UTC day empties all sets. The set of a caller is made at their first chat.

## State of the model (AgentHost, in memory, one per process)

| Field | Meaning |
|---|---|
| last failure | kind, status code, time; empty while the model works |

```text
             a call succeeds                      a call succeeds (logged once)
   works ────────────────────► works      fails ────────────────────────────► works
     │ a call fails (not: prompt_refused, a caller who hangs up)
     └────────────────────────► fails ──► counts as working for the health after 5 minutes without any call;
                                        the next success is still logged once
```

| Kind | When |
|---|---|
| `refused` | the provider answered with an error status, also when that status was the last one before the time ran out |
| `prompt_refused` | status 400 with the provider's code `content_filter` or `context_length_exceeded`: the prompt was the reason, not the model |
| `unreachable` | no connection: name not found, connection refused, no secure connection |
| `no_answer` | no answer within `AzureAI:CallTimeoutSeconds` |
| `broken_off` | the connection ended during the answer |
| `failed` | an answer that the provider itself marks as failed, or that cannot be read |

## Settings

`contracts/settings-and-signals.md` lists every key. New classes:

| Class | Section | Read by |
|---|---|---|
| `StepTimeoutOptions` (NexusOps.Contracts) | `StepTimeouts` | AgentHost and the orchestrator |
| `RequestTimeoutOptions` | `RequestTimeouts` | AgentHost |
| `ChatGuardrailOptions.PerCallerDailyTokenLimit` | `ChatGuardrails` | AgentHost |
| `AzureAIOptions.CallTimeoutSeconds` | `AzureAI` | AgentHost |

## Values that travel on the bus

| Type | New value |
|---|---|
| `OrderActionDecisionOutcome` | `RequesterFromAnotherProvider = 7`, appended |
| `CannotApproveReasons` | `other_provider` |
