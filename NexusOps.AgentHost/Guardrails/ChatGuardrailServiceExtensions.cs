using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Wires the chat cost guardrails (feature 018, ISSUES.md SEC-3). Three calls cover it:
/// <see cref="AddChatGuardrails"/> on the services, <see cref="UseChatGuardrails"/> on the
/// pipeline, and <see cref="WithChatGuardrails"/> on the chat route group only — never on
/// <c>/health</c>, <c>/alive</c>, or the approval endpoints (FR-013).
/// </summary>
public static class ChatGuardrailServiceExtensions
{
    /// <summary>The rate-limiter policy holding the per-caller allowance (research D1).</summary>
    public const string PerCallerPolicy = "chat-per-caller";

    public static IServiceCollection AddChatGuardrails(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ChatGuardrailOptions>()
            .Bind(configuration.GetSection(ChatGuardrailOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ChatGuardrailOptions>, ChatGuardrailOptionsValidator>());

        services.AddMetrics();
        services.AddSingleton<ChatGuardrailMetrics>();

        // D2/D4: the concurrency gate and the shared daily budget. TryAdd, so tests can supply a
        // fake tally and clock; production uses Redis and the system clock.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITokenTallyStore, RedisTokenTallyStore>();
        services.TryAddSingleton<IDailyTokenBudget, DailyTokenBudget>();
        services.AddSingleton<ChatConcurrencyGate>();

        // D1: per-caller fixed window, scoped to the chat group by policy name. Options come from
        // the validated guardrail settings, so they are configured through the options pipeline
        // rather than read from configuration a second time.
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<ChatGuardrailOptions>>((limiter, guardrails) =>
            {
                var settings = guardrails.Value;
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.AddPolicy(PerCallerPolicy, context =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? CallerLogToken.Unknown,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = settings.PerCallerPermitLimit,
                            Window = TimeSpan.FromSeconds(settings.PerCallerWindowSeconds),
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
                limiter.OnRejected = (rejected, _) =>
                {
                    var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
                        ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))
                        : settings.PerCallerWindowSeconds;
                    return new ValueTask(TooManyRequests(
                        rejected.HttpContext,
                        ChatGuardrailMetrics.Guardrails.PerCaller,
                        retryAfter,
                        "Too many chat requests.",
                        $"This caller has used its {settings.PerCallerPermitLimit} requests for the current {settings.PerCallerWindowSeconds}-second window. Retry after the interval in the Retry-After header.")
                        .ExecuteAsync(rejected.HttpContext));
                };
            });

        // D6: only configured proxies may supply the caller's address (FR-004). Two framework
        // behaviours make this subtler than it looks:
        //  - the defaults trust loopback (127.0.0.0/8 and ::1), so they are cleared;
        //  - with BOTH lists empty the middleware trusts EVERY sender (verified on .NET 10), so an
        //    empty TrustedProxies must switch header processing off entirely, not just clear lists.
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ChatGuardrailOptions>>((forwarded, guardrails) =>
            {
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear();
                forwarded.ForwardLimit = 1;
                forwarded.ForwardedHeaders = guardrails.Value.TrustedProxies.Length == 0
                    ? ForwardedHeaders.None
                    : ForwardedHeaders.XForwardedFor;
                foreach (var entry in guardrails.Value.TrustedProxies)
                {
                    if (IPAddress.TryParse(entry, out var address))
                    {
                        forwarded.KnownProxies.Add(address);
                    }
                    else if (System.Net.IPNetwork.TryParse(entry, out var network))
                    {
                        forwarded.KnownIPNetworks.Add(network);
                    }
                }
            });

        return services;
    }

    /// <summary>Adds forwarded-address handling, then the rate limiter. Call before mapping endpoints.</summary>
    public static WebApplication UseChatGuardrails(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseRateLimiter();
        return app;
    }

    /// <summary>Applies every chat guardrail to <paramref name="group"/>, which should be the chat group only.</summary>
    public static RouteGroupBuilder WithChatGuardrails(this RouteGroupBuilder group)
    {
        group.RequireRateLimiting(PerCallerPolicy);
        group.AddEndpointFilter<ChatGuardrailFilter>();
        return group;
    }

    /// <summary>
    /// A guardrail's 429 (contracts/chat-guardrail-responses.md): records the refusal in the log and
    /// the rejection counter, sets a whole-second Retry-After, and returns the ProblemDetails body.
    /// </summary>
    internal static IResult TooManyRequests(HttpContext context, string guardrail, int retryAfterSeconds, string title, string detail)
    {
        ChatGuardrailLog.Refuse(context, guardrail);
        context.Response.Headers.RetryAfter = Math.Max(1, retryAfterSeconds).ToString(CultureInfo.InvariantCulture);
        return Results.Problem(title: title, detail: detail, statusCode: StatusCodes.Status429TooManyRequests);
    }
}
