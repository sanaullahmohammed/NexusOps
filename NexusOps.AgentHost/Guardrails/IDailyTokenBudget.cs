namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The shared daily model-token budget (feature 018 FR-006 to FR-008, FR-014). The chat guardrail
/// filter asks whether it is exhausted; <see cref="Services.AgentService"/> records what each model
/// call consumed.
/// </summary>
public interface IDailyTokenBudget
{
    /// <summary>True once today's tokens, as this instance sees them, have reached the limit.</summary>
    bool IsExhausted();

    /// <summary>Re-reads the shared tally when this instance's view is stale. Never throws.</summary>
    Task RefreshIfStaleAsync();

    /// <summary>Charges <paramref name="tokens"/> to today's budget. Never throws.</summary>
    Task RecordAsync(long tokens);

    /// <summary>Today's tokens as this instance sees them: shared total plus unflushed local usage.</summary>
    long TotalToday { get; }

    /// <summary>Whole seconds until the budget resets at 00:00 UTC, at least 1.</summary>
    int SecondsUntilReset();
}
