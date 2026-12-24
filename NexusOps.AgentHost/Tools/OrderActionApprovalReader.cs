using System.Text.Json;
using Microsoft.Extensions.AI;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;

namespace NexusOps.AgentHost.Tools;

/// <summary>
/// Reads the pending requests of a turn from the results of the two request tools (feature 037,
/// research D3): a successful result in <see cref="OrderActionStatus.AwaitingApproval"/> is one entry,
/// matched to its call by the call ID. A failed request has none. A result that cannot be read gives
/// none either, and one warning without its content.
/// </summary>
public sealed partial class OrderActionApprovalReader(ILogger<OrderActionApprovalReader> logger) : IPendingApprovalReader
{
    public IReadOnlyList<PendingApproval> Read(IEnumerable<ChatMessage> messages)
    {
        // A call ID can repeat between rounds, so a result answers the earliest unanswered call.
        var requests = new List<(FunctionCallContent Call, FunctionResultContent? Result)>();
        foreach (var content in messages.SelectMany(m => m.Contents))
        {
            if (content is FunctionCallContent { Name: ToolNames.RequestOrderRefund or ToolNames.RequestOrderCancellation } call)
            {
                requests.Add((call, null));
            }
            else if (content is FunctionResultContent result
                && requests.FindIndex(r => r.Result is null && r.Call.CallId == result.CallId) is var index and >= 0)
            {
                requests[index] = (requests[index].Call, result);
            }
        }

        var pending = new List<PendingApproval>();
        foreach (var (call, result) in requests)
        {
            // A tool that threw created nothing that could be reported.
            if (result is null || result.Exception is not null)
            {
                continue;
            }

            switch (Parse(result.Result))
            {
                case { Success: true, Data: { ApprovalReference: var reference, OrderId: { Length: > 0 } orderId } data }
                    when reference != Guid.Empty:
                    if (data.Status == OrderActionStatus.AwaitingApproval)
                    {
                        pending.Add(new PendingApproval(reference, orderId, data.ActionType, data.Amount, data.Status));
                    }

                    break;
                case { Success: false, Error: not null }:
                    break;
                default:
                    Unreadable(logger, call.Name);
                    break;
            }
        }

        return pending;
    }

    private static ToolResult<OrderActionRequestResult>? Parse(object? result)
    {
        if (result is not JsonElement { ValueKind: JsonValueKind.Object } json)
        {
            return null;
        }

        try
        {
            return json.Deserialize<ToolResult<OrderActionRequestResult>>(AIJsonUtilities.DefaultOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(EventId = 3701, Level = LogLevel.Warning, Message = "chat.pending_approval_unreadable {Tool}")]
    private static partial void Unreadable(ILogger logger, string tool);
}
