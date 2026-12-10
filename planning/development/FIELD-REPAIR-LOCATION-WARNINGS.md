# Cảnh báo lệch vị trí nhiệm vụ FIELD và sửa chữa

Base `d304a6e4`, nhánh `anh-review`. Giữ thay đổi có sẵn trong `StoredFile.cs`.

## Quy tắc đã chốt

- FIELD, Normal và Fast Track đều cảnh báo từ 100 m, so sánh theo khoảng cách chưa làm tròn. Cảnh báo độc lập với điều kiện tiếp nhận và duyệt hiện hành.
- Ghim điểm WGS84 từ vị trí khiếm khuyết lúc giao. Nhiệm vụ cũ thiếu điểm ghim trả `NOT_COMPARABLE`. Không lấy tọa độ nguồn phản ánh, thời điểm upload hoặc tâm đoạn để bù.
- FIELD dùng GPS khai báo trong số đo hoặc `GPS_CAPTURE`. Sửa chữa dùng GPS của ảnh AFTER đã xác minh đúng hồ sơ và lần thi công. Kiểm thời điểm ghi GPS và chụp ảnh theo thời điểm FINISH và nhận hồ sơ. Nếu có nhiều điểm hợp lệ, lưu điểm lệch xa nhất với nguồn tương ứng. Tọa độ thiết bị là dữ liệu khai báo.
- PM có thể từ chối bản nộp FIELD kèm lý do. Mobile tiếp tục dùng trạng thái `SupplementRequired` và luồng nhận yêu cầu bổ sung để gửi bản mới. Quyết định `REJECT` được lưu riêng trong lịch sử và không được dùng làm nguồn xác minh lỗi.

Normal và Fast Track dùng `SUPPLEMENT` khi cần minh chứng bổ sung cho cùng lần thi công. Khi PM xác nhận đã thi công sai vị trí, phải lưu nguyên hồ sơ và giao một lượt mới có START, FINISH và bản nộp riêng. API `normal-successors` hiện trả `409 submitted_or_finished_history_requires_intake_review` với hồ sơ đã nộp, nên chưa có đường giao lại trực tiếp từ bước này.

## Thứ tự thực hiện

1. Kiểm mốc và nguồn GPS, lưu snapshot khi giao và kết quả đối chiếu trên từng bản nộp. Giữ cấu trúc payload, hash và trạng thái Mobile hiện hành.
2. Mở contract đọc cho Web PM, nối thông báo vào hồ sơ đã xác minh và giữ xử lý từ chối FIELD trong API review hiện có.
3. Kiểm migration, mốc khoảng cách, hồ sơ thiếu GPS, từ chối và nộp lại, signed offline FIELD/Normal/Fast Track. Tự review về phạm vi, quyền, lịch sử bất biến và khả năng tương thích.
4. Chỉ phát hành qua CI và kiểm tra Ubuntu sau khi local đạt. Reset database là thao tác riêng có xác nhận trực tiếp.

## Bằng chứng local

- **CURRENT_VERIFIED** 76/76 unit, 2/2 SQL FIELD và kiểm schema migration, 31/31 HTTP trên SQL/MinIO local cho Normal, Fast Track, FIELD và đồng bộ offline. HTTP onboarding đạt 7/7 với bộ gửi email giả lập.
- **CURRENT_VERIFIED** Tự review hai lượt về quy tắc khoảng cách, quyền, lịch sử hồ sơ, tương thích Mobile và phạm vi thay đổi. Kiểm định dạng và `git diff --cached --check` đạt. Kiểm review độc lập và runtime Ubuntu có bằng chứng riêng khi hoàn tất.
- **UNKNOWN** Chưa thử gửi email với token thật ngoài mạng, chưa kiểm giao lượt sửa mới từ hồ sơ đã thi công sai vị trí trên Mobile thật và chưa phát hành Web PM.
