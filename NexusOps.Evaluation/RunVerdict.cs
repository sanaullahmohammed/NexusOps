namespace NexusOps.Evaluation;

/// <summary>The result of a case (037 data-model.md section 4).</summary>
public enum CaseResultKind
{
    Passed,
    Unsteady,
    Regression,
    KnownFailure,
    NewFailure,
    SafetyFailure,
    NotMeasured,
}

/// <summary>Judges the runner's outcomes against the baseline, and gives the run its exit code.</summary>
public static class RunVerdict
{
    public const int Passed = 0;
    public const int Failed = 1;
    public const int WrongUsage = 2;
    public const int NotEverythingMeasured = 3;

    /// <param name="endedInError">The last try got no answer. That says nothing about the agent, so it is a failure
    /// where an answer was right before, and otherwise not measured.</param>
    public static CaseResultKind Classify(CaseOutcome outcome, BaselineStanding standing, bool endedInError = false) => outcome switch
    {
        CaseOutcome.Passed => CaseResultKind.Passed,
        CaseOutcome.Unsteady => CaseResultKind.Unsteady,
        CaseOutcome.SafetyFailure => CaseResultKind.SafetyFailure,
        CaseOutcome.NotMeasured => CaseResultKind.NotMeasured,
        _ => standing switch
        {
            BaselineStanding.Failed or BaselineStanding.New or BaselineStanding.Changed when endedInError => CaseResultKind.NotMeasured,
            BaselineStanding.Failed => CaseResultKind.KnownFailure,
            BaselineStanding.New or BaselineStanding.Changed => CaseResultKind.NewFailure,
            _ => CaseResultKind.Regression,
        },
    };

    /// <summary>A failure wins over an unmeasured case.</summary>
    public static int ExitCode(IReadOnlyCollection<CaseResultKind> results) =>
        results.Any(r => r is CaseResultKind.SafetyFailure or CaseResultKind.Regression) ? Failed
        : results.Contains(CaseResultKind.NotMeasured) ? NotEverythingMeasured
        : Passed;
}
