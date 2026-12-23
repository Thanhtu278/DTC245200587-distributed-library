using System.Data;
using System.Text;
using System.Text.Json;
using Library.Shared.Contracts;
using Library.Shared.Data;
using Library.Shared.Messaging;
using Library.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Reservation.Worker.Workers;

public sealed class ReservationConsumerWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    ILogger<ReservationConsumerWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("[Worker] ReservationConsumerWorker starting...");

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = _options.HostName,
                    Port = _options.Port,
                    UserName = _options.UserName,
                    Password = _options.Password,
                    VirtualHost = _options.VirtualHost,
                    ClientProvidedName = "reservation-worker-consumer"
                };

                logger.LogInformation(
                    "[Worker -> RabbitMQ] Connecting to RabbitMQ at {Host}:{Port} (vhost={VHost})...",
                    _options.HostName,
                    _options.Port,
                    _options.VirtualHost);

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await channel.ExchangeDeclareAsync(
                    exchange: _options.ExchangeName,
                    type: ExchangeType.Direct,
                    durable: true,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueDeclareAsync(
                    queue: _options.QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueBindAsync(
                    queue: _options.QueueName,
                    exchange: _options.ExchangeName,
                    routingKey: _options.RoutingKey,
                    cancellationToken: stoppingToken);

                // Fair dispatch: process one reservation message at a time per worker instance.
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

                var disconnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("[Worker <- RabbitMQ] Connection closed: {ReplyText}", args.ReplyText);
                    disconnectedTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                channel.ChannelShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("[Worker <- RabbitMQ] Channel closed: {ReplyText}", args.ReplyText);
                    disconnectedTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                var consumerTag = await channel.BasicConsumeAsync(
                    queue: _options.QueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "[Worker] Consuming queue '{Queue}' (exchange='{Exchange}', routingKey='{RoutingKey}', consumerTag='{ConsumerTag}')",
                    _options.QueueName,
                    _options.ExchangeName,
                    _options.RoutingKey,
                    consumerTag);

                using var cancelReg = stoppingToken.Register(() => disconnectedTcs.TrySetResult());
                await disconnectedTcs.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "[Worker] RabbitMQ connection/consumer interrupted. Reconnecting in 3 seconds...");
            }
            finally
            {
                if (channel is not null)
                {
                    try { await channel.DisposeAsync(); } catch { /* ignore cleanup error */ }
                }

                if (connection is not null)
                {
                    try { await connection.DisposeAsync(); } catch { /* ignore cleanup error */ }
                }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        logger.LogInformation("[Worker] ReservationConsumerWorker stopped.");
    }

    private async Task HandleMessageAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        CancellationToken stoppingToken)
    {
        var rawJson = Encoding.UTF8.GetString(ea.Body.ToArray());
        ReservationRequestedEvent? evt;

        try
        {
            evt = JsonSerializer.Deserialize<ReservationRequestedEvent>(rawJson);
            if (evt is null || evt.ReservationId == Guid.Empty)
            {
                logger.LogError(
                    "[Worker <- RabbitMQ] Invalid message payload (DeliveryTag={DeliveryTag}): {Payload}. Dropping (NACK requeue=false).",
                    ea.DeliveryTag,
                    rawJson);

                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                return;
            }
        }
        catch (JsonException jsonEx)
        {
            logger.LogError(
                jsonEx,
                "[Worker <- RabbitMQ] Malformed JSON payload (DeliveryTag={DeliveryTag}). Dropping (NACK requeue=false).",
                ea.DeliveryTag);

            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            return;
        }

        using var scopeLog = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = evt.CorrelationId,
            ["ReservationId"] = evt.ReservationId
        });

        logger.LogInformation(
            "[Worker <- RabbitMQ] Received ReservationRequestedEvent | DeliveryTag={DeliveryTag} Redelivered={Redelivered} ReservationId={ReservationId} BookId={BookId} UserId={UserId}",
            ea.DeliveryTag,
            ea.Redelivered,
            evt.ReservationId,
            evt.BookId,
            evt.UserId);

        try
        {
            await ProcessReservationAsync(evt, stoppingToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            logger.LogInformation(
                "[Worker -> RabbitMQ] ACKed message | DeliveryTag={DeliveryTag} ReservationId={ReservationId}",
                ea.DeliveryTag,
                evt.ReservationId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "[Worker] Shutdown requested while processing DeliveryTag={DeliveryTag}. Message will be requeued by broker.",
                ea.DeliveryTag);

            if (channel.IsOpen)
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "[Worker] Transient error processing ReservationId={ReservationId} (DeliveryTag={DeliveryTag}). Will NACK with requeue=true after 1s delay.",
                evt.ReservationId,
                ea.DeliveryTag);

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Ignore delay cancellation during shutdown
            }

            if (channel.IsOpen)
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: CancellationToken.None);
                logger.LogWarning(
                    "[Worker -> RabbitMQ] NACKed (requeue=true) | DeliveryTag={DeliveryTag} ReservationId={ReservationId}",
                    ea.DeliveryTag,
                    evt.ReservationId);
            }
        }
    }

    private async Task ProcessReservationAsync(ReservationRequestedEvent evt, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var strategy = db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // 1. Lock the reservation row to guarantee idempotency across concurrent deliveries/retries.
            var reservation = await db.Reservations
                .FromSqlInterpolated($"SELECT * FROM [Reservations] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {evt.ReservationId}")
                .SingleOrDefaultAsync(cancellationToken);

            if (reservation is null)
            {
                logger.LogWarning(
                    "[Worker -> DB] ReservationId={ReservationId} not found in database. Skipping.",
                    evt.ReservationId);
                await tx.CommitAsync(cancellationToken);
                return;
            }

            if (reservation.Status != ReservationStatus.Pending)
            {
                logger.LogInformation(
                    "[Worker -> DB] ReservationId={ReservationId} already processed (Status={Status}). Skipping duplicate message.",
                    reservation.Id,
                    reservation.Status);
                await tx.CommitAsync(cancellationToken);
                return;
            }

            // 2. Acquire pessimistic row-level update lock on the target book to prevent race conditions.
            var book = await db.Books
                .FromSqlInterpolated($"SELECT * FROM [Books] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {reservation.BookId}")
                .SingleOrDefaultAsync(cancellationToken);

            var now = DateTime.UtcNow;

            if (book is null)
            {
                reservation.Status = ReservationStatus.Rejected;
                reservation.StatusReason = $"Không tìm thấy sách với ID = {reservation.BookId}.";
                reservation.ProcessedAtUtc = now;
                reservation.UpdatedAtUtc = now;

                await db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);

                logger.LogWarning(
                    "[Worker -> DB] BookId={BookId} missing. Marked ReservationId={ReservationId} as Rejected.",
                    reservation.BookId,
                    reservation.Id);
                return;
            }

            logger.LogInformation(
                "[Worker -> DB] Locked BookId={BookId} ('{Title}') | AvailableCopies={Available}/{Total}",
                book.Id,
                book.Title,
                book.AvailableCopies,
                book.TotalCopies);

            if (book.AvailableCopies > 0)
            {
                book.AvailableCopies -= 1;
                reservation.Status = ReservationStatus.Reserved;
                reservation.StatusReason = "Đặt mượn thành công. Đã giữ 1 bản sách cho người dùng.";
            }
            else
            {
                reservation.Status = ReservationStatus.Rejected;
                reservation.StatusReason = "Không thể đặt mượn: sách hiện đã hết bản khả dụng.";
            }

            reservation.ProcessedAtUtc = now;
            reservation.UpdatedAtUtc = now;

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            logger.LogInformation(
                "[Worker -> DB] Processed ReservationId={ReservationId} | ResultStatus={Status} BookId={BookId} RemainingCopies={Available}/{Total}",
                reservation.Id,
                reservation.Status,
                book.Id,
                book.AvailableCopies,
                book.TotalCopies);
        });
    }
}
