using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// The harness that feature 032's saga tests share: <see cref="OA.OrderActionSaga"/> on MassTransit's
/// in-memory harness and repository, with only the saga registered (no validation or execution consumer,
/// as in <c>OrderActionSagaTests</c>), a clock the test moves, a log capture and a meter listener.
/// <para>
/// Every helper that sends a message returns only once the saga has consumed it (a consume observer
/// records each message after its consumers finished), so a test that proves a negative looks only after
/// the message under test was handled. The in-memory repository returns the live saga object: a test that
/// compares values across a later message takes a <see cref="Snapshot"/> first.
/// </para>
/// </summary>
public sealed class OrderActionLifecycleHarness : IAsyncDisposable
{
    /// <summary>One measurement of a counter on the saga's meter.</summary>
    public sealed record Measurement(string Instrument, long Value, IReadOnlyDictionary<string, object?> Tags);

    /// <summary>A copy of the values a test compares, taken at one moment.</summary>
    public sealed record Snapshot(
        string CurrentState,
        OrderActionExecutionOutcome? Outcome,
        string? Detail,
        string? Reason,
        string? PriorStatus,
        DateTimeOffset? ApprovalExpiresAt,
        DateTimeOffset? DecidedAt,
        DateTimeOffset? CompletedAt,
        string? DecidedBySubject,
        string? RejectionReason,
        Uri? RequestResponseAddress,
        Uri? ApprovalResponseAddress);

    public static readonly OrderSummary SampleOrder = new(
        OrderId: "ORD-0003",
        CustomerId: "CUST-003",
        Status: "processing",
        TotalAmount: 299.99m,
        ExpectedDelivery: new DateOnly(2026, 6, 15),
        ActualDelivery: null,
        LineItems: [new OrderLineItem("SKU-ELEC-001", "Wireless Headphones Pro", 1, 299.99m)]);

    public const string OrderId = "ORD-0003";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly ServiceProvider _provider;
    private readonly Recorder _recorder = new();
    private readonly MeterListener _meters = new();
    private readonly ConcurrentQueue<Measurement> _measurements = new();
    private readonly HashSet<Guid> _known = [];
    private readonly List<Task> _requesterTasks = [];

    public ITestHarness Harness { get; }
    public ISagaStateMachineTestHarness<OA.OrderActionSaga, OA.OrderActionSagaState> Saga { get; }
    public ManualTimeProvider Clock { get; } = new(FixedTimeProvider.DefaultNow);
    public CapturingLoggerProvider Logs { get; } = new();
    public OrderActionDeadlines Deadlines { get; }

    /// <summary>The clock when the orchestrator started, which is also when the harness was made.</summary>
    public DateTimeOffset Started { get; }

    private OrderActionLifecycleHarness(IReadOnlyDictionary<string, string?>? settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        _provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(Clock)
            .AddLogging(b => b.AddProvider(Logs))
            .AddBusReplies(new ConfigurationBuilder().Build())
            .AddOrderActionMetrics()
            .AddOrderActionLifecycle(configuration)
            .AddMassTransitTestHarness(x =>
            {
                x.AddSagaStateMachine<OA.OrderActionSaga, OA.OrderActionSagaState>().InMemoryRepository();
            })
            .BuildServiceProvider(true);

        Harness = _provider.GetRequiredService<ITestHarness>();
        Saga = Harness.GetSagaStateMachineHarness<OA.OrderActionSaga, OA.OrderActionSagaState>();

        // Resolved now, so that the orchestrator's start is the clock's start and not the first message's.
        Deadlines = _provider.GetRequiredService<OrderActionDeadlines>();
        Started = Deadlines.StartedAt;

        var scope = _provider.GetRequiredService<IMeterFactory>();
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == OrderActionMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var copy = new Dictionary<string, object?>();
            foreach (var tag in tags) copy[tag.Key] = tag.Value;
            _measurements.Enqueue(new Measurement(instrument.Name, value, copy));
        });
        _meters.Start();
    }

    /// <summary>Builds and starts a harness. <paramref name="settings"/> are <c>OrderAction:*</c> keys, as configuration would hold them.</summary>
    public static async Task<OrderActionLifecycleHarness> StartAsync(IReadOnlyDictionary<string, string?>? settings = null)
    {
        var harness = new OrderActionLifecycleHarness(settings);
        await harness.Harness.Start();
        harness.Harness.Bus.ConnectConsumeObserver(harness._recorder);
        harness.Harness.Bus.ConnectPublishObserver(harness._recorder);
        harness.Harness.Bus.ConnectSendObserver(harness._recorder);
        return harness;
    }

    public async ValueTask DisposeAsync()
    {
        _meters.Dispose();
        await _provider.DisposeAsync();
    }

    // ---- Requests and their steps ----

    /// <summary>Requests an action and returns once it is in <c>Validating</c>. The requester's own answer is left pending.</summary>
    public async Task<Guid> RequestAsync(OrderActionType type, CallerIdentity? requester = null, string? reason = null, bool withRequester = true)
    {
        var caller = withRequester ? requester ?? TestCallers.Alice : null;
        Task pending = type == OrderActionType.Refund
            ? Harness.GetRequestClient<RequestOrderRefund>().GetResponse<OrderActionRequestResult>(
                new RequestOrderRefund(OrderId, null, reason, caller), timeout: RequestTimeout.After(s: 10))
            : Harness.GetRequestClient<RequestOrderCancellation>().GetResponse<OrderActionRequestResult>(
                new RequestOrderCancellation(OrderId, reason, caller), timeout: RequestTimeout.After(s: 10));
        _requesterTasks.Add(pending);
        _ = pending.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        RequesterTask = pending;

        var ids = await Saga.Exists(x => x.OrderId == OrderId && !_known.Contains(x.CorrelationId), Saga.StateMachine.Validating, Wait);
        Assert.NotNull(ids);
        var id = Assert.Single(ids!, i => !_known.Contains(i));
        _known.Add(id);
        return id;
    }

    /// <summary>The requester's own pending answer of the last <see cref="RequestAsync"/>.</summary>
    public Task? RequesterTask { get; private set; }

    /// <summary>Requests an action and lets its validation succeed, so that it waits for approval from the clock's now.</summary>
    public async Task<Guid> AwaitingApprovalAsync(OrderActionType type, CallerIdentity? requester = null, string? reason = null, bool withRequester = true)
    {
        var id = await RequestAsync(type, requester, reason, withRequester);
        await ValidateAsync(id, SourceFindingStatus.Succeeded, SampleOrder);
        Assert.NotNull(await Saga.Exists(id, Saga.StateMachine.AwaitingApproval, Wait));
        return id;
    }

    /// <summary>Publishes a validation result and returns once the saga consumed it.</summary>
    public async Task ValidateAsync(Guid id, SourceFindingStatus status, OrderSummary? order)
    {
        var before = Consumed<ActionValidationCompleted>(m => m.CorrelationId == id);
        await Harness.Bus.Publish(new ActionValidationCompleted(id, status, order));
        await WaitConsumedAsync<ActionValidationCompleted>(m => m.CorrelationId == id, before + 1);
    }

    /// <summary>Publishes the execution's result and returns once the saga consumed it.</summary>
    public async Task CompleteAsync(Guid id, OrderActionExecutionOutcome outcome, string detail, string? reason = null, string? priorStatus = "Processing")
    {
        var before = Consumed<OrderActionExecutionCompleted>(m => m.CorrelationId == id);
        await Harness.Bus.Publish(new OrderActionExecutionCompleted(id, outcome, detail, priorStatus, reason));
        await WaitConsumedAsync<OrderActionExecutionCompleted>(m => m.CorrelationId == id, before + 1);
    }

    /// <summary>Publishes one <see cref="OrderActionOverdue"/> and returns once the saga consumed it.</summary>
    public async Task OverdueAsync(Guid id)
    {
        var before = Consumed<OrderActionOverdue>(m => m.CorrelationId == id);
        await Harness.Bus.Publish(new OrderActionOverdue(id));
        await WaitConsumedAsync<OrderActionOverdue>(m => m.CorrelationId == id, before + 1);
    }

    /// <summary>Approves as <paramref name="by"/> and returns the answer, once the saga consumed the message. A fault throws.</summary>
    public async Task<OrderActionDecisionResult> ApproveAsync(Guid id, CallerIdentity? by)
    {
        var before = Consumed<ApproveOrderAction>(m => m.ApprovalReference == id);
        try
        {
            return (await Harness.GetRequestClient<ApproveOrderAction>()
                .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, by), timeout: RequestTimeout.After(s: 10))).Message;
        }
        finally
        {
            await WaitConsumedAsync<ApproveOrderAction>(m => m.ApprovalReference == id, before + 1);
        }
    }

    /// <summary>Rejects as <paramref name="by"/>, with <paramref name="reason"/>, and returns the answer, once the saga consumed the message.</summary>
    public async Task<OrderActionDecisionResult> RejectAsync(Guid id, CallerIdentity? by, string? reason = null)
    {
        var before = Consumed<RejectOrderAction>(m => m.ApprovalReference == id);
        try
        {
            return (await Harness.GetRequestClient<RejectOrderAction>()
                .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(id, reason, by), timeout: RequestTimeout.After(s: 10))).Message;
        }
        finally
        {
            await WaitConsumedAsync<RejectOrderAction>(m => m.ApprovalReference == id, before + 1);
        }
    }

    /// <summary>
    /// Approves as Bob and returns once the action is <c>Executing</c>. The approver's answer stays pending, because
    /// no execution consumer is registered; it is returned so that a test can see that it never completes.
    /// </summary>
    public async Task<Task<Response<OrderActionDecisionResult>>> ApproveToExecutingAsync(Guid id, CallerIdentity? by = null)
    {
        var before = Consumed<ApproveOrderAction>(m => m.ApprovalReference == id);
        var pending = Harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, by ?? TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        _requesterTasks.Add(pending);
        _ = pending.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await WaitConsumedAsync<ApproveOrderAction>(m => m.ApprovalReference == id, before + 1);
        Assert.NotNull(await Saga.Exists(id, Saga.StateMachine.Executing, Wait));
        return pending;
    }

    /// <summary>The states a test can drive an action into, past the ones the saga starts in.</summary>
    public enum Reach
    {
        AwaitingApproval,
        Executing,
        Completed,
        Rejected,
        Expired,
        FailedWithOutcome,
        FailedWithoutOutcome
    }

    /// <summary>Drives a new action into <paramref name="target"/>, by the saga's own messages and the clock, and checks the state.</summary>
    public async Task<Guid> DriveToAsync(Reach target, OrderActionType type = OrderActionType.Refund)
    {
        Guid id;
        string expected;
        switch (target)
        {
            case Reach.AwaitingApproval:
                id = await AwaitingApprovalAsync(type);
                expected = nameof(OA.OrderActionSaga.AwaitingApproval);
                break;
            case Reach.Executing:
                id = await AwaitingApprovalAsync(type);
                await ApproveToExecutingAsync(id);
                expected = nameof(OA.OrderActionSaga.Executing);
                break;
            case Reach.Completed:
                id = await AwaitingApprovalAsync(type);
                await ApproveToExecutingAsync(id);
                await CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Done.");
                expected = nameof(OA.OrderActionSaga.Completed);
                break;
            case Reach.Rejected:
                id = await AwaitingApprovalAsync(type);
                await RejectAsync(id, TestCallers.Bob);
                expected = nameof(OA.OrderActionSaga.Rejected);
                break;
            case Reach.Expired:
                id = await AwaitingApprovalAsync(type);
                Clock.Advance(Deadlines.ApprovalWindow);
                await OverdueAsync(id);
                expected = nameof(OA.OrderActionSaga.Expired);
                break;
            case Reach.FailedWithOutcome:
                id = await AwaitingApprovalAsync(type);
                await ApproveToExecutingAsync(id);
                await CompleteAsync(id, OrderActionExecutionOutcome.Failed, "Nothing changed.");
                expected = nameof(OA.OrderActionSaga.Failed);
                break;
            case Reach.FailedWithoutOutcome:
                id = await RequestAsync(type);
                await ValidateAsync(id, SourceFindingStatus.NotFound, null);
                expected = nameof(OA.OrderActionSaga.Failed);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(target));
        }

        Assert.Equal(expected, Row(id).CurrentState);
        return id;
    }

    // ---- What happened ----

    public OA.OrderActionSagaState Row(Guid id) =>
        Saga.Sagas.Contains(id) ?? throw new InvalidOperationException("No saga row.");

    public Snapshot Take(Guid id)
    {
        var r = Row(id);
        return new Snapshot(
            r.CurrentState, r.ExecutionOutcome, r.ExecutionDetail, r.ReconciliationReason, r.PriorStatus, r.ApprovalExpiresAt,
            r.DecidedAt, r.CompletedAt, r.DecidedBySubject, r.RejectionReason, r.RequestResponseAddress, r.ApprovalResponseAddress);
    }

    /// <summary>The notifications the saga published for the action, in order.</summary>
    public IReadOnlyList<NotificationRequested> Notifications(Guid id) =>
        [.. _recorder.PublishedOf<NotificationRequested>().Where(m => m.CorrelationId == id)];

    /// <summary>How many times the saga published the order to execute.</summary>
    public int Executions(Guid id) => _recorder.PublishedOf<BeginOrderActionExecution>().Count(m => m.CorrelationId == id);

    /// <summary>The requests' answers the saga sent to a requester's address.</summary>
    public int RequestAnswersSent(Guid id) => _recorder.SentOf<OrderActionRequestResult>().Count(m => m.ApprovalReference == id);

    /// <summary>The decision answers the saga sent to an approver's address.</summary>
    public int DecisionAnswersSent(Guid id) => _recorder.SentOf<OrderActionDecisionResult>().Count(m => m.ApprovalReference == id);

    /// <summary>Whether any fault was published for a message of the saga, which no test expects.</summary>
    public bool AnyFaultPublished => _recorder.AnyFault;

    public IReadOnlyList<Measurement> Measurements(string instrument) =>
        [.. _measurements.Where(m => m.Instrument == instrument)];

    public IReadOnlyList<Measurement> Expired() => Measurements("nexusops.order_action.expired");

    public IReadOnlyList<Measurement> Reconciliations() => Measurements("nexusops.order_action.reconciliation_required");

    public IReadOnlyList<CapturingLoggerProvider.Entry> Log(string eventName) => [.. Logs.Named(eventName)];

    /// <summary>Every <c>order_action.*</c> log entry, and the tags of every measurement, as one list of text, for the identity checks.</summary>
    public IEnumerable<string> EverythingEmitted()
    {
        foreach (var entry in Logs.Entries.Where(e => e.Message.StartsWith("order_action.", StringComparison.Ordinal)))
        {
            yield return entry.Message;
            foreach (var pair in entry.State)
            {
                if (pair.Value is string text) yield return text;
            }
        }

        foreach (var measurement in _measurements)
        {
            foreach (var tag in measurement.Tags.Values)
            {
                if (tag is string text) yield return text;
            }
        }
    }

    // ---- Waiting ----

    private int Consumed<T>(Func<T, bool> filter) where T : class => _recorder.ConsumedOf(filter);

    private async Task WaitConsumedAsync<T>(Func<T, bool> filter, int count) where T : class
    {
        var deadline = DateTime.UtcNow + Wait;
        while (_recorder.ConsumedOf(filter) < count)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"{typeof(T).Name} was not consumed in time.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Records every message once its consumers finished (or faulted), every publish and every send, from the bus's own observers.
    /// </summary>
    private sealed class Recorder : IConsumeObserver, IPublishObserver, ISendObserver
    {
        private readonly ConcurrentQueue<object> _consumed = new();
        private readonly ConcurrentQueue<object> _published = new();
        private readonly ConcurrentQueue<object> _sent = new();
        private int _faults;

        public bool AnyFault => Volatile.Read(ref _faults) > 0;

        public int ConsumedOf<T>(Func<T, bool> filter) where T : class => _consumed.OfType<T>().Count(filter);

        public IEnumerable<T> PublishedOf<T>() where T : class => _published.OfType<T>();

        public IEnumerable<T> SentOf<T>() where T : class => _sent.OfType<T>();

        public Task PreConsume<T>(ConsumeContext<T> context) where T : class => Task.CompletedTask;

        public Task PostConsume<T>(ConsumeContext<T> context) where T : class
        {
            _consumed.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception) where T : class
        {
            _consumed.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task PrePublish<T>(PublishContext<T> context) where T : class => Task.CompletedTask;

        public Task PostPublish<T>(PublishContext<T> context) where T : class
        {
            _published.Enqueue(context.Message);
            if (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(Fault<>)) Interlocked.Increment(ref _faults);
            return Task.CompletedTask;
        }

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class => Task.CompletedTask;

        public Task PreSend<T>(SendContext<T> context) where T : class => Task.CompletedTask;

        public Task PostSend<T>(SendContext<T> context) where T : class
        {
            _sent.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task SendFault<T>(SendContext<T> context, Exception exception) where T : class => Task.CompletedTask;
    }
}
