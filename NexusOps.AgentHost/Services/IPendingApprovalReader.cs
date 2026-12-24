using Microsoft.Extensions.AI;
using NexusOps.Contracts.Dtos;

namespace NexusOps.AgentHost.Services;

/// <summary>
/// Reads, from the messages of one finished turn, the actions that were requested in it and now await
/// approval (feature 037, FR-014, research D3). The values come from the typed results of the tools,
/// never from the agent's text. Which tools make such requests is for the implementation to know.
/// </summary>
public interface IPendingApprovalReader
{
    /// <summary>One entry for each request created in these messages, in the sequence of the calls.</summary>
    IReadOnlyList<PendingApproval> Read(IEnumerable<ChatMessage> messages);
}
