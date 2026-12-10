using StackExchange.Redis;

namespace NexusOps.AgentHost.Services;

/// <summary>
/// The Redis implementation of <see cref="ISessionListStore"/>, and the only code that touches
/// <see cref="IDatabase"/> for sessions. A save is one Lua script rather than MULTI/EXEC (021 research
/// D2): inside MULTI, EXPIRE still runs after a failed RPUSH, so a <c>WRONGTYPE</c> key would have its
/// window restarted. The script aborts at the failing RPUSH before LTRIM or EXPIRE.
/// </summary>
public sealed class RedisSessionListStore(IConnectionMultiplexer redis) : ISessionListStore
{
    /// <summary>ARGV[1] = cap, ARGV[2] = window in seconds, ARGV[3..] = messages in order.</summary>
    private const string SaveScript = """
        redis.call('RPUSH', KEYS[1], unpack(ARGV, 3))
        redis.call('LTRIM', KEYS[1], -tonumber(ARGV[1]), -1)
        redis.call('EXPIRE', KEYS[1], ARGV[2])
        return redis.call('LLEN', KEYS[1])
        """;

    public async Task AppendAsync(string key, IReadOnlyList<string> elements, int maxElements, TimeSpan ttl)
    {
        // RPUSH needs at least one value.
        if (elements.Count == 0)
            return;

        var args = new RedisValue[elements.Count + 2];
        args[0] = maxElements;
        args[1] = (long)ttl.TotalSeconds;
        for (var i = 0; i < elements.Count; i++)
            args[i + 2] = elements[i];

        await redis.GetDatabase().ScriptEvaluateAsync(SaveScript, [(RedisKey)key], args);
    }

    public async Task<IReadOnlyList<string>> ReadAsync(string key)
    {
        var values = await redis.GetDatabase().ListRangeAsync(key, 0, -1);
        return [.. values.Select(v => (string)v!)];
    }

    public Task RefreshAsync(string key, TimeSpan ttl) => redis.GetDatabase().KeyExpireAsync(key, ttl);

    public Task<bool> DeleteAsync(string key) => redis.GetDatabase().KeyDeleteAsync(key);
}
