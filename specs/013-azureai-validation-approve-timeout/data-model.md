# Data Model: 013

No persisted data. Configuration shape:

**AzureAIOptions** (section `AzureAI`, existing class, unchanged)

| Key | Rule |
|---|---|
| `Endpoint` | present (not null/whitespace/`<…>`) **and** absolute `http`/`https` URI |
| `DeploymentName` | present (not null/whitespace/`<…>`) |
| `ApiKey` | present after applying `AZURE_AI_FOUNDRY_API_KEY` fallback when the bound value is missing (D2/D3); value never echoed |
| `AgentName`, `AgentInstructions` | unchanged, not validated |

**Validation result**: one failure message per invalid key (all collected); surfaces as `OptionsValidationException` at host start.

**Approval decision request**: `ApproveOrderAction(ApprovalReference)` / `RejectOrderAction(ApprovalReference, Reason)`; outcome `OrderActionDecisionResult`. Unchanged. Timeout → HTTP 504 ProblemDetails (see contracts).
