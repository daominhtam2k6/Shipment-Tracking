# ADR-001: Dùng REST cho toàn bộ API phía máy khách

Trạng thái: Đã chấp nhận (tuần 3)

## Bối cảnh

Hệ thống có hai máy khách dạng console:
- Operator.Client: tạo bưu gửi, cập nhật trạng thái, xem trạng thái, xem lịch sử.
- Customer.Client: xem trạng thái và lịch sử một mã, nhận thông báo.

Mỗi màn hình chỉ cần một tập dữ liệu cố định. Đề tài đã quy định bốn endpoint REST tối thiểu.

## Các lựa chọn

1. **Chỉ REST.** Mỗi tài nguyên một URI, mã trạng thái HTTP thể hiện kết quả.
2. **Chỉ GraphQL.** Một endpoint, máy khách tự chọn trường.
3. **REST kết hợp GraphQL.** REST cho thao tác ghi, GraphQL cho truy vấn tổng hợp.

## Quyết định

Chọn **REST** cho toàn bộ API phía máy khách.

## Lý do

- Đề tài quy định sẵn bốn endpoint REST.
- Dữ liệu trả về cố định và nhỏ, không có hiện tượng truy xuất thừa hoặc thiếu đáng kể. Customer cần hai lời gọi (trạng thái, lịch sử) lúc bắt đầu, chi phí này chấp nhận được.
- Bộ nhớ đệm HTTP, công cụ kiểm thử (.http, curl) và việc đọc nhật ký đều đơn giản với REST.
- GraphQL đòi hỏi thêm lược đồ, bộ phân giải và giới hạn độ sâu truy vấn, chi phí học và vận hành không tương xứng với nhu cầu.

## Hệ quả

- Nếu sau này thêm bảng điều khiển cho Operator cần nhiều tổ hợp dữ liệu, xem xét thêm GraphQL cho riêng màn hình đó (lựa chọn 3).
- Mọi lỗi nghiệp vụ trả về cùng một dạng `ApiError`, máy khách chỉ cần một hàm đọc lỗi.