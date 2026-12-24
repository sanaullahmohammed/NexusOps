using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Services;

/// <summary>What one chat turn produced.</summary>
/// <param name="Response">The model's reply.</param>
/// <param name="SessionId">The session the turn ran in: the caller's, or a newly minted one.</param>
/// <param name="ToolsInvoked">The tools the model called in this turn, in the sequence of the calls.</param>
/// <param name="PendingApprovals">
/// The actions requested in this turn that now await approval, read from the tools' results (feature
/// 037, FR-014). Empty when there are none.
/// </param>
public sealed record ChatTurnResult(
    string Response,
    string SessionId,
    IReadOnlyList<string> ToolsInvoked,
    IReadOnlyList<PendingApproval> PendingApprovals);

public interface IAgentService
{
    /// <summary>
    /// Runs one chat turn on behalf of <paramref name="caller"/>, the authenticated caller (feature
    /// 025): the mutation tools attribute their requests to it.
    /// </summary>
    Task<ChatTurnResult> SendAsync(string prompt, string? sessionId, CallerIdentity caller, CancellationToken cancellationToken = default);
}
