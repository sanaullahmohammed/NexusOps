using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Model;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Services;

public sealed class AgentService : IAgentService
{
    private readonly AIAgent _agent;
    private readonly IConversationStore _store;
    private readonly IOptions<ConversationSessionOptions> _sessionOptions;
    private readonly ILogger<AgentService> _logger;
    private readonly IDailyTokenBudget _tokenBudget;
    private readonly ICallerContext _callerContext;
    private readonly IPendingApprovalReader _approvalReader;

    public AgentService(AIAgent agent, IConversationStore store, IOptions<ConversationSessionOptions> sessionOptions, ILogger<AgentService> logger, IDailyTokenBudget tokenBudget, ICallerContext callerContext, IPendingApprovalReader approvalReader)
    {
        _agent = agent;
        _store = store;
        _sessionOptions = sessionOptions;
        _logger = logger;
        _tokenBudget = tokenBudget;
        _callerContext = callerContext;
        _approvalReader = approvalReader;
    }

    public async Task<ChatTurnResult> SendAsync(string prompt, string? sessionId, CallerIdentity caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var options = _sessionOptions.Value;
        var now = DateTimeOffset.UtcNow;
        // 025 FR-013: computed once from the turn's caller, so the read and every save use one owner
        // and a save after an outage can only land in the caller's own key.
        var owner = SessionOwner.For(caller);

        var (activeSessionId, history) = await ResolveSessionAsync(owner, sessionId, now, cancellationToken);

        var messages = new List<ChatMessage>(history.Count + 1);
        foreach (var turn in history)
        {
            var role = turn.Role == "assistant" ? ChatRole.Assistant : ChatRole.User;
            messages.Add(new ChatMessage(role, turn.Content));
        }
        messages.Add(new ChatMessage(ChatRole.User, prompt));

        var userTurn = new ConversationTurn("user", prompt, now);

        string responseText;
        IReadOnlyList<string> toolsInvoked;
        IReadOnlyList<PendingApproval> pendingApprovals;
        try
        {
            // Feature 025 (research D8): the caller is current for the model run and nothing else, so a
            // mutation tool can attribute its request. Tool arguments come from the model and are
            // never trusted for identity (E4).
            AgentResponse agentResponse;
            using (_callerContext.Begin(caller))
            {
                agentResponse = await _agent.RunAsync(messages, session: null, options: null, cancellationToken);
            }

            responseText = agentResponse.ToString();
            toolsInvoked = ExtractToolsInvoked(agentResponse.Messages);
            pendingApprovals = _approvalReader.Read(agentResponse.Messages);
            // 018 FR-006: charge the daily budget for a call that has now been paid for.
            await _tokenBudget.RecordAsync(TokensCharged(agentResponse.Usage, messages, responseText), owner);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller hung up, or the host is shutting down. Neither is an agent failure, and
            // reporting it as one would inflate failure metrics and return a 500 to nobody.
            // 018 (analyze U1): it is still charged, as a failure is. A provider call cut off
            // mid-flight can be billed and reports no usage; leaving it uncharged would let a client
            // spend tokens past the daily budget by disconnecting. Over-charging a call that never
            // reached the provider is the safe direction for a budget that fails closed.
            await _tokenBudget.RecordAsync(EstimateTokens(InputChars(messages)), owner);
            throw;
        }
        catch (Exception ex)
        {
            // 043 FR-009: one line for each failed call to the model, with the token of the conversation.
            // Never the exception itself: see ModelCallException.
            if (ex is ModelCallException { Failure: var failure })
            {
                ModelLog.Failed(_logger, failure, SessionLogToken.For(activeSessionId));
            }

            // 018 research D5: a failed provider call can still be billed and reports no usage, so
            // it is charged an estimate of its input rather than nothing.
            await _tokenBudget.RecordAsync(EstimateTokens(InputChars(messages)), owner);

            // 002 FR-005: persist the user turn even when the agent fails; do not persist a failed
            // assistant turn. The session ID travels with the exception so the caller receives the
            // identifier that turn was written under — otherwise it is unreachable until its TTL.
            // 021 FR-013: whether the save was confirmed travels with the exception, so the endpoint
            // never claims the prompt was recorded when the store did not say so.
            var recorded = await PersistAsync(owner, activeSessionId, [userTurn], options);
            throw new AgentInvocationException(activeSessionId, ex, recorded);
        }

        var assistantTurn = new ConversationTurn("assistant", responseText, DateTimeOffset.UtcNow);
        // 021 FR-013: logged only when the store confirmed the save.
        if (await PersistAsync(owner, activeSessionId, [userTurn, assistantTurn], options))
        {
            var savedCount = Math.Min(history.Count + 2, options.MaxTurns);
            _logger.LogDebug("session.history_saved {SessionIdPrefix} {TurnCount} {Timestamp}", SessionLogToken.For(activeSessionId), savedCount, DateTimeOffset.UtcNow);
        }

        return new ChatTurnResult(responseText, activeSessionId, toolsInvoked, pendingApprovals);
    }

    /// <summary>
    /// Tokens to charge for one model call (018 research D5): the provider's total when reported,
    /// else input plus output, else a size estimate — never zero, so a response that omits usage
    /// cannot slip past the daily budget.
    /// </summary>
    /// <remarks>
    /// <c>FunctionInvokingChatClient</c> (inside <c>AsAIAgent</c>) sums usage across tool-calling
    /// round trips into the final response; <c>UsageAccountingTests</c> pins that.
    /// </remarks>
    internal static long TokensCharged(UsageDetails? usage, IReadOnlyList<ChatMessage> sent, string responseText)
    {
        if (usage?.TotalTokenCount is > 0 and var total)
        {
            return total;
        }

        var reported = (usage?.InputTokenCount ?? 0) + (usage?.OutputTokenCount ?? 0);
        return reported > 0 ? reported : EstimateTokens(InputChars(sent) + responseText.Length);
    }

    /// <summary>About four characters per token, rounded up, at least 1: over-counts typical text.</summary>
    internal static long EstimateTokens(long characters) => Math.Max(1, (characters + 3) / 4);

    private static long InputChars(IReadOnlyList<ChatMessage> messages) =>
        messages.Sum(m => (long)(m.Text?.Length ?? 0));

    /// <summary>
    /// The Microsoft Agent Framework already records every tool call this turn made as
    /// <see cref="FunctionCallContent"/> items on the response's messages — this is a pure
    /// projection over data already returned, not a second model call.
    /// </summary>
    private static IReadOnlyList<string> ExtractToolsInvoked(IEnumerable<ChatMessage> messages) =>
        [.. messages
            .SelectMany(m => m.Contents)
            .OfType<FunctionCallContent>()
            .Select(c => c.Name)];

    /// <summary>
    /// Determines which session this request belongs to and what history it starts from.
    /// </summary>
    private async Task<(string SessionId, IReadOnlyList<ConversationTurn> History)> ResolveSessionAsync(
        SessionOwner owner,
        string? suppliedSessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // No identifier supplied: mint one. Reading the store first would be a guaranteed miss
        // against a key created microseconds ago, and would log a history load that never happened.
        //
        // A malformed identifier is treated the same way (002 FR-007, and the clarification at
        // spec.md:78). This also keeps caller-controlled text out of the Redis key space and out of
        // anything echoed back — the identifier is returned on the store-unavailable path and in the
        // 500 body, so it must be a value this service minted, not arbitrary input.
        if (!SessionIds.IsWellFormed(suppliedSessionId))
        {
            return (MintSession(now), []);
        }

        var result = await _store.GetHistoryAsync(owner, suppliedSessionId, cancellationToken);

        switch (result.Outcome)
        {
            case HistoryOutcome.Found:
                _logger.LogDebug("session.history_loaded {SessionIdPrefix} {TurnCount} {Timestamp}", SessionLogToken.For(suppliedSessionId), result.Turns.Count, now);
                return (suppliedSessionId, result.Turns);

            case HistoryOutcome.Missing:
                // 002 FR-007: an expired, unknown or malformed ID starts a fresh session rather
                // than surfacing an error.
                return (MintSession(now), []);

            case HistoryOutcome.Unavailable:
            default:
                // 003 FR-009: the store is unreachable, so whether this session exists is unknown.
                // Keep the caller's identifier and run statelessly; the conversation resumes intact
                // once the store recovers. The store has already logged session.degraded.
                return (suppliedSessionId, []);
        }
    }

    /// <summary>
    /// Writes turns to the store using a token that is deliberately NOT the request's.
    /// </summary>
    /// <remarks>
    /// The endpoint passes <c>HttpContext.RequestAborted</c>. Handing that to the store means a
    /// client disconnect cancels the write — on the failure path that silently defeats 002 FR-005,
    /// whose entire purpose is to survive the failure, and the swallowed cancellation surfaces as a
    /// <c>session.degraded</c> warning blaming Redis for something Redis did not do. On the success
    /// path it discards both turns after the model call has already been paid for. Persistence is
    /// cheap, bounded, and worth completing after the caller has gone. "Bounded" means
    /// <c>Session:StoreTimeoutMilliseconds</c>. Returns whether the store confirmed the save.
    /// </remarks>
    private Task<bool> PersistAsync(SessionOwner owner, string sessionId, IReadOnlyList<ConversationTurn> turns, ConversationSessionOptions options) =>
        _store.AppendTurnsAsync(owner, sessionId, turns, options, CancellationToken.None);

    private string MintSession(DateTimeOffset now)
    {
        var sessionId = Guid.NewGuid().ToString();
        _logger.LogInformation("session.created {SessionIdPrefix} {Timestamp}", SessionLogToken.For(sessionId), now);
        return sessionId;
    }
}
