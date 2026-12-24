using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Configuration;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The deadlines of an order action and how often they are checked (feature 032, FR-011, FR-028,
/// research D11), and how long an ended action keeps its personal data (feature 041, FR-010). The section is optional and every key has a default; values are read once at startup.
/// </summary>
public sealed class OrderActionLifecycleOptions
{
    public const string SectionName = "OrderAction";

    public const int MinApprovalWindowMinutes = 1;
    public const int MaxApprovalWindowMinutes = 43200;
    public const int MinExecutionTimeoutSeconds = 30;
    public const int MaxExecutionTimeoutSeconds = 3600;
    public const int MinValidationTimeoutSeconds = 15;
    public const int MaxValidationTimeoutSeconds = 600;
    public const int MinSweepIntervalSeconds = 1;
    public const int MaxSweepIntervalSeconds = 30;
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 3650;
    public const int MinCleanupIntervalSeconds = 1;
    public const int MaxCleanupIntervalSeconds = 3600;

    /// <summary>How long an action may wait for a decision. Default 1440 (24 h), valid 1 to 43200. A change applies to actions that start waiting after it.</summary>
    public int ApprovalWindowMinutes { get; set; } = 1440;

    /// <summary>How long an approved action may go without reporting back. Default 120, valid 30 to 3600.</summary>
    public int ExecutionTimeoutSeconds { get; set; } = 120;

    /// <summary>How long the validation of a request may go without reporting back. Default 30, valid 15 to 600.</summary>
    public int ValidationTimeoutSeconds { get; set; } = 30;

    /// <summary>How often deadlines are checked. Default 15, valid 1 to 30.</summary>
    public int SweepIntervalSeconds { get; set; } = 15;

    /// <summary>How long an ended action keeps the names, identities and reasons in its record. Default 30, valid 1 to 3650. A shorter time applies at the next clean-up, which cannot be undone.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>How often ended actions are looked for whose time has passed. Default 3600, valid 1 to 3600.</summary>
    public int CleanupIntervalSeconds { get; set; } = 3600;
}

/// <summary>
/// Startup validation for <see cref="OrderActionLifecycleOptions"/>: every bad key is named, and no
/// value is echoed (as <see cref="Messaging.BusRepliesOptionsValidator"/> does). Feature 043 (FR-016): a
/// limit must also be longer than the work that it limits.
/// </summary>
public sealed class OrderActionLifecycleOptionsValidator(IOptions<StepTimeoutOptions> stepOptions) : IValidateOptions<OrderActionLifecycleOptions>
{
    public ValidateOptionsResult Validate(string? name, OrderActionLifecycleOptions options)
    {
        var steps = stepOptions.ValueIfValid();
        var failures = new List<string>();
        Check(failures, nameof(OrderActionLifecycleOptions.ApprovalWindowMinutes), options.ApprovalWindowMinutes,
            OrderActionLifecycleOptions.MinApprovalWindowMinutes, OrderActionLifecycleOptions.MaxApprovalWindowMinutes);
        Check(failures, nameof(OrderActionLifecycleOptions.ExecutionTimeoutSeconds), options.ExecutionTimeoutSeconds,
            OrderActionLifecycleOptions.MinExecutionTimeoutSeconds, OrderActionLifecycleOptions.MaxExecutionTimeoutSeconds,
            StepTimeoutOptions.ExecutionSteps, nameof(steps.ExecutionStepSeconds), steps?.ExecutionStepSeconds);
        Check(failures, nameof(OrderActionLifecycleOptions.ValidationTimeoutSeconds), options.ValidationTimeoutSeconds,
            OrderActionLifecycleOptions.MinValidationTimeoutSeconds, OrderActionLifecycleOptions.MaxValidationTimeoutSeconds,
            1, nameof(steps.RequestCheckSeconds), steps?.RequestCheckSeconds);
        Check(failures, nameof(OrderActionLifecycleOptions.SweepIntervalSeconds), options.SweepIntervalSeconds,
            OrderActionLifecycleOptions.MinSweepIntervalSeconds, OrderActionLifecycleOptions.MaxSweepIntervalSeconds);
        Check(failures, nameof(OrderActionLifecycleOptions.RetentionDays), options.RetentionDays,
            OrderActionLifecycleOptions.MinRetentionDays, OrderActionLifecycleOptions.MaxRetentionDays);
        Check(failures, nameof(OrderActionLifecycleOptions.CleanupIntervalSeconds), options.CleanupIntervalSeconds,
            OrderActionLifecycleOptions.MinCleanupIntervalSeconds, OrderActionLifecycleOptions.MaxCleanupIntervalSeconds);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(
        List<string> failures, string key, int value, int min, int max, int times = 0, string stepKey = "", int? stepSeconds = null)
    {
        key = $"{OrderActionLifecycleOptions.SectionName}:{key}";
        if (value < min || value > max)
            failures.Add($"{key} must be between {min} and {max}.");
        else if (stepSeconds is { } step && StepTimeoutOptions.TooShort(key, value, times, stepKey, step) is { } failure)
            failures.Add(failure);
    }
}

public static class OrderActionLifecycleServiceExtensions
{
    /// <summary>
    /// Binds <c>OrderAction</c> and validates it at startup, so a bad value stops the host and names
    /// the key. Also registers the clock (<see cref="TimeProvider.System"/> unless a test registered
    /// its own) and the deadline policy, whose start time is read when it is first created.
    /// </summary>
    public static IServiceCollection AddOrderActionLifecycle(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidatedOptions<StepTimeoutOptions>(configuration, StepTimeoutOptions.SectionName);
        services.AddOptions<OrderActionLifecycleOptions>()
            .Bind(configuration.GetSection(OrderActionLifecycleOptions.SectionName))
            .ValidateOnStart();
        services.TryAddSingleton<IValidateOptions<OrderActionLifecycleOptions>, OrderActionLifecycleOptionsValidator>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<OrderActionDeadlines>();
        return services;
    }
}
