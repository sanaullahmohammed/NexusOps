using System.Reflection;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Messages;
using NexusOps.InventoryService.Consumers;
using NexusOps.InventoryService.Data;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Inventory;

/// <summary>
/// Covers spec 006 User Story 7 / FR-019: a redelivered <c>ExecuteInventoryRestock</c> (e.g.
/// <c>OrderActionExecutionConsumer</c> crashing after this call succeeds but before publishing
/// <c>OrderActionExecutionCompleted</c>) must not double-credit the same restock — unlike the order
/// mutation, there is no natural "already restocked" guard, so this consumer needs its own
/// idempotency check (code review finding).
/// </summary>
public sealed class ExecuteInventoryRestockConsumerTests
{
    private const string Conflict = "This reference was already used for a different request.";

    private static async Task<(ITestHarness Harness, InventoryMutationOverlay Overlay)> StartHarnessAsync() =>
        await StartHarnessAsync(new CapturingLoggerProvider());

    private static async Task<(ITestHarness Harness, InventoryMutationOverlay Overlay)> StartHarnessAsync(CapturingLoggerProvider logs)
    {
        var overlay = new InventoryMutationOverlay();
        var provider = new ServiceCollection()
            .AddSingleton(overlay)
            .AddLogging(b => b.AddProvider(logs))
            .AddMassTransitTestHarness(x => x.AddConsumer<ExecuteInventoryRestockConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        return (harness, overlay);
    }

    [Fact]
    public async Task Restock_IsAppliedToTheOverlay()
    {
        var (harness, overlay) = await StartHarnessAsync();

        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var response = await client.GetResponse<InventoryRestockExecuted>(
            new ExecuteInventoryRestock(Guid.NewGuid(), "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 1)]));

        Assert.True(response.Message.Success);
        Assert.Equal(1, overlay.GetDelta("SKU-ELEC-001"));
    }

    [Fact]
    public async Task RedeliveredRestock_ForTheSameCorrelationId_IsAppliedOnlyOnce()
    {
        var (harness, overlay) = await StartHarnessAsync();

        var correlationId = Guid.NewGuid();
        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var lines = new[] { new InventoryRestockLine("SKU-ELEC-001", 1) };

        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(correlationId, "ORD-0003", lines));
        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(correlationId, "ORD-0003", lines));

        Assert.Equal(1, overlay.GetDelta("SKU-ELEC-001"));
    }

    [Fact]
    public async Task RestockWithADifferentCorrelationId_IsAppliedIndependently()
    {
        var (harness, overlay) = await StartHarnessAsync();

        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var lines = new[] { new InventoryRestockLine("SKU-ELEC-001", 1) };

        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(Guid.NewGuid(), "ORD-0003", lines));
        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(Guid.NewGuid(), "ORD-0004", lines));

        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
    }

    [Fact]
    public async Task Repeat_WithTheSameOrderAndLines_GetsTheStoredAnswer_AddsNothing_AndLogsReplayed()
    {
        var logs = new CapturingLoggerProvider();
        var (harness, overlay) = await StartHarnessAsync(logs);
        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var reference = Guid.NewGuid();
        var lines = new[] { new InventoryRestockLine("SKU-ELEC-001", 2), new InventoryRestockLine("SKU-HOME-001", 1) };

        var first = await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(reference, "ORD-0003", lines));
        var second = await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(reference, "ORD-0003", lines));

        Assert.Equal(first.Message, second.Message);
        Assert.True(second.Message.Success);
        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
        Assert.Equal(1, overlay.GetDelta("SKU-HOME-001"));
        var replayed = Assert.Single(logs.Named("inventory_restock.replayed"));
        Assert.Equal(LogLevel.Information, replayed.Level);
    }

    [Fact]
    public async Task Repeat_WithTheOrderIdOrSkuInAnotherCase_OrLinesInAnotherOrder_IsTheSameRequest()
    {
        var logs = new CapturingLoggerProvider();
        var (harness, overlay) = await StartHarnessAsync(logs);
        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var reference = Guid.NewGuid();

        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(reference, "ORD-0003",
            [new InventoryRestockLine("SKU-ELEC-001", 2), new InventoryRestockLine("SKU-HOME-001", 1)]));
        var again = await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(reference, "ord-0003",
            [new InventoryRestockLine("sku-home-001", 1), new InventoryRestockLine("sku-elec-001", 2)]));

        Assert.True(again.Message.Success);
        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
        Assert.Equal(1, overlay.GetDelta("SKU-HOME-001"));
        Assert.Empty(logs.Named("inventory_restock.key_conflict"));
        Assert.Single(logs.Named("inventory_restock.replayed"));
    }

    [Fact]
    public async Task Repeat_WithADifferentRequest_IsRefused_AddsNothing_AndLogsKeyConflict()
    {
        var logs = new CapturingLoggerProvider();
        var (harness, overlay) = await StartHarnessAsync(logs);
        var client = harness.GetRequestClient<ExecuteInventoryRestock>();
        var reference = Guid.NewGuid();
        await client.GetResponse<InventoryRestockExecuted>(new ExecuteInventoryRestock(reference, "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 2)]));

        ExecuteInventoryRestock[] different =
        [
            new(reference, "ORD-0003", [new InventoryRestockLine("SKU-HOME-001", 2)]),
            new(reference, "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 3)]),
            new(reference, "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 2), new InventoryRestockLine("SKU-HOME-001", 1)]),
            new(reference, "ORD-0004", [new InventoryRestockLine("SKU-ELEC-001", 2)]),
        ];

        foreach (var message in different)
        {
            var response = await client.GetResponse<InventoryRestockExecuted>(message);
            Assert.False(response.Message.Success);
            Assert.Equal(Conflict, response.Message.FailureReason);
        }

        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
        Assert.Equal(0, overlay.GetDelta("SKU-HOME-001"));
        var conflicts = logs.Named("inventory_restock.key_conflict").ToList();
        Assert.Equal(different.Length, conflicts.Count);
        Assert.All(conflicts, e => Assert.Equal(LogLevel.Error, e.Level));
    }

    [Fact]
    public void ConflictingDelivery_RecordsNothing_SoTheOriginalStillReplays()
    {
        var overlay = new InventoryMutationOverlay();
        var reference = Guid.NewGuid();
        var original = new ExecuteInventoryRestock(reference, "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 2)]);

        Assert.Equal(InventoryRestockDisposition.Applied, overlay.Restock(original).Disposition);
        Assert.Equal(InventoryRestockDisposition.KeyConflict,
            overlay.Restock(original with { OrderId = "ORD-0009" }).Disposition);
        Assert.Equal(InventoryRestockDisposition.Replayed, overlay.Restock(original).Disposition);
    }

    [Fact]
    public async Task ConcurrentDeliveriesOfOneReference_AddEachDeltaOnce_AndBothSucceed()
    {
        for (var run = 0; run < 100; run++)
        {
            var overlay = new InventoryMutationOverlay();
            var message = new ExecuteInventoryRestock(Guid.NewGuid(), "ORD-0003",
                [new InventoryRestockLine("SKU-ELEC-001", 2), new InventoryRestockLine("SKU-HOME-001", 3)]);
            using var barrier = new Barrier(2);

            var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return overlay.Restock(message);
            })).ToArray();
            var decisions = await Task.WhenAll(tasks);

            Assert.All(decisions, d => Assert.True(d.Answer.Success));
            Assert.Equal(1, decisions.Count(d => d.Disposition == InventoryRestockDisposition.Applied));
            Assert.Equal(1, decisions.Count(d => d.Disposition == InventoryRestockDisposition.Replayed));
            Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
            Assert.Equal(3, overlay.GetDelta("SKU-HOME-001"));
        }
    }

    [Fact]
    public async Task AReplyThatThrows_DoesNotFault_LogsReplyFailed_AndTheRestockStaysRecorded()
    {
        var logs = new CapturingLoggerProvider();
        var overlay = new InventoryMutationOverlay();
        var consumer = new ExecuteInventoryRestockConsumer(overlay, new TestLogger<ExecuteInventoryRestockConsumer>(logs.CreateLogger("test")));
        var message = new ExecuteInventoryRestock(Guid.NewGuid(), "ORD-0003", [new InventoryRestockLine("SKU-ELEC-001", 2)]);

        await consumer.Consume(ThrowingContext.Create(message));

        var failed = Assert.Single(logs.Named("inventory_restock.reply_failed"));
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.NotNull(failed.Exception);
        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));

        // A repeat gets the recorded answer and adds nothing.
        Assert.Equal(InventoryRestockDisposition.Replayed, overlay.Restock(message).Disposition);
        Assert.Equal(2, overlay.GetDelta("SKU-ELEC-001"));
    }

    private sealed class TestLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }

    /// <summary>A <see cref="ConsumeContext{T}"/> that carries a message and whose every reply throws.</summary>
    private class ThrowingContext : DispatchProxy
    {
        private object? _message;

        public static ConsumeContext<ExecuteInventoryRestock> Create(ExecuteInventoryRestock message)
        {
            var proxy = Create<ConsumeContext<ExecuteInventoryRestock>, ThrowingContext>();
            ((ThrowingContext)(object)proxy)._message = message;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_Message")
            {
                return _message;
            }

            if (targetMethod is { Name: var name } && name.StartsWith("RespondAsync", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("the reply cannot be sent");
            }

            return targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}
