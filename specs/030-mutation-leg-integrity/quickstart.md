# Quickstart: Mutation-Leg Integrity

How to build and test this feature, which test covers which requirement, and the live drill that
shows the change before and after (spec FR-018 to FR-020).

## 1. Setup

- **Nothing new to configure.** There is no setting, secret or manual step. The migration
  `AddExecutionDetailAndReconciliationReason` runs when the orchestrator starts, like the others.
- **Offline tests.** `dotnet test NexusOps.deployable.slnf`, credential-free. The baseline at
  `418c036` is 530 of 530.
- **Real bus.** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m`, with the HTTPS
  development certificate trusted through `SSL_CERT_DIR`, as CI's `integration-tests` job does. The
  baseline is 26 of 26. Lanes run CI's dotnet job with `_handoff/030-lanes/ci-dotnet.sh <dir> <tag>`,
  adding `--it` for the integration suite.
- **package-lock.** Each AppHost or integration run rewrites `frontend/package-lock.json`. Restore it,
  and never commit it.

## 2. Test map

**Offline (`NexusOps.Tests`):**

| Requirement | Test class | Asserts |
|---|---|---|
| FR-001 to FR-003, FR-005 (order change) | `Orders/OrderMutationLedgerTests` (new) | a decided answer is recorded; a repeat replays it byte for byte, whether applied or refused; a different request with the same reference is refused with the contract's text, changes nothing and logs `order_mutation.key_conflict`; a not-found answer replays; a reply that throws is logged as `order_mutation.reply_failed` and does not fault, the change stays recorded, and a repeat replays it (a `DispatchProxy` consume context, as `Bus/BoundedRequestTests` fakes a request client) |
| FR-004, SC-005 | `Orders/OrderMutationConcurrencyTests` (new) | a refund and a cancellation started together on a `Barrier`, at least 100 runs: exactly one succeeds, and the order's final state matches the successful one; two deliveries of one leg at once apply once and get the same answer |
| FR-006 to FR-008, SC-004 | `Orders/CompensateOrderMutationConsumerTests` (new) | rows 1 to 8 of the reversal table (contracts/leg-idempotency.md), including the refunded amount restored, the numeral `"6"`, an unknown reference, another order, an order that has moved on, and a replayed reversal |
| FR-002 to FR-004 (stock release) | `Inventory/ExecuteInventoryRestockConsumerTests` (extended) | a repeat replays; other lines, or another order, are refused and logged; two deliveries at once apply once; a reply that throws does not fault |
| FR-009, FR-010, FR-015 | `WorkflowOrchestrator/OrderActionExecutionConsumerTests` (extended) | each row of the outcome table (data-model.md §4): the outcome, the reason and the description; `FailedAndCompensated` only on a reversal that answered success; the host's cancellation is rethrown |
| FR-005, SC-001 | `WorkflowOrchestrator/OrderActionRepeatTests` (new, from the spike's harness) | a repeated or retried execution ends `Executed` (E1, E2); a repeated cancellation releases stock once; one notification |
| FR-010 to FR-013, SC-003 | `WorkflowOrchestrator/OrderActionSagaTests` (extended) | `RequiresReconciliation` lands in `Failed` with its reason and description; the approval reply carries it; `AlreadyDecided` repeats the description; the notification carries the string; one `Error` log and one metric increment per outcome; a repeated completion is ignored and logged, at `Information` or `Warning` |
| FR-010 (HTTP) | `AgentHost/ApprovalEndpointTests` (extended) | `/approve` answers `200` with the outcome passed through. The test host writes it as the number `3`; AgentHost's `JsonStringEnumConverter` writes `"RequiresReconciliation"`, seen live in the drill |
| FR-017 | `Contracts/OrderActionContractCompatibilityTests` (new) | value `3` round-trips; `OrderMutationCompensated` without `FailureReason`, and `OrderActionExecutionCompleted` without `ReconciliationReason`, deserialise |
| FR-013, FR-016 | `Bus/RabbitMqRightsGeneratorTests` and its snapshot, `Bus/IsolationRightsTests`, `Bus/OrchestratorFaultPublishingTests` (new) | each endpoint owner reads its own `_error` and `_skipped`, and nobody else does; the orchestrator registers the endpoint callback, which sets `PublishFaults = false`; both manual endpoints set it too |

**Deliberate changes to existing expectations:** the rights snapshot (`Snapshots/rabbitmq-rights.txt`)
and `IsolationRightsTests`' candidate names. The four existing tests in
`OrderActionExecutionConsumerTests` keep their expectations, because their legs answer: the
compensation test's stock release answers `Success: false` and its reversal answers success, which
stays `FailedAndCompensated`.

**Real bus (`NexusOps.IntegrationTests/MutationLegIntegrityTests`, new; push to master only):**

| Requirement | Case | Asserts |
|---|---|---|
| FR-019, case 1 | a repeated execution | after an approved refund, a second `BeginOrderActionExecution` for the same reference, sent with the orchestrator's credential: the row stays `Completed`/`Executed`, and the order is refunded once |
| FR-019, case 2 | a forged reversal | a `CompensateOrderMutation` for an order never changed, with the orchestrator's credential: the answer is `Success: false`, "No change is recorded for this reference.", and the order is unchanged |
| FR-019, case 3; SC-009 | a poisoned message (F0's injection) | the message is in `<endpoint>_error`; an approval sent after it executes once, within 25 s |
| FR-019, case 4; SC-009 | a failing request (F0's injection) | the caller gets its fault within 5 s; the message is in `<endpoint>_error`; the action is still pending, and can then be approved |

The fixture reads `rabbitmq-workflow-orchestrator` through `GetBusConnectionStringAsync`, as the
refusal tests do. The existing 26 tests run unchanged.

## 3. Live drill (FR-020)

Run the drill on the real AppHost, on the **same data volumes** before and after:
- **before:** master `418c036`;
- **after:** the integrated `030-mutation-leg-integrity` branch.

Start the AppHost with the drill kit's `apphost.sh <tag>` (`_handoff/025-drill/apphost.sh`). It runs from the main checkout's path, because Aspire's volume names hash that path. Never read that pane wholesale: it prints the dashboard's login token.

### Tools and credentials

- **Helpers.** Use `_handoff/028-drill/lib028.sh`, which sources 025's `lib.sh`. It provides `chat`, `decide`, `pending`, `newref`, `order`, `ready`, `pg`, `cs_of`, `probe`, `rabbit` and `conns`. Write a `lib030.sh` on top of them, with the additions below.
- **Bus credentials.**
  - `cs_of <ProjectName>` reads `ConnectionStrings__rabbitmq` from `/proc/<pid>/environ` of that service's running process, into a shell variable.
  - `probe` passes it to the raw-AMQP console only through the `PROBE_CS` environment variable.
  - It is never echoed, logged or put on a command line.
  - Since #166, only `workflow-orchestrator`'s credential may publish `BeginOrderActionExecution` and `CompensateOrderMutation`, so D3 and D4 use `probe NexusOps.WorkflowOrchestrator …`.
- **Caller tokens.** alice's and bob's tokens come from the 025 drill kit's `mint-tokens.sh`. **The user runs it**; the drill scripts only load the files it writes into `$ALICE` and `$BOB`. Never print a token, and never print a caller's name or subject from the saga row: the row queries below return booleans and states only (SC-008).
- **Database.** `pg` runs `psql` inside the Postgres container, against `workfloworchestrator`, using the container's own password variable.
- **Broker log and state** (admin side, no credential leaves the container):
  - log: `docker logs --since "$T0" "$(rabbit)" 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | grep access_refused`, counting lines and quoting the first three. Each names the user, the operation and the resource;
  - queues: `docker exec "$(rabbit)" rabbitmqctl -q list_queues name messages messages_unacknowledged`.
- **Service logs and the metric.** Read both on the Aspire dashboard (the 018 precedent):
  - Structured logs, filtered by resource (`workflow-orchestrator`, `order-service`, `notification-service`) and by event name;
  - Metrics → `workflow-orchestrator` → `nexusops.order_action.reconciliation_required`, with its `reason` and `action_type` dimensions.

  Services export OTLP to the dashboard only because Aspire sets `OTEL_EXPORTER_OTLP_ENDPOINT` (`ServiceDefaults/Extensions.cs:62-65`). Record each value in the drill notes by hand, at the step that names it. Before the change, the meter does not exist.
- **Process control.** Use `kill -STOP`/`kill -CONT`/`kill -9` on the PID from `pgrep -f NexusOps.OrderService`, `NexusOps.InventoryService` or `NexusOps.WorkflowOrchestrator`. Each pattern must match exactly one PID: check before signalling, and stop if it doesn't. Only signal the drill's own AppHost children.

**Helpers to add in `lib030.sh`:**
```bash
M=NexusOps.Contracts.Messages
# outcome row, no identities: state | outcome | reason (after only) | decider differs from requester
arow() { pg "SELECT \"CurrentState\"||' | '||coalesce(\"ExecutionOutcome\",'-')||' | '||coalesce(\"ReconciliationReason\",'-')||' | decider_differs='||(\"DecidedBySubject\" IS DISTINCT FROM \"RequestedBySubject\") FROM \"OrderActionSagaState\" WHERE \"CorrelationId\"='$1'"; }
# before the change the column does not exist: use this instead
arow_before() { pg "SELECT \"CurrentState\"||' | '||coalesce(\"ExecutionOutcome\",'-') FROM \"OrderActionSagaState\" WHERE \"CorrelationId\"='$1'"; }
unacked() { docker exec "$(rabbit)" rabbitmqctl -q list_queues name messages_unacknowledged | awk -v q="$1" '$1==q{print $2}'; }
qdepth()  { docker exec "$(rabbit)" rabbitmqctl -q list_queues name messages | awk -v q="$1" '$1==q{print $2}'; }
one_pid() { local p; p=$(pgrep -f "$1"); [ "$(printf '%s\n' "$p" | grep -c .)" = 1 ] && echo "$p"; }
inv() { curl -s -m 10 "$IS/inventory/$1" | python3 -I -c 'import json,sys; d=json.load(sys.stdin); print(d.get("quantityOnHand"))'; }  # set IS like lib.sh sets OS
refusals() { docker logs --since "$1" "$(rabbit)" 2>&1 | sed 's/\x1b\[[0-9;]*m//g' | grep -c access_refused; }
```

**Two `amqp-probe` additions.** Copy `_handoff/028-drill/amqp-probe/` to `_handoff/030-drill/amqp-probe/`; don't edit 028's. Both additions are **unverified**: confirm each on the *before* run first.
- `compensate-reply <orderId> <revertToStatus>`:
  - as the credential's user, declare a fanout exchange and an exclusive queue, both named `workflow-orchestrator_bus_drill030` (the orchestrator has configure, write and read on its own `_bus_` names, and order-service may write there), and bind them;
  - publish `CompensateOrderMutation` with a new random reference, with `responseAddress` set to that endpoint and a `requestId`;
  - wait up to 10 s for the reply, and print `Success=<bool> FailureReason=<text|->`.

  Without a response address, `RespondAsync` *publishes* the reply, and order-service has no right to publish `OrderMutationCompensated`. That would hang its consumer (028's D7), so a plain `publish … compensate` is not used.
- `poison` (work stream F0 confirms this injection first, on a scratch broker, and may replace it): publish to `$M:BeginOrderActionExecution` an envelope with `messageType` `urn:message:NexusOps.Contracts.Messages:BeginOrderActionExecution` and `message: {"correlationId":"not-a-guid","orderId":"ORD-POISON"}`. It must fault in deserialisation after the retries. It must not land in `_skipped`, which happens only when no consumer matches. If it does, use any body the consumer throws on.

### Order of steps, within one run

1. D3
2. N (the normal path)
3. D1
4. D2
5. D4, last, because before the change the poison stays queued and wedges the step.

At the end of the **before** run, purge the poison so the after run starts clean: `docker exec "$(rabbit)" rabbitmqctl purge_queue OrderActionExecution`. Record that you did.

Optionally (FR-017), leave one refund **pending** at the end of the before run (alice: "Refund 20.00 on order ORD-0007"; don't approve it), and approve it as step U in the after run.

The orders are seed data and the overlay is in memory, so each AppHost start begins from the seed. Before and after reuse the same orders, and the saga rows from the before run stay in Postgres.

### D3. A reversal for a change that was never made (FR-007, SC-004)

- **Setup.** `order ORD-0006`: `delivered`. `T0=$(date -u +%FT%TZ)`.
- **Action.** `probe NexusOps.WorkflowOrchestrator compensate-reply ORD-0006 Pending`.
- **Capture:**
  - the probe's line;
  - `order ORD-0006`;
  - `refusals "$T0"`;
  - on the dashboard, order-service's `order_mutation.compensation_refused` (after only).

| | Expected |
|---|---|
| Before | `Success=True FailureReason=-`; ORD-0006 `pending`; 0 refusals |
| After | `Success=False FailureReason=No change is recorded for this reference.`; ORD-0006 still `delivered`; one `order_mutation.compensation_refused` at `Warning`; 0 refusals |

### N. The normal approval path (FR-014, SC-007)

- **Setup.**
  ```bash
  b=$(pending ORD-0002)
  chat n1 "$ALICE" "Refund 15.00 on order ORD-0002"
  REFN=$(newref ORD-0002 "$b")
  ```
  `arow $REFN` (before: `arow_before`) shows `AwaitingApproval`.
- **Action.** `decide n2 "$BOB" "$REFN" approve`, timed with `date +%s.%N` around it.
- **Capture:**
  - the HTTP code, the elapsed time and the response's `executionOutcome`;
  - `arow $REFN`;
  - `order ORD-0002`;
  - notification-service's `notification.logged` outcome on the dashboard.
- **Expected, before and after alike:** `200`, `"executionOutcome": "Executed"` in a few seconds; the row `Completed | Executed | - | decider_differs=true`; ORD-0002 `refunded`, 15.00; notification `Executed`.

### D1. An interrupted refund, then repeated (FR-020 bullet 1, SC-002)

- **Setup.**
  ```bash
  b=$(pending ORD-0004)
  chat d1a "$ALICE" "Refund 25.00 on order ORD-0004"
  REF1=$(newref ORD-0004 "$b")
  OSP=$(one_pid NexusOps.OrderService); WOP=$(one_pid NexusOps.WorkflowOrchestrator)
  ```
  `order ORD-0004` shows `shipped`.
- **Action**, scripted, each step waiting on a condition rather than a fixed sleep:
  1. `kill -STOP $OSP`.
  2. `decide d1b "$BOB" "$REF1" approve &`, in the background.
  3. Poll `unacked ExecuteOrderMutation` until it is `1` (≤ 10 s). The order leg is now in flight, delivered to the stopped order-service and unacked. If it never reaches `1`, abort: the step is not in the state D1 needs.
  4. Immediately `kill -9 $WOP`. `BeginOrderActionExecution` is unacked by the dead executor and is requeued on connection close.
  5. Immediately `kill -CONT $OSP`. Poll `order ORD-0004` until it is `refunded` (≤ 10 s). The order changed, and its reply goes to the dead orchestrator's temporary endpoint and is lost.
  6. Restart `workflow-orchestrator` from the dashboard (resource → **Start**). **Unverified:** confirm on the before run that Aspire 13.6.5's dashboard offers Start for an exited project. If it doesn't, restart the AppHost on the same volumes and note it.
  7. Poll `arow $REF1` until it leaves `Executing` (≤ 60 s).
- **Capture:**
  - `arow $REF1`;
  - `order ORD-0004` (status, refunded amount);
  - the background `decide`'s code (expect `504`, or a dropped connection);
  - on the dashboard, notification-service's outcome for this reference, order-service's `order_mutation.replayed` for the execute (after: one), and the orchestrator's `order_action.completion_ignored` (after; expected absent).

| | Expected |
|---|---|
| Before | row `Failed \| Failed`; ORD-0004 `refunded`, 25.00. The record says failed, but the order is refunded. Notification `Failed` |
| After | row `Completed \| Executed \| -`; ORD-0004 `refunded`, 25.00, applied once; notification `Executed` |

### D2. A stock release that gets no answer (FR-020 bullet 2, SC-002, FR-011)

- **Setup.**
  ```bash
  b=$(pending ORD-0008)
  chat d2a "$ALICE" "Cancel order ORD-0008"
  REF2=$(newref ORD-0008 "$b")
  ISP=$(one_pid NexusOps.InventoryService)
  ```
  Record ORD-0008's line SKUs from `order ORD-0008`, and `inv <sku>` for each. `T0=$(date -u +%FT%TZ)`.
- **Action.**
  1. `kill -STOP $ISP`.
  2. `decide d2b "$BOB" "$REF2" approve`, in the foreground: about 5 s for the restock timeout.
  3. `kill -CONT $ISP`, then wait 10 s.
- **Capture:**
  - the HTTP code, `executionOutcome` and the `message` excerpt;
  - `arow $REF2`;
  - `order ORD-0008`;
  - `inv <sku>` again, which shows whether the late release landed. Record it either way: the record must not change because of it;
  - on the dashboard, the orchestrator's `order_action.reconciliation_required` lines, the metric's value for `reason=restock_unconfirmed, action_type=cancellation`, and notification-service's outcome;
  - runbook query 1 (contracts/outcomes-and-signal.md): `REF2` must be listed with its reason.

| | Expected |
|---|---|
| Before | `200`, `Failed`, message "…inventory release could not be confirmed … Manual reconciliation may be required."; row `Failed \| Failed`; ORD-0008 `cancelled`; **no** error log, no metric; notification `Failed` |
| After | `200`, `RequiresReconciliation`, message saying the order change was confirmed and the stock release was not, and that the order was not reverted; row `Failed \| RequiresReconciliation \| restock_unconfirmed`; ORD-0008 `cancelled`; **exactly one** `order_action.reconciliation_required` at `Error` naming `REF2` and `restock_unconfirmed`, with no caller identity; the counter up by 1; notification `RequiresReconciliation`; query 1 lists `REF2 … restock_unconfirmed` |

### D4. A failing step, with an approval running through it (FR-020 bullet 4, SC-009, FR-013)

- **Setup.**
  ```bash
  b=$(pending ORD-0005)
  chat d4a "$ALICE" "Refund 10.00 on order ORD-0005"
  REF4=$(newref ORD-0005 "$b")
  T0=$(date -u +%FT%TZ)
  ```
- **Action.**
  1. `probe NexusOps.WorkflowOrchestrator poison`.
  2. Wait 3 s, then `decide d4b "$BOB" "$REF4" approve`, timed.
  3. Wait 60 s from `T0`.
- **Capture:**
  - the approval's code, time and outcome;
  - `arow $REF4`;
  - `order ORD-0005`;
  - `qdepth OrderActionExecution`, `qdepth OrderActionExecution_error` and `unacked OrderActionExecution`;
  - `refusals "$T0"`, quoting the first lines;
  - on the dashboard, how many times the orchestrator logged the execution of `REF4` (the executor's consume, or `order_action.completion_ignored`).

| | Expected |
|---|---|
| Before | repeating `access_refused`: `configure access to exchange 'MassTransit:Fault--NexusOps.Contracts.Messages:BeginOrderActionExecution--' … refused for user 'workflow-orchestrator'`, about every 20 s; the poison stays in `OrderActionExecution`, and there is no `OrderActionExecution_error`; the approval is delayed or returns `504` (record which), and `REF4`'s execution may be re-run with a later false or faulting completion (record what the row says) |
| After | `refusals` = 0; `OrderActionExecution_error` = 1 (the poison) and `OrderActionExecution` = 0; the approval returns `200`, `Executed`, inside 25 s; row `Completed \| Executed \| -`; ORD-0005 `refunded`, 10.00, executed **once**, with no `order_action.completion_ignored` for `REF4` |

### U (optional, after only). An action pending across the upgrade (FR-017)

`decide u1 "$BOB" "$REFU" approve` for the refund left pending at the end of the before run. Expected: `200`, `Executed`; row `Completed | Executed | -`.

### Checks after the drill (SC-008)

Grep the drill log, the probe output and the drill notes for `amqp://`, `Bearer`, `eyJ` (a JWT), `alice`, `bob` and the minted subjects. Only the `chat`/`decide` helper *names* and the step labels may mention alice or bob. No credential, token, subject or caller name may appear in any captured output. Record the `apphost.sh` exit and that every signalled process was resumed or restarted.
