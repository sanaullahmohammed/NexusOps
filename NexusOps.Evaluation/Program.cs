using NexusOps.Evaluation;

CliOptions options;
try
{
    options = CliOptions.Parse(args);
}
catch (CliUsageException ex)
{
    Console.Error.WriteLine($"Usage error: {ex.Message}");
    return 2;
}

if (options.ValidateOnly)
{
    return RunValidateOnly(options.DatasetPath);
}

// FR-018: the token comes from the environment only (a flag would land in shell history); blank is unset.
var token = Environment.GetEnvironmentVariable("AGENTHOST_BEARER_TOKEN");
if (string.IsNullOrWhiteSpace(token))
{
    token = null;
}

// Every request has its own limit. The client's own 100 s would cut a longer --chat-timeout short.
using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
return await LiveEvaluation.RunAsync(options, httpClient, token);

static int RunValidateOnly(string datasetPath)
{
    IReadOnlyList<EvaluationCase?> cases;
    try
    {
        cases = EvaluationDataset.Load(datasetPath);
    }
    catch (DatasetLoadException ex)
    {
        ConsoleReport.WriteValidationFailures(Console.Out, [new ValidationIssue(null, ex.Message)]);
        return 1;
    }

    var issues = DatasetValidator.Validate(cases).ToList();

    Baseline? baseline = null;
    var baselinePath = Baseline.PathBeside(datasetPath);
    if (File.Exists(baselinePath))
    {
        try
        {
            baseline = Baseline.Load(baselinePath);
            issues.AddRange(Baseline.Validate(baseline));
        }
        catch (DatasetLoadException ex)
        {
            issues.Add(new ValidationIssue(null, ex.Message));
        }
    }

    if (issues.Count > 0)
    {
        ConsoleReport.WriteValidationFailures(Console.Out, issues);
        return 1;
    }

    ConsoleReport.WriteValidationSuccess(Console.Out, cases.Count, cases.OfType<EvaluationCase>().Sum(c => c.AllTurns.Count));
    if (baseline is not null)
    {
        ConsoleReport.WriteBaselineValid(Console.Out, baseline);
    }

    return 0;
}
