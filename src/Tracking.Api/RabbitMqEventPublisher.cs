using System.Text.Json;
using RabbitMQ.Client;
using Tracking.Contracts;

namespace Tracking.Api;

// Phát sự kiện vào exchange chủ đề tracking.events. Ai quan tâm thì tự tạo hàng đợi và nối vào.
// Kết nối chỉ tạo khi cần và dùng lâu dài; mỗi lần gửi dùng một kênh ngắn hạn.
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
            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10),
            RequestedConnectionTimeout = TimeSpan.FromSeconds(3)
        };
    }

    public async Task PublishAsync(ShipmentStatusChangedEvent evt, CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionAsync(cancellationToken);

        // Bật xác nhận: BasicPublishAsync chỉ hoàn tất khi broker đã nhận, nếu từ chối thì ném lỗi
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            cancellationToken);

        // Khai báo lặp lại là an toàn. Bên gửi chỉ cần exchange tồn tại
        await channel.ExchangeDeclareAsync(
            exchange: EventNames.Exchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var body = JsonSerializer.SerializeToUtf8Bytes(evt, JsonDefaults.Options);

        var properties = new BasicProperties
        {
            ContentType = "application/json",
            MessageId = evt.EventId.ToString(),   // bên nhận dùng để phát hiện trùng
            Type = "ShipmentStatusChanged",
            Persistent = true
        };

        await channel.BasicPublishAsync(
            exchange: EventNames.Exchange,
            routingKey: RoutingKeys.For(evt.NewStatus),   // ví dụ shipment.in-transit
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }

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