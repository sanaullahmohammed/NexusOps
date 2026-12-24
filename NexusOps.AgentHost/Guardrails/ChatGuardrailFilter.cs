using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Services;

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
public sealed class ChatGuardrailFilter(ChatConcurrencyGate gate, IDailyTokenBudget budget, CallerIdentityFactory callers) : IEndpointFilter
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

        // Behind the chat policy there is always a caller; the endpoint refuses the request if not.
        var caller = callers.FromPrincipal(http.User) is { } identity ? SessionOwner.For(identity) : null;

        await budget.RefreshIfStaleAsync(caller);
        if (budget.IsExhausted())
        {
            return ChatGuardrailServiceExtensions.TooManyRequests(http, ChatGuardrailMetrics.Guardrails.DailyBudget, budget.SecondsUntilReset(),
                "Daily model budget exhausted.",
                "The daily model token budget is used up. Chat requests resume at 00:00 UTC.");
        }

        // Feature 043 (ISSUES.md SEC-7): the shared budget comes first, because it concerns everybody.
        if (caller is not null && budget.IsCallerExhausted(caller))
        {
            return ChatGuardrailServiceExtensions.TooManyRequests(http, ChatGuardrailMetrics.Guardrails.CallerDailyBudget, budget.SecondsUntilReset(),
                "Your daily share of the model budget is used up.",
                "You have used your share of today's model tokens. Your chat requests resume at 00:00 UTC. Other callers are not affected.");
        }

        return await next(context);
    }
}
