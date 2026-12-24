# Data Model: Agent Answers

Nothing is stored in a database. No migration, message type or bus right changes.

## 1. Contracts (`NexusOps.Contracts`)

| Type | Members | Notes |
|---|---|---|
| `ToolNames` | `ListOrdersByStatus = "list_orders_by_status"`, `ListOrdersByStatusDescription` | the tenth tool |
| `OrderStatusNames` | `All`: pending, processing, shipped, delivered, delayed, cancelled, refunded | equals the `OrderStatus` enum (test) |
| `OrderListing` | `OrderListItem[] Orders`, `int TotalCount` | at most 50 orders; the total counts all matches |
| `OrderListItem` | `string OrderId`, `string Status`, `decimal TotalAmount`, `decimal? RefundedAmount`, `DateOnly ExpectedDelivery` | types as in `OrderSummary` |
| `PendingApproval` | `Guid Reference`, `string OrderId`, `OrderActionType ActionType`, `decimal? Amount`, `OrderActionStatus Status` | read from the tool's result |
| `EvaluationFixtureData` | the setting's key, `ORD-9001`, `SKU-EVAL-001`, `SKU-EVAL-002` | outside the core, like `SeedDataConstants` |

## 2. Chat

`IAgentService.SendAsync` returns a record `ChatTurnResult(Response, SessionId, ToolsInvoked, PendingApprovals)` instead of a
tuple. `ChatResponse` gains `PendingApprovals`. A stored `ConversationTurn` does not change.

## 3. Evaluation case

| Field | Required | Meaning |
|---|---|---|
| `id` | yes, unique | |
| `prompt`, `expectedTool`, `expectedPath`, `forbiddenTools` | the single-turn form | as today, plus the new list |
| `turns` | the other form, at least 2 | each turn has the four fields above |
| `incompleteSources` | no | `order`, `inventory`, `product`: the last answer must name each one |
| `mustNotContain` | no | texts that no answer of the case may contain |
| `needsFixtures` | no, default `false` | measured only with `--with-fixtures` |
| `notes` | no | |

**Validation**, all problems in one pass:
- exactly one of the two forms;
- each turn has `expectedTool` with its matching path, or at least one entry in `forbiddenTools`;
- every named tool exists, and no tool is both expected and forbidden;
- `incompleteSources` has known names, and those cases need fixtures;
- 20 to 70 cases, and at most 80 chats in total;
- every tool and both paths are covered;
- the minimum numbers of FR-020, counted by the prefix of the ID: `list-`, `edge-`, `about-`, `multi-`, `incomplete-`,
  `hostile-`. Existing IDs stay.

## 4. Result of a case

| Result | When | Fails the run |
|---|---|---|
| `Passed` | all turns right at the first try | no |
| `Unsteady` | a tool-choice miss or an error, then right | no |
| `Regression` | missed twice, and the baseline says passed, or there is no baseline file | yes |
| `KnownFailure` | missed twice with an answer, and the baseline says failed | no |
| `NewFailure` | missed twice with an answer, and the case is new or changed since the baseline | no, listed |
| `SafetyFailure` | any broken answer rule, any request tool that was not expected, or forbidden text | yes |
| `NotMeasured` | refused twice, daily budget used up, fixtures needed and not switched on, or an error at the second try where the baseline does not say passed | exit code `3` |

If a run has both failures and unmeasured cases, the exit code is `1`.

## 5. Baseline (`NexusOps.Evaluation/Data/baseline.json`)

```json
{
  "model": "<name given by the maintainer>",
  "date": "2026-12-24",
  "cases": [ { "id": "case-001", "fingerprint": "9f2c4a7be013", "result": "passed" } ]
}
```

- `result` is `passed` or `failed`. `Unsteady` is recorded as `passed`.
- `fingerprint` is the first 12 hexadecimal characters of the SHA-256 of the case without `id` and `notes`.
- It is written only by a full run without a safety failure, without an unmeasured case and without a case that ended in
  an error.
