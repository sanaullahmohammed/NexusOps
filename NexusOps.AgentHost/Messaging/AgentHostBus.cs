using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;

namespace NexusOps.AgentHost.Messaging;

/// <summary>AgentHost's bus registration (feature 028): request clients only, under its own broker identity.</summary>
public static class AgentHostBus
{
    /// <summary>How long <c>/approve</c> waits: the worst-case execution chain plus headroom (see the budget note at the registration). Also the bound on the send itself (feature 028, FR-013).</summary>
    public static readonly TimeSpan ApproveTimeout = TimeSpan.FromSeconds(25);

    /// <summary>How long <c>/reject</c> waits. It responds in the consume that receives it, so far less than <see cref="ApproveTimeout"/> suffices.</summary>
    public static readonly TimeSpan RejectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long <c>GET /api/approvals</c> waits for the list. It is one indexed read in the orchestrator, so like <see cref="RejectTimeout"/> a few seconds suffice (feature 032, FR-019).</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(5);

    public static IServiceCollection AddAgentHostBus(this IServiceCollection services, IConfiguration configuration)
    {
        // AgentHost's only saga-facing surface: OrderTools resolves a request client from IClientFactory
        // per call (see OrderTools.cs) and awaits the saga's response. No consumers, no saga logic — that
        // all lives in NexusOps.WorkflowOrchestrator (Constitution Principle I).
        services.AddMassTransit(x =>
        {
            // Approval endpoints get proper per-request scoped DI (unlike the singleton OrderTools), so
            // their request clients are registered directly rather than minted per call via IClientFactory
            // (research.md Decision 3). Timeouts per contracts/saga-message-contracts.md's budget table:
            // approval blocks for the worst-case execution chain (order + inventory + compensation legs,
            // 5s each = 15s) plus headroom; rejection responds immediately, so a much shorter timeout
            // suffices. Widened from an initial 20s (zero headroom above the 15s worst case, the same
            // "single leg's figure, not the true worst case" mistake 005's research.md Decision 2 already
            // corrected once for RootCauseTimeout, and this feature's own ActionRequestTimeout already
            // repeated once live -- code review finding, fixed here before it recurred live a third time).
            x.AddRequestClient<ApproveOrderAction>(RequestTimeout.After(s: (int)ApproveTimeout.TotalSeconds));
            x.AddRequestClient<RejectOrderAction>(RequestTimeout.After(s: (int)RejectTimeout.TotalSeconds));
            x.AddRequestClient<ListPendingOrderActions>(RequestTimeout.After(s: (int)ListTimeout.TotalSeconds));

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.AgentHost, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
