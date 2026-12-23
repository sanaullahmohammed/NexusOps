using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging;
using NexusOps.ProductService.Consumers;

namespace NexusOps.ProductService.Messaging;

/// <summary>ProductService's bus registration (feature 028): its consumer, under its own broker identity.</summary>
public static class ProductServiceBus
{
    public static IServiceCollection AddProductServiceBus(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.AddConsumer<RequestProductFindingConsumer>();

            // No participant may declare MassTransit:Fault--… exchanges; a poison must reach _error, not loop (feature 030, D8).
            x.DisableFaultPublishingOnConfiguredEndpoints();

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.ProductService, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
