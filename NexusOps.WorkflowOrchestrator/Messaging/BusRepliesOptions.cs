using Microsoft.Extensions.Options;

namespace NexusOps.WorkflowOrchestrator.Messaging;

/// <summary>
/// Settings for the replies the sagas send (feature 028 FR-003, research D8). The section is
/// optional and every key has a default; values are read once at startup.
/// </summary>
public sealed class BusRepliesOptions
{
    public const string SectionName = "BusReplies";

    /// <summary>Smallest valid <see cref="SendTimeoutSeconds"/>.</summary>
    public const int MinSendTimeoutSeconds = 1;

    /// <summary>Largest valid <see cref="SendTimeoutSeconds"/>.</summary>
    public const int MaxSendTimeoutSeconds = 60;

    /// <summary>
    /// The longest a saga waits to hand one reply to the bus, in seconds. A reply to an address
    /// the orchestrator may not use never completes (the send retries until its token is
    /// cancelled), so it is dropped, logged, and the saga carries on. Default 5, valid 1-60.
    /// </summary>
    public int SendTimeoutSeconds { get; set; } = 5;
}

/// <summary>
/// Startup validation for <see cref="BusRepliesOptions"/>: an invalid setting is named by its
/// configuration key and echoes no value, as <c>ChatGuardrailOptionsValidator</c> does.
/// </summary>
public sealed class BusRepliesOptionsValidator : IValidateOptions<BusRepliesOptions>
{
    public ValidateOptionsResult Validate(string? name, BusRepliesOptions options) =>
        options.SendTimeoutSeconds is >= BusRepliesOptions.MinSendTimeoutSeconds and <= BusRepliesOptions.MaxSendTimeoutSeconds
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{BusRepliesOptions.SectionName}:{nameof(BusRepliesOptions.SendTimeoutSeconds)} must be between " +
                $"{BusRepliesOptions.MinSendTimeoutSeconds} and {BusRepliesOptions.MaxSendTimeoutSeconds}.");
}

public static class BusRepliesServiceExtensions
{
    /// <summary>
    /// Binds <c>BusReplies</c> and validates it at startup, so an invalid
    /// <c>SendTimeoutSeconds</c> stops the host and names the key.
    /// </summary>
    public static IServiceCollection AddBusReplies(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BusRepliesOptions>()
            .Bind(configuration.GetSection(BusRepliesOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<BusRepliesOptions>, BusRepliesOptionsValidator>();
        return services;
    }
}
