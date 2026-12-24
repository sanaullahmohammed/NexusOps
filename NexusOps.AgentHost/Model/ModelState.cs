using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace NexusOps.AgentHost.Model;

/// <summary>
/// Whether the model works, as this process's own calls have shown (feature 043 FR-012, FR-013). Nothing here
/// calls the provider.
/// </summary>
public sealed class ModelState(TimeProvider clock)
{
    /// <summary>
    /// How long a failure counts for the health if no further call is made. Without chats nobody knows more, and
    /// one old failure must not count forever.
    /// </summary>
    public static readonly TimeSpan FailureCountsFor = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private ModelFailure? _lastFailure;
    private DateTimeOffset _failedAt;

    /// <summary>A call failed. A prompt that was refused changes nothing: one caller's prompt must not make the service look broken.</summary>
    public void Failed(ModelFailure failure)
    {
        if (failure.Kind == ModelFailure.PromptRefused)
        {
            return;
        }

        lock (_lock)
        {
            _lastFailure = failure;
            _failedAt = clock.GetUtcNow();
        }
    }

    /// <summary>A call succeeded. If the one before it had failed, returns that failure and its age, once.</summary>
    public (ModelFailure Failure, TimeSpan Age)? Succeeded()
    {
        lock (_lock)
        {
            if (_lastFailure is not { } failure)
            {
                return null;
            }

            _lastFailure = null;
            return (failure, clock.GetUtcNow() - _failedAt);
        }
    }

    /// <summary>The last failure, if it still counts for the health.</summary>
    public ModelFailure? Current()
    {
        lock (_lock)
        {
            return _lastFailure is not null && clock.GetUtcNow() - _failedAt < FailureCountsFor ? _lastFailure : null;
        }
    }
}

/// <summary>
/// Reports <see cref="ModelState"/> as part of <c>/health</c>. It is never worse than degraded, which answers
/// 200: approvals work without the model, so the service must stay reachable.
/// </summary>
public sealed class ModelHealthCheck(ModelState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(state.Current() is { } failure
            ? HealthCheckResult.Degraded($"The last call to the model failed ({failure.Kind}).")
            : HealthCheckResult.Healthy());
}
