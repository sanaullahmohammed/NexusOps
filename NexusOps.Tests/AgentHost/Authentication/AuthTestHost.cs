using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>
/// A minimal loopback host for the authentication tests (feature 025, research D16): the real
/// <c>AddCallerAuthentication</c> and <c>UseCallerPipeline</c>, and whatever routes the test maps.
/// No model, no Redis, no network beyond 127.0.0.1.
/// </summary>
public sealed class AuthTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    public HttpClient Http { get; }
    public IServiceProvider Services => _app.Services;

    private AuthTestHost(WebApplication app, HttpClient http)
    {
        _app = app;
        Http = http;
    }

    /// <summary>Starts a host on <c>127.0.0.1</c>, port 0.</summary>
    /// <param name="map">Maps the test's routes. It takes the <see cref="WebApplication"/>, so it can call <c>MapDefaultEndpoints()</c>.</param>
    /// <param name="settings">Extra settings, applied after the TestJwt ones, so they override them.</param>
    /// <param name="includeJwtSettings">False leaves <see cref="TestJwt.Settings"/> out, to test startup without them.</param>
    /// <param name="environment">The environment name. Default <c>Production</c>.</param>
    /// <param name="services">Registers more services, after <c>AddCallerAuthentication</c>.</param>
    /// <param name="logging">Adds logging providers.</param>
    public static async Task<AuthTestHost> StartAsync(
        Action<WebApplication>? map = null,
        IDictionary<string, string?>? settings = null,
        bool includeJwtSettings = true,
        string environment = "Production",
        Action<IServiceCollection>? services = null,
        Action<ILoggingBuilder>? logging = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment });
        // Hermetic: no appsettings or environment variables, only the test's settings. The URL is
        // set after clearing, since clearing would otherwise drop it and every host would bind 5000.
        builder.Configuration.Sources.Clear();
        if (includeJwtSettings)
        {
            builder.Configuration.AddInMemoryCollection(TestJwt.Settings());
        }

        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        logging?.Invoke(builder.Logging);

        builder.Services.AddRouting();
        builder.Services.AddCallerAuthentication(builder.Configuration);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseCallerPipeline();
        map?.Invoke(app);
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new AuthTestHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    /// <summary>Sends a request. A null or <see cref="TestCredential.None"/> credential sends no <c>Authorization</c> header.</summary>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, TestCredential? credential = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (credential?.Token is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Http.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.DisposeAsync();
    }
}
