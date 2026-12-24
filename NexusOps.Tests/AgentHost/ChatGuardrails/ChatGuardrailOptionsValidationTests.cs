using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Guardrails;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US4 (FR-009/FR-010, SC-006): every invalid guardrail setting stops startup and is
/// named — all at once — and no configuration at all starts with the defaults.
/// </summary>
public class ChatGuardrailOptionsValidationTests
{
    private static readonly ChatGuardrailOptionsValidator Validator = new();

    private static IReadOnlyList<string> Failures(ChatGuardrailOptions options) =>
        Validator.Validate(null, options).Failures?.ToList() ?? [];

    public static TheoryData<string> NumericKeys =>
        ["MaxPromptLength", "PerCallerPermitLimit", "PerCallerWindowSeconds", "MaxConcurrentRequests", "DailyTokenLimit"];

    private static ChatGuardrailOptions With(string key, long value)
    {
        var options = new ChatGuardrailOptions();
        var property = typeof(ChatGuardrailOptions).GetProperty(key)!;
        property.SetValue(options, Convert.ChangeType(value, property.PropertyType));
        return options;
    }

    [Fact]
    public void TheDefaults_AreValid() => Assert.Empty(Failures(new ChatGuardrailOptions()));

    [Theory]
    [MemberData(nameof(NumericKeys))]
    public void AZeroOrNegativeValue_IsNamed(string key)
    {
        foreach (var value in new long[] { 0, -1 })
        {
            var failure = Assert.Single(Failures(With(key, value)));
            Assert.Equal($"ChatGuardrails:{key} must be greater than zero.", failure);
        }
    }

    // ---- a caller's share (feature 043) ----

    [Theory]
    [InlineData(1_000_000, 500_000)]
    [InlineData(100, 50)]
    [InlineData(3, 1)]
    [InlineData(1, 1)]
    public void WithoutASetting_TheShareIsHalfOfTheSharedBudget_AndAtLeastOne(long limit, long expected)
    {
        var options = new ChatGuardrailOptions { DailyTokenLimit = limit };

        Assert.Equal(expected, options.CallerShare);
        Assert.Empty(Failures(options));
    }

    [Fact]
    public void TheDefaultShare_HoldsOneFullEvaluation() =>
        // The recorded full evaluation of feature 037 used 368,946 tokens under one caller (FR-025).
        Assert.True(new ChatGuardrailOptions().CallerShare > 368_946);

    [Theory]
    [InlineData(1)]
    [InlineData(999)]
    [InlineData(1000)]
    public void AShareUpToTheSharedBudget_IsAccepted_AndUsed(long share)
    {
        var options = new ChatGuardrailOptions { DailyTokenLimit = 1000, PerCallerDailyTokenLimit = share };

        Assert.Empty(Failures(options));
        Assert.Equal(share, options.CallerShare);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AShareOfZeroOrLess_IsNamed(long share) =>
        Assert.Equal("ChatGuardrails:PerCallerDailyTokenLimit must be greater than zero.",
            Assert.Single(Failures(new ChatGuardrailOptions { PerCallerDailyTokenLimit = share })));

    [Fact]
    public void AShareAboveTheSharedBudget_IsRefused_NamingBothKeys() =>
        Assert.Equal("ChatGuardrails:DailyTokenLimit must be at least ChatGuardrails:PerCallerDailyTokenLimit.",
            Assert.Single(Failures(new ChatGuardrailOptions { DailyTokenLimit = 1000, PerCallerDailyTokenLimit = 1001 })));

    [Fact]
    public async Task AShareThatIsNoNumber_StopsTheStart_AndIsNamed()
    {
        using var host = BuildHost(("ChatGuardrails:PerCallerDailyTokenLimit", "half"));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.Contains("ChatGuardrails:PerCallerDailyTokenLimit", ex.ToString());
    }

    [Fact]
    public void EveryInvalidKey_IsReportedAtOnce()
    {
        var options = new ChatGuardrailOptions
        {
            MaxPromptLength = 0,
            PerCallerPermitLimit = 0,
            PerCallerWindowSeconds = 0,
            MaxConcurrentRequests = 0,
            DailyTokenLimit = 0
        };

        Assert.Equal(5, Failures(options).Count);
    }

    [Fact]
    public void InvalidTrustedProxies_AreNamedByIndex_ValidOnesAreAccepted()
    {
        var options = new ChatGuardrailOptions { TrustedProxies = ["10.0.0.1", "not-an-ip", "10.0.0.0/8", "300.1.1.1/8", "::1", "fd00::/8"] };

        var failures = Failures(options);

        Assert.Equal(2, failures.Count);
        Assert.Contains("ChatGuardrails:TrustedProxies:1 must be an IP address or a CIDR network (e.g. 10.0.0.0/8).", failures);
        Assert.Contains("ChatGuardrails:TrustedProxies:3 must be an IP address or a CIDR network (e.g. 10.0.0.0/8).", failures);
    }

    [Fact]
    public async Task AHostWithAnInvalidSetting_RefusesToStart()
    {
        using var host = BuildHost(("ChatGuardrails:MaxConcurrentRequests", "0"), ("ChatGuardrails:TrustedProxies:0", "nope"));

        var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        var text = string.Join(" ", ex.Failures);
        Assert.Contains("ChatGuardrails:MaxConcurrentRequests", text);
        Assert.Contains("ChatGuardrails:TrustedProxies:0", text);
    }

    [Fact]
    public async Task AHostWithNoGuardrailSettings_StartsWithTheDefaults()
    {
        using var host = BuildHost();

        await host.StartAsync();
        var options = host.Services.GetRequiredService<IOptions<ChatGuardrailOptions>>().Value;
        Assert.Equal(4000, options.MaxPromptLength);
        Assert.Equal(1_000_000, options.DailyTokenLimit);
        await host.StopAsync();
    }

    private static IHost BuildHost(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)));
        builder.Services.AddChatGuardrails(builder.Configuration);
        return builder.Build();
    }
}
