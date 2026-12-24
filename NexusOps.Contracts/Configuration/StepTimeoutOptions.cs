using System.ComponentModel.DataAnnotations;

namespace NexusOps.Contracts.Configuration;

/// <summary>
/// How long the orchestrator waits for one step at another service (feature 043 FR-015, FR-017). AgentHost and
/// the orchestrator read the same section, and each checks at its start that its own longer waits fit to it.
/// The section is optional, and values are read once at startup.
/// </summary>
public sealed class StepTimeoutOptions
{
    public const string SectionName = "StepTimeouts";

    private const int Min = 1;
    private const int Max = 60;

    /// <summary>An investigation asks for the order first, and then for the stock and the products at the same time.</summary>
    public const int InvestigationRounds = 2;

    /// <summary>The most steps one execution takes, one after the other: the order, the stock, and a reversal.</summary>
    public const int ExecutionSteps = 3;

    /// <summary>How long one source of an investigation is awaited. Default 5, valid 1 to 60.</summary>
    [Range(Min, Max, ErrorMessage = $"{SectionName}:{nameof(InvestigationSourceSeconds)} must be between {{1}} and {{2}}.")]
    public int InvestigationSourceSeconds { get; set; } = 5;

    /// <summary>How long the check of a refund or cancellation request is awaited. Default 5, valid 1 to 60.</summary>
    [Range(Min, Max, ErrorMessage = $"{SectionName}:{nameof(RequestCheckSeconds)} must be between {{1}} and {{2}}.")]
    public int RequestCheckSeconds { get; set; } = 5;

    /// <summary>How long one step of an execution is awaited. Default 5, valid 1 to 60.</summary>
    [Range(Min, Max, ErrorMessage = $"{SectionName}:{nameof(ExecutionStepSeconds)} must be between {{1}} and {{2}}.")]
    public int ExecutionStepSeconds { get; set; } = 5;

    /// <summary>
    /// Says what is wrong if <paramref name="value"/> of <paramref name="key"/> does not exceed
    /// <paramref name="times"/> steps of <paramref name="stepSeconds"/>. It names both keys and no value.
    /// </summary>
    public static string? TooShort(string key, int value, int times, string stepKey, int stepSeconds) =>
        value > times * stepSeconds
            ? null
            : $"{key} must be longer than {(times == 1 ? "" : $"{times} times ")}{SectionName}:{stepKey}.";
}
