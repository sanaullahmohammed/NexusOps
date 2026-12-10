# Contract: Repeats, Conflicts and Reversal by Reference

This covers the three mutation legs:
- order-service's consumers of `ExecuteOrderMutation` and `CompensateOrderMutation`;
- inventory-service's consumer of `ExecuteInventoryRestock`.

The wire shapes are unchanged, except for one new optional field,
`OrderMutationCompensated.FailureReason` (research.md D1 to D3; spec FR-001 to FR-008).

**The leg's identity** is the action's reference (`CorrelationId`, the saga's) and the message type
(FR-001).

**The request's identity** decides whether a delivery with a known reference is a repeat or a
conflict.

## `ExecuteOrderMutation` → `OrderMutationExecuted`

The request's identity is `OrderId` (case-insensitive), `ActionType` and `Amount`.

| Situation | Answer | Effect | Log |
|---|---|---|---|
| first delivery, order not found | `Success: false`, "Order {id} was not found.", `PriorStatus` `unknown`, no lines | recorded | — |
| first delivery, ineligible | `Success: false`, today's eligibility text (for example "Order is already refunded.") | recorded | — |
| first delivery, refund amount invalid | `Success: false`, today's "Refund amount … is not valid …" text | recorded | — |
| first delivery, eligible | `Success: true`, `PriorStatus` (the status before the change), `LineItems` | override set; recorded with the prior and the resulting override | — |
| repeat, same request | the stored answer, byte for byte | none | `order_mutation.replayed` (`Information`) |
| repeat, different request | `Success: false`, "This reference was already used for a different request.", `PriorStatus` `unknown`, no lines | none, and nothing recorded | `order_mutation.key_conflict` (`Error`) |

**Atomicity (FR-004).**
- One lock per overlay covers the whole step: look up the reference, read the order's current
  override, check eligibility, set the override, write the record, build the answer.
- `RespondAsync` runs after the lock is released.
- **A failed reply does not fault.** If `RespondAsync` throws, the consumer logs
  `order_mutation.reply_failed` (`Warning`, with the reference and the operation) and returns. The
  message is acknowledged and no fault is sent. The change stays recorded, a repeat gets the
  recorded answer, and the executor, which got no answer, classes the leg unconfirmed. So a fault
  always means that nothing was applied (research.md D1). The reversal and the stock release follow
  the same rule.
- Two different references on one order are serialised, so the second is checked against the
  first's result.

## `CompensateOrderMutation` → `OrderMutationCompensated`

- The request is unchanged: `CompensateOrderMutation(Guid CorrelationId, string OrderId, string RevertToStatus)`.
- The answer becomes `OrderMutationCompensated(Guid CorrelationId, bool Success, string? FailureReason = null)`.
- The request's identity for a repeated reversal is `OrderId` (case-insensitive) and
  `RevertToStatus`.

The consumer decides under the same lock, taking the first row that applies:

| # | Situation | `Success` | `FailureReason` | Effect | Log |
|---|---|---|---|---|---|
| 1 | a reversal was already decided for this reference, with the same request | stored | stored | none | `order_mutation.replayed` |
| 2 | a reversal was already decided, with a different request | `false` | "This reference was already used for a different request." | none | `order_mutation.key_conflict` (`Error`) |
| 3 | no record for the reference: never changed, a forged reference, or order-service restarted | `false` | "No change is recorded for this reference." | none | `order_mutation.compensation_refused` (`Warning`) |
| 4 | the record's `OrderId` differs | `false` | "This reference changed a different order." | none | `order_mutation.compensation_refused` |
| 5 | the record was a refusal: nothing was applied | `false` | "Nothing was applied for this reference." | none | `order_mutation.compensation_refused` |
| 6 | `RevertToStatus` is not the record's prior status name, compared as a case-insensitive string with no parsing (so `"6"` never matches) | `false` | "The requested status does not match the status before this change." | none | `order_mutation.compensation_mismatch` (`Error`) |
| 7 | the order's current override is not the record's resulting override, compared by value (status and refunded amount) | `false` | "The order has changed since this action; it was not reverted." | none | `order_mutation.compensation_refused` |
| 8 | otherwise | `true` | `null` | restore the prior override exactly, or remove the entry if there was none, so a refund's refunded amount returns to the seed's | — |

- Rows 4 to 8 store the request and the answer on the record, so a repeated reversal gets the first
  result (FR-008).
- Row 3 has no record to store on. A repeat decides again and gets the same answer.
- An answer of success means the order is in the restored state because of this reversal, or an
  earlier delivery of it (FR-008).

## `ExecuteInventoryRestock` → `InventoryRestockExecuted`

The request's identity is `OrderId` (case-insensitive) and the lines, as a multiset of (SKU,
compared case-insensitively, and quantity).

| Situation | Answer | Effect | Log |
|---|---|---|---|
| first delivery | `Success: true` | each line's delta added; recorded | — |
| repeat, same request | the stored answer | none | `inventory_restock.replayed` (`Information`) |
| repeat, different request | `Success: false`, "This reference was already used for a different request." | none | `inventory_restock.key_conflict` (`Error`) |

One lock covers the lookup, the deltas and the record. The answer is sent after the lock is
released. A failed reply is logged as `inventory_restock.reply_failed` (`Warning`) and does not
fault, as for the order change.

## Lifetime and versions

- **Lifetime.** The ledgers are in memory with the overlays (ACC-1). A restart empties both, so the
  orders return to their seed state. A reversal after a restart meets row 3, which is honest: the
  service cannot confirm the change. The executor then reports `compensation_refused`.
- **Mixed versions.** An old executor ignores `FailureReason`, and a new executor treats a missing
  one as none. An old order-service has no ledger: it refuses a repeat ("Order is already
  refunded.") and answers success to any reversal. That is why the domain services are deployed
  before the orchestrator (plan, Rolling upgrade).
