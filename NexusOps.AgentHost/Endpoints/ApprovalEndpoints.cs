using MassTransit;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Messaging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;

namespace NexusOps.AgentHost.Endpoints;

/// <summary>
/// The only path to a decision on a pending refund/cancellation request — deliberately not an
/// agent tool (Constitution Principle III: approval is a human decision, independent of the chat
/// agent). Called directly, e.g. via <c>curl</c>, per <c>ROADMAP.md</c>'s locked "no UI" decision.
/// </summary>
public static class ApprovalEndpoints
{
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/approvals").WithTags("Approvals")
            .RequireAuthorization(CallerAuthenticationOptions.ApproverPolicy);

        group.MapPost("/{id:guid}/approve", async (Guid id, HttpContext http, CallerIdentityFactory callers, IRequestClient<ApproveOrderAction> client, ILoggerFactory loggers, CancellationToken ct) =>
        {
            // The decider is the authenticated caller and nothing else: not the body, not the query,
            // not a header (feature 025 FR-007, research D12).
            if (callers.FromPrincipal(http.User) is not { } caller)
            {
                return Results.Challenge();
            }

            try
            {
                // Blocks until the saga's execution consumer reports a final outcome — the
                // response carries the real result, not an interim acknowledgment
                // (research.md Decision 3; timeout budget in contracts/saga-message-contracts.md).
                var response = await client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(
                    new ApproveOrderAction(id, caller), AgentHostBus.ApproveTimeout, ct);
                return response.Message.DecisionStatus switch
                {
                    OrderActionDecisionOutcome.SelfApprovalRefused => Refuse(loggers, caller, response.Message,
                        "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                        "An approver may not approve their own request.",
                        "This action was requested by the same caller. Another approver must decide it; it is still pending.",
                        StatusCodes.Status403Forbidden),
                    OrderActionDecisionOutcome.RequesterUnknown => Refuse(loggers, caller, response.Message,
                        "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                        "This action has no recorded requester.",
                        "It was requested before requesters were recorded, so separation of duties cannot be checked. Reject it, and request it again.",
                        StatusCodes.Status409Conflict),
                    _ => Results.Ok(response.Message)
                };
            }
            catch (RequestTimeoutException)
            {
                // The outcome is unknown, so never claim the approval was recorded. MassTransit
                // defaults a request's TimeToLive to its timeout, so ApproveOrderAction can expire
                // unread in RabbitMQ (orchestrator down, restarting, or backlogged) with the saga
                // still AwaitingApproval -- or it may have been applied with execution still
                // running. Retrying is safe either way: Approve is handled only During
                // (AwaitingApproval); in Executing, Completed, Rejected, or Failed-after-execution
                // it answers AlreadyDecided (ExecutionOutcome is carried only once execution has
                // finished: Completed, or Failed -- which always has one -- and is null while
                // Executing or Rejected). If the first request expired unread, a retry applies
                // the decision normally. Wording parallels /reject.
                return Results.Problem(
                    title: "Timed out waiting for the workflow orchestrator.",
                    detail: $"The approval for reference {id} could not be confirmed within the timeout. It is safe to retry — a decision is only ever applied once. You can also check the order directly for its current state.",
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }
        })
        .WithName("ApproveOrderAction")
        .WithSummary("Approve a pending refund or cancellation")
        .WithDescription("Executes the requested mutation and returns the real outcome (Executed, Failed, FailedAndCompensated, or RequiresReconciliation: a change was made, or may have been, and could not be confirmed completed or reverted, so an operator must check it), or reports AlreadyDecided/NotFound. The decider is the authenticated caller. Two refusals leave the action pending: 403 SelfApprovalRefused when the caller requested it, and 409 RequesterUnknown when it was requested before requesters were recorded (reject it and request it again).")
        .Produces<OrderActionDecisionResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        group.MapPost("/{id:guid}/reject", async (Guid id, string? reason, HttpContext http, CallerIdentityFactory callers, IRequestClient<RejectOrderAction> client, CancellationToken ct) =>
        {
            if (callers.FromPrincipal(http.User) is not { } caller)
            {
                return Results.Challenge();
            }

            try
            {
                var response = await client.GetBoundedResponse<RejectOrderAction, OrderActionDecisionResult>(
                    new RejectOrderAction(id, reason, caller), AgentHostBus.RejectTimeout, ct);
                return Results.Ok(response.Message);
            }
            catch (RequestTimeoutException)
            {
                // Reject responds within the same consume that receives it (no execution to wait
                // for), so a timeout here means the saga itself was unreachable/overloaded, not that
                // a decision is pending elsewhere — distinct wording from /approve's timeout, and
                // previously unhandled entirely, surfacing as an unstyled 500 (code review finding).
                return Results.Problem(
                    title: "Timed out waiting for the workflow orchestrator.",
                    detail: $"The rejection for reference {id} could not be confirmed within the timeout. It is safe to retry — a rejection is only ever applied once.",
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }
        })
        .WithName("RejectOrderAction")
        .WithSummary("Reject a pending refund or cancellation")
        .WithDescription("Permanently prevents the requested mutation from ever executing. Responds immediately.")
        .Produces<OrderActionDecisionResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return app;
    }

    private static IResult Refuse(
        ILoggerFactory loggers, CallerIdentity caller, OrderActionDecisionResult result,
        string type, string title, string detail, int status)
    {
        ApprovalLog.Refused(loggers.CreateLogger(ApprovalLog.Category),
            result.DecisionStatus.ToString(), PrincipalLogToken.For(caller), result.ApprovalReference);

        return Results.Problem(
            type: type,
            title: title,
            detail: detail,
            statusCode: status,
            extensions: new Dictionary<string, object?>
            {
                ["outcome"] = result.DecisionStatus.ToString(),
                ["approvalReference"] = result.ApprovalReference
            });
    }
}
