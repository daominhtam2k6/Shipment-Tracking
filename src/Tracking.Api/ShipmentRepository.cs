using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tracking.Contracts;
using System.Text.Json;

namespace Tracking.Api;

public enum AddEventOutcome { Success, NotFound, InvalidTransition }

// Repository trả về đúng những gì nó đã ghi: service không tự bịa mã sự kiện hay đoán trạng thái trước
public sealed record CreateShipmentResult(
    ShipmentResponse Shipment,
    ShipmentEventResponse FirstEvent);

public sealed record AddEventResult(
    AddEventOutcome Outcome,
    ShipmentEventResponse? Event = null,
    ShipmentStatus? PreviousStatus = null,
    string? ReceiverName = null);

public interface IShipmentRepository
{
    Task<CreateShipmentResult> CreateAsync(CreateShipmentRequest request);
    Task<ShipmentResponse?> GetAsync(string trackingCode);
    Task<AddEventResult> AddEventAsync(string trackingCode, AddShipmentEventRequest request);
    Task<IReadOnlyList<ShipmentEventResponse>?> GetHistoryAsync(string trackingCode);
}

public sealed class EfShipmentRepository(ShipmentDb db) : IShipmentRepository
{
    private const int MaxAttempts = 3;

    public async Task<CreateShipmentResult> CreateAsync(CreateShipmentRequest request)
    {
        var now = DateTimeOffset.UtcNow;
        var location = !string.IsNullOrWhiteSpace(request.InitialLocation)
            ? request.InitialLocation.Trim()
            : "Chưa xác định";

        for (var attempt = 1; ; attempt++)
        {
            var code = TrackingCodeGenerator.Generate(now);

            var shipment = new ShipmentEntity
            {
                TrackingCode = code,
                SenderName = request.SenderName.Trim(),
                SenderAddress = request.SenderAddress.Trim(),
                ReceiverName = request.ReceiverName.Trim(),
                ReceiverAddress = request.ReceiverAddress.Trim(),
                Status = ShipmentStatus.Created,
                CurrentLocation = location,
                CreatedAt = now
            };

            var firstEvent = new ShipmentEventEntity
            {
                EventId = Guid.NewGuid(),
                TrackingCode = code,
                Status = ShipmentStatus.Created,
                Location = location,
                Note = null,
                OccurredAt = now
            };

            db.Shipments.Add(shipment);
            db.Events.Add(firstEvent);
            AddToOutbox(new ShipmentStatusChangedEvent(
                    firstEvent.EventId, ShipmentStatusChangedEvent.CurrentVersion, code,
                    null, ShipmentStatus.Created, location, now, shipment.ReceiverName));

            try
            {
                await db.SaveChangesAsync();
                return new CreateShipmentResult(ToResponse(shipment), ToResponse(firstEvent));
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex) && attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear(); // trùng mã: bỏ dữ liệu vừa thêm, vòng lặp sinh mã mới
            }
        }
    }

    public async Task<ShipmentResponse?> GetAsync(string trackingCode)
    {
        var shipment = await db.Shipments.AsNoTracking()
            .FirstOrDefaultAsync(s => s.TrackingCode == trackingCode);

        return shipment is null ? null : ToResponse(shipment);
    }

    public async Task<AddEventResult> AddEventAsync(string trackingCode, AddShipmentEventRequest request)
    {
        var location = request.Location.Trim();

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            // Đọc CÓ theo dõi thay đổi: EF nhớ Version (xmin) lúc đọc để so khi lưu
            var shipment = await db.Shipments.FirstOrDefaultAsync(s => s.TrackingCode == trackingCode);
            if (shipment is null)
                return new AddEventResult(AddEventOutcome.NotFound);

            var previousStatus = shipment.Status;
            if (!ShipmentStateMachine.CanMove(previousStatus, request.Status))
                return new AddEventResult(AddEventOutcome.InvalidTransition, PreviousStatus: previousStatus);

            var receiverName = shipment.ReceiverName;

            var newEvent = new ShipmentEventEntity
            {
                EventId = Guid.NewGuid(),
                TrackingCode = trackingCode,
                Status = request.Status,
                Location = location,
                Note = request.Note?.Trim(),
                OccurredAt = DateTimeOffset.UtcNow
            };

            shipment.Status = request.Status;
            shipment.CurrentLocation = location;
            db.Events.Add(newEvent);
            AddToOutbox(new ShipmentStatusChangedEvent(
                    newEvent.EventId, ShipmentStatusChangedEvent.CurrentVersion, trackingCode,
                    previousStatus, request.Status, location, newEvent.OccurredAt, receiverName));

            try
            {
                await db.SaveChangesAsync();
                return new AddEventResult(AddEventOutcome.Success, ToResponse(newEvent), previousStatus, receiverName);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear(); // có người ghi trước: đọc lại ở vòng sau
            }
        }

        // Hết lượt thử vì liên tục xung đột: coi như xung đột, trả 409
        return new AddEventResult(AddEventOutcome.InvalidTransition);
    }

    public async Task<IReadOnlyList<ShipmentEventResponse>?> GetHistoryAsync(string trackingCode)
    {
        if (!await db.Shipments.AnyAsync(s => s.TrackingCode == trackingCode))
            return null;

        var events = await db.Events.AsNoTracking()
            .Where(e => e.TrackingCode == trackingCode)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync();

        return events.Select(ToResponse).ToList();
    }

// Chỉ thêm vào DbContext: SaveChangesAsync sẽ ghi cùng giao dịch với dữ liệu
private void AddToOutbox(ShipmentStatusChangedEvent evt) =>
    db.Outbox.Add(new OutboxMessage
    {
        Id = evt.EventId,
        RoutingKey = RoutingKeys.For(evt.NewStatus),
        Payload = JsonSerializer.Serialize(evt, JsonDefaults.Options),
        CreatedAt = DateTimeOffset.UtcNow
    });
    // Entity -> DTO: ranh giới giữa "dòng trong bảng" và "dữ liệu đi qua mạng"
    private static ShipmentResponse ToResponse(ShipmentEntity s) => new(
        s.TrackingCode, s.SenderName, s.SenderAddress, s.ReceiverName, s.ReceiverAddress,
        s.Status, s.CurrentLocation, s.CreatedAt);

    private static ShipmentEventResponse ToResponse(ShipmentEventEntity e) => new(
        e.EventId, e.TrackingCode, e.Status, e.Location, e.Note, e.OccurredAt);

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}