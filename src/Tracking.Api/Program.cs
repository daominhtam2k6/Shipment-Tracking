using Tracking.Api;
using Tracking.Contracts;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    foreach (var converter in JsonDefaults.Options.Converters)
        o.SerializerOptions.Converters.Add(converter);
});

var connectionString = builder.Configuration.GetConnectionString("Tracking")
    ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Tracking.");

builder.Services.AddDbContext<ShipmentDb>(o => o.UseNpgsql(connectionString));
builder.Services.AddScoped<IShipmentRepository, EfShipmentRepository>();

var notificationUrl = builder.Configuration["NOTIFICATION_API_URL"] ?? "http://localhost:5200";
builder.Services.AddHttpClient<NotificationClient>(c =>
{
    c.BaseAddress = new Uri(notificationUrl);
    c.Timeout = TimeSpan.FromSeconds(2);
});

var app = builder.Build();

await MigrateWithRetryAsync(app);

app.MapGet("/health", () => Results.Ok(new
{
    service = "Tracking.Api",
    status = "running"
}));

var shipments = app.MapGroup("/shipments");

shipments.MapPost("/", async (CreateShipmentRequest request, IShipmentRepository repo) =>
{
    string?[] required =
        [request.SenderName, request.SenderAddress, request.ReceiverName, request.ReceiverAddress];

    if (required.Any(string.IsNullOrWhiteSpace))
        return Results.BadRequest(new ApiError(
            ApiError.InvalidShipment,
            "Thieu ten hoac dia chi cua nguoi gui/nguoi nhan."));

    var created = await repo.CreateAsync(request);
    return Results.Created($"/shipments/{created.TrackingCode}", created);
});

shipments.MapGet("/{trackingCode}", async (string trackingCode, IShipmentRepository repo) =>
{
    if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
        return NotFound();

    var shipment = await repo.GetAsync(code);
    return shipment is null ? NotFound() : Results.Ok(shipment);
});

shipments.MapPost("/{trackingCode}/events", async (
    string trackingCode, AddShipmentEventRequest request,
    IShipmentRepository repo, NotificationClient notifier) =>
{
    if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
        return NotFound();

    if (string.IsNullOrWhiteSpace(request.Location)
        || !Enum.IsDefined(request.Status)
        || request.Status == ShipmentStatus.Created)
        return Results.BadRequest(new ApiError(
            ApiError.InvalidEvent,
            "Thieu vi tri, hoac trang thai khong hop le (khong duoc gui Created)."));

    var result = await repo.AddEventAsync(code, request);

    if (result.Outcome == AddEventOutcome.Success)
    {
        var e = result.Event!;

        var notification = new ShipmentNotification(
            e.EventId,
            e.TrackingCode,
            e.Status,
            e.Location,
            e.OccurredAt
        );
        await notifier.NotifyAsync(notification);

        return Results.Created($"/shipments/{code}/history", e);
    }

    return result.Outcome switch
    {
        AddEventOutcome.NotFound => NotFound(),
        AddEventOutcome.InvalidTransition => Results.Conflict(new ApiError(
            ApiError.InvalidTransition,
            "Khong the chuyen sang trang thai nay tu trang thai hien tai.")),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
});

shipments.MapGet("/{trackingCode}/history", async (string trackingCode, IShipmentRepository repo) =>
{
    if (!TrackingCodeGenerator.TryNormalize(trackingCode, out var code))
        return NotFound();

    var history = await repo.GetHistoryAsync(code);
    return history is null ? NotFound() : Results.Ok(history);
});

app.Run();

static IResult NotFound() => Results.NotFound(new ApiError(
    ApiError.ShipmentNotFound,
    "Khong tim thay buu gui voi ma da cho."));

// Tracking.Api có thể khởi động trước khi PostgreSQL sẵn sàng: thử lại thay vì sập ngay
static async Task MigrateWithRetryAsync(WebApplication app)
{
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ShipmentDb>();
            await db.Database.MigrateAsync();
            return;
        }
        catch (Exception ex) when (attempt < 10)
        {
            app.Logger.LogWarning("Chưa kết nối được cơ sở dữ liệu (lần {Attempt}/10): {Message}",
                attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}