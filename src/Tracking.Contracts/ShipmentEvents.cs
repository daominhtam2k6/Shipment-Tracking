namespace Tracking.Contracts;

// Sự kiện "trạng thái bưu gửi đã đổi". PreviousStatus rỗng khi là sự kiện tạo bưu gửi.
// Không chứa địa chỉ chi tiết hay thông tin liên lạc.
public sealed record ShipmentStatusChangedEvent(
    Guid EventId,
    string Version,
    string TrackingCode,
    ShipmentStatus? PreviousStatus,
    ShipmentStatus NewStatus,
    string Location,
    DateTimeOffset OccurredAt,
    string ReceiverName)
{
    public const string CurrentVersion = "1.0";
}

public static class EventNames
{
    public const string Exchange = "tracking.events";

    // Mỗi bên nhận một hàng đợi riêng, cùng nối vào exchange
    public const string NotificationQueue = "tracking.notification.shipment-events";
    public const string AuditQueue = "tracking.audit.shipment-events";

    // "shipment.*" khớp mọi khóa định tuyến dạng shipment.<trạng thái>
    public const string AllStatusesPattern = "shipment.*";
}

public static class RoutingKeys
{
    public static string For(ShipmentStatus status) => status switch
    {
        ShipmentStatus.Created => "shipment.created",
        ShipmentStatus.InTransit => "shipment.in-transit",
        ShipmentStatus.AtHub => "shipment.at-hub",
        ShipmentStatus.Delivered => "shipment.delivered",
        ShipmentStatus.Failed => "shipment.failed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Trạng thái không hợp lệ.")
    };
}