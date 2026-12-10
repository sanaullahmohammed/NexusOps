namespace NexusOps.AgentHost.Services;

/// <summary>
/// The Redis list operations the conversation store needs, and nothing else (021 research D6).
/// <c>RedisSessionListStore</c> is the only implementation that touches Redis; everything
/// above this seam (JSON, keys, the time bound, failure classification, logging) is testable offline.
/// </summary>
/// <remarks>
/// No method takes a cancellation token. StackExchange.Redis cannot cancel a command once it is
/// queued, so the caller bounds each call and abandons it instead (research D5).
/// </remarks>
public interface ISessionListStore
{
    /// <summary>
    /// Appends <paramref name="elements"/> in order, trims the list to its newest
    /// <paramref name="maxElements"/>, and sets its expiry to <paramref name="ttl"/>, as one atomic
    /// step with respect to every other caller (021 FR-001 to FR-003). An empty
    /// <paramref name="elements"/> does nothing.
    /// </summary>
    Task AppendAsync(string key, IReadOnlyList<string> elements, int maxElements, TimeSpan ttl);

    /// <summary>
    /// Returns every element, oldest first. An empty result means the key is absent: the store never
    /// holds an empty list.
    /// </summary>
    Task<IReadOnlyList<string>> ReadAsync(string key);

    /// <summary>Sets the key's expiry to <paramref name="ttl"/>, if the key exists.</summary>
    Task RefreshAsync(string key, TimeSpan ttl);

    /// <summary>Deletes the key, if it exists. True when a key was removed.</summary>
    Task<bool> DeleteAsync(string key);
}
