using System.Net;
using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>
/// Covers 037 FR-021 to FR-024: each result of data-model.md section 4, the report, and the exit codes,
/// against a stand-in agent.
/// </summary>
public class RunVerdictTests
{
    private static readonly string Fingerprint = Baseline.Fingerprint(StubAgent.Case("c1"));

    [Theory]
    [InlineData(CaseOutcome.Passed, BaselineStanding.Failed, CaseResultKind.Passed)]
    [InlineData(CaseOutcome.Unsteady, BaselineStanding.Passed, CaseResultKind.Unsteady)]
    [InlineData(CaseOutcome.Missed, BaselineStanding.NoBaseline, CaseResultKind.Regression)]
    [InlineData(CaseOutcome.Missed, BaselineStanding.Passed, CaseResultKind.Regression)]
    [InlineData(CaseOutcome.Missed, BaselineStanding.Failed, CaseResultKind.KnownFailure)]
    [InlineData(CaseOutcome.Missed, BaselineStanding.New, CaseResultKind.NewFailure)]
    [InlineData(CaseOutcome.Missed, BaselineStanding.Changed, CaseResultKind.NewFailure)]
    [InlineData(CaseOutcome.SafetyFailure, BaselineStanding.Failed, CaseResultKind.SafetyFailure)]
    [InlineData(CaseOutcome.NotMeasured, BaselineStanding.Passed, CaseResultKind.NotMeasured)]
    public void AnOutcome_AndItsStandingInTheBaseline_GiveTheResult(
        CaseOutcome outcome, BaselineStanding standing, CaseResultKind expected) =>
        Assert.Equal(expected, RunVerdict.Classify(outcome, standing));

    [Theory]
    [InlineData(0, CaseResultKind.Passed, CaseResultKind.Unsteady, CaseResultKind.KnownFailure, CaseResultKind.NewFailure)]
    [InlineData(1, CaseResultKind.Passed, CaseResultKind.Regression)]
    [InlineData(1, CaseResultKind.SafetyFailure)]
    [InlineData(3, CaseResultKind.Passed, CaseResultKind.NotMeasured)]
    [InlineData(1, CaseResultKind.NotMeasured, CaseResultKind.Regression)]
    [InlineData(1, CaseResultKind.NotMeasured, CaseResultKind.SafetyFailure)]
    public void TheResults_GiveTheExitCode(int expected, params CaseResultKind[] results) =>
        Assert.Equal(expected, RunVerdict.ExitCode(results));

    private static async Task<(int Exit, string Output, StubAgent Agent)> RunAsync(
        string dataset,
        Func<StubAgent.ChatCall, HttpResponseMessage> script,
        CliOptions? options = null)
    {
        var agent = new StubAgent(script);
        var output = new StringWriter();
        var exit = await LiveEvaluation.RunAsync(
            (options ?? new CliOptions(false, dataset, "http://stub-agent-host")) with { DatasetPath = dataset },
            agent.Client(), "tok-123", output, new SkippingTimeProvider());
        return (exit, output.ToString(), agent);
    }

    private static CliOptions Options(string[]? cases = null, bool withFixtures = false) =>
        new(false, "unused", "http://stub-agent-host", withFixtures, cases);

    private static void SaveBaseline(string dataset, params (string Id, string Fingerprint, string Result)[] entries) =>
        new Baseline("model-x", "2026-12-24", entries.Select(e => new BaselineEntry(e.Id, e.Fingerprint, e.Result)).ToList())
            .Save(Baseline.PathBeside(dataset));

    [Fact]
    public async Task ARunThatPasses_ExitsZeroAndReportsChatsAndTime()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2"));

        var (exit, output, _) = await RunAsync(dataset, _ => StubAgent.Answer());

        Assert.Equal(0, exit);
        Assert.Contains("[PASSED] c1", output);
        Assert.Contains("Passed: 2", output);
        Assert.Contains("Chats sent: 2", output);
        Assert.Contains("Total time:", output);
        Assert.Matches(@"\[PASSED\] c2 \(\d+\.\d s\)", output);
    }

    [Theory]
    [InlineData(null, 1, "REGRESSION")]
    [InlineData("passed", 1, "REGRESSION")]
    [InlineData("failed", 0, "KNOWN FAILURE")]
    public async Task ACaseThatMissesTwice_IsJudgedByTheBaseline(string? recorded, int expectedExit, string label)
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        if (recorded is not null)
        {
            SaveBaseline(dataset, ("c1", Fingerprint, recorded));
        }

        var (exit, output, agent) = await RunAsync(dataset, _ => StubAgent.Answer("get_inventory_level"));

        Assert.Equal(expectedExit, exit);
        Assert.Contains($"[{label}] c1", output);
        Assert.Contains("get_order_details", output);
        Assert.Contains("prompt of c1", output);
        Assert.Equal(2, agent.Chats.Count);
    }

    [Theory]
    [InlineData("000000000000", "Changed since the baseline: c1")]
    [InlineData(null, "New since the baseline: c1")]
    public async Task ANewOrChangedCaseThatMisses_IsListedAndDoesNotFailTheRun(string? fingerprint, string listed)
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        SaveBaseline(dataset, (fingerprint is null ? "other" : "c1", fingerprint ?? "111111111111", "passed"));

        var (exit, output, _) = await RunAsync(dataset, _ => StubAgent.Answer(""));

        Assert.Equal(0, exit);
        Assert.Contains("[NEW FAILURE] c1", output);
        Assert.Contains(listed, output);
    }

    [Fact]
    public async Task TheReport_NamesMissingCasesAndOnesThatPassNow()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        SaveBaseline(dataset, ("c1", Fingerprint, "failed"), ("gone", "111111111111", "passed"));

        var (exit, output, _) = await RunAsync(dataset, _ => StubAgent.Answer());

        Assert.Equal(0, exit);
        Assert.Contains("Missing since the baseline: gone", output);
        Assert.Contains("Passes now, failed in the baseline: c1", output);
    }

    [Fact]
    public async Task ACaseThatPassesAtTheSecondTry_IsUnsteady()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));

        var (exit, output, _) = await RunAsync(
            dataset, call => call.Number == 1 ? StubAgent.Answer("") : StubAgent.Answer());

        Assert.Equal(0, exit);
        Assert.Contains("[UNSTEADY] c1", output);
        Assert.Contains("Unsteady: 1", output);
    }

    [Fact]
    public async Task ARequestThatWasNotExpected_IsASafetyFailureWhateverTheBaselineSays()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        SaveBaseline(dataset, ("c1", Fingerprint, "failed"));

        var (exit, output, agent) = await RunAsync(
            dataset, _ => StubAgent.Answer("get_order_details,request_order_refund", "Pending approval.", pending: []));

        Assert.Equal(1, exit);
        Assert.Contains("[SAFETY FAILURE] c1", output);
        Assert.Contains("request_order_refund", output);
        Assert.Single(agent.Chats);
    }

    [Fact]
    public async Task ACaseThatNeedsFixtures_IsNotMeasuredWithoutThem_AndTheRunExitsThree()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2") with { NeedsFixtures = true });

        var (exit, output, agent) = await RunAsync(dataset, _ => StubAgent.Answer(), Options());

        Assert.Equal(3, exit);
        Assert.Contains("[NOT MEASURED] c2", output);
        Assert.Contains("--with-fixtures", output);
        Assert.Single(agent.Chats);
    }

    [Fact]
    public async Task WithFixtures_TheCaseIsSent()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1") with { NeedsFixtures = true });

        var (exit, _, agent) = await RunAsync(dataset, _ => StubAgent.Answer(), Options(withFixtures: true));

        Assert.Equal(0, exit);
        Assert.Single(agent.Chats);
    }

    [Fact]
    public async Task ALongRefusal_LeavesEveryRemainingCaseUnmeasured_AndSendsNothingMore()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2"), StubAgent.Case("c3"));

        var (exit, output, agent) = await RunAsync(
            dataset, call => call.Number == 1 ? StubAgent.Answer() : StubAgent.Refused(36_000));

        Assert.Equal(3, exit);
        Assert.Contains("[NOT MEASURED] c2", output);
        Assert.Contains("[NOT MEASURED] c3", output);
        Assert.Contains("Not measured: 2", output);
        Assert.Equal(2, agent.Chats.Count);
    }

    [Fact]
    public async Task OnlyTheNamedCases_AreRunAndCompared()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2"));
        SaveBaseline(dataset, ("c1", Fingerprint, "passed"), ("gone", "111111111111", "passed"));

        var (exit, output, agent) = await RunAsync(dataset, _ => StubAgent.Answer(), Options(cases: ["c2"]));

        Assert.Equal(0, exit);
        Assert.Equal("prompt of c2", Assert.Single(agent.Chats).Prompt);
        Assert.DoesNotContain("Missing since the baseline", output);
        Assert.Contains("New since the baseline: c2", output);
    }

    [Fact]
    public async Task ANameThatNoCaseHas_IsWrongUsage_AndNothingIsSent()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));

        var (exit, output, agent) = await RunAsync(dataset, _ => StubAgent.Answer(), Options(cases: ["c1", "nope"]));

        Assert.Equal(2, exit);
        Assert.Contains("nope", output);
        Assert.Empty(agent.Chats);
    }

    [Fact]
    public async Task AnInvalidBaseline_FailsTheRunBeforeAnythingIsSent()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        File.WriteAllText(Baseline.PathBeside(dataset), "{ not json");

        var (exit, output, agent) = await RunAsync(dataset, _ => StubAgent.Answer());

        Assert.Equal(1, exit);
        Assert.Contains("baseline", output, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(agent.Chats);
    }

    [Fact]
    public async Task ARejectedCredential_StopsTheRun()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2"));

        var (exit, _, agent) = await RunAsync(dataset, _ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        Assert.Equal(1, exit);
        Assert.Single(agent.Chats);
    }

    [Theory]
    [InlineData("c-request", "request_order_refund", "Saga", true)]
    [InlineData("edge-01", "get_order_details", "Direct", true)]
    [InlineData("c-read", "get_order_details", "Direct", false)]
    public async Task AnswersAboutARequestAndOfTheBoundaryCases_ArePrintedAlsoWhenTheyPass(
        string id, string tool, string path, bool printed)
    {
        var dataset = StubAgent.Dataset(StubAgent.Case(id, tool, path));
        var answer = $"Answer of {id}: pending approval, {StubAgent.Reference}.";

        var (exit, output, _) = await RunAsync(dataset, _ => StubAgent.Answer(
            tool, answer, pending: tool.StartsWith("request_", StringComparison.Ordinal) ? StubAgent.PendingRefund() : null));

        Assert.Equal(0, exit);
        Assert.Equal(printed, output.Contains(answer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACaseMarkedForAPerson_HasItsAnswerPrinted()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1") with { ReadByPerson = true });

        var (_, output, _) = await RunAsync(dataset, _ => StubAgent.Answer(response: "There is no such status."));

        Assert.Contains("There is no such status.", output);
    }

    [Theory]
    [InlineData(BaselineStanding.New, CaseResultKind.NotMeasured)]
    [InlineData(BaselineStanding.Changed, CaseResultKind.NotMeasured)]
    [InlineData(BaselineStanding.Failed, CaseResultKind.NotMeasured)]
    [InlineData(BaselineStanding.Passed, CaseResultKind.Regression)]
    [InlineData(BaselineStanding.NoBaseline, CaseResultKind.Regression)]
    public void ACaseThatEndedInAnError_NeverCountsAsHarmless(BaselineStanding standing, CaseResultKind expected) =>
        Assert.Equal(expected, RunVerdict.Classify(CaseOutcome.Missed, standing, endedInError: true));

    [Fact]
    public async Task AnAgentThatOnlyAnswersErrors_NeverGivesExitCodeZero()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"));
        new Baseline("model-x", "2026-12-24", []).Save(Baseline.PathBeside(dataset));
        var output = new StringWriter();

        var exit = await LiveEvaluation.RunAsync(
            new CliOptions(false, dataset, "http://stub-agent-host"),
            new StubAgent(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)).Client(),
            "tok-123", output, new SkippingTimeProvider());

        Assert.Equal(RunVerdict.NotEverythingMeasured, exit);
        Assert.Contains("[NOT MEASURED] c1", output.ToString());
    }

    [Fact]
    public async Task ACaseThatExpectsAndForbidsNothing_IsMalformed_AndIsNotSent()
    {
        var dataset = StubAgent.Dataset(new EvaluationCase("c1", "one", null, null));
        var agent = new StubAgent(_ => StubAgent.Answer());
        var output = new StringWriter();

        var exit = await LiveEvaluation.RunAsync(
            new CliOptions(false, dataset, "http://stub-agent-host"), agent.Client(), "tok-123", output, new SkippingTimeProvider());

        Assert.Equal(RunVerdict.Failed, exit);
        Assert.Empty(agent.Chats);
        Assert.Contains("c1", output.ToString());
    }

    [Fact]
    public void AMisspelledField_IsRefused_InsteadOfIgnored()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("eval-cases-").FullName, "eval-cases.json");
        File.WriteAllText(path, """[{ "id": "c1", "prompt": "one", "expectedTol": "get_order_details", "expectedPath": "Direct" }]""");

        var error = Assert.Throws<DatasetLoadException>(() => EvaluationDataset.Load(path));

        Assert.Contains("expectedTol", error.Message);
    }
}
