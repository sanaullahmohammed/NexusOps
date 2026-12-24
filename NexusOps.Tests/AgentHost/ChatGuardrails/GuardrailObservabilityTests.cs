using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 018 US4 (FR-011/FR-012): each guardrail's refusal is counted under its own tag and logged
/// with a caller token — never with the prompt or the raw caller address — and token usage is
/// visible as a counter and a gauge.
/// </summary>
public class GuardrailObservabilityTests
{
    private const string Caller = "203.0.113.1";
    private const string SecretPrompt = "SECRET-PROMPT-TEXT-that-must-never-be-logged";

    /// <summary>
    /// Collects this host's guardrail measurements only. Each host has its own IMeterFactory, which
    /// is the meter's scope, so hosts in parallel test classes never pollute the counts.
    /// </summary>
    private sealed class Measurements : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Lock _lock = new();
        public List<(string Instrument, long Value, string? Guardrail)> Recorded { get; } = [];

        public Measurements(ChatGuardrailTestHost host)
        {
            var scope = host.Services.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == ChatGuardrailMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                string? guardrail = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "guardrail") guardrail = tag.Value as string;
                }
                lock (_lock) { Recorded.Add((instrument.Name, value, guardrail)); }
            });
            _listener.Start();
        }

        public void Observe() => _listener.RecordObservableInstruments();

        public int Rejections(string guardrail)
        {
            lock (_lock) { return Recorded.Count(r => r.Instrument == "nexusops.chat.guardrail.rejections" && r.Guardrail == guardrail); }
        }

        public long Last(string instrument)
        {
            lock (_lock) { return Recorded.Last(r => r.Instrument == instrument).Value; }
        }

        public void Dispose() => _listener.Dispose();
    }

    private static Dictionary<string, string?> Settings(params (string Key, string Value)[] extra)
    {
        var settings = new Dictionary<string, string?> { ["ChatGuardrails:TrustedProxies:0"] = "127.0.0.1" };
        foreach (var (key, value) in extra) settings[$"ChatGuardrails:{key}"] = value;
        return settings;
    }

    private static void AssertNothingSensitiveLogged(CapturingLoggerProvider logs)
    {
        foreach (var entry in logs.Entries)
        {
            var text = entry.Message + string.Join(" ", entry.State.Select(kv => $"{kv.Key}={kv.Value}"));
            Assert.DoesNotContain(SecretPrompt, text);
            Assert.DoesNotContain(Caller, text);
            Assert.DoesNotContain("alice", text);
            Assert.DoesNotContain("dotnet-user-jwts", text);
            Assert.DoesNotContain("eyJ", text);
        }
    }

    private static void AssertRejectionLogged(CapturingLoggerProvider logs, string guardrail)
    {
        var entry = Assert.Single(logs.Named($"chat_guardrail.rejected {guardrail} "));
        var token = entry.State.Single(kv => kv.Key == "CallerToken").Value as string;
        Assert.Equal(PrincipalLogToken.For(TestCallers.Alice), token);
    }

    [Theory]
    [InlineData(ChatGuardrailMetrics.Guardrails.PromptLength)]
    [InlineData(ChatGuardrailMetrics.Guardrails.PerCaller)]
    [InlineData(ChatGuardrailMetrics.Guardrails.Concurrency)]
    [InlineData(ChatGuardrailMetrics.Guardrails.DailyBudget)]
    [InlineData(ChatGuardrailMetrics.Guardrails.CallerDailyBudget)]
    public async Task EachGuardrail_IsCountedUnderItsTag_AndLoggedWithoutPromptOrAddress(string guardrail)
    {
        var logs = new CapturingLoggerProvider();
        var tally = new FakeTokenTallyStore();
        var settings = guardrail switch
        {
            ChatGuardrailMetrics.Guardrails.PromptLength => Settings(("MaxPromptLength", "10")),
            ChatGuardrailMetrics.Guardrails.PerCaller => Settings(("PerCallerPermitLimit", "1")),
            ChatGuardrailMetrics.Guardrails.Concurrency => Settings(("MaxConcurrentRequests", "1")),
            _ => Settings(("DailyTokenLimit", "100"))
        };
        if (guardrail == ChatGuardrailMetrics.Guardrails.DailyBudget)
        {
            tally.Set(DateOnly.FromDateTime(ChatGuardrailTestHost.DefaultNow.UtcDateTime), 100);
        }
        if (guardrail == ChatGuardrailMetrics.Guardrails.CallerDailyBudget)
        {
            tally.Set(DateOnly.FromDateTime(ChatGuardrailTestHost.DefaultNow.UtcDateTime), SessionOwner.For(TestCallers.Alice), 50);
        }
        await using var host = await ChatGuardrailTestHost.StartAsync(settings, tally: tally, logging: l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        using var measurements = new Measurements(host);

        HttpResponseMessage refused;
        switch (guardrail)
        {
            case ChatGuardrailMetrics.Guardrails.PromptLength:
                refused = await host.PostChatAsync(SecretPrompt, Caller);
                break;
            case ChatGuardrailMetrics.Guardrails.PerCaller:
                await host.PostChatAsync(SecretPrompt[..10], Caller);
                refused = await host.PostChatAsync(SecretPrompt, Caller);
                break;
            case ChatGuardrailMetrics.Guardrails.Concurrency:
                host.Agent.Hold();
                var held = host.PostChatAsync(SecretPrompt, Caller);
                while (host.Agent.Waiting == 0) await Task.Delay(10);
                refused = await host.PostChatAsync(SecretPrompt, Caller);
                host.Agent.Release();
                await held;
                break;
            default:
                refused = await host.PostChatAsync(SecretPrompt, Caller);
                break;
        }

        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        Assert.Equal(1, measurements.Rejections(guardrail));
        AssertRejectionLogged(logs, guardrail);
        AssertNothingSensitiveLogged(logs);
    }

    [Fact]
    public async Task ChargedTokens_AreCounted_AndTodaysTotalIsAGauge()
    {
        var tally = new FakeTokenTallyStore();
        tally.Set(DateOnly.FromDateTime(ChatGuardrailTestHost.DefaultNow.UtcDateTime), 1000);
        await using var host = await ChatGuardrailTestHost.StartAsync(Settings(), tally: tally);
        using var measurements = new Measurements(host);
        var budget = host.Services.GetRequiredService<IDailyTokenBudget>();

        await budget.RecordAsync(123, SessionOwner.For(TestCallers.Alice));
        measurements.Observe();

        Assert.Equal(123, measurements.Last("nexusops.chat.tokens"));
        Assert.Equal(1123, measurements.Last("nexusops.chat.tokens.today"));
    }
}
