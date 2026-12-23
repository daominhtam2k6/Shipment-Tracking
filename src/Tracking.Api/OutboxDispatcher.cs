using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tracking.Contracts;

namespace Tracking.Api;

// Cách đưa sự kiện ra ngoài. Chỉ OutboxDispatcher gọi
public interface IEventPublisher
{
    Task PublishAsync(ShipmentStatusChangedEvent evt, CancellationToken cancellationToken = default);
}

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IEventPublisher publisher,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(1);
            try
            {
                if (await DispatchBatchAsync(stoppingToken) == BatchSize)
                    delay = TimeSpan.Zero; // còn tồn đọng: gửi tiếp ngay
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // RabbitMQ hoặc PostgreSQL đang lỗi: giữ nguyên dòng outbox, thử lại sau
                logger.LogWarning("Outbox chưa gửi được: {Message}", ex.Message);
                delay = TimeSpan.FromSeconds(3);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task<int> DispatchBatchAsync(CancellationToken stoppingToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShipmentDb>();

        var messages = await db.Outbox
            .Where(m => m.PublishedAt == null)
            .OrderBy(m => m.CreatedAt)
            .Take(BatchSize)
            .ToListAsync(stoppingToken);

        foreach (var message in messages)
        {
            var evt = JsonSerializer.Deserialize<ShipmentStatusChangedEvent>(message.Payload, JsonDefaults.Options)!;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            // Ném lỗi thì dừng cả lô, nhờ vậy giữ đúng thứ tự
            await publisher.PublishAsync(evt, timeout.Token);

            // Chỉ đánh dấu SAU KHI broker xác nhận
            message.PublishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(stoppingToken);

            logger.LogInformation("Outbox đã gửi {EventId} {RoutingKey}", message.Id, message.RoutingKey);
        }

        return messages.Count;
    }
}