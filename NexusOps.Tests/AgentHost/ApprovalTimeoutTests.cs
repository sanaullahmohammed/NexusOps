using System.Net.Http.Json;
using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Endpoints;
using NexusOps.Contracts.Messages;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 013 FR-007/FR-008/FR-011: pins both approval endpoints' 504 responses. The MassTransit
/// in-memory harness has no consumer for either command, so the request client raises a genuine
/// RequestTimeoutException at the real call site. Loopback only — no broker, no credentials.
/// </summary>
public class ApprovalTimeoutTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Services.AddRouting();
        builder.Services.AddLogging();
        builder.Services.AddMassTransit(x =>
        {
            x.AddRequestClient<ApproveOrderAction>(RequestTimeout.After(ms: 300));
            x.AddRequestClient<RejectOrderAction>(RequestTimeout.After(ms: 300));
            x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
        });

        _app = builder.Build();
        _app.UseRouting();
        _app.MapApprovalEndpoints();
        await _app.StartAsync();

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _http = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<(int Status, string Title, string Detail)> PostAsync(string action, Guid id)
    {
        var response = await _http.PostAsync($"/api/approvals/{id}/{action}", content: null);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return ((int)response.StatusCode, problem.GetProperty("title").GetString()!, problem.GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task ApproveTimeout_SaysUnconfirmedAndSafeToRetry_NeverRecorded()
    {
        var id = Guid.NewGuid();

        var (status, title, detail) = await PostAsync("approve", id);

        Assert.Equal(504, status);
        Assert.Contains("workflow orchestrator", title);
        Assert.Contains(id.ToString(), detail);
        Assert.Contains("could not be confirmed", detail);
        Assert.Contains("safe to retry", detail);
        Assert.DoesNotContain("recorded", detail, StringComparison.OrdinalIgnoreCase);
        // A retry answers AlreadyDecided (outcome only once execution has finished) — no promise of an outcome.
        Assert.DoesNotContain("outcome", detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectTimeout_SaysUnconfirmedAndSafeToRetry()
    {
        var id = Guid.NewGuid();

        var (status, title, detail) = await PostAsync("reject", id);

        Assert.Equal(504, status);
        Assert.Contains("workflow orchestrator", title);
        Assert.Contains(id.ToString(), detail);
        Assert.Contains("could not be confirmed", detail);
        Assert.Contains("safe to retry", detail);
    }
}
