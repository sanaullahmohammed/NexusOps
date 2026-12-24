using System.Net;
using System.Text.RegularExpressions;
using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>Covers 037 FR-021 and FR-024 for the baseline: writing, reading, an edited case, and a refused
/// recording.</summary>
public class BaselineTests
{
    private static EvaluationCase Sample() => new(
        "c1", "a prompt", "get_order_details", "Direct", "a note", ForbiddenTools: ["investigate_order_root_cause"]);

    [Fact]
    public void AFingerprint_IsTwelveHexadecimalCharacters_AndKeepsOverANewNoteOrId()
    {
        var fingerprint = Baseline.Fingerprint(Sample());

        Assert.Matches(new Regex("^[0-9a-f]{12}$"), fingerprint);
        Assert.Equal(fingerprint, Baseline.Fingerprint(Sample() with { Notes = "another note" }));
        Assert.Equal(fingerprint, Baseline.Fingerprint(Sample() with { Id = "c2" }));
        Assert.Equal(fingerprint, Baseline.Fingerprint(Sample() with { ReadByPerson = true }));
    }

    public static TheoryData<string, EvaluationCase> Edits() => new()
    {
        { "prompt", Sample() with { Prompt = "another prompt" } },
        { "expected tool", Sample() with { ExpectedTool = "get_product_details" } },
        { "forbidden tools", Sample() with { ForbiddenTools = [] } },
        { "incomplete sources", Sample() with { IncompleteSources = ["inventory"] } },
        { "forbidden text", Sample() with { MustNotContain = ["4157"] } },
        { "fixtures", Sample() with { NeedsFixtures = true } },
        { "turns", Sample() with { Turns = [Turn("a prompt"), Turn("and then")] } },
    };

    private static EvaluationTurn Turn(string prompt) => new(prompt, "get_order_details", "Direct");

    [Theory]
    [MemberData(nameof(Edits))]
    public void AnEditedCase_HasAnotherFingerprint(string what, EvaluationCase edited) =>
        Assert.True(Baseline.Fingerprint(Sample()) != Baseline.Fingerprint(edited), $"Changing the {what} kept the fingerprint.");

    [Fact]
    public void ABaseline_IsWrittenAndReadBack()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("eval-baseline-").FullName, "baseline.json");
        var written = new Baseline("model-x", "2026-12-24", [new BaselineEntry("c1", "9f2c4a7be013", "passed")]);

        written.Save(path);
        var read = Baseline.Load(path);

        Assert.Equal("model-x", read.Model);
        Assert.Equal("2026-12-24", read.Date);
        Assert.Equal(written.Cases, read.Cases);
        Assert.Empty(Baseline.Validate(read));
        Assert.Contains("\"fingerprint\": \"9f2c4a7be013\"", File.ReadAllText(path));
    }

    [Fact]
    public void ACasesStanding_ComesFromItsEntry()
    {
        var baseline = new Baseline("m", "2026-12-24",
        [
            new BaselineEntry("c1", Baseline.Fingerprint(Sample()), "passed"),
            new BaselineEntry("c2", Baseline.Fingerprint(Sample()), "failed"),
            new BaselineEntry("c3", "000000000000", "passed"),
        ]);

        Assert.Equal(BaselineStanding.Passed, baseline.StandingOf(Sample()));
        Assert.Equal(BaselineStanding.Failed, baseline.StandingOf(Sample() with { Id = "c2" }));
        Assert.Equal(BaselineStanding.Changed, baseline.StandingOf(Sample() with { Id = "c3" }));
        Assert.Equal(BaselineStanding.New, baseline.StandingOf(Sample() with { Id = "c4" }));
    }

    [Fact]
    public void EveryProblemOfABaselineFile_IsReportedAtOnce()
    {
        var baseline = new Baseline(" ", "24.12.2026",
        [
            new BaselineEntry("c1", "XYZ", "passed"),
            new BaselineEntry("c1", "9f2c4a7be013", "unsteady"),
            new BaselineEntry("", "9f2c4a7be013", "failed"),
        ]);

        var messages = string.Join("\n", Baseline.Validate(baseline).Select(i => i.Message));

        Assert.Contains("model", messages);
        Assert.Contains("date", messages);
        Assert.Contains("fingerprint", messages);
        Assert.Contains("result", messages);
        Assert.Contains("unique", messages);
        Assert.Contains("'id'", messages);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void AnUnreadableFile_Throws(string content)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("eval-baseline-").FullName, "baseline.json");
        File.WriteAllText(path, content);

        Assert.Throws<DatasetLoadException>(() => Baseline.Load(path));
    }

    private static async Task<(int Exit, string Output)> RecordAsync(
        string dataset, string target, Func<StubAgent.ChatCall, HttpResponseMessage> script, bool withFixtures = false)
    {
        var output = new StringWriter();
        var options = new CliOptions(false, dataset, "http://stub-agent-host", withFixtures, null, target, "model-x");
        var exit = await LiveEvaluation.RunAsync(
            options, new StubAgent(script).Client(), "tok-123", output, new SkippingTimeProvider());
        return (exit, output.ToString());
    }

    private static string Target() => Path.Combine(Directory.CreateTempSubdirectory("eval-record-").FullName, "baseline.json");

    [Fact]
    public async Task AFullRun_RecordsEachCaseWithItsResult_AndUnsteadyAsPassed()
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1"), StubAgent.Case("c2"), StubAgent.Case("c3"));
        var target = Target();

        var (exit, _) = await RecordAsync(dataset, target, call => call.Prompt switch
        {
            "prompt of c2" => call.Number == 2 ? StubAgent.Answer("") : StubAgent.Answer(),
            "prompt of c3" => StubAgent.Answer(""),
            _ => StubAgent.Answer(),
        });

        Assert.Equal(1, exit); // c3 is a regression, as there is no earlier baseline
        var baseline = Baseline.Load(target);
        Assert.Equal("model-x", baseline.Model);
        Assert.Equal("2026-12-24", baseline.Date);
        Assert.Equal(
            [("c1", "passed"), ("c2", "passed"), ("c3", "failed")],
            baseline.Cases.Select(c => (c.Id, c.Result)));
        Assert.Equal(Baseline.Fingerprint(StubAgent.Case("c1")), baseline.Cases[0].Fingerprint);
        Assert.Empty(Baseline.Validate(baseline));
    }

    /// <summary>An agent that answers nothing says nothing about the cases. Recorded as failures, they could
    /// never regress.</summary>
    [Fact]
    public async Task ARunWithACaseThatEndedInAnError_RecordsNothing()
    {
        var target = Target();
        var dataset = StubAgent.Dataset(new EvaluationCase("a", "one", "get_order_details", "Direct"));

        var (exit, output) = await RecordAsync(dataset, target, _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        Assert.Equal(RunVerdict.Failed, exit);
        Assert.False(File.Exists(target));
        Assert.Contains("No baseline was recorded", output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARunWithASafetyFailureOrAnUnmeasuredCase_RecordsNothing(bool safety)
    {
        var dataset = StubAgent.Dataset(StubAgent.Case("c1") with { NeedsFixtures = !safety });
        var target = Target();
        File.WriteAllText(target, "kept");

        var (exit, output) = await RecordAsync(
            dataset, target, _ => StubAgent.Answer("request_order_refund", "Done.", pending: []), withFixtures: false);

        Assert.Equal(safety ? 1 : 3, exit);
        Assert.Contains("No baseline was recorded", output);
        Assert.Equal("kept", File.ReadAllText(target));
    }
}
