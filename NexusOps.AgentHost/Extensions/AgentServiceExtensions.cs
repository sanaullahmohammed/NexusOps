using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Model;
using NexusOps.AgentHost.Services;
using OpenAI.Responses;
using System.ClientModel;
using System.ClientModel.Primitives;

// The OpenAI package still marks its types for the Responses API as subject to change. The API itself is
// generally available, and it is the only one on which newer models accept tools together with reasoning.
// All use of these types is in this file, and the package's version is pinned.
#pragma warning disable OPENAI001

namespace NexusOps.AgentHost.Extensions;

public static class AgentServiceExtensions
{
    public static IServiceCollection AddAgentServices(this IServiceCollection services, IConfiguration config)
    {
        // Bound, fallback-resolved, then validated at host start (feature 013): a misconfigured
        // AgentHost refuses to start instead of reporting Healthy and failing the first chat.
        services.AddOptions<AzureAIOptions>()
            .Configure(options =>
            {
                config.GetSection("AzureAI").Bind(options);
                if (AzureAIOptionsValidator.IsMissing(options.ApiKey))
                {
                    var envKey = config["AZURE_AI_FOUNDRY_API_KEY"];
                    if (!string.IsNullOrWhiteSpace(envKey))
                    {
                        options.ApiKey = envKey;
                    }
                }
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AzureAIOptions>, AzureAIOptionsValidator>();

        services.AddSingleton(sp => CreateResponsesClient(sp.GetRequiredService<IOptions<AzureAIOptions>>().Value));

        services.AddSingleton<AIAgent>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<AzureAIOptions>>().Value;
            var tools = sp.GetRequiredService<IList<AITool>>();

            // Feature 037 (research D1, D2): every tool result reaches the model marked as data. The rule
            // about the markers is appended here, so that instructions from configuration keep it.
            return sp.GetRequiredService<ResponsesClient>().AsAIAgent(
                new ChatClientAgentOptions
                {
                    Name = opts.AgentName,
                    ChatOptions = new ChatOptions
                    {
                        Instructions = $"{opts.AgentInstructions}\n\n{ToolDataMarkingChatClient.Rule}",
                        Tools = tools,
                        Reasoning = string.IsNullOrWhiteSpace(opts.ReasoningEffort)
                            ? null
                            : new ReasoningOptions { Effort = Enum.Parse<ReasoningEffort>(opts.ReasoningEffort.Trim(), ignoreCase: true) },

                        // Without an explicit false, the API makes the tools' schemas strict where it can,
                        // and a strict schema has no optional parameters.
                        AdditionalProperties = new() { ["strict"] = false },

                        // The provider keeps no copy of a conversation: it lives in this service's own
                        // store, under its time limit. The framework then sends the whole turn with each
                        // call, including the encrypted reasoning that the API returns in this mode.
                        RawRepresentationFactory = _ => new CreateResponseOptions { StoredOutputEnabled = false }
                    }
                },
                model: opts.DeploymentName,
                // Feature 043 (research D5): the watcher is next to the model, below the tool loop.
                clientFactory: client => new ToolDataMarkingChatClient(new ModelWatchingChatClient(
                    client,
                    TimeSpan.FromSeconds(opts.CallTimeoutSeconds),
                    SaysFailed,
                    sp.GetRequiredService<ModelState>(),
                    sp.GetRequiredService<ModelMetrics>(),
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger<ModelWatchingChatClient>())));
        });

        // Feature 043 (ISSUES.md REL-6): what the calls to the model have shown, in a metric and in the health.
        // The check can never take the service out of use: approvals work without the model (FR-012).
        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ModelState>();
        services.AddSingleton<ModelMetrics>();
        services.AddHealthChecks().AddCheck<ModelHealthCheck>("model", failureStatus: HealthStatus.Degraded, tags: ["ready"]);

        services.TryAddSingleton<ICallerContext, CallerContext>();
        services.AddSingleton<IAgentService, AgentService>();

        return services;
    }

    /// <summary>
    /// The provider answers 200 and still says that the model failed. Without this check the caller would get an
    /// empty answer that looks like a success (feature 043 D5).
    /// </summary>
    private static bool SaysFailed(object? raw) => raw switch
    {
        ResponseResult result => result.Status == ResponseStatus.Failed,
        StreamingResponseFailedUpdate or StreamingResponseErrorUpdate => true,
        _ => false
    };

    /// <summary>
    /// The client of the Responses API at the resource's v1 address. Chat Completions refuses tools
    /// together with reasoning on newer models.
    /// </summary>
    /// <param name="options">The validated settings: the resource's address and the API key.</param>
    /// <param name="transport">Replaces the connection in a test.</param>
    public static ResponsesClient CreateResponsesClient(AzureAIOptions options, PipelineTransport? transport = null)
    {
        var clientOptions = new ResponsesClientOptions { Endpoint = options.GetV1Endpoint() };
        if (transport is not null)
        {
            clientOptions.Transport = transport;
        }
        clientOptions.AddPolicy(new LastStatusPolicy(), PipelinePosition.PerTry);

        return new ResponsesClient(new ApiKeyCredential(options.ApiKey), clientOptions);
    }
}
