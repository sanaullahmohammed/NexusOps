# Research: Approval Lifecycle

**Source.** This file condenses the design spike `spike032` (claude-opus-5-5, high; against master
`c8a253c`, 2026-12-23). Its full report is `NexusOps.worktrees/_handoff/032-spike.md` (Q1 to Q9), and
its corrections are in `_handoff/032-spike-review.md`. The spike's scratch code and transcripts are in
`_handoff/032-spike-scratch/`: a prototype of the sweep and the saga on the real EF repository, outbox
and domain consumers, against PostgreSQL 18.3 and `rabbitmq:4.3-management` (4.3.8) loaded with the
rights that `NexusOps.Messaging` generates.

While writing this plan I ran seven further checks (P1 to P7), and an eighth (P8) during
`/speckit-analyze`. All are kept in `_handoff/032-plan-checks/`.

**How each fact is marked.**
- **[run]**: verified by a spike experiment, cited by its transcript, by a plan check, cited as P*n*, or by
  T001, cited as V*n*.
- **[code]**: read from the code at `c8a253c`, with file and line.
- **[design]**: a plan decision not yet exercised.

The spec's Clarifications fixed five decisions: the expiry's notification and the amendment (D4), the
correction (D6), what the list shows (D8), where a rejection reason goes (D9) and the 24-hour window
(D3). The rest are plan-level, below. Where this plan departs from the spike, D18 says so and why.

## Current state (spike Q1, Q2)

**What can leave an action in a state for good**, at `c8a253c`:

| State | What moves it on | What strands it |
|---|---|---|
| `Validating` | `ActionValidationCompleted` only (`OrderActionSaga.cs:108`) **[code]** | a crash after the row is saved, then an outage longer than the request's 10 s time-to-live **[run]** `crash.txt` |
| `AwaitingApproval` | `ApproveOrderAction` past feature 025's checks (`:213`), or `RejectOrderAction` (`:254`) **[code]** | nobody decides (REL-3), or nobody knows the reference (QUA-9) |
| `Executing` | `OrderActionExecutionCompleted` only (`:118`) **[code]** | its execution message was set aside or purged (REL-12), or a crash after the approval is saved, then an outage longer than the approval's 25 s time-to-live **[run]** `crash.txt` |

**The crash case is worse than REL-12 says.** The saga publishes through the EF outbox. A publish made
while consuming a message is stored with that message, and only a redelivery of the same message sends
it. The bus outbox's delivery service does not. Once the original request has expired in the broker,
the stored `BeginOrderActionExecution` is never sent: it was still in the table 150 s and three
restarts later **[run]**. With an outage shorter than the time-to-live, the request is redelivered and
the action executes **[run]**.

**Other facts the design rests on:**
- `CurrentState` is a text column, so a new state needs no migration **[code]** (`OrderActionDbContext.cs:24`).
- A state that a `During(…)` clause does not name throws, the fault reaches AgentHost as
  `RequestFaultException`, and `ApprovalEndpoints.cs` catches only `RequestTimeoutException` (`:54`,
  `:94`), so the caller gets `500` **[code]**. A new state therefore needs its own clause for every
  message that can still arrive.
- `/reject` binds `reason` from the query (`ApprovalEndpoints.cs:81`), sends it, and the saga drops it
  (`OrderActionSaga.cs:254-275`) **[code]**. Feature 006's contract says it goes into the notification
  (`specs/006-approval-actions/contracts/order-action-tools.md:51`).
- notification-service logs any outcome string, and writes each log line as JSON
  (`amqpConsumer.ts:64-74`), so `Expired` needs no change there **[code]**. Its simulated email goes to
  operations (`:73`), not to the requester.
- Late messages were already a gap: a late `ActionValidationCompleted` faults in every state but
  `Validating` **[run]** P1.
- After a crash, a redelivered approval can send its execution message twice **[run]** `crash.txt`,
  actions C and D. That is harmless since feature 030, whose legs recognise a repeat, but no design here
  may treat one execution message as unique.

## D1. A sweep finds overdue actions, and the saga decides *(FR-002, FR-008, FR-014, FR-027)*

**Decision.** `OrderActionDeadlineSweep`, a hosted service in `OrderAction/`, makes a pass when the
orchestrator starts and then every `OrderAction:SweepIntervalSeconds` (default 15). One pass:
1. reads how many actions are waiting and since when, for the gauges (D10);
2. reads the references of the overdue actions, oldest first, at most 500;
3. publishes one internal `OrderActionOverdue(CorrelationId)` for each.

The saga receives that message on its existing endpoint, compares the action's own current deadline
(D2) with the clock, and ends the action or does nothing. The sweep never changes a row.

- **The message carries no deadline and no state**, so it cannot be read as the wrong one. A stale, early
  or repeated one does nothing. In the spike's race about 400 of them lost, and none was set aside
  **[run]** `race.txt`.
- **It publishes through the singleton `IBus`.** The scoped `IPublishEndpoint` goes through
  `UseBusOutbox()` (`ServiceCollectionExtensions.cs:42`), which stores the message until a `SaveChanges`
  that the sweep never makes, so it would send nothing, and silently **[code]**.
- **Every step is bounded.** A read gets 5 s: Aspire's EF Core client retries by default (its
  `DisableRetry` defaults to false), and with the database unreachable such a read was still retrying
  after 20 s, while a 5 s bound cut it at 5.0 s **[run]** P5. A publish gets 5 s, because a refused
  publish does not fail but waits for its token (028 D7). Both use `WaitAsync` and observe a late fault,
  as `BoundedReply` does.
- **A read that was given up keeps its scope until it ends.** P5's database refused the connection. One
  that accepts it and then hangs is worse: a read with a 5 s token ended only after 60 s. `WaitAsync`
  gave it up at 5.0 s, but disposing of the scope at that moment blocked for another 60 s and then threw
  `InvalidOperationException`. Disposing of it once the read had ended did neither. So the pass ends at
  its bound, and the scope goes when the read does **[run]** P8.
- **A failure ends the pass, not the sweep.** It is logged as `order_action.sweep_failed`, and the next
  tick starts again. An exception that left the service would stop the host, which is .NET's default,
  so only shutdown ends the loop.
- **At most 500 per pass.** The saga's endpoint also serves `/approve`, so a large backlog must not
  delay approvals. At the default interval that is 2,000 overdue actions a minute, oldest first. A
  larger backlog, on a first start after the upgrade for example, takes longer than FR-002's minute.
- **An index on (`CurrentState`, `RequestedAt`).** Ended actions are never deleted, and the query runs
  every few seconds. With 300,000 ended actions it took 22 ms without the index and 0.2 ms with it,
  reading only the open states **[run]** P3.
- **Two orchestrators** both sweep, so an action can get two messages. The saga acts on the first and
  ignores the second (D3).

**Rationale.** The table already is the schedule, so nothing has to be armed, kept in step or
backfilled. That is why the sweep also ends the actions that were stuck before the upgrade, which a
scheduled message cannot **[run]** `lifecycle.txt`. It adds no package, broker plugin or endpoint.

**Alternatives considered** (spike Q3):

| Alternative | Why not |
|---|---|
| MassTransit `Schedule` over Quartz on PostgreSQL | arms a deadline only when an action enters a state, so actions already stuck need a sweep anyway; adds three packages, about 11 tables and a scheduler endpoint with its own rights |
| RabbitMQ's delayed-message plugin | not in the broker image **[run]**; the spike's web search found no official release for 4.3, which I did not check again |
| A queue with a time-to-live and a dead-letter exchange | one queue per limit, whose time-to-live cannot be changed later; does not reach actions already stuck |
| The sweep updates the rows itself | bypasses the saga's optimistic concurrency and outbox, which are what make exactly one of a decision and an expiry win |

## D2. One policy holds the three deadlines *(FR-001, FR-007, FR-008, FR-014, FR-017)*

**Decision.** `OrderActionDeadlines`, a singleton with the settings (D11), a `TimeProvider` and the
moment the orchestrator started, is the only place that computes a deadline:

| State | Deadline |
|---|---|
| `AwaitingApproval` | `ApprovalExpiresAt`; for a row without one, `RequestedAt` plus the current window |
| `Executing` | the later of `DecidedAt` and the orchestrator's start, plus the execution limit |
| `Validating` | `RequestedAt` plus the validation limit |

An action is overdue from its deadline on (`now >= deadline`). The list shows it only before
(`deadline > now`), so the two never disagree. The saga, the sweep's query and the list all use this
policy. The database queries repeat its comparisons in SQL, and a test runs both over the same rows.

- **The start grace is in the saga as well as in the sweep.** The spike had it only in the sweep. A
  message published just before a crash and handled just after the restart would then end an executing
  action whose execution is still queued. With the grace in the policy, the saga ignores it **[design]**.
- **The clock is `TimeProvider`**, as elsewhere in this repository, so tests can move time. The six
  uses of `DateTimeOffset.UtcNow` in the saga move to it.

## D3. The expiry, and the gate that enforces it *(FR-001 to FR-005, FR-007, FR-024)*

**Decision.**
- **A new terminal state, `Expired`.** `DecidedAt` and the decider stay null, because nobody decided.
  `CompletedAt` is set. It is not `Rejected`, which a person does, nor `Failed`, which already has two
  meanings.
- **A stored deadline.** The nullable column `ApprovalExpiresAt` is set when the action starts waiting:
  that moment plus the window. A changed setting then moves only new actions. An action that was
  waiting before the upgrade has none, so its deadline follows the current window, counted from
  `RequestedAt`, until it expires. Expiring it stores the deadline that was used, so a later answer
  still names the same moment.
- **The gate checks the deadline first.** Handling `Approve` or `Reject` in `AwaitingApproval`, the saga
  compares the deadline with the clock before feature 025's checks. If it has passed, the saga expires
  the action exactly as the sweep would, and answers `Expired`. A message without a decider still faults
  first, as today: it is malformed, not a decision.
- **A new decision status, `Expired = 6`**, appended so that no number on the bus moves. It is answered
  in that case and for every later decision in state `Expired`, as a normal `200`.

**Why exactly one wins.** Both paths go through the saga's optimistic concurrency (`xmin`) and its
outbox, so the answer, the record and the notification commit together. The spike fired 200 approvals,
each with an expiry of its action. 48 were approved and 152 expired, 83 of those by the gate. In all
200 the approver's answer, the row, the number of executions and the single notification agreed
**[run]** `race.txt`; I recounted them from the raw rows.

**The gate alone protects** while the sweep is failing: with the sweep switched off, approving an
action past its deadline answered `Expired` **[run]** `lifecycle.txt`.

**Alternatives considered.** `409` or `410` for a late decision: those are kept for refusals that leave
the action pending, and here nothing is pending any more. Computing the deadline from the setting
every time: changing the setting would move a deadline an approver has already seen in the list.

## D4. The expiry's notification, and Principle III *(FR-006)*

**Decision.** One `NotificationRequested` with the outcome `Expired`, published in the transition. The
constitution was amended to 2.1.0 on 2026-12-23, before this plan: Principle III now exempts a
notification that only reports that a requested action ended without being executed. An action that
fails validation, or is ended by the validation limit, still sends none (D7).

**Rationale.** Feature 006 requires a notification for every terminal outcome of an action that reached
a human decision point (its FR-014). The spike gave another reason, that the requester would otherwise
never learn. That was wrong: notifications go to operations.

It is a minor version, not the patch the spike proposed, because it allows something the principle did
not.

## D5. The execution limit *(FR-008 to FR-011, FR-013)*

**Decision.** `OrderAction:ExecutionTimeoutSeconds`, default 120. When an executing action is overdue,
the saga records `RequiresReconciliation` with the new reason `execution_unconfirmed` and a
description that says what to check, in state `Failed`, as for feature 030's five reasons. The error
log, the counter, the notification and the first runbook query then cover it unchanged.

- **Why 120 s.** One execution takes at most three legs of 5 s, and the endpoint makes at most five
  attempts with 0.85 s of waiting between them: about 76 s **[code]**
  (`OrderActionExecutionConsumer.cs:30`, `WorkflowOrchestratorBus.cs:39`). 120 s is above that.
- **Why at least 30 s.** The limit must be longer than `/approve`'s 25 s (`AgentHostBus.cs:12`). The
  orchestrator cannot read AgentHost's constant, so the smallest valid setting is fixed at 30, and a
  test compares the two (FR-011).
- **The grace after a start** (D2). An execution message has no time-to-live, so after an outage it
  runs when the orchestrator returns. Without the grace, the first pass recorded an action as
  unconfirmed 0.7 s after the start, and its execution then completed **[run]** `crash.txt`, action D.
  With it, the real outcome was recorded and nothing was signalled **[run]** action C.
- **Nothing is sent to the approver**, and the stored reply address is cleared. A later decision gets
  `AlreadyDecided` with the outcome and the description, as for any ended action.
- **Nothing is executed again.** The saga only records.

**What the grace does not cover.** If the broker or the database is away for longer than the limit while
the orchestrator keeps running, the action can still be recorded as unconfirmed just before its real
result arrives. D6 repairs that. An orchestrator that never stays up for the length of the limit never
ends an executing action, and the runbook says so.

## D6. A late real result corrects the record once *(FR-012)*

**Decision.** While an action's reason is `execution_unconfirmed`, the first
`OrderActionExecutionCompleted` that arrives replaces the outcome, the description, the reason, the
prior status and `CompletedAt`. If the outcome is `Executed`, the action moves from `Failed` to
`Completed`. The saga logs `order_action.outcome_corrected` at `Warning` and publishes a second
notification with the real outcome. If the real outcome is itself `RequiresReconciliation`, it is also
logged and counted like any other, with its own reason.

The reason is then no longer `execution_unconfirmed`, so the next result is ignored and logged, as
feature 030 decided (its FR-013). No extra marker is needed.

**Rationale.** 030 ignores a repeated completion because the first one is the truth. Here the recorded
outcome is not a completion at all, only the lack of one, and the arriving message is the first real
one. The spike saw the correction work **[run]** `crash.txt`, action D.

The counter is not decremented, so an alert can outlive its cause. The runbook tells the operator to
read the record again before changing anything, and to wait while the execution's message is still
queued. If the real execution ran after a fix by hand, the order step would answer from its record and
the stock would be released a second time **[code]** (`OrderMutationOverlay.cs`,
`InventoryMutationOverlay.cs`).

## D7. The validation limit *(FR-014)*

**Decision.** `OrderAction:ValidationTimeoutSeconds`, default 30. An overdue `Validating` action ends as
`Failed` with no outcome. It is logged as `order_action.validation_expired` at `Warning`, sends no
notification, and its stored reply address is cleared: the requester's own wait ended after 10 s. A
later decision answers `NotFound`, as for any action that failed validation.

- 30 s is above the longest a validation takes: at most five attempts of one 5 s lookup, about 26 s
  **[code]** (`OrderActionValidationConsumer.cs:18`).
- **A late validation result is ignored**, in every state but `Validating`, and logged as
  `order_action.validation_ignored`. Today it throws, is retried and ends in the error queue **[run]**
  P1. The prototype had the same gap.
- No limit is checked when a validation result arrives in `Validating`. A slow one still counts until
  the sweep has ended the action.

## D8. The pending list *(FR-015 to FR-020)*

**Decision.** `GET /api/approvals?status=pending`, under the `approver` policy, sends the request
`ListPendingOrderActions(Caller)` and returns the answer `PendingOrderActionList(Items, TotalPending)`.
A consumer in `OrderAction/` reads the rows with `AsNoTracking` and answers. Contract:
[contracts/approval-endpoints.md](contracts/approval-endpoints.md).

- **The orchestrator decides `cannotApprove`.** It compares the caller with the requester by
  `CallerIdentity.IsSameCaller`, through the same helper that the approval gate uses, and returns only
  `own_request`, `requester_unknown` or null. No issuer or subject travels back.
- **Cap and total.** The consumer reads 51 rows. If it gets 50 or fewer, that is also the total.
  Otherwise it counts, and answers the first 50 with a total of at least 51, even if some were decided
  between the two reads.
- **Three ways to fail, none of which looks like an empty list.** No answer within 5 s is a `504`. A
  fault from the orchestrator is a `503`. A missing or unsupported status is a `400` that names
  `pending`.
- **`status` must be exactly `pending`.** A repeated parameter arrives as `pending,x` and is refused
  **[run]** P4.
- **The trust class is human authority**, because the request states who the caller is, so only
  `agent-host` may send it (D13). A domain service that could send it could read every pending request.
- **It is not a tool.** `ToolNames` and the agent's tool list do not change.

**Alternatives considered.** Letting AgentHost read the database: Principle IV, and it has no database
today. Returning the requester's identity for AgentHost to compare: against FR-020. Paging: out of
scope, and the total makes a cut-off list honest.

## D9. The rejection reason *(FR-021 to FR-024)*

**Decision.** The saga stores the reason in the new nullable text column `RejectionReason`, in the same
transition as the decider, and adds it to the rejection's notification. The approver's own answer does
not change.

- **The limit is the endpoint's**: more than 500 characters is a `400` that names `reason`, sent before
  anything goes on the bus. Characters are counted as .NET counts a string, so an emoji is two. Every
  reason within the limit fits in the address, whatever its characters **[run]** P7.
- **The saga does not shorten it**, because FR-022 forbids a silent cut and an older AgentHost has no
  limit. The column is therefore `text`, not the spike's `varchar(500)`.
- **A blank reason is stored as null.** Any other is stored as sent, untrimmed.
- **A NUL character is refused with a `400`.** `?reason=a%00b` reaches the handler with the NUL in it,
  and PostgreSQL cannot store it, so the rejection would fail in the saga **[run]** P4. Line breaks and
  other text are stored as sent.
- **It stays a query parameter** (Clarifications). OpenTelemetry's ASP.NET Core instrumentation 1.21.0
  redacts query values by default, and AgentHost's log level hides ASP.NET Core's request log, which
  would show them (`Microsoft.AspNetCore: Warning`) **[code]**. A proxy in front could still log them,
  and notification-service logs the notification. The documentation says so (FR-036).

## D10. Signals *(FR-025, FR-026, FR-029, SC-007)*

**Decision.** On the existing meter `NexusOps.WorkflowOrchestrator.OrderAction`: the counter
`nexusops.order_action.expired`, and the gauges `nexusops.order_action.pending` and
`nexusops.order_action.pending.oldest_age`. Six log events. All are listed in
[contracts/settings-and-signals.md](contracts/settings-and-signals.md).

- **The gauges count what the list shows**: actions that can still be decided. The sweep refreshes them
  before it publishes, so they keep working while the bus is away.
- **A failed read reports nothing.** Until the first read, and after a failed one, the gauges give no
  measurement, so an outage never looks like an empty queue. An empty queue gives `0` **[run]** P6.
- **The age is computed when the metric is collected**, from the stored time of the oldest request, so
  it keeps growing between passes.
- With two orchestrators both report the same queue. Take the maximum, not the sum.
- **The logs are at-least-once.** A saga that is retried after a concurrency conflict logs again: 160
  expiry lines for 152 actions in the race **[run]**. The notifications are rolled back with the
  transaction, so they were sent once each.
- No event or tag carries a name, a subject, a request's reason or a rejection reason.

## D11. Settings *(FR-011, FR-028)*

**Decision.** Section `OrderAction`, options `OrderActionLifecycleOptions`, validated at start like
`BusReplies`: every bad key is named, and its value is not repeated.

| Key | Default | Valid |
|---|---|---|
| `ApprovalWindowMinutes` | 1440 (24 h) | 1 to 43200 (30 days) |
| `ExecutionTimeoutSeconds` | 120 | 30 to 3600 |
| `ValidationTimeoutSeconds` | 30 | 15 to 600 |
| `SweepIntervalSeconds` | 15 | 1 to 30 |

**The interval is capped at 30 s**, not the spike's 300, because FR-002 and SC-003 promise that an
action ends within a minute of its deadline, and that must hold for every valid setting. The spike also
required the interval to be below both limits. That is not needed: an action ends at most one interval
after its limit, whatever the two values are.

**The validation limit is at least 15 s**, because the requester waits 10 s for the answer
(`OrderTools.cs:35`), and an action must not be ended while someone still waits for it.

The settings are registered inside `AddOrderActionSaga`, which now takes the configuration, so
`Program.cs` does not change.

## D12. What a crash can still lose *(FR-006, FR-012, FR-027)*

A message that is redelivered after a crash also sends whatever its first run had stored in the
outbox. So a crash between the commit and the sending repairs itself if the triggering message
outlives the outage:

| Triggering message | Time-to-live | If the outage is longer |
|---|---|---|
| `OrderActionOverdue` | 1 hour, set by the sweep | the notification of that expiry or limit is lost |
| `ApproveOrderAction` | 25 s | an expiry's notification is lost, if the gate made it; an approval's execution is lost, and D5 ends the action |
| `RejectOrderAction` | 5 s | the rejection's or the expiry's notification is lost |
| the orchestrator's own events | none | nothing |

**Decision.** `OrderActionOverdue` lives for one hour. The spike used twice the interval, to drop stale
messages, but staleness does no harm (D1), and a longer life lets redelivery finish a notification.
The limit only stops the queue from growing without end while nothing consumes it.

**Residual risk, stated.** A crash inside that window of milliseconds, followed by an outage longer than
the triggering message's time-to-live, loses one notification. The record is right either way, and the log
line is written before the commit. For a rejection the same is true today.

## D13. Bus rights *(FR-031)*

**Decision.** Two routes and one response type join `BusDeclaration`:

| Type | Class | Publisher | Consumed at |
|---|---|---|---|
| `OrderActionOverdue` | internal | workflow-orchestrator | `OrderActionSagaState` |
| `ListPendingOrderActions` (request) | human authority | agent-host | `PendingOrderActions` (new endpoint) |
| `PendingOrderActionList` | response | sent to the requester's own reply endpoint | none |

- `agent-host` gains configure and write on the request's exchange. `workflow-orchestrator` gains its
  own new exchange, its new endpoint with that endpoint's `_error` and `_skipped` pair, and configure
  and read on the request's exchange. No other participant gains anything. The rights snapshot shows it.
- The new endpoint comes from `ConfigureEndpoints`, so feature 030's callback already sets
  `PublishFaults = false` on it.
- The prototype ran with generated rights that included `OrderActionOverdue`, and the broker refused
  nothing **[run]**. The list's route was not in the prototype, so T001 ran it on its own before the
  implementation: `agent-host` got its answer, a request without a caller came back as a fault and is in
  `PendingOrderActions_error`, and only `order-service`'s request was refused **[run]** V1.

## D14. Rolling upgrade and rollback *(FR-032)*

**Deploy in this order:**
1. **The broker definitions.** Strictly first. Without the new rights the saga's endpoint cannot bind
   `OrderActionOverdue`, does not start, and the bus reports `Unhealthy` (028's findings). The new
   rights do nothing until something uses them.
2. **The orchestrator.** Stop the old one before starting the new one. It migrates at start.
3. **AgentHost.**

The domain services and notification-service do not change. The AppHost does all of this in one start.

| Mix | Behaviour |
|---|---|
| new orchestrator, old AgentHost | Works. An expired action's status shows as the number `6`, with the right text beside it **[run]** P2. No list. A reason has no length limit, and is stored as sent. |
| old orchestrator, new AgentHost | The list answers `504`, never an empty list. Everything else is as before. |
| old and new orchestrator side by side | **Avoid.** The old one can approve an action past its deadline, faults on a row in `Expired` **[run]** P1, drops rejection reasons, and sets `OrderActionOverdue` aside as skipped **[run]** V3. |

**Actions open at the upgrade** end by the rules above:
- waiting, and older than the window: they expire at the first start, each with its own notification.
  To keep them, set a longer window before the upgrade;
- waiting, and younger: they can be decided until `RequestedAt` plus the window;
- executing: they get the full limit from that start, then end as unconfirmed, or with their real result;
- validating: they end as failed at the first pass.

**Rollback.**
- **Actions already expired stay expired and can never execute.** The old saga does not know the state:
  a decision on one faults (`500`) and changes nothing **[run]** P1. To get a readable answer, set them
  to `Failed`, and the old version answers `NotFound` **[run]** P1. `contracts/bus-and-upgrade.md` has
  the statement.
- Waiting actions stop expiring, and executing ones are no longer ended.
- An action recorded as `execution_unconfirmed` stays so. The old version ignores a late result.
- The two columns, the index and the new queue do no harm. The old version ignores them.

## D15. Tests *(FR-033, FR-034, SC-001, SC-002, SC-005, SC-009)*

Offline, in `NexusOps.Tests`: the deadline policy, the saga on the in-memory harness with a clock the
test moves, the sweep and the list consumer with a fake reader, the queries over objects, the
endpoints on the existing test host, the settings, and the bus declaration. The full map is in
[quickstart.md](quickstart.md) §2.

- **Queries.** They are static functions over `IQueryable`, so a test can run them over a list. A second
  test translates them with `ToQueryString()`, which needs no database **[run]** P3.
- **The migration.** `HasPendingModelChanges()` also needs no database **[run]** P3, so a test can say
  when the model and the migration disagree.
- **The reader is an interface**, `IOrderActionReader`, with one implementation, as `ISessionListStore`
  is. Without it, the sweep's recovery from a database outage (FR-027) could only be tested on Docker.

On the real bus, in `NexusOps.IntegrationTests`: FR-034's five cases, with the check interval at 1 s
and the execution limit at 30 s, and deadlines moved by SQL. The spike's first two races were invalid
because all approvals fell on one side of the deadline, so the test spreads the deadlines over the time
in which it sends the approvals, and fails if either side is empty.

## D16. Constitution and stack check

- **I, II.** The agent, its prompt and its nine tools do not change.
- **III (2.1.0).** An approval past its deadline no longer executes, which strengthens the gate. The
  expiry's notification uses the exception that 2.1.0 added. Every other notification still follows a
  decision, the correction's included, which follows the approval.
- **IV.** The list and the overdue message go over AMQP. No service gets another's database.
- **V (2.0.0).** Everything that names an order action sits in the saga's folder, the approval
  endpoints, the bus registrations or `NexusOps.Contracts`. `NexusOps.Messaging`,
  `NexusOps.ServiceDefaults`, `AppHost.cs` and both `Program.cs` files do not change.
- **VI.** New logs and metrics, no new service, health checks unchanged.
- **Stack.** No new package.

## D17. Out of scope, and the register

- **Out of scope** (spec, Assumptions): sending a lost execution again (REL-1), an endpoint to
  reconcile, reminders, a window per kind of action, paging, a user interface, telling the requester.
- **After the merge**, on a plain-git branch: REL-3, REL-12, QUA-9 and QUA-11 marked fixed, with what
  this feature leaves out: a lost execution is reported but not repaired, and D12's residual risk.
  ISSUES.md does not change in this pull request.

## D18. Where this plan departs from the spike

| Topic | Spike | This plan | Why |
|---|---|---|---|
| Start grace | in the sweep only | in the policy that the saga uses too | a message from before a crash could end an action right after the start (D2) |
| Check interval | 1 to 300 s | 1 to 30 s | the one-minute promise must hold for every valid setting (D11) |
| `RejectionReason` | `varchar(500)`, shortened by the saga | `text`, never shortened | FR-022 (D9) |
| Life of `OrderActionOverdue` | twice the interval | 1 hour | redelivery can then finish a notification (D12) |
| Principle III | a patch | a minor version | it allows something new (D4) |
| Late validation result | not handled | ignored and logged | it would end in the error queue (D7) |
| Late result that itself needs reconciliation | logged as corrected only | also signalled as such | FR-012 (D6) |
| A fault while listing | not covered | `503` | SC-005 (D8) |
| Index | "can follow if needed" | in the migration | measured (D1) |
| Clock | `DateTimeOffset.UtcNow` | `TimeProvider` | tests (D2) |

## Evidence

| Id | Where | Shows |
|---|---|---|
| `race.txt`, `race-*.txt` | `032-spike-scratch/t/` | 200 approvals against 200 expiries, one winner each |
| `lifecycle.txt`, `orch-life*.log` | same | a restart across a deadline, actions stuck before the upgrade, the gate with the sweep off |
| `crash.txt`, `orch-c*.log` | same | crashes after the commit, short and long outages, the start grace, the correction |
| `smoke.txt` | same | an approval executed, and a rejection's reason stored |
| P1 | `032-plan-checks/checks-harness.cs` A | the old saga on an expired row, and on one set to `Failed`; a late validation result |
| P2 | same, B | an unknown decision status reaches HTTP as a number |
| P3 | same, C; `checks-postgres.cs` 2; `index.sql` | the queries translate offline and run on PostgreSQL; the index |
| P4 | `checks-harness.cs` D; `checks-postgres.cs` 1 | what a query-string reason and status can contain |
| P5 | `checks-postgres.cs` 3 | a read with the database unreachable, bounded and not |
| P6 | `check-gauge.cs`; `checks-postgres.cs` 4 | a gauge with no reading; the test harness starts hosted services |
| P7 | `check-request-line.cs` | how long a rejection reason in the address can be |
| P8 | `check-hanging-read.cs` | a read on a database that hangs: its token, giving it up, and disposing of its scope |
| V1 to V3 | `032-verify/verdict.md` | T001: the list's route under the generated rights, the test fixture's settings, an old orchestrator that receives the new message |

The broker refused nothing in any spike run: three transcripts end with `refused=0`, and the crash run
was checked by hand. No spike or plan check used a real credential.
