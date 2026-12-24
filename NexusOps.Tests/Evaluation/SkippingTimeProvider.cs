namespace NexusOps.Tests.Evaluation;

/// <summary>
/// <see cref="ManualTimeProvider"/> moves only its clock, so a delay on it would still wait. This one fires
/// every timer at once and moves that clock by the timer's due time, so that no test waits.
/// </summary>
internal sealed class SkippingTimeProvider(ManualTimeProvider clock) : TimeProvider
{
    public SkippingTimeProvider() : this(new ManualTimeProvider(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero)))
    {
    }

    /// <summary>Every wait that was asked for, in order.</summary>
    public List<TimeSpan> Waits { get; } = [];

    public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => clock.UtcNow.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Add(dueTime);
        clock.Advance(dueTime);
        return System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }
}
