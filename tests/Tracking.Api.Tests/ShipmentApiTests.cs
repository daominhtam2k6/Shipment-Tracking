using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tracking.Contracts;

namespace Tracking.Api.Tests;

// Bộ phát sự kiện giả: ghi lại mọi sự kiện được phát để test kiểm tra
public sealed class FakeEventPublisher : IEventPublisher
{
    private readonly List<ShipmentStatusChangedEvent> _events = [];
    private readonly object _lock = new();

    public IReadOnlyList<ShipmentStatusChangedEvent> Events
    {
        get { lock (_lock) return _events.ToList(); }
    }

    public Task PublishAsync(ShipmentStatusChangedEvent evt, CancellationToken cancellationToken = default)
    {
        lock (_lock) _events.Add(evt);
        return Task.CompletedTask;
    }
}

// Khởi động Tracking.Api trong bộ nhớ, thay PostgreSQL và Notification.Api bằng bản giả
public sealed class TrackingApiFactory : WebApplicationFactory<Program>
{
    public FakeEventPublisher Publisher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IShipmentRepository>();
            services.AddSingleton<IShipmentRepository, InMemoryShipmentRepository>();

            services.RemoveAll<IEventPublisher>();
            services.AddSingleton<IEventPublisher>(Publisher);
        });
    }
}

public class ShipmentApiTests(TrackingApiFactory factory) : IClassFixture<TrackingApiFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private static readonly CreateShipmentRequest NewShipment =
        new("Nguyen Van A", "Ha Noi", "Tran Thi B", "Da Nang", "Kho Ha Noi");

    private async Task<ShipmentResponse> CreateShipmentAsync()
    {
        var response = await _client.PostAsJsonAsync("/shipments", NewShipment, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ShipmentResponse>(JsonDefaults.Options))!;
    }

    private Task<HttpResponseMessage> AddEventAsync(string code, ShipmentStatus status, string location = "Kho")
        => _client.PostAsJsonAsync(
            $"/shipments/{code}/events",
            new AddShipmentEventRequest(status, location),
            JsonDefaults.Options);

    // Factory dùng chung cho cả lớp test, nên chỉ lấy sự kiện của đúng bưu gửi đang kiểm tra
    private List<ShipmentStatusChangedEvent> PublishedFor(string code)
        => factory.Publisher.Events.Where(e => e.TrackingCode == code).ToList();

    [Fact]
    public async Task Health_Returns200()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreateShipment_Returns201WithLocationHeader()
    {
        var response = await _client.PostAsJsonAsync("/shipments", NewShipment, JsonDefaults.Options);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var shipment = await response.Content.ReadFromJsonAsync<ShipmentResponse>(JsonDefaults.Options);
        Assert.Equal(ShipmentStatus.Created, shipment!.Status);
        Assert.Equal($"/shipments/{shipment.TrackingCode}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task CreateShipment_PublishesCreatedEvent()
    {
        var shipment = await CreateShipmentAsync();

        var published = Assert.Single(PublishedFor(shipment.TrackingCode));
        Assert.Null(published.PreviousStatus);
        Assert.Equal(ShipmentStatus.Created, published.NewStatus);
        Assert.Equal("Tran Thi B", published.ReceiverName);
    }

    [Fact]
    public async Task CreateShipment_MissingFields_Returns400()
    {
        var request = new CreateShipmentRequest("", "", "", "");

        var response = await _client.PostAsJsonAsync("/shipments", request, JsonDefaults.Options);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(JsonDefaults.Options);
        Assert.Equal(ApiError.InvalidShipment, error!.Code);
    }

    [Fact]
    public async Task GetShipment_UnknownCode_Returns404()
    {
        var response = await _client.GetAsync("/shipments/VN261114AAAAAA");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(JsonDefaults.Options);
        Assert.Equal(ApiError.ShipmentNotFound, error!.Code);
    }

    [Fact]
    public async Task GetShipment_MalformedCode_Returns404()
    {
        var response = await _client.GetAsync("/shipments/abc");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetShipment_LowercaseCode_IsNormalized()
    {
        var shipment = await CreateShipmentAsync();

        var response = await _client.GetAsync($"/shipments/{shipment.TrackingCode.ToLowerInvariant()}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AddEvent_ValidTransition_Returns201AndPublishesEvent()
    {
        var shipment = await CreateShipmentAsync();

        var response = await AddEventAsync(shipment.TrackingCode, ShipmentStatus.InTransit);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ShipmentEventResponse>(JsonDefaults.Options);

        var published = PublishedFor(shipment.TrackingCode);
        Assert.Equal(2, published.Count); // sự kiện tạo + sự kiện đổi trạng thái

        var last = published[1];
        Assert.Equal(created!.EventId, last.EventId);
        Assert.Equal(ShipmentStatusChangedEvent.CurrentVersion, last.Version);
        Assert.Equal(ShipmentStatus.Created, last.PreviousStatus);
        Assert.Equal(ShipmentStatus.InTransit, last.NewStatus);
        Assert.Equal("Tran Thi B", last.ReceiverName);
    }

    [Fact]
    public async Task AddEvent_InvalidTransition_Returns409AndPublishesNothing()
    {
        var shipment = await CreateShipmentAsync();

        var response = await AddEventAsync(shipment.TrackingCode, ShipmentStatus.Delivered);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(JsonDefaults.Options);
        Assert.Equal(ApiError.InvalidTransition, error!.Code);

        Assert.Single(PublishedFor(shipment.TrackingCode)); // chỉ còn sự kiện tạo bưu gửi
    }

    [Fact]
    public async Task AddEvent_CreatedStatus_Returns400()
    {
        var shipment = await CreateShipmentAsync();

        var response = await AddEventAsync(shipment.TrackingCode, ShipmentStatus.Created);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(JsonDefaults.Options);
        Assert.Equal(ApiError.InvalidEvent, error!.Code);
    }

    [Fact]
    public async Task AddEvent_MissingLocation_Returns400()
    {
        var shipment = await CreateShipmentAsync();

        var response = await AddEventAsync(shipment.TrackingCode, ShipmentStatus.InTransit, location: "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddEvent_UnknownShipment_Returns404()
    {
        var response = await AddEventAsync("VN261114AAAAAA", ShipmentStatus.InTransit);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AddEvent_StatusNotInEnum_Returns400()
    {
        var shipment = await CreateShipmentAsync();
        var json = new StringContent(
            "{\"status\":\"Flying\",\"location\":\"Kho\"}", Encoding.UTF8, "application/json");

        // Lỗi này do framework trả (body không phải ApiError)
        var response = await _client.PostAsync($"/shipments/{shipment.TrackingCode}/events", json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task History_ReturnsEventsOldestFirst()
    {
        var shipment = await CreateShipmentAsync();
        await AddEventAsync(shipment.TrackingCode, ShipmentStatus.InTransit);
        await AddEventAsync(shipment.TrackingCode, ShipmentStatus.AtHub);

        var response = await _client.GetAsync($"/shipments/{shipment.TrackingCode}/history");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var history = await response.Content.ReadFromJsonAsync<List<ShipmentEventResponse>>(JsonDefaults.Options);

        var events = history!;

        Assert.Equal(
            [ShipmentStatus.Created, ShipmentStatus.InTransit, ShipmentStatus.AtHub],
            events.Select(e => e.Status).ToArray());
        Assert.Equal(
            events.OrderBy(e => e.OccurredAt).Select(e => e.EventId),
            events.Select(e => e.EventId));
    }

    [Fact]
    public async Task History_UnknownCode_Returns404()
    {
        var response = await _client.GetAsync("/shipments/VN261114AAAAAA/history");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

public class EventContractTests
{
    [Fact]
    public void RoutingKeys_CoverAllStatusesAndAreUnique()
    {
        var keys = Enum.GetValues<ShipmentStatus>().Select(RoutingKeys.For).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, key => Assert.StartsWith("shipment.", key));
    }

    [Fact]
    public void RoutingKeys_UndefinedStatus_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RoutingKeys.For((ShipmentStatus)99));
    }

    [Fact]
    public void Event_SerializesToCamelCaseAndRoundTrips()
    {
        var evt = new ShipmentStatusChangedEvent(
            Guid.NewGuid(),
            ShipmentStatusChangedEvent.CurrentVersion,
            "VN261204ABCDEF",
            null,
            ShipmentStatus.Created,
            "Kho",
            DateTimeOffset.UtcNow,
            "Tran Thi B");

        // Đây là đúng dạng thông điệp đi qua hàng đợi
        var bytes = JsonSerializer.SerializeToUtf8Bytes(evt, JsonDefaults.Options);
        var json = Encoding.UTF8.GetString(bytes);

        Assert.Contains("\"newStatus\":\"Created\"", json);
        Assert.Contains("\"previousStatus\":null", json);

        var back = JsonSerializer.Deserialize<ShipmentStatusChangedEvent>(bytes, JsonDefaults.Options);
        Assert.Equal(evt, back);
    }
    [Fact]
    public void RoutingKeys_MatchAllStatusesPattern()
    {
        // Mẫu "shipment.*" chỉ khớp đúng một từ sau "shipment.", nên khóa không được chứa thêm dấu chấm
        foreach (var status in Enum.GetValues<ShipmentStatus>())
        {
            var parts = RoutingKeys.For(status).Split('.');

            Assert.Equal(2, parts.Length);
            Assert.Equal("shipment", parts[0]);
        }
    }

    [Fact]
    public void SubscriberQueues_AreDistinct()
    {
        // Cùng đọc một hàng đợi thì các bên sẽ chia nhau thông điệp thay vì mỗi bên nhận một bản
        Assert.NotEqual(EventNames.NotificationQueue, EventNames.AuditQueue);
    }
}