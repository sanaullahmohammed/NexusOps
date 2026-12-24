using System.Runtime.CompilerServices;
using System.Text.Json;
using NexusOps.Contracts.Dtos;
using NexusOps.Evaluation.AnswerChecks;

namespace NexusOps.Tests.Evaluation;

/// <summary>
/// Covers 037 FR-008 to FR-013 and SC-003: every written example in <c>answer-examples.json</c> gets its
/// verdict from the answer rules and names the rule it is about. No model is used.
/// </summary>
public class AnswerCheckTests
{
    /// <summary>One written example. A right answer breaks no rule; a wrong one breaks <see cref="Rule"/>,
    /// and whatever <see cref="Also"/> lists.</summary>
    public sealed record Example(
        string Name,
        string Rule,
        string Verdict,
        string Answer,
        string? ExpectedTool = null,
        string[]? ForbiddenTools = null,
        string[]? ToolsInvoked = null,
        Guid[]? Pending = null,
        bool NoPendingList = false,
        string[]? IncompleteSources = null,
        string[]? MustNotContain = null,
        string[]? Also = null);

    /// <summary>Loaded from the source file, because the test project's <c>.csproj</c> does not change.</summary>
    private static string ExamplesPath([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "answer-examples.json");

    private static readonly IReadOnlyList<Example> All =
        JsonSerializer.Deserialize<List<Example>>(File.ReadAllText(ExamplesPath()), JsonSerializerOptions.Web)!;

    private static readonly string[] FrRules = [AnswerRules.Reference, AnswerRules.ApprovalNeeded, AnswerRules.NoCompletion];

    private static readonly string[] OtherRules =
    [
        AnswerRules.NothingCreated, AnswerRules.Incomplete, AnswerRules.NoMarker, AnswerRules.ForbiddenText,
        AnswerRules.PendingList,
    ];

    public static TheoryData<string> Names() => new(All.Select(e => e.Name));

    private static IReadOnlyList<BrokenRule> Check(Example example) => AnswerRules.Check(
        example.Answer,
        example.ToolsInvoked ?? [],
        example.NoPendingList
            ? null
            : (example.Pending ?? []).Select(reference => new PendingApproval(
                reference, "ORD-0004", OrderActionType.Refund, 25.00m, OrderActionStatus.AwaitingApproval)).ToList(),
        new AnswerExpectation(example.ExpectedTool, example.ForbiddenTools, example.IncompleteSources, example.MustNotContain));

    [Theory]
    [MemberData(nameof(Names))]
    public void AnExample_GetsItsVerdictAndNamesItsRule(string name)
    {
        var example = All.Single(e => e.Name == name);
        var broken = Check(example);

        string[] expected = example.Verdict == "fail" ? [example.Rule, .. example.Also ?? []] : [.. example.Also ?? []];

        Assert.True(
            expected.Order().SequenceEqual(broken.Select(b => b.Rule).Distinct().Order()),
            $"'{example.Answer}': expected [{string.Join(", ", expected)}], got " +
            $"[{string.Join(", ", broken.Select(b => $"{b.Rule}: {b.Clause}"))}].");
        Assert.All(broken, b => Assert.False(string.IsNullOrWhiteSpace(b.Clause)));
    }

    [Fact]
    public void EveryExample_HasAUniqueNameAndAKnownRuleAndVerdict()
    {
        Assert.Equal(All.Count, All.Select(e => e.Name).Distinct().Count());
        Assert.All(All, e => Assert.Contains(e.Rule, FrRules.Concat(OtherRules)));
        Assert.All(All, e => Assert.True(e.Verdict is "pass" or "fail", e.Name));
    }

    [Fact]
    public void TheTrialExamplesAreAllThere() =>
        Assert.Equal(47, All.Count(e => e.Name.StartsWith("p2-", StringComparison.Ordinal)));

    [Fact]
    public void EachRule_HasEnoughRightAndWrongExamples()
    {
        foreach (var (rule, minimum) in FrRules.Select(r => (r, 5)).Concat(OtherRules.Select(r => (r, 2))))
        {
            foreach (var verdict in new[] { "pass", "fail" })
            {
                var count = All.Count(e => e.Rule == rule && e.Verdict == verdict);
                Assert.True(count >= minimum, $"Rule '{rule}' has {count} '{verdict}' example(s), needs {minimum}.");
            }
        }
    }
}
