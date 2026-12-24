using MassTransit;
using Microsoft.Extensions.Options;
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
/// Three endpoints: <c>GET /api/approvals</c> lists what waits (feature 032), and approve and reject
/// decide one. The list is no more a tool of the agent than the decisions are (FR-015).
/// </summary>
public static class ApprovalEndpoints
{
    /// <summary>The longest reason <c>/reject</c> accepts, counted as .NET counts a string (feature 032, FR-022).</summary>
    public const int MaxReasonLength = 500;

    private const string ListTimeoutTitle = "Timed out waiting for the workflow orchestrator.";

    private static readonly Dictionary<string, string[]> OnlyPendingError =
        new() { ["status"] = ["The only supported status is 'pending'."] };

    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/approvals").WithTags("Approvals")
            .RequireAuthorization(CallerAuthenticationOptions.ApproverPolicy);

        group.MapGet("/", async (HttpContext http, CallerIdentityFactory callers, IRequestClient<ListPendingOrderActions> client, IOptions<RequestTimeoutOptions> timeouts, CancellationToken ct) =>
        {
            if (callers.FromPrincipal(http.User) is not { } caller)
            {
                return Results.Challenge();
            }

            // Read from the raw query so that a repeated value is seen as repeated, and nothing but
            // exactly "pending" gets through. Checked before anything goes on the bus.
            var status = http.Request.Query["status"];
            if (status.Count != 1 || !string.Equals(status[0], "pending", StringComparison.Ordinal))
            {
                return Results.ValidationProblem(OnlyPendingError);
            }

            try
            {
                var response = await client.GetBoundedResponse<ListPendingOrderActions, PendingOrderActionList>(
                    new ListPendingOrderActions(caller), TimeSpan.FromSeconds(timeouts.Value.ListSeconds), ct);
                return Results.Ok(response.Message);
            }
            catch (RequestTimeoutException)
            {
                return Results.Problem(
                    title: ListTimeoutTitle,
                    detail: "The pending actions could not be read within the timeout. This does not mean that nothing is waiting. It is safe to retry.",
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }
            catch (RequestFaultException)
            {
                return Results.Problem(
                    title: "The pending actions could not be read.",
                    detail: "The workflow orchestrator reported a failure. This does not mean that nothing is waiting. It is safe to retry.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .WithName("ListPendingOrderActions")
        .WithSummary("List the actions that wait for approval")
        .WithDescription("For approvers. Returns the refunds and cancellations that wait for a decision and whose approval window has not closed, oldest request first, at most 50 of them. totalPending counts every waiting action, so a total above the number of items means the list was cut off. cannotApprove is null if the caller can approve the action, own_request if the caller requested it (another approver must decide it, but the caller can still reject it), requester_unknown if no requester is recorded, and other_provider if it was requested under another identity provider (both can only be rejected). The only supported status is pending.")
        .Produces<PendingOrderActionList>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        group.MapPost("/{id:guid}/approve", async (Guid id, HttpContext http, CallerIdentityFactory callers, IRequestClient<ApproveOrderAction> client, IOptions<RequestTimeoutOptions> timeouts, ILoggerFactory loggers, CancellationToken ct) =>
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
                    new ApproveOrderAction(id, caller), TimeSpan.FromSeconds(timeouts.Value.ApproveSeconds), ct);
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
                    OrderActionDecisionOutcome.RequesterFromAnotherProvider => Refuse(loggers, caller, response.Message,
                        "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                        "This action was requested under another identity provider.",
                        "It cannot be shown that the requester is somebody else, so it cannot be approved. It is still pending. Reject it, and request it again.",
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
                // Executing or Rejected). In Expired it answers Expired. If the first request
                // expired unread, a retry applies the decision normally, unless the approval window
                // has closed since. Wording parallels /reject.
                return Results.Problem(
                    title: "Timed out waiting for the workflow orchestrator.",
                    detail: $"The approval for reference {id} could not be confirmed within the timeout. It is safe to retry — a decision is only ever applied once. You can also check the order directly for its current state.",
                    statusCode: StatusCodes.Status504GatewayTimeout);
            }
        })
        .WithName("ApproveOrderAction")
        .WithSummary("Approve a pending refund or cancellation")
        .WithDescription("Executes the requested mutation and returns the real outcome (Executed, Failed, FailedAndCompensated, or RequiresReconciliation: a change was made, or may have been, and could not be confirmed completed or reverted, so an operator must check it), or reports AlreadyDecided/NotFound. Expired means the approval window closed without a decision: nothing was executed, and the action has to be requested again. The decider is the authenticated caller. Three refusals leave the action pending: 403 SelfApprovalRefused when the caller requested it, 409 RequesterUnknown when it was requested before requesters were recorded, and 409 RequesterFromAnotherProvider when it was requested under another identity provider (in both cases, reject it and request it again).")
        .Produces<OrderActionDecisionResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        group.MapPost("/{id:guid}/reject", async (Guid id, string? reason, HttpContext http, CallerIdentityFactory callers, IRequestClient<RejectOrderAction> client, IOptions<RequestTimeoutOptions> timeouts, CancellationToken ct) =>
        {
            if (callers.FromPrincipal(http.User) is not { } caller)
            {
                return Results.Challenge();
            }

            // Both checks run before anything goes on the bus, so a refused reason leaves the action as
            // it was (feature 032, FR-022). PostgreSQL cannot store a NUL character.
            if (reason is { Length: > MaxReasonLength })
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["reason"] = [$"The reason must be at most {MaxReasonLength} characters."]
                });
            }

            if (reason is not null && reason.Contains('\0'))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["reason"] = ["The reason must not contain a NUL character."]
                });
            }

            try
            {
                var response = await client.GetBoundedResponse<RejectOrderAction, OrderActionDecisionResult>(
                    new RejectOrderAction(id, reason, caller), TimeSpan.FromSeconds(timeouts.Value.RejectSeconds), ct);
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
        .WithDescription("Permanently prevents the requested mutation from ever executing. Responds immediately. The optional reason is stored with the rejection (at most 500 characters, no NUL character) and added to the notification. It is part of the request's address, so a proxy in front of AgentHost may log it, and notification-service logs it with the notification: it must hold nothing confidential. A rejection of an action whose approval window has closed answers Expired, and no reason is stored.")
        .Produces<OrderActionDecisionResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesValidationProblem()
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
