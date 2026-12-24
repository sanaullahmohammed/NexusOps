using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Tools;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-001, FR-022): the <c>OrderInvestigation</c> section's defaults and ranges, and that a
/// bad value stops the host naming the key and not repeating the value.
/// </summary>
public class OrderInvestigationLifecycleOptionsValidationTests
{
    private const string Section = "OrderInvestigation";

    private static readonly OrderInvestigationLifecycleOptionsValidator Validator = new();

    private static IHost BuildHost(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

        return new HostBuilder()
            .ConfigureServices(services => services.AddOrderInvestigationLifecycle(configuration))
            .Build();
    }

    [Fact]
    public async Task AHostWithoutTheSection_StartsWithTheContractsDefaults()
    {
        using var host = BuildHost();
        await host.StartAsync();

        var options = host.Services.GetRequiredService<IOptions<OrderInvestigationLifecycleOptions>>().Value;
        Assert.Equal(60, options.TimeLimitSeconds);
        Assert.Equal(15, options.SweepIntervalSeconds);
        Assert.Equal(7, options.RetentionDays);
        Assert.Equal(3600, options.CleanupIntervalSeconds);
        await host.StopAsync();
    }

    public static TheoryData<string, int, int> Ranges => new()
    {
        { nameof(OrderInvestigationLifecycleOptions.TimeLimitSeconds), 30, 3600 },
        { nameof(OrderInvestigationLifecycleOptions.SweepIntervalSeconds), 1, 30 },
        { nameof(OrderInvestigationLifecycleOptions.RetentionDays), 1, 3650 },
        { nameof(OrderInvestigationLifecycleOptions.CleanupIntervalSeconds), 1, 3600 },
    };

    private static OrderInvestigationLifecycleOptions With(string key, int value)
    {
        var options = new OrderInvestigationLifecycleOptions();
        typeof(OrderInvestigationLifecycleOptions).GetProperty(key)!.SetValue(options, value);
        return options;
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public void EachKey_IsValidAtBothEndsOfItsRange(string key, int min, int max)
    {
        Assert.True(Validator.Validate(null, With(key, min)).Succeeded);
        Assert.True(Validator.Validate(null, With(key, max)).Succeeded);
    }

    [Theory]
    [MemberData(nameof(Ranges))]
    public async Task EachKey_OneBelowOrAboveItsRange_StopsTheHost_WithTheExactText(string key, int min, int max)
    {
        foreach (var bad in new[] { min - 1, max + 1 })
        {
            using var host = BuildHost(($"{Section}:{key}", bad.ToString()));
            var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            Assert.Equal($"{Section}:{key} must be between {min} and {max}.", Assert.Single(ex.Failures));
        }
    }

    [Fact]
    public async Task FourBadKeys_AreAllNamed()
    {
        using var host = BuildHost(
            ($"{Section}:TimeLimitSeconds", "29"), ($"{Section}:SweepIntervalSeconds", "31"),
            ($"{Section}:RetentionDays", "0"), ($"{Section}:CleanupIntervalSeconds", "3601"));

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Equal(4, ex.Failures.Count());
    }

    [Theory]
    [InlineData("TimeLimitSeconds")]
    [InlineData("SweepIntervalSeconds")]
    [InlineData("RetentionDays")]
    [InlineData("CleanupIntervalSeconds")]
    public async Task AValueThatIsNotAWholeNumber_StopsTheHost_NamingTheKey(string key)
    {
        using var host = BuildHost(($"{Section}:{key}", "soon"));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.Contains($"{Section}:{key}", ex.ToString());
    }

    [Fact]
    public void TheSmallestLimit_IsLongerThanTheAgentWaitsForAnInvestigation()
    {
        // The agent's wait is itself longer than the fan-out's two rounds of 5 s. It is private to the tool.
        var field = typeof(OrderTools).GetField("RootCauseBound", BindingFlags.NonPublic | BindingFlags.Static);
        var agentWaits = Assert.IsType<TimeSpan>(field?.GetValue(null));

        Assert.True(OrderInvestigationLifecycleOptions.MinTimeLimitSeconds > agentWaits.TotalSeconds);
    }
}
