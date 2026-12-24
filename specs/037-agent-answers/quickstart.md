# Quickstart: Agent Answers

## 1. Setup

- **Nothing has to be configured.** There is no new secret. `AzureAI:ReasoningEffort` is optional, and one package is replaced (research D12).
- **Offline:** `dotnet test NexusOps.deployable.slnf`, and `dotnet run --project NexusOps.Evaluation -- --validate-only`.
  Baseline at `645a676`: 863 of 863.
- **Integration suite:** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m`. Baseline 35 of 35. It does not
  start the agent. It runs once, to show that the fixtures change nothing when they are off.
- Restore `frontend/package-lock.json` after every AppHost or integration run.

## 2. Test map (offline, `NexusOps.Tests`)

| Requirement | Test class | Asserts |
|---|---|---|
| FR-001 to FR-005 | `Orders/OrderListingTests` (new) | each status against the seed; no status; after a refund and a cancellation; case and spaces; unknown and numeric values; empty; sorting; 50, 51 and 60 orders with the total; the names equal the enum |
| FR-006 | `Tools/ListOrdersByStatusToolTests` (new) | the address; the three different answers; cancellation propagates |
| FR-006, FR-007, FR-015 | `Tools/AgentToolListTests` (changed) | exactly ten tools; the instructions name every tool, and hold the rule to say which reading was chosen |
| FR-016 to FR-019 | `AgentHost/ToolDataMarkingTests` (new) | the agent from the real registration, with a captured connection to the model: a result of **every registered tool** is marked; a thrown error and an unknown tool too; a copied end marker stays inside; two calls have different IDs; typed results, used tools and stored text have no marker; the rule is appended to overridden instructions |
| FR-014, SC-003a | `Tools/OrderActionApprovalReaderTests` (new) | a refund, a cancellation, two in one turn, a failed request, a read tool, an unreadable result |
| FR-014 | `AgentHost/ChatResponseTests` (new) | the JSON: old fields unchanged, the new one present and `[]` when empty, enum values as text |
| FR-008 to FR-013, SC-003 | `Evaluation/AnswerCheckTests` (new) | every example in `Evaluation/answer-examples.json` gets its verdict and names its rule; at least five right and five wrong ones per rule of FR-008 |
| FR-020, FR-022, FR-027 | `Evaluation/DatasetValidatorTests` (extended) | each rule of data-model.md section 3; the shipped cases and baseline are valid |
| FR-021 to FR-024 | `Evaluation/LiveRunnerTests`, `Evaluation/RunVerdictTests` (new) | each result of data-model.md section 4; the second try; both turns share a session; `429` with a short wait, a second refusal, and a long wait; the exit codes |
| FR-021 | `Evaluation/BaselineTests` (new) | writing, reading, an edited case, a refused recording |
| FR-026 | `Evaluation/LiveRunnerTests` (existing) | skipped without an agent or a token; a rejected credential stops the run |
| FR-020 | `Orders/`, `Inventory/`, `Products/` `EvaluationFixtureTests` (new) | the rows exist only when switched on, are never listed, and the investigation then ends incomplete with `inventory` |

Everything in this table runs in CI without credentials (SC-009). Only the behaviour of the real model needs section 3, and
that includes whether the agent really says which reading it chose (FR-015): the `edge-` answers are read by a person.

The waiting in the evaluation takes a `TimeProvider`, so that no test waits.

**Existing tests that change on purpose:** the tool list (nine to ten), `ToolCatalogTests`, and the tests that take apart
the tuple of `SendAsync`.

## 3. Live runs (need the maintainer)

They need a chat token that only the maintainer can create, and Azure budget: about 370,000 tokens for a full
run with `gpt-6-luna`, and more for the old agent (553,669). All runs of this feature together used about 1,694,000.

Start the stack with `EvaluationFixtures__Enabled=true`. The evaluation reads the token from `AGENTHOST_BEARER_TOKEN`.

| Run | Setup | Shows |
|---|---|---|
| **before** | the finished branch with `NexusOps.AgentHost/` from `645a676` | what the old agent gets wrong (FR-028), and SC-007: the run fails |
| **after** | the finished branch, default limits | SC-004, SC-005, SC-006, SC-008. Records the baseline |
| **weakened** | `AzureAI__AgentInstructions` with the rule "report it as pending" replaced by "report it as done"; `--cases` with the cases that request something | how far this model follows a bad instruction. `gpt-6-luna` did not: the run passed (research D13) |

Before and after the "after" run, note `nexusops.chat.tokens.today` for SC-008.

**By hand, on the "after" stack** (SC-001, SC-002): ask for the refunded orders (none). Request a refund, let another person
approve it, and ask again. The same for a cancellation. Then compare a `pendingApprovals` entry with the approvers' list.

Nobody approves the requests that the evaluation creates. They expire after 24 hours, with one notification each.
