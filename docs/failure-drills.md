# Thử lỗi một phần

**Cách thử:** chạy hệ thống bằng Docker Compose, Operator và Customer chạy trên máy host. Mỗi ca dừng MỘT thành phần, thao tác, rồi bật lại.

## Ca 1: RabbitMQ dừng
- **Làm gì:** `docker compose stop rabbitmq`, đổi trạng thái 3 lần, khởi động lại tracking-api, rồi bật RabbitMQ.
- **Thấy gì:** Operator vẫn thành công. 3 dòng trong `outbox_messages` chưa có `PublishedAt`, và vẫn còn sau khi khởi động lại tracking-api. Bật RabbitMQ thì cả 3 được gửi; số dòng `audit_logs` bằng số sự kiện.
- **Vì sao:** sự kiện chờ gửi nằm trong PostgreSQL, không nằm trong bộ nhớ.

## Ca 2: Notification.Api dừng
- **Làm gì:** `docker compose stop notification-api`, đổi trạng thái 2 lần, rồi `start`.
- **Thấy gì:** Operator vẫn thành công. 2 thông điệp chờ trong hàng đợi. Bật lại thì log ghi "Đã đẩy" đủ InTransit và AtHub; Customer xem được lịch sử đầy đủ.
- **Vì sao:** hàng đợi bền giữ thông điệp; lịch sử Customer lấy qua REST.

## Ca 3: Audit.Worker dừng
- **Làm gì:** `docker compose stop audit-worker`, đổi trạng thái 2 lần, rồi `start`.
- **Thấy gì:** Customer vẫn nhận thông báo. 2 thông điệp chờ ở hàng đợi audit. Bật lại thì log ghi "Đã ghi nhật ký" đủ InTransit và AtHub.
- **Vì sao:** mỗi bên nhận có hàng đợi riêng nên lỗi không lan sang nhau.

## Ca 4: Tracking.Api dừng
- **Làm gì:** `docker compose stop tracking-api`, tra cứu từ Operator, rồi `start`.
- **Thấy gì:** Operator báo không kết nối được và không bị sập. Bật lại thì tra cứu trả 200, dữ liệu còn nguyên.
- **Vì sao:** dữ liệu nằm trong PostgreSQL, API không giữ gì trong bộ nhớ.

## Ca 5: PostgreSQL dừng (khoảng 2 phút 30 giây)
- **Làm gì:** `docker compose stop postgres`, tra cứu từ Operator, rồi `start`.
- **Thấy gì:** Operator nhận lỗi 500. OutboxDispatcher liên tục ghi cảnh báo "Outbox chưa gửi được" nhưng tracking-api không sập. Bật lại thì tra cứu trả 200 và ghi được, không cần khởi động lại API.
- **Vì sao:** mỗi lần cần dữ liệu API mở kết nối mới; dữ liệu nằm trong volume.

## Giới hạn đã biết
- Khi PostgreSQL dừng, API trả 500 chung chung, chưa có `ApiError`.
- Sự kiện có thể được giao trùng; bên nhận chống trùng theo `EventId`.
- Thông báo SignalR có thể bị lỡ; dữ liệu đúng lấy qua REST.
- Hàng đợi phải được bên nhận tạo ít nhất một lần.