# Feature Specification: Trust Between Services and the Message Bus

**Feature Branch**: `028-bus-trust`

**Created**: 2026-12-10

**Status**: Draft (clarified 2026-12-10)

**Input**: User description: "Close ISSUES.md SEC-6. Since feature 025 the approval saga trusts the requester and decider identities carried on bus messages, but every service connects to RabbitMQ with one shared credential, so any process holding it can forge an approval with any decider, forge a request with any requester, and (the design spike found, verified on a scratch broker) publish the saga's own execution and compensation commands straight to the order and inventory services, refunding or cancelling an order with no approval, saga or audit record at all. It can also read other services' queues and delete or rebind topology. This feature gives each bus participant its own broker identity with least privilege, so that only the agent host can submit action requests and approval decisions, only the workflow orchestrator can issue execution and compensation commands, only the intended consumers can read each service's messages, and no participant can reroute, delete or read around those rules; the normal chat, approval and investigation flows keep working end to end. A refused publish must not fail silently (the spike found MassTransit retries it with the bus still reporting healthy). The design spike's research is at /home/sleipnir/projects/NexusOps.worktrees/_handoff/028-bus-trust-spike.md; the mechanism (broker permissions, signing, etc.) is a plan-level decision, and the spec stays mechanism-agnostic. Branch 028-bus-trust already exists (created by /speckit-git-feature)."

## Context

Feature 025 made every chat and approval call come from an authenticated caller, recorded who requested and who decided each approval-gated action, and refused self-approval. Those identities reach the workflow inside messages on the message bus, and the workflow trusts them as they arrive.

ISSUES.md SEC-6 (high) registers the consequence: every service connects to the bus with one shared credential, which also has full administrative rights. Anything holding that credential can publish any message, read any queue and change the bus's routing. A design spike confirmed this from the code, and live on a scratch broker. Ranked by harm:

1. **Mutations with no approval at all.** The order and inventory services act on the workflow's own execution and compensation commands without checking who sent them. A forged execution command refunds or cancels an order, a forged compensation command sets any order to any status, and a forged restock credits stock to any product. None of these leaves a workflow record, a requester or a decider. This is worse than the gap SEC-6 names, and it breaks Constitution Principle III's rule that every mutation arrives from a saga.
2. **Administrative control of the bus.** Any holder can delete or rebind routing, so messages are silently lost, purge queues, or create new bus users.
3. **Forged identities.** A forged approval with any decider executes a pending action, and the durable record names a decider who never decided. A forged request attributes an action to someone who never asked for it. Together, one actor can pass the two-person check alone.
4. **Forged workflow events and notifications.** A forged "execution completed" event makes the workflow record an outcome that never happened, and a forged notification tells a customer something false.
5. **Reading other services' traffic.** Requests and decisions carry caller identities, order identifiers and amounts.

This feature gives each bus participant its own identity on the bus, with only the rights its role needs. Only the agent host submits action requests and approval decisions. Only the workflow orchestrator issues execution, compensation and notification commands. Each participant reads only the messages addressed to it, and none can reroute, delete or administer the bus. The normal flows keep working end to end.

**What** establishes trust was decided in Clarifications: each participant's rights on the bus alone, with no message signing. **How** those rights are expressed and provisioned is a plan-level decision. The design spike's findings become this feature's `research.md`. The requirements below stay mechanism-neutral. Clarifications records the user's five decisions. Assumptions lists them with the defaults kept without a separate decision.

## Clarifications

### Session 2026-12-10

- Q: How is the identity on a message trusted: bus rights alone, the agent host signing the requester and decider, or the caller's token travelling with the message? → A: Bus rights alone. The residual risk, that anything holding the agent host's own credential can state any identity, is documented in SEC-6's closing note. Signing and token forwarding are recorded in `research.md` with what would trigger them.
- Q: Which messages are locked to a single publisher: every message type, only the agent host's requests and decisions as SEC-6 literally reads, or every type except notifications? → A: Every message type has exactly one permitted publisher. That includes the workflow orchestrator's execution, compensation and restock commands and customer notifications, and every internal event and reply.
- Q: Are the domain services' HTTP reads in this feature: out, as a new register entry; in, with client-credential tokens; or in, documented as internal-only? → A: Out of this feature. They are anonymous reads of seed data with no mutation, so the gap is confidentiality, not integrity. A new register entry, SEC-8 (`medium`), records it and the options.
- Q: Is the workflow orchestrator's bounded reply fixed in this feature, or registered separately? → A: In this feature. A reply the workflow cannot deliver gives up within a few seconds, is logged, and does not block other messages; the action's outcome is still recorded. This feature creates the conditions for the hang: reply addresses stored before the upgrade, and least-privilege rights.
- Q: The order service's compensation consumer sets any status it is sent. Is that fixed in this feature, registered, or left? → A: Out of this feature, as a new `low` register entry linked to REL-5. Once only the workflow orchestrator can send the command (FR-004), the hazard is latent rather than open, and fixing it would change consumer behaviour and the command's meaning, which FR-010 rules out here.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Only the workflow can make a domain service change data (Priority: P1)

An operator relies on every refund, cancellation, restock and status reversal having gone through the approval workflow. A process that is not the workflow orchestrator, whether a compromised service, a misconfigured one, or someone holding another service's bus credential, sends an execution, compensation or restock command straight to the order or inventory service. The bus refuses it, and nothing changes.

**Why this priority**: It is the highest-ranked threat: a mutation with no approval and no trace. Every other control in this feature, and feature 025's approval gate itself, is moot while it stands.

**Independent Test**: Against a real bus started by the integration test harness, with each participant's own credential: publish an execution command as the order service, and as the agent host. Both are refused, the target order is unchanged, and no consumer receives the message. The same command sent by the workflow orchestrator during a normal approved refund is delivered and executed.

**Acceptance Scenarios**:

1. **Given** any participant other than the workflow orchestrator, **When** it publishes an execution, compensation or restock command, **Then** the bus refuses it, and the order and inventory data are unchanged.
2. **Given** the same participant, **When** it tries to reach the same consumer another way, such as routing the message directly to the consumer's queue or binding routes of its own, **Then** that is refused too.
3. **Given** an approved refund or cancellation, **When** the workflow orchestrator issues its execution commands, including a compensation after a confirmed failure, **Then** they are delivered and executed as today.
4. **Given** any participant other than the workflow orchestrator, **When** it publishes a customer notification, **Then** the bus refuses it, and no notification is sent.

---

### User Story 2 - Only the agent host can request or decide an action (Priority: P1)

An auditor reads "requested by alice, approved by bob" on a refund and needs it to be true. The agent host is the only participant that authenticates callers, so it must be the only one that can put a requester or a decider on the bus. A forged approval, rejection, refund request, cancellation request or investigation request from any other participant is refused, and the pending action is untouched.

**Why this priority**: It is SEC-6 as written. Feature 025's separation-of-duties check is only as sound as the identities it compares.

**Independent Test**: On the real bus, alice requests a refund through the agent host. Publishing an approval for that reference as the order service is refused: the action stays pending, and no decider is recorded. Bob then approves through the agent host, and the refund executes with requester alice and decider bob. Forged requests and rejections from other participants are refused the same way.

**Acceptance Scenarios**:

1. **Given** a pending action, **When** a participant other than the agent host publishes an approval or rejection for it, **Then** the bus refuses it, the action stays pending, and its record gains no decider.
2. **Given** a participant other than the agent host, **When** it publishes a refund, cancellation or investigation request, **Then** the bus refuses it, and no action or investigation is created.
3. **Given** a caller of the agent host, **When** they chat, request an action, approve or reject, **Then** everything behaves as today, including feature 025's refusals of self-approval and of approving an action with no recorded requester.

---

### User Story 3 - Each service reads only its own messages and cannot change the bus (Priority: P2)

An operator needs a compromised or buggy service to be contained. Each participant can read only the messages addressed to it, and can create or remove only its own routing. No participant holds administrative rights over the bus.

**Why this priority**: It closes the confidentiality and routing threats, and stops a single compromised service from granting itself everything back. It ranks below Stories 1 and 2 because those cover the integrity of data and decisions directly.

**Independent Test**: On the real bus, as the order service: attempt to subscribe to the approval decisions, read the workflow's queue, delete or rebind another participant's routing, and create a bus user. All are refused. The order service still receives its own commands and requests.

**Acceptance Scenarios**:

1. **Given** a participant, **When** it tries to read or subscribe to messages addressed to another participant, **Then** the bus refuses it.
2. **Given** a participant, **When** it tries to delete, purge or rebind routing or queues that belong to another participant, **Then** the bus refuses it.
3. **Given** a participant, **When** it tries to administer the bus, such as creating users or changing permissions, **Then** the bus refuses it.
4. **Given** a participant that sends requests and awaits replies, **When** a reply is due, **Then** only the participants that serve those requests can deliver a reply to it.

---

### User Story 4 - A refused or misconfigured participant is visible, and never stalls the workflow (Priority: P2)

A developer adds a message type, or an operator deploys with a wrong permission. The spike found that a refused publish is retried silently while the service still reports healthy, so the failure would surface only as a timeout far from its cause. After this feature, every refusal is logged where an operator would look, naming who was refused, for what, and on what. A caller waiting on a refused request gets an error, not a hang. And a reply the workflow cannot deliver is dropped and logged instead of tying up the workflow.

**Why this priority**: Least privilege makes this failure mode common, because every missing grant becomes one. Without this story, the feature would trade a security gap for an operability gap.

**Independent Test**: Offline: an automated check fails when a message type has no permitted publisher or more than one, or when the permitted set disagrees with what each service actually publishes and consumes. On the real bus: a refused publish produces a log entry naming the participant, operation and resource. Offline with the in-memory harness: a workflow reply to an address it may not deliver to completes within a bounded time and is logged, and the workflow processes its next message.

**Acceptance Scenarios**:

1. **Given** a participant whose publish or subscription is refused, **When** the refusal happens, **Then** a log entry names the participant, the operation and the resource, both at the bus and in the refused service.
2. **Given** a caller of the agent host whose request is refused on the bus, **When** they wait, **Then** they receive an error response within the existing timeout, as they do today when the workflow does not answer.
3. **Given** a reply the workflow orchestrator may not deliver, **When** it tries, **Then** it gives up within a bounded time, logs the dropped reply, and continues processing other messages.
4. **Given** a message type added to the code without a permitted publisher, **When** the automated tests run, **Then** they fail and name the message type.

---

### Edge Cases

- **An action pending from before this feature**: it stays approvable through the agent host. Its stored reply address may belong to the agent host's previous connection. If the workflow cannot deliver that reply, the approval still executes, and the undelivered reply is dropped and logged, not retried forever (FR-011).
- **A participant restarts**: it reconnects with its own identity and gets a new reply address of its own. Requests in flight across the restart behave as today.
- **A process holding the agent host's own credential**: it can still submit requests and decisions with any identity, because the agent host is the participant trusted to state identities. This residual risk is documented, not closed (Clarifications).
- **Routing around the rules**: publishing to a consumer's queue directly instead of to the message's own route, publishing through the bus's default routing, binding one route to another, or tapping a message by binding a private queue to it. Each is refused like a direct publish.
- **A message with no subscriber**: today, publishing to a route with no subscribers succeeds silently. Because no participant can remove another's subscriptions after this feature, routing cannot be silently cut by another service.
- **The notification service**: it is not a .NET service and connects differently, but it gets its own identity and rights like every other participant: it may read only notifications and publish nothing.
- **The integration test harness**: it acts as the agent host on the bus, with the agent host's rights, and also proves the refusals.
- **An existing local bus volume**: the first run after upgrading creates the participants' identities with no manual step, and the existing data stays usable.
- **The bus administrator credential**: it still exists, held by the environment's operator and the local orchestration tooling, never by a service.
- **A participant's credential is rotated**: only that participant is affected. How rotation is carried out in production is documented, not automated.
- **The domain services' HTTP reads**: unchanged and still anonymous. They expose no mutation, and are registered as SEC-8 (Clarifications).

## Requirements *(mandatory)*

### Functional Requirements

**Identity on the bus**

- **FR-001**: Each bus participant MUST connect with its own identity: the agent host, the workflow orchestrator, the order service, the inventory service, the product service and the notification service. No two participants MAY share one.
- **FR-002**: No participant MAY hold administrative rights over the bus. The administrator identity MUST remain available to the environment's operator and the local orchestration tooling only.
- **FR-003**: Each participant's connection MUST be identifiable at the bus as that participant, so that the bus's own logs and connection list name it.

**Who may publish**

- **FR-004**: Every message type the system publishes or sends, other than a reply to a request, MUST have exactly one permitted publishing participant, and the bus MUST refuse it from any other. Replies are governed by FR-006. In particular:
  - action requests, approval decisions and investigation requests: the agent host only;
  - execution, compensation and restock commands, and customer notifications: the workflow orchestrator only (Clarifications);
  - the workflow's internal commands and events, investigation findings included: the workflow orchestrator. The domain services publish no message type; they only reply to the orchestrator's requests (FR-006).
- **FR-005**: Refusal MUST hold however the publish is attempted: to the message's own route, directly to another participant's queue, through the bus's default routing, or by binding routes together. One case is accepted and documented, not refused: a participant writing into its own queue. It gains nothing it does not already hold.
- **FR-006**: A reply to a request MUST be deliverable only by the participants that serve that request, and only to the requesting participant.

**Who may read and change routing**

- **FR-007**: Each participant MUST be able to read only the messages addressed to it: its own queues and its own reply address. Subscribing to another participant's messages, or tapping a message type by binding a queue of its own, MUST be refused.
- **FR-008**: Each participant MUST be able to create, change and remove only what it uses: its own queues (the retry and error queues the system already uses for it included), its own reply address, and the routes of the message types it publishes or consumes. Deleting, purging or rebinding any other queue or route MUST be refused. Removing a route it uses can only disrupt a flow it already takes part in, never forge a message. That is accepted and documented.

**Behaviour that must not change**

- **FR-009**: Every existing flow MUST work end to end as today: chat on the direct path; the investigation workflow, including a degraded result; refund and cancellation requests; approval, rejection, execution and compensation; feature 025's self-approval and unknown-requester refusals; and notifications on every terminal outcome that follows a human decision. Delivery guarantees, retries and dead-lettering MUST be unchanged.
- **FR-010**: The message contracts and the workflow's durable records MUST NOT change for this feature. An action pending from before the upgrade MUST remain approvable and rejectable through the agent host.

**Failure visibility and bounded replies**

- **FR-011**: Every reply the workflow orchestrator sends, to a stored reply address or to the request it is handling, MUST give up within a bounded time if it cannot be delivered. That time is configurable and defaults to five seconds. The orchestrator MUST then log the dropped reply and stay free to process other messages, and the action's own outcome MUST still be recorded (Clarifications). The log names the action's reference and the reply's destination, never a requester's or decider's identity.
- **FR-012**: Every refused publish, subscription or routing change MUST be logged by the bus, naming the participant, the operation and the resource. The refused service MUST also log it, and MUST NOT report it as success.
- **FR-013**: A caller of the agent host whose request is refused on the bus MUST receive an error response within the existing request timeout. They MUST NOT wait indefinitely or receive a success.
- **FR-014**: A participant whose own receive endpoints are refused MUST have its bus health check report unhealthy, as it does today when its bus connection fails. Readiness MUST NOT change. The workflow orchestrator includes the bus in readiness, so it becomes unready. The domain services exclude the bus from readiness by design, so that a bus fault does not take their HTTP reads offline: they stay ready and show the refusal in their logs. Health semantics that are not bus-related MUST NOT change.

**Configuration, development and tests**

- **FR-015**: The rights of every participant MUST derive from one declaration of which participant publishes and which consumes each message type. An automated test MUST fail when that declaration disagrees with what each participant actually publishes and consumes, or when a message type has no permitted publisher or more than one.
- **FR-016**: Starting the system locally MUST need no new manual step. Every participant's credential MUST be generated or supplied by the environment, and no credential MAY appear in a tracked file, a log, test output or a drill record. This MUST also hold on a local bus that already has data from before this feature.
- **FR-017**: Continuous integration MUST stay credential-free: no new secret, and build and unit tests MUST need no bus.
- **FR-018**: The end-to-end tests over the real bus MUST run their bus participants under the new identities, and MUST include at least one refused forged approval and one refused forged execution command, each shown to change nothing.
- **FR-019**: The feature MUST be verified live on the real local system, with the same data volumes before and after. The drill MUST show, before and after: a forged approval and a forged execution command, each published with another service's credential; a forged compensation command; reading another participant's messages; routing through the bus's default route; the normal approval path; the identities connected to the bus; and the bus log of refusals. Before the change, the forged operations succeed. After it, each is refused, changes nothing, and is logged, while the normal approval path still executes and records its requester and decider.
- **FR-020**: Production setup MUST be documented: how each participant's identity and rights are created, how a credential is rotated without affecting other participants, and the order of rollout from the shared credential without downtime.

### Key Entities

- **Bus participant**: a service that connects to the message bus: the agent host, the workflow orchestrator, the three domain services and the notification service. In tests, the integration harness acts as the agent host. Each has its own identity and credential.
- **Message trust class**: the authority a message type carries. *Human-authority* messages (requests and decisions) carry caller identities, and only the agent host may publish them. *Execution* messages (execution, compensation, restock, notification) cause side effects, and only the workflow orchestrator may publish them. *Internal* messages (workflow commands and events, findings included) are published by the workflow orchestrator only. The three classes cover every message type except replies, and no type is in two of them. A reply to a request belongs to no class: FR-006 governs who may deliver it.
- **Publish and consume declaration**: one record, per message type, of the participant permitted to publish it and the participants that consume it. Every participant's rights derive from it.
- **Reply address**: where a participant receives replies to its requests. It belongs to that participant only, and only the participants serving its requests may deliver to it.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In the automated real-bus tests and the live drill, 100% of forged execution, compensation and restock commands, and of forged approvals, rejections and requests, sent with any credential but the permitted publisher's, are refused. None of them changes an order, a stock level or an action record, or sends a notification. The automated real-bus tests also refuse forged workflow events, such as a forged "execution completed" or a forged finding, and forged replies to another participant.
- **SC-002**: Every attempt by one participant to read another's messages, or to delete, purge or rebind its routing, is refused in the automated real-bus tests. The live drill shows the reading case.
- **SC-003**: After the change, no participant connects to the bus with administrative rights, and every connection is attributable to exactly one participant.
- **SC-004**: All existing automated tests pass, changed only to supply the new identities, and the live drill's normal approval path executes and records its requester and decider as before.
- **SC-005**: Every refusal in the live drill appears in the bus log naming the participant, the operation and the resource. A caller whose request was refused receives an error within the existing timeout.
- **SC-006**: A workflow reply that cannot be delivered is given up within its configured bound, five seconds by default, and logged, and the workflow goes on to process its next message, shown by an automated test.
- **SC-007**: Every message type the system publishes has exactly one permitted publisher, enforced by an automated test that runs without a bus.
- **SC-008**: Local startup takes the same steps as before the change, with no credential in any tracked file, and continuous integration needs no new secret.

## Assumptions

- **Decided in Clarifications.** The user confirmed the design spike's recommendation on each.
  - **Bus rights alone establish trust; messages are not signed** (decided in Clarifications; spike decision 1). Least-privilege rights stop every participant but the agent host from stating identities. A process holding the agent host's own credential can still state any identity: that residual risk is documented in SEC-6's closing note. Signing the identity, or forwarding the caller's credential for the workflow to check, is recorded in `research.md` with what would trigger it.
  - **The execution, compensation and restock commands and notifications are in scope** (decided in Clarifications; spike decision 2), not only the agent host's messages that SEC-6 literally names. Without them, forging an approval is never necessary.
  - **The domain services' HTTP reads are out of scope** (decided in Clarifications; spike decision 4). They are anonymous reads of seed data with no mutation, and become a new register entry, SEC-8 (`medium`).
  - **The bounded reply is in scope** (decided in Clarifications; spike decision 7, FR-011). Least privilege is what makes an undeliverable reply possible, and it would otherwise tie up the workflow until shutdown.
  - **The compensation command's acceptance of any target status is out of scope** (decided in Clarifications; spike decision 8). Once only the workflow can send it, it is a latent hazard rather than an open one, and becomes a new `low` register entry.
- **Defaults kept without a separate decision.** The spike recommends each, and each can still be reopened.
  - **Each participant creates its own routing and queues**, within rights limited to its own names (spike decision 3), rather than a privileged step creating all of them.
  - **The publish and consume declaration lives beside the message contracts**, not in the local orchestration project (spike decision 5). It names e-commerce message types, so it is a domain-bound surface. It is added to Constitution tension 5 in CLAUDE.md by this feature, and to ISSUES.md QUA-7 on the register branch after the merge. It needs no amendment.
  - **Production credentials are documented, not deployed** (spike decision 6, FR-020). Wiring them into Kubernetes belongs to the planned manifests work.
  - **Network isolation of the bus and encryption of bus traffic are out of scope** (spike decision 9), registered as one new `medium` entry. SEC-6's "network policy" bullet closes as deferred to the Kubernetes work.
- **The constitution needs no amendment.** The feature enforces Principle III's existing rule that every mutation arrives from a saga, keeps Principle IV's delivery guarantees, and changes no tool, prompt or workflow logic.
- **Out of scope**:
  - authenticating the domain services' HTTP reads (new SEC-8);
  - network isolation of the bus and encryption of its traffic (new entry);
  - signed identities and credential forwarding (`research.md`);
  - restricting the compensation command's target status (new entry);
  - automated credential rotation, and streaming the bus's own audit events;
  - the per-identity token budget (SEC-7) and approver discovery (QUA-9).
