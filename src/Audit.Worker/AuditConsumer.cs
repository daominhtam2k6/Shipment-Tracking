using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Tracking.Contracts;

namespace Audit.Worker;

// Bên đăng ký thứ hai: ghi MỌI sự kiện vào audit_db. Ghi trước, ack sau; trùng thì bỏ qua nhưng vẫn ack.
public sealed class AuditConsumer(
    IConfiguration configuration,
    IServiceScopeFactory scopeFactory,
    ILogger<AuditConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var connection = await ConnectWithRetryAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: EventNames.Exchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: EventNames.AuditQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueBindAsync(
            queue: EventNames.AuditQueue,
            exchange: EventNames.Exchange,
            routingKey: EventNames.AllStatusesPattern,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, args) => HandleAsync(channel, args, stoppingToken);

        await channel.BasicConsumeAsync(
            queue: EventNames.AuditQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Audit đang lắng nghe hàng đợi {Queue} (nối {Pattern} vào {Exchange})",
            EventNames.AuditQueue, EventNames.AllStatusesPattern, EventNames.Exchange);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Ứng dụng đang tắt
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs args, CancellationToken cancellationToken)
    {
        // 1) Giải mã và kiểm tra hợp đồng. Thông điệp hỏng thì bỏ hẳn
        ShipmentStatusChangedEvent? evt = null;
        try
        {
            evt = JsonSerializer.Deserialize<ShipmentStatusChangedEvent>(args.Body.Span, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Thông điệp {MessageId} không phải JSON hợp lệ, bỏ qua", args.BasicProperties.MessageId);
        }

        if (evt is null
            || evt.EventId == Guid.Empty
            || !Enum.IsDefined(evt.NewStatus)
            || !TrackingCodeGenerator.TryNormalize(evt.TrackingCode, out var code))
        {
            logger.LogError("Thông điệp {MessageId} không đúng hợp đồng sự kiện, bỏ qua", args.BasicProperties.MessageId);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        // 2) Cứ ghi, để cơ sở dữ liệu quyết định có trùng hay không
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuditDb>();

            db.AuditLogs.Add(new AuditLog
            {
                EventId = evt.EventId,
                TrackingCode = code,
                PreviousStatus = evt.PreviousStatus,
                NewStatus = evt.NewStatus,
                Location = evt.Location,
                OccurredAt = evt.OccurredAt.ToUniversalTime(),   // Npgsql chỉ nhận DateTimeOffset có offset 0
                ReceivedAt = DateTimeOffset.UtcNow
            });

            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Đã ghi nhật ký {EventId} {TrackingCode} {Status}", evt.EventId, code, evt.NewStatus);
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Đã có sự kiện này rồi: không phải lỗi, ack để RabbitMQ xóa khỏi hàng đợi
            logger.LogWarning("Bỏ qua sự kiện trùng {EventId}", evt.EventId);
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsTransient(ex))
        {
            // Cơ sở dữ liệu tạm thời không dùng được: đưa lại hàng đợi, chờ một chút
            logger.LogWarning(ex, "Chưa ghi được {EventId}, đưa lại hàng đợi", evt.EventId);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Lỗi không phải tạm thời: đưa lại sẽ lặp vô hạn nên loại bỏ
            logger.LogError(ex, "Không ghi được {EventId}, loại bỏ thông điệp", evt.EventId);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, cancellationToken);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static bool IsTransient(Exception ex) =>
        ex is TimeoutException
        || ex is DbException { IsTransient: true }
        || ex is DbUpdateException { InnerException: DbException { IsTransient: true } };

    private async Task<IConnection> ConnectWithRetryAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration["RabbitMq:HostName"] ?? "localhost",
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
        };

        while (true)
        {
            try
            {
                return await factory.CreateConnectionAsync(cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Chưa kết nối được RabbitMQ ({Message}). Thử lại sau 3 giây...", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
    }
}