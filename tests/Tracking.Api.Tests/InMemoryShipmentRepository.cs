using Tracking.Contracts;

namespace Tracking.Api.Tests;

// Bản lưu trong bộ nhớ chỉ dùng cho test: chạy nhanh, không cần PostgreSQL
public sealed class InMemoryShipmentRepository : IShipmentRepository
{
    private sealed class Entry(ShipmentResponse shipment)
    {
        public ShipmentResponse Shipment { get; set; } = shipment;
        public List<ShipmentEventResponse> Events { get; } = [];
    }

    private readonly Dictionary<string, Entry> _items = new();
    private readonly object _lock = new();

    public Task<CreateShipmentResult> CreateAsync(CreateShipmentRequest request)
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

            var firstEvent = new ShipmentEventResponse(
                EventId: Guid.NewGuid(),
                TrackingCode: trackingCode,
                Status: ShipmentStatus.Created,
                Location: location,
                Note: null,
                OccurredAt: now);

            var entry = new Entry(shipment);
            entry.Events.Add(firstEvent);
            _items[trackingCode] = entry;

            return Task.FromResult(new CreateShipmentResult(shipment, firstEvent));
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

            var previousStatus = entry.Shipment.Status;
            if (!ShipmentStateMachine.CanMove(previousStatus, request.Status))
                return Task.FromResult(
                    new AddEventResult(AddEventOutcome.InvalidTransition, PreviousStatus: previousStatus));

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

            return Task.FromResult(new AddEventResult(
                AddEventOutcome.Success, shipmentEvent, previousStatus, entry.Shipment.ReceiverName));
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