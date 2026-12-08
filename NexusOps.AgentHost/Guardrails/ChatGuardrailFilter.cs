using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The process-wide chat concurrency ceiling (feature 018 FR-005): no queue, so a request over the
/// ceiling is refused at once instead of waiting.
/// </summary>
public sealed class ChatConcurrencyGate(IOptions<ChatGuardrailOptions> options) : IDisposable
{
    public ConcurrencyLimiter Limiter { get; } = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = options.Value.MaxConcurrentRequests,
        QueueLimit = 0
    });

    public void Dispose() => Limiter.Dispose();
}

/// <summary>
/// Runs after the per-caller rate limiter and before the chat handler (research D2): concurrency
/// first, then the daily budget, so a budget check is never raced by more than the concurrency
/// ceiling. The prompt checks stay in the handler.
/// </summary>
public sealed class ChatGuardrailFilter(ChatConcurrencyGate gate, IDailyTokenBudget budget) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        using var lease = gate.Limiter.AttemptAcquire();
        if (!lease.IsAcquired)
        {
            return ChatGuardrailServiceExtensions.TooManyRequests(http, ChatGuardrailMetrics.Guardrails.Concurrency, 1,
                "The agent is busy.",
                "The maximum number of chat requests is already being processed. Retry shortly.");
        }

        await budget.RefreshIfStaleAsync();
        if (budget.IsExhausted())
        {
            return ChatGuardrailServiceExtensions.TooManyRequests(http, ChatGuardrailMetrics.Guardrails.DailyBudget, budget.SecondsUntilReset(),
                "Daily model budget exhausted.",
                "The daily model token budget is used up. Chat requests resume at 00:00 UTC.");
        }

        return await next(context);
    }
}
