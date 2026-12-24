# Implementation Plan: Notification Service

**Branch**: `039-notification-service` | **Date**: 2026-12-24 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/039-notification-service/spec.md`, clarified 2026-12-24.

## Summary

This closes ISSUES.md REL-13, REL-14, QUA-5 and QUA-14 ([research.md](research.md)):

1. **Keeping (D1, D2, D5).** The service copies an unreadable notification to a queue of its own, `…_error`, and acknowledges the original only
   after the broker has confirmed the copy. A missing value now counts as unreadable.
2. **Recovery (D3, D4).** Every way to lose the subscription ends in one place: unhealthy, logged, the connection closed, a growing delay, and
   everything declared again.
3. **Tests (D6).** `node:test` in the present CI job, and one captured message that both sides are compared with.
4. **Seed data (D8).** ORD-0011 is corrected, and a test compares every seed line.

There is no new package, project, setting, message type or migration. One participant gains one name in its broker rights.

**One decision differs from the register.** REL-13 proposes a rule in the broker's setup. In the trial, that rule lost the notification
without a sign when its destination was missing. With the service doing it, the original stayed in the queue (D1).

## Technical Context

**Language/Version**: TypeScript 7 on Node 24 (run directly, no build step); C# 14 / .NET 10.

**Primary Dependencies**: amqplib 2.4.4 and MassTransit 8.5.13, unchanged.

**Storage**: none. Kept notifications are in a durable RabbitMQ queue.

**Testing**: `node:test` (new), `NexusOps.Tests` (xUnit), the integration suite once, and a live check with the real AppHost.

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set with one Node.js service, orchestrated by Aspire.

**Performance Goals**: receiving again within 10 s after the queue was deleted (SC-003), and within 60 s after a refusal ends (SC-004). The
service's tests take less than 30 s (SC-007).

**Constraints**:
- the existing queue is declared exactly as today (FR-026);
- the notification message does not change;
- the log holds no content of an unreadable notification and no credential.

**Scale/Scope**: 1 new and 8 changed production files and the CI workflow, 3 new test files in Node and 2 in .NET, with 1 captured message.

No NEEDS CLARIFICATION remains.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Checked against version 2.1.1.

- [x] **I. Cognition/Durability boundary.** Not touched.
- [x] **II. Curated tool boundaries.** Not touched.
- [x] **III. Approval-gated side effects.** No new mutation. A person returning a kept notification only completes one that was already due.
- [x] **IV. Message-driven integration.** Strengthened: this queue now has a place for failed messages, as the principle asks. The service still
  reads MassTransit's format over AMQP.
- [x] **V. Domain isolation.** `RightsGenerator` in `NexusOps.Messaging` changes by a general rule for raw AMQP clients and names no
  domain concept. The rest is outside the core.
- [x] **VI. Observability first.** The log stays structured JSON. The health check stays, and now tells the truth about receiving.

**Tech Stack.** Unchanged. **Development Workflow.** The branch was created with `/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass.

## Project Structure

### Documentation (this feature)

```text
specs/039-notification-service/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md
├── contracts/
│   ├── broker-and-rights.md     # queues, rights, upgrade and rollback
│   └── service-behaviour.md     # health, log events, how a message is kept
├── checklists/requirements.md
└── tasks.md                     # /speckit-tasks
```

### Source code (repository root)

```text
notification-service/
├── src/notification.ts                # NEW: reading and checking one message
├── src/amqpConsumer.ts                # one attempt, one way to end it, keeping
├── src/healthServer.ts                # healthy only while receiving
├── src/index.ts                       # the renamed calls
├── test/                              # NEW: three test files, brokerStandIn.ts, fixtures/notification-requested.json
└── package.json, tsconfig.json        # npm test; the type check covers test/
NexusOps.Messaging/BusTopology/RightsGenerator.cs   # the _error name for a raw client
NexusOps.Contracts/Bus/BusDeclaration.cs            # its comment
NexusOps.OrderService/Data/OrderStore.cs            # ORD-0011
NexusOps.Tests/Bus/, NexusOps.Tests/Orders/         # quickstart.md section 2
.github/workflows/ci.yml                            # npm test in the notification-service job
README.md, CLAUDE.md
```

**Structure decision.** No new project. `AppHost.cs` does not change: it already loads the generated rights.

## Design notes

- **The tests use a stand-in for amqplib** that raises the events seen in the trials. `connect` is passed in, so the real loop runs in the tests.
- **The captured message is made by the .NET test's own code path,** not typed by hand.
- **Renamed log events.** `notification.parse-failed`, `amqp-consumer.connection-error` and `amqp-consumer.connection-closed` are replaced.
  Nothing in the repository reads them. README.md and CLAUDE.md name the new ones.
- **If keeping fails again and again,** for example because a right was taken away, the service does not receive at all. This is on purpose:
  it is unhealthy and says why, instead of losing messages.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| A. Rights and contract [P] | the generator, its tests, the captured message and its .NET test | none |
| B. Service [P] | reading, the loop, keeping, health, their tests, `npm test` in CI | the captured message from A |
| C. Seed data [P] | ORD-0011 and the comparison | none |
| Integration | all suites, each fix undone once (SC-006), the integration suite once | A, B, C |
| Live check | quickstart.md section 3, before and after | Integration |
| Docs | README.md with the return procedure, CLAUDE.md, `summary.md`, a draft of the register text | Live check |

The three streams are small and share no file, but B needs the file from A, so one person can do them in this order.

## Complexity Tracking

No gate is violated, and nothing needs a justification.
