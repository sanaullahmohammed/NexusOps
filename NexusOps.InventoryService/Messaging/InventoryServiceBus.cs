using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.InventoryService.Consumers;
using NexusOps.Messaging;

namespace NexusOps.InventoryService.Messaging;

/// <summary>InventoryService's bus registration (feature 028): its consumers, under its own broker identity.</summary>
public static class InventoryServiceBus
{
    public static IServiceCollection AddInventoryServiceBus(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.AddConsumer<RequestInventoryFindingConsumer>();
            x.AddConsumer<ExecuteInventoryRestockConsumer>();

            // No participant may declare MassTransit:Fault--… exchanges; a poison must reach _error, not loop (feature 030, D8).
            x.DisableFaultPublishingOnConfiguredEndpoints();

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.InventoryService, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
