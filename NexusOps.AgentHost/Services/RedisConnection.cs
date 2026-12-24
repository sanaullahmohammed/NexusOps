using StackExchange.Redis;

namespace NexusOps.AgentHost.Services;

/// <summary>
/// The connection to Redis, made on another thread (feature 043 D4). The registration of
/// <c>AddRedisClient</c> connects at its first use, and that blocks the thread for up to 15 seconds if Redis
/// does not answer. Awaited here, the wait falls under the limit that each caller sets for its call.
/// </summary>
public sealed class RedisConnection(IServiceProvider services)
{
    private readonly Lock _lock = new();
    private Task<IConnectionMultiplexer>? _connecting;

    /// <summary>The database, as soon as there is a connection. An attempt that failed is made again at the next use.</summary>
    public async Task<IDatabase> GetDatabaseAsync()
    {
        Task<IConnectionMultiplexer> connecting;
        lock (_lock)
        {
            if (_connecting is null or { IsFaulted: true } or { IsCanceled: true })
            {
                _connecting = Task.Run(services.GetRequiredService<IConnectionMultiplexer>);
            }
            connecting = _connecting;
        }
        return (await connecting).GetDatabase();
    }
}
