# ADR-002: Dùng khóa lạc quan (xmin) để xử lý cập nhật đồng thời

Trạng thái: Đã chấp nhận (tuần 3)

## Bối cảnh

Hai Operator có thể cùng lúc đổi trạng thái một bưu gửi (ví dụ InTransit sang Delivered và InTransit sang Failed). Cả hai đều đọc thấy InTransit và đều hợp lệ theo máy trạng thái, nếu không có cơ chế chặn thì cả hai sự kiện cùng được ghi.

Ở tuần 1, `lock` trong bộ nhớ giải quyết được việc này, nhưng chỉ trong một tiến trình.

## Các lựa chọn

1. **`lock` trong tiến trình.** Không còn hiệu lực khi có hơn một bản Tracking.Api dùng chung cơ sở dữ liệu.
2. **Khóa bi quan** (`SELECT ... FOR UPDATE`). Chặn người đến sau cho tới khi người trước xong.
3. **Khóa lạc quan** bằng cột hệ thống `xmin` của PostgreSQL. Cả hai cùng chạy, người lưu sau bị phát hiện.

## Quyết định

Chọn **khóa lạc quan** với `xmin` làm token đồng thời.

## Lý do

- Hoạt động giữa nhiều tiến trình vì kiểm tra nằm ở cơ sở dữ liệu.
- Xung đột hiếm, nên chi phí thử lại thấp và không ai phải chờ khóa.
- Sự kiện và trạng thái được ghi trong cùng một giao dịch, không thể lệch nhau.

## Hệ quả

- Khi lưu thất bại, repository đọc lại và thử tối đa 3 lần. Lần đọc lại thấy trạng thái mới, máy trạng thái trả 409 đúng nghĩa. Hết 3 lần vẫn xung đột thì trả 409.
- Cách này phụ thuộc đặc thù của PostgreSQL (xmin). Đổi sang cơ sở dữ liệu khác (ví dụ SQLite) phải đổi token đồng thời.
- Trùng mã theo dõi xử lý cùng tinh thần: cứ ghi, khóa chính trùng thì sinh mã mới và thử lại tối đa 3 lần.