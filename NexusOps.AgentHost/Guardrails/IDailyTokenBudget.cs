using NexusOps.AgentHost.Services;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The shared daily model-token budget (feature 018 FR-006 to FR-008, FR-014), and each caller's share of
/// it (feature 043). The chat guardrail filter asks whether they are exhausted;
/// <see cref="Services.AgentService"/> records what each model call consumed.
/// </summary>
public interface IDailyTokenBudget
{
    /// <summary>
    /// Connects to the shared count and reads it once, when the service starts. Until this has ended, a write
    /// that fails is not logged; if it fails itself, that is logged once. Throws only if cancelled.
    /// </summary>
    Task WarmUpAsync(CancellationToken cancellationToken);

    /// <summary>True once today's tokens, as this instance sees them, have reached the limit.</summary>
    bool IsExhausted();

    /// <summary>True once <paramref name="caller"/>'s tokens of today have reached one caller's share.</summary>
    bool IsCallerExhausted(SessionOwner caller);

    /// <summary>Re-reads the shared count and the caller's own when this instance's view of one of them is stale. Never throws.</summary>
    Task RefreshIfStaleAsync(SessionOwner? caller);

    /// <summary>Charges <paramref name="tokens"/> to today's budget and to <paramref name="caller"/>'s share. Never throws.</summary>
    Task RecordAsync(long tokens, SessionOwner caller);

    /// <summary>Today's tokens as this instance sees them: shared total plus unflushed local usage.</summary>
    long TotalToday { get; }

    /// <summary>Whole seconds until the budget resets at 00:00 UTC, at least 1.</summary>
    int SecondsUntilReset();
}
