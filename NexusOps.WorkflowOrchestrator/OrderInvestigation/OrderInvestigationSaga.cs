using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.WorkflowOrchestrator.Messaging;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// Owns persisted investigation state and finalization only. It never calls a domain service
/// itself — <see cref="InvestigationFanOutConsumer"/> does that — it just reacts to whichever of
/// the three <c>*FindingReported</c> events arrives, records it, and finalizes once all three
/// have reported (see <c>research.md</c> Decision 1), or once its time limit has passed (feature 041):
/// a source that has not reported by then counts as timed out.
/// </summary>
public sealed class OrderInvestigationSaga : MassTransitStateMachine<OrderInvestigationSagaState>
{
    public State Investigating { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Failed { get; private set; } = null!;

    public Event<InvestigateOrderRootCause> Requested { get; private set; } = null!;
    public Event<OrderFindingReported> OrderReported { get; private set; } = null!;
    public Event<InventoryFindingReported> InventoryReported { get; private set; } = null!;
    public Event<ProductFindingReported> ProductReported { get; private set; } = null!;
    public Event<OrderInvestigationOverdue> Overdue { get; private set; } = null!;

    private readonly TimeSpan _replyTimeout;
    private readonly OrderInvestigationLimit _limit;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrderInvestigationSaga> _logger;

    public OrderInvestigationSaga(
        IOptions<BusRepliesOptions> replies, OrderInvestigationLimit limit, TimeProvider clock, ILogger<OrderInvestigationSaga> logger)
    {
        _replyTimeout = TimeSpan.FromSeconds(replies.Value.SendTimeoutSeconds);
        _limit = limit;
        _clock = clock;
        _logger = logger;

        InstanceState(x => x.CurrentState);

        // InvestigateOrderRootCause carries no correlation id of its own -- every request starts a
        // brand-new investigation, so a fresh CorrelationId is minted right here.
        Event(() => Requested, x => x.CorrelateById(context => Guid.NewGuid()));

        Event(() => OrderReported, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            // A finding for a CorrelationId with no matching instance (already finalized/removed,
            // or never existed) is a late or orphaned response -- discard it silently (FR-011).
            x.OnMissingInstance(m => m.Discard());
        });
        Event(() => InventoryReported, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            x.OnMissingInstance(m => m.Discard());
        });
        Event(() => ProductReported, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            x.OnMissingInstance(m => m.Discard());
        });
        Event(() => Overdue, x =>
        {
            x.CorrelateById(context => context.Message.CorrelationId);
            x.OnMissingInstance(m => m.Discard());
        });

        Initially(
            When(Requested)
                .Then(context =>
                {
                    context.Saga.OrderId = context.Message.OrderId;
                    context.Saga.ResponseAddress = context.ResponseAddress;
                    context.Saga.RequestId = context.RequestId;
                    context.Saga.StartedAt = _clock.GetUtcNow();
                    OrderInvestigationLog.Started(_logger, context.Saga.CorrelationId, context.Saga.OrderId);
                })
                .Publish(context => new BeginInvestigationFanOut(context.Saga.CorrelationId, context.Saga.OrderId))
                .TransitionTo(Investigating));

        During(Investigating,
            When(OrderReported)
                .Then(context =>
                {
                    context.Saga.OrderFinding = context.Message.Status;
                    context.Saga.OrderResultJson = context.Message.Status == SourceFindingStatus.Succeeded
                        ? JsonSerializer.Serialize(context.Message.Order)
                        : null;
                })
                .ThenAsync(context => FinalizeIfCompleteAsync(context)),
            When(InventoryReported)
                .Then(context =>
                {
                    context.Saga.InventoryFinding = context.Message.Status;
                    context.Saga.InventoryResultJson = context.Message.Status == SourceFindingStatus.Succeeded
                        ? JsonSerializer.Serialize(context.Message.Levels)
                        : null;
                })
                .ThenAsync(context => FinalizeIfCompleteAsync(context)),
            When(ProductReported)
                .Then(context =>
                {
                    context.Saga.ProductFinding = context.Message.Status;
                    context.Saga.ProductResultJson = context.Message.Status == SourceFindingStatus.Succeeded
                        ? JsonSerializer.Serialize(context.Message.Products)
                        : null;
                })
                .ThenAsync(context => FinalizeIfCompleteAsync(context)),
            When(Overdue)
                .ThenAsync(context => EndAtLimitAsync(context)));

        // A finding can still arrive after finalization -- e.g. InvestigationFanOutConsumer's
        // BeginInvestigationFanOut message is redelivered (broker blip, pod eviction) after the
        // saga already finalized from the first attempt's findings, and the rerun's findings land
        // on a saga instance that still exists. Without this, MassTransit's default unhandled-event
        // behavior faults the event instead of the silent discard research.md Decision 1 relies on
        // for restart survival. OnMissingInstance(Discard) above only covers a since-removed
        // instance; this covers one that is very much still here, just done. The same holds for a
        // message of the periodic check that arrives after the last report.
        During(Completed, Failed,
            Ignore(OrderReported),
            Ignore(InventoryReported),
            Ignore(ProductReported),
            Ignore(Overdue));
    }

    private Task FinalizeIfCompleteAsync<TData>(BehaviorContext<OrderInvestigationSagaState, TData> context)
        where TData : class =>
        context.Saga.AllSourcesReported ? FinalizeAsync(context, "report") : Task.CompletedTask;

    /// <summary>
    /// The time limit (feature 041, FR-003, research D4): each source that has not reported counts as timed
    /// out, and the usual rules decide the rest. Nobody is answered: the caller's wait ended long ago, so an
    /// answer would only wait for a queue that is gone.
    /// </summary>
    private Task EndAtLimitAsync(BehaviorContext<OrderInvestigationSagaState, OrderInvestigationOverdue> context)
    {
        var saga = context.Saga;
        if (!_limit.IsOverdue(saga, _clock.GetUtcNow()))
        {
            return Task.CompletedTask;
        }

        if (saga.OrderFinding == SourceFindingStatus.Pending) saga.OrderFinding = SourceFindingStatus.TimedOut;
        if (saga.InventoryFinding == SourceFindingStatus.Pending) saga.InventoryFinding = SourceFindingStatus.TimedOut;
        if (saga.ProductFinding == SourceFindingStatus.Pending) saga.ProductFinding = SourceFindingStatus.TimedOut;
        saga.ResponseAddress = null;

        return FinalizeAsync(context, "limit");
    }

    /// <summary>The only place that ends an investigation. <paramref name="endedBy"/> is <c>report</c> or <c>limit</c>.</summary>
    private async Task FinalizeAsync<TData>(BehaviorContext<OrderInvestigationSagaState, TData> context, string endedBy)
        where TData : class
    {
        var saga = context.Saga;
        var completeness = ComputeCompleteness(saga, out var degradedSources);

        var result = new RootCauseInvestigationResult(
            OrderId: saga.OrderId,
            OrderFinding: saga.OrderFinding,
            Order: saga.OrderResultJson is not null ? JsonSerializer.Deserialize<OrderSummary>(saga.OrderResultJson) : null,
            InventoryFinding: saga.InventoryFinding,
            InventoryLevels: saga.InventoryResultJson is not null
                ? JsonSerializer.Deserialize<InventoryLevel[]>(saga.InventoryResultJson) ?? []
                : [],
            ProductFinding: saga.ProductFinding,
            ProductDetails: saga.ProductResultJson is not null
                ? JsonSerializer.Deserialize<ProductDetail[]>(saga.ProductResultJson) ?? []
                : [],
            Completeness: completeness,
            DegradedSources: degradedSources);

        var completedAt = _clock.GetUtcNow();
        saga.CompletedAt = completedAt;
        LogEnd(saga, completeness, completedAt, endedBy);

        // The saga responds from whatever consume context happens to finalize it -- never the
        // original request's context -- so the reply is sent explicitly to the address and
        // RequestId captured when InvestigateOrderRootCause was first consumed (research.md
        // Decision 2), rather than via the ConsumeContext.RespondAsync sugar. The send is bounded
        // (feature 028 research D8): an address the orchestrator may not use is dropped after
        // BusReplies:SendTimeoutSeconds, and the finalization below still commits.
        if (saga.ResponseAddress is not null)
        {
            await BoundedReply.SendAsync(
                context, saga.ResponseAddress, result, saga.RequestId, _replyTimeout, _logger, saga.CorrelationId);
            saga.ResponseAddress = null;
        }

        await context.TransitionToState(completeness == InvestigationCompleteness.Failed ? Failed : Completed);
    }

    private void LogEnd(OrderInvestigationSagaState saga, InvestigationCompleteness completeness, DateTimeOffset completedAt, string endedBy)
    {
        var missing = new List<string>();
        if (IsMissing(saga.OrderFinding)) missing.Add("Order");
        if (IsMissing(saga.InventoryFinding)) missing.Add("Inventory");
        if (IsMissing(saga.ProductFinding)) missing.Add("Product");

        OrderInvestigationLog.Ended(
            _logger,
            completeness == InvestigationCompleteness.Complete && endedBy == "report" ? LogLevel.Information : LogLevel.Warning,
            saga.CorrelationId, saga.OrderId, completeness.ToString(),
            missing.Count == 0 ? "none" : string.Join(',', missing),
            (long)(completedAt - saga.StartedAt).TotalMilliseconds, endedBy);
    }

    /// <summary>A source that gave no answer. "Not found" is an answer.</summary>
    private static bool IsMissing(SourceFindingStatus finding) =>
        finding is SourceFindingStatus.Unavailable or SourceFindingStatus.TimedOut;

    private static InvestigationCompleteness ComputeCompleteness(OrderInvestigationSagaState saga, out string[] degradedSources)
    {
        var degraded = new List<string>();

        if (IsMissing(saga.InventoryFinding))
        {
            degraded.Add("Inventory");
        }

        if (IsMissing(saga.ProductFinding))
        {
            degraded.Add("Product");
        }

        degradedSources = [.. degraded];

        // The order source itself could not be identified at all -- there is no order to report
        // on, so the whole investigation failed rather than merely degraded.
        if (IsMissing(saga.OrderFinding))
        {
            return InvestigationCompleteness.Failed;
        }

        return degraded.Count == 0 ? InvestigationCompleteness.Complete : InvestigationCompleteness.Degraded;
    }
}
