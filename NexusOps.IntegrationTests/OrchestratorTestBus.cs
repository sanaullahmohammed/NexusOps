using System.Collections.Concurrent;
using System.Diagnostics;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;

namespace NexusOps.IntegrationTests;

/// <summary>
/// A second bus under <c>workflow-orchestrator</c>'s own identity, in its own service provider (the
/// fixture's bus is the agent host's, which may publish neither <c>BeginOrderActionExecution</c>, nor
/// <c>CompensateOrderMutation</c>, nor <c>OrderActionOverdue</c>). It can publish and request as the
/// orchestrator does, and it taps <see cref="OrderActionExecutionCompleted"/> through a queue named
/// <c>workflow-orchestrator_bus_it030-…</c>: the orchestrator may read that message's exchange and owns
/// every <c>_bus_</c> name.
/// <para>
/// Moved from <c>MutationLegIntegrityTests</c> without a change to what it does (feature 032, T049), so
/// that <c>ApprovalLifecycleTests</c> can publish <see cref="OrderActionOverdue"/> with it.
/// </para>
/// </summary>
internal sealed class OrchestratorTestBus : IAsyncDisposable
{
    private static readonly TimeSpan CompletionWait = TimeSpan.FromSeconds(30);

    private readonly IHost _host;
    private readonly ConcurrentQueue<OrderActionExecutionCompleted> _completions = new();

    private OrchestratorTestBus(IHost host) => _host = host;

    public static async Task<OrchestratorTestBus> StartAsync(string connectionString)
    {
        var tapQueue = $"{BusParticipant.WorkflowOrchestrator}_bus_it030-{Guid.NewGuid():N}";

        var builder = Host.CreateApplicationBuilder();

        // Without this, StartAsync returns before the bus is connected, and a request sent at once
        // can race its own reply endpoint (and the tap) coming up.
        builder.Services.Configure<MassTransitHostOptions>(options =>
        {
            options.WaitUntilStarted = true;
            options.StartTimeout = TimeSpan.FromSeconds(30);
        });

        OrchestratorTestBus? bus = null;
        builder.Services.AddMassTransit(x =>
        {
            x.AddRequestClient<CompensateOrderMutation>(RequestTimeout.After(s: 30));
            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.WorkflowOrchestrator, connectionString);
                cfg.ReceiveEndpoint(tapQueue, e =>
                {
                    e.Durable = false;
                    e.AutoDelete = true;
                    NexusOpsBusExtensions.DisableFaultPublishing(e);
                    e.Handler<OrderActionExecutionCompleted>(handlerContext =>
                    {
                        bus!._completions.Enqueue(handlerContext.Message);
                        return Task.CompletedTask;
                    });
                });
            });
        });

        var host = builder.Build();
        bus = new OrchestratorTestBus(host);
        try
        {
            await host.StartAsync();
        }
        catch
        {
            host.Dispose();
            throw;
        }

        return bus;
    }

    public Task Publish<T>(T message) where T : class =>
        _host.Services.GetRequiredService<IBus>().Publish(message);

    public IRequestClient<CompensateOrderMutation> CompensateClient =>
        _host.Services.GetRequiredService<IRequestClient<CompensateOrderMutation>>();

    public IReadOnlyList<OrderActionExecutionCompleted> CompletionsFor(Guid reference) =>
        [.. _completions.Where(c => c.CorrelationId == reference)];

    /// <summary>Waits until the tap has seen <paramref name="count"/> completions for the reference, and returns them.</summary>
    public async Task<IReadOnlyList<OrderActionExecutionCompleted>> WaitForCompletionsAsync(Guid reference, int count)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < CompletionWait)
        {
            var seen = CompletionsFor(reference);
            if (seen.Count >= count)
            {
                return seen;
            }

            await Task.Delay(100);
        }

        var final = CompletionsFor(reference);
        Assert.Fail($"The tap saw {final.Count} completion(s) for the reference after {CompletionWait.TotalSeconds:0} s; expected {count}.");
        return final;
    }

    public async ValueTask DisposeAsync()
    {
        // Bounded: a bus that cannot stop must not hold the whole run.
        using var stopBound = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await _host.StopAsync(stopBound.Token);
        }
        finally
        {
            _host.Dispose();
        }
    }
}
