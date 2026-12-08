# Quickstart: verifying the chat cost guardrails

## 1. Automated (offline, no credentials)

```bash
dotnet build NexusOps.deployable.slnf
dotnet test NexusOps.deployable.slnf --filter "FullyQualifiedName~ChatGuardrails"
dotnet test NexusOps.deployable.slnf          # full suite: existing tests unchanged (SC-007)
```

This covers prompt length, the per-caller limit (including spoofing), concurrency, daily-budget exhaustion and reset, the Redis-outage fallback and recovery, startup validation, and usage aggregation.

## 2. Live, against the full Aspire topology

Prerequisites: Docker, and real Azure AI settings (see README §2). Start with deliberately small limits so each guardrail is easy to trip:

```bash
export ChatGuardrails__MaxPromptLength=50
export ChatGuardrails__PerCallerPermitLimit=3
export ChatGuardrails__PerCallerWindowSeconds=60
export ChatGuardrails__DailyTokenLimit=3000
dotnet run --project NexusOps.AppHost
```

Find the agent-host URL on the dashboard, then run:

```bash
URL=http://localhost:<agent-host-port>/api/chat

# Prompt length: 400, no model call
curl -s -X POST $URL -H 'Content-Type: application/json' \
  -d "{\"prompt\":\"$(printf 'x%.0s' {1..51})\"}" | jq .

# Per-caller: 3 requests per window, and the 4th is 429 with Retry-After. Two interactions to expect:
#  - the prompt-length request above already used one of the 3 permits (the allowance is checked first);
#  - one agent turn costs ~5k tokens, so with DailyTokenLimit=3000 the 2nd call is refused by the budget
#    instead (429 "Daily model budget exhausted."). Raise DailyTokenLimit to see only the per-caller 429.
for i in 1 2 3 4; do curl -s -o /dev/null -w '%{http_code} ' -D - -X POST $URL \
  -H 'Content-Type: application/json' -d '{"prompt":"Show me delayed orders"}' | grep -iE '^HTTP|retry-after'; done

# Daily budget: after a few calls exceed 3000 tokens, every call is 429 "Daily model budget exhausted."
# with Retry-After = seconds to 00:00 UTC.
# The tally is a hash, one field per AgentHost process. Aspire's Redis uses TLS and a password;
# REDISCLI_AUTH keeps the password out of argv and output.
R=$(docker ps -qf name=redis)
P=$(docker inspect $R --format '{{range .Config.Env}}{{println .}}{{end}}' | sed -n 's/^REDIS_PASSWORD=//p')
docker exec -e REDISCLI_AUTH="$P" $R redis-cli --tls --insecure HGETALL "nexusops:chat-tokens:$(date -u +%F)"
```

### Redis outage

1. Stop the `redis` resource from the dashboard, or `docker pause` it, which also exercises the 250 ms cut-off against a server that hangs instead of refusing. Chat keeps answering (no 5xx), sessions degrade as before, and the log shows one `chat_guardrail.tally_degraded`.
2. Keep chatting until the budget trips. It still trips, from the local count.
3. Start (or `docker unpause`) `redis` again. Within about 10 s, the next request, even a refused one, logs `chat_guardrail.tally_recovered`. This instance's field then equals its full usage. Writes abandoned during the outage may land too, but they never add usage twice.

### Observability

On the Aspire dashboard, Metrics → `agent-host` shows `nexusops.chat.guardrail.rejections` broken down by the `guardrail` tag, and `nexusops.chat.tokens.today`. Structured logs show `chat_guardrail.rejected` entries carrying a `CallerToken`, never a raw address or prompt.
