using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Dtos;

namespace NexusOps.AgentHost.Endpoints;

public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        // 018: every cost guardrail applies to this group only (FR-013).
        // 025 FR-001/FR-005: only an authenticated caller holding the chat role reaches the model.
        // Authorization runs before the guardrails' endpoint filters, so a refused caller costs nothing.
        var group = app.MapGroup("/api/chat").WithTags("Chat")
            .RequireAuthorization(CallerAuthenticationOptions.ChatPolicy)
            .WithChatGuardrails();

        group.MapPost("/", async (ChatRequest request, IAgentService agentService, IOptions<ChatGuardrailOptions> guardrails, CallerIdentityFactory callers, HttpContext httpContext, CancellationToken ct) =>
        {
            // The caller comes from the validated principal and from nothing the request says. Behind
            // the policy it cannot be null; if it ever were, refuse rather than run unattributed.
            var caller = callers.FromPrincipal(httpContext.User);
            if (caller is null)
            {
                return Results.Challenge();
            }

            // Reject before minting a session or invoking the model: a malformed request should cost
            // nothing and leave nothing behind in the conversation store.
            if (string.IsNullOrWhiteSpace(request.Prompt))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["prompt"] = ["A prompt is required and must not be empty or whitespace."]
                });
            }

            // 018 FR-001: the same rule for an oversized prompt, the unit of a cost-amplification
            // attack. Checked after the empty check so whitespace keeps its own message.
            var maxPromptLength = guardrails.Value.MaxPromptLength;
            if (request.Prompt.Length > maxPromptLength)
            {
                ChatGuardrailLog.Refuse(httpContext, ChatGuardrailMetrics.Guardrails.PromptLength);
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["prompt"] = [$"The prompt must be at most {maxPromptLength} characters long."]
                });
            }

            try
            {
                var turn = await agentService.SendAsync(request.Prompt, request.SessionId, caller, ct);
                return Results.Ok(new ChatResponse(turn.Response, turn.SessionId, turn.ToolsInvoked, turn.PendingApprovals));
            }
            catch (AgentInvocationException ex)
            {
                // Return the identifier so the caller can continue the same conversation (002 FR-005).
                // When the store confirmed the save, the prompt is in the history, so the detail
                // advises against resending: it would be recorded twice. When the save was not
                // confirmed (021 FR-013), the detail says nothing about resending: a save that timed
                // out may still land, so resending could record the prompt twice, yet claiming it
                // was recorded would be untrue.
                return Results.Problem(
                    title: "The agent could not complete the request.",
                    detail: ex.PromptRecorded
                        ? "The prompt was recorded in the session below. Continue with this sessionId; "
                          + "resending the same prompt would record it a second time."
                        : "The prompt could not be confirmed as recorded in the session below; "
                          + "it may be missing from the conversation's history. Continue with this sessionId.",
                    statusCode: StatusCodes.Status500InternalServerError,
                    extensions: new Dictionary<string, object?> { ["sessionId"] = ex.SessionId });
            }
        })
        .WithName("Chat")
        .WithSummary("Send a prompt to the agent")
        .WithDescription("Sends a natural language prompt to the Azure AI Foundry agent and returns the model's response. In pendingApprovals the response also lists, as data from the tools' results, each action requested in this turn that now awaits approval; it is empty when there is none. Every call needs a bearer token whose role claim includes the chat role: the answer is 401 without a valid token and 403 without the role. Optionally supply a sessionId to continue a prior conversation — the agent will receive full conversation history. If sessionId is omitted, null, or empty, a new session is minted and returned. An expired or unknown sessionId also mints a new one; if the conversation store is unreachable the supplied sessionId is preserved and the turn is processed without history. Sessions expire after 30 minutes of inactivity. Cost guardrails (configured under ChatGuardrails): a prompt longer than MaxPromptLength characters is rejected with 400 before any session or model work; a caller over its per-window allowance, a request arriving while MaxConcurrentRequests are already being processed, any request once the shared daily token budget is used up, and a caller who has used up their own share of it (PerCallerDailyTokenLimit) are refused with 429 and a Retry-After header.")
        .Produces<ChatResponse>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status500InternalServerError);

        // 025 FR-014, research D14: ending a session costs no model call, so it sits outside the cost
        // guardrails: it must still work when the daily budget is spent or the ceiling is full.
        var sessions = app.MapGroup("/api/chat/sessions").WithTags("Chat")
            .RequireAuthorization(CallerAuthenticationOptions.ChatPolicy);

        sessions.MapDelete("/{sessionId}", async (string sessionId, HttpContext httpContext, CallerIdentityFactory callers, [FromServices] IConversationStore store) =>
        {
            var caller = callers.FromPrincipal(httpContext.User);
            if (caller is null)
            {
                return Results.Challenge();
            }

            // The same rule as chat: only an identifier this service could have minted. The store is
            // not touched for anything else.
            if (!SessionIds.IsWellFormed(sessionId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["sessionId"] = ["The session identifier must be a GUID in the canonical hyphenated form."]
                });
            }

            // Like a save, the deletion runs off the request token: a client that hangs up must not
            // leave the session alive. It is bounded by Session:StoreTimeoutMilliseconds.
            var confirmed = await store.DeleteSessionAsync(SessionOwner.For(caller), sessionId, CancellationToken.None);
            return confirmed
                ? Results.NoContent()
                : Results.Problem(
                    type: "https://tools.ietf.org/html/rfc9110#section-15.6.4",
                    title: "The session could not be confirmed as ended.",
                    detail: "The conversation store did not confirm the deletion in time. Retrying is safe: ending a session is idempotent.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        })
        .WithName("EndSession")
        .WithSummary("End the caller's own conversation")
        .WithDescription("Deletes the caller's own session. The answer is 204 whenever the store confirms the deletion, whether or not the session existed, had expired, or belonged to another caller: only the caller's own session is ever deleted, and the answer never says which. A sessionId that is not a canonical hyphenated GUID is 400. The answer is 503 when the store could not confirm the deletion; retrying is safe. Needs a bearer token with the chat role, and is not subject to the chat cost guardrails.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }
}

/// <summary>A prompt to send to the AI agent.</summary>
/// <param name="Prompt">The natural language prompt. Required; must not be empty or whitespace.</param>
/// <param name="SessionId">Optional session identifier. Absent, null, or empty mints a new session.</param>
record ChatRequest(string Prompt, string? SessionId = null);

/// <summary>The agent's response to the prompt.</summary>
/// <param name="Response">The model's reply.</param>
/// <param name="SessionId">The active session identifier — either the caller-supplied one or newly minted.</param>
/// <param name="ToolsInvoked">Names of the tools the agent invoked while producing this turn's response, in invocation order. Empty when no tool was invoked.</param>
/// <param name="PendingApprovals">The actions requested in this turn that now await approval, with the values of the tools' results. Empty when there are none.</param>
record ChatResponse(string Response, string SessionId, IReadOnlyList<string> ToolsInvoked, IReadOnlyList<PendingApproval> PendingApprovals);
