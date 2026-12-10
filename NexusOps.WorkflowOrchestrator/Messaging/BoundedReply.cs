using MassTransit;

namespace NexusOps.WorkflowOrchestrator.Messaging;

/// <summary>
/// Sends a saga's reply to the address the requester gave, under a bound (feature 028 FR-003,
/// research D8). A send to an address the orchestrator may not use does not fail: the bus keeps
/// retrying until its token is cancelled, which for a consume context is shutdown, so one such
/// reply would pin a consumer slot indefinitely. A reply is best-effort in any case (the
/// requester times out on its own), so a send that exceeds <c>timeout</c> is logged as
/// <c>bus.reply_dropped</c> and the saga carries on: its transition and outbox publishes commit.
/// </summary>
public static partial class BoundedReply
{
    /// <summary>
    /// Sends <paramref name="message"/> to <paramref name="address"/> with <paramref name="requestId"/> set
    /// when present, so the requester's client correlates it. Returns normally once it has dropped
    /// the reply for taking longer than <paramref name="timeout"/>. Any other exception, including
    /// the consume context's own cancellation, propagates, with MassTransit's retry and error queue.
    /// </summary>
    /// <param name="reference">The saga's correlation id, logged so a dropped reply can be tied to its action.</param>
    public static Task SendAsync<T>(
        ConsumeContext context, Uri address, T message, Guid? requestId, TimeSpan timeout, ILogger logger, Guid reference)
        where T : class =>
        SendAsync(context, context.CancellationToken, address, message, requestId, timeout, logger, reference);

    /// <summary>
    /// The same, for any <see cref="ISendEndpointProvider"/>, with the token that stands for the
    /// consume context's own cancellation.
    /// </summary>
    public static async Task SendAsync<T>(
        ISendEndpointProvider provider, CancellationToken consumeCancellation, Uri address, T message, Guid? requestId,
        TimeSpan timeout, ILogger logger, Guid reference)
        where T : class
    {
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(consumeCancellation, timeoutSource.Token);

        var send = SendCoreAsync(provider, address, message, requestId, linked.Token);
        try
        {
            // WaitAsync returns when the token fires even if the endpoint ignores it, which the
            // bound must not depend on.
            await send.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !consumeCancellation.IsCancellationRequested)
        {
            // The abandoned send was cancelled with the token. A late fault is still observed.
            _ = send.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            ReplyDropped(logger, reference, DestinationName(address), (int)Math.Ceiling(timeout.TotalSeconds));
        }
    }

    private static async Task SendCoreAsync<T>(ISendEndpointProvider provider, Uri address, T message, Guid? requestId, CancellationToken cancellationToken)
        where T : class
    {
        var endpoint = await provider.GetSendEndpoint(address).ConfigureAwait(false);
        if (requestId is null)
        {
            await endpoint.Send(message, cancellationToken).ConfigureAwait(false);
            return;
        }

        await endpoint.Send(message, Pipe.Execute<SendContext<T>>(c => c.RequestId = requestId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The reply's exchange or queue name: the last path segment of the address, which holds no identity.
    /// </summary>
    private static string DestinationName(Uri address) =>
        address.Segments.Length == 0 ? address.Host : address.Segments[^1].Trim('/');

    [LoggerMessage(EventId = 2801, Level = LogLevel.Warning,
        Message = "bus.reply_dropped {Reference} {Destination} {TimeoutSeconds}")]
    private static partial void ReplyDropped(ILogger logger, Guid reference, string destination, int timeoutSeconds);
}
