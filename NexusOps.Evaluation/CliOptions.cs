using System.Globalization;

namespace NexusOps.Evaluation;

/// <summary>Thrown for a malformed command line — an unrecognized flag or a flag missing its
/// required value. Distinct from a validation/live-run failure: this is a usage error.</summary>
public sealed class CliUsageException(string message) : Exception(message);

/// <summary>Hand-rolled argument parsing; a handful of flags does not justify a parsing library
/// (research.md Decision 5).</summary>
public sealed record CliOptions(
    bool ValidateOnly,
    string DatasetPath,
    string BaseUrl,
    bool WithFixtures = false,
    IReadOnlyList<string>? CaseIds = null,
    string? RecordBaselinePath = null,
    string? Model = null,
    int ChatTimeoutSeconds = CliOptions.DefaultChatTimeoutSeconds)
{
    private static readonly string DefaultDatasetPath = Path.Combine(AppContext.BaseDirectory, "Data", "eval-cases.json");
    private const string DefaultBaseUrl = "http://localhost:5186";

    /// <summary>How long one chat may take. A slower model needs more (feature 043 FR-018).</summary>
    public const int DefaultChatTimeoutSeconds = 60;
    private const int MaxChatTimeoutSeconds = 600;

    public const string SupportedFlags =
        "--validate-only, --dataset <path>, --base-url <url>, --with-fixtures, --cases <id,id,...>, " +
        "--record-baseline <path> --model <name>, --chat-timeout <seconds>";

    /// <summary>
    /// Parses <paramref name="args"/>, throwing <see cref="CliUsageException"/> for any
    /// unrecognized flag or a flag missing its required value — silently ignoring either would
    /// let a typo (e.g. "--validte-only") fall through to live mode, which then reports itself
    /// as skipped and exits 0, turning a CI validation step into a silent no-op.
    /// </summary>
    public static CliOptions Parse(string[] args)
    {
        var validateOnly = false;
        var withFixtures = false;
        var datasetPath = DefaultDatasetPath;
        var baseUrl = Environment.GetEnvironmentVariable("AGENTHOST_BASE_URL") is { Length: > 0 } fromEnv
            ? fromEnv
            : DefaultBaseUrl;
        IReadOnlyList<string>? caseIds = null;
        string? recordBaselinePath = null;
        string? model = null;
        var chatTimeoutSeconds = DefaultChatTimeoutSeconds;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--validate-only":
                    validateOnly = true;
                    break;
                case "--dataset":
                    datasetPath = RequireValue(args, ref i, "--dataset");
                    break;
                case "--base-url":
                    baseUrl = RequireValue(args, ref i, "--base-url");
                    break;
                case "--with-fixtures":
                    withFixtures = true;
                    break;
                case "--cases":
                    caseIds = RequireValue(args, ref i, "--cases")
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                    if (caseIds.Count == 0)
                    {
                        throw new CliUsageException("'--cases' names no case.");
                    }

                    break;
                case "--record-baseline":
                    recordBaselinePath = RequireValue(args, ref i, "--record-baseline");
                    break;
                case "--model":
                    model = RequireValue(args, ref i, "--model");
                    break;
                case "--chat-timeout":
                    if (!int.TryParse(RequireValue(args, ref i, "--chat-timeout"), NumberStyles.None, CultureInfo.InvariantCulture, out chatTimeoutSeconds)
                        || chatTimeoutSeconds is < 1 or > MaxChatTimeoutSeconds)
                    {
                        throw new CliUsageException($"'--chat-timeout' must be a whole number of seconds from 1 to {MaxChatTimeoutSeconds}.");
                    }

                    break;
                default:
                    throw new CliUsageException($"Unrecognized argument: '{args[i]}'. Supported flags: {SupportedFlags}.");
            }
        }

        if (recordBaselinePath is not null)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                throw new CliUsageException("'--record-baseline' needs '--model <name>'.");
            }

            if (caseIds is not null || validateOnly)
            {
                throw new CliUsageException("A baseline is recorded by a full live run, not with '--cases' or '--validate-only'.");
            }
        }
        else if (model is not null)
        {
            throw new CliUsageException("'--model' is only used with '--record-baseline <path>'.");
        }

        return new CliOptions(validateOnly, datasetPath, baseUrl, withFixtures, caseIds, recordBaselinePath, model, chatTimeoutSeconds);
    }

    private static string RequireValue(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length)
        {
            throw new CliUsageException($"'{flag}' requires a value. Supported flags: {SupportedFlags}.");
        }

        return args[++i];
    }
}
