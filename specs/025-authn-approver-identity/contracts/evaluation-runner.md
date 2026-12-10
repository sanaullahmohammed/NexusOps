# Contract: the evaluation runner's live mode (FR-018)

`--validate-only` is unchanged: offline, credential-free, and run by CI.

## Credential

| Source | Use |
|---|---|
| The environment variable `AGENTHOST_BEARER_TOKEN` | Sent as `Authorization: Bearer <token>` on every `POST /api/chat`. Never printed |
| (none) | There is no command-line flag, because a token on the command line lands in shell history and the process list |

The reachability probe, `GET /health`, stays anonymous and unchanged.

## Behaviour

| Situation | Output | Exit |
|---|---|---|
| AgentHost unreachable | `SKIPPED`, as today, with the setup steps. The steps gain the token step | `0` |
| Reachable, `AGENTHOST_BEARER_TOKEN` unset or blank | `SKIPPED: live evaluation needs a bearer token.` Then the steps: `dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name eval --role NexusOps.Chat --valid-for 1d -o token`, then `export AGENTHOST_BEARER_TOKEN=<token>`. No dataset prompt is sent | `0` |
| Token set, and the first chat answers `401` or `403` | One line naming the status: the token was not accepted (`401`) or lacks the chat role (`403`). The run stops, and no further case is sent | `1` |
| Token set and accepted | As today: per-case PASS or FAIL, then a summary | `0` when all pass, `1` otherwise |

A run's chats all count against its token's per-identity allowance (FR-015), just as they counted
against one address before. A run that fitted within `ChatGuardrails:PerCallerPermitLimit` before
still fits.
