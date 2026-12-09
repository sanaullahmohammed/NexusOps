using StackExchange.Redis;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The shared daily tally in Redis (feature 018 research D4). There is one hash per UTC day, with one
/// field per AgentHost instance holding that instance's cumulative tokens. A Lua script raises the
/// field only if the new value is higher, so writes are atomic and idempotent, and it returns the sum
/// of all fields. The store uses the <see cref="IConnectionMultiplexer"/> that <c>AddRedisClient</c>
/// registers, shared with the session store (feature 021 research D1).
/// </summary>
public sealed class RedisTokenTallyStore(IConnectionMultiplexer redis) : ITokenTallyStore
{
    /// <summary>Kept past its day so a late reader near midnight still finds it; then Redis drops it.</summary>
    private static readonly TimeSpan Expiry = TimeSpan.FromDays(2);

    private const string PublishScript = """
        local current = tonumber(redis.call('HGET', KEYS[1], ARGV[1]) or '0')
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
        return { total, current }
        """;

    public static RedisKey KeyFor(DateOnly day) => $"nexusops:chat-tokens:{day:yyyy-MM-dd}";

    public async Task<TallyReading> PublishAsync(DateOnly day, string instance, long instanceTotal, CancellationToken cancellationToken = default)
    {
        var result = (RedisResult[])(await redis.GetDatabase().ScriptEvaluateAsync(
            PublishScript,
            [KeyFor(day)],
            [instance, instanceTotal, (long)Expiry.TotalSeconds]))!;
        return new TallyReading((long)result[0], (long)result[1]);
    }
}
