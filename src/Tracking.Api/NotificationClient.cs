using System.Net.Http.Json;
using Tracking.Contracts;

namespace Tracking.Api;

// TEMP (tuần 4): cài IEventPublisher bằng cách gọi HTTP sang Notification.Api.
// Tuần 5 thay bằng bản dùng RabbitMQ, service và endpoint không phải sửa.
public sealed class NotificationClient(HttpClient http, ILogger<NotificationClient> logger) : IEventPublisher
{
    public async Task PublishAsync(ShipmentStatusChangedEvent evt, CancellationToken cancellationToken = default)
    {
        var notification = new ShipmentNotification(
            evt.EventId, evt.TrackingCode, evt.NewStatus, evt.Location, evt.OccurredAt);

        try
        {
            using var response = await http.PostAsJsonAsync(
                "/internal/notifications", notification, JsonDefaults.Options, cancellationToken);

            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Notification.Api returned {StatusCode} for event {EventId}",
                    (int)response.StatusCode, evt.EventId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Thông báo là phần phụ: lỗi chỉ ghi log
            logger.LogWarning("Could not send notification for {TrackingCode}: {Message}",
                evt.TrackingCode, ex.Message);
        }
    }
}