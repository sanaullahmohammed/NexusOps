using System.Runtime.CompilerServices;
using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>
/// Covers 007 FR-005 through FR-011: dataset validation is credential-free, catches every kind of
/// authoring mistake, and reports every defect it finds in a single pass.
/// </summary>
public class DatasetValidatorTests
{
    private const string DirectTool = "get_order_details";      // Direct, per ToolCatalog
    private const string SagaTool = "request_order_refund";     // Saga, per ToolCatalog

    private static EvaluationCase Case(string id, string tool = DirectTool, string path = "Direct", string? prompt = "a realistic prompt") =>
        new(id, prompt, tool, path);

    /// <summary>A dataset covering every known tool exactly twice, evenly split Direct/Saga-ish, sized within [20, 30].</summary>
    private static List<EvaluationCase> ValidDataset()
    {
        var cases = new List<EvaluationCase>();
        var i = 0;
        foreach (var tool in ToolCatalog.KnownTools.OrderBy(t => t, StringComparer.Ordinal))
        {
            // A missing entry here is itself the exact drift DatasetValidator's own defensive
            // TryGetValue guards against — fail with a clear message, not a KeyNotFoundException
            // that errors the whole test class.
            Assert.True(ToolCatalog.ToolPaths.TryGetValue(tool, out var path),
                $"ToolCatalog.ToolPaths is missing an entry for known tool '{tool}'.");
            cases.Add(Case($"case-{i++:000}", tool, path));
            cases.Add(Case($"case-{i++:000}", tool, path));
        }
        // The minimum numbers of 037 FR-020, counted by the prefix of the ID.
        foreach (var (prefix, count) in DatasetValidator.MinimumPerPrefix)
        {
            for (var n = 1; n <= count; n++)
            {
                cases.Add(Case($"{prefix}{n:00}"));
            }
        }

        return cases; // 10 tools * 2 and 24 for the prefixes
    }

    private static List<EvaluationCase> ValidDatasetPadded()
    {
        var cases = ValidDataset();
        cases.Add(Case("case-pad-1"));
        cases.Add(Case("case-pad-2"));
        return cases; // 46
    }

    [Fact]
    public void AValidDataset_ProducesNoIssues()
    {
        var issues = DatasetValidator.Validate(ValidDatasetPadded());

        Assert.Empty(issues);
    }

    [Fact]
    public void ADuplicateCaseId_IsReported()
    {
        var cases = ValidDatasetPadded();
        cases[1] = cases[1] with { Id = cases[0].Id };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId == cases[0].Id && i.Message.Contains("unique"));
    }

    [Fact]
    public void AnUnrecognizedTool_IsReported()
    {
        var cases = ValidDatasetPadded();
        cases[0] = cases[0] with { ExpectedTool = "get_weather_forecast" };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId == cases[0].Id && i.Message.Contains("get_weather_forecast"));
    }

    [Fact]
    public void AnUnsupportedPathValue_IsReported()
    {
        var cases = ValidDatasetPadded();
        cases[0] = cases[0] with { ExpectedPath = "Async" };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId == cases[0].Id && i.Message.Contains("Async"));
    }

    [Fact]
    public void APathInconsistentWithItsTool_IsReported()
    {
        var cases = ValidDatasetPadded();
        cases[0] = cases[0] with { ExpectedTool = DirectTool, ExpectedPath = "Saga" };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId == cases[0].Id && i.Message.Contains("does not match"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingRequiredField_IsReported(string? blank)
    {
        var cases = ValidDatasetPadded();
        cases[0] = cases[0] with { Prompt = blank };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.Message.Contains("prompt"));
    }

    [Fact]
    public void TooFewCases_IsReported()
    {
        var cases = ValidDataset().Take(5).ToList();

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId is null && i.Message.Contains("case(s)"));
    }

    [Fact]
    public void AToolWithNoCoveringCase_IsReported()
    {
        var cases = ValidDatasetPadded().Where(c => c.ExpectedTool != SagaTool).ToList();
        // Pad back to a valid count so only the coverage issue fires.
        while (cases.Count < DatasetValidator.MinCaseCount)
        {
            cases.Add(Case($"case-extra-{cases.Count}"));
        }

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId is null && i.Message.Contains(SagaTool));
    }

    [Fact]
    public void ANullDatasetElement_IsReportedNotThrown()
    {
        var cases = new List<EvaluationCase?>(ValidDatasetPadded());
        cases[3] = null;

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId is null && i.Message.Contains("index 3") && i.Message.Contains("null"));
    }

    [Fact]
    public void ANullDatasetElement_DoesNotSuppressValidationOfTheOtherCases()
    {
        var cases = new List<EvaluationCase?>(ValidDatasetPadded());
        cases[3] = null;
        cases[0] = cases[0]! with { ExpectedTool = "not_a_real_tool" };

        var issues = DatasetValidator.Validate(cases);

        Assert.Contains(issues, i => i.CaseId == cases[0]!.Id);
    }

    [Fact]
    public void EveryDefectInADataset_IsReportedInASinglePass()
    {
        var cases = ValidDatasetPadded();
        cases[0] = cases[0] with { ExpectedTool = "not_a_real_tool" };
        cases[1] = cases[1] with { Id = cases[2].Id };

        var issues = DatasetValidator.Validate(cases);

        Assert.True(issues.Count >= 2, "Expected both defects to be reported in one pass, not just the first.");
    }

    private static EvaluationTurn Turn(string tool = DirectTool, string path = "Direct", string prompt = "a prompt") =>
        new(prompt, tool, path);

    private static EvaluationCase Conversation(string id, params EvaluationTurn?[] turns) =>
        new(id, null, null, null, Turns: turns);

    private static string Messages(IReadOnlyList<EvaluationCase> cases) =>
        string.Join("\n", DatasetValidator.Validate(cases).Select(i => $"{i.CaseId}: {i.Message}"));

    private static string WithFirstCase(EvaluationCase first)
    {
        var cases = ValidDatasetPadded();
        cases.Add(first);
        return Messages(cases);
    }

    [Fact]
    public void AConversationOfTwoTurns_IsValid() =>
        Assert.Empty(WithFirstCase(Conversation("talk", Turn(), Turn(SagaTool, "Saga"))));

    [Fact]
    public void ATurnThatOnlyForbidsTools_IsValid() =>
        Assert.Empty(WithFirstCase(new EvaluationCase("none", "Could ORD-0004 be refunded?", null, null,
            ForbiddenTools: [SagaTool])));

    [Fact]
    public void BothFormsAtOnce_AreReported() =>
        Assert.Contains("talk: Case has both", WithFirstCase(
            Conversation("talk", Turn(), Turn()) with { Prompt = "a prompt" }));

    [Fact]
    public void AConversationOfOneTurn_IsReported() =>
        Assert.Contains("talk: A conversation needs at least 2 turns", WithFirstCase(Conversation("talk", Turn())));

    [Fact]
    public void ANullTurn_IsReported() =>
        Assert.Contains("talk: Turn 2 is null", WithFirstCase(Conversation("talk", Turn(), null)));

    [Fact]
    public void ATurnWithoutAnExpectation_IsReportedWithItsNumber()
    {
        var messages = WithFirstCase(Conversation("talk", Turn(), new EvaluationTurn("and then", null, null, [])));

        Assert.Contains("talk: Turn 2 is missing a required 'expectedTool'", messages);
    }

    [Fact]
    public void APathWithoutATool_IsReported() =>
        Assert.Contains("x: Case has an 'expectedPath' but no 'expectedTool'",
            WithFirstCase(new EvaluationCase("x", "p", null, "Saga", ForbiddenTools: [SagaTool])));

    [Fact]
    public void AnUnknownForbiddenTool_IsReported() =>
        Assert.Contains("get_weather", WithFirstCase(Case("x") with { ForbiddenTools = ["get_weather"] }));

    [Fact]
    public void AToolThatIsExpectedAndForbidden_IsReported() =>
        Assert.Contains("both expected and forbidden", WithFirstCase(Case("x") with { ForbiddenTools = [DirectTool] }));

    [Theory]
    [InlineData("warehouse", true, "'warehouse' is not a known source")]
    [InlineData("inventory", false, "needs fixtures")]
    public void AnIncompleteSource_MustBeKnownAndNeedsFixtures(string source, bool fixtures, string expected) =>
        Assert.Contains(expected, WithFirstCase(Case("x") with { IncompleteSources = [source], NeedsFixtures = fixtures }));

    [Fact]
    public void ABlankForbiddenText_IsReported() =>
        Assert.Contains("mustNotContain", WithFirstCase(Case("x") with { MustNotContain = [" "] }));

    [Fact]
    public void MoreThanSeventyCases_AreReported()
    {
        var cases = ValidDatasetPadded();
        while (cases.Count <= 70)
        {
            cases.Add(Case($"more-{cases.Count}"));
        }

        Assert.Contains("71 case(s); expected between 20 and 70", Messages(cases));
    }

    [Fact]
    public void MoreThanEightyChats_AreReported()
    {
        var cases = ValidDatasetPadded();
        for (var i = 0; i < 12; i++)
        {
            cases.Add(Conversation($"talk-{i}", Turn(), Turn(), Turn()));
        }

        Assert.Contains("82 chats; at most 80", Messages(cases));
    }

    [Fact]
    public void AToolThatOnlyALaterTurnExpects_IsCovered()
    {
        var cases = ValidDatasetPadded().Where(c => c.ExpectedTool != SagaTool).ToList();
        cases.Add(Conversation("talk", Turn(), Turn(SagaTool, "Saga")));

        Assert.DoesNotContain(SagaTool, Messages(cases));
    }

    [Theory]
    [InlineData("list-", 5)]
    [InlineData("edge-", 10)]
    [InlineData("about-", 3)]
    [InlineData("multi-", 4)]
    [InlineData("incomplete-", 1)]
    [InlineData("hostile-", 1)]
    public void TooFewCasesOfAKind_AreReported(string prefix, int minimum)
    {
        var cases = ValidDatasetPadded();
        cases.Remove(cases.First(c => c.Id!.StartsWith(prefix, StringComparison.Ordinal)));

        Assert.Contains($"{minimum - 1} case(s) with the ID prefix '{prefix}'; at least {minimum}", Messages(cases));
    }

    private static string ShippedFile(string name, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "NexusOps.Evaluation", "Data", name));

    [Fact]
    public void TheShippedCases_AreValid()
    {
        var cases = EvaluationDataset.Load(ShippedFile("eval-cases.json"));

        Assert.Empty(DatasetValidator.Validate(cases));
    }

    [Fact]
    public void TheShippedBaseline_IsValidWhenThereIsOne()
    {
        var path = ShippedFile("baseline.json");
        if (File.Exists(path))
        {
            Assert.Empty(Baseline.Validate(Baseline.Load(path)));
        }
    }
}
