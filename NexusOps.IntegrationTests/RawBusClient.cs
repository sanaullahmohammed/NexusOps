using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace NexusOps.IntegrationTests;

/// <summary>
/// A raw AMQP client for probing what the broker lets a participant do, with no MassTransit in the
/// way (feature 028). A refusal is a channel close with reply code 403 and text
/// <c>ACCESS_REFUSED - &lt;access&gt; access to &lt;kind&gt; '&lt;name&gt;' in vhost '/' refused for user '&lt;user&gt;'</c>.
/// </summary>
internal static class RawBusClient
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    /// <summary>The way a channel was closed by the broker.</summary>
    public sealed record ChannelClose(int ReplyCode, string ReplyText);

    /// <summary>Opens a connection with a connection string from <see cref="WorkflowOrchestratorFixture.GetBusConnectionStringAsync"/>.</summary>
    public static async Task<IConnection> ConnectAsync(string connectionString, string clientName)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(connectionString),
            ClientProvidedName = clientName,
        };
        return await factory.CreateConnectionAsync();
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a fresh channel of <paramref name="connection"/> and returns
    /// how the broker closed that channel. A publish is refused asynchronously, so after the action a
    /// round trip forces the close to surface before the result is read. Fails the test if the channel
    /// is still open, which means the broker accepted the action.
    /// </summary>
    public static async Task<ChannelClose> ExpectChannelCloseAsync(IConnection connection, Func<IChannel, Task> action)
    {
        await using var channel = await connection.CreateChannelAsync();

        var closed = new TaskCompletionSource<ShutdownEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, args) =>
        {
            closed.TrySetResult(args);
            return Task.CompletedTask;
        };

        try
        {
            await action(channel);
            // A round trip that needs no permission: the broker answers it, or it has closed the channel.
            await channel.BasicQosAsync(0, 1, false);
        }
        catch (OperationInterruptedException)
        {
            // An RPC the broker refused, or a channel it had already closed: the reason is read below.
        }

        var finished = await Task.WhenAny(closed.Task, Task.Delay(SettleTime));
        Assert.True(ReferenceEquals(finished, closed.Task), "The broker accepted the action: the channel is still open.");

        var reason = await closed.Task;
        return new ChannelClose(reason.ReplyCode, reason.ReplyText ?? string.Empty);
    }

    /// <summary>A clean AMQP close: reply code 200, then the connection is gone.</summary>
    public static Task CloseAsync(IConnection connection) =>
        connection.CloseAsync(Constants.ReplySuccess, "probe done", TimeSpan.FromSeconds(5), abort: false);

    /// <summary>Closes a probe connection, never failing a test for a connection that is already gone.</summary>
    public static async Task CloseQuietlyAsync(IConnection connection)
    {
        try
        {
            await CloseAsync(connection);
        }
        catch (Exception ex) when (ex is AlreadyClosedException or OperationInterruptedException or ObjectDisposedException)
        {
        }
        finally
        {
            connection.Dispose();
        }
    }
}
