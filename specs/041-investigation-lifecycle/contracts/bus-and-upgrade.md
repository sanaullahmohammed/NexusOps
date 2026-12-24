# Contract: Bus, Upgrade and Rollback

## Bus

| Message | Trust class | Publisher | Consumer |
|---|---|---|---|
| `OrderInvestigationOverdue` | internal | `workflow-orchestrator` | `OrderInvestigationSagaState` (`workflow-orchestrator`) |

Only the rights of `workflow-orchestrator` grow, by this one name. No existing message changes.

## Upgrade (FR-024)

1. **Decide about the retention time first.** The first start removes the personal data of every action that ended more than 30 days ago, and deletes
   every investigation that ended more than 7 days ago. This cannot be undone. To keep more, set `OrderAction__RetentionDays` and
   `OrderInvestigation__RetentionDays` before that start.
2. The broker definitions, then the orchestrator. Locally, the AppHost does both.

The order matters. With the old definitions, the broker refuses the new name when the orchestrator sets up its investigation queue. The
orchestrator then reports unhealthy, as after any refused queue (feature 028).

Actions that wait for a decision are not affected.

## Rollback (FR-025)

The orchestrator first, then the definitions. The previous version starts on the upgraded database and gives the same answers (research D3). It ends no stuck
investigation and cleans up nothing. Removed data does not come back.
