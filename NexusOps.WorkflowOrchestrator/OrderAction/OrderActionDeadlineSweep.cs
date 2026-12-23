using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Messages;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The periodic check for overdue actions (feature 032, FR-002, FR-027, research D1). It checks when the
/// orchestrator starts and then every <c>OrderAction:SweepIntervalSeconds</c>. One check reads how many
/// actions wait (for the gauges), reads the references of the overdue ones, and publishes one
/// <see cref="OrderActionOverdue"/> for each. It never changes a row: the saga receives the message,
/// compares the action's own deadline with the clock, and decides.
/// <para>
/// It publishes through the singleton <see cref="IBus"/>, never the scoped <c>IPublishEndpoint</c>, which
/// goes through the bus outbox and would keep the message for a <c>SaveChanges</c> that never comes.
/// </para>
/// <para>
/// Every read and every publish gets at most <see cref="CallBound"/>, twice over: a token that is
/// cancelled then, and a stop of the waiting itself, because a refused publish or a read on a database
/// that hangs may ignore its token. A call that was given up is observed, so a late fault never surfaces
/// as an unobserved task exception. A failure ends the check, never the service: an exception that left a
/// hosted service would stop the host, so only shutdown ends the loop.
/// </para>
/// <para>
/// A read that was given up keeps the check's scope until it ends (research P8): disposing of a scope
/// whose read is still running blocks for about a minute and then throws. In every other case the check
/// disposes of its scope when it ends.
/// </para>
/// </summary>
public sealed class OrderActionDeadlineSweep(
    IServiceScopeFactory scopes,
    IBus bus,
    IOptions<OrderActionLifecycleOptions> options,
    OrderActionDeadlines deadlines,
    OrderActionMetrics metrics,
    TimeProvider clock,
    ILogger<OrderActionDeadlineSweep> logger) : BackgroundService
{
    /// <summary>The longest one read or one publish may take.</summary>
    public static readonly TimeSpan DefaultCallBound = TimeSpan.FromSeconds(5);

    /// <summary>How long an <see cref="OrderActionOverdue"/> may wait in the queue. A stale one does no harm, and a long life lets a redelivery after a crash still send the notification (research D12).</summary>
    public static readonly TimeSpan MessageTimeToLive = TimeSpan.FromHours(1);

    /// <summary>The longest one read or one publish may take. A test shortens it.</summary>
    public TimeSpan CallBound { get; set; } = DefaultCallBound;

    // Held so that the policy's start time is the moment the host starts, not the moment of the first message.
    private readonly OrderActionDeadlines _deadlines = deadlines;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting: the first check may begin with a call that completes at once.
        await Task.Yield();

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.SweepIntervalSeconds));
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

    /// <summary>
    /// Makes one check. Nothing leaves it: a failure is logged as <c>order_action.sweep_failed</c> with
    /// the exception's type only, and shutdown returns quietly.
    /// </summary>
    public async Task CheckAsync(CancellationToken stoppingToken)
    {
        try
        {
            await CheckCoreAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown, not a failure.
        }
        catch (Exception ex)
        {
            // The type only: the message of a database or bus exception can hold a host name or a query.
            OrderActionSagaLog.SweepFailed(logger, ex.GetType().Name);
        }
    }

    private async Task CheckCoreAsync(CancellationToken stoppingToken)
    {
        var scope = scopes.CreateAsyncScope();
        var abandoned = new AbandonedReads();
        try
        {
            // One reading of the clock for the whole check.
            var now = clock.GetUtcNow();
            var reader = scope.ServiceProvider.GetRequiredService<IOrderActionReader>();

            PendingBacklog backlog;
            try
            {
                backlog = await CallAsync(ct => reader.ReadBacklogAsync(now, ct), stoppingToken, abandoned).ConfigureAwait(false);
            }
            catch
            {
                // No reading is not "nothing waits": the gauges report nothing until a check reads again.
                metrics.SetBacklog(null);
                throw;
            }

            metrics.SetBacklog(backlog);

            var due = await CallAsync(ct => reader.ReadOverdueAsync(now, ct), stoppingToken, abandoned).ConfigureAwait(false);
            if (due.Count == 0) return;

            OrderActionSagaLog.Sweep(logger, due.Count);
            foreach (var reference in due)
            {
                // The first publish that fails ends the check: a refused or hanging bus would otherwise
                // cost one bound per reference.
                await CallAsync(ct => PublishAsync(reference, ct), stoppingToken, abandoned: null).ConfigureAwait(false);
            }
        }
        finally
        {
            if (abandoned.Read is { } read)
            {
                // Do not wait for it, and let nothing of it escape.
                _ = DisposeWhenEndedAsync(read, scope);
            }
            else
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> PublishAsync(Guid reference, CancellationToken cancellationToken)
    {
        await bus.Publish(
            new OrderActionOverdue(reference),
            Pipe.Execute<PublishContext<OrderActionOverdue>>(c => c.TimeToLive = MessageTimeToLive),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The read that the check gave up, if any, whose scope must outlive the check.</summary>
    private sealed class AbandonedReads
    {
        public Task? Read { get; set; }
    }

    /// <summary>
    /// Runs one read or publish for at most <see cref="CallBound"/>. A call that is still running when the
    /// bound or shutdown stops the wait is observed, and a read is also recorded in <paramref name="abandoned"/>.
    /// The bound ends as a <see cref="TimeoutException"/>.
    /// </summary>
    private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken stoppingToken, AbandonedReads? abandoned)
    {
        using var timeoutSource = new CancellationTokenSource(CallBound);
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
            if (abandoned is not null && !task.IsCompleted) abandoned.Read = task;

            if (stoppingToken.IsCancellationRequested) throw;
            if (timeoutSource.IsCancellationRequested) throw new TimeoutException();
            throw;
        }
    }

    /// <summary>Disposes of the scope once the abandoned read has ended, however it ended. Nothing of it escapes.</summary>
    private static async Task DisposeWhenEndedAsync(Task read, AsyncServiceScope scope)
    {
        try
        {
            await read.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Observed. The read's own failure was already reported as a timeout.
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
