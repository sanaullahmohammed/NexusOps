using NexusOps.Contracts.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Messaging;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032 (FR-011, FR-028): the <c>OrderAction</c> section's defaults and ranges, and that a bad
/// value stops the host naming the key and not repeating the value. Feature 041 (FR-022) adds the
/// retention time and the clean-up's interval.
/// </summary>
public class OrderActionLifecycleOptionsValidationTests
{
    private const string Section = "OrderAction";

    private static readonly OrderActionLifecycleOptionsValidator Validator = new(Options.Create(new StepTimeoutOptions()));

    private static IHost BuildHost(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

        return new HostBuilder()
            .ConfigureServices(services => services.AddOrderActionLifecycle(configuration))
            .Build();
    }

    [Fact]
    public void TheDefaults_AreTheContractsAndValid()
    {
        var options = new OrderActionLifecycleOptions();

        Assert.Equal(1440, options.ApprovalWindowMinutes);
        Assert.Equal(120, options.ExecutionTimeoutSeconds);
        Assert.Equal(30, options.ValidationTimeoutSeconds);
        Assert.Equal(15, options.SweepIntervalSeconds);
        Assert.Equal(30, options.RetentionDays);
        Assert.Equal(3600, options.CleanupIntervalSeconds);
        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public async Task AHostWithoutTheSection_StartsWithTheDefaults()
    {
        using var host = BuildHost();
        await host.StartAsync();

        var options = host.Services.GetRequiredService<IOptions<OrderActionLifecycleOptions>>().Value;
        Assert.Equal(1440, options.ApprovalWindowMinutes);
        Assert.Equal(120, options.ExecutionTimeoutSeconds);
        Assert.Equal(30, options.ValidationTimeoutSeconds);
        Assert.Equal(15, options.SweepIntervalSeconds);
        Assert.Equal(30, options.RetentionDays);
        Assert.Equal(3600, options.CleanupIntervalSeconds);
        await host.StopAsync();
    }

    public static TheoryData<string, int, int> Ranges => new()
    {
        { nameof(OrderActionLifecycleOptions.ApprovalWindowMinutes), 1, 43200 },
        { nameof(OrderActionLifecycleOptions.ExecutionTimeoutSeconds), 30, 3600 },
        { nameof(OrderActionLifecycleOptions.ValidationTimeoutSeconds), 15, 600 },
        { nameof(OrderActionLifecycleOptions.SweepIntervalSeconds), 1, 30 },
        { nameof(OrderActionLifecycleOptions.RetentionDays), 1, 3650 },
        { nameof(OrderActionLifecycleOptions.CleanupIntervalSeconds), 1, 3600 },
    };

    private static OrderActionLifecycleOptions With(string key, int value)
    {
        var options = new OrderActionLifecycleOptions();
        typeof(OrderActionLifecycleOptions).GetProperty(key)!.SetValue(options, value);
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
            var result = Validator.Validate(null, With(key, bad));
            var failure = Assert.Single(result.Failures!);
            Assert.Equal($"{Section}:{key} must be between {min} and {max}.", failure);

            using var host = BuildHost(($"{Section}:{key}", bad.ToString()));
            var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            Assert.Equal(failure, Assert.Single(ex.Failures));
        }
    }

    [Fact]
    public void SixBadKeys_GiveSixFailures()
    {
        var result = Validator.Validate(null, new OrderActionLifecycleOptions
        {
            ApprovalWindowMinutes = 0,
            ExecutionTimeoutSeconds = 1,
            ValidationTimeoutSeconds = 9999,
            SweepIntervalSeconds = 31,
            RetentionDays = 0,
            CleanupIntervalSeconds = 3601
        });

        Assert.Equal(6, result.Failures!.Count());
        Assert.Contains("OrderAction:SweepIntervalSeconds must be between 1 and 30.", result.Failures!);
    }

    [Theory]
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
    public void TheSmallestExecutionLimit_IsAboveWhatApproveWaits()
    {
        Assert.True(OrderActionLifecycleOptions.MinExecutionTimeoutSeconds > new RequestTimeoutOptions().ApproveSeconds);
    }

    [Fact]
    public void TheDefaultExecutionLimit_IsAboveTheLongestExecution()
    {
        // Every attempt of the consume may ask every leg once, and the retries wait between attempts.
        var attempts = WorkflowOrchestratorBus.RetryIntervals.Count + 1;
        var longest = attempts * StepTimeoutOptions.ExecutionSteps * new StepTimeoutOptions().ExecutionStepSeconds
            + WorkflowOrchestratorBus.RetryIntervals.Sum(i => i.TotalSeconds);

        Assert.Equal(75.85, longest, 2);
        Assert.True(new OrderActionLifecycleOptions().ExecutionTimeoutSeconds > longest);
    }
}
