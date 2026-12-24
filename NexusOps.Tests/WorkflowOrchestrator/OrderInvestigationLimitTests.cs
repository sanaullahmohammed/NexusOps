using System.Collections.Concurrent;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-001 to FR-008, research D4, D7): the time limit of an investigation and its two log
/// lines, on MassTransit's in-memory harness with a clock that the test moves. Every helper that sends a
/// message returns only once the saga has consumed it, so that "nothing changed" is checked afterwards.
/// </summary>
public sealed class OrderInvestigationLimitTests : IAsyncLifetime
{
    private const string OrderId = "ORD-0003";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly OrderSummary Order = new(
        OrderId, "CUST-003", "processing", 299.99m, new DateOnly(2026, 6, 15), null,
        [new OrderLineItem("SKU-ELEC-001", "Wireless Headphones Pro", 1, 299.99m)]);

    private static readonly InventoryLevel[] Levels =
        [new("SKU-ELEC-001", "Wireless Headphones Pro", "WH-EAST-01", 4711, 10, new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc))];

    private static readonly ProductDetail[] Products =
        [new("PRD-0001", "SKU-ELEC-001", "Wireless Headphones Pro", "a long description", "Electronics", 299.99m, 0.28m)];

    private readonly ManualTimeProvider _clock = new(FixedTimeProvider.DefaultNow);
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Recorder _recorder = new();
    private readonly ServiceProvider _provider;
    private readonly ITestHarness _harness;
    private readonly ISagaStateMachineTestHarness<OrderInvestigationSaga, OrderInvestigationSagaState> _saga;

    public OrderInvestigationLimitTests()
    {
        var configuration = new ConfigurationBuilder().Build();
        _provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs))
            .AddBusReplies(configuration)
            .AddOrderInvestigationLifecycle(configuration)
            .AddMassTransitTestHarness(x =>
                x.AddSagaStateMachine<OrderInvestigationSaga, OrderInvestigationSagaState>().InMemoryRepository())
            .BuildServiceProvider(true);
        _harness = _provider.GetRequiredService<ITestHarness>();
        _saga = _harness.GetSagaStateMachineHarness<OrderInvestigationSaga, OrderInvestigationSagaState>();

        // Resolved now, so that the orchestrator's start is the clock's start and not the first message's.
        _ = _provider.GetRequiredService<OrderInvestigationLimit>();
    }

    public async Task InitializeAsync()
    {
        await _harness.Start();
        _harness.Bus.ConnectConsumeObserver(_recorder);
        _harness.Bus.ConnectSendObserver(_recorder);
    }

    public async Task DisposeAsync() => await _provider.DisposeAsync();

    /// <summary>Every message once its consumer finished or faulted, every answer sent, and every fault.</summary>
    private sealed class Recorder : IConsumeObserver, ISendObserver
    {
        public ConcurrentQueue<object> Consumed { get; } = new();
        public ConcurrentQueue<Exception> Faults { get; } = new();
        public ConcurrentQueue<RootCauseInvestigationResult> Answers { get; } = new();

        public Task PreConsume<T>(ConsumeContext<T> context) where T : class => Task.CompletedTask;

        public Task PostConsume<T>(ConsumeContext<T> context) where T : class
        {
            Consumed.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception) where T : class
        {
            Faults.Enqueue(exception);
            Consumed.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task PreSend<T>(SendContext<T> context) where T : class => Task.CompletedTask;

        public Task PostSend<T>(SendContext<T> context) where T : class
        {
            if (context.Message is RootCauseInvestigationResult answer) Answers.Enqueue(answer);
            return Task.CompletedTask;
        }

        public Task SendFault<T>(SendContext<T> context, Exception exception) where T : class => Task.CompletedTask;
    }

    private async Task<Guid> StartAsync(string orderId = OrderId)
    {
        var known = _saga.Sagas.Select(_ => true).Select(s => s.Saga.CorrelationId).ToHashSet();
        _ = _harness.GetRequestClient<InvestigateOrderRootCause>()
            .GetResponse<RootCauseInvestigationResult>(new InvestigateOrderRootCause(orderId), timeout: RequestTimeout.After(s: 10))
            .ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        var ids = await _saga.Exists(x => x.OrderId == orderId && !known.Contains(x.CorrelationId), _saga.StateMachine.Investigating, Wait);
        return Assert.Single(ids!);
    }

    /// <summary>Publishes a message, and returns once the saga has consumed it. A message is matched by its type and reference.</summary>
    private async Task SendAsync<T>(T message, Func<T, Guid> reference) where T : class
    {
        int Consumed() => _recorder.Consumed.OfType<T>().Count(m => reference(m) == reference(message));
        var before = Consumed();
        await _harness.Bus.Publish(message);
        var until = DateTime.UtcNow + Wait;
        while (Consumed() <= before)
        {
            Assert.True(DateTime.UtcNow < until, $"{typeof(T).Name} was not consumed in time.");
            await Task.Delay(10);
        }
    }

    private Task ReportOrderAsync(Guid id, SourceFindingStatus status = SourceFindingStatus.Succeeded) =>
        SendAsync(new OrderFindingReported(id, status, status == SourceFindingStatus.Succeeded ? Order : null), m => m.CorrelationId);

    private Task ReportInventoryAsync(Guid id, SourceFindingStatus status = SourceFindingStatus.Succeeded) =>
        SendAsync(new InventoryFindingReported(id, status, status == SourceFindingStatus.Succeeded ? Levels : [], []), m => m.CorrelationId);

    private Task ReportProductAsync(Guid id, SourceFindingStatus status = SourceFindingStatus.Succeeded) =>
        SendAsync(new ProductFindingReported(id, status, status == SourceFindingStatus.Succeeded ? Products : [], []), m => m.CorrelationId);

    private Task OverdueAsync(Guid id) => SendAsync(new OrderInvestigationOverdue(id), m => m.CorrelationId);

    private OrderInvestigationSagaState Row(Guid id) => _saga.Sagas.Contains(id) ?? throw new InvalidOperationException("No investigation.");

    private sealed record Snapshot(
        string State, SourceFindingStatus Order, SourceFindingStatus Inventory, SourceFindingStatus Product,
        DateTimeOffset? CompletedAt, string? OrderJson, string? InventoryJson, string? ProductJson);

    private Snapshot Take(Guid id)
    {
        var r = Row(id);
        return new Snapshot(
            r.CurrentState, r.OrderFinding, r.InventoryFinding, r.ProductFinding,
            r.CompletedAt, r.OrderResultJson, r.InventoryResultJson, r.ProductResultJson);
    }

    private CapturingLoggerProvider.Entry Ended(Guid id) =>
        Assert.Single(_logs.Named("order_investigation.ended"), e => Equals(Value(e, "Reference"), id));

    private static object? Value(CapturingLoggerProvider.Entry entry, string key) =>
        entry.State.Single(p => p.Key == key).Value;

    private static void AssertEnded(
        CapturingLoggerProvider.Entry entry, LogLevel level, string completeness, string missing, long milliseconds, string endedBy)
    {
        Assert.Equal(level, entry.Level);
        Assert.Equal(OrderId, Value(entry, "OrderId"));
        Assert.Equal(completeness, Value(entry, "Completeness"));
        Assert.Equal(missing, Value(entry, "MissingSources"));
        Assert.Equal(milliseconds, Value(entry, "DurationMs"));
        Assert.Equal(endedBy, Value(entry, "EndedBy"));
    }

    // ---- The limit ----

    [Theory]
    [InlineData(false, true, true, "Failed", "Order")]
    [InlineData(true, false, true, "Completed", "Inventory")]
    [InlineData(true, true, false, "Completed", "Product")]
    [InlineData(false, false, true, "Failed", "Order,Inventory")]
    [InlineData(false, true, false, "Failed", "Order,Product")]
    [InlineData(true, false, false, "Completed", "Inventory,Product")]
    [InlineData(false, false, false, "Failed", "Order,Inventory,Product")]
    public async Task AtTheLimit_EachMissingReportCountsAsTimedOut_AndTheUsualRulesDecide(
        bool order, bool inventory, bool product, string state, string missing)
    {
        var id = await StartAsync();
        if (order) await ReportOrderAsync(id);
        if (inventory) await ReportInventoryAsync(id);
        if (product) await ReportProductAsync(id);

        _clock.Advance(Limit);
        await OverdueAsync(id);

        var row = Row(id);
        Assert.Equal(state, row.CurrentState);
        Assert.Equal(order ? SourceFindingStatus.Succeeded : SourceFindingStatus.TimedOut, row.OrderFinding);
        Assert.Equal(inventory ? SourceFindingStatus.Succeeded : SourceFindingStatus.TimedOut, row.InventoryFinding);
        Assert.Equal(product ? SourceFindingStatus.Succeeded : SourceFindingStatus.TimedOut, row.ProductFinding);
        Assert.Equal(_clock.GetUtcNow(), row.CompletedAt);
        Assert.Null(row.ResponseAddress);
        Assert.Empty(_recorder.Answers);
        Assert.Empty(_recorder.Faults);
        AssertEnded(Ended(id), LogLevel.Warning, state == "Failed" ? "Failed" : "Degraded", missing, 60_000, "limit");
    }

    [Fact]
    public async Task OneSecondBeforeTheLimit_NothingChanges_AndTheReportsStillCount()
    {
        var id = await StartAsync();
        await ReportOrderAsync(id);
        await ReportInventoryAsync(id);
        var before = Take(id);

        _clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await OverdueAsync(id);

        Assert.Equal(before, Take(id));
        Assert.Empty(_logs.Named("order_investigation.ended"));

        await ReportProductAsync(id);

        AssertEnded(Ended(id), LogLevel.Information, "Complete", "none", 59_000, "report");
        Assert.Equal(InvestigationCompleteness.Complete, Assert.Single(_recorder.Answers).Completeness);
    }

    [Fact]
    public async Task TheLimitCountsFromTheStartOfTheOrchestrator_IfThatIsLater()
    {
        var id = await StartAsync();

        // As after a restart: the investigation is an hour older than the orchestrator.
        Row(id).StartedAt = _clock.GetUtcNow() - TimeSpan.FromHours(1);
        _clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await OverdueAsync(id);
        Assert.Equal("Investigating", Row(id).CurrentState);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await OverdueAsync(id);
        Assert.Equal("Failed", Row(id).CurrentState);
    }

    [Fact]
    public async Task TheLimitCountsFromTheStartOfTheInvestigation_IfThatIsLater()
    {
        _clock.Advance(TimeSpan.FromHours(1));
        var id = await StartAsync();
        Assert.Equal(_clock.GetUtcNow(), Row(id).StartedAt);

        _clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await OverdueAsync(id);

        Assert.Equal("Investigating", Row(id).CurrentState);
    }

    // ---- After the end ----

    [Fact]
    public async Task AfterTheLimit_LateReportsAndASecondOverdueMessage_ChangeNothing()
    {
        var id = await StartAsync();
        _clock.Advance(Limit);
        await OverdueAsync(id);
        var ended = Take(id);

        _clock.Advance(Limit);
        await ReportOrderAsync(id);
        await ReportInventoryAsync(id);
        await ReportProductAsync(id);
        await OverdueAsync(id);

        Assert.Equal(ended, Take(id));
        Ended(id);
        Assert.Empty(_recorder.Answers);
        Assert.Empty(_recorder.Faults);
    }

    [Fact]
    public async Task ACompletedInvestigation_IsNotTouchedByAnOverdueMessage()
    {
        var id = await StartAsync();
        await ReportOrderAsync(id);
        await ReportInventoryAsync(id);
        await ReportProductAsync(id);
        var ended = Take(id);

        _clock.Advance(Limit);
        await OverdueAsync(id);

        Assert.Equal(ended, Take(id));
        Ended(id);
        Assert.Empty(_recorder.Faults);
    }

    [Fact]
    public async Task MessagesForADeletedOrUnknownInvestigation_AreIgnored()
    {
        var id = Guid.NewGuid();

        await ReportOrderAsync(id);
        await ReportInventoryAsync(id);
        await ReportProductAsync(id);
        await OverdueAsync(id);

        Assert.Empty(_recorder.Faults);
        Assert.Null(_saga.Sagas.Contains(id));
        Assert.Empty(_logs.Named("order_investigation."));
    }

    // ---- The log ----

    [Fact]
    public async Task TheStart_IsLoggedOnce_WithTheReferenceAndTheOrder()
    {
        var id = await StartAsync();

        var entry = Assert.Single(_logs.Named("order_investigation.started"));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal(id, Value(entry, "Reference"));
        Assert.Equal(OrderId, Value(entry, "OrderId"));
    }

    [Theory]
    [InlineData(SourceFindingStatus.Succeeded, SourceFindingStatus.Succeeded, SourceFindingStatus.Succeeded, "Complete", "none")]
    [InlineData(SourceFindingStatus.NotFound, SourceFindingStatus.NotFound, SourceFindingStatus.NotFound, "Complete", "none")]
    [InlineData(SourceFindingStatus.Succeeded, SourceFindingStatus.Unavailable, SourceFindingStatus.Succeeded, "Degraded", "Inventory")]
    [InlineData(SourceFindingStatus.Succeeded, SourceFindingStatus.Unavailable, SourceFindingStatus.TimedOut, "Degraded", "Inventory,Product")]
    [InlineData(SourceFindingStatus.TimedOut, SourceFindingStatus.Unavailable, SourceFindingStatus.Unavailable, "Failed", "Order,Inventory,Product")]
    public async Task TheEndByAReport_IsLoggedOnce_WithEveryValue(
        SourceFindingStatus order, SourceFindingStatus inventory, SourceFindingStatus product, string completeness, string missing)
    {
        var id = await StartAsync();
        _clock.Advance(TimeSpan.FromMilliseconds(1234));
        await ReportOrderAsync(id, order);
        await ReportInventoryAsync(id, inventory);
        await ReportProductAsync(id, product);

        AssertEnded(Ended(id), completeness == "Complete" ? LogLevel.Information : LogLevel.Warning, completeness, missing, 1234, "report");

        // The answer keeps its form: the order is never named among the degraded sources.
        var answer = Assert.Single(_recorder.Answers);
        Assert.Equal(completeness, answer.Completeness.ToString());
        Assert.Equal(missing.Split(',').Where(s => s is "Inventory" or "Product"), answer.DegradedSources);
    }

    [Fact]
    public async Task NoLine_HoldsTheCustomerOrTheContentOfAReport()
    {
        var complete = await StartAsync();
        await ReportOrderAsync(complete);
        await ReportInventoryAsync(complete);
        await ReportProductAsync(complete);
        var stuck = await StartAsync();
        await ReportOrderAsync(stuck);
        await ReportInventoryAsync(stuck);
        _clock.Advance(Limit);
        await OverdueAsync(stuck);

        var lines = _logs.Entries.Where(e => e.Category.StartsWith("NexusOps", StringComparison.Ordinal))
            .SelectMany(e => e.State.Select(p => p.Value?.ToString() ?? "").Append(e.Message)).ToList();
        Assert.NotEmpty(lines);
        foreach (var secret in new[] { "CUST-003", "Wireless", "SKU-ELEC-001", "WH-EAST-01", "4711", "299.99", "a long description" })
        {
            Assert.DoesNotContain(lines, l => l.Contains(secret, StringComparison.Ordinal));
        }
    }
}
