using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Configuration;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// How long an investigation may stay open, how long an ended one is kept, and how often both are checked
/// (feature 041, FR-001, FR-009, FR-022). The section is optional and every key has a default; values are
/// read once at startup.
/// </summary>
public sealed class OrderInvestigationLifecycleOptions
{
    public const string SectionName = "OrderInvestigation";

    public const int MinTimeLimitSeconds = 30;
    public const int MaxTimeLimitSeconds = 3600;
    public const int MinSweepIntervalSeconds = 1;
    public const int MaxSweepIntervalSeconds = 30;
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 3650;
    public const int MinCleanupIntervalSeconds = 1;
    public const int MaxCleanupIntervalSeconds = 3600;

    /// <summary>How long an investigation may stay open. Default 60, valid 30 to 3600.</summary>
    public int TimeLimitSeconds { get; set; } = 60;

    /// <summary>How often the limit is checked. Default 15, valid 1 to 30.</summary>
    public int SweepIntervalSeconds { get; set; } = 15;

    /// <summary>How long an ended investigation is kept before it is deleted. Default 7, valid 1 to 3650. A shorter time applies at the next clean-up, which cannot be undone.</summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>How often ended investigations are looked for whose time has passed. Default 3600, valid 1 to 3600.</summary>
    public int CleanupIntervalSeconds { get; set; } = 3600;
}

/// <summary>
/// Startup validation for <see cref="OrderInvestigationLifecycleOptions"/>: every bad key is named, and no
/// value is echoed. Feature 043 (FR-016): the limit must also be longer than an investigation can take.
/// </summary>
public sealed class OrderInvestigationLifecycleOptionsValidator(IOptions<StepTimeoutOptions> stepOptions) : IValidateOptions<OrderInvestigationLifecycleOptions>
{
    public ValidateOptionsResult Validate(string? name, OrderInvestigationLifecycleOptions options)
    {
        var steps = stepOptions.ValueIfValid();
        var failures = new List<string>();
        Check(failures, nameof(OrderInvestigationLifecycleOptions.TimeLimitSeconds), options.TimeLimitSeconds,
            OrderInvestigationLifecycleOptions.MinTimeLimitSeconds, OrderInvestigationLifecycleOptions.MaxTimeLimitSeconds,
            nameof(steps.InvestigationSourceSeconds), steps?.InvestigationSourceSeconds);
        Check(failures, nameof(OrderInvestigationLifecycleOptions.SweepIntervalSeconds), options.SweepIntervalSeconds,
            OrderInvestigationLifecycleOptions.MinSweepIntervalSeconds, OrderInvestigationLifecycleOptions.MaxSweepIntervalSeconds);
        Check(failures, nameof(OrderInvestigationLifecycleOptions.RetentionDays), options.RetentionDays,
            OrderInvestigationLifecycleOptions.MinRetentionDays, OrderInvestigationLifecycleOptions.MaxRetentionDays);
        Check(failures, nameof(OrderInvestigationLifecycleOptions.CleanupIntervalSeconds), options.CleanupIntervalSeconds,
            OrderInvestigationLifecycleOptions.MinCleanupIntervalSeconds, OrderInvestigationLifecycleOptions.MaxCleanupIntervalSeconds);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(
        List<string> failures, string key, int value, int min, int max, string stepKey = "", int? stepSeconds = null)
    {
        key = $"{OrderInvestigationLifecycleOptions.SectionName}:{key}";
        if (value < min || value > max)
            failures.Add($"{key} must be between {min} and {max}.");
        else if (stepSeconds is { } step
            && StepTimeoutOptions.TooShort(key, value, StepTimeoutOptions.InvestigationRounds, stepKey, step) is { } failure)
            failures.Add(failure);
    }
}

public static class OrderInvestigationLifecycleServiceExtensions
{
    /// <summary>
    /// Binds <c>OrderInvestigation</c> and validates it at startup, so a bad value stops the host and names
    /// the key. Also registers the clock (<see cref="TimeProvider.System"/> unless a test registered its
    /// own) and the time limit, whose start time is read when it is first created.
    /// </summary>
    public static IServiceCollection AddOrderInvestigationLifecycle(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidatedOptions<StepTimeoutOptions>(configuration, StepTimeoutOptions.SectionName);
        services.AddOptions<OrderInvestigationLifecycleOptions>()
            .Bind(configuration.GetSection(OrderInvestigationLifecycleOptions.SectionName))
            .ValidateOnStart();
        services.TryAddSingleton<IValidateOptions<OrderInvestigationLifecycleOptions>, OrderInvestigationLifecycleOptionsValidator>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<OrderInvestigationLimit>();
        return services;
    }
}
