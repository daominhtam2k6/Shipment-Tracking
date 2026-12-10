using Notification.Api;
using Tracking.Contracts;

var builder = WebApplication.CreateBuilder(args);

// SignalR dùng chung converter enum với phần còn lại, để Status đi qua mạng là chữ
builder.Services.AddSignalR().AddJsonProtocol(o =>
{
    foreach (var converter in JsonDefaults.Options.Converters)
        o.PayloadSerializerOptions.Converters.Add(converter);
});

// Nhận sự kiện từ RabbitMQ và đẩy sang Customer
builder.Services.AddHostedService<ShipmentEventConsumer>();

var app = builder.Build();

app.MapHub<ShipmentHub>(ShipmentHubContract.Path);

app.MapGet("/health", () => Results.Ok(new { service = "Notification.Api", status = "running" }));

app.Run();