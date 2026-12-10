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

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.ProductService, configuration);
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
