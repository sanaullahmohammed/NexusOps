using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusOps.Contracts.Dtos;
using OpenTelemetry.Metrics;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The operator signal for an action the workflow could not confirm (feature 030 FR-011). One counter,
/// incremented with the saga's <c>order_action.reconciliation_required</c> error log, once per recorded
/// <see cref="OrderActionExecutionOutcome.RequiresReconciliation"/> outcome. It has no reference tag, which
/// would make one series per action: an alert leads to the log and to the runbook's first query.
/// Neither carries a requester, a decider, a name or a token (SC-008).
/// </summary>
public sealed class OrderActionMetrics
{
    public const string MeterName = "NexusOps.WorkflowOrchestrator.OrderAction";

    private readonly Counter<long> _reconciliationRequired;
    private readonly Counter<long> _expired;
    private readonly TimeProvider _clock;

    // The last reading of the waiting actions, replaced as a whole. Null until the first check, and
    // after one that could not read the database: the gauges then report nothing, which is not 0.
    private volatile PendingBacklog? _backlog;

    public OrderActionMetrics(IMeterFactory meterFactory, TimeProvider clock)
    {
        _clock = clock;
        var meter = meterFactory.Create(MeterName);
        _expired = meter.CreateCounter<long>(
            "nexusops.order_action.expired",
            unit: "{action}",
            description: "Actions that expired without a decision, tagged by action type.");
        meter.CreateObservableGauge(
            "nexusops.order_action.pending",
            () => ReadPending(),
            unit: "{action}",
            description: "Actions that wait for a decision and can still get one, as of the last check.");
        meter.CreateObservableGauge(
            "nexusops.order_action.pending.oldest_age",
            () => ReadOldestAge(),
            unit: "s",
            description: "How long the oldest waiting action has waited since its request; 0 if none waits.");
        _reconciliationRequired = meter.CreateCounter<long>(
            "nexusops.order_action.reconciliation_required",
            unit: "{action}",
            description: "Approved actions whose outcome the workflow could not confirm, tagged by action type and reason.");
    }

    /// <summary>Counts one action that expired, tagged <c>action_type</c>.</summary>
    public void Expired(OrderActionType actionType) =>
        _expired.Add(1, new KeyValuePair<string, object?>("action_type", actionType == OrderActionType.Refund ? "refund" : "cancellation"));

    /// <summary>
    /// Stores the latest reading of the waiting actions. <c>null</c> after a check that could not read
    /// the database, so the gauges report nothing instead of a stale value.
    /// </summary>
    public void SetBacklog(PendingBacklog? backlog)
    {
        _backlog = backlog;
    }

    private IEnumerable<Measurement<long>> ReadPending() =>
        _backlog is { } backlog ? [new Measurement<long>(backlog.Count)] : [];

    // The age is computed when the metric is collected, so it keeps growing between checks.
    private IEnumerable<Measurement<double>> ReadOldestAge()
    {
        if (_backlog is not { } backlog) return [];
        if (backlog.OldestRequestedAt is not { } oldest) return [new Measurement<double>(0)];
        return [new Measurement<double>(Math.Max(0, (_clock.GetUtcNow() - oldest).TotalSeconds))];
    }

    /// <summary>Counts one action, tagged <c>action_type</c> (<c>refund</c> or <c>cancellation</c>) and <c>reason</c>.</summary>
    public void ReconciliationRequired(OrderActionType actionType, string reason) =>
        _reconciliationRequired.Add(
            1,
            new KeyValuePair<string, object?>("action_type", actionType == OrderActionType.Refund ? "refund" : "cancellation"),
            new KeyValuePair<string, object?>("reason", reason));
}

public static class OrderActionMetricsServiceExtensions
{
    /// <summary>
    /// Registers <see cref="OrderActionMetrics"/> and exports its meter over OpenTelemetry. Called from
    /// <c>AddOrderActionSaga</c>, so the saga's own registration brings its meter; safe to call twice.
    /// </summary>
    public static IServiceCollection AddOrderActionMetrics(this IServiceCollection services)
    {
        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<OrderActionMetrics>();
        services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddMeter(OrderActionMetrics.MeterName));
        return services;
    }
}
