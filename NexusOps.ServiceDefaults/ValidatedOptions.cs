using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.Hosting;

public static class ValidatedOptions
{
    /// <summary>
    /// Binds a section to a class whose attributes give the valid ranges, and checks it at the start, so that a
    /// bad value stops the host. Several parts of a service may ask for the same section: only the first call
    /// registers it, so a fault is reported once.
    /// </summary>
    public static IServiceCollection AddValidatedOptions<TOptions>(
        this IServiceCollection services, IConfiguration configuration, string section) where TOptions : class
    {
        if (services.Any(d => d.ServiceType == typeof(IValidateOptions<TOptions>)))
        {
            return services;
        }

        services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        return services;
    }

    /// <summary>The value, or null if it is invalid. Its own check reports that, so a check that only compares with it can be left out.</summary>
    public static TOptions? ValueIfValid<TOptions>(this IOptions<TOptions> options) where TOptions : class
    {
        try
        {
            return options.Value;
        }
        catch (OptionsValidationException)
        {
            return null;
        }
    }
}
