using NexusOps.AgentHost.Messaging;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 013 FR-007/FR-008/FR-011: pins both approval endpoints' 504 responses. The MassTransit
/// in-memory harness has no consumer for either command, so the request client raises a genuine
/// RequestTimeoutException at the real call site. Loopback only — no broker, no credentials.
/// Feature 025: runs on <see cref="ApprovalTestHost"/>, so each call presents an approver token.
/// </summary>
public class ApprovalTimeoutTests : IAsyncLifetime
{
    private ApprovalTestHost _host = null!;

    // No responders: the fake consumers receive the message and never answer, so each request
    // raises a genuine RequestTimeoutException at the real call site.
    public async Task InitializeAsync() =>
        _host = await ApprovalTestHost.StartAsync(timeout: TimeSpan.FromSeconds(1));

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<(int Status, string Title, string Detail)> PostAsync(string action, Guid id)
    {
        var response = await _host.PostAsync(action, id);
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

    /// <summary>
    /// Feature 043 FR-015: each of the three waits follows its own setting. The other two stay at 30 s, so an
    /// endpoint that read a neighbour's would answer far too late.
    /// </summary>
    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("list")]
    public async Task EachEndpoint_WaitsForItsOwnSetting(string which)
    {
        await using var host = await ApprovalTestHost.StartAsync(services: s => s.Configure<RequestTimeoutOptions>(o =>
        {
            o.ApproveSeconds = which == "approve" ? 1 : 30;
            o.RejectSeconds = which == "reject" ? 1 : 30;
            o.ListSeconds = which == "list" ? 1 : 30;
        }));

        var watch = Stopwatch.StartNew();
        using var response = which == "list" ? await host.GetAsync("status=pending") : await host.PostAsync(which, Guid.NewGuid());

        Assert.Equal(504, (int)response.StatusCode);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.9, 10);
    }
}
