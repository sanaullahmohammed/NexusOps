using System.Reflection;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace NexusOps.Tests.Orders;

/// <summary>
/// A consume context whose reply throws, in the style of the <c>DispatchProxy</c> fakes of
/// <c>Bus/BoundedRequestTests.cs</c>. It answers only the members a request/response consumer
/// uses (<c>Message</c>, <c>CancellationToken</c>, <c>RespondAsync</c>) and fails loudly on any other.
/// </summary>
internal class ThrowingContext<TMessage> : DispatchProxy
    where TMessage : class
{
    public TMessage Message { get; set; } = null!;
    public bool FaultedTask { get; set; }
    public int Replies { get; private set; }

    /// <param name="faultedTask">Return a faulted task instead of throwing synchronously.</param>
    public static (ConsumeContext<TMessage> Context, ThrowingContext<TMessage> Handle) Build(TMessage message, bool faultedTask)
    {
        var proxy = Create<ConsumeContext<TMessage>, ThrowingContext<TMessage>>();
        var handle = (ThrowingContext<TMessage>)(object)proxy;
        handle.Message = message;
        handle.FaultedTask = faultedTask;
        return (proxy, handle);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod?.Name)
        {
            case "get_Message":
                return Message;
            case "get_CancellationToken":
                return CancellationToken.None;
            case "RespondAsync":
                Replies++;
                var failure = new InvalidOperationException("reply refused");
                if (FaultedTask)
                {
                    return Task.FromException(failure);
                }

                throw failure;
            default:
                throw new NotSupportedException($"Unexpected call to {targetMethod?.Name}.");
        }
    }
}

/// <summary>An <see cref="ILogger{T}"/> over an existing logger, for building a consumer without a container.</summary>
internal sealed class LoggerOf<T>(ILogger inner) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        inner.Log(logLevel, eventId, state, exception, formatter);
}
