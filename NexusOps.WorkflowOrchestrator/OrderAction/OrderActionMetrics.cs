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

    public OrderActionMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _reconciliationRequired = meter.CreateCounter<long>(
            "nexusops.order_action.reconciliation_required",
            unit: "{action}",
            description: "Approved actions whose outcome the workflow could not confirm, tagged by action type and reason.");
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
        services.TryAddSingleton<OrderActionMetrics>();
        services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddMeter(OrderActionMetrics.MeterName));
        return services;
    }
}
