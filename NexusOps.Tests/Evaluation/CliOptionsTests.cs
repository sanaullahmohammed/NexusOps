using NexusOps.Evaluation;

namespace NexusOps.Tests.Evaluation;

/// <summary>
/// Covers 007 FR-020/FR-021's real intent: an unrecognized or malformed flag must be a loud
/// usage error, never a silent fall-through to live mode — which would report itself as
/// "skipped" and exit 0, turning CI's `--validate-only` step into a no-op the moment the flag is
/// mistyped or renamed.
/// </summary>
public class CliOptionsTests
{
    [Fact]
    public void ValidateOnlyFlag_IsRecognized()
    {
        var options = CliOptions.Parse(["--validate-only"]);

        Assert.True(options.ValidateOnly);
    }

    [Fact]
    public void NoFlags_DefaultsToLiveMode()
    {
        var options = CliOptions.Parse([]);

        Assert.False(options.ValidateOnly);
    }

    [Fact]
    public void DatasetFlag_OverridesTheDefaultPath()
    {
        var options = CliOptions.Parse(["--dataset", "/tmp/custom.json"]);

        Assert.Equal("/tmp/custom.json", options.DatasetPath);
    }

    [Fact]
    public void BaseUrlFlag_OverridesTheDefault()
    {
        var options = CliOptions.Parse(["--base-url", "http://example.invalid"]);

        Assert.Equal("http://example.invalid", options.BaseUrl);
    }

    [Theory]
    [InlineData("--validte-only")]   // the exact typo this class exists to catch
    [InlineData("--Validate-Only")]
    [InlineData("--help")]
    public void AnUnrecognizedFlag_ThrowsRatherThanSilentlyFallingThroughToLiveMode(string typo)
    {
        var ex = Assert.Throws<CliUsageException>(() => CliOptions.Parse([typo]));

        Assert.Contains(typo, ex.Message);
    }

    [Fact]
    public void DatasetFlagAsTheFinalArgument_ThrowsRatherThanSilentlyKeepingTheDefault()
    {
        var ex = Assert.Throws<CliUsageException>(() => CliOptions.Parse(["--dataset"]));

        Assert.Contains("--dataset", ex.Message);
    }

    [Fact]
    public void BaseUrlFlagAsTheFinalArgument_ThrowsRatherThanSilentlyKeepingTheDefault()
    {
        var ex = Assert.Throws<CliUsageException>(() => CliOptions.Parse(["--base-url"]));

        Assert.Contains("--base-url", ex.Message);
    }

    [Fact]
    public void WithFixtures_IsOffUnlessTheFlagIsGiven()
    {
        Assert.False(CliOptions.Parse([]).WithFixtures);
        Assert.True(CliOptions.Parse(["--with-fixtures"]).WithFixtures);
    }

    [Fact]
    public void ChatTimeout_Is60SecondsUnlessItIsGiven()
    {
        Assert.Equal(60, CliOptions.Parse([]).ChatTimeoutSeconds);
        Assert.Equal(1, CliOptions.Parse(["--chat-timeout", "1"]).ChatTimeoutSeconds);
        Assert.Equal(600, CliOptions.Parse(["--chat-timeout", "600"]).ChatTimeoutSeconds);
        Assert.Contains("--chat-timeout", CliOptions.SupportedFlags);
    }

    [Fact]
    public void Cases_AreSplitAtCommas()
    {
        var options = CliOptions.Parse(["--cases", "list-01, edge-01,list-01,"]);

        Assert.Equal(["list-01", "edge-01"], options.CaseIds);
    }

    [Fact]
    public void RecordBaseline_TakesAPathAndAModel()
    {
        var options = CliOptions.Parse(["--record-baseline", "out.json", "--model", "model-x"]);

        Assert.Equal("out.json", options.RecordBaselinePath);
        Assert.Equal("model-x", options.Model);
    }

    [Theory]
    [InlineData("--record-baseline", "out.json")]                                  // no model
    [InlineData("--record-baseline", "out.json", "--model", " ")]                  // a blank model
    [InlineData("--model", "model-x")]                                             // a model for nothing
    [InlineData("--record-baseline", "out.json", "--model", "m", "--cases", "a")]  // not a full run
    [InlineData("--record-baseline", "out.json", "--model", "m", "--validate-only")] // nothing is run
    [InlineData("--cases", " , ")]
    [InlineData("--cases")]
    [InlineData("--record-baseline")]
    [InlineData("--model")]
    [InlineData("--chat-timeout")]
    [InlineData("--chat-timeout", "0")]
    [InlineData("--chat-timeout", "601")]
    [InlineData("--chat-timeout", "1.5")]
    [InlineData("--chat-timeout", "long")]
    public void AFlagCombinationThatCannotBeHonoured_IsWrongUsage(params string[] args) =>
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(args));
}
