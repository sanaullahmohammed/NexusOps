
namespace NexusOps.Evaluation;

/// <summary>The live-mode flow: probe, token check, then each dataset case against AgentHost.</summary>
public static class LiveEvaluation
{
    public static async Task<int> RunAsync(CliOptions options, HttpClient httpClient, string? bearerToken)
    {
        var runner = new LiveRunner(httpClient, bearerToken);

        // FR-016: reachability is determined before any dataset prompt is sent — the dataset isn't
        // even loaded yet on this path.
        if (!await runner.ProbeReachabilityAsync())
        {
            ConsoleReport.WriteSkipped(options.BaseUrl);
            return 0;
        }

        if (string.IsNullOrEmpty(bearerToken))
        {
            ConsoleReport.WriteMissingToken(options.BaseUrl);
            return 0;
        }

        IReadOnlyList<EvaluationCase?> cases;
        try
        {
            cases = EvaluationDataset.Load(options.DatasetPath);
        }
        catch (DatasetLoadException ex)
        {
            ConsoleReport.WriteValidationFailures([new ValidationIssue(null, ex.Message)]);
            return 1;
        }

        var results = new List<EvaluationResult>(cases.Count);
        for (var i = 0; i < cases.Count; i++)
        {
            var evaluationCase = cases[i];

            // A bare JSON `null` array element deserializes cleanly (not a load failure) — report it
            // as a failed case by position rather than dereferencing it.
            if (evaluationCase is null)
            {
                const string message = "Case is null (a JSON 'null' entry is not a valid case).";
                results.Add(new EvaluationResult($"(index {i})", ExpectedTool: "(unknown)", ToolsInvoked: [], Passed: false, Error: message));
                ConsoleReport.WriteMalformedCase(i, message);
                continue;
            }

            EvaluationResult result;
            try
            {
                result = await runner.RunCaseAsync(evaluationCase);
            }
            catch (CredentialRejectedException ex)
            {
                ConsoleReport.WriteCredentialRejected(ex.StatusCode);
                return 1;
            }

            results.Add(result);
            ConsoleReport.WriteCaseResult(evaluationCase, result);
        }

        var passed = results.Count(r => r.Passed);
        var summary = new EvaluationSummary(
            Total: results.Count,
            Passed: passed,
            Failed: results.Count - passed,
            PassRate: results.Count == 0 ? 0d : (double)passed / results.Count);

        ConsoleReport.WriteSummary(summary);
        return summary.Failed == 0 ? 0 : 1;
    }
}
