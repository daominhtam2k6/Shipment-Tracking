using Tracking.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Tracking.Api;

public enum AddEventOutcome { Success, NotFound, InvalidTransition }

public sealed record AddEventResult(AddEventOutcome Outcome, ShipmentEventResponse? Event = null);

public interface IShipmentRepository
{
    Task<ShipmentResponse> CreateAsync(CreateShipmentRequest request);
    Task<ShipmentResponse?> GetAsync(string trackingCode);
    Task<AddEventResult> AddEventAsync(string trackingCode, AddShipmentEventRequest request);
    Task<IReadOnlyList<ShipmentEventResponse>?> GetHistoryAsync(string trackingCode);
}

public sealed class InMemoryShipmentRepository : IShipmentRepository
{
    private sealed class Entry(ShipmentResponse shipment)
    {
        public ShipmentResponse Shipment { get; set; } = shipment;
        public List<ShipmentEventResponse> Events { get; } = [];
    }

    private readonly Dictionary<string, Entry> _items = new();
    private readonly object _lock = new();

    public Task<ShipmentResponse> CreateAsync(CreateShipmentRequest request)
    {
        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;

            string trackingCode;
            do
            {
                trackingCode = TrackingCodeGenerator.Generate(now);
            } while (_items.ContainsKey(trackingCode));

            var location = !string.IsNullOrWhiteSpace(request.InitialLocation)
                ? request.InitialLocation.Trim()
                : "Chưa xác định";

            var shipment = new ShipmentResponse(
                TrackingCode: trackingCode,
                SenderName: request.SenderName.Trim(),
                SenderAddress: request.SenderAddress.Trim(),
                ReceiverName: request.ReceiverName.Trim(),
                ReceiverAddress: request.ReceiverAddress.Trim(),
                Status: ShipmentStatus.Created,
                CurrentLocation: location,
                CreatedAt: now);

            var entry = new Entry(shipment);
            entry.Events.Add(new ShipmentEventResponse(
                EventId: Guid.NewGuid(),
                TrackingCode: trackingCode,
                Status: ShipmentStatus.Created,
                Location: location,
                Note: null,
                OccurredAt: now));

            _items[trackingCode] = entry;

            return Task.FromResult(shipment);
        }
    }

    public Task<ShipmentResponse?> GetAsync(string trackingCode)
    {
        lock (_lock)
        {
            return Task.FromResult<ShipmentResponse?>(
                _items.TryGetValue(trackingCode, out var entry) ? entry.Shipment : null);
        }
    }

    public Task<AddEventResult> AddEventAsync(string trackingCode, AddShipmentEventRequest request)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(trackingCode, out var entry))
                return Task.FromResult(new AddEventResult(AddEventOutcome.NotFound));

            if (!ShipmentStateMachine.CanMove(entry.Shipment.Status, request.Status))
                return Task.FromResult(new AddEventResult(AddEventOutcome.InvalidTransition));

            var location = request.Location.Trim();

            var shipmentEvent = new ShipmentEventResponse(
                EventId: Guid.NewGuid(),
                TrackingCode: trackingCode,
                Status: request.Status,
                Location: location,
                Note: request.Note?.Trim(),
                OccurredAt: DateTimeOffset.UtcNow);

            entry.Events.Add(shipmentEvent);
            entry.Shipment = entry.Shipment with
            {
                Status = request.Status,
                CurrentLocation = location
            };

            return Task.FromResult(new AddEventResult(AddEventOutcome.Success, shipmentEvent));
        }
    }

    public Task<IReadOnlyList<ShipmentEventResponse>?> GetHistoryAsync(string trackingCode)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<ShipmentEventResponse>?>(
                _items.TryGetValue(trackingCode, out var entry) ? entry.Events.ToList() : null);
        }
    }
}

public sealed class EfShipmentRepository(ShipmentDb db) : IShipmentRepository
{
    private const int MaxAttempts = 3;

    public async Task<ShipmentResponse> CreateAsync(CreateShipmentRequest request)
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

            try
            {
                await db.SaveChangesAsync();
                return ToResponse(shipment);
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

            if (!ShipmentStateMachine.CanMove(shipment.Status, request.Status))
                return new AddEventResult(AddEventOutcome.InvalidTransition);

            var newEvent = new ShipmentEventEntity
            {
                EventId = Guid.NewGuid(),
                TrackingCode = trackingCode,
                Status = request.Status,
                Location = location,
                Note = request.Note?.Trim(),
                OccurredAt = DateTimeOffset.UtcNow
            };

            // TODO 2: ghi sự kiện và cập nhật trạng thái trong MỘT lần lưu, thử lại khi có người ghi trước:
            //     shipment.Status = request.Status;
            //     shipment.CurrentLocation = location;
            //     db.Events.Add(newEvent);
            //     try { await db.SaveChangesAsync(); return new AddEventResult(AddEventOutcome.Success, ToResponse(newEvent)); }
            //     catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
            //   Khi bị xung đột, vòng lặp ĐỌC LẠI từ đầu: lần này máy trạng thái thấy trạng thái mới
            //   (nên có thể trả InvalidTransition = 409 đúng nghĩa).
            shipment.Status = request.Status;
            shipment.CurrentLocation = location;
            db.Events.Add(newEvent);

            try
            {
                await db.SaveChangesAsync();
                return new AddEventResult(AddEventOutcome.Success, ToResponse(newEvent));
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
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

    // Entity -> DTO: ranh giới giữa "dòng trong bảng" và "dữ liệu đi qua mạng"
    private static ShipmentResponse ToResponse(ShipmentEntity s) => new(
        s.TrackingCode, s.SenderName, s.SenderAddress, s.ReceiverName, s.ReceiverAddress,
        s.Status, s.CurrentLocation, s.CreatedAt);

    private static ShipmentEventResponse ToResponse(ShipmentEventEntity e) => new(
        e.EventId, e.TrackingCode, e.Status, e.Location, e.Note, e.OccurredAt);

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}