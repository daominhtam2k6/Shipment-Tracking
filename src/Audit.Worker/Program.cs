using Audit.Worker;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

// Chuỗi kết nối chỉ được đọc khi DbContext thực sự được tạo
builder.Services.AddDbContext<AuditDb>((sp, options) =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Audit")
        ?? throw new InvalidOperationException("Thiếu cấu hình ConnectionStrings:Audit.");
    options.UseNpgsql(connectionString);
});

builder.Services.AddHostedService<AuditConsumer>();

var host = builder.Build();

await MigrateWithRetryAsync(host);
await host.RunAsync();

// Tự tạo database audit_db và bảng nếu chưa có. PostgreSQL có thể chưa sẵn sàng nên thử lại
static async Task MigrateWithRetryAsync(IHost host)
{
    var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Migration");

    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuditDb>();
            await db.Database.MigrateAsync();
            return;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning("Chưa kết nối được cơ sở dữ liệu (lần {Attempt}/10): {Message}", attempt, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}