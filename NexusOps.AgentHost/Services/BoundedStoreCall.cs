namespace NexusOps.AgentHost.Services;

/// <summary>
/// Bounds one session store call (021 research D5). StackExchange.Redis cannot cancel a command once
/// it is queued, so the caller stops waiting and abandons it. An abandoned command usually still lands
/// on the server, never twice (research E4), which is why a timed-out save means "outcome unknown".
/// Nothing is retried.
/// </summary>
internal static class BoundedStoreCall
{
    public static async Task<T> RunAsync<T>(Task<T> call, TimeSpan bound, CancellationToken ct)
    {
        try
        {
            return await call.WaitAsync(bound, ct);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            Observe(call);
            throw;
        }
    }

    public static async Task RunAsync(Task call, TimeSpan bound, CancellationToken ct)
    {
        try
        {
            await call.WaitAsync(bound, ct);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            Observe(call);
            throw;
        }
    }

    /// <summary>Marks a late fault of the abandoned call as observed.</summary>
    private static void Observe(Task call) =>
        call.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
