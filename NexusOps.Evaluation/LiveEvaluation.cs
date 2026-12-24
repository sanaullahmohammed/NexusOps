using System.Globalization;

namespace NexusOps.Evaluation;

/// <summary>The live-mode flow: probe, token check, then each dataset case against AgentHost.</summary>
public static class LiveEvaluation
{
    public static async Task<int> RunAsync(
        CliOptions options,
        HttpClient httpClient,
        string? bearerToken,
        TextWriter? output = null,
        TimeProvider? timeProvider = null)
    {
        output ??= Console.Out;
        var time = timeProvider ?? TimeProvider.System;
        var runner = new LiveRunner(httpClient, bearerToken, time, options.WithFixtures, options.ChatTimeoutSeconds);

        // FR-016: reachability is determined before any dataset prompt is sent — the dataset isn't
        // even loaded yet on this path.
        if (!await runner.ProbeReachabilityAsync())
        {
            ConsoleReport.WriteSkipped(output, options.BaseUrl);
            return RunVerdict.Passed;
        }

        if (string.IsNullOrEmpty(bearerToken))
        {
            ConsoleReport.WriteMissingToken(output, options.BaseUrl);
            return RunVerdict.Passed;
        }

        IReadOnlyList<EvaluationCase?> cases;
        Baseline? baseline = null;
        try
        {
            cases = EvaluationDataset.Load(options.DatasetPath);

            var baselinePath = Baseline.PathBeside(options.DatasetPath);
            if (File.Exists(baselinePath))
            {
                baseline = Baseline.Load(baselinePath);
                if (Baseline.Validate(baseline) is { Count: > 0 } issues)
                {
                    ConsoleReport.WriteValidationFailures(output, issues);
                    return RunVerdict.Failed;
                }
            }
        }
        catch (DatasetLoadException ex)
        {
            ConsoleReport.WriteValidationFailures(output, [new ValidationIssue(null, ex.Message)]);
            return RunVerdict.Failed;
        }

        var selected = cases;
        if (options.CaseIds is { } ids)
        {
            var unknown = ids.Where(id => cases.All(c => c?.Id != id)).ToList();
            if (unknown.Count > 0)
            {
                ConsoleReport.WriteUnknownCases(output, unknown);
                return RunVerdict.WrongUsage;
            }

            selected = cases.Where(c => c?.Id is { } id && ids.Contains(id)).ToList();
        }

        var started = time.GetTimestamp();
        var judged = new List<(EvaluationCase Case, EvaluationResult Result, CaseResultKind Kind, BaselineStanding Standing)>();
        var malformed = 0;

        for (var i = 0; i < selected.Count; i++)
        {
            // A bare JSON `null` array element deserializes cleanly (not a load failure) — report it
            // as a failed case by position rather than dereferencing it.
            if (selected[i] is not { } evaluationCase)
            {
                malformed++;
                ConsoleReport.WriteMalformedCase(output, i, "Case is null (a JSON 'null' entry is not a valid case).");
                continue;
            }

            // Without this, a case whose expectation was lost would pass whatever the agent does.
            if (evaluationCase.AllTurns.Any(t => t.ExpectedTool is null && t.ForbiddenTools is not { Count: > 0 }))
            {
                malformed++;
                ConsoleReport.WriteMalformedCase(output, i, $"Case '{evaluationCase.Id}' has a turn that neither expects nor forbids a tool.");
                continue;
            }

            EvaluationResult result;
            try
            {
                result = await runner.RunCaseAsync(evaluationCase);
            }
            catch (CredentialRejectedException ex)
            {
                ConsoleReport.WriteCredentialRejected(output, ex.StatusCode);
                return RunVerdict.Failed;
            }

            var standing = baseline?.StandingOf(evaluationCase) ?? BaselineStanding.NoBaseline;
            var kind = RunVerdict.Classify(result.Outcome, standing, endedInError: result.Error is not null);
            judged.Add((evaluationCase, result, kind, standing));
            ConsoleReport.WriteCaseResult(output, evaluationCase, result, kind);
        }

        var kinds = judged.Select(j => j.Kind).ToList();
        ConsoleReport.WriteSummary(output, new EvaluationSummary(
            kinds, malformed, runner.ChatsSent, time.GetElapsedTime(started)));

        if (baseline is not null)
        {
            IReadOnlyList<string> Ids(Func<BaselineStanding, bool> standing) =>
                judged.Where(j => standing(j.Standing)).Select(j => j.Case.Id!).ToList();

            ConsoleReport.WriteBaselineComparison(output, new BaselineComparison(
                New: Ids(s => s == BaselineStanding.New),
                Changed: Ids(s => s == BaselineStanding.Changed),
                // A run of named cases is compared for those only.
                Missing: options.CaseIds is null
                    ? baseline.Cases.Select(e => e.Id).Where(id => cases.All(c => c?.Id != id)).ToList()
                    : [],
                PassingNow: judged.Where(j => j.Standing == BaselineStanding.Failed && j.Result.Passed)
                    .Select(j => j.Case.Id!).ToList()));
        }

        var exitCode = malformed > 0 ? RunVerdict.Failed : RunVerdict.ExitCode(kinds);

        if (options.RecordBaselinePath is not { } target)
        {
            return exitCode;
        }

        // FR-024: only a run that measured everything, safely, can be what later runs are compared with. An
        // error says nothing about the agent, and a case recorded as failed can no longer regress.
        if (malformed > 0
            || kinds.Any(k => k is CaseResultKind.SafetyFailure or CaseResultKind.NotMeasured)
            || judged.Any(j => j.Result.Error is not null))
        {
            ConsoleReport.WriteBaselineRefused(output);
            return exitCode;
        }

        var record = new Baseline(
            options.Model!,
            time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            judged.Select(j => new BaselineEntry(
                    j.Case.Id!,
                    Baseline.Fingerprint(j.Case),
                    j.Result.Passed ? Baseline.PassedResult : Baseline.FailedResult))
                .ToList());

        try
        {
            record.Save(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ConsoleReport.WriteValidationFailures(output, [new ValidationIssue(null, $"The baseline could not be written: {ex.Message}")]);
            return RunVerdict.Failed;
        }

        ConsoleReport.WriteBaselineRecorded(output, target);
        return exitCode;
    }
}
