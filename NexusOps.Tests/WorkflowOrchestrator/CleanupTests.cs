using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.Hosting;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-019 to FR-021, research D1, D2, D5): the two clean-ups, over lists that answer with the
/// real expressions. Both run through one theory, because they must behave alike.
/// </summary>
public sealed class CleanupTests : IAsyncDisposable
{
    private const string SecretText = "host db.internal:5432 SELECT secret FROM orders";

    /// <summary>Moves on every reading, so a run that reads it twice shows two times.</summary>
    private sealed class TickingTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private long _ticks;

        public override DateTimeOffset GetUtcNow() => start + TimeSpan.FromSeconds(Interlocked.Increment(ref _ticks));
    }

    /// <summary>One of the two clean-ups, with its store, its events and its rows.</summary>
    private sealed record Subject(
        PeriodicCheck Cleanup, string DoneEvent, string FailedEvent, int RetentionDays,
        Action<TimeSpan, int> AddEnded, Action<Func<string, CancellationToken, Task>?> SetHook,
        Func<IReadOnlyList<(string Call, int Size)>> Calls, Func<IReadOnlyList<DateTimeOffset>> Cuts);

    private readonly CapturingLoggerProvider _logs = new();
    private readonly TimeProvider _clock = new TickingTimeProvider(FixedTimeProvider.DefaultNow);
    private readonly ServiceProvider _provider;
    private readonly InMemoryRetentionStore _actions;
    private readonly InMemoryInvestigationStore _investigations;

    public CleanupTests()
    {
        var configuration = new ConfigurationBuilder().Build();
        _provider = new ServiceCollection()
            .AddSingleton(_clock)
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs))
            .AddOrderActionLifecycle(configuration)
            .AddOrderInvestigationLifecycle(configuration)
            .AddSingleton<InMemoryRetentionStore>()
            .AddScoped<IOrderActionRetentionStore>(p => p.GetRequiredService<InMemoryRetentionStore>())
            .AddSingleton<InMemoryInvestigationStore>()
            .AddScoped<IOrderInvestigationStore>(p => p.GetRequiredService<InMemoryInvestigationStore>())
            .AddSingleton<OrderActionCleanup>()
            .AddSingleton<OrderInvestigationCleanup>()
            .BuildServiceProvider(true);
        _actions = _provider.GetRequiredService<InMemoryRetentionStore>();
        _investigations = _provider.GetRequiredService<InMemoryInvestigationStore>();
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private Subject Get(string kind)
    {
        Subject subject = kind == "actions"
            ? new(_provider.GetRequiredService<OrderActionCleanup>(), "order_action.personal_data_removed", "order_action.cleanup_failed", 30,
                (age, count) => _actions.Rows.AddRange(Enumerable.Range(0, count).Select(_ => new OrderActionSagaState
                {
                    CorrelationId = Guid.NewGuid(), CurrentState = "Completed", OrderId = "ORD-0004",
                    ExecutionOutcome = OrderActionExecutionOutcome.Executed, RequestedByName = "alice",
                    RequestedAt = FixedTimeProvider.DefaultNow - age, CompletedAt = FixedTimeProvider.DefaultNow - age
                })),
                hook => _actions.Before = hook, () => [.. _actions.Calls], () => [.. _actions.Cuts])
            : new(_provider.GetRequiredService<OrderInvestigationCleanup>(), "order_investigation.deleted", "order_investigation.cleanup_failed", 7,
                (age, count) => _investigations.Rows.AddRange(Enumerable.Range(0, count).Select(_ => new OrderInvestigationSagaState
                {
                    CorrelationId = Guid.NewGuid(), CurrentState = "Completed", OrderId = "ORD-0004",
                    StartedAt = FixedTimeProvider.DefaultNow - age, CompletedAt = FixedTimeProvider.DefaultNow - age
                })),
                hook => _investigations.Before = hook, () => [.. _investigations.Calls], () => [.. _investigations.Cuts]);
        subject.Cleanup.CallBound = TimeSpan.FromMilliseconds(300);
        return subject;
    }

    private static object? Count(CapturingLoggerProvider.Entry entry) => entry.State.Single(p => p.Key == "Count").Value;

    [Theory]
    [InlineData("actions")]
    [InlineData("investigations")]
    public async Task ACleanup_WorksInPortionsUntilNothingIsLeft_AndLogsTheSumOnce(string kind)
    {
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays + 1), 2300);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays - 1), 5);

        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal([("find", 1000), ("change", 1000), ("find", 1000), ("change", 1000), ("find", 300), ("change", 300)], s.Calls());
        var entry = Assert.Single(_logs.Named(s.DoneEvent));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(2300, Count(entry));
        Assert.Empty(_logs.Named(s.FailedEvent));
        Assert.Equal(5, kind == "actions" ? _actions.Rows.Count(r => r.PersonalDataRemovedAt is null) : _investigations.Rows.Count);
    }

    [Theory]
    [InlineData("actions")]
    [InlineData("investigations")]
    public async Task ExactlyOnePortion_EndsWithOneMoreSearch(string kind)
    {
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays + 1), 1000);

        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal([("find", 1000), ("change", 1000), ("find", 0)], s.Calls());
    }

    [Theory]
    [InlineData("actions")]
    [InlineData("investigations")]
    public async Task NothingDue_ChangesNothing_AndLogsNothing(string kind)
    {
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays - 1), 3);

        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal([("find", 0)], s.Calls());
        Assert.DoesNotContain(_logs.Entries, e => e.Category.StartsWith("NexusOps", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("actions")]
    [InlineData("investigations")]
    public async Task OneRun_ReadsTheClockOnce_AndUsesTheRetentionTime(string kind)
    {
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays + 1), 1500);

        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal(4, s.Cuts().Count);
        var cut = Assert.Single(s.Cuts().Distinct());
        Assert.InRange(cut, FixedTimeProvider.DefaultNow.AddDays(-s.RetentionDays), FixedTimeProvider.DefaultNow.AddDays(-s.RetentionDays).AddSeconds(30));
        if (kind == "actions") Assert.Equal(cut.AddDays(30), Assert.Single(_actions.RemovedAt.Distinct()));
    }

    [Theory]
    [InlineData("actions", false)]
    [InlineData("actions", true)]
    [InlineData("investigations", false)]
    [InlineData("investigations", true)]
    public async Task AFailureInTheThirdPortion_LogsTheSumSoFarAndTheFailure_AndTheNextRunFinishes(string kind, bool hangs)
    {
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays + 1), 2300);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changes = 0;
        s.SetHook((call, _) => call != "change" || ++changes < 3 ? Task.CompletedTask
            : hangs ? never.Task : throw new InvalidOperationException(SecretText));

        var watch = Stopwatch.StartNew();
        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "A call that hangs must end at its limit.");
        Assert.Equal(2000, Count(Assert.Single(_logs.Named(s.DoneEvent))));
        var failed = Assert.Single(_logs.Named(s.FailedEvent));
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.Null(failed.Exception);
        Assert.EndsWith(hangs ? nameof(TimeoutException) : nameof(InvalidOperationException), failed.Message);
        Assert.DoesNotContain(SecretText, failed.Message);

        s.SetHook(null);
        never.TrySetCanceled();
        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal([2000, 300], _logs.Named(s.DoneEvent).Select(Count));
        Assert.Single(_logs.Named(s.FailedEvent));
    }

    [Theory]
    [InlineData("actions")]
    [InlineData("investigations")]
    public async Task APortionThatChangesNothing_EndsTheRun(string kind)
    {
        // Another orchestrator was faster. The next run looks again; this one must not turn in a circle.
        var s = Get(kind);
        s.AddEnded(TimeSpan.FromDays(s.RetentionDays + 1), 1000);
        s.SetHook((call, _) =>
        {
            if (call == "change") { _actions.Rows.Clear(); _investigations.Rows.Clear(); }
            return Task.CompletedTask;
        });

        await s.Cleanup.CheckAsync(CancellationToken.None);

        Assert.Equal([("find", 1000), ("change", 0)], s.Calls());
        Assert.Empty(_logs.Named(s.DoneEvent));
        Assert.Empty(_logs.Named(s.FailedEvent));
    }

    [Fact]
    public async Task TheServices_RunAtTheStart_ThenAtTheirInterval_AndAFailureStopsNothing()
    {
        var logs = new CapturingLoggerProvider();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OrderAction:CleanupIntervalSeconds"] = "1",
            ["OrderInvestigation:CleanupIntervalSeconds"] = "3600"
        });
        builder.Logging.SetMinimumLevel(LogLevel.Debug).AddProvider(logs);
        builder.Services
            .AddOrderActionLifecycle(builder.Configuration)
            .AddOrderInvestigationLifecycle(builder.Configuration)
            .AddSingleton<InMemoryRetentionStore>()
            .AddScoped<IOrderActionRetentionStore>(p => p.GetRequiredService<InMemoryRetentionStore>())
            .AddSingleton<InMemoryInvestigationStore>()
            .AddScoped<IOrderInvestigationStore>(p => p.GetRequiredService<InMemoryInvestigationStore>())
            .AddHostedService<OrderActionCleanup>()
            .AddHostedService<OrderInvestigationCleanup>();
        using var host = builder.Build();
        var actions = host.Services.GetRequiredService<InMemoryRetentionStore>();
        var investigations = host.Services.GetRequiredService<InMemoryInvestigationStore>();
        var failures = 0;
        actions.Before = (_, _) => Interlocked.Increment(ref failures) == 1 ? throw new InvalidOperationException(SecretText) : Task.CompletedTask;

        await host.StartAsync();
        try
        {
            // The first run fails; two more follow. The other clean-up runs once and then waits an hour.
            var until = Stopwatch.StartNew();
            while (actions.Calls.Count < 2 || investigations.Calls.IsEmpty)
            {
                Assert.True(until.Elapsed < TimeSpan.FromSeconds(15), "The clean-ups did not run in time.");
                await Task.Delay(20);
            }

            Assert.Single(logs.Named("order_action.cleanup_failed"));
            Assert.True(until.Elapsed > TimeSpan.FromSeconds(1.5), "The clean-up ran more often than its interval allows.");
            Assert.Single(investigations.Calls);
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
