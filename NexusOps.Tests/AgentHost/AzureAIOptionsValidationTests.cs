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
