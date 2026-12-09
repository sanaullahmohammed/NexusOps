# Contract: `POST /api/chat` agent-failure response (FR-013)

Only the `detail` text changes, and only when the store did not confirm the save of the user's message.
Status, content type, fields, `title` and the `sessionId` extension are unchanged (FR-007).

`500 Internal Server Error`, `application/problem+json`:

**Prompt recorded** (the store confirmed the save). This is today's text, unchanged:

```json
{
  "title": "The agent could not complete the request.",
  "status": 500,
  "detail": "The prompt was recorded in the session below. Continue with this sessionId; resending the same prompt would record it a second time.",
  "sessionId": "8f8b6c0e-…"
}
```

**Prompt not confirmed** (the save failed, or the session store bound expired):

```json
{
  "title": "The agent could not complete the request.",
  "status": 500,
  "detail": "The prompt could not be confirmed as recorded in the session below; it may be missing from the conversation's history. Continue with this sessionId.",
  "sessionId": "8f8b6c0e-…"
}
```

## Rules

- The text is chosen from `AgentInvocationException.PromptRecorded`. That is `true` only when
  `AppendTurnsAsync` returned confirmed.
- The unconfirmed text does not advise resending. A timed-out save may still land later
  ([research.md](../research.md) D5), and resending would then record the prompt twice. It does not
  claim the prompt was recorded either.
- `sessionId` is returned in both cases, as today (003 FR-011), so the caller can continue the
  conversation.
