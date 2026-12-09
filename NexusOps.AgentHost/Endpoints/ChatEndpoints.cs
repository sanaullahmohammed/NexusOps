using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;

namespace NexusOps.AgentHost.Endpoints;

public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        // 018: every cost guardrail applies to this group only (FR-013).
        var group = app.MapGroup("/api/chat").WithTags("Chat").WithChatGuardrails();

        group.MapPost("/", async (ChatRequest request, IAgentService agentService, IOptions<ChatGuardrailOptions> guardrails, HttpContext httpContext, CancellationToken ct) =>
        {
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
                var (response, sessionId, toolsInvoked) = await agentService.SendAsync(request.Prompt, request.SessionId, ct);
                return Results.Ok(new ChatResponse(response, sessionId, toolsInvoked));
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
        .WithDescription("Sends a natural language prompt to the Azure AI Foundry agent and returns the model's response. Optionally supply a sessionId to continue a prior conversation — the agent will receive full conversation history. If sessionId is omitted, null, or empty, a new session is minted and returned. An expired or unknown sessionId also mints a new one; if the conversation store is unreachable the supplied sessionId is preserved and the turn is processed without history. Sessions expire after 30 minutes of inactivity. Cost guardrails (configured under ChatGuardrails): a prompt longer than MaxPromptLength characters is rejected with 400 before any session or model work; a caller over its per-window allowance, a request arriving while MaxConcurrentRequests are already being processed, and any request once the shared daily token budget is used up are refused with 429 and a Retry-After header.")
        .Produces<ChatResponse>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status500InternalServerError);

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
record ChatResponse(string Response, string SessionId, IReadOnlyList<string> ToolsInvoked);
