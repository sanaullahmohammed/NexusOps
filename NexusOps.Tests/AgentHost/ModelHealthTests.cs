using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using NexusOps.AgentHost.Model;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 043 US2 (FR-012, FR-013; research D7): the health answer follows the calls of real chats, over the real
/// <c>MapDefaultEndpoints</c>, with a clock that the test moves.
/// </summary>
public class ModelHealthTests
{
    private static readonly (HttpStatusCode, string?) Healthy = (HttpStatusCode.OK, "healthy");
    private static readonly (HttpStatusCode, string?) Degraded = (HttpStatusCode.OK, "degraded");

    [Fact]
    public async Task AFailure_IsDegradedWith200_AndASuccessEndsItAtOnce()
    {
        await using var rig = await ModelRig.StartAsync();
        Assert.Equal(Healthy, await rig.HealthAsync());

        (await rig.ChatAsync("400")).Dispose();
        Assert.Equal(Degraded, await rig.HealthAsync());

        (await rig.ChatAsync("ok")).Dispose();
        Assert.Equal(Healthy, await rig.HealthAsync());
    }

    [Fact]
    public async Task WithoutAnyChat_AFailureStopsCountingAfter5Minutes_AndTheLogStillTellsOfTheRecovery()
    {
        await using var rig = await ModelRig.StartAsync();
        (await rig.ChatAsync("400")).Dispose();

        rig.Host.Clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(Degraded, await rig.HealthAsync());
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(Healthy, await rig.HealthAsync());

        (await rig.ChatAsync("ok")).Dispose();
        Assert.Equal("chat.model_recovered refused 300", Assert.Single(rig.Logs.Named("chat.model_recovered")).Message);
    }

    [Fact]
    public async Task EachFailure_StartsThe5MinutesAgain()
    {
        await using var rig = await ModelRig.StartAsync();
        (await rig.ChatAsync("400")).Dispose();
        rig.Host.Clock.Advance(TimeSpan.FromMinutes(4));
        (await rig.ChatAsync("400")).Dispose();
        rig.Host.Clock.Advance(TimeSpan.FromMinutes(4));

        Assert.Equal(Degraded, await rig.HealthAsync());
    }

    [Fact]
    public async Task ARefusedPrompt_ChangesNothing_InBothDirections()
    {
        await using var rig = await ModelRig.StartAsync();
        (await rig.ChatAsync("content_filter")).Dispose();
        Assert.Equal(Healthy, await rig.HealthAsync());

        (await rig.ChatAsync("400")).Dispose();
        (await rig.ChatAsync("context_length_exceeded")).Dispose();
        Assert.Equal(Degraded, await rig.HealthAsync());
        Assert.Empty(rig.Logs.Named("chat.model_recovered"));
    }

    [Fact]
    public async Task AskingForTheHealth_CallsNobody_AndChangesNothing()
    {
        await using var rig = await ModelRig.StartAsync();
        (await rig.ChatAsync("400")).Dispose();
        var calls = rig.Model.Calls;

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(Degraded, await rig.HealthAsync());
        }

        Assert.Equal(calls, rig.Model.Calls);
    }

    [Fact]
    public async Task ACheckThatThrows_DoesNotTakeTheServiceOutOfUse()
    {
        // The registration as it is, around a check that throws.
        await using var rig = await ModelRig.StartAsync();
        var registration = rig.Host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>()
            .Value.Registrations.Single(r => r.Name == "model");
        registration.Factory = _ => new Throwing();

        Assert.Equal(Degraded, await rig.HealthAsync());
        Assert.Equal(["ready"], registration.Tags);
    }

    private sealed class Throwing : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
    }
}
