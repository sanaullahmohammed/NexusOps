using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>Feature 025 FR-004, SC-007: bad authentication settings stop startup, every fault named by its key.</summary>
public class CallerAuthenticationOptionsValidationTests
{
    private const string B = "Authentication:Schemes:Bearer";

    private static string Validate(IDictionary<string, string?> settings, CallerAuthenticationOptions? options = null)
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var result = new CallerAuthenticationOptionsValidator(configuration).Validate(null, options ?? new CallerAuthenticationOptions());
        return result.Failed ? result.FailureMessage : "";
    }

    private static Dictionary<string, string?> Production() => new()
    {
        [$"{B}:Authority"] = "https://login.example.com/realms/ops",
        [$"{B}:ValidAudiences:0"] = "nexusops-agent-host"
    };

    private static Dictionary<string, string?> Local() => TestJwt.Settings();

    [Fact]
    public void TheTestJwtShape_Passes() => Assert.Equal("", Validate(Local()));

    [Fact]
    public void AnAuthorityOnlyProductionShape_Passes() => Assert.Equal("", Validate(Production()));

    [Fact]
    public void ValidAudienceAndValidIssuers_AreAcceptedInPlaceOfTheOtherForms()
    {
        var settings = Local();
        settings.Remove($"{B}:ValidAudiences:0");
        settings.Remove($"{B}:ValidIssuer");
        settings[$"{B}:ValidAudience"] = "nexusops-agent-host";
        settings[$"{B}:ValidIssuers:0"] = TestJwt.Issuer;

        Assert.Equal("", Validate(settings));
    }

    [Fact]
    public void NoAudience_IsNamed()
    {
        var settings = Production();
        settings.Remove($"{B}:ValidAudiences:0");

        Assert.Contains($"{B}:ValidAudiences", Validate(settings));
    }

    [Fact]
    public void NeitherAuthorityNorSigningKeys_NamesTheSectionAndTheLocalCommand()
    {
        var message = Validate(new Dictionary<string, string?> { [$"{B}:ValidAudiences:0"] = "a" });

        Assert.Contains(B, message);
        Assert.Contains("dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host", message);
    }

    [Fact]
    public void BothAuthorityAndSigningKeys_IsRefused()
    {
        var settings = Local();
        settings[$"{B}:Authority"] = "https://login.example.com";

        Assert.Contains("not both", Validate(settings));
    }

    [Fact]
    public void AnAuthorityOfTheFormPlaceholder_CountsAsMissing()
    {
        var settings = Production();
        settings[$"{B}:Authority"] = "<your-authority>";

        Assert.Contains("needs Authority", Validate(settings));
    }

    [Fact]
    public void AnHttpAuthority_IsRefused_UnlessRequireHttpsMetadataIsFalse()
    {
        var settings = Production();
        settings[$"{B}:Authority"] = "http://login.example.com";
        Assert.Contains($"{B}:Authority", Validate(settings));

        settings[$"{B}:RequireHttpsMetadata"] = "false";
        Assert.Equal("", Validate(settings));
    }

    [Fact]
    public void ANotAbsoluteAuthority_IsRefused()
    {
        var settings = Production();
        settings[$"{B}:Authority"] = "login.example.com";

        Assert.Contains($"{B}:Authority", Validate(settings));
    }

    [Fact]
    public void AnHttpMetadataAddress_IsRefused_UnlessRequireHttpsMetadataIsFalse()
    {
        var settings = Production();
        settings[$"{B}:MetadataAddress"] = "http://login.example.com/.well-known/openid-configuration";
        Assert.Contains($"{B}:MetadataAddress", Validate(settings));

        settings[$"{B}:RequireHttpsMetadata"] = "false";
        Assert.Equal("", Validate(settings));
    }

    [Fact]
    public void ASigningKeyWithoutAnIssuer_IsNamedByIndex()
    {
        var settings = Local();
        settings.Remove($"{B}:SigningKeys:0:Issuer");

        Assert.Contains($"{B}:SigningKeys:0", Validate(settings));
    }

    [Fact]
    public void ASigningKeyWithANonBase64Value_IsNamed_AndTheValueIsNeverEchoed()
    {
        var settings = Local();
        settings[$"{B}:SigningKeys:0:Value"] = "not base64 !!! SECRET-KEY-MATERIAL";

        var message = Validate(settings);

        Assert.Contains($"{B}:SigningKeys:0", message);
        Assert.DoesNotContain("SECRET-KEY-MATERIAL", message);
    }

    [Fact]
    public void SigningKeysWithoutAValidIssuer_IsNamed()
    {
        var settings = Local();
        settings.Remove($"{B}:ValidIssuer");

        Assert.Contains($"{B}:ValidIssuer", Validate(settings));
    }

    [Fact]
    public void AKeyIssuerNotAmongTheValidIssuers_IsNamed()
    {
        var settings = Local();
        settings[$"{B}:SigningKeys:0:Issuer"] = "someone-else";

        Assert.Contains($"{B}:SigningKeys:0:Issuer", Validate(settings));
    }

    [Theory]
    [InlineData(nameof(CallerAuthenticationOptions.SubjectClaimType))]
    [InlineData(nameof(CallerAuthenticationOptions.NameClaimType))]
    [InlineData(nameof(CallerAuthenticationOptions.RoleClaimType))]
    [InlineData(nameof(CallerAuthenticationOptions.ChatRole))]
    [InlineData(nameof(CallerAuthenticationOptions.ApproverRole))]
    public void ABlankOrPlaceholderCallerKey_IsNamed(string key)
    {
        foreach (var bad in new[] { "", "  ", "<your-value>" })
        {
            var options = new CallerAuthenticationOptions();
            typeof(CallerAuthenticationOptions).GetProperty(key)!.SetValue(options, bad);

            Assert.Contains($"CallerAuthentication:{key}", Validate(Local(), options));
        }
    }

    [Fact]
    public void SeveralFaults_AreReportedInOneFailure()
    {
        var message = Validate(new Dictionary<string, string?>(), new CallerAuthenticationOptions { ChatRole = "" });

        Assert.Contains($"{B}:ValidAudiences", message);
        Assert.Contains($"{B} needs Authority", message);
        Assert.Contains("CallerAuthentication:ChatRole", message);
    }

    [Fact]
    public async Task AHostWithoutTheAuthenticationSection_FailsToStart_WithTheLocalCommand()
    {
        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => AuthTestHost.StartAsync(includeJwtSettings: false));

        Assert.Contains("Authentication:Schemes:Bearer", ex.Message);
        Assert.Contains("dotnet user-jwts create --project NexusOps.AgentHost --audience nexusops-agent-host", ex.Message);
    }
}
