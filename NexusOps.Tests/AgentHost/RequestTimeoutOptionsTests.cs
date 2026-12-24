using System.Diagnostics;
using System.Reflection;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Messaging;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts.Configuration;
using NexusOps.Contracts.Identity;
using NexusOps.Tests.Bus;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 043 US3 in AgentHost (FR-015 to FR-017, contracts/settings-and-signals.md): the ranges of its five waits,
/// their three relations to the orchestrator's steps, and that the tools use them. The endpoints' waits are in
/// <see cref="ApprovalTimeoutTests"/>.
/// </summary>
public class RequestTimeoutOptionsTests
{
    private static string[] Faults(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();
        using var provider = new ServiceCollection().AddLogging().AddAgentHostBus(configuration).BuildServiceProvider();
        // The checks that the start makes, without the bus.
        return Record.Exception(() => provider.GetRequiredService<IStartupValidator>().Validate()) switch
        {
            null => [],
            OptionsValidationException one => [.. one.Failures],
            AggregateException several => [.. several.InnerExceptions.Cast<OptionsValidationException>().SelectMany(e => e.Failures)],
            var other => throw other
        };
    }

    [Fact]
    public void TheDefaults_AreTheTimesFromBefore_AndValid()
    {
        var options = new RequestTimeoutOptions();

        Assert.Equal((12, 10, 25, 5, 5),
            (options.InvestigationSeconds, options.ActionRequestSeconds, options.ApproveSeconds, options.RejectSeconds, options.ListSeconds));
        Assert.Empty(Faults());
    }

    [Theory]
    [InlineData("InvestigationSeconds", 300)]
    [InlineData("ActionRequestSeconds", 300)]
    [InlineData("ApproveSeconds", 300)]
    [InlineData("RejectSeconds", 60)]
    [InlineData("ListSeconds", 60)]
    public void EachKey_HasItsRange(string key, int max)
    {
        Assert.Empty(Faults(($"RequestTimeouts:{key}", $"{max}")));
        foreach (var bad in new[] { 0, max + 1 })
        {
            Assert.Equal($"RequestTimeouts:{key} must be between 1 and {max}.", Assert.Single(Faults(($"RequestTimeouts:{key}", $"{bad}"))));
        }

        Assert.Contains($"RequestTimeouts:{key}", Assert.ThrowsAny<Exception>(() => Faults(($"RequestTimeouts:{key}", "soon"))).ToString());
    }

    [Fact]
    public void TheSmallestValue_IsOneSecond_WhereNoStepIsLonger() =>
        Assert.Empty(Faults(("RequestTimeouts:RejectSeconds", "1"), ("RequestTimeouts:ListSeconds", "1")));

    [Theory]
    [InlineData("InvestigationSeconds", "InvestigationSourceSeconds", 6, 12, "2 times ")]
    [InlineData("ActionRequestSeconds", "RequestCheckSeconds", 10, 10, "")]
    [InlineData("ApproveSeconds", "ExecutionStepSeconds", 9, 27, "3 times ")]
    public void AWaitThatIsNotLongerThanItsSteps_IsRefused(string key, string stepKey, int step, int wait, string times)
    {
        var fault = Assert.Single(Faults(($"RequestTimeouts:{key}", $"{wait}"), ($"StepTimeouts:{stepKey}", $"{step}")));

        Assert.Equal($"RequestTimeouts:{key} must be longer than {times}StepTimeouts:{stepKey}.", fault);
        Assert.Empty(Faults(($"RequestTimeouts:{key}", $"{wait + 1}"), ($"StepTimeouts:{stepKey}", $"{step}")));
    }

    [Fact]
    public void AStepThatOutgrowsADefaultWait_IsRefusedToo() =>
        Assert.Equal("RequestTimeouts:ApproveSeconds must be longer than 3 times StepTimeouts:ExecutionStepSeconds.",
            Assert.Single(Faults(("StepTimeouts:ExecutionStepSeconds", "10"))));

    [Fact]
    public void SeveralFaults_AreNamedTogether_AlsoOfBothSections()
    {
        var faults = Faults(
            ("RequestTimeouts:RejectSeconds", "0"), ("RequestTimeouts:InvestigationSeconds", "0"),
            ("RequestTimeouts:ActionRequestSeconds", "5"));
        Assert.Equal(3, faults.Length);

        faults = Faults(("RequestTimeouts:RejectSeconds", "0"), ("StepTimeouts:ExecutionStepSeconds", "61"));
        Assert.Equal(2, faults.Length);
        Assert.Contains(faults, f => f.Contains("StepTimeouts:ExecutionStepSeconds must be between 1 and 60."));
        Assert.Contains("RequestTimeouts:RejectSeconds must be between 1 and 60.", faults);
    }

    // ---- the tools ----

    [Theory]
    [InlineData("investigation")]
    [InlineData("refund")]
    [InlineData("cancellation")]
    public async Task EachTool_WaitsForItsOwnSetting(string which)
    {
        var context = new CallerContext();
        using var caller = context.Begin(new CallerIdentity("test", "alice", "alice"));
        var tools = new OrderTools(null!, DispatchProxy.Create<IClientFactory, SilentBus>(), context, Options.Create(new RequestTimeoutOptions
        {
            InvestigationSeconds = which == "investigation" ? 1 : 30,
            ActionRequestSeconds = which == "investigation" ? 30 : 1,
            ApproveSeconds = 30
        }), NullLogger<OrderTools>.Instance);

        var watch = Stopwatch.StartNew();
        var error = which switch
        {
            "investigation" => (await tools.InvestigateOrderRootCauseAsync("ORD-0001")).Error,
            "refund" => (await tools.RequestOrderRefundAsync("ORD-0001")).Error,
            _ => (await tools.RequestOrderCancellationAsync("ORD-0001")).Error
        };

        Assert.Contains("timed out", error);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 10);
    }

    /// <summary>A bus on which no request is ever sent or answered.</summary>
    public class SilentBus : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod is { Name: "CreateRequestClient" }
                ? typeof(FakeRequestClient).GetMethod(nameof(FakeRequestClient.Hanging))!.MakeGenericMethod(targetMethod.GetGenericArguments()).Invoke(null, null)
                : throw new NotSupportedException();
    }
}
