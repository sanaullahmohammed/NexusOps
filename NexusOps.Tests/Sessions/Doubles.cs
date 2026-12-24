using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Dtos;

namespace NexusOps.Tests.Sessions;

/// <summary>An <see cref="AIAgent"/> that answers from a supplied handler, recording what it was asked.</summary>
public sealed class FakeAgent(Func<IEnumerable<ChatMessage>, string> respond) : AIAgent
{
    /// <summary>An agent that always fails, for exercising the failure path.</summary>
    public static FakeAgent Failing(string message = "model unavailable") =>
        new(_ => throw new InvalidOperationException(message));

    public static FakeAgent Echoing(string reply = "ok") => new(_ => reply);

    /// <summary>An agent whose reply message carries a <see cref="FunctionCallContent"/> per named
    /// tool, for exercising 007's ToolsInvoked extraction without a real model call.</summary>
    public static FakeAgent InvokingTools(params string[] toolNames)
    {
        var agent = new FakeAgent(_ => "ok") { ToolNamesToReport = toolNames };
        return agent;
    }

    /// <summary>Token usage the response reports (feature 018 accounting); null reports none.</summary>
    public UsageDetails? UsageToReport { get; init; }

    /// <summary>Tool names <see cref="RunCoreAsync"/> reports as invoked, via <see cref="InvokingTools"/>.</summary>
    private string[] ToolNamesToReport { get; init; } = [];

    /// <summary>The messages passed on the most recent call — history plus the new user turn.</summary>
    public List<ChatMessage> LastMessages { get; private set; } = [];

    public int CallCount { get; private set; }

    protected override Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session,
        AgentRunOptions? options,
        CancellationToken cancellationToken)
    {
        LastMessages = messages.ToList();
        CallCount++;
        var text = respond(LastMessages);

        var reply = new ChatMessage(ChatRole.Assistant, text);
        foreach (var toolName in ToolNamesToReport)
        {
            reply.Contents.Add(new FunctionCallContent(callId: Guid.NewGuid().ToString(), name: toolName, arguments: null!));
        }

        return Task.FromResult(new AgentResponse(reply) { Usage = UsageToReport });
    }

    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages, AgentSession? session, AgentRunOptions? options, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement element, JsonSerializerOptions? options, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}

/// <summary>
/// An <see cref="IConversationStore"/> whose retrieval outcome is dictated by the test, so that
/// "session absent" and "store unreachable" can be exercised separately.
/// </summary>
public sealed class FakeConversationStore : IConversationStore
{
    private readonly Dictionary<string, List<ConversationTurn>> _sessions = [];

    /// <summary>When true, every retrieval reports the store as unreachable.</summary>
    public bool IsUnavailable { get; set; }

    /// <summary>
    /// When false, every save is dropped and reported unconfirmed, as a save cut off by the store's
    /// time bound is (021 FR-013). Retrieval is unaffected.
    /// </summary>
    public bool ConfirmSaves { get; set; } = true;

    /// <summary>When true, <see cref="GetHistoryAsync"/> throws if its token is already cancelled.</summary>
    public bool HonourCancellation { get; set; }

    /// <summary>Session IDs passed to <see cref="AppendTurnsAsync"/>, in order.</summary>
    public List<string> AppendedTo { get; } = [];

    /// <summary>The owner passed on every call (read, save and delete), in order (feature 025).</summary>
    public List<SessionOwner> Owners { get; } = [];

    /// <summary>What <see cref="DeleteSessionAsync"/> reports: true when the deletion was confirmed.</summary>
    public bool ConfirmDeletes { get; set; } = true;

    /// <summary>Number of times history retrieval was attempted.</summary>
    public int GetCallCount { get; private set; }

    public void Seed(string sessionId, params ConversationTurn[] turns) => _sessions[sessionId] = [.. turns];

    public IReadOnlyList<ConversationTurn> TurnsFor(string sessionId) =>
        _sessions.TryGetValue(sessionId, out var turns) ? turns : [];

    public Task<HistoryResult> GetHistoryAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default)
    {
        GetCallCount++;
        Owners.Add(owner);

        if (HonourCancellation)
            cancellationToken.ThrowIfCancellationRequested();

        if (IsUnavailable)
            return Task.FromResult(HistoryResult.Unavailable());

        return Task.FromResult(_sessions.TryGetValue(sessionId, out var turns)
            ? HistoryResult.Found(turns)
            : HistoryResult.Missing());
    }

    public Task<bool> AppendTurnsAsync(SessionOwner owner, string sessionId, IReadOnlyList<ConversationTurn> newTurns, ConversationSessionOptions options, CancellationToken cancellationToken = default)
    {
        AppendedTo.Add(sessionId);
        Owners.Add(owner);

        if (IsUnavailable || !ConfirmSaves)
            return Task.FromResult(false);   // degraded: the write is dropped and reported unconfirmed

        if (!_sessions.TryGetValue(sessionId, out var turns))
        {
            turns = [];
            _sessions[sessionId] = turns;
        }

        turns.AddRange(newTurns);

        if (turns.Count > options.MaxTurns)
            turns.RemoveRange(0, turns.Count - options.MaxTurns);

        return Task.FromResult(true);
    }

    public Task<bool> DeleteSessionAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default)
    {
        Owners.Add(owner);
        _sessions.Remove(sessionId);
        return Task.FromResult(ConfirmDeletes);
    }
}

/// <summary>A reader that finds no pending request (feature 037).</summary>
public sealed class NoOpPendingApprovalReader : IPendingApprovalReader
{
    public static readonly NoOpPendingApprovalReader Instance = new();

    public IReadOnlyList<PendingApproval> Read(IEnumerable<ChatMessage> messages) => [];
}

/// <summary>A daily token budget that never refuses and records nothing (feature 018).</summary>
public sealed class NoOpDailyTokenBudget : IDailyTokenBudget
{
    public static readonly NoOpDailyTokenBudget Instance = new();

    public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public bool IsExhausted() => false;
    public bool IsCallerExhausted(SessionOwner caller) => false;
    public Task RefreshIfStaleAsync(SessionOwner? caller) => Task.CompletedTask;
    public Task RecordAsync(long tokens, SessionOwner caller) => Task.CompletedTask;
    public long TotalToday => 0;
    public int SecondsUntilReset() => 1;
}

/// <summary>A daily token budget that records every charge, for feature 018's accounting tests.</summary>
public sealed class RecordingDailyTokenBudget : IDailyTokenBudget
{
    public List<long> Charges { get; } = [];

    /// <summary>The caller of each charge, in the same order (feature 043).</summary>
    public List<SessionOwner> ChargedTo { get; } = [];

    public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public bool IsExhausted() => false;
    public bool IsCallerExhausted(SessionOwner caller) => false;
    public Task RefreshIfStaleAsync(SessionOwner? caller) => Task.CompletedTask;
    public Task RecordAsync(long tokens, SessionOwner caller)
    {
        Charges.Add(tokens);
        ChargedTo.Add(caller);
        return Task.CompletedTask;
    }
    public long TotalToday => Charges.Sum();
    public int SecondsUntilReset() => 1;
}
