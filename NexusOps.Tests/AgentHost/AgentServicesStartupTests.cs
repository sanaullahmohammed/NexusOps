using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 013 FR-001/FR-011: options-level tests alone would pass even without ValidateOnStart
/// (they read <c>.Value</c>), so these start a real host built with AddAgentServices.
/// </summary>
public class AgentServicesStartupTests
{
    [Fact]
    public async Task AHostWithNoAzureAISettings_RefusesToStart()
    {
        using var host = AzureAITestHost.Build();

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        var text = string.Join(" ", ex.Failures);
        Assert.Contains("AzureAI:Endpoint", text);
        Assert.Contains("AzureAI:DeploymentName", text);
        Assert.Contains("AzureAI:ApiKey", text);
    }

    [Fact]
    public async Task AHostWithTrackedPlaceholders_RefusesToStart()
    {
        using var host = AzureAITestHost.Build(
            ("AzureAI:Endpoint", "<your-endpoint>"),
            ("AzureAI:DeploymentName", "<your-deployment>"),
            ("AzureAI:ApiKey", "<your-api-key>"));

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Equal(3, ex.Failures.Count());
    }

    [Fact]
    public async Task AHostWithValidSettings_StartsAndStops()
    {
        using var host = AzureAITestHost.Build(AzureAITestHost.Valid());

        await host.StartAsync();
        await host.StopAsync();
    }
}
