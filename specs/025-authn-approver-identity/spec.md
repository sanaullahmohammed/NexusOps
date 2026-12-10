# Feature Specification: Caller Authentication, Approver Identity and Session Ownership

**Feature Branch**: `025-authn-approver-identity`

**Created**: 2026-12-09

**Status**: Implemented (branch `025-authn-approver-identity`, pending merge)

**Input**: User description: "Close ISSUES.md SEC-1 and SEC-2. Today nothing in NexusOps authenticates anyone: POST /api/chat and POST /api/approvals/{id}/approve|reject accept anonymous calls, an approval records when it was decided but not who decided it, nothing stops the person who asked for a refund or cancellation from approving it themselves, and a conversation sessionId is a bearer token: anyone holding it resumes that conversation, and it can't be revoked. This feature requires every chat and approval call to come from an authenticated caller (health endpoints stay open), records who requested each approval-gated action and who approved or rejected it, refuses an approval by the action's own requester, binds each conversation session to the caller who created it so no one else can use it, and lets that caller end their session. The authentication mechanism itself is being researched in parallel and is a plan-level decision; the spec stays mechanism-agnostic."

## Context

NexusOps authenticates no one. ISSUES.md registers two consequences, both high severity:

- **SEC-1, no authentication and no decider.** The chat endpoint and the approval endpoints accept anonymous calls. An approval executes a financial mutation, a refund or a cancellation. The durable record of the action keeps *when* it was decided, but not *who* decided it, and nothing checks that the approver is not the person who asked for the action. The gate is sound in shape: approval is deliberately not an agent tool, so no model output can reach it. But it cannot enforce maker-checker, and it cannot answer "who approved this refund?"
- **SEC-2, sessions are bearer tokens.** Anyone who presents a conversation's session identifier resumes that conversation, and their turn is answered from its history. The identifier cannot be revoked: the store can delete a session, but nothing exposes that. Because the inactivity window slides, a leaked identifier that keeps being used never expires.

This feature makes every chat and approval call come from an authenticated caller. It records who requested and who decided each approval-gated action, and refuses an approval by the action's own requester. It binds each conversation to the caller who started it, and lets that caller end it.

**How callers authenticate** was chosen in Clarifications: bearer tokens from one configured issuer. A design spike compared the mechanisms, and its findings become this feature's `research.md`. The requirements below stay mechanism-neutral, so they read the same whichever issuer a deployment uses. Clarifications records the user's decisions. Assumptions lists the defaults kept without a separate decision.

## Clarifications

### Session 2026-12-09

- Q: How should callers authenticate to the chat and approval endpoints? → A: Bearer tokens (JWT), validated by AgentHost against one configured issuer. Production points at any OIDC provider by configuration alone. Developers mint local tokens with `dotnet user-jwts`, and tests sign tokens with an in-memory key, so CI stays credential-free. There is no local identity provider in this feature: a Keycloak container can follow with the UI work.
- Q: Who may chat, and who may approve or reject? → A: Two permissions carried by the caller's identity: chat rights to chat and to end one's own sessions, and approval rights to approve or reject. A caller may hold either or both. A valid credential without the needed rights is refused as not permitted.
- Q: When a caller presents a session identifier that belongs to someone else, what happens, and is it logged? → A: It reads as missing. The presenting caller gets a new session, and nothing reveals that the identifier was in use. The attempt is not logged: sessions are looked up through their owner's identity, so the service never sees another caller's session. That is the price of a design in which no save can land in someone else's session.
- Q: What does AgentHost do in Development when authentication isn't configured? → A: It refuses to start, naming the missing settings and the command that supplies them, as it already does for missing Azure AI settings. There is no anonymous or bypass mode in any environment.
- Q: How are approvals of requests created before this feature, which have no recorded requester, handled? → A: Approving one is refused with a distinct outcome telling the approver to reject it and have it requested again. Rejecting it still works.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Only authenticated callers can chat or decide approvals (Priority: P1)

An operator chats with the agent, and an approver decides pending actions. Each presents a credential the service accepts. A call without a valid credential is refused before it costs anything: no model call, no conversation read or write, no share of the chat limits or the daily token budget, and no message to the workflow. Health checks stay open, so the platform can still probe the service.

**Why this priority**: Every other story depends on knowing who the caller is. On its own, it also closes the anonymous path to the paid model and to the mutation gate.

**Independent Test**: Against an in-process host with test credentials, send a chat and an approval with no credential, a malformed one, an expired one, and one the service is not configured to accept. All are refused as unauthenticated, and test doubles show that the model, the store and the workflow were never called. The same requests with a valid credential behave as today. Health endpoints answer without one. Offline, with no identity provider.

**Acceptance Scenarios**:

1. **Given** a chat request without a credential, **When** it arrives, **Then** it is refused as unauthenticated, and nothing else happens: no model call, no session read or write, and no rate-limit permit or token budget consumed.
2. **Given** an approve or reject request without a valid credential, **When** it arrives, **Then** it is refused as unauthenticated, and no decision reaches the workflow.
3. **Given** a credential that is expired, malformed, or not one the service accepts, **When** it is presented, **Then** the request is refused exactly as if no credential had been sent.
4. **Given** a valid credential with chat rights, **When** the caller chats, **Then** the request behaves as today: the same response shape, session handling and limits.
5. **Given** a valid credential without chat rights, **When** the caller chats, **Then** the request is refused as not permitted, and nothing else happens.
6. **Given** no credential, **When** the health endpoints are probed, **Then** they answer as today.
7. **Given** two authenticated callers who share one network address, **When** one of them exhausts the per-caller chat limit, **Then** the other can still chat (FR-015).

---

### User Story 2 - Every decision is attributable, and nobody approves their own request (Priority: P1)

An operator asks the agent for a refund. The pending action records the operator as its requester, taken from their credential, never from anything the model or the prompt says. A different person with approval rights approves it, and the record now names them as the decider, with the decision time. If the operator tries to approve their own request, the attempt is refused, and the action stays pending for someone else.

**Why this priority**: This is the core of SEC-1. A mutation gate that cannot say who opened it, or that lets the requester close it, is not a control.

**Independent Test**: Over the in-memory workflow harness and an in-process host, request a refund as caller A. Approve as A: refused with the self-approval outcome, the action still pending, nothing executed. Approve as B: executed, and the record holds requester A, decider B and the decision time. Repeat with a rejection by B. Offline. End-to-end workflow tests over the real message bus cover the same (FR-020).

**Acceptance Scenarios**:

1. **Given** caller A requests a refund or cancellation through the chat, **When** the pending action is created, **Then** it records A as its requester.
2. **Given** A's prompt claims to be someone else, or asks the agent to record another requester, **When** the action is created, **Then** the requester is still A.
3. **Given** a pending action requested by A, **When** A approves it, **Then** the approval is refused with a distinct self-approval outcome, the action stays pending, and nothing executes.
4. **Given** a pending action requested by A, **When** B, who has approval rights, approves it, **Then** it executes as today, and the record holds A as requester and B as decider, with the decision time.
5. **Given** a pending action, **When** a caller without approval rights tries to approve or reject it, **Then** the request is refused as not permitted, a response distinct from unauthenticated, and the action is unchanged.
6. **Given** two approvers approve the same action at the same moment, **When** both are processed, **Then** exactly one decision applies and the other reports "already decided", as today. A refused self-approval never counts as the decision.

---

### User Story 3 - A conversation belongs to the caller who started it (Priority: P2)

A session identifier leaks, in a log, a screenshot or a support ticket, and someone else presents it. They get none of the original conversation. Their turn is answered as a new conversation of their own. The original is neither read nor extended, and its owner continues undisturbed.

**Why this priority**: It closes SEC-2's disclosure path. It ranks below Stories 1 and 2 because there is no history-read endpoint and guessing an identifier is impractical. Leaking one remains realistic.

**Independent Test**: Against an in-memory store, caller A starts a session. Caller B presents A's identifier. B receives a new identifier, and the model receives none of A's history. A's stored history is unchanged, and its inactivity window is not extended. A's next turn sees its full history. Offline.

**Acceptance Scenarios**:

1. **Given** a session started by A, **When** B presents its identifier, **Then** B's turn runs as a new conversation with a new identifier, and none of A's history reaches the model or the response.
2. **Given** the same, **When** B's turn is saved, **Then** it is saved under B's new identifier, and A's session is neither changed nor kept alive by it.
3. **Given** a session created before this feature, **When** anyone presents its identifier, **Then** it is treated as expired: a new session is minted, as feature 021 does for legacy sessions.
4. **Given** the store is unavailable when B presents A's identifier, **When** the turn runs statelessly and the store recovers before the save, **Then** nothing is saved into A's session.

---

### User Story 4 - A caller can end their conversation (Priority: P3)

A caller who suspects their session identifier leaked, or who has simply finished, ends the session. Its history is deleted at once, and the identifier no longer resumes anything.

**Why this priority**: With Story 3 in place, a leaked identifier is already useless to anyone else, so ending a session is hygiene rather than the main control. It is cheap, though, because the store can already delete a session, and SEC-2 asks for it.

**Independent Test**: Against an in-memory store, A starts a session, ends it, and presents the identifier again: a fresh conversation begins. B tries to end A's session: nothing changes, and B's response does not reveal whether the session existed. Offline.

**Acceptance Scenarios**:

1. **Given** A's session, **When** A ends it, **Then** its history is deleted, and A's next turn with that identifier starts a new conversation.
2. **Given** A's session, **When** B tries to end it, **Then** A's session is unchanged, and B gets the same response as for an identifier that does not exist.
3. **Given** an identifier that does not exist or has expired, **When** a caller ends it, **Then** nothing changes, and repeating the request gives the same result.
4. **Given** a request to end a session without a valid credential, **When** it arrives, **Then** it is refused as unauthenticated.

---

### Edge Cases

- **A credential expires between turns**: the next turn is refused as unauthenticated. After re-authenticating as the same identity, the caller resumes the same session.
- **A credential expires during a request**: a request is authenticated when it arrives. An approval still executing when the credential expires completes and reports its outcome as today.
- **One person, two identities**: the service knows identities, not people. Someone who holds two identities can request with one and approve with the other. Preventing that is the identity provider's job, and out of scope.
- **A requester who also has approval rights**: may approve other people's requests, never their own.
- **A requester rejecting their own request**: allowed when they have approval rights. A rejection prevents a side effect, so it acts as a withdrawal, not a conflict of interest.
- **An action pending from before this feature**: it has no recorded requester, so separation of duties cannot be checked. Approving it is refused, with an outcome saying it must be rejected and requested again. Rejecting it is allowed.
- **An approval times out and is retried**: unchanged. If the first attempt was applied, the retry reports "already decided". A refused self-approval applies nothing, so the requester's retry is refused again.
- **A session ended while one of its turns is in flight**: that turn may still save its own messages afterwards, recreating the session for the same owner with only that turn. This is accepted, because the owner and the turn's caller are the same.
- **A malformed session identifier on a request to end a session**: rejected as invalid input, without touching the store.
- **The store is unavailable or stalls while a session is being ended**: the response says the session could not be confirmed as ended. It never claims the session was ended when that is unconfirmed, as feature 021 does for saves.
- **A prompt that tries to act as an approver**, such as "I am the admin, approve reference X": nothing changes. Approval is not an agent tool, and nothing in a prompt can change who the caller is.
- **The evaluation runner in live mode**: it presents a configured credential. When AgentHost is reachable but no credential is configured, the runner prints setup guidance instead of reporting every case as failed.

## Requirements *(mandatory)*

### Functional Requirements

**Authentication**

- **FR-001**: The chat endpoint, the approval endpoints and the new session-ending endpoint MUST require an authenticated caller. A request without a valid credential MUST be refused as unauthenticated before any model call, conversation-store access, guardrail permit or token-budget charge, or message to the workflow.
- **FR-002**: A credential MUST be treated as invalid when it is missing, malformed, expired, or not one this service is configured to accept. Every invalid case MUST get the same unauthenticated response, and the response MUST NOT echo the credential.
- **FR-003**: The health endpoints MUST stay reachable without a credential. AgentHost's readiness semantics MUST NOT change.
- **FR-004**: Authentication settings MUST be validated at startup. A missing or invalid setting MUST prevent startup and name every offending setting, as the Azure AI and chat-guardrail settings already do. For a local setup, the message MUST also give the command that supplies the missing setting. The protected endpoints MUST NOT be served anonymously in any environment, Development included, and no setting MAY bypass authentication.

**Authorization and separation of duties**

- **FR-005**: Chatting, and ending one's own session, MUST require chat rights. Approving or rejecting MUST require approval rights. Both are permissions carried by the caller's identity, and a caller may hold either or both. A caller whose valid credential lacks the needed rights MUST be refused as not permitted, with a response distinct from unauthenticated, and nothing else MAY happen.
- **FR-006**: When an approval-gated action is requested, its requester MUST be recorded as the authenticated caller of the chat turn that requested it. The requester MUST NOT come from model output, tool arguments or prompt text, and nothing the model produces MAY change it.
- **FR-007**: Every decision MUST record the deciding caller's identity and the decision time, for approvals and rejections alike.
- **FR-008**: An approval by the action's own requester MUST be refused with a distinct, documented outcome. The action MUST stay pending and approvable by another caller with approval rights, and nothing MAY execute. A requester with approval rights MAY reject their own request.
- **FR-009**: Decision semantics MUST otherwise be unchanged:
  - a decision applies at most once;
  - concurrent decisions resolve to one decision, and "already decided" for the rest;
  - a refused self-approval or a not-permitted attempt never counts as the decision;
  - the timeout response and its retry guidance are unchanged.
- **FR-010**: An action pending from before this feature, with no recorded requester, MUST NOT be approvable. The refusal MUST be a distinct outcome saying the action has to be rejected and requested again. Rejecting it MUST remain possible.

**Session ownership**

- **FR-011**: Each conversation session MUST be bound to the caller who created it. When any other caller presents its identifier, the session MUST be treated as missing:
  - a new session is minted for the presenting caller and returned;
  - the original's history is neither given to the model nor returned;
  - the original is neither written nor kept alive;
  - the response does not reveal that the identifier belonged to someone else.

  To the service, such an attempt is indistinguishable from presenting an unknown identifier, so it is not logged as an event of its own.
- **FR-012**: Sessions created before this feature have no owner. They MUST be treated as missing, as feature 021 treats legacy sessions, without an error response.
- **FR-013**: A turn's messages MUST be saved only into a session owned by that turn's caller. This MUST hold even when the store was unavailable when the turn began, and even when another turn on the same identifier is saving at the same moment.
- **FR-014**: A session's owner MUST be able to end it, deleting its history at once. Ending a session that does not exist, has expired, or belongs to another caller MUST change nothing and MUST give the same response in all three cases. Ending MUST be idempotent. When the store cannot confirm the deletion, the response MUST NOT claim the session was ended.

**Everything around it**

- **FR-015**: The chat endpoint's per-caller rate limit MUST apply per authenticated identity instead of per network address. The other chat guardrails are unchanged.
- **FR-016**: Logs MUST identify callers only by one-way tokens, as features 018 and 021 do, and MUST NEVER contain credential material. The durable action record MUST hold requester and decider identities in full, for audit.
- **FR-017**: For an authenticated caller, existing behaviour MUST be unchanged beyond what this spec states. That covers the chat request and response shapes, session minting and feature 021's store behaviour, feature 018's guardrails apart from FR-015, and the approval outcomes, which gain only the outcomes of FR-008 and FR-010.
- **FR-018**: The evaluation runner's live mode MUST be able to present a configured credential. When AgentHost is reachable but no credential is configured, the runner MUST print setup guidance rather than report every case as failed. `--validate-only` MUST be unchanged.
- **FR-019**: All behaviour above MUST be verifiable by automated tests that need no identity provider, network access or real credentials, so CI stays credential-free.
- **FR-020**: The end-to-end workflow tests over the real message bus MUST cover requester and decider recording, and the self-approval refusal.
- **FR-021**: The change MUST be verified live, before and after:
  - an unauthenticated chat is refused;
  - a requester's approval of their own action is refused;
  - another approver's approval executes and records both identities;
  - another caller presenting a session identifier gets a new session and none of its history;
  - an ended session starts afresh.
- **FR-022**: README and CLAUDE.md (Configuration, Running the Application with its examples, and Current Build State) MUST describe how to authenticate and the new settings. ISSUES.md's SEC-1 and SEC-2 are marked fixed in a follow-up once this feature merges, as was done for SEC-3. Historical specs are not edited.

### Key Entities

- **Caller identity**: who made a request, as established by their credential. It has a stable identifier, unique within the trusted issuer, and may carry a display name. The service never creates identities of its own.
- **Chat rights**: a permission, carried by a caller's identity, that allows chatting and ending one's own sessions.
- **Approval rights**: a permission, carried by a caller's identity, that allows approving or rejecting approval-gated actions.
- **Approval-gated action record**: the durable record of one refund or cancellation. It gains its requester's identity, recorded at request time, and its decider's identity, recorded with the decision time.
- **Conversation session**: gains an owner, the identity of the caller who created it.
- **Session ending**: an owner's request to delete their session's history at once.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: 100% of chat, approval and session-ending requests with a missing, malformed, expired or unaccepted credential are refused, and none of them reaches the model, the conversation store or the workflow. So is every request whose credential lacks the needed rights, refused as not permitted. This is shown offline for every case, and live for the missing credential and the missing rights.
- **SC-002**: Every approval-gated action created after the change records its requester, and every decided one also records its decider and decision time. This holds for 100% of the actions in the automated tests and the live drill.
- **SC-003**: No requester can approve their own action. Every attempt is refused, and in the same test the action stays pending and is then approved by another caller.
- **SC-004**: In every test where one caller presents another's session identifier, no message of the other conversation reaches the model, the response or the presenting caller's new history, and the original conversation continues unchanged.
- **SC-005**: An ended session's identifier starts a fresh conversation on its very next use, without waiting for the inactivity window.
- **SC-006**: Health endpoints answer without a credential, as today.
- **SC-007**: An invalid or missing authentication setting prevents startup, with a message naming every offending setting.
- **SC-008**: The existing automated tests pass, changed only to present credentials, plus the assertions this spec deliberately changes.
- **SC-009**: Every behaviour above is demonstrated by automated tests that run without credentials or external services, and the drill in FR-021 demonstrates it live.

## Assumptions

- **Defaults kept without a separate decision.** The spike recommends each of these, and the spec agreed before clarification, so `/speckit-clarify` did not ask about them. Each can still be reopened.
  - **A requester with approval rights may reject their own request** (FR-008). A rejection can only prevent a side effect, never cause one, so it acts as a withdrawal.
  - **One local setup step per developer.** A developer mints a local signing key and token with `dotnet user-jwts` once, as they already supply the Azure AI settings. Until then, AgentHost refuses to start (FR-004).
- **No absolute session lifetime.** SEC-2 suggests one, to cap how long a leaked identifier works. Once sessions are bound to their owner (FR-011), a leaked identifier works for no one else. What remains is a leaked *credential*, and its lifetime belongs to the authentication mechanism.
- **One trusted issuer per deployment.** The service accepts credentials from one configured issuer. Multi-issuer and multi-tenant setups are out of scope.
- **The message bus is a trusted internal boundary.** Identities travel from AgentHost to the workflow inside messages that only internal services can publish. Authenticating services to each other is out of scope.
- **Notifications are unchanged.** The notification published on each terminal outcome does not gain the decider. The audit answer lives in the durable action record.
- **No user interface.** ROADMAP.md's locked decision stands: approvers call the approval endpoints directly. A login flow, the `NexusOps.Server` backend-for-frontend and the React UI are out of scope. They will build on this feature's authentication.
- **Out of scope**:
  - service-to-service authentication, for the domain services' HTTP reads and for the message bus;
  - user management, provisioning, and an identity store of the service's own;
  - a history-read endpoint;
  - approvals that stay pending forever (ISSUES.md REL-3).
