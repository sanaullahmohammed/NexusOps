using Azure.AI.OpenAI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;
using OpenAI.Chat;
using System.ClientModel;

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

        services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<AzureAIOptions>>().Value;

            return new AzureOpenAIClient(
                new Uri(opts.Endpoint),
                new ApiKeyCredential(opts.ApiKey));
        });

        services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<AzureAIOptions>>().Value;
            var azureOpenAiClient = sp.GetRequiredService<AzureOpenAIClient>();
            var tools = sp.GetRequiredService<IList<AITool>>();

            ChatClient chatClient = azureOpenAiClient.GetChatClient(opts.DeploymentName);

            AIAgent agent = chatClient.AsAIAgent(
                name: opts.AgentName,
                instructions: opts.AgentInstructions,
                tools: tools);

            return agent;
        });

        services.TryAddSingleton<ICallerContext, CallerContext>();
        services.AddSingleton<IAgentService, AgentService>();

        return services;
    }
}