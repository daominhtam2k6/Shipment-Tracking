using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Tracking.Contracts;

namespace Notification.Api;

// Một trong các bên đăng ký sự kiện: có hàng đợi riêng, đẩy kết quả sang Customer qua SignalR
public sealed class ShipmentEventConsumer(
    IConfiguration configuration,
    IHubContext<ShipmentHub> hub,
    ILogger<ShipmentEventConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var connection = await ConnectWithRetryAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        // Đăng ký: exchange + hàng đợi riêng + nối bằng mẫu shipment.*
        await channel.ExchangeDeclareAsync(
            exchange: EventNames.Exchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: EventNames.NotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueBindAsync(
            queue: EventNames.NotificationQueue,
            exchange: EventNames.Exchange,
            routingKey: EventNames.AllStatusesPattern,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, args) => HandleAsync(channel, args, stoppingToken);

        await channel.BasicConsumeAsync(
            queue: EventNames.NotificationQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation("Đang lắng nghe hàng đợi {Queue} (nối {Pattern} vào {Exchange})",
            EventNames.NotificationQueue, EventNames.AllStatusesPattern, EventNames.Exchange);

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
        // 1) Giải mã: thông điệp hỏng thì bỏ hẳn, đưa lại hàng đợi chỉ khiến nó lặp vô hạn
        ShipmentStatusChangedEvent? evt = null;
        try
        {
            evt = JsonSerializer.Deserialize<ShipmentStatusChangedEvent>(args.Body.Span, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Thông điệp {MessageId} không phải JSON hợp lệ, bỏ qua", args.BasicProperties.MessageId);
        }

        if (evt is null || !TrackingCodeGenerator.TryNormalize(evt.TrackingCode, out var code))
        {
            logger.LogError("Thông điệp {MessageId} không đúng hợp đồng sự kiện, bỏ qua", args.BasicProperties.MessageId);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        // 2) Đẩy SignalR. Nhóm không có ai nghe vẫn là thành công
        try
        {
            var notification = new ShipmentNotification(
                evt.EventId, code, evt.NewStatus, evt.Location, evt.OccurredAt);

            await hub.Clients
                .Group(ShipmentHubContract.GroupName(code))
                .SendAsync(ShipmentHubContract.StatusChanged, notification, cancellationToken);

            logger.LogInformation("Đã đẩy {EventId} {TrackingCode} {Status}", evt.EventId, code, evt.NewStatus);

            // 3) Chỉ ack SAU KHI đã xử lý xong
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Chưa xử lý được {EventId}, đưa lại hàng đợi", evt.EventId);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true, cancellationToken);
        }
    }

    // Notification.Api có thể khởi động trước RabbitMQ: thử lại thay vì sập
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