using System.Diagnostics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-001, FR-002, FR-021, research D4): the periodic check for overdue investigations, over
/// a list and MassTransit's in-memory harness. What every periodic check shares (its timer, a call that
/// hangs, its scope) is <c>PeriodicCheck</c>, which <c>OrderActionDeadlineSweepTests</c> covers.
/// </summary>
public sealed class OrderInvestigationSweepTests : IAsyncLifetime
{
    private const string SecretText = "host db.internal:5432 SELECT secret FROM orders";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly ManualTimeProvider _clock = new(FixedTimeProvider.DefaultNow);
    private readonly CapturingLoggerProvider _logs = new();
    private readonly ServiceProvider _provider;
    private readonly ITestHarness _harness;
    private readonly InMemoryInvestigationStore _store;
    private readonly OrderInvestigationSweep _sweep;
    private Func<Task>? _onPublish;

    public OrderInvestigationSweepTests()
    {
        _provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs))
            .AddOrderInvestigationLifecycle(new ConfigurationBuilder().Build())
            .AddSingleton<InMemoryInvestigationStore>()
            .AddScoped<IOrderInvestigationStore>(p => p.GetRequiredService<InMemoryInvestigationStore>())
            .AddSingleton<OrderInvestigationSweep>()
            .AddMassTransitTestHarness(x => x.UsingInMemory((context, cfg) =>
            {
                cfg.ConfigurePublish(p => p.UseExecuteAsync(async _ => { if (_onPublish is { } hook) await hook(); }));
                cfg.ConfigureEndpoints(context);
            }))
            .BuildServiceProvider(true);
        _harness = _provider.GetRequiredService<ITestHarness>();
        _store = _provider.GetRequiredService<InMemoryInvestigationStore>();
        _sweep = _provider.GetRequiredService<OrderInvestigationSweep>();
        _sweep.CallBound = TimeSpan.FromMilliseconds(300);
    }

    public async Task InitializeAsync() => await _harness.Start();

    public async Task DisposeAsync() => await _provider.DisposeAsync();

    private Guid Add(string state, TimeSpan age, DateTimeOffset now)
    {
        var id = Guid.NewGuid();
        _store.Rows.Add(new OrderInvestigationSagaState { CorrelationId = id, CurrentState = state, OrderId = "ORD-0003", StartedAt = now - age });
        return id;
    }

    private async Task<IReadOnlyList<IPublishedMessage<OrderInvestigationOverdue>>> PublishedAsync(int count)
    {
        var until = Stopwatch.StartNew();
        while (_harness.Published.Select<OrderInvestigationOverdue>().Count() < count)
        {
            Assert.True(until.Elapsed < TimeSpan.FromSeconds(10), "The messages were not published in time.");
            await Task.Delay(10);
        }

        return [.. _harness.Published.Select<OrderInvestigationOverdue>()];
    }

    [Fact]
    public async Task ACheck_PublishesOneMessageForEachOverdueInvestigation_OldestFirst_WithAMinuteToLive()
    {
        _clock.Advance(TimeSpan.FromHours(2));
        var now = _clock.GetUtcNow();
        var second = Add("Investigating", Limit, now);
        var first = Add("Investigating", TimeSpan.FromHours(1), now);
        Add("Investigating", Limit - TimeSpan.FromSeconds(1), now);
        Add("Completed", TimeSpan.FromHours(1), now);
        Add("Failed", TimeSpan.FromHours(1), now);

        await _sweep.CheckAsync(CancellationToken.None);

        var published = await PublishedAsync(2);
        Assert.Equal([first, second], published.Select(m => m.Context.Message.CorrelationId));
        Assert.All(published, m => Assert.Equal(TimeSpan.FromMinutes(1), m.Context.TimeToLive));
        Assert.Empty(_logs.Named("order_investigation.sweep_failed"));
    }

    [Fact]
    public async Task InTheFirstMinuteAfterTheStart_NothingIsPublished_HoweverOldTheInvestigation()
    {
        var id = Add("Investigating", TimeSpan.FromDays(9), _clock.GetUtcNow());

        _clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await _sweep.CheckAsync(CancellationToken.None);
        Assert.Empty(_harness.Published.Select<OrderInvestigationOverdue>());

        _clock.Advance(TimeSpan.FromSeconds(1));
        await _sweep.CheckAsync(CancellationToken.None);
        Assert.Equal(id, Assert.Single(await PublishedAsync(1)).Context.Message.CorrelationId);
    }

    [Fact]
    public void TheQuery_AgreesWithTheSagasOwnRule()
    {
        // Every age around the limit, against every distance from the orchestrator's start.
        var limit = _provider.GetRequiredService<OrderInvestigationLimit>();
        var compared = 0;
        foreach (var sinceStart in new[] { 0, 59, 60, 61, 7200 })
        {
            var now = limit.StartedAt + TimeSpan.FromSeconds(sinceStart);
            foreach (var age in new[] { 0, 59, 60, 61, 7200, 90000 })
            {
                foreach (var state in new[] { "Investigating", "Completed", "Failed" })
                {
                    var row = new OrderInvestigationSagaState
                    {
                        CorrelationId = Guid.NewGuid(), CurrentState = state, OrderId = "ORD-0003", StartedAt = now - TimeSpan.FromSeconds(age)
                    };
                    var found = OrderInvestigationQueries.Overdue(new[] { row }.AsQueryable(), limit, now).Any();
                    Assert.Equal(limit.IsOverdue(row, now), found);
                    Assert.Equal(state == "Investigating" && age >= 60 && sinceStart >= 60, found);
                    compared++;
                }
            }
        }

        Assert.Equal(90, compared);
    }

    [Fact]
    public async Task ACheck_ReadsAtMost500()
    {
        _clock.Advance(TimeSpan.FromHours(2));
        for (var i = 0; i < 501; i++) Add("Investigating", TimeSpan.FromHours(1) + TimeSpan.FromSeconds(i), _clock.GetUtcNow());

        await _sweep.CheckAsync(CancellationToken.None);

        Assert.Equal(("overdue", 500), Assert.Single(_store.Calls));
    }

    [Theory]
    [InlineData("read throws")]
    [InlineData("read hangs")]
    [InlineData("publish throws")]
    [InlineData("publish hangs")]
    public async Task AFailure_IsLoggedByTypeOnly_AndTheNextCheckWorks(string failure)
    {
        _clock.Advance(TimeSpan.FromHours(2));
        var id = Add("Investigating", TimeSpan.FromHours(1), _clock.GetUtcNow());
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        switch (failure)
        {
            case "read throws": _store.Before = (_, _) => throw new InvalidOperationException(SecretText); break;
            case "read hangs": _store.Before = (_, _) => never.Task; break;
            case "publish throws": _onPublish = () => throw new InvalidOperationException(SecretText); break;
            case "publish hangs": _onPublish = () => never.Task; break;
        }

        await _sweep.CheckAsync(CancellationToken.None);

        var entry = Assert.Single(_logs.Named("order_investigation.sweep_failed"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Null(entry.Exception);
        Assert.EndsWith(failure.EndsWith("hangs", StringComparison.Ordinal) ? nameof(TimeoutException) : nameof(InvalidOperationException), entry.Message);
        Assert.DoesNotContain(SecretText, entry.Message);

        _store.Before = null;
        _onPublish = null;
        never.TrySetCanceled();
        await _sweep.CheckAsync(CancellationToken.None);

        Assert.Contains(await PublishedAsync(1), m => m.Context.Message.CorrelationId == id);
        Assert.Single(_logs.Named("order_investigation.sweep_failed"));
    }
}
