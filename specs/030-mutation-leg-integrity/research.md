# Research: Mutation-Leg Integrity

**Source.** This file condenses the design spike `spike030` (claude-opus-5-5, high; against master
`418c036`, 2026-12-10), whose full report is
`NexusOps.worktrees/_handoff/030-mutation-legs-spike.md` (Q1–Q9, then V1). It also condenses the
spike's scratch experiments in `_handoff/030-mutation-legs-spike-scratch/`:
- `harness/`: xunit on MassTransit's in-memory harness, with the real consumers and saga;
- `h4/`: a broker run under 028's generated rights;
- `v1/`: the same, with `PublishFaults` and patched rights.

The spike ran MassTransit 8.5.12, and its broker runs used `rabbitmq:4.3-management`, the tag Aspire 13.6.5 uses. The broker was loaded with the definitions
that `NexusOps.Messaging` generates from the worktree's own declaration.

**How each fact is marked.**
- **[run]**: verified by a spike experiment. The transcript is cited as E*n*.
- **[code]**: read from the code at `418c036`, with file and line.
- **[design]**: a plan decision not yet exercised.

The spec's Clarifications fixed four decisions: one outcome value (D4), no retry (D9), runbook-only reconciliation with the expiry deferred (D10), and the failed-message fix in scope (D8). FR-006, FR-007 and FR-012 settle where the rows rest (D4) and compensation by reference (D3). The rest are plan-level, below.

## Current state (spike Q1, Q2)

The path after `Approve`, at `418c036` **[code]**:

| # | Message | From → to (endpoint) | Kind | Retry | Outbox/inbox |
|---|---|---|---|---|---|
| 1 | `ApproveOrderAction` | agent-host → saga (`OrderActionSagaState`) | request, 25 s (`AgentHostBus.cs:12,33`) | global 50/100/200/500 ms (`WorkflowOrchestratorBus.cs:26`) | EF outbox + inbox (`:53-57`) |
| 2 | `BeginOrderActionExecution` | saga, via the outbox → `OrderActionExecutionConsumer` (`OrderActionExecution`) | publish | global; **re-runs the whole consumer** | none |
| 3 | `ExecuteOrderMutation` | executor → order-service (`ExecuteOrderMutation`) | request, 5 s (`OrderActionExecutionConsumer.cs:20`) | none | none |
| 4 | `ExecuteInventoryRestock` (cancellation) | executor → inventory-service | request, 5 s | none | in-memory `TryMarkProcessed` by reference only |
| 5 | `CompensateOrderMutation` | executor → order-service | request, 5 s; **answer discarded** (`:129-142`) | none | none |
| 6 | `OrderActionExecutionCompleted` | executor, direct publish → saga | publish | global | EF outbox + inbox |
| 7 | `NotificationRequested` | saga, via the outbox → notification-service | publish | — | outbox |

- **[run]** Every MassTransit endpoint runs at prefetch `2 × ProcessorCount` (44 on the spike machine) with no concurrency limit (E6).
- **[code]** Nothing in the repo sets `PrefetchCount`, `ConcurrentMessageLimit` or `UseConcurrencyLimit`.
- **[code]** `ExecutionOutcome` is stored as **text** (`OrderActionDbContext.cs:27` `HasConversion<string>()`).
- **[run]** On the bus the enum travels as an **integer** (E6).

All four hypotheses held:
- **H1 [run, E1–E3].** A repeated or retried execution reports a real change as `Failed`.
- **H2 [run, E4].** A reversal that did not happen is reported as `FailedAndCompensated … the order was reverted`, and the reversal consumer answers success to any status.
- **H3 [run, E5].** Two concurrent changes to one order both succeed.
- **H4 [run, E7, E8].** Under 028's rights, a failed message never reaches `_error`; it loops, takes its endpoint down, and re-runs healthy messages.

## D1. The order-service ledger *(FR-001 to FR-005, SC-001, SC-005)*

**Decision.**
- **Key.** The action's reference: the saga `CorrelationId`, which `ExecuteOrderMutation` and `CompensateOrderMutation` already carry **[code]** (`OrderMutationMessages.cs:10`, `CompensateOrderMutationMessages.cs:10`). The kind of leg is the message type. One record per reference holds both the change and its reversal, because one action sends at most one of each. No new identifier, and no contract change for the key.
- **Where.** In `OrderMutationOverlay`, beside the overrides, under the same lock. A record therefore lives and dies with the change it describes (ACC-1).
- **What is stored**, per reference: `OrderId`, `ActionType`, `Amount`; the **prior override** (the overlay entry before the change, or *none*, meaning the seed); `Applied`; the **resulting override**; the **answer sent** (`OrderMutationExecuted`, unchanged); and later the reversal's answer.
- **What is recorded.** Every *decided* answer, applied or refused ("already refunded", "not found", "invalid amount"). A transport fault is never recorded, because no answer was decided.
- **One lock.** A single overlay-wide `lock` covers: look up the reference → (new) read the current override → check eligibility → set the override → write the record → build the answer. Everything is in memory, so the lock is held for microseconds and striping buys nothing.
  - The overlay exposes one method for the whole step (for example `Execute(ExecuteOrderMutation, IReadOnlyList<Order> seed) → OrderMutationExecuted`) in place of today's separate `TryGet`/`Set` (`OrderMutationOverlay.cs:19-22`).
  - **The answer is built inside the lock and sent outside it.** `RespondAsync` is never awaited under the lock.
- **Repeat.** A reference already in the ledger with the same request returns the stored answer, byte for byte: the same `PriorStatus` and the same `LineItems`. The order is not re-checked and nothing is re-applied (FR-002). A cancellation's repeat therefore goes on to the stock release (D2), and a repeat that arrives while the first is still in progress waits on the lock and gets the first's answer.
- **Key conflict (FR-003).** The same reference with a different `OrderId`, `ActionType` or `Amount` gets `Success: false` with "This reference was already used for a different request.". Nothing changes, and order-service logs `order_mutation.key_conflict` at `Error` with the reference only. Only an orchestrator bug can produce one.
- **Invariant the executor relies on (D5).** A consumer exception means nothing was applied, because apply and record happen together inside the lock. The only later step is sending the answer, and it cannot fail the consume. If the send throws, the consumer logs `order_mutation.reply_failed` at `Warning` and returns, so no fault is sent. The executor, which got no answer, classes the leg unconfirmed, and a repeat gets the recorded answer. The same rule holds for the reversal and for the stock release (`inventory_restock.reply_failed`). Without it, a reply that failed after an applied change, followed by a fault that got through, would be reported as a clean failure. The domain services have no consume retry, so that fault would be sent at once *(plan decision)*.
- **Memory.** One small record per action, the same growth class as the overlay and inventory's processed set, which have no eviction today. Stated under ACC-1. No eviction: evicting a record while its override stays would bring back H1's false `Failed`.

**Rationale.** The key already travels on every leg. A ledger beside the overlay makes a repeat *recognised*, as REL-5 asks, not merely harmless. The same lock closes H3: the second of two concurrent actions sees the first's override and is refused with "Cannot cancel a refunded order.".

**Alternatives considered.**
- A MassTransit inbox on order-service: it dedupes by `MessageId`, but a re-run executor sends a *new* request with a new `MessageId`, so it misses H1.
- Keying by `OrderId`: wrong when two actions target one order.
- Recording only applied changes: smaller, but a repeated refusal would be re-checked against a changed order.
- Per-order lock striping: unnecessary.

## D2. The inventory leg on a repeat *(FR-002 to FR-004)*

**[code]** `ExecuteInventoryRestockConsumer` calls `TryMarkProcessed(CorrelationId)`, then adds each line's delta outside any lock, and **always** answers `Success: true` (`ExecuteInventoryRestockConsumer.cs:24-32`). So:
- a repeat is already not double-credited, and answers success, which is the first application's result;
- the key ignores the payload, against FR-003's "set of lines";
- marking and applying are two steps, against FR-004: a concurrent repeat can answer success before the first has applied its deltas.

**Decision.** Replace `_processedCorrelationIds` with a ledger keyed by reference, holding `OrderId`, the lines (compared as a multiset, by SKU and quantity) and the answer. Lookup, apply and record run under one lock, and the answer is sent outside it. A conflicting repeat gets `Success: false` with the same wording as D1 and an `Error` log `inventory_restock.key_conflict`. A matching repeat returns the stored answer.

**Rationale.** It is the same mechanism as D1, so the two legs behave alike under FR-005. It is small.

**Alternatives considered.** Leaving inventory as is fails FR-003 and FR-004 as written.

## D3. Compensation by reference *(FR-006 to FR-008, SC-004)*

**Decision.** `CompensateOrderMutationConsumer` looks the reference up in D1's ledger and decides under the same lock:

| Situation | Answer | Effect |
|---|---|---|
| Record applied, order still holds exactly the **resulting override** (status *and* refunded amount, compared by value) | `Success: true` | restore the **prior override exactly**: set it back, or **remove** the entry if there was none, so a refund's `RefundedAmount` returns to the seed's. Store the answer. |
| Already compensated (a repeat) | the stored answer | none |
| No record (order-service restarted, or a forged reference) | `Success: false`, "No change is recorded for this reference." | none |
| Record exists but nothing was applied (a refusal) | `Success: false`, "Nothing was applied for this reference." | none |
| Message `OrderId` ≠ record's `OrderId` | `Success: false`, "This reference changed a different order." | none |
| The order has moved on since the change | `Success: false`, "The order has changed since this action; it was not reverted." | none |
| `RevertToStatus` ≠ the record's prior status | `Success: false`, plus an `Error` log `order_mutation.compensation_mismatch` | none |

- **`RevertToStatus` is kept on the wire, as a cross-check only.** It is compared as a string with the record's prior status name (`OrderStatus.ToString()`, case-insensitive). The consumer no longer parses it into an `OrderStatus`, so a numeral such as `"6"`, which `Enum.TryParse` accepts today **[run, E4]**, never matches `"Refunded"` and is refused.
- **`FailureReason`.** `OrderMutationCompensated` gains an optional `string? FailureReason = null` (additive). The executor puts it in the outcome's description and log (D5).
- **Moved on.** Refunded and cancelled are terminal for every eligibility check (`ExecuteOrderMutationConsumer.cs:70-93`) **[code]**, so only another reversal can move an order off its resulting state. Value equality on the override is therefore enough, and a version counter would detect nothing more.
- **Every refusal is logged** at `Warning` (`order_mutation.compensation_refused`, reference plus which refusal), except the mismatch, which is logged at `Error` (above).

**Rationale.** Only a reference identifies *this* change. A carried status can't tell apart two actions that both produce `Cancelled`, and can't restore a refunded amount. The existing field turns into a free consistency check: once execution is idempotent, the repeat returns the original `PriorStatus` (today it returns the post-change status, `prior=Cancelled` in E1).

**Alternatives considered.** Carrying the expected current status (a contract change; it doesn't restore the amount, and it accepts another action's identical change). Reference only, ignoring `RevertToStatus` (acceptable, but drops a free check). Both rejected by FR-006 and FR-007.

## D4. The new outcome, its five reasons, and where the rows rest *(FR-009, FR-010, FR-012, SC-006)*

**Decision.**
- **Enum.** Append `RequiresReconciliation = 3` to `OrderActionExecutionOutcome` (`Dtos/OrderAction.cs:56-61`). Appending keeps every existing number on the bus, as 025 did with `SelfApprovalRefused = 4` on the decision enum.
- **Five reasons,** a closed set of strings in `NexusOps.Contracts` (for example `ReconciliationReasons`):

| Reason | Meaning |
|---|---|
| `order_unconfirmed` | the order change got no answer in time, or its delivery is unknown |
| `restock_unconfirmed` | the order change succeeded; the stock release got no answer in time |
| `compensation_failed` | the reversal faulted: order-service reported that it failed |
| `compensation_refused` | the reversal answered `Success: false` (D3) |
| `compensation_unconfirmed` | the reversal got no answer in time, or its send failed |

- **Durable reason (FR-012).** The saga row today has no field for it: `Reason` holds the request's free text, and `Detail` is not persisted **[code]** (`OrderActionSagaState.cs:23,34-36`).
  - Add two nullable text columns: `ReconciliationReason`, for FR-012's listing, and `ExecutionDetail`, the completion's description, so that a later "already decided" answer can say what is known (FR-010). One EF migration, `AddExecutionDetailAndReconciliationReason`, adds both. *(Plan decision; the spike proposed the reason only.)*
  - Add an optional `string? ReconciliationReason = null` to `OrderActionExecutionCompleted`, which only the orchestrator publishes and consumes.
  - The saga copies both beside `ExecutionOutcome`.

  The spike's "no migration needed" (Q5) is superseded by FR-012's "with its reason".
- **Rows rest in `Failed`.** `OrderActionSaga.cs:289` already sends every non-`Executed` outcome to `Failed`, and `Failed` with a non-null outcome already answers `AlreadyDecided` (`:133-139`) **[code]**. No new state, so no `During(…)` list needs a new entry. The spike found that a missed one would turn a retried `/approve` into an unmapped `500` **[code]**.
- **`FailedAndCompensated` only on a confirmed reversal** (Clarifications).
- **The description says what is known** (FR-010): which legs were confirmed, which failed, and which are unconfirmed. The texts are in D5.

**Rationale.** Every reason calls for the same operator action, look and fix by hand, so one value keeps the API, record and notification surface to one addition. The reason column keeps the distinction queryable.

**Alternatives considered.** A value per case; wording only; a `NeedsReconciliation` state. All three were ruled out by the Clarifications or FR-006/FR-012.

## D5. The executor's mapping *(FR-009, FR-010, FR-015)*

`OrderActionExecutionConsumer` asks each leg once, under its existing 5 s bound, and maps each result. A *decided* answer is a response message. A **fault** (`RequestFaultException`) means the consumer threw, which under D1/D2's invariant means nothing was applied, so it counts as confirmed. A **timeout**, or any other exception (a send failure), is unconfirmed. **Cancellation of the consume itself** (the host stopping) is rethrown, not classed: the message is redelivered, and with D1 the legs replay the truth *(plan decision)*. Today a timeout or an "unavailable" order leg is reported as plain `Failed` (`OrderActionExecutionConsumer.cs:100-107`) **[code]**. That is H1's third trigger, and this table changes it.

| Leg result | Next step | Outcome | Reason | Description (gist) |
|---|---|---|---|---|
| order: `Success: true`, refund | — | `Executed` | — | "Refund for order X executed." |
| order: `Success: true`, cancellation | stock release | (below) | | |
| order: `Success: false` (refused, not found, invalid amount, key conflict) | — | `Failed` | — | the service's `FailureReason`; nothing changed |
| order: fault | — | `Failed` | — | "The order service reported a failure; nothing was changed." |
| order: timeout or other exception | — | `RequiresReconciliation` | `order_unconfirmed` | "The order change was sent but not confirmed; it may have been applied. Stock untouched." |
| stock: `Success: true` | — | `Executed` | — | "Cancellation executed; inventory released." |
| stock: `Success: false`, or fault | reversal | (below) | | |
| stock: timeout or other exception | — | `RequiresReconciliation` | `restock_unconfirmed` | "The order was cancelled (confirmed). The stock release was not confirmed and may still land. The order was not reverted." |
| reversal: `Success: true` | — | `FailedAndCompensated` | — | "The stock release failed (confirmed); the order was reverted (confirmed)." |
| reversal: `Success: false` | — | `RequiresReconciliation` | `compensation_refused` | "… stock release failed; the reversal was refused: {FailureReason}. The order is still cancelled." |
| reversal: fault | — | `RequiresReconciliation` | `compensation_failed` | "… the reversal failed; the order is still cancelled." |
| reversal: timeout or other exception | — | `RequiresReconciliation` | `compensation_unconfirmed` | "… the reversal was not confirmed; the order may or may not be reverted." |

**FR-015.** There is still one ask per leg, so the worst case stays at 15 s (order 5 + stock 5 + reversal 5) under `/approve`'s 25 s. A reconciliation case ends sooner: 5 s for the order, 10 s for the stock, 15 s for the reversal **[code]**.

One rule covers all three legs: only an answer or a fault is confirmed *(plan decision; the spike counted a reversal's send failure with its fault)*.

**Rationale.** It is the honest version of today's catch-all. Faults stay "confirmed", as the existing restock branch treats them (`:123-126`), so FR-014's confirmed-failure-then-reversal flow is unchanged, and its tests use a decided `Success: false`.

**Alternatives considered.** Treating a fault as unconfirmed: more conservative, but it needs D1's invariant to be false, and it would turn the existing compensation path into reconciliation.

## D6. The log and the metric *(FR-011, SC-003, SC-008)*

**Decision.**
- **Log.** The **saga** logs `order_action.reconciliation_required` at `Error`, through a source-generated `LoggerMessage`, when it records a `RequiresReconciliation` outcome in `HandleExecutionCompletedAsync`. It carries `{Reference}`, `{OrderId}`, `{ActionType}` and `{Reason}`, and no requester, no decider and no name (025/028's rule). *(Plan decision: the spike put it in the executor, but the executor runs again on every redelivery and retry, while the saga records only the first completion. A saga retry after a concurrency conflict can repeat it, so the signal is at-least-once.)*
- **Metric.** Meter `NexusOps.WorkflowOrchestrator.OrderAction`, created through `IMeterFactory`. Counter `nexusops.order_action.reconciliation_required`, unit `{action}`, tags `action_type` (`refund`/`cancellation`) and `reason` (D4's five). It is registered with `AddOpenTelemetry().WithMetrics(m => m.AddMeter(...))`, the pattern of `ChatGuardrailMetrics` (`AgentHost/Program.cs:74`) **[code]**, from `AddOrderActionSaga` rather than `Program.cs`, so the core's wiring gains no domain line *(plan decision; fallback: one line in `Program.cs`, recorded under tension 5)*. It is exported by ServiceDefaults' OTLP exporter when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, which Aspire sets (`ServiceDefaults/Extensions.cs:62-65`) **[code]**, so it shows on the dashboard's Metrics page.
- **FR-011's wording.** FR-011 said the log and the metric each "name the action's reference". The metric cannot carry the reference as a tag without one time series per action (unbounded cardinality), so its tags are `reason` and `action_type`, and an alert leads to the log and to D10's query, which name the reference. The plan rewords FR-011 to match.
- The saga gains the metrics class in its constructor. Anything that resolves it, including the test harness, must register the metrics, as it already must register `AddBusReplies` (CLAUDE.md, 028 findings).

**Alternatives considered.** A `CompensationFailed` bus event (spike Q5): nothing would consume it, and it would need a declaration row and rights. Rejected.

## D7. The saga ignores a repeated completion *(FR-013, FR-005)*

**[run, E3]** A second `OrderActionExecutionCompleted` after `Completed` throws `NotAcceptedStateMachineException … Not accepted in state Completed`, is retried 4×, and faults. Under 028's rights that fault poisons the saga endpoint (D8). The first outcome does stand.

**Decision.** Add `During(Completed, Failed, When(ExecutionCompleted).Then(LogIgnoredCompletion))`. It logs `order_action.completion_ignored`, with the reference, the recorded outcome and the arriving one, and changes nothing: at `Information` when the outcomes match, at `Warning` when they differ *(plan decision)*. Use a logging handler, not MassTransit's `Ignore(...)`, because FR-013 requires the repeat to be logged. With D1, a repeat carries the same outcome, so the log is informational. A *different* outcome is a bug signal.

**Alternatives considered.** `Ignore(ExecutionCompleted)`: silent. An inbox on the executor: it would block D1's truthful re-run (spike Q7).

## D8. The failed-message loop: V1's two-part fix *(FR-013, FR-016, SC-009)*

**What fails today [run, E7, E8].** There are two refusals under 028's generated rights:
1. A consumer of a *published* message (no response address) that faults after its retries publishes `Fault<T>`. The declare of `MassTransit:Fault--<type>--` is refused (`configure access … refused for user 'workflow-orchestrator'`), which closes the **receive** channel. The message is never acked or moved, the endpoint restarts every ~20–22 s, and every unacked message is redelivered (E7).
2. Moving any faulted message to `<endpoint>_error` runs `queue.bind <endpoint>_error → exchange <endpoint>_error`, which needs **read** on that exchange. The generator grants only configure and write on the pair (`RightsGenerator.cs:66-73`) **[code]**. This is refused for the orchestrator *and* the domain services (E8 run A).

**Decision (Clarifications, verified [run, E8]).**
- **Generator:** in the endpoint-owner block, add `owner.Read.Add(pair)` beside `Configure` and `Write` for `<endpoint>_error` and `<endpoint>_skipped`. This is still restricted to MassTransit owners (`!RawClients.Contains`), so it gives read on their own names to exactly the orchestrator, order-service, inventory-service and product-service. Agent-host owns no consumer endpoint, and notification-service is a raw client. No participant gains a right on another's names (FR-016). A permission regex matches by name, regardless of resource type, so each owner may now also read its own `_error`/`_skipped` *queues*.
- **Orchestrator bus (`WorkflowOrchestratorBus.cs`):**
  ```csharp
  // inside services.AddMassTransit(x => { ... }), before x.UsingRabbitMq(...)
  x.AddConfigureEndpointsCallback((context, name, e) => e.PublishFaults = false);
  ```
  - At 8.5.12 the callback is a method on `IBusRegistrationConfigurator`. The `(context, name, e)` form is `ConfigureEndpointsProviderCallback(IRegistrationContext, string, IReceiveEndpointConfigurator)`, and `(name, e)` is `ConfigureEndpointsCallback`. `ConfigureEndpoints(...)` has no overload with an endpoint callback **[run, E8; package XML docs]**.
  - **It reaches only the endpoints `ConfigureEndpoints` creates.** It fired for `OrderActionExecution` only, never for a manual `ReceiveEndpoint` **[run, E8]**. So set `e.PublishFaults = false;` explicitly in **both** manual blocks, `cfg.ReceiveEndpoint("OrderActionSagaState", …)` and `cfg.ReceiveEndpoint("OrderInvestigationSagaState", …)` (`:53-69`).
- **Domain services: no code change.** All six domain-owned endpoints consume requests only (`BusDeclaration.cs:46-62`, `RouteKind.Request`) **[code]**. A request's fault is *sent* to the caller's `_bus_` endpoint, which 028 grants, so they need only the read grant **[run, E8 run E]**.
- **Unchanged:** retry (still 5 consumes per message), request faults to callers (`PublishFaults` applies only "when no ResponseAddress or FaultAddress are present", per the package docs and run D), and the saga's outbox. Only the unconsumed `Fault<…>` events stop being published.
- **Both parts are needed.** `PublishFaults = false` alone turns the ~22 s loop into a ~1 s hot loop (E8 run A). The read grant alone leaves loop 1 (run E).

**Tests that pin the generated rights [code]:**
- `NexusOps.Tests/Bus/RabbitMqRightsGeneratorTests.cs` and its snapshot `NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt`: the snapshot's `read:` lines for the four owners change.
- `NexusOps.Tests/Bus/IsolationRightsTests.cs`: `Read_matches_only_own_endpoints_consumed_exchanges_and_own_reply_endpoint` drops `_error`/`_skipped` names from its candidates (`:53`). It must now include them, allowed for the owner and refused for everyone else.
- `ExecutionRightsTests`, `HumanAuthorityRightsTests` and `DefinitionsDocumentTests`: expected to be unaffected, but re-run them.
- A new bus-free test asserting `PublishFaults == false` on every orchestrator endpoint, including both manual ones.

**This supersedes** the spike's Q7 ("adds no rights"), its Q8 slice 5 and its drill D4's *after*: the message is set aside only with the read grant.

**Alternatives considered.**
- Granting `MassTransit:Fault--<type>--` configure and write instead of `PublishFaults = false`: more rights, and nothing consumes the events.
- `PublishFaults = false` alone: verified worse.
- Leaving it to a SEC-6 follow-up: ruled out by the Clarifications.

## D9. No retry of an uncertain leg *(FR-015, Clarifications)*

**Decision.** The user's answer: no second ask in this feature. A timed-out leg ends `RequiresReconciliation`. Retries belong to REL-1 and QUA-3, with a validated timeout budget.

**Timing [code].**
- Today: 15 s worst case under the 25 s client, plus the saga's reply, bounded by `BusReplies:SendTimeoutSeconds` (5 s).
- One retry on every leg: 30 s. That breaks the budget and meets REL-8's reopen condition.
- One retry on the order leg only: 20 s.
- One retry on every leg at 3 s each: 18 s, which changes three of QUA-3's hardcoded values.

D1 makes a later retry safe, which is REL-5's "same fix viewed from two directions".

## D10. A stuck `Executing`, and the runbook *(FR-012, SC-006, Clarifications)*

**Decision.** There is no expiry and no endpoint. The runbook goes into README.md and CLAUDE.md (FR-021) with two queries on the durable record (database `workfloworchestrator`, table `"OrderActionSagaState"`):

```sql
-- 1. Actions that need reconciliation, with their reason
SELECT "CorrelationId", "OrderId", "ActionType", "ReconciliationReason", "CompletedAt"
FROM "OrderActionSagaState"
WHERE "ExecutionOutcome" = 'RequiresReconciliation'
ORDER BY "CompletedAt";

-- 2. Actions executing for more than two minutes (the legs' worst case is 15 s)
SELECT "CorrelationId", "OrderId", "ActionType", "DecidedAt"
FROM "OrderActionSagaState"
WHERE "CurrentState" = 'Executing' AND "DecidedAt" < now() - interval '2 minutes'
ORDER BY "DecidedAt";
```

What to check for each reason:

| Reason | Check | Reconcile by hand |
|---|---|---|
| `order_unconfirmed` | `GET /orders/{id}`: refunded or cancelled? | If changed and a cancellation: check stock with `GET /inventory/{sku}` and release it by hand. If not changed: nothing applied; tell the requester to request again. |
| `restock_unconfirmed` | `GET /inventory/{sku}` for each line: released? | If not released: release by hand, or revert the order. |
| `compensation_*` | `GET /orders/{id}` (still cancelled?) and the stock | Revert the order or release the stock, so the two agree. |
| query 2 | the orchestrator's `OrderActionExecution_error` queue and log, then the order and the stock | as above; the saga row stays `Executing` |

Every check is by hand in the domain services' own data. After a domain-service restart, the order is back at its seed (ACC-1), which the runbook states. There is no way to mark a row resolved (Clarifications).

**New register entry, filed after merge.** "An approved action whose execution never completes stays `Executing` forever" (REL, medium). Its expiry needs a message scheduler, which is new technology, and is to be decided together with REL-3.

## D11. Rolling upgrade and mixed versions *(FR-017)*

The contract changes are all additive **[design]**:
- `RequiresReconciliation = 3`;
- optional `ReconciliationReason` on `OrderActionExecutionCompleted`, which only the orchestrator publishes and consumes;
- optional `FailureReason` on `OrderMutationCompensated`.

System.Text.Json ignores unknown members and defaults missing ones, and an unknown enum *number* deserialises **[run, E6]**.

| Mix | Behaviour |
|---|---|
| new domain services, old orchestrator | works. Changes are idempotent and reversals are guarded; the old executor still mis-reports (H1, H2), as today. |
| old domain services, new orchestrator | works, no better than today. The old reversal always answers success, so a false `FailedAndCompensated` is still possible, and a repeat still answers "already refunded", so H1 stays. |
| new orchestrator, old AgentHost | `/approve` and `AlreadyDecided` deserialise `3` and write it as the bare number `3` (unknown value through `JsonStringEnumConverter`). Not a failure. `AlreadyDecided`'s message text, built in the orchestrator, already says `RequiresReconciliation`. |
| any version, notification-service | unchanged (D12) |
| rights before `PublishFaults = false` | must hold. Without the read grant, `PublishFaults = false` is worse than today (E8 run A). |

**Order:**
1. the broker definitions (the read grant);
2. order-service and inventory-service (amended after F0, 2026-12-23: and product-service, which also gains `PublishFaults = false`; contracts/failed-messages.md);
3. AgentHost;
4. the workflow orchestrator, which runs the `AddExecutionDetailAndReconciliationReason` migration at start (`MigrateAsync`). The columns are nullable, so an older orchestrator ignores them.

Locally, the AppHost restarts everything together.

**In-flight actions:**
- Pending: decided and executed under the new code.
- Executing: the orchestrator's restart redelivers `BeginOrderActionExecution`. Order-service restarted too, so its overlay and ledger are empty and the order is at its seed (ACC-1). The execution applies afresh, consistently. If only the orchestrator restarted, the ledger answers the repeat truthfully.
- Finished: unchanged, and `AlreadyDecided` reads the old outcome.

## D12. The notification path, and AgentHost's serialisation *(FR-010, FR-014)*

- **notification-service needs no change [code].** It reads `outcome` as a plain `string` (`amqpConsumer.ts:17-25`) and logs it verbatim in `notification.logged` (`:63-76`), with no switch or allow-list. The saga sends `ExecutionOutcome.ToString()` (`OrderActionSaga.cs:286-287`), so the new value arrives as `"RequiresReconciliation"`. Update the comment listing the values (`NotificationRequested.cs:15`).
- **`/approve` [code + run].** The saga's `OrderActionDecisionResult` travels the bus with `ExecutionOutcome` as an integer (E6). AgentHost returns it with `Results.Ok` (`ApprovalEndpoints.cs:52`), serialised by the HTTP `JsonStringEnumConverter` (`AgentHost/Program.cs:24`), so a caller sees `"executionOutcome": "RequiresReconciliation"` with `200`. That is the same status as `Failed` and `FailedAndCompensated`: the decision was applied, and the body carries the outcome. Update `WithDescription` (`ApprovalEndpoints.cs:74`), which lists the outcomes.
- **`AlreadyDecided` [code].** It echoes `saga.ExecutionOutcome` and builds its text with `$"…Outcome: {executionOutcome}."` (`OrderActionSaga.cs:324-327`), so it carries the new value unchanged. In `Failed` a non-null outcome still chooses `AlreadyDecided` over `NotFound` (`:133-139`). With D4's `ExecutionDetail`, its text becomes `…Outcome: {executionOutcome}. {stored detail}`, and rows from before the upgrade keep today's text *(plan decision)*.

## D13. Tests *(FR-018, FR-019, SC-001 to SC-005, SC-009)*

**Bus-free (`NexusOps.Tests`).**
- Promote the spike's `harness/SpikeTests.cs` cases with inverted assertions:
  - each leg delivered 2× and 3×, including after a lost answer: E1/E2's scenarios end `Executed`, and the cancellation releases stock once;
  - a mismatched repeat, on the order and the stock;
  - refund plus cancellation on a `Barrier`, ≥ 100 runs, exactly one success, and the outcome matching the final state (SC-005);
  - the D3 table, row by row, including the numeral and the `RefundedAmount` restore;
  - each D5 reconciliation row, with exactly one log and one metric increment (SC-003);
  - the outcome reaching all four places in FR-010;
  - D7's repeated completion.
- The 5 s leg timeout is hardcoded (QUA-3), so each timeout case costs 5 s. That is acceptable.

**Real bus (`NexusOps.IntegrationTests`, push to master).**
- a repeated execution ending `Executed`;
- a reversal for a change never made, refused;
- a published message whose consumer always throws, set aside in `_error` while another approval executes once;
- a throwing request handler whose fault reaches its caller in under 5 s.

Which messages fail deterministically through the real services is verify-first (plan, work stream F0). The candidates are an `OrderActionExecutionCompleted` for an action awaiting approval, an `ApproveOrderAction` with no decider, and an undeserialisable `BeginOrderActionExecution`. The fixture connects as `agent-host` today. Only `workflow-orchestrator` may publish `BeginOrderActionExecution` and `CompensateOrderMutation`, so these cases need the `rabbitmq-workflow-orchestrator` connection string, which the fixture can read from the AppHost model like its own **[design]**.

## D14. Constitution and stack check

- **Principle III.** `RequiresReconciliation` is published only from `HandleExecutionCompletedAsync`, so it always follows a human `Approve` (010's reading). No other notification is added.
- **Principle IV.** Changes still reach the domain services only over AMQP, from the saga's executor. Delivery guarantees are unchanged (FR-014), and a repeat now reports the truth.
- **Principle V (tension 5).** No new message type. The new enum value, the reason set, the two optional fields and the `ReconciliationReason` column are e-commerce-bound, and they **add to** tension 5's domain-bound surfaces (the spec's Assumption). The ledgers live in the domain services, outside the core. `NexusOps.Messaging`'s generator change names no message type. The plan's Constitution Check must name all of this.
- **Principle VI.** The `Error` log and the metric (D6).
- **Tech Stack.** Nothing new. The deferred expiry is what would add a scheduler.
- **ACC-1.** The ledgers are in-memory with the overlay's lifetime.

**No constitution amendment.**

## D15. Out of scope, and the register

**Out:**
- retrying an uncertain leg (REL-1, QUA-3);
- an expiry for a stuck `Executing` (new entry; with REL-3);
- an operator endpoint, and a "reconciled" transition;
- refusing a second pending action on one order at request time;
- durable domain services (ACC-1);
- fault-exchange rights.

**After merge, on a plain-git `###-` branch (spec Assumptions):**
- mark REL-4, REL-5 and REL-11 fixed-in-#PR;
- amend SEC-6's fix note with the read-grant and `PublishFaults` correction (028's D7 measured application publishes, not fault publishes or the error move);
- add the stuck-`Executing` entry;
- add to REL-1 that the legs are now idempotent, so a bounded retry is safe and only the budget (QUA-3) remains.

## Evidence

**E1 — H1, repeat of one execution [run]** (`h123-run2.txt`, `-run3.txt`; real `OrderActionExecutionConsumer` and `ExecuteOrderMutationConsumer`)
```
H1a refund ORD-0004, same BeginOrderActionExecution twice:
  OrderActionExecutionCompleted: Executed | Refund for order ORD-0004 executed. | prior=Shipped
  OrderActionExecutionCompleted: Failed | Order is already refunded. | prior=Refunded
  order now: Refunded refunded=25
H1b cancellation ORD-0003, order leg landed, then the repeat:
  OrderActionExecutionCompleted: Failed | Order is already cancelled. | prior=Cancelled
  restocks consumed: 0; order now Cancelled
```

**E2 — H1 end to end, through the production retry [run]** (`h123-run1.txt`; saga + executor + order consumer, `UseMessageRetry(50,100,200,500)`, one simulated failure of the executor's final publish)
```
/approve answer: Approved Failed 'Order is already refunded.'
saga: Failed outcome=Failed; order: Refunded refunded=25; publish throws=2
```

**E3 — a repeated completion [run]** (`h123-run1.txt`)
```
saga state: Completed outcome=Executed
Fault<OrderActionExecutionCompleted> published: 1; exception: MassTransit.NotAcceptedStateMachineException
  … Saga exception on receipt of NexusOps.Contracts.Messages.OrderActionExecutionCompleted: Not accepted in state Completed
```

**E4 — H2 and REL-11 [run]** (`h123-run1.txt`, `-run2.txt`)
```
cancellation ORD-0008, stock answers Success:false; reversal throws | refuses | has no consumer (5 s timeout):
  FailedAndCompensated | … (inventory release failed: boom); the order was reverted. | prior=Processing
  mode=throws|refuses|absent-timeout; order now: Cancelled
CompensateOrderMutationConsumer directly:
  'unknown' -> Success=True, order Cancelled
  delivered ORD-0006 'compensated' to Pending -> Success=True, order Pending
  '6' -> order Refunded
  refund(10) then compensate to Shipped -> Shipped refunded=null
```

**E5 — H3 [run]** (`h123-run1.txt`; two concurrent calls of the real consumer on one overlay, started on a `Barrier`)
```
refund+cancel on ORD-0008 concurrently: both reported Success in 673/2000 trials
```

**E6 — defaults and the enum on the wire [run]** (`harness/Defaults.cs`, `harness/Enums.cs`; MassTransit.RabbitMQ 8.5.12)
```
ProcessorCount=22 | endpoint PrefetchCount=44 ConcurrentMessageLimit=null
serialized: 2                      (FailedAndCompensated on the bus)
read unknown string: JsonException
read unknown number 3: 3
```

**E7 — H4 under 028's generated rights [run]** (`h4-run1.txt`, `h4-run2.txt`; `spike030-rabbitmq`, consumer of a published `BeginOrderActionExecution` that throws, as `workflow-orchestrator`)
```
broker: operation exchange.declare caused a channel exception access_refused: configure access to exchange
        'MassTransit:Fault--NexusOps.Contracts.Messages:BeginOrderActionExecution--' in vhost '/' refused for user 'workflow-orchestrator'
client: Channel Shutdown: …/OrderActionExecution … 403-ACCESS_REFUSED … Consumer Stopping (Consume Loop Exited)
run 1:  consumed so far 5 → 15 → 30; queue at the end: OrderActionExecution 3 0 (no _error queue)
run 2:  t+10s bad=5 good=1 goodCompleted=1 … t+70s bad=20 good=4 goodCompleted=4
        Consumer Channel Shutdown … OperationInterruptedException … code=491 'Channel is already closed … 403 ACCESS_REFUSED'
```

**E8 — V1: `PublishFaults = false` and the read grant [run]** (`v1-*.txt`; three buses via `UseNexusOpsHost`: orchestrator with the production retry, order-service with none, agent-host; 50 s each)
```
callback reach (runs A and D): CALLBACK endpoint=OrderActionExecution -> PublishFaults=false   (only this one)
A  028 rights, PublishFaults off:  bad=65 good=13 goodCompleted=13 … approve=35 orderMutation=5
   every _error queue 0; access_refused 33, e.g. operation queue.bind … read access to exchange
   'OrderActionExecution_error' … refused for user 'workflow-orchestrator' (likewise 'ExecuteOrderMutation_error', user 'order-service')
   (2) approve request as agent-host -> RequestFaultException after 3092 ms
   (4) ExecuteOrderMutation request to order-service -> RequestFaultException after 270 ms
D  + read on own _error/_skipped, PublishFaults off:
   bad=5 good=1 goodCompleted=1 sagaStandIn(completed-evt)=5 approve=5 orderMutation=1
   OrderActionExecution_error 1, OrderActionSagaState_error 2, ExecuteOrderMutation_error 1; access_refused 0
   (2) approve request as agent-host -> RequestFaultException after 1057 ms
E  + read grant, PublishFaults on (default):
   access_refused 5: configure access to exchange 'MassTransit:Fault--…BeginOrderActionExecution--' (and …OrderActionExecutionCompleted--)
   (2) approve request as agent-host -> RequestTimeoutException after 25117 ms
   (4) ExecuteOrderMutation -> RequestFaultException after 247 ms; ExecuteOrderMutation_error 1
```
Runs A, D and E used the same broker image and the generated definitions; D and E added the read
grant with a scratch script (`v1/defs`), not through the generator. Every `spike030-*` container and volume was
removed after each run.

