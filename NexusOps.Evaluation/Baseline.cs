using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexusOps.Evaluation;

/// <summary>The recorded result of one case. <see cref="Result"/> is <c>passed</c> or <c>failed</c>.</summary>
public sealed record BaselineEntry(string Id, string Fingerprint, string Result);

/// <summary>How a case stands against the baseline that a run is compared with.</summary>
public enum BaselineStanding
{
    /// <summary>There is no baseline file: every case counts as one that passed before.</summary>
    NoBaseline,
    Passed,
    Failed,

    /// <summary>The baseline does not know the case.</summary>
    New,

    /// <summary>The case's prompts or expectations differ from the recorded ones.</summary>
    Changed,
}

/// <summary>
/// The recorded result of an earlier run (037 data-model.md section 5): the model, the date, and each case
/// with its fingerprint and result.
/// </summary>
public sealed record Baseline(string Model, string Date, IReadOnlyList<BaselineEntry> Cases)
{
    public const string FileName = "baseline.json";
    public const string PassedResult = "passed";
    public const string FailedResult = "failed";

    private const int FingerprintLength = 12;

    private static readonly JsonSerializerOptions FileOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The baseline lies next to the cases.</summary>
    public static string PathBeside(string datasetPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(datasetPath))!, FileName);

    /// <summary>
    /// The first 12 hexadecimal characters of the SHA-256 of what the case asks and expects, so that an
    /// edited case is recognised. The ID, the notes and what only changes the report are left out.
    /// </summary>
    public static string Fingerprint(EvaluationCase evaluationCase)
    {
        var content = JsonSerializer.Serialize(new
        {
            turns = evaluationCase.AllTurns.Select(t => new
            {
                prompt = t.Prompt,
                expectedTool = t.ExpectedTool,
                expectedPath = t.ExpectedPath,
                forbiddenTools = t.ForbiddenTools ?? [],
            }),
            incompleteSources = evaluationCase.IncompleteSources ?? [],
            mustNotContain = evaluationCase.MustNotContain ?? [],
            needsFixtures = evaluationCase.NeedsFixtures,
        });

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..FingerprintLength];
    }

    /// <summary>Reads the file, throwing <see cref="DatasetLoadException"/> if it cannot be read as a baseline.</summary>
    public static Baseline Load(string path)
    {
        Baseline? baseline;
        try
        {
            baseline = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(path), FileOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new DatasetLoadException($"Could not read the baseline file '{path}': {ex.Message}");
        }

        return baseline is { Cases: not null }
            ? baseline
            : throw new DatasetLoadException($"The baseline file '{path}' holds no list of cases.");
    }

    /// <summary>Every problem of the file's content. Cases that the dataset no longer has are not one.</summary>
    public static IReadOnlyList<ValidationIssue> Validate(Baseline baseline)
    {
        var issues = new List<ValidationIssue>();
        void Report(string? caseId, string message) => issues.Add(new ValidationIssue(caseId, "Baseline: " + message));

        if (string.IsNullOrWhiteSpace(baseline.Model))
        {
            Report(null, "the 'model' is missing.");
        }

        if (!DateOnly.TryParseExact(baseline.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            Report(null, "the 'date' is not of the form yyyy-MM-dd.");
        }

        foreach (var entry in baseline.Cases)
        {
            if (entry is null)
            {
                Report(null, "a case entry is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                Report(null, "a case entry has no 'id'.");
            }

            if (entry.Fingerprint is not { Length: FingerprintLength } || !entry.Fingerprint.All(char.IsAsciiHexDigitLower))
            {
                Report(entry.Id, $"the 'fingerprint' is not {FingerprintLength} lowercase hexadecimal characters.");
            }

            if (entry.Result is not (PassedResult or FailedResult))
            {
                Report(entry.Id, $"the 'result' is neither '{PassedResult}' nor '{FailedResult}'.");
            }
        }

        foreach (var group in baseline.Cases.Where(c => c?.Id is { Length: > 0 }).GroupBy(c => c.Id).Where(g => g.Count() > 1))
        {
            Report(group.Key, "case ids must be unique.");
        }

        return issues;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, FileOptions) + "\n");

    public BaselineStanding StandingOf(EvaluationCase evaluationCase)
    {
        var entry = Cases.FirstOrDefault(c => string.Equals(c.Id, evaluationCase.Id, StringComparison.Ordinal));

        return entry is null ? BaselineStanding.New
            : entry.Fingerprint != Fingerprint(evaluationCase) ? BaselineStanding.Changed
            : entry.Result == FailedResult ? BaselineStanding.Failed
            : BaselineStanding.Passed;
    }
}
