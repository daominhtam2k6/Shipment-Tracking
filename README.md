# Shipment Tracking – Hệ thống theo dõi bưu gửi (Đề tài 08)

Học phần Phát triển ứng dụng phân tán. Hệ thống quản lý và theo dõi hành trình bưu gửi qua nhiều điểm xử lý.

> **Trạng thái: tuần 6.** REST API lưu PostgreSQL (EF Core); Tracking.Api phát sự kiện vào exchange chủ đề RabbitMQ; Notification.Api đẩy thông báo bằng SignalR; Audit.Worker ghi nhật ký mọi sự kiện vào cơ sở dữ liệu riêng; hai máy khách Operator và Customer. Docker Compose, outbox được bổ sung ở các tuần sau.

## Kiến trúc hiện tại

```mermaid
flowchart LR
    Op["Operator.Client"] -- "REST" --> Api["Tracking.Api :5100"]
    Api -- "EF Core" --> Db[("tracking_db")]
    Api -- "AMQP: shipment.*" --> Ex{{"Exchange tracking.events<br/>(topic)"}}
    Ex -- "hàng đợi notification" --> Noti["Notification.Api :5200"]
    Ex -- "hàng đợi audit" --> Aud["Audit.Worker"]
    Aud -- "EF Core" --> Adb[("audit_db")]
    Noti -- "SignalR, nhóm shipment:{mã}" --> Cus["Customer.Client"]
    Cus -- "REST: trạng thái, lịch sử" --> Api
```

| Dự án | Vai trò |
|---|---|
| `src/Tracking.Contracts` | Hợp đồng dùng chung: DTO, enum, mã lỗi, máy trạng thái, mã theo dõi, cấu hình JSON, tên phương thức SignalR |
| `src/Tracking.Api` | REST API, nguồn sự thật của dữ liệu bưu gửi |
| `src/Notification.Api` | Hub SignalR, đẩy thông báo đến đúng nhóm bưu gửi |
| `src/Operator.Client` | Máy khách nhân viên: tạo bưu gửi, cập nhật trạng thái |
| `src/Customer.Client` | Máy khách khách hàng: theo dõi bưu gửi, nhận thông báo thời gian thực |
| `src/Audit.Worker` | Dịch vụ nền ghi nhật ký mọi sự kiện vào audit_db |
| `tests/Tracking.Api.Tests` | Kiểm thử đơn vị (xUnit) |
| `http/shipments.http` | Request mẫu (REST Client) |

Các tiến trình chỉ chia sẻ `Tracking.Contracts`, không tham chiếu code của nhau.

### Thông báo thời gian thực

- Customer gọi `WatchShipment(mã)` để vào nhóm `shipment:{MÃ}`, rồi mới lấy trạng thái và lịch sử qua REST.
- Thông báo chỉ là tiện ích; dữ liệu đúng luôn nằm ở Tracking.Api. Khi kết nối lại, Customer vào nhóm lại và gọi REST để bù sự kiện bị lỡ, bỏ qua bản trùng theo `EventId`.
- Nếu Notification.Api tắt, việc cập nhật trạng thái vẫn thành công (Tracking.Api chỉ ghi log). Thông báo trong lúc đó bị mất; tuần 5 thay đường gọi nội bộ bằng RabbitMQ để khắc phục.

## Cơ sở dữ liệu

Chỉ Tracking.Api truy cập PostgreSQL; các tiến trình khác lấy dữ liệu qua API.

| Bảng | Nội dung |
|---|---|
| `shipments` | Bưu gửi, khóa chính là mã theo dõi; trạng thái lưu dạng chữ |
| `shipment_events` | Lịch sử sự kiện, khóa ngoại về `shipments`, chỉ mục `(TrackingCode, OccurredAt)` |

Cập nhật đồng thời dùng khóa lạc quan (cột hệ thống `xmin`), xem `docs/adr-002-optimistic-concurrency.md`. Lý do chọn REST xem `docs/adr-001-rest-vs-graphql.md`.

## Chạy bằng Docker Compose

```powershell
Copy-Item .env.example .env   # rồi đặt POSTGRES_PASSWORD
docker compose up -d --build
docker compose ps
```

| Dịch vụ | Truy cập từ máy host |
|---|---|
| tracking-api | http://localhost:5100 |
| notification-api | http://localhost:5200 |
| rabbitmq (quản trị) | http://localhost:15672 (guest/guest) |
| postgres, audit-worker | chỉ trong mạng nội bộ Docker |

Hai máy khách chạy trên host: `dotnet run --project src/Operator.Client` và `dotnet run --project src/Customer.Client`.

### Chạy PostgreSQL và cấu hình

```powershell
docker run --name tracking-db -e POSTGRES_PASSWORD=dev -p 5432:5432 -v tracking-pgdata:/var/lib/postgresql/data -d postgres:16

dotnet user-secrets init --project src/Tracking.Api
dotnet user-secrets set "ConnectionStrings:Tracking" "Host=localhost;Port=5432;Database=tracking_db;Username=postgres;Password=dev" --project src/Tracking.Api
```

Chuỗi kết nối cũng đọc được từ biến môi trường `ConnectionStrings__Tracking` (xem `.env.example`). Khi khởi động, Tracking.Api tự tạo database và áp dụng migration (thử lại tối đa 10 lần nếu PostgreSQL chưa sẵn sàng).

Xem dữ liệu bằng PowerShell:

```powershell
docker exec -it tracking-db psql -U postgres -d tracking_db -c "select * from shipments;"
```

## Yêu cầu

- .NET SDK 10
- Visual Studio Code (khuyến nghị cài thêm C# Dev Kit, REST Client)
- Docker Desktop (chạy PostgreSQL)

## Chạy hệ thống

Mỗi lệnh chạy trong một terminal riêng:

```powershell
dotnet run --project src/Tracking.Api        # cổng 5100
dotnet run --project src/Notification.Api    # cổng 5200
dotnet run --project src/Operator.Client
dotnet run --project src/Customer.Client
```

Cấu hình địa chỉ bằng biến môi trường: `TRACKING_API_URL` (Operator, Customer), `NOTIFICATION_API_URL` (Tracking.Api, Customer).

```powershell
dotnet run --project src/Operator.Client -- http://localhost:5100
```

Cần RabbitMQ (giao diện quản trị tại http://localhost:15672, tài khoản guest/guest):

```powershell
docker run --name tracking-rabbit -p 5672:5672 -p 15672:15672 -d rabbitmq:3-management
```

Địa chỉ RabbitMQ cấu hình bằng `RabbitMq:HostName` (biến môi trường `RabbitMq__HostName`, mặc định `localhost`).

### Độ tin cậy của thông báo

- Hàng đợi và thông điệp đều bền vững; Notification.Api xác nhận (ack) sau khi đã đẩy SignalR. Thông điệp hỏng bị loại bỏ, lỗi tạm thời được đưa lại hàng đợi.
- RabbitMQ đảm bảo giao ít nhất một lần, nên có thể nhận trùng; Customer bỏ qua bản trùng theo `EventId`.
- Notification.Api dừng: thông điệp xếp hàng và được xử lý bù khi bật lại.
- RabbitMQ dừng: Tracking.Api vẫn lưu dữ liệu nhưng sự kiện phát lúc đó bị mất (sẽ khắc phục bằng outbox ở tuần 7).

## Phát hành và đăng ký (pub/sub)

Tracking.Api chỉ gửi sự kiện vào exchange `tracking.events` kèm khóa định tuyến theo trạng thái mới (`shipment.created`, `shipment.in-transit`, `shipment.at-hub`, `shipment.delivered`, `shipment.failed`). Mỗi bên nhận tự tạo hàng đợi **riêng** và nối vào exchange bằng mẫu `shipment.*`:

| Bên nhận | Hàng đợi | Việc làm |
|---|---|---|
| Notification.Api | `tracking.notification.shipment-events` | Đẩy thông báo cho Customer qua SignalR |
| Audit.Worker | `tracking.audit.shipment-events` | Ghi mọi sự kiện vào `audit_db.audit_logs` |

- Thêm bên nhận mới không cần sửa Tracking.Api.
- Mỗi bên nhận độc lập về lỗi: một bên dừng thì sự kiện xếp hàng chờ nó, bên kia không bị ảnh hưởng.
- Chống trùng: `EventId` là khóa chính của `audit_logs` (ghi trùng thì cơ sở dữ liệu từ chối, Audit vẫn ack); Customer bỏ qua `EventId` đã hiển thị.
- Hàng đợi do bên nhận tạo khi khởi động; bên đăng ký sau không nhận lại được sự kiện cũ.
- Audit.Worker dùng cơ sở dữ liệu `audit_db` riêng (tự tạo khi khởi động); chuỗi kết nối `ConnectionStrings:Audit` (xem `.env.example`).

```powershell
dotnet user-secrets init --project src/Audit.Worker
dotnet user-secrets set "ConnectionStrings:Audit" "Host=localhost;Port=5432;Database=audit_db;Username=postgres;Password=dev" --project src/Audit.Worker
dotnet run --project src/Audit.Worker
```

## Chạy kiểm thử

```powershell
dotnet test
```

## API

| Phương thức | Đường dẫn | Mô tả | Mã trả về |
|---|---|---|---|
| POST | `/shipments` | Tạo bưu gửi, sinh mã theo dõi | 201, 400 |
| GET | `/shipments/{trackingCode}` | Trạng thái hiện tại | 200, 404 |
| POST | `/shipments/{trackingCode}/events` | Thêm sự kiện, đổi trạng thái | 201, 400, 404, 409 |
| GET | `/shipments/{trackingCode}/history` | Lịch sử hành trình (cũ nhất trước) | 200, 404 |
| GET | `/health` | Kiểm tra dịch vụ | 200 |

Lỗi nghiệp vụ trả về `{ "code": "...", "message": "..." }` với `code` là một trong:

| Mã lỗi | Ý nghĩa |
|---|---|
| `INVALID_SHIPMENT` | Thiếu tên hoặc địa chỉ người gửi/nhận |
| `INVALID_EVENT` | Thiếu vị trí, trạng thái không hợp lệ hoặc là `Created` |
| `SHIPMENT_NOT_FOUND` | Mã không tồn tại hoặc sai định dạng |
| `INVALID_TRANSITION` | Không được chuyển sang trạng thái này từ trạng thái hiện tại |

Mã theo dõi có dạng `VN` + `yyMMdd` (ngày UTC) + 6 ký tự (không có I, O, 0, 1). API chấp nhận mã viết thường và tự chuẩn hóa.

## Trạng thái hợp lệ

| Từ \ Đến | InTransit | AtHub | Delivered | Failed |
|---|---|---|---|---|
| Created | ✓ | | | |
| InTransit | | ✓ | ✓ | ✓ |
| AtHub | ✓ | | ✓ | ✓ |
| Failed | ✓ | | | |
| Delivered | (trạng thái cuối) | | | |

`Created` chỉ được sinh ra khi tạo bưu gửi, không gửi được qua sự kiện.

## Hợp đồng sự kiện

Mỗi lần tạo bưu gửi hoặc đổi trạng thái, Tracking.Api phát `ShipmentStatusChangedEvent` qua `IEventPublisher` (hiện gọi HTTP sang Notification.Api, tuần 5 chuyển sang RabbitMQ).

| Trường | Ý nghĩa |
|---|---|
| `EventId` | Trùng `EventId` của dòng trong `shipment_events` |
| `Version` | Phiên bản cấu trúc sự kiện (`1.0`) |
| `TrackingCode`, `PreviousStatus`, `NewStatus`, `Location`, `OccurredAt` | Nội dung thay đổi (`PreviousStatus` rỗng khi tạo bưu gửi) |
| `ReceiverName` | Tên người nhận cho dịch vụ thông báo |

Exchange `tracking.events`, khóa định tuyến `shipment.created`, `shipment.in-transit`, `shipment.at-hub`, `shipment.delivered`, `shipment.failed`.