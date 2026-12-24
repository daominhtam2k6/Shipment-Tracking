using Tracking.Contracts;

namespace Tracking.Api;

public enum ResultKind { Success, Invalid, NotFound, InvalidTransition }

// Kết quả nghiệp vụ: endpoint chỉ việc đổi từng loại thành mã HTTP, service không ném ngoại lệ cho chuyện bình thường
public sealed record ServiceResult<T>(ResultKind Kind, T? Value, string? ErrorCode, string? Message)
{
    public static ServiceResult<T> Ok(T value) =>
        new(ResultKind.Success, value, null, null);

    public static ServiceResult<T> Invalid(string code, string message) =>
        new(ResultKind.Invalid, default, code, message);

    public static ServiceResult<T> NotFound() =>
        new(ResultKind.NotFound, default, ApiError.ShipmentNotFound, "Khong tim thay buu gui voi ma da cho.");

    public static ServiceResult<T> InvalidTransition() =>
        new(ResultKind.InvalidTransition, default, ApiError.InvalidTransition,
            "Khong the chuyen sang trang thai nay tu trang thai hien tai.");
}

public sealed class ShipmentService(
    IShipmentRepository repository,
    ILogger<ShipmentService> logger)
{
    public async Task<ServiceResult<ShipmentResponse>> CreateAsync(CreateShipmentRequest request)
    {
        string?[] required =
            [request.SenderName, request.SenderAddress, request.ReceiverName, request.ReceiverAddress];

        if (required.Any(string.IsNullOrWhiteSpace))
            return ServiceResult<ShipmentResponse>.Invalid(
                ApiError.InvalidShipment,
                "Thieu ten hoac dia chi cua nguoi gui/nguoi nhan.");

        var created = await repository.CreateAsync(request);
        logger.LogInformation("Created shipment {TrackingCode}", created.Shipment.TrackingCode);

        return ServiceResult<ShipmentResponse>.Ok(created.Shipment);
    }

    public async Task<ServiceResult<ShipmentResponse>> GetAsync(string trackingCode)
    {
        if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
            return ServiceResult<ShipmentResponse>.NotFound();

        var shipment = await repository.GetAsync(code);
        return shipment is null
            ? ServiceResult<ShipmentResponse>.NotFound()
            : ServiceResult<ShipmentResponse>.Ok(shipment);
    }

    public async Task<ServiceResult<ShipmentEventResponse>> AddEventAsync(
        string trackingCode, AddShipmentEventRequest request)
    {
        if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
            return ServiceResult<ShipmentEventResponse>.NotFound();

        if (string.IsNullOrWhiteSpace(request.Location)
            || !Enum.IsDefined(request.Status)
            || request.Status == ShipmentStatus.Created)
            return ServiceResult<ShipmentEventResponse>.Invalid(
                ApiError.InvalidEvent,
                "Thieu vi tri, hoac trang thai khong hop le (khong duoc gui Created).");

        var result = await repository.AddEventAsync(code, request);

        switch (result.Outcome)
        {
            case AddEventOutcome.Success:
            {
                var saved = result.Event!;
                logger.LogInformation("Updated {TrackingCode} {From}->{To}",
                    code, result.PreviousStatus, saved.Status);

                return ServiceResult<ShipmentEventResponse>.Ok(saved);
            }

            case AddEventOutcome.NotFound:
                return ServiceResult<ShipmentEventResponse>.NotFound();

            case AddEventOutcome.InvalidTransition:
                logger.LogWarning("Invalid transition {TrackingCode} {From}->{To}",
                    code, result.PreviousStatus, request.Status);
                return ServiceResult<ShipmentEventResponse>.InvalidTransition();

            default:
                throw new InvalidOperationException($"Kết quả không xác định: {result.Outcome}");
        }
    }

    public async Task<ServiceResult<IReadOnlyList<ShipmentEventResponse>>> GetHistoryAsync(string trackingCode)
    {
        if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
            return ServiceResult<IReadOnlyList<ShipmentEventResponse>>.NotFound();

        var history = await repository.GetHistoryAsync(code);
        return history is null
            ? ServiceResult<IReadOnlyList<ShipmentEventResponse>>.NotFound()
            : ServiceResult<IReadOnlyList<ShipmentEventResponse>>.Ok(history);
    }
}