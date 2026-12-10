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
        _host = await ApprovalTestHost.StartAsync(timeout: TimeSpan.FromMilliseconds(300));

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
}
