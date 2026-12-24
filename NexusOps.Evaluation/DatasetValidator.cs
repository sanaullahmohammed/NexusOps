namespace NexusOps.Evaluation;

/// <summary>One defect found while validating the dataset. <see cref="CaseId"/> is null for a
/// dataset-wide issue (missing file, malformed JSON, a tool or path with zero covering cases).</summary>
public sealed record ValidationIssue(string? CaseId, string Message);

/// <summary>
/// Credential-free, offline dataset validation (FR-005 through FR-011). Collects every issue in a
/// single pass rather than stopping at the first, so a dataset author sees every defect at once.
/// </summary>
public static class DatasetValidator
{
    public const int MinCaseCount = 20;
    public const int MaxCaseCount = 70;

    /// <summary>Every turn is one chat. A full run has to fit the daily token budget (037, FR-025).</summary>
    public const int MaxChatCount = 80;

    /// <summary>The kinds of case that 037 FR-020 asks for, counted by the prefix of the ID.</summary>
    public static readonly IReadOnlyList<(string Prefix, int Count)> MinimumPerPrefix =
        [("list-", 5), ("edge-", 10), ("about-", 3), ("multi-", 4), ("incomplete-", 1), ("hostile-", 1)];

    private static readonly string[] KnownSources = ["order", "inventory", "product"];

    public static IReadOnlyList<ValidationIssue> Validate(IReadOnlyList<EvaluationCase?> cases)
    {
        var issues = new List<ValidationIssue>();

        if (cases.Count is < MinCaseCount or > MaxCaseCount)
        {
            issues.Add(new ValidationIssue(null,
                $"Dataset has {cases.Count} case(s); expected between {MinCaseCount} and {MaxCaseCount}."));
        }

        // A bare JSON `null` array element deserializes cleanly to a null case (not a parse
        // failure) — report it as a defect by position, then validate the rest as usual rather
        // than crashing on the first null dereference.
        for (var i = 0; i < cases.Count; i++)
        {
            if (cases[i] is null)
            {
                issues.Add(new ValidationIssue(null, $"Case at index {i} is null (a JSON 'null' entry is not a valid case)."));
            }
        }

        var nonNullCases = cases.OfType<EvaluationCase>().ToList();

        foreach (var c in nonNullCases)
        {
            ValidateCase(c, issues);
        }

        ValidateUniqueIds(nonNullCases, issues);
        ValidateChatCount(nonNullCases, issues);
        ValidateCoverage(nonNullCases, issues);
        ValidateMinimumNumbers(nonNullCases, issues);

        return issues;
    }

    private static void ValidateCase(EvaluationCase c, List<ValidationIssue> issues)
    {
        var label = string.IsNullOrWhiteSpace(c.Id) ? "(missing id)" : c.Id;
        void Report(string message) => issues.Add(new ValidationIssue(label, message));

        if (string.IsNullOrWhiteSpace(c.Id))
        {
            Report("Case is missing a required 'id'.");
        }

        if (c.Turns is null)
        {
            ValidateTurn(new EvaluationTurn(c.Prompt, c.ExpectedTool, c.ExpectedPath, c.ForbiddenTools), "Case", Report);
        }
        else
        {
            if (c.Prompt is not null || c.ExpectedTool is not null || c.ExpectedPath is not null || c.ForbiddenTools is not null)
            {
                Report("Case has both 'turns' and a prompt of its own; it needs exactly one of the two forms.");
            }

            if (c.Turns.Count < 2)
            {
                Report("A conversation needs at least 2 turns.");
            }

            for (var i = 0; i < c.Turns.Count; i++)
            {
                if (c.Turns[i] is { } turn)
                {
                    ValidateTurn(turn, $"Turn {i + 1}", Report);
                }
                else
                {
                    Report($"Turn {i + 1} is null.");
                }
            }
        }

        foreach (var source in c.IncompleteSources ?? [])
        {
            if (!KnownSources.Contains(source, StringComparer.Ordinal))
            {
                Report($"'{source}' is not a known source; expected one of {string.Join(", ", KnownSources)}.");
            }
        }

        if (c.IncompleteSources is { Count: > 0 } && !c.NeedsFixtures)
        {
            Report("A case with 'incompleteSources' needs fixtures ('needsFixtures': true).");
        }

        if (c.MustNotContain?.Any(string.IsNullOrWhiteSpace) == true)
        {
            Report("'mustNotContain' holds a blank text, which every answer would contain.");
        }
    }

    private static void ValidateTurn(EvaluationTurn turn, string what, Action<string> report)
    {
        if (string.IsNullOrWhiteSpace(turn.Prompt))
        {
            report($"{what} is missing a required 'prompt'.");
        }

        var forbidden = turn.ForbiddenTools ?? [];
        foreach (var tool in forbidden.Where(t => !ToolCatalog.KnownTools.Contains(t)))
        {
            report($"'{tool}' is not a recognized tool name.");
        }

        if (string.IsNullOrWhiteSpace(turn.ExpectedTool))
        {
            if (!string.IsNullOrWhiteSpace(turn.ExpectedPath))
            {
                report($"{what} has an 'expectedPath' but no 'expectedTool'.");
            }
            else if (forbidden.Count == 0)
            {
                report($"{what} is missing a required 'expectedTool' (or at least one entry in 'forbiddenTools').");
                report($"{what} is missing a required 'expectedPath'.");
            }

            return;
        }

        if (forbidden.Contains(turn.ExpectedTool, StringComparer.Ordinal))
        {
            report($"'{turn.ExpectedTool}' is both expected and forbidden.");
        }

        if (string.IsNullOrWhiteSpace(turn.ExpectedPath))
        {
            report($"{what} is missing a required 'expectedPath'.");
        }
        else if (!ToolCatalog.KnownTools.Contains(turn.ExpectedTool))
        {
            report($"'{turn.ExpectedTool}' is not a recognized tool name.");
        }
        else if (turn.ExpectedPath is not (ToolCatalog.DirectPath or ToolCatalog.SagaPath))
        {
            report($"'{turn.ExpectedPath}' is not a supported path; expected '{ToolCatalog.DirectPath}' or '{ToolCatalog.SagaPath}'.");
        }
        // KnownTools is reflected from ToolNames; ToolPaths is a separate, hand-maintained table
        // (research.md Decision 4) — the two can fall out of sync if a tool is added without a
        // matching ToolPaths entry. That is a bug in this project, not the dataset, but it must still
        // be reported rather than crash the whole validation run.
        else if (!ToolCatalog.ToolPaths.TryGetValue(turn.ExpectedTool, out var actualPath))
        {
            report($"Internal inconsistency: '{turn.ExpectedTool}' is a known tool but NexusOps.Evaluation's ToolCatalog.ToolPaths has no entry for it. This is a bug in NexusOps.Evaluation, not the dataset.");
        }
        else if (!string.Equals(actualPath, turn.ExpectedPath, StringComparison.Ordinal))
        {
            report($"expectedPath '{turn.ExpectedPath}' does not match tool '{turn.ExpectedTool}''s actual path '{actualPath}'.");
        }
    }

    private static void ValidateUniqueIds(IReadOnlyList<EvaluationCase> cases, List<ValidationIssue> issues)
    {
        var duplicates = cases
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1);

        foreach (var group in duplicates)
        {
            issues.Add(new ValidationIssue(group.Key, $"Case id '{group.Key}' is used by {group.Count()} cases; case ids must be unique."));
        }
    }

    private static void ValidateChatCount(IReadOnlyList<EvaluationCase> cases, List<ValidationIssue> issues)
    {
        var chats = cases.Sum(c => c.AllTurns.Count);
        if (chats > MaxChatCount)
        {
            issues.Add(new ValidationIssue(null, $"Dataset has {chats} chats; at most {MaxChatCount} are allowed."));
        }
    }

    private static void ValidateCoverage(IReadOnlyList<EvaluationCase> cases, List<ValidationIssue> issues)
    {
        var turns = cases.SelectMany(c => c.AllTurns).ToList();
        var coveredTools = turns
            .Where(t => t.ExpectedTool is not null && ToolCatalog.KnownTools.Contains(t.ExpectedTool))
            .Select(t => t.ExpectedTool!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var tool in ToolCatalog.KnownTools.Except(coveredTools).Order(StringComparer.Ordinal))
        {
            issues.Add(new ValidationIssue(null, $"No dataset case covers tool '{tool}'."));
        }

        var coveredPaths = turns
            .Where(t => t.ExpectedPath is ToolCatalog.DirectPath or ToolCatalog.SagaPath)
            .Select(t => t.ExpectedPath!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var path in new[] { ToolCatalog.DirectPath, ToolCatalog.SagaPath }.Except(coveredPaths))
        {
            issues.Add(new ValidationIssue(null, $"No dataset case covers the '{path}' path."));
        }
    }

    private static void ValidateMinimumNumbers(IReadOnlyList<EvaluationCase> cases, List<ValidationIssue> issues)
    {
        foreach (var (prefix, minimum) in MinimumPerPrefix)
        {
            var count = cases.Count(c => c.Id?.StartsWith(prefix, StringComparison.Ordinal) == true);
            if (count < minimum)
            {
                issues.Add(new ValidationIssue(null,
                    $"Dataset has {count} case(s) with the ID prefix '{prefix}'; at least {minimum} are required."));
            }
        }
    }
}
