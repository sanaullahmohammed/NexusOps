using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Configuration;

namespace NexusOps.AgentHost.Messaging;

/// <summary>
/// How long AgentHost waits for the orchestrator, for each kind of request, the sending included (feature 043
/// FR-015). The section is optional and every key has a default; values are read once at startup.
/// </summary>
public sealed class RequestTimeoutOptions
{
    public const string SectionName = "RequestTimeouts";

    /// <summary>The agent's wait for an investigation. Default 12, valid 1 to 300. Longer than the investigation's two rounds, or the agent would give up on an answer that is about to come.</summary>
    public int InvestigationSeconds { get; set; } = 12;

    /// <summary>The agent's wait for a refund or cancellation request. Default 10, valid 1 to 300.</summary>
    public int ActionRequestSeconds { get; set; } = 10;

    /// <summary>The wait of <c>/approve</c>, which answers when the execution has ended. Default 25, valid 1 to 300.</summary>
    public int ApproveSeconds { get; set; } = 25;

    /// <summary>The wait of <c>/reject</c>, which executes nothing. Default 5, valid 1 to 60.</summary>
    public int RejectSeconds { get; set; } = 5;

    /// <summary>The wait of <c>GET /api/approvals</c>, one indexed read. Default 5, valid 1 to 60.</summary>
    public int ListSeconds { get; set; } = 5;
}

/// <summary>
/// Checks <see cref="RequestTimeoutOptions"/> at the start: the ranges, and that each wait is longer than what
/// the orchestrator may take for it (feature 043 FR-016, FR-017). Every fault is named by its keys, without a value.
/// </summary>
public sealed class RequestTimeoutOptionsValidator(IOptions<StepTimeoutOptions> stepOptions) : IValidateOptions<RequestTimeoutOptions>
{
    public ValidateOptionsResult Validate(string? name, RequestTimeoutOptions options)
    {
        var steps = stepOptions.ValueIfValid();
        List<string?> failures =
        [
            Check(nameof(options.InvestigationSeconds), options.InvestigationSeconds, 300,
                StepTimeoutOptions.InvestigationRounds, nameof(steps.InvestigationSourceSeconds), steps?.InvestigationSourceSeconds),
            Check(nameof(options.ActionRequestSeconds), options.ActionRequestSeconds, 300,
                1, nameof(steps.RequestCheckSeconds), steps?.RequestCheckSeconds),
            Check(nameof(options.ApproveSeconds), options.ApproveSeconds, 300,
                StepTimeoutOptions.ExecutionSteps, nameof(steps.ExecutionStepSeconds), steps?.ExecutionStepSeconds),
            Check(nameof(options.RejectSeconds), options.RejectSeconds, 60),
            Check(nameof(options.ListSeconds), options.ListSeconds, 60)
        ];
        failures.RemoveAll(f => f is null);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures!);
    }

    private static string? Check(string key, int value, int max, int times = 0, string stepKey = "", int? stepSeconds = null)
    {
        key = $"{RequestTimeoutOptions.SectionName}:{key}";
        if (value < 1 || value > max)
        {
            return $"{key} must be between 1 and {max}.";
        }
        return stepSeconds is { } step ? StepTimeoutOptions.TooShort(key, value, times, stepKey, step) : null;
    }
}
