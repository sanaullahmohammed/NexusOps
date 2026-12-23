# Contract: Approval Endpoints

What AgentHost's approval endpoints accept and answer (research.md D3, D8 and D9; spec FR-005 and
FR-015 to FR-024). All three need the `approver` policy, and a refusal by it is unchanged: `401` with an
empty body for a missing or refused credential, `403` with an empty body for a missing role.

## List what is waiting: `GET /api/approvals?status=pending` (new)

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

**The items:**
- They are the actions that wait for approval and whose deadline has not passed, oldest request first.
  Two with the same time are ordered by reference.
- There are at most 50. `totalPending` counts every waiting action, so if it is higher than the number of
  items, the list was cut off.
- `amount` is null for a cancellation. `requestedByName` and `reason` are null if none was recorded.
- `cannotApprove` is null if the caller can approve the action. Otherwise it is:

| Value | Meaning |
|---|---|
| `own_request` | the caller requested it, so another approver must decide it. The caller can still reject it |
| `requester_unknown` | no requester is recorded, so nobody can approve it. It can be rejected, and requested again |

**The answers:**

| Case | Answer |
|---|---|
| the orchestrator answered, also with an empty list | `200` with the body above |
| `status` is missing, empty, repeated or anything but `pending` | `400`, a validation problem with `errors.status`: `The only supported status is 'pending'.` |
| no answer within 5 s | `504`, title `Timed out waiting for the workflow orchestrator.`, detail `The pending actions could not be read within the timeout. This does not mean that nothing is waiting. It is safe to retry.` |
| the orchestrator reported a failure | `503`, title `The pending actions could not be read.`, detail `The workflow orchestrator reported a failure. This does not mean that nothing is waiting. It is safe to retry.` |

- The item's fields are the only thing about a requester that leaves the orchestrator. AgentHost logs
  neither names nor reasons (FR-029).
- There is no rate limit, no paging and no other status.
- It is not a tool of the AI agent (FR-015).

## Approve: `POST /api/approvals/{id}/approve` (one new answer)

If the action's approval window has closed, the answer is `200` with the new status `Expired`:

```json
{
  "approvalReference": "7d6910f8-228d-4454-965f-ad8de7ff165c",
  "decisionStatus": "Expired",
  "executionOutcome": null,
  "message": "The approval window for this action closed at 2026-12-24 09:15:03 UTC without a decision. Nothing was executed. Request the action again."
}
```

- Every later decision on the same action gets the same answer, with the same time.
- It comes before the two refusals of feature 025, so a requester who approves their own expired request
  also gets `Expired`, not `403`.
- `approval.refused` is not logged for it: it is an answer, not a refusal.

Everything else is unchanged: the outcomes, `403 SelfApprovalRefused`, `409 RequesterUnknown` and the
`504`. The endpoint's description lists `Expired`.

## Reject: `POST /api/approvals/{id}/reject` (the reason is kept)

```bash
curl -X POST -G "http://localhost:<port>/api/approvals/$REF/reject" \
  --data-urlencode "reason=Duplicate of ORD-0004" -H "Authorization: Bearer $TOKEN"
```

| `reason` | Answer |
|---|---|
| missing, empty or only white space | as today; no reason is stored |
| up to 500 characters | as today; stored word for word, and added to the notification |
| more than 500 characters | `400`, a validation problem with `errors.reason`: `The reason must be at most 500 characters.` |
| contains a NUL character (`%00`) | `400`, `errors.reason`: `The reason must not contain a NUL character.` PostgreSQL cannot store one |

- Both checks run before anything goes on the bus, so the action is left as it was.
- Characters are counted as .NET counts a string: most emoji count as two.
- Every reason within the limit fits in an address. In a test, the longest encoding took about 4,600
  characters, and the web server accepts about 8,000. It refuses a longer address with `414` before the
  endpoint runs, and nothing changes.
- The approver's own answer does not repeat the reason.
- An expired action answers `Expired`, as for an approval, and no reason is stored.

**The reason is in the request's address**, so a proxy in front of AgentHost may log it, and
notification-service logs it with the notification. It must hold nothing confidential. The endpoint's
description says so.

## Versions

| Mix | List | Decisions |
|---|---|---|
| new AgentHost, old orchestrator | `504` | as before this feature |
| old AgentHost, new orchestrator | does not exist (`404`) | `Expired` arrives as `"decisionStatus": 6`, with the message above; a reason has no length limit |
