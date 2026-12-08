# Contract: `ChatGuardrails` configuration

Every setting is optional. The defaults apply when it is absent. Environment-variable form: `ChatGuardrails__<Key>`, and `ChatGuardrails__TrustedProxies__0`, `__1`, … for list entries.

```json
{
  "ChatGuardrails": {
    "MaxPromptLength": 4000,
    "PerCallerPermitLimit": 10,
    "PerCallerWindowSeconds": 60,
    "MaxConcurrentRequests": 10,
    "DailyTokenLimit": 1000000,
    "TrustedProxies": []
  }
}
```

## Startup validation

AgentHost refuses to start if any value is invalid. The failure lists every invalid key at once, one message per key:

| Condition | Message |
|---|---|
| a numeric key ≤ 0 | `ChatGuardrails:<Key> must be greater than zero.` |
| `TrustedProxies[i]` is neither an IP address nor a CIDR network | `ChatGuardrails:TrustedProxies:<i> must be an IP address or a CIDR network (e.g. 10.0.0.0/8).` |

Messages never echo other configuration values. A proxy entry is not a secret, but it is omitted anyway, for consistency with 013.

## Semantics

- **`TrustedProxies`:** only connections from these addresses or networks may set the caller identity through `X-Forwarded-For`. The nearest hop only is used (`ForwardLimit = 1`). Empty, the default, means no proxy is trusted, *including loopback*.
- **`DailyTokenLimit`:** one budget shared by all AgentHost instances through Redis. It resets at 00:00 UTC. While Redis is unreachable, each instance enforces it against its own last-known total plus its local usage.
- **`PerCallerPermitLimit` and `PerCallerWindowSeconds`, `MaxConcurrentRequests`:** enforced per AgentHost instance.
- Values are read once at startup. Changing them needs a restart.
