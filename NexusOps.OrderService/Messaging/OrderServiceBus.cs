using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging;
using NexusOps.OrderService.Consumers;

namespace NexusOps.OrderService.Messaging;

/// <summary>OrderService's bus registration (feature 028): its consumers, under its own broker identity.</summary>
public static class OrderServiceBus
{
    public static IServiceCollection AddOrderServiceBus(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.AddConsumer<RequestOrderFindingConsumer>();
            x.AddConsumer<ExecuteOrderMutationConsumer>();
            x.AddConsumer<CompensateOrderMutationConsumer>();

            // No participant may declare MassTransit:Fault--… exchanges; a poison must reach _error, not loop (feature 030, D8).
            x.DisableFaultPublishingOnConfiguredEndpoints();

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.OrderService, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
