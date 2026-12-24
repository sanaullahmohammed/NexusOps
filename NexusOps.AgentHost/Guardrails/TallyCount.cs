namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// One instance's view of one count of the day: the shared one, or one caller's (feature 043 D1). Not
/// thread-safe: <see cref="DailyTokenBudget"/> guards it with its lock.
/// </summary>
internal sealed class TallyCount
{
    /// <summary>What this instance has charged today.</summary>
    public long Mine { get; private set; }

    /// <summary>How much of <see cref="Mine"/> the store has confirmed.</summary>
    public long Confirmed { get; private set; }

    /// <summary>The largest total of the other instances seen today.</summary>
    public long Others { get; private set; }

    /// <summary>When the store was last read, or a read was started.</summary>
    public DateTimeOffset Refreshed { get; set; } = DateTimeOffset.MinValue;

    public long Total => Others + Mine;

    public void Charge(long tokens) => Mine += tokens;

    /// <summary>Takes over a reply. Within a day every number only grows, and replies can arrive out of order.</summary>
    public void Apply(TallyReading reading, DateTimeOffset now)
    {
        Others = Math.Max(Others, reading.DayTotal - reading.InstanceTotal);
        Confirmed = Math.Max(Confirmed, reading.InstanceTotal);
        Refreshed = now;
    }

    /// <summary>The store has lost what it had confirmed.</summary>
    public void Forget() => Confirmed = 0;
}
