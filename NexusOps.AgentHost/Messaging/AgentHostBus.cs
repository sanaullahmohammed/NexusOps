using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Configuration;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;

namespace NexusOps.AgentHost.Messaging;

/// <summary>AgentHost's bus registration (feature 028): request clients only, under its own broker identity.</summary>
public static class AgentHostBus
{
    public static IServiceCollection AddAgentHostBus(this IServiceCollection services, IConfiguration configuration)
    {
        // How long each request may take, checked against the steps that the orchestrator takes for it
        // (feature 043). The callers pass the time with each request, so no client has one of its own.
        services.AddValidatedOptions<StepTimeoutOptions>(configuration, StepTimeoutOptions.SectionName);
        services.AddOptions<RequestTimeoutOptions>()
            .Bind(configuration.GetSection(RequestTimeoutOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RequestTimeoutOptions>, RequestTimeoutOptionsValidator>();

        // AgentHost's only saga-facing surface: OrderTools resolves a request client from IClientFactory
        // per call (see OrderTools.cs) and awaits the saga's response. No consumers, no saga logic — that
        // all lives in NexusOps.WorkflowOrchestrator (Constitution Principle I).
        services.AddMassTransit(x =>
        {
            // Approval endpoints get proper per-request scoped DI (unlike the singleton OrderTools), so
            // their request clients are registered directly rather than minted per call via IClientFactory
            // (research.md Decision 3).
            x.AddRequestClient<ApproveOrderAction>();
            x.AddRequestClient<RejectOrderAction>();
            x.AddRequestClient<ListPendingOrderActions>();

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.AgentHost, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
