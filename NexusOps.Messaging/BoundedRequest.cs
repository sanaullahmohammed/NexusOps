using MassTransit;

namespace NexusOps.Messaging;

/// <summary>
/// A request bound that covers the send as well as the wait (feature 028, FR-013).
/// </summary>
/// <remarks>
/// MassTransit's own request timeout starts only once the send has completed, and a send the broker
/// refuses is retried until a cancellation token fires (research D7, spike E6/E7). A caller that
/// passes only its own token therefore waits for as long as it is willing to, not for the timeout
/// configured on the client. This bound starts before the send. It is also handed to MassTransit, for its
/// own timeout and for how long the message stays in a queue that nobody reads (feature 043), so a client
/// needs no time of its own.
/// </remarks>
public static class BoundedRequest
{
    /// <summary>
    /// Sends <paramref name="message"/> and awaits a <typeparamref name="TResponse"/>, giving up after
    /// <paramref name="timeout"/> counted from the call, send included.
    /// </summary>
    /// <returns>The response.</returns>
    /// <exception cref="RequestTimeoutException">The bound elapsed first. It is the exception the client itself raises on a timeout, so a handler written for that one maps this unchanged.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled; it propagates as it would without the bound.</exception>
    public static async Task<Response<TResponse>> GetBoundedResponse<TRequest, TResponse>(
        this IRequestClient<TRequest> client,
        TRequest message,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        where TRequest : class
        where TResponse : class
    {
        using var bound = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, bound.Token);

        try
        {
            return await client.GetResponse<TResponse>(message, linked.Token, RequestTimeout.After(ms: (int)timeout.TotalMilliseconds)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Only the bound fired. The request id is the one MassTransit would have minted had the
            // send gone out; none exists here, so a fresh one stands in for it.
            throw new RequestTimeoutException(Guid.NewGuid().ToString());
        }
    }
}
