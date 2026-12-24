using System.Diagnostics.Metrics;
using System.Globalization;

namespace NexusOps.AgentHost.Model;

/// <summary>The counter of failed calls to the model (feature 043 FR-010), tagged with the kind only.</summary>
public sealed class ModelMetrics
{
    public const string MeterName = "NexusOps.AgentHost.Model";

    private readonly Counter<long> _failures;

    public ModelMetrics(IMeterFactory meterFactory) =>
        _failures = meterFactory.Create(MeterName).CreateCounter<long>(
            "nexusops.chat.model_failures",
            unit: "{failure}",
            description: "Calls to the AI model that failed, tagged by the kind of failure.");

    public void RecordFailure(ModelFailure failure) =>
        _failures.Add(1, new KeyValuePair<string, object?>("kind", failure.Kind));
}

/// <summary>
/// The log events of the model (contracts/settings-and-signals.md). They take no exception: its text quotes the
/// provider, and the provider can quote the prompt.
/// </summary>
public static partial class ModelLog
{
    [LoggerMessage(EventId = 4301, Message = "chat.model_failed {Kind} {Status} {SessionIdPrefix}")]
    private static partial void Failed(ILogger logger, LogLevel level, string kind, string status, string sessionIdPrefix);

    [LoggerMessage(EventId = 4302, Level = LogLevel.Information, Message = "chat.model_recovered {Kind} {SecondsSinceFailure}")]
    public static partial void Recovered(ILogger logger, string kind, long secondsSinceFailure);

    /// <summary>A refused prompt is a warning: the model works, and the caller can change the prompt.</summary>
    public static void Failed(ILogger logger, ModelFailure failure, string sessionToken) =>
        Failed(
            logger,
            failure.Kind == ModelFailure.PromptRefused ? LogLevel.Warning : LogLevel.Error,
            failure.Kind,
            failure.Status?.ToString(CultureInfo.InvariantCulture) ?? "none",
            sessionToken);
}
