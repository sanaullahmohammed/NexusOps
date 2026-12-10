using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// Wires caller authentication (feature 025). <see cref="AddCallerAuthentication"/> on the services
/// and <see cref="UseCallerPipeline"/> on the pipeline; the two route groups opt in with
/// <c>RequireAuthorization</c>. There is deliberately no fallback policy (FR-003), so
/// <c>/health</c>, <c>/alive</c> and the development-only OpenAPI routes stay anonymous.
/// </summary>
public static class CallerAuthenticationExtensions
{
    public static IServiceCollection AddCallerAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // The framework binds Authentication:Schemes:Bearer by itself (research D1).
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Configured through the options pipeline, after AddJwtBearer, so these run after the
        // framework's own binding of the section and are not overwritten by it (research D2).
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<CallerAuthenticationOptions>>((jwt, caller) =>
            {
                // The default renames "sub" to a long URI, so FindFirst("sub") would be null (E5).
                jwt.MapInboundClaims = false;

                // The default tells the caller WHY a token failed ("The issuer 'x' is invalid",
                // "The token expired at ..."). FR-002 wants one identical 401 for every invalid
                // credential, which is what false gives (E1).
                jwt.IncludeErrorDetails = false;

                var settings = caller.Value;
                jwt.TokenValidationParameters.RoleClaimType = settings.RoleClaimType;
                jwt.TokenValidationParameters.NameClaimType = settings.NameClaimType;

                // A token that names no subject cannot be attributed, so it is not a credential this
                // service accepts: the same 401 as any other invalid token, not a 403 (research D2).
                var previous = jwt.Events.OnTokenValidated;
                jwt.Events.OnTokenValidated = async context =>
                {
                    await previous(context);
                    if (string.IsNullOrWhiteSpace(context.Principal?.FindFirst(caller.Value.SubjectClaimType)?.Value))
                    {
                        context.Fail("The token carries no subject.");
                    }
                };
            });

        services.AddAuthorization();
        services.AddOptions<AuthorizationOptions>()
            .Configure<IOptions<CallerAuthenticationOptions>>((authorization, caller) =>
            {
                var settings = caller.Value;
                authorization.AddPolicy(CallerAuthenticationOptions.ChatPolicy, policy =>
                    policy.RequireAuthenticatedUser().RequireRole(settings.ChatRole));
                authorization.AddPolicy(CallerAuthenticationOptions.ApproverPolicy, policy =>
                    policy.RequireAuthenticatedUser().RequireRole(settings.ApproverRole));
                // No FallbackPolicy: anonymous endpoints stay anonymous (FR-003).
            });

        services.AddOptions<CallerAuthenticationOptions>()
            .Bind(configuration.GetSection(CallerAuthenticationOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CallerAuthenticationOptions>, CallerAuthenticationOptionsValidator>());

        services.TryAddSingleton<CallerIdentityFactory>();

        // UseRateLimiter refuses to run without the limiter's services, and a host that maps only
        // the approval endpoints would otherwise have none. Harmless beside AddChatGuardrails' own call.
        services.AddRateLimiter(_ => { });

        return services;
    }

    /// <summary>
    /// The one place the caller-facing middleware order lives (research D6, E3): forwarded headers,
    /// then authentication, then authorization, then the rate limiter, so the limiter partitions on
    /// the authenticated caller and anonymous calls spend nothing. The calls are explicit, because
    /// omitting authentication or authorization makes <c>WebApplication</c> insert them at the very
    /// start of the pipeline, ahead of the forwarded headers.
    /// </summary>
    public static WebApplication UseCallerPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        return app;
    }
}
