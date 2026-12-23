using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Xunit.Abstractions;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Feature 030 on the real bus, under 028's rights (quickstart.md §2): a repeated execution ends as one
/// execution would (case 1), a reversal for a change never made is refused (case 2), a poisoned
/// message is set aside while an approval executes once (case 3), and a failing request returns its
/// fault at once and leaves its action pending (case 4). Each case uses its own seed order, so none
/// depends on another's data: ORD-0010, ORD-0009 (which no case changes), ORD-0011 and ORD-0009.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class MutationLegIntegrityTests(WorkflowOrchestratorFixture fixture, ITestOutputHelper output)
{
    private static readonly CallerIdentity Alice = new("dotnet-user-jwts", "alice", "alice");
    private static readonly CallerIdentity Bob = new("dotnet-user-jwts", "bob", "bob");

    private static readonly TimeSpan CompletionWait = TimeSpan.FromSeconds(30);

    // ---- helpers ---------------------------------------------------------------------------

    private async Task<OrderSummary> GetOrderAsync(string orderId)
    {
        using var client = fixture.CreateOrderServiceClient();
        return await client.GetFromJsonAsync<OrderSummary>($"/orders/{orderId}")
            ?? throw new InvalidOperationException($"{orderId} was not returned.");
    }

    private async Task<Guid> RequestRefundAsync(string orderId, decimal amount)
    {
        var request = (await fixture.RefundClient.GetResponse<OrderActionRequestResult>(
            new RequestOrderRefund(orderId, amount, "integration test: feature 030", Alice))).Message;
        Assert.Equal(OrderActionStatus.AwaitingApproval, request.Status);
        return request.ApprovalReference;
    }

    /// <summary>
    /// A second bus under <c>workflow-orchestrator</c>'s own identity, in its own service provider
    /// (the fixture's bus is the agent host's, which may publish neither <c>BeginOrderActionExecution</c>
    /// nor <c>CompensateOrderMutation</c>). It can publish and request as the orchestrator does, and it
    /// taps <see cref="OrderActionExecutionCompleted"/> through a queue named <c>workflow-orchestrator_bus_it030-…</c>:
    /// the orchestrator may read that message's exchange and owns every <c>_bus_</c> name.
    /// </summary>
    private sealed class OrchestratorTestBus : IAsyncDisposable
    {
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

    private async Task<OrchestratorTestBus> StartOrchestratorBusAsync() =>
        await OrchestratorTestBus.StartAsync(await fixture.GetBusConnectionStringAsync(BusParticipant.WorkflowOrchestrator));

    /// <summary>
    /// How many messages wait in <paramref name="queue"/>, by a passive declare with the credential of the
    /// participant that owns it, or zero if the queue does not exist yet.
    /// </summary>
    private async Task<uint> QueueDepthAsync(string owner, string queue)
    {
        var connection = await RawBusClient.ConnectAsync(await fixture.GetBusConnectionStringAsync(owner), $"030-depth-probe-{owner}");
        try
        {
            await using var channel = await connection.CreateChannelAsync();
            try
            {
                return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
            }
            catch (OperationInterruptedException exception) when (exception.ShutdownReason?.ReplyCode == 404)
            {
                return 0;
            }
        }
        finally
        {
            await RawBusClient.CloseQuietlyAsync(connection);
        }
    }

    /// <summary>Waits until <paramref name="queue"/> holds at least <paramref name="atLeast"/> messages.</summary>
    private async Task<uint> WaitForQueueDepthAsync(string owner, string queue, uint atLeast)
    {
        var clock = Stopwatch.StartNew();
        uint depth = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            depth = await QueueDepthAsync(owner, queue);
            if (depth >= atLeast)
            {
                return depth;
            }

            await Task.Delay(250);
        }

        Assert.Fail($"'{queue}' held {depth} message(s) after {clock.Elapsed.TotalSeconds:0} s; expected at least {atLeast}.");
        return depth;
    }

    /// <summary>
    /// The lines of the broker's console log that mention <c>access_refused</c>, read through the
    /// AppHost's own log stream for the <c>rabbitmq</c> resource. The stream replays the log from the
    /// start and then waits, so the read ends when it has gone quiet. It fails the test, rather than
    /// reporting zero, if the log cannot be read at all.
    /// </summary>
    private async Task<IReadOnlyList<string>> ReadBrokerRefusalsAsync()
    {
        var logs = fixture.App.Services.GetRequiredService<ResourceLoggerService>();

        // A container's log is keyed by its resolved instance name (rabbitmq-<suffix>), not by the model name.
        var broker = fixture.App.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == "rabbitmq");
        var total = 0;
        var refusals = new List<string>();

        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await foreach (var batch in logs.WatchAsync(broker).WithCancellation(window.Token))
            {
                foreach (var line in batch)
                {
                    total++;
                    if (line.Content.Contains("access_refused", StringComparison.OrdinalIgnoreCase))
                    {
                        refusals.Add(line.Content);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed: whatever the stream replayed is the log so far.
        }

        Assert.True(total > 0, "The broker's console log could not be read (the log stream returned no lines), so 'no access_refused' cannot be checked.");
        return refusals;
    }

    // ---- case 1: a repeated execution (T044, FR-005, FR-019, SC-001) ---------------------------------

    [Fact]
    public async Task RepeatedExecution_EndsExecutedAgain_AndTheOrderIsRefundedOnce()
    {
        // ORD-0010: a pending order no other integration test touches.
        const string orderId = "ORD-0010";
        const decimal amount = 10.00m;

        await using var bus = await StartOrchestratorBusAsync();

        var reference = await RequestRefundAsync(orderId, amount);
        var decision = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(
            new ApproveOrderAction(reference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);

        var first = await bus.WaitForCompletionsAsync(reference, 1);
        Assert.Equal(OrderActionExecutionOutcome.Executed, first[0].Outcome);

        // The same execution, delivered again: a crash before the acknowledgement does exactly this.
        await bus.Publish(new BeginOrderActionExecution(reference, OrderActionType.Refund, orderId, amount));

        var both = await bus.WaitForCompletionsAsync(reference, 2);
        Assert.All(both, completion =>
        {
            Assert.Equal(OrderActionExecutionOutcome.Executed, completion.Outcome);
            Assert.Null(completion.ReconciliationReason);
        });

        // The saga was finished, so the repeat's completion changed nothing on the record.
        var row = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(row);
        Assert.Equal("Completed", row!.CurrentState);
        Assert.Equal("Executed", row.ExecutionOutcome);
        Assert.Null(row.ReconciliationReason);

        var order = await GetOrderAsync(orderId);
        Assert.Equal("refunded", order.Status);
        Assert.Equal(amount, order.RefundedAmount);
    }

    // ---- case 2: a forged reversal (T045, FR-007, FR-019, SC-004) -----------------------------------

    [Fact]
    public async Task ReversalForAChangeNeverMade_IsRefused_AndTheOrderIsUnchanged()
    {
        // ORD-0009: cancelled in the seed data, and never changed by any case.
        const string orderId = "ORD-0009";

        await using var bus = await StartOrchestratorBusAsync();

        var answer = (await bus.CompensateClient.GetResponse<OrderMutationCompensated>(
            new CompensateOrderMutation(Guid.NewGuid(), orderId, "Pending"))).Message;

        Assert.False(answer.Success);
        Assert.Equal("No change is recorded for this reference.", answer.FailureReason);

        var order = await GetOrderAsync(orderId);
        Assert.Equal("cancelled", order.Status);
    }

    // ---- case 3: a poisoned message (T046, FR-013, FR-015, FR-019, SC-009) -----------------------------

    /// <summary>
    /// F0's published poison (verdict.md, Q5): a <c>BeginOrderActionExecution</c> whose correlation id is
    /// not a Guid, so it cannot be deserialised and never reaches a consumer. A raw channel, because
    /// MassTransit cannot serialise the value.
    /// </summary>
    private static byte[] PoisonedBeginExecution() => Encoding.UTF8.GetBytes(
        $$$"""{"messageId":"{{{Guid.NewGuid()}}}","messageType":["urn:message:{{{BeginExecutionExchange}}}"],"message":{"correlationId":"not-a-guid","actionType":0,"orderId":"ORD-POISON","amount":1},"sentTime":"{{{DateTime.UtcNow:O}}}","headers":{}}""");

    private const string BeginExecutionExchange = "NexusOps.Contracts.Messages:BeginOrderActionExecution";

    [Fact]
    public async Task PoisonedMessage_IsSetAside_WhileAnApprovalStillExecutesOnce()
    {
        // ORD-0011: a shipped order no other integration test touches.
        const string orderId = "ORD-0011";
        const decimal amount = 20.00m;
        const string errorQueue = "OrderActionExecution_error";

        var refusalsBefore = (await ReadBrokerRefusalsAsync()).Count;
        output.WriteLine($"access_refused lines in the broker log before the case: {refusalsBefore}");
        var setAsideBefore = await QueueDepthAsync(BusParticipant.WorkflowOrchestrator, errorQueue);

        var reference = await RequestRefundAsync(orderId, amount);

        // The poison goes in on the orchestrator's own credential: the only one that may write to this exchange.
        var connection = await RawBusClient.ConnectAsync(
            await fixture.GetBusConnectionStringAsync(BusParticipant.WorkflowOrchestrator), "030-poison-probe");
        try
        {
            await using var channel = await connection.CreateChannelAsync();
            await channel.BasicPublishAsync(
                BeginExecutionExchange, string.Empty, mandatory: false,
                new BasicProperties { ContentType = "application/vnd.masstransit+json", Persistent = true },
                PoisonedBeginExecution());
            // A round trip, so a refused publish would have closed the channel before the next step.
            await channel.BasicQosAsync(0, 1, false);
        }
        finally
        {
            await RawBusClient.CloseQuietlyAsync(connection);
        }

        var clock = Stopwatch.StartNew();
        var decision = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(
            new ApproveOrderAction(reference, Bob))).Message;
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(25), $"The approval took {clock.Elapsed} to answer.");
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.ExecutionOutcome);

        var row = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(row);
        Assert.Equal("Completed", row!.CurrentState);
        Assert.Equal("Executed", row.ExecutionOutcome);

        var order = await GetOrderAsync(orderId);
        Assert.Equal("refunded", order.Status);
        Assert.Equal(amount, order.RefundedAmount);

        // The poison was set aside, in its endpoint's _error queue.
        await WaitForQueueDepthAsync(BusParticipant.WorkflowOrchestrator, errorQueue, setAsideBefore + 1);

        // And the broker refused nothing since the case began (the read grant and PublishFaults = false, D8).
        var refusals = await ReadBrokerRefusalsAsync();
        output.WriteLine($"access_refused lines in the broker log after the case: {refusals.Count}");
        Assert.True(
            refusals.Count == refusalsBefore,
            $"The broker logged {refusals.Count - refusalsBefore} new access_refused line(s) during the case:{Environment.NewLine}"
            + string.Join(Environment.NewLine, refusals.Skip(refusalsBefore).Take(3)));
    }

    // ---- case 4: a failing request (T047, FR-013, FR-019, SC-009) --------------------------------------

    [Fact]
    public async Task FailingRequest_ReturnsItsFaultAtOnce_AndTheActionStaysPending()
    {
        // ORD-0009 again: a cancelled order, so a refund that is never approved changes nothing.
        const string orderId = "ORD-0009";
        const string errorQueue = "OrderActionSagaState_error";

        var setAsideBefore = await QueueDepthAsync(BusParticipant.WorkflowOrchestrator, errorQueue);
        var reference = await RequestRefundAsync(orderId, 10.00m);

        // F0's request poison (verdict.md, Q5): an approval that names no decider. The saga throws on it.
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<RequestFaultException>(() =>
            fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(reference, DecidedBy: null)));
        clock.Stop();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"The fault took {clock.Elapsed} to reach the caller.");

        // The message is set aside, whatever its own state.
        await WaitForQueueDepthAsync(BusParticipant.WorkflowOrchestrator, errorQueue, setAsideBefore + 1);

        // The action is still waiting for a decision...
        var pending = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(pending);
        Assert.Equal("AwaitingApproval", pending!.CurrentState);
        Assert.Null(pending.DecidedBySubject);
        Assert.Null(pending.DecidedAt);

        // ...so a real decision still works.
        var rejection = (await fixture.RejectClient.GetResponse<OrderActionDecisionResult>(
            new RejectOrderAction(reference, "integration test: feature 030", Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejection.DecisionStatus);

        var order = await GetOrderAsync(orderId);
        Assert.Equal("cancelled", order.Status);
    }
}
