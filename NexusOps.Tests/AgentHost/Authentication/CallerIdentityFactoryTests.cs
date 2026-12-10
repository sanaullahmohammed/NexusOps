using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Text.Json;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Identity;

namespace NexusOps.Tests.AgentHost.Authentication;

/// <summary>Feature 025 US1: a caller is read from a validated principal, and from nothing else (research D3, E5).</summary>
public class CallerIdentityFactoryTests
{
    private static Task<AuthTestHost> StartAsync(IDictionary<string, string?>? settings = null) =>
        AuthTestHost.StartAsync(
            map: app => app.MapGet("/whoami", (HttpContext context, CallerIdentityFactory factory) =>
                    Results.Json(factory.FromPrincipal(context.User)))
                .RequireAuthorization(CallerAuthenticationOptions.ChatPolicy),
            settings: settings);

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());

    [Fact]
    public async Task ATokenGivesIssuerSubjectAndDisplayName_WithSubArrivingAsSub()
    {
        await using var host = await StartAsync();

        var response = await host.SendAsync(HttpMethod.Get, "/whoami",
            TestCredential.Bearer(TestJwt.Token(TestCallers.Alice, Roles.Chat)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadAsync(response);
        Assert.Equal("dotnet-user-jwts", body.GetProperty("issuer").GetString());
        Assert.Equal("alice", body.GetProperty("subject").GetString());
        Assert.Equal("alice", body.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task WithAnotherSubjectClaim_ThatClaimIsTheSubject()
    {
        await using var host = await StartAsync(new Dictionary<string, string?> { ["CallerAuthentication:SubjectClaimType"] = "oid" });

        var token = TestJwt.Token(TestCallers.Alice, [Roles.Chat], c => c["oid"] = "object-1");
        var response = await host.SendAsync(HttpMethod.Get, "/whoami", TestCredential.Bearer(token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("object-1", (await ReadAsync(response)).GetProperty("subject").GetString());
    }

    [Fact]
    public async Task WithAnotherSubjectClaim_ATokenWithoutItGetsTheSharedUnauthorized()
    {
        await using var host = await StartAsync(new Dictionary<string, string?> { ["CallerAuthentication:SubjectClaimType"] = "oid" });

        var response = await host.SendAsync(HttpMethod.Get, "/whoami",
            TestCredential.Bearer(TestJwt.Token(TestCallers.Alice, Roles.Chat)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ATokenWithNoNameClaim_GivesANullDisplayName()
    {
        await using var host = await StartAsync();

        var response = await host.SendAsync(HttpMethod.Get, "/whoami",
            TestCredential.Bearer(TestJwt.Token(TestCallers.Alice with { DisplayName = null }, Roles.Chat)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(response)).GetProperty("displayName").ValueKind);
    }

    [Fact]
    public void OwnerAndLogToken_MatchTheVector()
    {
        var alice = new CallerIdentity("dotnet-user-jwts", "alice", "alice");

        Assert.Equal("9E952CC405616020FE6198639A60168E", SessionOwner.For(alice).ToString());
        Assert.Equal("9E952CC4", PrincipalLogToken.For(alice));
    }

    [Fact]
    public void AnotherIssuerWithTheSameSubject_IsAnotherOwner_AndTheDisplayNameNeverMatters()
    {
        var alice = new CallerIdentity("dotnet-user-jwts", "alice", "alice");

        Assert.NotEqual(SessionOwner.For(alice), SessionOwner.For(alice with { Issuer = "https://other" }));
        Assert.Equal(SessionOwner.For(alice), SessionOwner.For(alice with { DisplayName = "Someone Else" }));
        Assert.Equal(SessionOwner.For(alice), SessionOwner.For(alice with { DisplayName = null }));
    }

    [Fact]
    public void IsSameCaller_NeedsIssuerAndSubject_IsOrdinal_AndIgnoresTheDisplayName()
    {
        var alice = new CallerIdentity("dotnet-user-jwts", "alice", "alice");

        Assert.True(alice.IsSameCaller(alice with { DisplayName = "Other" }));
        Assert.True(alice.IsSameCaller(alice with { DisplayName = null }));
        Assert.False(alice.IsSameCaller(alice with { Issuer = "other" }));
        Assert.False(alice.IsSameCaller(alice with { Subject = "bob" }));
        Assert.False(alice.IsSameCaller(alice with { Subject = "ALICE" }));
        Assert.False(alice.IsSameCaller(alice with { Issuer = "DOTNET-USER-JWTS" }));
    }
}
