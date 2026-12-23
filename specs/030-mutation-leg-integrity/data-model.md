# Data Model: Mutation-Leg Integrity

**Input**: [spec.md](spec.md) (FR-001 to FR-021) and [research.md](research.md) (D1 to D15).

The only new durable data is two nullable columns on the existing saga table. The ledgers are in
memory, in the domain services, and live and die with the overlays they describe (ACC-1).

## 1. Order-service mutation record (new, in memory)

`OrderMutationRecord`: one per action reference. `OrderMutationOverlay` holds the records beside its
overrides, and guards both with one lock (D1).

| Field | Type | Meaning |
|---|---|---|
| `Reference` | `Guid` | the action's reference, the saga's `CorrelationId`; the key |
| `OrderId` | `string` | the order the change named, compared case-insensitively |
| `ActionType` | `OrderActionType` | `Refund` or `Cancellation` |
| `Amount` | `decimal?` | the refund amount, as requested |
| `Applied` | `bool` | `true` if the change was applied; `false` for a recorded refusal |
| `PriorOverride` | `OrderMutationOverride?` | the overlay entry before the change; `null` means none, so the seed |
| `ResultingOverride` | `OrderMutationOverride?` | the entry the change wrote; `null` when refused |
| `ExecuteAnswer` | `OrderMutationExecuted` | the answer sent; replayed unchanged |
| `ReversalRequest` | `(string OrderId, string RevertToStatus)?` | the first reversal decided for this reference |
| `ReversalAnswer` | `OrderMutationCompensated?` | its answer; replayed unchanged |

`OrderMutationOverride(OrderStatus Status, decimal? RefundedAmount)` is unchanged, and records
compare it by value.

**Rules:**
- **What is recorded.** Every decided answer: applied, refused as ineligible, order not found, or an
  invalid amount. A transport failure records nothing.
- **A repeat with the same request**, meaning the same `OrderId`, `ActionType` and `Amount`, gets
  `ExecuteAnswer` back. Nothing is checked or applied again.
- **A repeat with a different request** is refused. Nothing is recorded or changed
  (contracts/leg-idempotency.md).
- **Atomicity.** One lock covers the whole step: look up the reference, read the current override,
  check eligibility, set the override, write the record, build the answer. The answer is sent after
  the lock is released.
- **Reversal.** The first reversal decided for a record stores its request and answer. A later
  reversal with the same request replays the answer; one with a different request is refused. The
  decision table is in contracts/leg-idempotency.md.
- **No eviction.** A record evicted while its override stays would bring back the false replay.

## 2. Inventory restock record (new, in memory)

`InventoryRestockRecord`: one per action reference. It replaces `_processedCorrelationIds` in
`InventoryMutationOverlay`, and one lock guards it with the stock deltas (D2).

| Field | Type | Meaning |
|---|---|---|
| `Reference` | `Guid` | the action's reference; the key |
| `OrderId` | `string` | compared case-insensitively |
| `Lines` | multiset of (SKU, quantity) | SKUs compared case-insensitively; order does not matter |
| `Answer` | `InventoryRestockExecuted` | replayed unchanged |

**Rules:**
- A repeat with the same `OrderId` and lines gets `Answer` back. A repeat with different ones is
  refused, and nothing changes.
- One lock covers the lookup, the deltas and the record. The answer is sent after the lock is
  released.

## 3. Saga state: `OrderActionSagaState` (PostgreSQL)

**New nullable columns** (migration `AddExecutionDetailAndReconciliationReason`: two `AddColumn`
calls, no default and no backfill):

| Column | Type | Written when | Meaning |
|---|---|---|---|
| `ExecutionDetail` | `text NULL` | the saga records an execution outcome | the completion's description, repeated by a later "already decided" answer |
| `ReconciliationReason` | `text NULL` | the outcome is `RequiresReconciliation` | one of the five reasons (§5) |

Rows written before the upgrade keep `NULL` in both.

**Existing columns used:**
- `ExecutionOutcome` (text) gains the value `RequiresReconciliation`;
- `CurrentState`;
- `PriorStatus`: `unknown` when the order leg is unconfirmed;
- `DecidedAt`;
- `CompletedAt`.

**States are unchanged:**

```text
Validating ──▶ AwaitingApproval ──▶ Executing ──▶ Completed   ExecutionOutcome = Executed
     │                │                 └───────▶ Failed      ExecutionOutcome = Failed | FailedAndCompensated | RequiresReconciliation
     │                └──▶ Rejected
     └──▶ Failed        ExecutionOutcome = NULL (the order was not found, or unavailable, at validation)
```

**New behaviour:**
- In `Completed` and `Failed`, a later `OrderActionExecutionCompleted` is ignored and logged, and
  the recorded outcome stands (D7).
- A later `Approve` or `Reject` on a `RequiresReconciliation` row answers `AlreadyDecided`, as on
  every row in `Failed` with an outcome.

## 4. Leg classification and the outcome mapping (D5)

The execution consumer asks each leg once, bounded by 5 s, and classes the result. One rule covers
all three legs:

| Leg result | Class |
|---|---|
| a response message, `Success` true or false | confirmed: an answer |
| `RequestFaultException` | confirmed: a failure. A domain consumer faults only before it applies anything, because a failed reply is logged and swallowed (contracts/leg-idempotency.md) |
| `RequestTimeoutException` | unconfirmed |
| any other exception while sending or waiting | unconfirmed |
| the consume's own cancellation (the host is stopping) | not classed: rethrown, so the message is redelivered and the legs replay |

The resulting outcome of one execution:

| Order change | Stock release (cancellation only) | Reversal | Outcome | Reason |
|---|---|---|---|---|
| success, refund | — | — | `Executed` | — |
| refused, or fault | — | — | `Failed` | — |
| unconfirmed | — | — | `RequiresReconciliation` | `order_unconfirmed` |
| success, cancellation | success | — | `Executed` | — |
| success | unconfirmed | — | `RequiresReconciliation` | `restock_unconfirmed` |
| success | refused, or fault | success | `FailedAndCompensated` | — |
| success | refused, or fault | refused | `RequiresReconciliation` | `compensation_refused` |
| success | refused, or fault | fault | `RequiresReconciliation` | `compensation_failed` |
| success | refused, or fault | unconfirmed | `RequiresReconciliation` | `compensation_unconfirmed` |

The worst case is three legs of 5 s each, so 15 s. The descriptions are in
contracts/outcomes-and-signal.md.

## 5. Contract changes (all additive)

| Type | Change | Read by |
|---|---|---|
| `OrderActionExecutionOutcome` (`Contracts/Dtos/OrderAction.cs`) | explicit values `Executed = 0`, `Failed = 1`, `FailedAndCompensated = 2`; appended `RequiresReconciliation = 3` | saga (text column), AgentHost (HTTP string), notification (string) |
| `ReconciliationReasons` (`Contracts/Dtos/`, new) | `order_unconfirmed`, `restock_unconfirmed`, `compensation_failed`, `compensation_refused`, `compensation_unconfirmed`, and `All` | executor, saga, tests |
| `OrderMutationCompensated` | `+ string? FailureReason = null` | executor |
| `OrderActionExecutionCompleted` | `+ string? ReconciliationReason = null` (internal: only the orchestrator publishes and consumes it) | saga |
| `NotificationRequested` | doc comment only: `Outcome` may be `RequiresReconciliation` | notification-service, unchanged |

There is no new message type, so there is no new `BusDeclaration` row.

## 6. Signals

| Event | Emitted by | Level | Fields |
|---|---|---|---|
| `order_action.reconciliation_required` | saga, when it records the outcome | `Error` | `Reference`, `OrderId`, `ActionType`, `Reason` |
| `order_action.completion_ignored` | saga | `Information` when the outcome matches the recorded one; `Warning` when it differs | `Reference`, `RecordedOutcome`, `ArrivingOutcome` |
| `order_mutation.replayed` | order-service | `Information` | `Reference`, `Operation` (`execute` or `reverse`) |
| `order_mutation.key_conflict` | order-service | `Error` | `Reference`, `Operation` |
| `order_mutation.compensation_refused` | order-service | `Warning` | `Reference`, `Refusal` |
| `order_mutation.compensation_mismatch` | order-service | `Error` | `Reference` |
| `order_mutation.reply_failed` | order-service | `Warning` | `Reference`, `Operation` |
| `inventory_restock.replayed` | inventory-service | `Information` | `Reference` |
| `inventory_restock.key_conflict` | inventory-service | `Error` | `Reference` |
| `inventory_restock.reply_failed` | inventory-service | `Warning` | `Reference` |

**Metric:**
- meter `NexusOps.WorkflowOrchestrator.OrderAction`;
- counter `nexusops.order_action.reconciliation_required`, unit `{action}`;
- tags `action_type` (`refund` or `cancellation`) and `reason`;
- incremented with the `Error` log, once per recorded outcome. A saga retry after a concurrency
  conflict can repeat both.

No field carries a requester, a decider, a name, a subject or a token (SC-008). An order id is
business data, not a caller's identity.
