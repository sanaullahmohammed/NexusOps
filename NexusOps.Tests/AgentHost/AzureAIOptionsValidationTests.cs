using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Configuration;

namespace NexusOps.Tests.AgentHost;

/// <summary>Feature 013 FR-001..FR-006: validator rules and the API-key fallback. Hermetic — see <see cref="AzureAITestHost"/>.</summary>
public class AzureAIOptionsValidationTests
{
    private static AzureAIOptions Resolve(params (string Key, string? Value)[] settings)
    {
        using var host = AzureAITestHost.Build(settings);
        return host.Services.GetRequiredService<IOptions<AzureAIOptions>>().Value;
    }

    private static string[] FailuresFor(params (string Key, string? Value)[] settings) =>
        Assert.Throws<OptionsValidationException>(() => Resolve(settings)).Failures.ToArray();

    private static (string, string?)[] With(string key, string? value) =>
        AzureAITestHost.Valid().Select(s => s.Item1 == key ? (key, value) : s).ToArray();

    [Fact]
    public void ValidSettings_AreAccepted()
    {
        var options = Resolve(AzureAITestHost.Valid());

        Assert.Equal("https://example.test/", options.Endpoint);
        Assert.Equal("test-deployment", options.DeploymentName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("Low")]
    [InlineData("medium")]
    [InlineData("HIGH")]
    [InlineData("extrahigh")]
    [InlineData(" low ")]
    public void AReasoningEffort_IsOptional_AndIgnoresCase(string? value) =>
        Resolve([.. AzureAITestHost.Valid(), ("AzureAI:ReasoningEffort", value)]);

    [Theory]
    [InlineData("off")]
    [InlineData("0")]
    [InlineData("none,low")]
    [InlineData("<your-effort>")]
    public void AnUnknownReasoningEffort_IsRefused_NamingTheKeyAndTheValidValues(string value)
    {
        var failure = Assert.Single(FailuresFor([.. AzureAITestHost.Valid(), ("AzureAI:ReasoningEffort", value)]));

        Assert.Contains("AzureAI:ReasoningEffort", failure);
        Assert.Contains("None, Low, Medium, High, ExtraHigh", failure);
    }

    // ---- the time limit of one call (feature 043 FR-028) ----

    [Fact]
    public void TheCallTimeout_Is45SecondsByDefault() =>
        Assert.Equal(45, Resolve(AzureAITestHost.Valid()).CallTimeoutSeconds);

    [Theory]
    [InlineData("5")]
    [InlineData("600")]
    public void TheCallTimeout_IsAcceptedAtItsLimits(string value) =>
        Assert.Equal(int.Parse(value), Resolve([.. AzureAITestHost.Valid(), ("AzureAI:CallTimeoutSeconds", value)]).CallTimeoutSeconds);

    [Theory]
    [InlineData("4")]
    [InlineData("601")]
    [InlineData("0")]
    [InlineData("-1")]
    public void TheCallTimeout_IsRefusedBeyondThem_NamingTheKey(string value) =>
        Assert.Equal("AzureAI:CallTimeoutSeconds must be between 5 and 600.",
            Assert.Single(FailuresFor([.. AzureAITestHost.Valid(), ("AzureAI:CallTimeoutSeconds", value)])));

    [Fact]
    public void ACallTimeoutThatIsNoNumber_IsRefused_NamingTheKey()
    {
        var ex = Assert.ThrowsAny<Exception>(() => Resolve([.. AzureAITestHost.Valid(), ("AzureAI:CallTimeoutSeconds", "long")]));

        Assert.Contains("AzureAI:CallTimeoutSeconds", ex.ToString());
    }

    [Fact]
    public void NoSettings_NamesAllThreeKeysInOneFailure()
    {
        var text = string.Join(" ", FailuresFor());

        Assert.Contains("AzureAI:Endpoint", text);
        Assert.Contains("AzureAI:DeploymentName", text);
        Assert.Contains("AzureAI:ApiKey", text);
    }

    [Theory]
    [InlineData("AzureAI:Endpoint")]
    [InlineData("AzureAI:DeploymentName")]
    [InlineData("AzureAI:ApiKey")]
    public void EachKey_IsRejectedWhenMissingBlankOrPlaceholder(string key)
    {
        foreach (var bad in new[] { null, "", "   ", "<placeholder>", "  <your-value>  " })
        {
            var failures = FailuresFor(With(key, bad));

            var single = Assert.Single(failures);
            Assert.Contains(key, single);
        }
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("ftp://example.test/")]
    [InlineData("file:///etc/hosts")]
    [InlineData("\u00A0https://example.test/\u00A0")]  // NBSP: string.Trim() strips it, System.Uri does not
    public void ANonHttpEndpoint_IsRejected(string endpoint)
    {
        var failure = Assert.Single(FailuresFor(With("AzureAI:Endpoint", endpoint)));

        Assert.Contains("AzureAI:Endpoint", failure);
        Assert.Contains("http", failure);
    }

    [Theory]
    [InlineData("http://localhost:1234/")]
    [InlineData("https://example.test/")]
    [InlineData("  https://example.test/  ")]  // ASCII padding: System.Uri accepts it as given
    public void HttpAndHttpsEndpoints_AreAccepted(string endpoint) =>
        Assert.Equal(endpoint, Resolve(With("AzureAI:Endpoint", endpoint)).Endpoint);

    [Theory]
    [InlineData("https://example.test", "https://example.test/openai/v1/")]
    [InlineData("  https://example.test/  ", "https://example.test/openai/v1/")]
    [InlineData("https://example.test/openai/v1", "https://example.test/openai/v1/")]
    [InlineData("https://example.test/OpenAI/v1/", "https://example.test/OpenAI/v1/")]
    [InlineData("https://gateway.test:8443/team-a/", "https://gateway.test:8443/team-a/openai/v1/")]
    public void TheEndpoint_IsTheResourceOrItsV1Address(string endpoint, string v1) =>
        Assert.Equal(v1, Resolve(With("AzureAI:Endpoint", endpoint)).GetV1Endpoint().AbsoluteUri);

    [Theory]
    [InlineData("https://example.test/openai/v1/responses")]
    [InlineData("https://example.test/openai/responses?api-version=2025-04-01-preview")]
    [InlineData("https://example.test/openai/deployments/x/chat/completions")]
    [InlineData("https://example.test/?api-version=1")]
    [InlineData("https://example.test/openai/v1/#x")]
    public void TheAddressOfOneOperation_IsRefused_InsteadOfFailingEveryChat(string endpoint)
    {
        var failure = Assert.Single(FailuresFor(With("AzureAI:Endpoint", endpoint)));

        Assert.Contains("AzureAI:Endpoint", failure);
        Assert.Contains("/openai/v1", failure);
        Assert.DoesNotContain("example.test", failure);
    }

    [Fact]
    public void AllInvalid_ReportsEveryKeyAtOnce()
    {
        var failures = FailuresFor(
            ("AzureAI:Endpoint", "<your-endpoint>"),
            ("AzureAI:DeploymentName", "<your-deployment>"),
            ("AzureAI:ApiKey", "<your-api-key>"));

        Assert.Equal(3, failures.Length);
    }

    [Fact]
    public void AValueWithBracketsOnlyMidString_IsNotAPlaceholder() =>
        Assert.Equal("dep<1>x", Resolve(With("AzureAI:DeploymentName", "dep<1>x")).DeploymentName);

    [Fact]
    public void FailureMessages_NeverEchoTheApiKeyValue()
    {
        const string secret = "super-secret-key-value";

        var text = string.Join(" ", FailuresFor(
            ("AzureAI:Endpoint", "not a url"),
            ("AzureAI:DeploymentName", ""),
            ("AzureAI:ApiKey", secret + "<")));  // valid key; endpoint/deployment fail

        Assert.DoesNotContain(secret, text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<your-api-key>")]
    [InlineData("<anything>")]
    public void FallbackAlias_SuppliesAMissingOrPlaceholderApiKey(string? configured)
    {
        var options = Resolve(
            ("AzureAI:Endpoint", "https://example.test/"),
            ("AzureAI:DeploymentName", "test-deployment"),
            ("AzureAI:ApiKey", configured),
            ("AZURE_AI_FOUNDRY_API_KEY", "fallback-key-not-real"));

        Assert.Equal("fallback-key-not-real", options.ApiKey);
    }

    [Fact]
    public void ARealConfiguredApiKey_WinsOverTheFallback()
    {
        var options = Resolve(AzureAITestHost.Valid().Append(("AZURE_AI_FOUNDRY_API_KEY", "fallback-key-not-real")).ToArray());

        Assert.Equal("test-key-not-real", options.ApiKey);
    }

    [Fact]
    public void APlaceholderFallbackValue_StillFails()
    {
        var failure = Assert.Single(FailuresFor(
            ("AzureAI:Endpoint", "https://example.test/"),
            ("AzureAI:DeploymentName", "test-deployment"),
            ("AzureAI:ApiKey", "<your-api-key>"),
            ("AZURE_AI_FOUNDRY_API_KEY", "<your-api-key>")));

        Assert.Contains("AzureAI:ApiKey", failure);
    }
}
