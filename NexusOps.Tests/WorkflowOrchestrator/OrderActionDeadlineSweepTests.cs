using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032 (FR-002, FR-025, FR-027, research D1, D10): the periodic check. A fake reader answers the
/// check's reads, MassTransit's in-memory harness is the bus, and a publish filter makes a publish
/// throw or hang. Every bound is shortened to a fraction of a second. Only the service's own timer runs in
/// real time.
/// </summary>
public class OrderActionDeadlineSweepTests
{
    private const string SecretText = "host db.internal:5432 SELECT secret FROM orders";
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan ShortBound = TimeSpan.FromMilliseconds(300);

    public enum Step { Backlog, Overdue, Publish }

    public enum Fault { Throws, HangsHonouringItsToken, HangsIgnoringItsToken }

    /// <summary>A call that never returns, until the test lets it end.</summary>
    private sealed class Gate<T>
    {
        private readonly TaskCompletionSource<T> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _source.Task;

        public void Release() => _source.TrySetCanceled();

        public void Complete(T value) => _source.TrySetResult(value);

        public void Fail(Exception exception) => _source.TrySetException(exception);
    }

    /// <summary>What the fake reader and the publish filter do, and what they saw.</summary>
    private sealed class Behaviour
    {
        private readonly ConcurrentBag<Action<Exception?>> _releases = [];
        private int _backlogCalls, _overdueCalls, _publishAttempts, _scopesDisposed;

        public Func<DateTimeOffset, CancellationToken, Task<PendingBacklog>> Backlog { get; set; } =
            (_, _) => Task.FromResult(new PendingBacklog(0, null));

        public Func<DateTimeOffset, CancellationToken, Task<IReadOnlyList<Guid>>> Overdue { get; set; } =
            (_, _) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Func<PublishContext, Task>? OnPublish { get; set; }

        public ConcurrentQueue<DateTimeOffset> BacklogNows { get; } = [];
        public ConcurrentQueue<DateTimeOffset> OverdueNows { get; } = [];
        public ConcurrentQueue<(Guid Reference, TimeSpan? TimeToLive)> Publishes { get; } = [];

        public int BacklogCalls => Volatile.Read(ref _backlogCalls);
        public int OverdueCalls => Volatile.Read(ref _overdueCalls);
        public int PublishAttempts => Volatile.Read(ref _publishAttempts);
        public int ScopesDisposed => Volatile.Read(ref _scopesDisposed);

        public Gate<T> NewGate<T>()
        {
            var gate = new Gate<T>();
            _releases.Add(failWith => { if (failWith is null) gate.Release(); else gate.Fail(failWith); });
            return gate;
        }

        /// <summary>Lets every hanging call end: cancelled, or failed with <paramref name="failWith"/>.</summary>
        public void ReleaseAll(Exception? failWith = null)
        {
            foreach (var release in _releases) release(failWith);
        }

        public void CountBacklog() => Interlocked.Increment(ref _backlogCalls);
        public void CountOverdue() => Interlocked.Increment(ref _overdueCalls);
        public void CountPublish() => Interlocked.Increment(ref _publishAttempts);
        public void CountScopeDisposed() => Interlocked.Increment(ref _scopesDisposed);
    }

    /// <summary>One per scope, so a test sees when the check's scope is disposed of. It answers only the two reads the check makes.</summary>
    private sealed class TrackedReader(Behaviour behaviour) : IOrderActionReader, IDisposable
    {
        public Task<PendingBacklog> ReadBacklogAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            behaviour.CountBacklog();
            behaviour.BacklogNows.Enqueue(now);
            return behaviour.Backlog(now, cancellationToken);
        }

        public Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            behaviour.CountOverdue();
            behaviour.OverdueNows.Enqueue(now);
            return behaviour.Overdue(now, cancellationToken);
        }

        public Task<IReadOnlyList<OrderActionSagaState>> ReadPendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The periodic check never reads the list's page.");

        public Task<int> CountPendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The periodic check never counts the list.");

        public void Dispose() => behaviour.CountScopeDisposed();
    }

    /// <summary>A clock that moves on every reading, so a check that reads it twice shows two times.</summary>
    private sealed class TickingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private long _ticks;

        public override DateTimeOffset GetUtcNow() => start + TimeSpan.FromSeconds(Interlocked.Increment(ref _ticks));
    }

    /// <summary>The two gauges' current readings, taken as the exporter takes them.</summary>
    private sealed class Gauges : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Dictionary<string, double> _readings = [];
        private readonly Lock _lock = new();

        public Gauges(IMeterFactory scope)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OrderActionMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => Record(instrument.Name, value));
            _listener.SetMeasurementEventCallback<double>((instrument, value, _, _) => Record(instrument.Name, value));
            _listener.Start();
        }

        private void Record(string name, double value)
        {
            lock (_lock) { _readings[name] = value; }
        }

        /// <summary>The waiting count and the oldest age; <c>null</c> for a gauge that reported nothing.</summary>
        public (double? Pending, double? OldestAge) Read()
        {
            lock (_lock) { _readings.Clear(); }
            _listener.RecordObservableInstruments();
            lock (_lock)
            {
                return (
                    _readings.TryGetValue("nexusops.order_action.pending", out var pending) ? pending : null,
                    _readings.TryGetValue("nexusops.order_action.pending.oldest_age", out var age) ? age : null);
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private Rig(ServiceProvider provider, Behaviour behaviour, CapturingLoggerProvider logs, TimeProvider clock)
        {
            _provider = provider;
            Behaviour = behaviour;
            Logs = logs;
            Clock = clock;
            Harness = provider.GetRequiredService<ITestHarness>();
            Sweep = provider.GetRequiredService<OrderActionDeadlineSweep>();
            Sweep.CallBound = ShortBound;
            Gauges = new Gauges(provider.GetRequiredService<IMeterFactory>());
        }

        public Behaviour Behaviour { get; }
        public CapturingLoggerProvider Logs { get; }
        public TimeProvider Clock { get; }
        public ITestHarness Harness { get; }
        public OrderActionDeadlineSweep Sweep { get; }
        public Gauges Gauges { get; }

        public static async Task<Rig> StartAsync(TimeProvider? clock = null)
        {
            var behaviour = new Behaviour();
            var logs = new CapturingLoggerProvider();
            clock ??= new ManualTimeProvider(Start);

            var provider = new ServiceCollection()
                .AddSingleton(clock)
                .AddLogging(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(logs))
                .AddOrderActionMetrics()
                .AddOrderActionLifecycle(new ConfigurationBuilder().Build())
                .AddScoped<IOrderActionReader>(_ => new TrackedReader(behaviour))
                .AddSingleton<OrderActionDeadlineSweep>()
                .AddMassTransitTestHarness(x => x.UsingInMemory((context, cfg) =>
                {
                    cfg.ConfigurePublish(p => p.UseExecuteAsync(async ctx =>
                    {
                        if (ctx is not PublishContext<OrderActionOverdue> overdue) return;

                        behaviour.CountPublish();
                        behaviour.Publishes.Enqueue((overdue.Message.CorrelationId, overdue.TimeToLive));
                        if (behaviour.OnPublish is { } hook) await hook(ctx);
                    }));
                    cfg.ConfigureEndpoints(context);
                }))
                .BuildServiceProvider(true);

            var rig = new Rig(provider, behaviour, logs, clock);
            await rig.Harness.Start();
            return rig;
        }

        public async ValueTask DisposeAsync()
        {
            Behaviour.ReleaseAll();
            Gauges.Dispose();
            await _provider.DisposeAsync();
        }
    }

    private static Guid[] References(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];

    private static async Task EventuallyAsync(Func<bool> condition, int seconds = 10)
    {
        var until = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(until.Elapsed < TimeSpan.FromSeconds(seconds), "The condition did not hold within its bound.");
            await Task.Delay(20);
        }
    }

    private static void MakeItFail(Rig rig, Step step, Fault fault)
    {
        var b = rig.Behaviour;
        switch (step, fault)
        {
            case (Step.Backlog, Fault.Throws):
                b.Backlog = (_, _) => Task.FromException<PendingBacklog>(new InvalidOperationException(SecretText));
                break;
            case (Step.Backlog, Fault.HangsHonouringItsToken):
                b.Backlog = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new PendingBacklog(0, null); };
                break;
            case (Step.Backlog, Fault.HangsIgnoringItsToken):
                var backlogGate = b.NewGate<PendingBacklog>();
                b.Backlog = (_, _) => backlogGate.Task;
                break;
            case (Step.Overdue, Fault.Throws):
                b.Overdue = (_, _) => Task.FromException<IReadOnlyList<Guid>>(new InvalidOperationException(SecretText));
                break;
            case (Step.Overdue, Fault.HangsHonouringItsToken):
                b.Overdue = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return []; };
                break;
            case (Step.Overdue, Fault.HangsIgnoringItsToken):
                var overdueGate = b.NewGate<IReadOnlyList<Guid>>();
                b.Overdue = (_, _) => overdueGate.Task;
                break;
            case (Step.Publish, Fault.Throws):
                b.OnPublish = _ => throw new InvalidOperationException(SecretText);
                break;
            case (Step.Publish, Fault.HangsHonouringItsToken):
                b.OnPublish = ctx => Task.Delay(Timeout.Infinite, ctx.CancellationToken);
                break;
            case (Step.Publish, Fault.HangsIgnoringItsToken):
                var publishGate = b.NewGate<bool>();
                b.OnPublish = _ => publishGate.Task;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(step));
        }
    }

    private static void Heal(Rig rig)
    {
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(0, null));
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>([]);
        rig.Behaviour.OnPublish = null;
    }

    // ---- One check ----

    [Fact]
    public async Task OneCheck_PublishesOneMessagePerReference_InTheReadersOrder_WithAnHourToLive()
    {
        await using var rig = await Rig.StartAsync();
        var references = References(4);
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(references);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal(references, rig.Behaviour.Publishes.Select(p => p.Reference));
        await EventuallyAsync(() => rig.Harness.Published.Select<OrderActionOverdue>().Count() == 4);
        Assert.All(
            rig.Harness.Published.Select<OrderActionOverdue>(),
            m => Assert.Equal(TimeSpan.FromHours(1), m.Context.TimeToLive));
        Assert.Empty(rig.Logs.Named("order_action.sweep_failed"));
    }

    [Fact]
    public async Task OneCheck_PublishesToTheBus_NotThroughTheScopedOutbox()
    {
        await using var rig = await Rig.StartAsync();
        var references = References(2);
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(references);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        // The messages leave the process: a message kept for a SaveChanges that never comes would not show here.
        await EventuallyAsync(() => rig.Harness.Published.Select<OrderActionOverdue>().Count() == 2);
        Assert.Equal(
            references.Order(),
            rig.Harness.Published.Select<OrderActionOverdue>().Select(m => m.Context.Message.CorrelationId).Order());
    }

    [Fact]
    public async Task OneCheck_WithNothingDue_PublishesNothing_AndLogsNothing()
    {
        await using var rig = await Rig.StartAsync();

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Empty(rig.Behaviour.Publishes);
        Assert.Empty(rig.Logs.Named("order_action.sweep"));
        Assert.Equal(1, rig.Behaviour.BacklogCalls);
        Assert.Equal(1, rig.Behaviour.OverdueCalls);
    }

    [Fact]
    public async Task OneCheck_WithSomethingDue_LogsTheNumberAtDebug()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(3));

        await rig.Sweep.CheckAsync(CancellationToken.None);

        var entry = Assert.Single(rig.Logs.Named("order_action.sweep "));
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Equal("order_action.sweep 3", entry.Message);
        Assert.Contains(entry.State, p => p.Key == "Due" && Equals(p.Value, 3));
    }

    [Fact]
    public async Task OneCheck_ReadsTheClockOnce_ForBothReads()
    {
        await using var rig = await Rig.StartAsync(new TickingTimeProvider(Start));
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(2));

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal(rig.Behaviour.BacklogNows.Single(), rig.Behaviour.OverdueNows.Single());
    }

    [Fact]
    public async Task TheCheckNeverWritesAnythingAboutACaller_OrAReason()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(2));
        rig.Behaviour.OnPublish = _ => throw new InvalidOperationException(SecretText);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.All(rig.Logs.Entries, e =>
        {
            Assert.DoesNotContain("db.internal", e.Message);
            Assert.DoesNotContain("secret", e.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(e.Exception);
        });
    }

    // ---- The gauges ----

    [Fact]
    public async Task Gauges_ReportNothing_BeforeTheFirstCheck()
    {
        await using var rig = await Rig.StartAsync();

        Assert.Equal((null, null), rig.Gauges.Read());
    }

    [Fact]
    public async Task Gauges_AfterACheck_HoldTheCount_AndAnAgeThatKeepsGrowing()
    {
        var clock = new ManualTimeProvider(Start);
        await using var rig = await Rig.StartAsync(clock);
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(3, Start - TimeSpan.FromMinutes(10)));

        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal((3d, 600d), rig.Gauges.Read());

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal((3d, 630d), rig.Gauges.Read());
        Assert.Equal(1, rig.Behaviour.BacklogCalls);
    }

    [Fact]
    public async Task Gauges_ForAnEmptyQueue_AreZeroAndZero_NotAbsent()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(0, null));

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal((0d, 0d), rig.Gauges.Read());
    }

    [Fact]
    public async Task Gauges_AreStillCorrect_IfEveryPublishFails()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(5, Start - TimeSpan.FromMinutes(1)));
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(3));
        MakeItFail(rig, Step.Publish, Fault.Throws);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal((5d, 60d), rig.Gauges.Read());
        Assert.Single(rig.Logs.Named("order_action.sweep_failed"));
    }

    [Theory]
    [InlineData(Fault.Throws)]
    [InlineData(Fault.HangsHonouringItsToken)]
    [InlineData(Fault.HangsIgnoringItsToken)]
    public async Task Gauges_AfterAFailedBacklogRead_ReportNothing_UntilTheNextCheckReads(Fault fault)
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(2, Start - TimeSpan.FromMinutes(1)));
        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal((2d, 60d), rig.Gauges.Read());

        MakeItFail(rig, Step.Backlog, fault);
        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal((null, null), rig.Gauges.Read());

        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(1, Start));
        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal((1d, 0d), rig.Gauges.Read());
    }

    [Fact]
    public async Task Gauges_KeepTheBacklog_IfOnlyTheOverdueReadFails()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(2, Start - TimeSpan.FromMinutes(1)));
        MakeItFail(rig, Step.Overdue, Fault.Throws);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal((2d, 60d), rig.Gauges.Read());
    }

    // ---- A failure in each step ----

    [Theory]
    [InlineData(Step.Backlog, Fault.Throws)]
    [InlineData(Step.Overdue, Fault.Throws)]
    [InlineData(Step.Publish, Fault.Throws)]
    [InlineData(Step.Backlog, Fault.HangsHonouringItsToken)]
    [InlineData(Step.Overdue, Fault.HangsHonouringItsToken)]
    [InlineData(Step.Publish, Fault.HangsHonouringItsToken)]
    [InlineData(Step.Backlog, Fault.HangsIgnoringItsToken)]
    [InlineData(Step.Overdue, Fault.HangsIgnoringItsToken)]
    [InlineData(Step.Publish, Fault.HangsIgnoringItsToken)]
    public async Task AFailure_EndsTheCheck_IsLoggedByTypeOnly_AndTheNextCheckWorks(Step step, Fault fault)
    {
        await using var rig = await Rig.StartAsync();
        var references = References(3);
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(references);
        MakeItFail(rig, step, fault);
        if (step == Step.Overdue) rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(0, null));

        var watch = Stopwatch.StartNew();
        await rig.Sweep.CheckAsync(CancellationToken.None); // nothing may leave the check
        watch.Stop();

        // A call that was given up ends the check at the bound, not at the call's own pace.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The check took {watch.Elapsed}.");

        var entry = Assert.Single(rig.Logs.Named("order_action.sweep_failed"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        var expectedType = fault == Fault.Throws ? nameof(InvalidOperationException) : nameof(TimeoutException);
        Assert.Equal($"order_action.sweep_failed {expectedType}", entry.Message);
        Assert.Contains(entry.State, p => p.Key == "ExceptionType" && Equals(p.Value, expectedType));
        Assert.Null(entry.Exception);
        Assert.All(rig.Logs.Entries, e => Assert.DoesNotContain("db.internal", e.Message));

        // The step that failed ends the check: later steps did not run.
        if (step == Step.Backlog) Assert.Equal(0, rig.Behaviour.OverdueCalls);
        if (step != Step.Publish) Assert.Empty(rig.Behaviour.Publishes);

        // The next check starts again, and works.
        Heal(rig);
        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Single(rig.Logs.Named("order_action.sweep_failed"));
        Assert.Equal(2, rig.Behaviour.BacklogCalls);
    }

    [Theory]
    [InlineData(Fault.HangsHonouringItsToken)]
    [InlineData(Fault.HangsIgnoringItsToken)]
    public async Task AHangingPublish_EndsTheCheckAtOnce_NotOncePerReference(Fault fault)
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(6));
        MakeItFail(rig, Step.Publish, fault);

        var watch = Stopwatch.StartNew();
        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal(1, rig.Behaviour.PublishAttempts);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The check took {watch.Elapsed}.");
        Assert.Equal("order_action.sweep_failed TimeoutException", Assert.Single(rig.Logs.Named("order_action.sweep_failed")).Message);
    }

    [Fact]
    public async Task APublishThatFailsLate_AfterItWasGivenUp_IsObserved_AndLogsNothingMore()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(1));
        var gate = rig.Behaviour.NewGate<bool>();
        rig.Behaviour.OnPublish = _ => gate.Task;

        await rig.Sweep.CheckAsync(CancellationToken.None);
        gate.Fail(new InvalidOperationException(SecretText));
        await Task.Delay(100);

        Assert.Single(rig.Logs.Named("order_action.sweep_failed"));
        Assert.All(rig.Logs.Entries, e => Assert.DoesNotContain("db.internal", e.Message));
    }

    [Fact]
    public async Task ACheckThatShutdownCancels_ReturnsWithoutAFailureEntry()
    {
        await using var rig = await Rig.StartAsync();
        var gate = rig.Behaviour.NewGate<PendingBacklog>();
        rig.Behaviour.Backlog = (_, _) => gate.Task;
        using var stopping = new CancellationTokenSource();

        var check = rig.Sweep.CheckAsync(stopping.Token);
        await EventuallyAsync(() => rig.Behaviour.BacklogCalls == 1);
        await stopping.CancelAsync();

        await check.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(rig.Logs.Named("order_action.sweep_failed"));
    }

    // ---- The scope ----

    [Theory]
    [InlineData(Step.Backlog, false)]
    [InlineData(Step.Overdue, false)]
    [InlineData(Step.Backlog, true)]
    [InlineData(Step.Overdue, true)]
    public async Task AfterAReadThatNeverReturned_TheCheckEnds_AndTheScopeStaysUntilThatReadEnds(Step step, bool theLateReadFails)
    {
        await using var rig = await Rig.StartAsync();
        MakeItFail(rig, step, Fault.HangsIgnoringItsToken);
        if (step == Step.Overdue) rig.Behaviour.Backlog = (_, _) => Task.FromResult(new PendingBacklog(0, null));

        var watch = Stopwatch.StartNew();
        await rig.Sweep.CheckAsync(CancellationToken.None);

        // The check has ended, at its bound, and did not wait for the late disposal.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The check took {watch.Elapsed}.");
        Assert.Single(rig.Logs.Named("order_action.sweep_failed"));
        await Task.Delay(150);
        Assert.Equal(0, rig.Behaviour.ScopesDisposed);

        // It goes once the read ends, whether the read returns or fails, and nothing escapes.
        Heal(rig);
        rig.Behaviour.ReleaseAll(theLateReadFails ? new InvalidOperationException(SecretText) : null);
        await EventuallyAsync(() => rig.Behaviour.ScopesDisposed == 1);

        // The next check is not blocked by it, and disposes of its own scope when it ends.
        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal(2, rig.Behaviour.ScopesDisposed);
    }

    [Theory]
    [InlineData(Step.Backlog, Fault.Throws)]
    [InlineData(Step.Overdue, Fault.Throws)]
    [InlineData(Step.Publish, Fault.Throws)]
    [InlineData(Step.Publish, Fault.HangsHonouringItsToken)]
    [InlineData(Step.Publish, Fault.HangsIgnoringItsToken)]
    public async Task AfterEveryOtherCheck_TheScopeGoesWhenTheCheckEnds(Step step, Fault fault)
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(2));
        MakeItFail(rig, step, fault);

        await rig.Sweep.CheckAsync(CancellationToken.None);

        Assert.Equal(1, rig.Behaviour.ScopesDisposed);
    }

    [Fact]
    public async Task AfterASuccessfulCheck_TheScopeGoesWhenTheCheckEnds()
    {
        await using var rig = await Rig.StartAsync();
        rig.Behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>(References(2));

        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal(1, rig.Behaviour.ScopesDisposed);

        await rig.Sweep.CheckAsync(CancellationToken.None);
        Assert.Equal(2, rig.Behaviour.ScopesDisposed);
    }

    // ---- The service ----

    /// <summary>A real host with the service, checking every second unless a test says otherwise; the reader and the bus are the fakes.</summary>
    private static (IHost Host, Behaviour Behaviour, CapturingLoggerProvider Logs) BuildHost(int intervalSeconds = 1)
    {
        var behaviour = new Behaviour();
        var logs = new CapturingLoggerProvider();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["OrderAction:SweepIntervalSeconds"] = intervalSeconds.ToString() });
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs);
        builder.Services
            .AddSingleton<TimeProvider>(new ManualTimeProvider(Start))
            .AddOrderActionMetrics()
            .AddOrderActionLifecycle(builder.Configuration)
            .AddScoped<IOrderActionReader>(_ => new TrackedReader(behaviour))
            .AddHostedService<OrderActionDeadlineSweep>()
            .AddMassTransitTestHarness(x => x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context)));
        return (builder.Build(), behaviour, logs);
    }

    [Fact]
    public async Task TheService_ChecksAtTheStart_WithoutWaitingForTheFirstTick()
    {
        // The first tick is 30 s away, so a check within 10 s is the one at the start, also on a slow machine.
        var (host, behaviour, _) = BuildHost(intervalSeconds: 30);
        using var hosted = host;

        await host.StartAsync();
        try
        {
            await EventuallyAsync(() => behaviour.BacklogCalls >= 1, 10);
        }
        finally
        {
            behaviour.ReleaseAll();
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task TheService_ChecksAgainOnEveryTick()
    {
        var (host, behaviour, _) = BuildHost();
        using var hosted = host;

        await host.StartAsync();
        try
        {
            await EventuallyAsync(() => behaviour.BacklogCalls >= 3, 10);
        }
        finally
        {
            behaviour.ReleaseAll();
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task TheService_ARepeatedFailure_StopsNeitherTheHostNorTheChecks_AndShutdownLogsNoError()
    {
        var (host, behaviour, logs) = BuildHost();
        using var hosted = host;
        var failures = 0;
        behaviour.Backlog = (_, _) => Interlocked.Increment(ref failures) <= 2
            ? Task.FromException<PendingBacklog>(new InvalidOperationException(SecretText))
            : Task.FromResult(new PendingBacklog(0, null));
        var reference = Guid.NewGuid();
        behaviour.Overdue = (_, _) => Task.FromResult<IReadOnlyList<Guid>>([reference]);

        await host.StartAsync();
        var harness = host.Services.GetRequiredService<ITestHarness>();
        await EventuallyAsync(() => harness.Published.Select<OrderActionOverdue>().Any(), 15);
        Assert.Equal(reference, harness.Published.Select<OrderActionOverdue>().First().Context.Message.CorrelationId);

        await host.StopAsync(); // ends the service, with no exception

        Assert.Equal(2, logs.Named("order_action.sweep_failed").Count());
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error);
        Assert.All(logs.Entries, e => Assert.DoesNotContain("db.internal", e.Message));
    }

    [Fact]
    public async Task TheService_StoppedDuringAHangingRead_EndsWithoutAFailureEntry()
    {
        var (host, behaviour, logs) = BuildHost();
        using var hosted = host;
        var gate = behaviour.NewGate<PendingBacklog>();
        behaviour.Backlog = (_, _) => gate.Task;

        await host.StartAsync();
        await EventuallyAsync(() => behaviour.BacklogCalls >= 1, 5);

        var stop = host.StopAsync();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(logs.Named("order_action.sweep_failed"));
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Error);
        behaviour.ReleaseAll();
    }
}
