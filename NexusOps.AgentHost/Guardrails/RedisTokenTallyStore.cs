using NexusOps.AgentHost.Services;
using StackExchange.Redis;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The daily tally in Redis (feature 018 research D4). There is one hash per UTC day, and one per day and
/// caller, named by a digest of the caller (feature 043 D1). Each has one field per AgentHost instance holding that instance's cumulative tokens. A Lua script raises the
/// field only if the new value is higher, so writes are atomic and idempotent, and it returns the sum
/// of all fields and the value that it found. The store uses the one connection
/// that <c>AddRedisClient</c> registers, shared with the session store (feature 021 research D1).
/// </summary>
public sealed class RedisTokenTallyStore(RedisConnection redis) : ITokenTallyStore
{
    /// <summary>Kept past its day so a late reader near midnight still finds it; then Redis drops it.</summary>
    private static readonly TimeSpan Expiry = TimeSpan.FromDays(2);

    private const string PublishScript = """
        local found = tonumber(redis.call('HGET', KEYS[1], ARGV[1]) or '0')
        local current = found
        local sent = tonumber(ARGV[2])
        if sent > current then
          redis.call('HSET', KEYS[1], ARGV[1], sent)
          current = sent
        end
        if redis.call('TTL', KEYS[1]) < 0 then
          redis.call('EXPIRE', KEYS[1], ARGV[3])
        end
        local total = 0
        for _, value in ipairs(redis.call('HVALS', KEYS[1])) do
          total = total + tonumber(value)
        end
        return { total, current, found }
        """;

    public static RedisKey KeyFor(DateOnly day, SessionOwner? caller) => caller is null
        ? $"nexusops:chat-tokens:{day:yyyy-MM-dd}"
        : $"nexusops:chat-tokens:{day:yyyy-MM-dd}:{caller}";

    public Task ConnectAsync() => redis.GetDatabaseAsync();

    public async Task<TallyReading> PublishAsync(DateOnly day, SessionOwner? caller, string instance, long instanceTotal, CancellationToken cancellationToken = default)
    {
        var result = (RedisResult[])(await (await redis.GetDatabaseAsync()).ScriptEvaluateAsync(
            PublishScript,
            [KeyFor(day, caller)],
            [instance, instanceTotal, (long)Expiry.TotalSeconds]))!;
        return new TallyReading((long)result[0], (long)result[1], (long)result[2]);
    }
}
