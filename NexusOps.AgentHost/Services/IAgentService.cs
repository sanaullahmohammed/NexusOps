using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Services;

public interface IAgentService
{
    /// <summary>
    /// Runs one chat turn on behalf of <paramref name="caller"/>, the authenticated caller (feature
    /// 025): the mutation tools attribute their requests to it.
    /// </summary>
    Task<(string Response, string SessionId, IReadOnlyList<string> ToolsInvoked)> SendAsync(string prompt, string? sessionId, CallerIdentity caller, CancellationToken cancellationToken = default);
}
