using System.Diagnostics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Configuration;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 043 US3 in the orchestrator (FR-015 to FR-017, contracts/settings-and-signals.md): the steps' ranges, the
/// three relations that it checks at its start, and that each setting reaches the wait it is for.
/// </summary>
public class StepTimeoutOptionsTests
{
    private static IHost BuildHost(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();
        // Both, as in Program.cs: each registers the steps.
        return new HostBuilder()
            .ConfigureServices(services => services.AddOrderActionLifecycle(configuration).AddOrderInvestigationLifecycle(configuration))
            .Build();
    }

    private static async Task<string[]> FaultsAsync(params (string Key, string Value)[] settings)
    {
        using var host = BuildHost(settings);
        var thrown = await Record.ExceptionAsync(() => host.StartAsync());
        return thrown switch
        {
            null => [],
            OptionsValidationException one => [.. one.Failures],
            AggregateException several => [.. several.InnerExceptions.Cast<OptionsValidationException>().SelectMany(e => e.Failures)],
            _ => throw thrown
        };
    }

    [Fact]
    public async Task TheDefaults_AreTheTimesFromBefore()
    {
        using var host = BuildHost();
        await host.StartAsync();

        var steps = host.Services.GetRequiredService<IOptions<StepTimeoutOptions>>().Value;
        Assert.Equal((5, 5, 5), (steps.InvestigationSourceSeconds, steps.RequestCheckSeconds, steps.ExecutionStepSeconds));
    }

    [Theory]
    [InlineData("InvestigationSourceSeconds")]
    [InlineData("RequestCheckSeconds")]
    [InlineData("ExecutionStepSeconds")]
    public async Task EachStep_HasItsRange_AndIsReportedOnce(string key)
    {
        (string, string)[] wide = [("OrderAction:ExecutionTimeoutSeconds", "3600"), ("OrderAction:ValidationTimeoutSeconds", "600"), ("OrderInvestigation:TimeLimitSeconds", "3600")];

        Assert.Empty(await FaultsAsync([.. wide, ($"StepTimeouts:{key}", "1")]));
        Assert.Empty(await FaultsAsync([.. wide, ($"StepTimeouts:{key}", "60")]));
        foreach (var bad in new[] { "0", "61" })
        {
            Assert.Contains($"StepTimeouts:{key} must be between 1 and 60.", Assert.Single(await FaultsAsync([.. wide, ($"StepTimeouts:{key}", bad)])));
        }

        using var host = BuildHost(($"StepTimeouts:{key}", "soon"));
        Assert.Contains($"StepTimeouts:{key}", (await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync())).ToString());
    }

    [Theory]
    [InlineData("OrderAction:ExecutionTimeoutSeconds", "ExecutionStepSeconds", 12, 36, "3 times ")]
    [InlineData("OrderAction:ValidationTimeoutSeconds", "RequestCheckSeconds", 20, 20, "")]
    [InlineData("OrderInvestigation:TimeLimitSeconds", "InvestigationSourceSeconds", 20, 40, "2 times ")]
    public async Task ALimitThatIsNotLongerThanItsSteps_StopsTheStart(string key, string stepKey, int step, int limit, string times)
    {
        var fault = Assert.Single(await FaultsAsync((key, $"{limit}"), ($"StepTimeouts:{stepKey}", $"{step}")));

        Assert.Equal($"{key} must be longer than {times}StepTimeouts:{stepKey}.", fault);
        Assert.Empty(await FaultsAsync((key, $"{limit + 1}"), ($"StepTimeouts:{stepKey}", $"{step}")));
    }

    [Fact]
    public async Task SeveralFaults_AreNamedTogether()
    {
        var faults = await FaultsAsync(
            ("StepTimeouts:ExecutionStepSeconds", "60"), ("StepTimeouts:RequestCheckSeconds", "60"), ("StepTimeouts:InvestigationSourceSeconds", "60"),
            ("OrderAction:RetentionDays", "0"));

        // 180 s against 120, 60 against 30, 120 against 60, and the key out of its range.
        Assert.Equal(4, faults.Length);
        Assert.All(["OrderAction:ExecutionTimeoutSeconds", "OrderAction:ValidationTimeoutSeconds", "OrderInvestigation:TimeLimitSeconds", "OrderAction:RetentionDays"],
            key => Assert.Single(faults, f => f.StartsWith(key)));
    }

    [Fact]
    public async Task TheSmallestLimits_StillStartWithTheDefaultSteps() =>
        Assert.Empty(await FaultsAsync(
            ("OrderAction:ExecutionTimeoutSeconds", "30"), ("OrderAction:ValidationTimeoutSeconds", "15"), ("OrderInvestigation:TimeLimitSeconds", "30")));

    // ---- each setting reaches its wait: it is 1 s, the other two are 60, and nobody answers ----

    private static async Task<TimeSpan> TimeAsync<TConsumer, TDone>(object message, StepTimeoutOptions steps)
        where TConsumer : class, IConsumer where TDone : class
    {
        await using var provider = new ServiceCollection()
            .AddSingleton(Options.Create(steps))
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<TConsumer>();
                x.AddRequestClient<RequestOrderFinding>();
                x.AddRequestClient<RequestInventoryFinding>();
                x.AddRequestClient<RequestProductFinding>();
                x.AddRequestClient<ExecuteOrderMutation>();
                x.AddRequestClient<ExecuteInventoryRestock>();
                x.AddRequestClient<CompensateOrderMutation>();
            })
            .BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(20);
        await harness.Start();

        var watch = Stopwatch.StartNew();
        await harness.Bus.Publish(message);
        Assert.True(await harness.Published.Any<TDone>());
        return watch.Elapsed;
    }

    [Fact]
    public async Task ASourceOfAnInvestigation_IsAwaitedAsSet() => Assert.InRange(
        (await TimeAsync<InvestigationFanOutConsumer, OrderFindingReported>(
            new BeginInvestigationFanOut(Guid.NewGuid(), "ORD-0003"),
            new() { InvestigationSourceSeconds = 1, RequestCheckSeconds = 60, ExecutionStepSeconds = 60 })).TotalSeconds, 0.9, 10);

    [Fact]
    public async Task TheCheckOfARequest_IsAwaitedAsSet() => Assert.InRange(
        (await TimeAsync<OrderActionValidationConsumer, ActionValidationCompleted>(
            new BeginActionValidation(Guid.NewGuid(), "ORD-0003"),
            new() { InvestigationSourceSeconds = 60, RequestCheckSeconds = 1, ExecutionStepSeconds = 60 })).TotalSeconds, 0.9, 10);

    [Fact]
    public async Task AStepOfAnExecution_IsAwaitedAsSet() => Assert.InRange(
        (await TimeAsync<OrderActionExecutionConsumer, OrderActionExecutionCompleted>(
            new BeginOrderActionExecution(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 1m),
            new() { InvestigationSourceSeconds = 60, RequestCheckSeconds = 60, ExecutionStepSeconds = 1 })).TotalSeconds, 0.9, 10);
}
