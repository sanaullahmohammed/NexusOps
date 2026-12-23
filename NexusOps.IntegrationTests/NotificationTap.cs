using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Reads the notifications that <c>OrderActionSaga</c> publishes, as <c>notification-service</c> would
/// (feature 032, T049). The fixture does not start that service, and its identity may touch no queue but
/// its own, so the tap connects under that identity and declares, binds and consumes the service's own
/// queue exactly as <c>notification-service/src/amqpConsumer.ts</c> does: a durable fanout exchange
/// <c>notification-requested</c>, a durable queue <c>notification-service.notification-requested</c> bound
/// to it with no routing key, and manual acknowledgement.
/// <para>
/// There is one tap for the whole run (<see cref="WorkflowOrchestratorFixture.GetNotificationTapAsync"/>), so
/// a notification is read once, whichever test it belongs to. The queue holds every test's notifications:
/// a test asks for those of its own references and never counts the rest. A notification published
/// before the first test started the tap has no queue to go to, and is lost, so a test that needs one
/// starts the tap before it requests its action.
/// </para>
/// <para>
/// A notification carries a request's order id and the text of the outcome. The tap keeps them in memory
/// for the assertions, and prints nothing.
/// </para>
/// </summary>
public sealed class NotificationTap : IAsyncDisposable
{
    /// <summary>The exchange <c>NotificationRequested</c> pins with its <c>EntityName</c>.</summary>
    public const string ExchangeName = "notification-requested";

    /// <summary>The queue that <c>notification-service</c> owns.</summary>
    public const string QueueName = "notification-service.notification-requested";

    /// <summary>One notification as the Node.js consumer reads it from MassTransit's envelope.</summary>
    public sealed record Notification(Guid CorrelationId, string OrderId, string ActionType, string Outcome, string Message);

    private readonly IConnection _connection;
    private readonly IChannel _channel;
    private readonly ConcurrentQueue<Notification> _seen = new();
    private int _unreadable;

    private NotificationTap(IConnection connection, IChannel channel)
    {
        _connection = connection;
        _channel = channel;
    }

    /// <summary>How many messages could not be read as a notification. They are acknowledged and dropped, as a bad message must not loop.</summary>
    public int Unreadable => Volatile.Read(ref _unreadable);

    /// <summary>How many notifications the tap has read so far, for every action.</summary>
    public int Total => _seen.Count;

    /// <summary>Connects as <c>notification-service</c> with <paramref name="connectionString"/> and starts consuming.</summary>
    public static async Task<NotificationTap> StartAsync(string connectionString)
    {
        var connection = await RawBusClient.ConnectAsync(connectionString, "notification-service");
        try
        {
            var channel = await connection.CreateChannelAsync();
            var tap = new NotificationTap(connection, channel);

            await channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Fanout, durable: true);
            await channel.QueueDeclareAsync(QueueName, durable: true, exclusive: false, autoDelete: false);
            await channel.QueueBindAsync(QueueName, ExchangeName, string.Empty);
            await channel.BasicQosAsync(0, 200, false);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, delivery) =>
            {
                tap.Receive(delivery.Body.ToArray());
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
            };
            await channel.BasicConsumeAsync(QueueName, autoAck: false, consumer);
            return tap;
        }
        catch
        {
            await RawBusClient.CloseQuietlyAsync(connection);
            throw;
        }
    }

    private void Receive(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(body));
            var message = document.RootElement.GetProperty("message");
            _seen.Enqueue(new Notification(
                message.GetProperty("correlationId").GetGuid(),
                message.GetProperty("orderId").GetString()!,
                message.GetProperty("actionType").GetString()!,
                message.GetProperty("outcome").GetString()!,
                message.GetProperty("message").GetString()!));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Interlocked.Increment(ref _unreadable);
        }
    }

    /// <summary>The notifications read so far for <paramref name="reference"/>, in the order they arrived.</summary>
    public IReadOnlyList<Notification> For(Guid reference) =>
        [.. _seen.Where(n => n.CorrelationId == reference)];

    /// <summary>
    /// Waits until the tap has read at least <paramref name="atLeast"/> notifications for the reference and
    /// returns them. A wait that ends without them fails the test, saying how many arrived and with which
    /// outcomes, and nothing else about them.
    /// </summary>
    public async Task<IReadOnlyList<Notification>> WaitForAsync(Guid reference, int atLeast, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            var seen = For(reference);
            if (seen.Count >= atLeast)
            {
                return seen;
            }

            await Task.Delay(100);
        }

        var final = For(reference);
        Assert.Fail(
            $"The tap read {final.Count} notification(s) for the reference after {timeout.TotalSeconds:0} s; expected at least {atLeast}. "
            + $"Outcomes: [{string.Join(", ", final.Select(n => n.Outcome))}]. The tap read {Total} in all, {Unreadable} of them unreadable.");
        return final;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _channel.CloseAsync();
        }
        catch (Exception ex) when (ex is RabbitMQ.Client.Exceptions.AlreadyClosedException or RabbitMQ.Client.Exceptions.OperationInterruptedException or ObjectDisposedException)
        {
        }

        await RawBusClient.CloseQuietlyAsync(_connection);
    }
}
