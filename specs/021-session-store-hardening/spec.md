# Feature Specification: Session Store Hardening

**Feature Branch**: `021-session-store-hardening`

**Created**: 2026-12-08

**Status**: Implemented (branch `021-session-store-hardening`, pending merge)

**Input**: User description: "Harden AgentHost's Redis conversation session store, closing ISSUES.md REL-2 (lost-update race: two concurrent turns on one session can interleave so that one is silently lost) and REL-10 (the store's reads and writes have no time bound of their own, so a stalled Redis adds the client's ~5 s timeout to every chat while the chat's concurrency permit is held). Existing session semantics must hold unchanged; sessions stored in the current format at deploy time need a defined behaviour; the new bound is configurable and validated at startup; everything testable without Redis or credentials, plus live verification; docs updated and both register entries flipped after merge."

## Context

Every chat turn that carries a session identifier reads the conversation history before calling the model, and writes the new turns back before answering. Two defects in that store are registered in ISSUES.md:

- **REL-2, lost update.** Saving a turn reads the whole stored conversation, appends to it, and writes all of it back. Two turns saved at overlapping moments on the same session (two browser tabs, or a client retrying a slow request) each read the same starting history. The second write then replaces the first, so one turn's messages vanish without any error or log.
- **REL-10, unbounded waits.** Neither the read nor the write has a time limit of its own. When the store stalls rather than refusing connections, each chat waits out the client library's own timeout before degrading. In #155's drill that was about 5 s per call: new-session chats took 7–10 s instead of 4.5 s. Throughout the wait, the request holds one of the chat endpoint's concurrency slots, so under load a stall shows up as "the agent is busy" refusals well below real capacity.

The store's degradation design is already right (an unreachable store never errors a chat). This feature makes the store atomic and makes it degrade *promptly*.

## Clarifications

### Session 2026-12-08

- Q: What should the default per-call time bound for the session store be? → A: 1 second per call, configurable. Under a stall a chat on an existing session costs at most 2 s extra (one read, one save), against about 10 s today.
- Q: How should old-format (legacy) sessions and sessions holding unreadable data be handled? → A: Both are treated as expired: reported missing, so a new session identifier is minted and returned. There is no migration. Old records age out on their own timer, and unreadable data is logged with the unreadable-data category.
- Q: Should overlapping turns on one session be serialised? → A: No. Both overlapping turns run and both are kept, each pair adjacent and ordered by save completion. Neither turn's model call sees the other's messages. There is no per-session lock and no new response status.
- Q (raised by the spec review during planning): The failure-path 500 says the prompt "was recorded", and `session.history_saved` is logged, even when the save was not confirmed. That is already false while the store is down, and it is unconfirmed during every stall once the bound exists. Fix it in this feature, or register it? → A: Fix it in this feature. The save reports whether the store confirmed it. `session.history_saved` is logged only for a confirmed save. An unconfirmed failure-path save keeps the 500's status, fields and session identifier, but its detail no longer claims the prompt was recorded.

### Session 2026-12-09

- Q (raised by the post-implementation analyze): "Starts afresh once" holds per cutover. While old and new instances both serve, a conversation whose requests alternate between them starts afresh at each switch. Qualify the docs, or keep "once"? → A: Qualify it, in this spec's Assumptions, research D4 and the README. No code change: AgentHost runs as one instance under the AppHost.
- Q (raised by the checklist, CHK011): `Session:StoreTimeoutMilliseconds` accepts up to 60000, but during a stall StackExchange.Redis's own 5 s command timeout fails the call first, so a bound above about 5 s has little effect. Document the ceiling, cap the range at 5000, or leave it open? → A: Document the ceiling. The range and the code are unchanged.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Concurrent turns on one conversation are never lost (Priority: P1)

A user has the same conversation open in two places, or their client retries a request that was slow to answer. Two turns are therefore saved to the same session at overlapping moments. Every message from both turns is kept, and the conversation's next turn sees all of them.

**Why this priority**: Silent data loss is the more serious of the two defects. The user sees an answer that later vanishes from the history the model is given, with no error anywhere. It is also the only correctness defect here; REL-10 is about latency.

**Independent Test**: Against an in-memory stand-in for the store that lets two saves overlap deliberately, save two turns to one session concurrently, then read the history. All four messages (two user, two assistant) are present, and each turn's user message directly precedes its own assistant message. Offline. This proves the store's own logic. The atomic step itself, against the real store, is proven by the live race drill (FR-011).

**Acceptance Scenarios**:

1. **Given** two turns on the same session are saved at overlapping moments, and the history stays within the turn cap, **When** the history is next read, **Then** every message from both turns is present.
2. **Given** a turn is saved, **When** the history is read, **Then** that turn's user message is immediately followed by its own assistant message, never by the other turn's.
3. **Given** concurrent saves push the history past the configured turn cap, **When** it is next read, **Then** it holds exactly the cap's worth of the most recent messages, and the oldest were dropped first.
4. **Given** a model call fails, **When** the turn is saved, **Then** the user message is stored on its own, as it is today, and a concurrent turn's messages are unaffected.

---

### User Story 2 - A stalled store costs each chat a bounded, short delay (Priority: P1)

The session store stops answering without refusing connections, for example a paused or overloaded server. Chats keep working statelessly, as they already do when the store is down. Each store call now gives up after a short configured bound instead of the client library's multi-second default, so a chat takes roughly its normal time plus at most two bounded waits.

**Why this priority**: The stall turns graceful degradation into a slowdown that also starves the concurrency ceiling. It ranks with Story 1 because a single change to the store fixes both, and the bound is what keeps the endpoint usable during the very outage the design already tolerates.

**Independent Test**: Against a stand-in store that never answers, send a chat with an existing session identifier. The response arrives within the bound for the read plus the bound for the write, beyond the model's own time. It is a normal answer, not an error. The caller's session identifier is preserved, and one degraded-store log entry is written per abandoned call. Offline.

**Acceptance Scenarios**:

1. **Given** the store does not answer a history read within the bound, **When** a chat with an existing session identifier arrives, **Then** the turn runs without history, the caller's session identifier is returned unchanged, and the read's delay to the response is at most the bound.
2. **Given** the store does not answer a save within the bound, **When** the model has answered, **Then** the answer is returned, delayed by at most the bound, and a degraded-store entry is logged.
3. **Given** the store is healthy, **When** chats are served, **Then** no read or write is cut off by the bound, and behaviour and latency are unchanged.
4. **Given** the store stalls, **When** chats arrive under load, **Then** each holds its concurrency slot for at most its normal processing time plus two session-store bounded waits. This is beyond the daily token tally's own calls to the same store, which feature 018 already bounds at 250 ms each.
5. **Given** the model call fails while the store stalls, **When** the save of the user's message is cut off by the bound, **Then** the error response keeps its status, fields and session identifier and says the prompt could not be confirmed as recorded, and no history-saved entry is logged.

---

### User Story 3 - Conversations survive the upgrade (Priority: P2)

At the moment the new version is deployed, some sessions are still stored in the current format. A user continuing one of those conversations gets a defined, documented outcome. That outcome is never an error, and the store does not get stuck in a state where every later turn on that session fails.

**Why this priority**: The window is short, because sessions expire after 30 minutes of inactivity. But an undefined outcome here could turn every turn on an old session into a permanent degraded failure, which is a worse defect than either one being fixed.

**Independent Test**: Seed the stand-in store with a session in the current format, then send a turn on it. The outcome matches the documented behaviour (see Assumptions), no error is returned, and the turn after it behaves normally. Offline.

**Acceptance Scenarios**:

1. **Given** a session stored in the current format exists, **When** a turn on it arrives after the upgrade, **Then** it is treated as expired: a new session identifier is minted and returned, the turn is answered, and no error is returned.
2. **Given** that turn completed, **When** the next turn on the same conversation arrives, **Then** it is served normally, with no repeated degradation caused by the old format.
3. **Given** a session holds data that cannot be read, **When** a turn on it arrives, **Then** it is treated as expired exactly like a legacy session, and one degraded-store entry with the unreadable-data category is logged.

---

### User Story 4 - Operators can tune the bound and see when it fires (Priority: P3)

An operator sets the store's time bound in configuration. The service refuses to start, naming the setting, if the value is invalid. When the bound cuts off a store call, the existing degraded-store log entry says so, distinctly from a refused connection or a bad stored value.

**Why this priority**: The bound needs tuning per deployment, since a remote store needs more headroom than a local one. A bound that fires invisibly would look like data loss. It ranks below the fixes themselves.

**Independent Test**: Start with the bound set to zero or a negative value and check that startup fails naming the setting. Start with no setting and check that the documented default applies. Trigger a bound expiry and check that the degraded-store entry carries the timeout category and the hashed session token, and never the conversation text. Offline.

**Acceptance Scenarios**:

1. **Given** the bound is zero, negative, not a whole number, or above 60000, **When** the service starts, **Then** startup fails and names the setting.
2. **Given** no bound is configured, **When** the service starts, **Then** it uses the documented default.
3. **Given** a store call is cut off by the bound, **When** the operator reads the logs, **Then** the degraded-store entry identifies a timeout and carries only the hashed session token.

---

### Edge Cases

- **A write that times out but lands later**: a save cut off by the bound may still complete on the store afterwards. Saves are never retried by the service, and the store client sends each command at most once, even across a reconnect, so no save is applied twice. A caller who resends a prompt creates a new turn, as today. A late save can, however, land after a turn that started later. The history then holds that turn's two messages out of their original order, still adjacent to each other. This is accepted and documented, because the alternative (retrying or ordering) costs more than the stall it would protect against. A degraded-store entry for a timed-out save therefore means its outcome is unknown, not that it was lost.
- **Ordering of concurrent turns**: when two turns overlap, their messages appear in the order their saves complete, each turn's pair kept together. Neither turn's model call saw the other's messages, which is inherent to overlapping turns and unchanged by this feature.
- **The turn cap**: the cap counts stored messages (a user message and an assistant message are two), as today. When it is exceeded, the oldest messages are dropped first, and the cap is enforced in the same atomic step as the save. Trimming can leave the history starting with an assistant message whose user message was dropped, as today.
- **Expiry**: a session still expires after the configured inactivity window. Each save restarts the window. A read whose data all parses also restarts it, best-effort: the refresh shares the read's bound, and if it fails or runs out of time, the read still succeeds and the turn's save restarts the window.
- **A session that expires mid-turn**: if the history read finds the session but it expires before the save, the save recreates it with only the new turn. The caller keeps its identifier. This is no worse than today.
- **Malformed stored data**: a session holding a message that cannot be understood is treated like a legacy session: reported as missing, so a fresh session is minted, and a degraded-store entry is logged with the unreadable-data category. Today an unreadable session is reported as unavailable: the caller keeps its identifier, every later turn runs statelessly, and every read restarts the inactivity window, so the session stays broken for as long as the user keeps chatting. Atomic appends would make that worse, because saves would keep succeeding on a session that can never be read. Treating it as expired is what guarantees recovery: the caller moves to the new identifier, and reading the unreadable record never restarts its window, so it ages out.
- **No session identifier, or a malformed one**: a new session is minted without reading the store, as today.
- **The bound and cancellation**: once the model has answered, the turn is saved even if the caller has disconnected, because the save does not use the request's cancellation (unchanged). That save is now also subject to the bound. A caller whose disconnect cancels the model call has nothing saved, as today. If the model call instead fails for another reason, the user turn is saved even after a disconnect, as for any failure. A disconnect during the history read ends the request at once, without waiting out the bound, and is not logged as a store fault.
- **The bound versus slow-but-healthy stores**: a bound set too low for a remote store makes healthy calls degrade. The default must leave headroom for a store on another host, and the documentation says so.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Saving a turn's messages to a session MUST be atomic with respect to any other save on the same session. Concurrent saves MUST NOT lose each other's messages.
- **FR-002**: The messages of one turn MUST be stored contiguously and in order (user, then assistant), whatever saves run concurrently.
- **FR-003**: Enforcing the turn cap (oldest messages dropped first) and restarting the inactivity window MUST happen in the same atomic step as the save that triggered them.
- **FR-004**: Every session store call (read, save or delete) MUST be bounded by a configured time limit. When the limit expires, the read MUST be reported as store-unavailable, and the write MUST be logged as a degraded write. The service MUST NOT return an error response in either case.
- **FR-005**: A call cut off by the bound MUST NOT be retried.
- **FR-006**: The time limit MUST be configurable as a whole number of milliseconds, `Session:StoreTimeoutMilliseconds`. It MUST default to 1000 (1 second per call), which is documented, and MUST be validated at startup. A zero, negative, non-integer or above-60000 value MUST prevent startup and name the setting. The documentation MUST say that values above about 5000 add little: during a stall, the store client's own 5 s command timeout fails the call first, and the call still ends as a timeout.
- **FR-007**: The existing session contract MUST be unchanged:
  - the session identifier is optional, and the server mints a UUID v4 when it is absent;
  - the history is reported as found, missing, or unavailable;
  - a missing session mints a replacement;
  - an unavailable store preserves the caller's identifier and runs the turn statelessly;
  - the user message is saved even when the model call fails (best effort while the store is unavailable or stalled, as today);
  - the default 20-message cap and 30-minute inactivity window still apply;
  - the store never causes a 5xx;
  - the request and response shapes are unchanged.

  This feature deliberately supersedes two parts of feature 002:
  - 002 FR-010, which put no bound on store calls beyond the client library's own;
  - 002's accepted last-write-wins behaviour for overlapping saves.

  002's documents are historical and are not edited.
- **FR-008**: Sessions stored in the current format when the new version deploys (legacy sessions), and sessions holding unreadable data, MUST be treated as expired: reported missing, so a new session identifier is minted and returned. That outcome MUST NOT be an error response, and it MUST NOT cause repeated degradation on later turns of the conversation. Reading such a record MUST NOT restart its inactivity window, so it ages out within one window even if a client keeps presenting the old identifier. Removing it when it is encountered is also acceptable. The turn that finds such a record is saved under the new identifier, never to the old record.
- **FR-009**: Degraded-store log entries MUST distinguish a bound expiry from a refused connection, a configuration fault and unreadable stored data. They MUST keep the existing category values: `timeout`, `connection`, `configuration` and `serialisation`, where `serialisation` is unreadable stored data. They MUST also keep the existing `session.*` event names, fields and hashed session token, and MUST never contain conversation text. A caller's disconnect is not a store fault, and MUST NOT be logged as one.
- **FR-010**: All behaviour above MUST be verifiable by automated tests that need no running store, network access or credentials.
- **FR-011**: The fix MUST be verified live against the real store: concurrent turns on one session all survive, and a stalled store costs each chat at most the bound per call.
- **FR-012**: README and CLAUDE.md (Configuration, Current Build State) MUST describe the change and the new setting. ISSUES.md's REL-2 and REL-10 are marked fixed once this feature merges, in a follow-up, as was done for SEC-3. Historical specs, 002's included, are not edited.
- **FR-013**: A save MUST report whether the store confirmed it. `session.history_saved` MUST be logged only for a confirmed save. When the save made after a failed model call is not confirmed (it failed, or its bound expired), the error response MUST NOT claim that the prompt was recorded. It keeps its status, fields and session identifier, and its detail says the prompt could not be confirmed as recorded. The confirmed case keeps today's text.

### Key Entities

- **Conversation session**: an identifier and an ordered list of stored messages, capped at the configured count, which expires after the configured inactivity window.
- **Stored message**: one user or assistant message, with its role, text and timestamp. This is unchanged from today's turn record.
- **Store time bound**: the configured maximum time any single session read or write may take before it is abandoned.
- **Legacy session**: a session stored in the current, pre-feature format at the moment the new version is deployed.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Across 100 rounds of two overlapping saves on one session, below the turn cap, 100% of messages are present afterwards, with each turn's pair adjacent and in order. This is run offline against the stand-in. The live race drill shows the same against the real store (FR-011).
- **SC-002**: With the store stalled, a chat on an existing session takes no more than its normal time plus two session-store bound intervals (2 s at the default bound), and no chat during the stall returns a server error. The daily token tally's own calls to the same store come on top of this; feature 018 bounds each at 250 ms.
- **SC-003**: With the store healthy, no read or write is cut off by the default bound, and chat behaviour is unchanged.
- **SC-004**: A turn on a legacy session after the upgrade, or on a session holding unreadable data, never returns an error, and the turn after it behaves normally.
- **SC-005**: An invalid bound setting prevents startup with a message naming it; no setting means the documented default.
- **SC-006**: The existing session behaviour tests pass. Only their test double for the store is replaced, and only their assertions about the old storage format change.
- **SC-007**: Every behaviour above is demonstrated by automated tests that run without credentials or external services, and the race and the stall are both also demonstrated live.

## Assumptions

- **Default time bound: 1 second per call** (confirmed in Clarifications), configurable under the existing session settings as `Session:StoreTimeoutMilliseconds`. That is well below the ~5 s client default the stall currently costs, and leaves headroom for a store on another host. The tally added in feature 018 uses 250 ms, but losing it for one call costs nothing visible. Losing a session read makes one turn run without its history, which the user notices, so this bound is deliberately looser. ISSUES.md QUA-8 recorded a 250 ms bound tripping once on a cold start.
- **Legacy sessions are treated as expired** (confirmed in Clarifications). A session in the old format is reported as missing, so a new session is minted and returned, exactly as for an expired session today. The new version never restarts the old record's inactivity window, so the record expires under its own existing timer, unless it is removed when encountered (FR-008). Sessions are a cache with a 30-minute window (CLAUDE.md, Key Design Decisions), so carrying history across the upgrade does not justify a dual-format reader. The user-visible effect is limited to conversations active at deploy time: such a conversation starts afresh once per cutover, exactly as if it had been idle for 30 minutes. While old and new instances both serve, as in a rolling deploy, a conversation whose requests alternate between them starts afresh at each switch, because neither version reads the other's keys. Under the AppHost, AgentHost runs as one instance.
- **Overlapping turns are not serialised** (confirmed in Clarifications). Two overlapping turns still each call the model without seeing the other's messages. This feature guarantees that neither turn is *lost*, not that both turns see each other. Serialising turns per session would need a lock held for the duration of a model call, which is out of scope.
- **No retries.** A save that times out is not retried, and the store client never resends a command. This trades a rare lost or late message during a store stall for never storing a message twice. It is the same trade feature 018 found necessary for the shared tally.
- **Out of scope**:
  - session authentication and revocation (ISSUES.md SEC-2);
  - token-based history trimming (QUA-4);
  - the guardrail tally's own cold-start warning (QUA-8);
  - a history-read or session-delete endpoint.

  The store's existing delete operation has no production caller. It is bounded like every other store call (FR-004), but not otherwise extended.
