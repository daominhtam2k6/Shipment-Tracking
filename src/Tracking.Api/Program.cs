using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Tracking.Api;
using Tracking.Contracts;

var builder = WebApplication.CreateBuilder(args);

// Dùng chung converter với client (JsonDefaults là nguồn chung)
builder.Services.ConfigureHttpJsonOptions(o =>
{
    foreach (var converter in JsonDefaults.Options.Converters)
        o.SerializerOptions.Converters.Add(converter);
});

// Chuỗi kết nối chỉ được đọc khi DbContext thực sự được tạo (nên test không cần cơ sở dữ liệu)
builder.Services.AddDbContext<ShipmentDb>((sp, options) =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Tracking")
        ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Tracking.");
    options.UseNpgsql(connectionString);
});

builder.Services.AddScoped<IShipmentRepository, EfShipmentRepository>();
builder.Services.AddScoped<ShipmentService>();

var notificationUrl = builder.Configuration["NOTIFICATION_API_URL"] ?? "http://localhost:5200";
builder.Services.AddHttpClient<IEventPublisher, NotificationClient>(c =>
{
    c.BaseAddress = new Uri(notificationUrl);
    c.Timeout = TimeSpan.FromSeconds(2);
});

var app = builder.Build();

// Môi trường Testing không có PostgreSQL thật nên bỏ qua bước migration
if (!app.Environment.IsEnvironment("Testing"))
    await MigrateWithRetryAsync(app);

// Mỗi request một dòng nhật ký: phương thức, đường dẫn, mã trạng thái, thời gian xử lý
app.Use(async (context, next) =>
{
    var stopwatch = Stopwatch.StartNew();
    await next();
    stopwatch.Stop();

    app.Logger.LogInformation("HTTP {Method} {Path} -> {StatusCode} in {ElapsedMs} ms",
        context.Request.Method,
        context.Request.Path,
        context.Response.StatusCode,
        stopwatch.ElapsedMilliseconds);
});

app.MapGet("/health", () => Results.Ok(new
{
    service = "Tracking.Api",
    status = "running"
}));

var shipments = app.MapGroup("/shipments");

shipments.MapPost("/", async (CreateShipmentRequest request, ShipmentService service) =>
{
    var result = await service.CreateAsync(request);
    return ToHttp(result, s => Results.Created($"/shipments/{s.TrackingCode}", s));
});

shipments.MapGet("/{trackingCode}", async (string trackingCode, ShipmentService service) =>
{
    var result = await service.GetAsync(trackingCode);
    return ToHttp(result, s => Results.Ok(s));
});

shipments.MapPost("/{trackingCode}/events", async (
    string trackingCode, AddShipmentEventRequest request, ShipmentService service) =>
{
    var result = await service.AddEventAsync(trackingCode, request);
    return ToHttp(result, e => Results.Created($"/shipments/{e.TrackingCode}/history", e));
});

shipments.MapGet("/{trackingCode}/history", async (string trackingCode, ShipmentService service) =>
{
    var result = await service.GetHistoryAsync(trackingCode);
    return ToHttp(result, h => Results.Ok(h));
});

app.Run();

// Endpoint chỉ biết HTTP: đổi từng loại kết quả của service thành mã trạng thái tương ứng
static IResult ToHttp<T>(ServiceResult<T> result, Func<T, IResult> onSuccess) => result.Kind switch
{
    ResultKind.Success => onSuccess(result.Value!),
    ResultKind.Invalid => Results.BadRequest(new ApiError(result.ErrorCode!, result.Message!)),
    ResultKind.NotFound => Results.NotFound(new ApiError(result.ErrorCode!, result.Message!)),
    ResultKind.InvalidTransition => Results.Conflict(new ApiError(result.ErrorCode!, result.Message!)),
    _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
};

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

// Cho phép dự án test khởi động ứng dụng bằng WebApplicationFactory<Program>
public partial class Program { }