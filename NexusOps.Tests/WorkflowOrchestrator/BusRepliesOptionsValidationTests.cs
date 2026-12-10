using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.WorkflowOrchestrator.Messaging;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 028 (FR-003, research D8): <c>BusReplies:SendTimeoutSeconds</c> defaults to 5, accepts
/// 1-60, and an invalid value stops the host at startup, naming the key.
/// </summary>
public class BusRepliesOptionsValidationTests
{
    private const string Key = "BusReplies:SendTimeoutSeconds";

    private static readonly BusRepliesOptionsValidator Validator = new();

    private static IHost BuildHost(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

        return new HostBuilder()
            .ConfigureServices(services => services.AddBusReplies(configuration))
            .Build();
    }

    [Fact]
    public void TheDefault_IsFiveSeconds_AndValid()
    {
        var options = new BusRepliesOptions();

        Assert.Equal(5, options.SendTimeoutSeconds);
        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(60)]
    public void ValuesFromOneToSixty_AreValid(int seconds) =>
        Assert.True(Validator.Validate(null, new BusRepliesOptions { SendTimeoutSeconds = seconds }).Succeeded);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(61)]
    public void ValuesOutsideOneToSixty_AreNamed(int seconds)
    {
        var result = Validator.Validate(null, new BusRepliesOptions { SendTimeoutSeconds = seconds });

        Assert.True(result.Failed);
        var failure = Assert.Single(result.Failures!);
        Assert.Contains(Key, failure);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("61")]
    public async Task AHostWithAnOutOfRangeValue_RefusesToStart_NamingTheKey(string value)
    {
        using var host = BuildHost((Key, value));

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(Key, string.Join(" ", ex.Failures));
    }

    [Fact]
    public async Task AHostWithANonIntegerValue_RefusesToStart_NamingTheKey()
    {
        using var host = BuildHost((Key, "soon"));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.Contains(Key, ex.ToString());
    }

    [Fact]
    public async Task AHostWithNoSetting_StartsWithTheDefault()
    {
        using var host = BuildHost();

        await host.StartAsync();

        Assert.Equal(5, host.Services.GetRequiredService<IOptions<BusRepliesOptions>>().Value.SendTimeoutSeconds);
        await host.StopAsync();
    }

    [Fact]
    public async Task AHostWithAValidSetting_UsesIt()
    {
        using var host = BuildHost((Key, "12"));

        await host.StartAsync();

        Assert.Equal(12, host.Services.GetRequiredService<IOptions<BusRepliesOptions>>().Value.SendTimeoutSeconds);
        await host.StopAsync();
    }
}
