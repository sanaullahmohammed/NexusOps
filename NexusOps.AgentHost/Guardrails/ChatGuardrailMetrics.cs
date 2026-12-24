using System.Diagnostics.Metrics;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Metrics for the chat guardrails (feature 018 FR-011/FR-012). Registered with OpenTelemetry in
/// <c>Program.cs</c> via <see cref="MeterName"/>; <c>NexusOps.ServiceDefaults</c> registers no
/// custom meters, so AgentHost adds its own.
/// </summary>
public sealed class ChatGuardrailMetrics
{
    public const string MeterName = "NexusOps.AgentHost.ChatGuardrails";

    /// <summary>Values of the <c>guardrail</c> tag, one per guardrail.</summary>
    public static class Guardrails
    {
        public const string PromptLength = "prompt_length";
        public const string PerCaller = "per_caller";
        public const string Concurrency = "concurrency";
        public const string DailyBudget = "daily_budget";
        public const string CallerDailyBudget = "caller_daily_budget";
    }

    private readonly Meter _meter;
    private readonly Counter<long> _rejections;
    private readonly Counter<long> _tokens;

    public ChatGuardrailMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);
        _rejections = _meter.CreateCounter<long>(
            "nexusops.chat.guardrail.rejections",
            unit: "{request}",
            description: "Chat requests refused by a cost guardrail, tagged by the guardrail that fired.");
        _tokens = _meter.CreateCounter<long>(
            "nexusops.chat.tokens",
            unit: "{token}",
            description: "Model tokens charged to the daily budget by chat requests.");
    }

    public void RecordRejection(string guardrail) =>
        _rejections.Add(1, new KeyValuePair<string, object?>("guardrail", guardrail));

    public void RecordTokens(long tokens) => _tokens.Add(tokens);

    /// <summary>Registers the gauge reporting tokens consumed in the current UTC day.</summary>
    public void ObserveTokensToday(Func<long> tokensToday) =>
        _meter.CreateObservableGauge(
            "nexusops.chat.tokens.today",
            tokensToday,
            unit: "{token}",
            description: "Model tokens consumed in the current UTC day, as this instance sees the shared tally.");
}
