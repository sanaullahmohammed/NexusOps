using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusOps.AgentHost.Extensions;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Hermetic host builder for the AzureAI validation tests. Configuration comes ONLY from the
/// in-memory values passed in — no environment variables, user secrets, or appsettings — because
/// a developer machine may have AZURE_AI_FOUNDRY_API_KEY set, which would silently satisfy the
/// "missing ApiKey" cases through the fallback.
/// </summary>
internal static class AzureAITestHost
{
    public static IHost Build(params (string Key, string? Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)));
        builder.Services.AddLogging();
        builder.Services.AddAgentServices(builder.Configuration);
        return builder.Build();
    }

    public static (string, string?)[] Valid() =>
    [
        ("AzureAI:Endpoint", "https://example.test/"),
        ("AzureAI:DeploymentName", "test-deployment"),
        ("AzureAI:ApiKey", "test-key-not-real"),
    ];
}
