using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Configuration;
using StackExchange.Redis;

namespace NexusOps.AgentHost.Services;

/// <summary>
/// Conversation history over <see cref="ISessionListStore"/>: one Redis list per session, one JSON
/// element per message (021 research D2, D4, D9). A save is a single atomic append.
/// </summary>
public sealed class RedisConversationStore(
    ISessionListStore store,
    IOptions<ConversationSessionOptions> options,
    ILogger<RedisConversationStore> logger) : IConversationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static string Key(SessionOwner owner, string sessionId) => $"nexusops:session:v3:{owner}:{sessionId}";

    private TimeSpan Bound(ConversationSessionOptions o) => TimeSpan.FromMilliseconds(o.StoreTimeoutMilliseconds);

    public async Task<HistoryResult> GetHistoryAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default)
    {
        var key = Key(owner, sessionId);
        var bound = Bound(options.Value);
        var window = TimeSpan.FromMinutes(options.Value.SlidingExpirationMinutes);
        var clock = Stopwatch.StartNew();
        try
        {
            var elements = await BoundedStoreCall.RunAsync(store.ReadAsync(key), bound, cancellationToken);

            // Reached the store and it holds nothing: the session expired or never existed.
            if (elements.Count == 0)
                return HistoryResult.Missing();

            var turns = TryParse(elements);
            if (turns is null)
            {
                // Unreadable data is treated as an expired session (FR-008): logged once, never
                // refreshed (so it can age out), and removed best-effort. The DEL can race a save
                // landing on the same key and drop it; that is accepted (research D3), because the
                // alternative, leaving unreadable data to break every read, is worse.
                LogDegraded(sessionId, new JsonException("Unreadable stored message."), historyLoadedBeforeFailure: true, turnCountLoaded: elements.Count);
                await BestEffortAsync(() => store.DeleteAsync(key), bound - clock.Elapsed);
                return HistoryResult.Missing();
            }

            // Best-effort: restarts the sliding window, as a read always has. It shares the read's
            // bound, so a stalled EXPIRE never makes a healthy read cost two bounds.
            await BestEffortAsync(() => store.RefreshAsync(key, window), bound - clock.Elapsed);

            return HistoryResult.Found(turns);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller disconnected. That is not a store fault: neither log it nor report Unavailable (D8).
            throw;
        }
        catch (RedisServerException ex) when (IsWrongType(ex))
        {
            // The key holds some other type: not ours, so unreadable, and treated as expired.
            LogDegraded(sessionId, ex, historyLoadedBeforeFailure: false, turnCountLoaded: 0);
            await BestEffortAsync(() => store.DeleteAsync(key), bound - clock.Elapsed);
            return HistoryResult.Missing();
        }
        catch (Exception ex)
        {
            // Could not read the store. Whether the session exists is unknown, so the caller must
            // not treat this as an absent session — see HistoryResult and 003 FR-009.
            LogDegraded(sessionId, ex, historyLoadedBeforeFailure: false, turnCountLoaded: 0);
            return HistoryResult.Unavailable();
        }
    }

    public async Task<bool> AppendTurnsAsync(SessionOwner owner, string sessionId, IReadOnlyList<ConversationTurn> newTurns, ConversationSessionOptions sessionOptions, CancellationToken cancellationToken = default)
    {
        if (newTurns.Count == 0)
            return true;

        try
        {
            var elements = newTurns.Select(t => JsonSerializer.Serialize(t, JsonOptions)).ToList();
            await BoundedStoreCall.RunAsync(
                store.AppendAsync(Key(owner, sessionId), elements, sessionOptions.MaxTurns, TimeSpan.FromMinutes(sessionOptions.SlidingExpirationMinutes)),
                Bound(sessionOptions),
                cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            LogDegraded(sessionId, ex, historyLoadedBeforeFailure: false, turnCountLoaded: 0);
            return false;
        }
    }

    public async Task<bool> DeleteSessionAsync(SessionOwner owner, string sessionId, CancellationToken cancellationToken = default)
    {
        try
        {
            var removed = await BoundedStoreCall.RunAsync(store.DeleteAsync(Key(owner, sessionId)), Bound(options.Value), cancellationToken);
            logger.LogInformation("session.ended {SessionIdPrefix} {Removed}", SessionLogToken.For(sessionId), removed);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A cancelled caller is not a store fault (FR-009): nothing to report, and nothing confirmed.
            return false;
        }
        catch (Exception ex)
        {
            LogDegraded(sessionId, ex, historyLoadedBeforeFailure: false, turnCountLoaded: 0);
            return false;
        }
    }

    /// <summary>Runs a follow-up call within what is left of the read's bound; skipped when nothing is left, and any failure is ignored.</summary>
    private static async Task BestEffortAsync(Func<Task> call, TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
            return;

        try { await BoundedStoreCall.RunAsync(call(), remaining, CancellationToken.None); }
        catch { /* best effort */ }
    }

    /// <summary>Every element as a message, or <see langword="null"/> when any one is unreadable.</summary>
    private static List<ConversationTurn>? TryParse(IReadOnlyList<string> elements)
    {
        var turns = new List<ConversationTurn>(elements.Count);
        foreach (var element in elements)
        {
            ConversationTurn? turn;
            try { turn = JsonSerializer.Deserialize<ConversationTurn>(element, JsonOptions); }
            catch (JsonException) { return null; }

            if (turn is null || turn.Content is null || turn.Role is not ("user" or "assistant"))
                return null;
            turns.Add(turn);
        }
        return turns;
    }

    private static bool IsWrongType(RedisServerException ex) =>
        ex.Message.StartsWith("WRONGTYPE", StringComparison.Ordinal);

    /// <summary>
    /// Maps a store fault to one of four categories (021 research D8). <c>configuration</c> now means
    /// auth/ACL faults, the misconfiguration a Redis-direct store can actually hit.
    /// </summary>
    internal static string Classify(Exception ex) => ex switch
    {
        TimeoutException => "timeout",
        JsonException => "serialisation",
        RedisServerException r when IsWrongType(r) => "serialisation",
        RedisConnectionException { FailureType: ConnectionFailureType.AuthenticationFailure } => "configuration",
        RedisServerException r when r.Message.StartsWith("NOAUTH", StringComparison.Ordinal)
            || r.Message.StartsWith("WRONGPASS", StringComparison.Ordinal)
            || r.Message.StartsWith("NOPERM", StringComparison.Ordinal) => "configuration",
        _ => "connection"
    };

    private void LogDegraded(string sessionId, Exception ex, bool historyLoadedBeforeFailure, int turnCountLoaded)
    {
        var errorCategory = Classify(ex);

        logger.LogWarning(
            "session.degraded {SessionIdPrefix} {ErrorCategory} {HistoryLoadedBeforeFailure} {TurnCountLoaded} {Timestamp}",
            SessionLogToken.For(sessionId),
            errorCategory,
            historyLoadedBeforeFailure,
            turnCountLoaded,
            DateTimeOffset.UtcNow);
    }
}
