namespace NexusOps.Tests;

/// <summary>
/// A <see cref="TimeProvider"/> whose clock the test moves. <see cref="FixedTimeProvider"/> is not
/// enough for feature 018: a daily budget's midnight reset and its <c>Retry-After</c> value need a
/// clock that advances.
/// </summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public void Advance(TimeSpan by) => UtcNow += by;
}
