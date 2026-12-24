using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace NexusOps.AgentHost.Model;

/// <summary>
/// Sees every call to the model (feature 043 D5, D6). It sits directly around the model's client, below the tool
/// loop, so a failure of a tool or of a store is never taken for one of the model. It ends a call after the time
/// limit, names the kind of a failure, keeps <see cref="ModelState"/>, counts, and throws a
/// <see cref="ModelCallException"/>. <c>AgentService</c> writes the log line, because it knows the conversation.
/// </summary>
/// <param name="inner">The model's client.</param>
/// <param name="limit">The longest one call may take, with all tries of the client.</param>
/// <param name="saysFailed">Whether the provider's own object, of an answer or of a part of one, marks it as failed.</param>
/// <param name="state">What the health answer reads.</param>
/// <param name="metrics">The counter of failures.</param>
/// <param name="logger">For the line that says that the model works again.</param>
public sealed class ModelWatchingChatClient(
    IChatClient inner, TimeSpan limit, Func<object?, bool> saysFailed, ModelState state, ModelMetrics metrics, ILogger logger)
    : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var lastStatus = LastStatusPolicy.Begin();
        using var bound = Bound(cancellationToken);
        ChatResponse response;
        try
        {
            response = await base.GetResponseAsync(messages, options, bound.Token);
        }
        catch (Exception ex)
        {
            throw Failure(ex, lastStatus, bound, cancellationToken);
        }

        if (saysFailed(response.RawRepresentation))
        {
            throw Failed(new ModelFailure(ModelFailure.Failed));
        }

        Succeeded();
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var lastStatus = LastStatusPolicy.Begin();
        using var bound = Bound(cancellationToken);
        await using var updates = base.GetStreamingResponseAsync(messages, options, bound.Token).GetAsyncEnumerator(bound.Token);
        while (true)
        {
            ChatResponseUpdate update;
            try
            {
                if (!await updates.MoveNextAsync())
                {
                    break;
                }
                update = updates.Current;
            }
            catch (Exception ex)
            {
                throw Failure(ex, lastStatus, bound, cancellationToken);
            }

            if (saysFailed(update.RawRepresentation))
            {
                throw Failed(new ModelFailure(ModelFailure.Failed));
            }
            yield return update;
        }

        Succeeded();
    }

    private CancellationTokenSource Bound(CancellationToken caller)
    {
        var bound = CancellationTokenSource.CreateLinkedTokenSource(caller);
        bound.CancelAfter(limit);
        return bound;
    }

    private Exception Failure(Exception exception, StrongBox<int> lastStatus, CancellationTokenSource bound, CancellationToken caller)
    {
        // The caller hung up, or the host is shutting down. Neither says anything about the model.
        if (caller.IsCancellationRequested)
        {
            return new OperationCanceledException(caller);
        }

        if (bound.IsCancellationRequested && exception is OperationCanceledException)
        {
            // If the provider's last word was an error status, the client was only waiting to try again.
            var status = Volatile.Read(ref lastStatus.Value);
            return Failed(status >= 400 ? new ModelFailure(ModelFailure.Refused, status) : new ModelFailure(ModelFailure.NoAnswer));
        }

        return Failed(ModelFailure.From(exception));
    }

    private ModelCallException Failed(ModelFailure failure)
    {
        state.Failed(failure);
        metrics.RecordFailure(failure);
        return new ModelCallException(failure);
    }

    private void Succeeded()
    {
        if (state.Succeeded() is { } before)
        {
            ModelLog.Recovered(logger, before.Failure.Kind, (long)before.Age.TotalSeconds);
        }
    }
}
