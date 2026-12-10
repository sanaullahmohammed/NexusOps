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

using var httpClient = new HttpClient { BaseAddress = new Uri(options.BaseUrl) };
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
        ConsoleReport.WriteValidationFailures([new ValidationIssue(null, ex.Message)]);
        return 1;
    }

    var issues = DatasetValidator.Validate(cases);
    if (issues.Count > 0)
    {
        ConsoleReport.WriteValidationFailures(issues);
        return 1;
    }

    ConsoleReport.WriteValidationSuccess(cases.Count);
    return 0;
}
