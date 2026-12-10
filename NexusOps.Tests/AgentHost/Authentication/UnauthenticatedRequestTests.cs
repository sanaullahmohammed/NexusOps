using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>Feature 025 FR-001 to FR-003, SC-001, SC-006: every invalid credential gets one identical 401, and nothing runs.</summary>
public class UnauthenticatedRequestTests
{
    private sealed record Snapshot(HttpStatusCode Status, string WwwAuthenticate, bool HasContentType, string Body);

    private static async Task<Snapshot> Capture(HttpResponseMessage response) => new(
        response.StatusCode,
        string.Join(",", response.Headers.WwwAuthenticate.Select(h => h.ToString())),
        response.Content.Headers.ContentType is not null,
        await response.Content.ReadAsStringAsync());

    private static void AssertIdentical401(IReadOnlyList<Snapshot> snapshots)
    {
        Assert.NotEmpty(snapshots);
        foreach (var s in snapshots)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, s.Status);
            Assert.Equal("Bearer", s.WwwAuthenticate);
            Assert.False(s.HasContentType);
            Assert.Equal("", s.Body);
        }
        Assert.Single(snapshots.Distinct());
    }

    [Fact]
    public async Task EveryInvalidCredential_GetsTheSameEmpty401_OnChatApproveAndReject_AndNothingRuns()
    {
        await using var chat = await ChatGuardrailTestHost.StartAsync();
        await using var approvals = await ApprovalTestHost.StartAsync();
        var snapshots = new List<Snapshot>();

        foreach (var kind in Enum.GetValues<InvalidCredential>())
        {
            var credential = TestJwt.Credential(kind);
            snapshots.Add(await Capture(await chat.PostChatAsync(credential: credential)));
            snapshots.Add(await Capture(await approvals.PostAsync("approve", Guid.NewGuid(), credential)));
            snapshots.Add(await Capture(await approvals.PostAsync("reject", Guid.NewGuid(), credential)));
        }

        AssertIdentical401(snapshots);
        Assert.Equal(0, chat.Agent.CallCount);
        Assert.Equal(0, chat.Tally.PublishCount);
        Assert.Empty(approvals.Received);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task EachInvalidCredential_OnChat_Is401(InvalidCredential kind)
    {
        await using var chat = await ChatGuardrailTestHost.StartAsync();

        AssertIdentical401([await Capture(await chat.PostChatAsync(credential: TestJwt.Credential(kind)))]);
    }

    public static TheoryData<InvalidCredential> Kinds => TestJwt.AllInvalid;

    [Fact]
    public async Task AfterRefusals_AValidCallerStillHasItsWholeAllowance()
    {
        const int permits = 3;
        await using var host = await ChatGuardrailTestHost.StartAsync(new Dictionary<string, string?>
        {
            ["ChatGuardrails:PerCallerPermitLimit"] = permits.ToString()
        });

        foreach (var kind in Enum.GetValues<InvalidCredential>())
        {
            await host.PostChatAsync(credential: TestJwt.Credential(kind));
        }

        for (var i = 0; i < permits; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.PostChatAsync()).StatusCode);
        }
    }

    [Fact]
    public async Task HealthAndAlive_AreAnonymous_BesideAProtectedRoute()
    {
        await using var host = await AuthTestHost.StartAsync(
            environment: "Development",
            services: s => s.AddHealthChecks(),
            map: app =>
            {
                app.MapDefaultEndpoints();
                app.MapGet("/protected", () => "x").RequireAuthorization(NexusOps.AgentHost.Authentication.CallerAuthenticationOptions.ChatPolicy);
            });

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, "/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Get, "/alive")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.SendAsync(HttpMethod.Get, "/protected")).StatusCode);
    }
}
