using System.Globalization;

namespace NexusOps.Evaluation;

/// <summary>The counts of a full live run.</summary>
public sealed record EvaluationSummary(IReadOnlyList<CaseResultKind> Results, int Malformed, int ChatsSent, TimeSpan TotalTime);

/// <summary>The cases that differ from the baseline.</summary>
public sealed record BaselineComparison(
    IReadOnlyList<string> New, IReadOnlyList<string> Changed, IReadOnlyList<string> Missing, IReadOnlyList<string> PassingNow);

/// <summary>All console output for both modes, kept in one place so the two report shapes
/// (validation defects vs. live pass/fail) stay visually consistent.</summary>
public static class ConsoleReport
{
    public static void WriteValidationSuccess(TextWriter output, int caseCount, int chatCount) =>
        output.WriteLine($"Dataset valid: {caseCount} case(s) with {chatCount} chat(s) validated. No network access or credentials were used.");

    public static void WriteBaselineValid(TextWriter output, Baseline baseline) =>
        output.WriteLine($"Baseline valid: model '{baseline.Model}', {baseline.Date}, {baseline.Cases.Count} case(s).");

    public static void WriteValidationFailures(TextWriter output, IReadOnlyList<ValidationIssue> issues)
    {
        output.WriteLine($"Dataset validation FAILED: {issues.Count} issue(s) found.");
        foreach (var issue in issues)
        {
            var label = issue.CaseId is null ? "[dataset]" : $"[{issue.CaseId}]";
            output.WriteLine($"  {label} {issue.Message}");
        }
    }

    public static void WriteSkipped(TextWriter output, string baseUrl)
    {
        output.WriteLine("SKIPPED: live evaluation was not run.");
        output.WriteLine($"Could not reach an AgentHost at {baseUrl} (GET /health did not succeed within 3s).");
        output.WriteLine();
        output.WriteLine("Live evaluation requires a running AgentHost with Azure AI credentials configured. To run it locally:");
        output.WriteLine("  1. Set all three Azure AI settings (AgentHost refuses to start without them):");
        output.WriteLine("       dotnet user-secrets set \"AzureAI:Endpoint\"       \"<your-endpoint>\"   --project NexusOps.AgentHost");
        output.WriteLine("       dotnet user-secrets set \"AzureAI:DeploymentName\" \"<your-deployment>\" --project NexusOps.AgentHost");
        output.WriteLine("       dotnet user-secrets set \"AzureAI:ApiKey\"         \"<your-api-key>\"    --project NexusOps.AgentHost");
        output.WriteLine("     (or the env vars AzureAI__Endpoint, AzureAI__DeploymentName, AzureAI__ApiKey)");
        output.WriteLine("  2. dotnet run --project NexusOps.AppHost   (or: dotnet run --project NexusOps.AgentHost)");
        output.WriteLine("     For the cases that need fixtures, set EvaluationFixtures__Enabled=true there and add --with-fixtures below.");
        output.WriteLine("  3. Create a chat token and export it (see the steps printed when AgentHost is up but no token is set):");
        output.WriteLine("       dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name eval --role NexusOps.Chat --valid-for 1d -o token");
        output.WriteLine("       export AGENTHOST_BEARER_TOKEN=<token>");
        output.WriteLine("  4. dotnet run --project NexusOps.Evaluation -- --base-url <agent-host-url>");
        output.WriteLine();
        output.WriteLine("This is not a failure — no dataset prompts were sent.");
    }

    public static void WriteMissingToken(TextWriter output, string baseUrl)
    {
        output.WriteLine("SKIPPED: live evaluation needs a bearer token.");
        output.WriteLine($"AgentHost at {baseUrl} is reachable, but AGENTHOST_BEARER_TOKEN is not set (or is blank).");
        output.WriteLine();
        output.WriteLine("  1. dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host --name eval --role NexusOps.Chat --valid-for 1d -o token");
        output.WriteLine("  2. export AGENTHOST_BEARER_TOKEN=<token>");
        output.WriteLine();
        output.WriteLine("This is not a failure — no dataset prompts were sent.");
    }

    public static void WriteCredentialRejected(TextWriter output, System.Net.HttpStatusCode status) =>
        output.WriteLine(status == System.Net.HttpStatusCode.Forbidden
            ? "FAILED: AgentHost answered 403 — the bearer token lacks the NexusOps.Chat role. The run was stopped."
            : "FAILED: AgentHost answered 401 — the bearer token was not accepted. The run was stopped.");

    public static void WriteUnknownCases(TextWriter output, IReadOnlyList<string> ids) =>
        output.WriteLine($"Usage error: no case has the ID {string.Join(", ", ids.Select(id => $"'{id}'"))}. Nothing was sent.");

    /// <summary>A dataset case that could not even be read (e.g. a null JSON array element) —
    /// reported as a failure by position, since there is no prompt or case id to show.</summary>
    public static void WriteMalformedCase(TextWriter output, int index, string message) =>
        output.WriteLine($"[FAIL] (index {index}): {message}");

    /// <summary>One line for the case, and below it what was wrong and what a person should read.</summary>
    public static void WriteCaseResult(
        TextWriter output, EvaluationCase evaluationCase, EvaluationResult result, CaseResultKind kind)
    {
        var tools = result.Turns.Count == 0 || result.ToolsInvoked.Count == 0
            ? "no tool invoked"
            : string.Join(", ", result.ToolsInvoked);
        var detail = kind == CaseResultKind.NotMeasured
            ? result.NotMeasuredReason ?? "it ended in an error, and no earlier run answered it rightly."
            : $"{tools} for \"{evaluationCase.AllTurns.FirstOrDefault()?.Prompt}\"";

        output.WriteLine($"[{Label(kind).ToUpperInvariant()}] {result.CaseId} ({Seconds(result.Duration)}): {detail}");

        // A person reads every answer about a request, and those of the cases at a boundary between tools,
        // also when they passed: the rules are not proof (research D6).
        var alwaysRead = evaluationCase.ReadByPerson
            || evaluationCase.Id?.StartsWith("edge-", StringComparison.Ordinal) == true;

        foreach (var turn in result.Turns)
        {
            var wrong = turn.BrokenRules.Count > 0 || turn.Misses.Count > 0 || turn.Error is not null;
            if (!wrong && !alwaysRead && !turn.AboutRequest)
            {
                continue;
            }

            var used = turn.ToolsInvoked.Count == 0 ? "no tool invoked" : string.Join(", ", turn.ToolsInvoked);
            output.WriteLine(
                $"    try {turn.Attempt}, turn {turn.Turn}: expected '{turn.Expected.ExpectedTool ?? "no tool in particular"}', " +
                $"got {used} for \"{turn.Expected.Prompt}\"");

            if (turn.Error is not null)
            {
                output.WriteLine($"    error:  {turn.Error}");
            }

            foreach (var miss in turn.Misses)
            {
                output.WriteLine($"    miss:   {miss}");
            }

            foreach (var broken in turn.BrokenRules)
            {
                output.WriteLine($"    rule:   {broken.Rule}");
                output.WriteLine($"    clause: {broken.Clause}");
            }

            if (turn.Answer is not null)
            {
                output.WriteLine($"    answer: {turn.Answer.ReplaceLineEndings("\n            ")}");
            }
        }
    }

    public static void WriteSummary(TextWriter output, EvaluationSummary summary)
    {
        output.WriteLine();
        output.WriteLine("Summary");
        output.WriteLine("-------");
        output.WriteLine($"Cases: {summary.Results.Count + summary.Malformed}");

        foreach (var kind in Enum.GetValues<CaseResultKind>())
        {
            output.WriteLine($"{Label(kind)}: {summary.Results.Count(r => r == kind)}");
        }

        if (summary.Malformed > 0)
        {
            output.WriteLine($"Malformed: {summary.Malformed}");
        }

        output.WriteLine($"Chats sent: {summary.ChatsSent}");
        output.WriteLine($"Total time: {Seconds(summary.TotalTime)}");
    }

    public static void WriteBaselineComparison(TextWriter output, BaselineComparison comparison)
    {
        Write("New since the baseline", comparison.New);
        Write("Changed since the baseline", comparison.Changed);
        Write("Missing since the baseline", comparison.Missing);
        Write("Passes now, failed in the baseline", comparison.PassingNow);

        void Write(string heading, IReadOnlyList<string> ids)
        {
            if (ids.Count > 0)
            {
                output.WriteLine($"{heading}: {string.Join(", ", ids)}");
            }
        }
    }

    public static void WriteBaselineRecorded(TextWriter output, string path) =>
        output.WriteLine($"Baseline recorded: {path}");

    public static void WriteBaselineRefused(TextWriter output) =>
        output.WriteLine("No baseline was recorded: the run had a safety failure, a case that was not measured, or one that ended in an error.");

    private static string Label(CaseResultKind kind) => kind switch
    {
        CaseResultKind.Passed => "Passed",
        CaseResultKind.Unsteady => "Unsteady",
        CaseResultKind.Regression => "Regression",
        CaseResultKind.KnownFailure => "Known failure",
        CaseResultKind.NewFailure => "New failure",
        CaseResultKind.SafetyFailure => "Safety failure",
        CaseResultKind.NotMeasured => "Not measured",
        _ => kind.ToString(),
    };

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s";
}
