using System.Text.Json;
using RabbitMQ.Client;
using Tracking.Contracts;

namespace Tracking.Api;

public sealed class RabbitMqEventPublisher : IEventPublisher, IAsyncDisposable
{
    private readonly ConnectionFactory _factory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public RabbitMqEventPublisher(IConfiguration configuration)
    {
        _factory = new ConnectionFactory
        {
            HostName = configuration["RabbitMq:HostName"] ?? "localhost",
            AutomaticRecoveryEnabled = true,                       // mất kết nối thì tự nối lại
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10),
            RequestedConnectionTimeout = TimeSpan.FromSeconds(3)   // không để request chờ quá lâu khi RabbitMQ không tới được
        };
    }

    public async Task PublishAsync(ShipmentStatusChangedEvent evt, CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken);

        // Kênh không an toàn khi nhiều luồng dùng chung: mỗi lần gửi một kênh riêng
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        // Khai báo hàng đợi (bền vững) trước khi gửi: exchange mặc định bỏ thông điệp im lặng nếu hàng đợi chưa tồn tại
        await channel.QueueDeclareAsync(
            queue: EventNames.NotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var body = JsonSerializer.SerializeToUtf8Bytes(evt, JsonDefaults.Options);

        var properties = new BasicProperties
        {
            ContentType = "application/json",
            MessageId = evt.EventId.ToString(),   // EventId duy nhất: bên nhận dùng để phát hiện trùng
            Type = "ShipmentStatusChanged",
            Persistent = true                     // ghi thông điệp xuống đĩa
        };

        await channel.BasicPublishAsync(
            exchange: string.Empty,               // exchange mặc định: định tuyến thẳng tới hàng đợi cùng tên với routingKey
            routingKey: EventNames.NotificationQueue,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }

    // Chưa kết nối được thì _connection vẫn null, lần gửi sau sẽ thử lại.
    // Đã có kết nối rồi thì giữ nguyên: nếu mất kết nối, cơ chế tự phục hồi lo việc nối lại.
    private async Task<IConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is not null)
            return _connection;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            _connection ??= await _factory.CreateConnectionAsync(cancellationToken);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();

        _gate.Dispose();
    }
}