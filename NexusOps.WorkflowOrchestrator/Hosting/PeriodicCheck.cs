namespace NexusOps.WorkflowOrchestrator.Hosting;

/// <summary>
/// A check that runs when the orchestrator starts and then at a fixed interval (feature 041, research D5).
/// It holds what every such check must get right, and it names no domain concept: a subclass gives the
/// interval, one check, and the log line of a failure.
/// <para>
/// Every call that a check makes gets at most <see cref="CallBound"/>, twice over: a token that is
/// cancelled then, and a stop of the waiting itself, because a refused publish or a read on a database
/// that hangs may ignore its token. A call that was given up is observed, so a late fault never surfaces
/// as an unobserved task exception. A failure ends the check, never the service: an exception that left a
/// hosted service would stop the host, so only shutdown ends the loop.
/// </para>
/// <para>
/// A database call that was given up keeps the check's scope until it ends (feature 032, research P8):
/// disposing of a scope whose call is still running blocks for about a minute and then throws. In every
/// other case the check disposes of its scope when it ends.
/// </para>
/// </summary>
public abstract class PeriodicCheck(IServiceScopeFactory scopes) : BackgroundService
{
    /// <summary>The longest one call may take.</summary>
    public static readonly TimeSpan DefaultCallBound = TimeSpan.FromSeconds(5);

    /// <summary>The longest one call may take. A test shortens it.</summary>
    public TimeSpan CallBound { get; set; } = DefaultCallBound;

    /// <summary>The time from one check to the next.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>Makes one check. It may throw: the failure is logged by <see cref="LogFailure"/> and the next check runs.</summary>
    protected abstract Task CheckOnceAsync(CheckContext check);

    /// <summary>Logs a failed check. It gets the exception's type only: the message of a database or bus exception can hold a host name or a query.</summary>
    protected abstract void LogFailure(string exceptionType);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting: the first check may begin with a call that completes at once.
        await Task.Yield();

        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: the one way out of the loop, and not a failure.
        }
    }

    /// <summary>Makes one check. Nothing leaves it: a failure is logged, and shutdown returns quietly.</summary>
    public async Task CheckAsync(CancellationToken stoppingToken)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            var check = new CheckContext(scope.ServiceProvider, CallBound, stoppingToken);
            try
            {
                await CheckOnceAsync(check).ConfigureAwait(false);
            }
            finally
            {
                if (check.Abandoned is { } call)
                {
                    // Do not wait for it, and let nothing of it escape.
                    _ = DisposeWhenEndedAsync(call, scope);
                }
                else
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown, not a failure.
        }
        catch (Exception ex)
        {
            LogFailure(ex.GetType().Name);
        }
    }

    /// <summary>The most records that one portion of a clean-up reads and changes (feature 041, research D2): 42 ms at most in the trial.</summary>
    public const int Portion = 1000;

    /// <summary>
    /// Changes old records in portions of <see cref="Portion"/>, each a transaction of its own, until none
    /// is left, so that no other work waits long for a row. <paramref name="find"/> returns the references
    /// of at most that many due records, and <paramref name="change"/> changes those that are still due and
    /// returns their number. <paramref name="report"/> gets the sum once, also if a later portion fails, but
    /// not if nothing changed.
    /// </summary>
    protected static async Task ChangeInPortionsAsync(
        CheckContext check,
        Func<CancellationToken, Task<IReadOnlyList<Guid>>> find,
        Func<IReadOnlyList<Guid>, CancellationToken, Task<int>> change,
        Action<int> report)
    {
        var total = 0;
        try
        {
            while (true)
            {
                var found = await check.CallAsync(find).ConfigureAwait(false);
                if (found.Count == 0) return;

                var changed = await check.CallAsync(ct => change(found, ct)).ConfigureAwait(false);
                total += changed;

                // Nothing changed although records were due: somebody else was faster. The next run looks again.
                if (found.Count < Portion || changed == 0) return;
            }
        }
        finally
        {
            if (total > 0) report(total);
        }
    }

    /// <summary>One check's scope, and the bounded calls it makes.</summary>
    protected sealed class CheckContext(IServiceProvider services, TimeSpan callBound, CancellationToken stoppingToken)
    {
        /// <summary>The services of the check's own scope.</summary>
        public IServiceProvider Services => services;

        /// <summary>The database call that the check gave up, if any, whose scope must outlive the check.</summary>
        internal Task? Abandoned { get; private set; }

        /// <summary>Runs one call that uses the check's scope, such as a database read or write.</summary>
        public Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call) => RunAsync(call, usesScope: true);

        /// <summary>Runs one call that uses nothing of the check's scope, such as a publish on the singleton bus.</summary>
        public Task CallOutsideScopeAsync(Func<CancellationToken, Task> call) =>
            RunAsync(async ct => { await call(ct).ConfigureAwait(false); return true; }, usesScope: false);

        /// <summary>
        /// Runs one call for at most the bound. A call that is still running when the bound or shutdown stops
        /// the wait is observed, and recorded in <see cref="Abandoned"/> if it uses the scope. The bound ends
        /// as a <see cref="TimeoutException"/>.
        /// </summary>
        private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call, bool usesScope)
        {
            using var timeoutSource = new CancellationTokenSource(callBound);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeoutSource.Token);

            var task = call(linked.Token);
            try
            {
                // WaitAsync returns when the token fires even if the call ignores it.
                return await task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Also for a call that ended just after the wait did: its fault must not go unobserved.
                _ = task.ContinueWith(
                    static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                if (usesScope && !task.IsCompleted) Abandoned = task;

                if (stoppingToken.IsCancellationRequested) throw;
                if (timeoutSource.IsCancellationRequested) throw new TimeoutException();
                throw;
            }
        }
    }

    /// <summary>Disposes of the scope once the abandoned call has ended, however it ended. Nothing of it escapes.</summary>
    private static async Task DisposeWhenEndedAsync(Task call, AsyncServiceScope scope)
    {
        try
        {
            await call.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Observed. The call's own failure was already reported as a timeout.
        }

        try
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nothing can act on it, and it must never reach the host.
        }
    }
}
