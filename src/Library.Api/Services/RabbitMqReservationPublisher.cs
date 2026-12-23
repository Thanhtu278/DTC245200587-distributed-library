using System.Text;
using System.Text.Json;
using Library.Shared.Contracts;
using Library.Shared.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Library.Api.Services;

public interface IReservationEventPublisher
{
    Task PublishReservationRequestedAsync(ReservationRequestedEvent evt, CancellationToken cancellationToken = default);
}

public sealed class RabbitMqReservationPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqReservationPublisher> logger) : IReservationEventPublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options = options.Value;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;

    public async Task PublishReservationRequestedAsync(
        ReservationRequestedEvent evt,
        CancellationToken cancellationToken = default)
    {
        var connection = await EnsureConnectionAsync(cancellationToken);

        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        // Declare exchange, durable queue, and binding idempotently so messages are buffered
        // even if Reservation.Worker has not started yet or is temporarily stopped.
        await channel.ExchangeDeclareAsync(
            exchange: _options.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: _options.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: _options.QueueName,
            exchange: _options.ExchangeName,
            routingKey: _options.RoutingKey,
            cancellationToken: cancellationToken);

        var payload = JsonSerializer.Serialize(evt);
        var body = Encoding.UTF8.GetBytes(payload);

        var properties = new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            CorrelationId = evt.CorrelationId,
            MessageId = evt.ReservationId.ToString(),
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        };

        await channel.BasicPublishAsync(
            exchange: _options.ExchangeName,
            routingKey: _options.RoutingKey,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);

        logger.LogInformation(
            "[API -> RabbitMQ] Published ReservationRequestedEvent | ReservationId={ReservationId} BookId={BookId} UserId={UserId} Exchange={Exchange} RoutingKey={RoutingKey} Queue={Queue} CorrelationId={CorrelationId}",
            evt.ReservationId,
            evt.BookId,
            evt.UserId,
            _options.ExchangeName,
            _options.RoutingKey,
            _options.QueueName,
            evt.CorrelationId);
    }

    private async Task<IConnection> EnsureConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                ClientProvidedName = "library-api-publisher"
            };

            logger.LogInformation(
                "[API -> RabbitMQ] Connecting to RabbitMQ at {Host}:{Port} (vhost={VHost})...",
                _options.HostName,
                _options.Port,
                _options.VirtualHost);

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _connectionLock.Dispose();
    }
}
