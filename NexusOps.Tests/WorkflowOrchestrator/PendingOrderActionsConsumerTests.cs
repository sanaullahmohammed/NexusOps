using System.Text.Json;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032 (FR-016 to FR-020, SC-005, research D8): the orchestrator's answer to the list of waiting
/// actions. The consumer runs in the in-memory harness over a fake reader that applies the real
/// <see cref="OrderActionQueries"/> to a list of rows, so the real filter and order are tested, with a
/// <see cref="ManualTimeProvider"/>.
/// </summary>
public class PendingOrderActionsConsumerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    // A requester whose subject and issuer differ from the display name, so a leak could not hide behind it.
    private static readonly CallerIdentity Requester = new("https://issuer.example/tenant-77", "subject-1f3a9c", "Riley Requester");
    private static readonly CallerIdentity OtherCaller = new("https://issuer.example/tenant-77", "subject-77b2de", "Sam Approver");

    private const string ReasonText = "Arrived damaged, customer photo attached";

    private sealed class RowStore
    {
        public List<OrderActionSagaState> Rows { get; } = [];

        /// <summary>Overrides the count the second read answers, to move the queue between the two reads.</summary>
        public Func<int>? CountOverride { get; set; }

        public Func<Exception?>? ReadFailure { get; set; }

        private int _pageReads, _countReads;

        public int PageReads => Volatile.Read(ref _pageReads);
        public int CountReads => Volatile.Read(ref _countReads);

        public void CountPage() => Interlocked.Increment(ref _pageReads);
        public void CountCount() => Interlocked.Increment(ref _countReads);
    }

    private sealed class QueryReader(RowStore store, OrderActionDeadlines deadlines) : IOrderActionReader
    {
        public Task<PendingBacklog> ReadBacklogAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The list never reads the backlog.");

        public Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The list never reads the overdue references.");

        public Task<IReadOnlyList<OrderActionSagaState>> ReadPendingAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            store.CountPage();
            if (store.ReadFailure?.Invoke() is { } failure) return Task.FromException<IReadOnlyList<OrderActionSagaState>>(failure);
            return Task.FromResult<IReadOnlyList<OrderActionSagaState>>(
                [.. OrderActionQueries.PendingPage(store.Rows.AsQueryable(), deadlines, now)]);
        }

        public Task<int> CountPendingAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            store.CountCount();
            return Task.FromResult(store.CountOverride?.Invoke()
                ?? OrderActionQueries.Pending(store.Rows.AsQueryable(), deadlines, now).Count());
        }
    }

    private sealed class Rig(ServiceProvider provider, RowStore store, ManualTimeProvider clock, CapturingLoggerProvider logs) : IAsyncDisposable
    {
        public ITestHarness Harness { get; } = provider.GetRequiredService<ITestHarness>();
        public RowStore Store { get; } = store;
        public ManualTimeProvider Clock { get; } = clock;
        public CapturingLoggerProvider Logs { get; } = logs;

        public async Task<PendingOrderActionList> ListAsync(CallerIdentity? caller)
        {
            var response = await Harness.GetRequestClient<ListPendingOrderActions>()
                .GetResponse<PendingOrderActionList>(new ListPendingOrderActions(caller!), timeout: RequestTimeout.After(s: 10));
            return response.Message;
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    private static async Task<Rig> StartAsync()
    {
        var store = new RowStore();
        var clock = new ManualTimeProvider(Start);
        var logs = new CapturingLoggerProvider();

        var provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddOrderActionLifecycle(new ConfigurationBuilder().Build())
            .AddSingleton(store)
            .AddScoped<IOrderActionReader, QueryReader>()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<PendingOrderActionsConsumer>();
                x.AddRequestClient<ListPendingOrderActions>();
                x.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
            })
            .BuildServiceProvider(true);

        var rig = new Rig(provider, store, clock, logs);
        await rig.Harness.Start();
        return rig;
    }

    private static OrderActionSagaState Waiting(
        DateTimeOffset requestedAt,
        OrderActionType type = OrderActionType.Refund,
        decimal? amount = 25m,
        CallerIdentity? requester = null,
        bool noRequester = false,
        DateTimeOffset? expiresAt = null,
        string? reason = ReasonText,
        string orderId = "ORD-0004") => new()
    {
        CorrelationId = Guid.NewGuid(),
        CurrentState = nameof(OrderActionSaga.AwaitingApproval),
        ActionType = type,
        OrderId = orderId,
        Amount = amount,
        Reason = reason,
        RequestedAt = requestedAt,
        ApprovalExpiresAt = expiresAt,
        RequestedByIssuer = noRequester ? null : (requester ?? Requester).Issuer,
        RequestedBySubject = noRequester ? null : (requester ?? Requester).Subject,
        RequestedByName = noRequester ? null : (requester ?? Requester).DisplayName
    };

    // ---- The fields of an item ----

    [Fact]
    public async Task ARefund_CarriesEveryField()
    {
        await using var rig = await StartAsync();
        var requestedAt = Start - TimeSpan.FromMinutes(30);
        var expiresAt = requestedAt + Window;
        var row = Waiting(requestedAt, OrderActionType.Refund, 25m, expiresAt: expiresAt);
        rig.Store.Rows.Add(row);

        var list = await rig.ListAsync(OtherCaller);

        var item = Assert.Single(list.Items);
        Assert.Equal(1, list.TotalPending);
        Assert.Equal(row.CorrelationId, item.ApprovalReference);
        Assert.Equal(OrderActionType.Refund, item.ActionType);
        Assert.Equal("ORD-0004", item.OrderId);
        Assert.Equal(25m, item.Amount);
        Assert.Equal("Riley Requester", item.RequestedByName);
        Assert.Equal(ReasonText, item.Reason);
        Assert.Equal(requestedAt, item.RequestedAt);
        Assert.Equal(expiresAt, item.ExpiresAt);
        Assert.Null(item.CannotApprove);
    }

    [Fact]
    public async Task ACancellation_HasNoAmount()
    {
        await using var rig = await StartAsync();
        var row = Waiting(Start - TimeSpan.FromMinutes(5), OrderActionType.Cancellation, amount: null, reason: null, orderId: "ORD-0007");
        rig.Store.Rows.Add(row);

        var item = Assert.Single((await rig.ListAsync(OtherCaller)).Items);

        Assert.Equal(OrderActionType.Cancellation, item.ActionType);
        Assert.Equal("ORD-0007", item.OrderId);
        Assert.Null(item.Amount);
        Assert.Null(item.Reason);
    }

    [Fact]
    public async Task ARowWithoutAStoredDeadline_ExpiresAtItsRequestTimePlusTheWindow()
    {
        await using var rig = await StartAsync();
        var requestedAt = Start - TimeSpan.FromHours(2);
        rig.Store.Rows.Add(Waiting(requestedAt, expiresAt: null));

        var item = Assert.Single((await rig.ListAsync(OtherCaller)).Items);

        Assert.Equal(requestedAt + Window, item.ExpiresAt);
    }

    [Fact]
    public async Task TheItems_AreOldestRequestFirst_AndTheSameTimeIsOrderedByReference()
    {
        await using var rig = await StartAsync();
        var oldest = Waiting(Start - TimeSpan.FromHours(3));
        var middle = Waiting(Start - TimeSpan.FromHours(2));
        var newest = Waiting(Start - TimeSpan.FromHours(1));
        var tieA = Waiting(Start - TimeSpan.FromMinutes(30));
        var tieB = Waiting(Start - TimeSpan.FromMinutes(30));
        rig.Store.Rows.AddRange([newest, tieB, middle, tieA, oldest]);

        var list = await rig.ListAsync(OtherCaller);

        var tied = new[] { tieA, tieB }.OrderBy(r => r.CorrelationId).ToArray();
        Assert.Equal(
            [oldest.CorrelationId, middle.CorrelationId, newest.CorrelationId, tied[0].CorrelationId, tied[1].CorrelationId],
            list.Items.Select(i => i.ApprovalReference));
    }

    // ---- CannotApprove ----

    [Fact]
    public async Task TheCallersOwnRequest_IsOwnRequest_AlsoIfTheDisplayNameDiffers()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1)));
        var sameCallerOtherName = Requester with { DisplayName = "R. Requester (laptop)" };

        var item = Assert.Single((await rig.ListAsync(sameCallerOtherName)).Items);

        Assert.Equal(CannotApproveReasons.OwnRequest, item.CannotApprove);
        Assert.Equal("own_request", item.CannotApprove);
    }

    /// <summary>Feature 043 FR-022: the list says the same as the gate, which refuses both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARequestFromAnotherIssuer_IsOtherProvider_AndTheListNamesNoIssuer(bool sameSubject)
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1)));
        var otherIssuer = (sameSubject ? Requester : OtherCaller) with { Issuer = "https://other-issuer.example" };

        var list = await rig.ListAsync(otherIssuer);

        var item = Assert.Single(list.Items);
        Assert.Equal(CannotApproveReasons.OtherProvider, item.CannotApprove);
        Assert.Equal("other_provider", item.CannotApprove);
        var text = System.Text.Json.JsonSerializer.Serialize(list);
        Assert.DoesNotContain(Requester.Issuer, text);
        Assert.DoesNotContain("other-issuer", text);
    }

    [Fact]
    public async Task ARowWithoutARecordedRequester_IsRequesterUnknown_ForEveryCaller()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1), noRequester: true));

        var item = Assert.Single((await rig.ListAsync(OtherCaller)).Items);

        Assert.Equal(CannotApproveReasons.RequesterUnknown, item.CannotApprove);
        Assert.Equal("requester_unknown", item.CannotApprove);
        Assert.Null(item.RequestedByName);
    }

    [Fact]
    public async Task EachItem_IsMarkedForTheCallerWhoAsked()
    {
        await using var rig = await StartAsync();
        var mine = Waiting(Start - TimeSpan.FromMinutes(3), requester: OtherCaller);
        var theirs = Waiting(Start - TimeSpan.FromMinutes(2), requester: Requester);
        var unknown = Waiting(Start - TimeSpan.FromMinutes(1), noRequester: true);
        rig.Store.Rows.AddRange([mine, theirs, unknown]);

        var list = await rig.ListAsync(OtherCaller);

        Assert.Equal(
            [CannotApproveReasons.OwnRequest, null, CannotApproveReasons.RequesterUnknown],
            list.Items.Select(i => i.CannotApprove));
    }

    // ---- The cap, the total and the second read ----

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(50, 50, 50)]
    [InlineData(51, 50, 51)]
    [InlineData(60, 50, 60)]
    public async Task TheListHoldsAtMostFifty_AndTheTotalCountsEveryWaitingAction(int waiting, int items, int total)
    {
        await using var rig = await StartAsync();
        for (var i = 0; i < waiting; i++) rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(waiting - i)));

        var list = await rig.ListAsync(OtherCaller);

        Assert.Equal(items, list.Items.Count);
        Assert.Equal(total, list.TotalPending);
        // The ones that are shown are the oldest.
        Assert.Equal(
            rig.Store.Rows.OrderBy(r => r.RequestedAt).Take(items).Select(r => r.CorrelationId),
            list.Items.Select(i => i.ApprovalReference));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(50)]
    public async Task WithFiftyOrFewer_ThereIsNoSecondRead(int waiting)
    {
        await using var rig = await StartAsync();
        for (var i = 0; i < waiting; i++) rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(waiting - i)));

        await rig.ListAsync(OtherCaller);

        Assert.Equal(1, rig.Store.PageReads);
        Assert.Equal(0, rig.Store.CountReads);
    }

    [Fact]
    public async Task WithMoreThanFifty_TheSecondReadGivesTheTotal()
    {
        await using var rig = await StartAsync();
        for (var i = 0; i < 60; i++) rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(60 - i)));

        await rig.ListAsync(OtherCaller);

        Assert.Equal(1, rig.Store.PageReads);
        Assert.Equal(1, rig.Store.CountReads);
    }

    [Fact]
    public async Task IfTheCountFallsBelowTheShownRowsBetweenTheReads_TheTotalIsStillFiftyOne()
    {
        await using var rig = await StartAsync();
        for (var i = 0; i < 60; i++) rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(60 - i)));
        rig.Store.CountOverride = () => 48; // twelve decided between the two reads

        var list = await rig.ListAsync(OtherCaller);

        Assert.Equal(50, list.Items.Count);
        Assert.Equal(51, list.TotalPending); // never below the rows' own evidence that the list is cut off
    }

    // ---- What is absent ----

    [Fact]
    public async Task AnActionAtOrPastItsDeadline_IsAbsent_AndSoIsEveryOtherState()
    {
        await using var rig = await StartAsync();
        var listed = Waiting(Start - TimeSpan.FromMinutes(1), expiresAt: Start + TimeSpan.FromSeconds(1));
        var atDeadline = Waiting(Start - TimeSpan.FromHours(2), expiresAt: Start);
        var pastDeadline = Waiting(Start - TimeSpan.FromHours(3), expiresAt: Start - TimeSpan.FromSeconds(1));
        var noStoredDeadlineAtWindow = Waiting(Start - Window, expiresAt: null);
        var noStoredDeadlinePast = Waiting(Start - Window - TimeSpan.FromHours(1), expiresAt: null);
        rig.Store.Rows.AddRange([listed, atDeadline, pastDeadline, noStoredDeadlineAtWindow, noStoredDeadlinePast]);

        foreach (var state in new[]
                 {
                     nameof(OrderActionSaga.Validating), nameof(OrderActionSaga.Executing), nameof(OrderActionSaga.Completed),
                     nameof(OrderActionSaga.Rejected), nameof(OrderActionSaga.Failed), "Expired"
                 })
        {
            var other = Waiting(Start - TimeSpan.FromMinutes(10));
            other.CurrentState = state;
            rig.Store.Rows.Add(other);
        }

        var list = await rig.ListAsync(OtherCaller);

        Assert.Equal([listed.CorrelationId], list.Items.Select(i => i.ApprovalReference));
        Assert.Equal(1, list.TotalPending);
    }

    [Fact]
    public async Task AnActionThatPassesItsDeadline_LeavesTheListWhenTheClockMoves()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start, expiresAt: Start + TimeSpan.FromMinutes(5)));
        Assert.Single((await rig.ListAsync(OtherCaller)).Items);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Empty((await rig.ListAsync(OtherCaller)).Items);
    }

    // ---- Failures ----

    [Fact]
    public async Task ARequestWithoutACaller_ComesBackAsAFault_AndNothingIsRead()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1)));

        await Assert.ThrowsAsync<RequestFaultException>(() => rig.ListAsync(null));

        Assert.Equal(0, rig.Store.PageReads);
    }

    [Fact]
    public async Task AReaderThatThrows_ComesBackAsAFault_NotAsAnEmptyList()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1)));
        rig.Store.ReadFailure = () => new InvalidOperationException("the database is unreachable");

        await Assert.ThrowsAsync<RequestFaultException>(() => rig.ListAsync(OtherCaller));
    }

    [Fact]
    public async Task AFailedSecondRead_ComesBackAsAFault_NotAsAShortTotal()
    {
        await using var rig = await StartAsync();
        for (var i = 0; i < 60; i++) rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(60 - i)));
        rig.Store.CountOverride = () => throw new InvalidOperationException("the database went away");

        await Assert.ThrowsAsync<RequestFaultException>(() => rig.ListAsync(OtherCaller));
    }

    // ---- Identity ----

    [Fact]
    public async Task TheAnswerOnTheWire_HoldsNeitherIssuerNorSubject_AndNothingIsLogged()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(2)));
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1), requester: OtherCaller));

        var list = await rig.ListAsync(OtherCaller);

        // The message as MassTransit sends it: its public fields serialized as JSON.
        var json = JsonSerializer.Serialize(list);
        Assert.Contains("Riley Requester", json); // the display name is the one thing that is named
        Assert.DoesNotContain("subject-1f3a9c", json);
        Assert.DoesNotContain("subject-77b2de", json);
        Assert.DoesNotContain("issuer.example", json);
        Assert.DoesNotContain("tenant-77", json);

        // The consumer logs nothing, and no entry of the whole run names a caller or a reason.
        Assert.All(rig.Logs.Entries, e =>
        {
            Assert.DoesNotContain("subject-1f3a9c", e.Message);
            Assert.DoesNotContain("subject-77b2de", e.Message);
            Assert.DoesNotContain("issuer.example", e.Message);
            Assert.DoesNotContain("Riley", e.Message);
            Assert.DoesNotContain("Sam Approver", e.Message);
            Assert.DoesNotContain("Arrived damaged", e.Message);
            Assert.DoesNotContain(
                e.State,
                p => p.Value is string text && (text.Contains("subject-", StringComparison.Ordinal) || text.Contains("Arrived damaged", StringComparison.Ordinal)));
        });
        Assert.DoesNotContain(rig.Logs.Entries, e => e.Category.Contains(nameof(PendingOrderActionsConsumer), StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFault_LogsNoNameOrReason()
    {
        await using var rig = await StartAsync();
        rig.Store.Rows.Add(Waiting(Start - TimeSpan.FromMinutes(1)));

        await Assert.ThrowsAsync<RequestFaultException>(() => rig.ListAsync(null));

        Assert.All(rig.Logs.Entries, e =>
        {
            Assert.DoesNotContain("subject-1f3a9c", e.Message);
            Assert.DoesNotContain("Riley", e.Message);
            Assert.DoesNotContain("Arrived damaged", e.Message);
        });
    }
}
