# Fast Track P1 — Quyền thi công và đồng bộ offline

Base và origin/develop `ea3b0d50e4e81a461c9b7680afb375d0ad3f424e`. Nhánh `anh-review`, working tree ban đầu sạch. Phạm vi dành cho gói Fast Track PM đã giao tại vị trí xác định. NORMAL, FIELD, Field Discovery và các phiên Fast Track cũ giữ đường xử lý hiện hành. Không sửa DbContext, migration, DI hay dữ liệu server.

## Nghiệp vụ đã chốt

- Crew tải quyền có điều kiện trước khi mất mạng. Quyền gắn với Crew, thiết bị, snapshot, binding, lần giao, vị trí, vùng quản lý và policy đang áp dụng. Hạn thi công là mốc nhỏ nhất giữa giờ cấp cộng 24 giờ, dueAt và hạn nghiệp vụ đang hiệu lực. Tải lại giữ nguyên hạn.
- Quyền cho phép Crew đánh giá theo số đo và checklist tại hiện trường. Điều kiện không đạt hoặc chưa rõ thì dừng thi công. Signed Journal chỉ ghi nhận khai báo và ước lượng theo Time Anchor, không xác nhận giờ thi công vật lý.
- Batch đủ ASSESSMENT, START và FINISH được tiếp nhận trước hạn thi công cộng 72 giờ. Thời hạn cung cấp ảnh là 24 giờ từ lần tiếp nhận hợp lệ đầu tiên. Upload có thể được xác minh sau mốc này. Replay bảo toàn timestamp, byte ký, source và effect.
- Thu hồi hoặc thay binding khóa áp dụng vào lượt sửa hiện hành. Giữ chứng cứ theo quyền truy cập và phân biệt hồ sơ cần đối soát với hồ sơ đủ điều kiện nghiệm thu. Late Claim chỉ ghi nhận ngoại lệ đủ điều kiện, không tự nghiệm thu. PM duyệt chính thức với hồ sơ P1 đủ điều kiện bằng màn hiện tại.

## Kế hoạch triển khai

- [x] Snapshot opt-in. Dùng snapshot và facts hiện có để lưu quyền bất biến. Guard task, binding, chính sách và coverage trước khi cấp. Kiểm thời hạn và tái tải.
- [x] Xử lý phiên P1. Kiểm complete signed chain, thời hạn, Time Anchor và dependency. Dùng adapter repair hiện có cho ASSESSMENT/START/FINISH. Giữ provenance, attachment scope và replay. Kiểm regression P0 và NORMAL/FIELD.
- [x] Review và ngoại lệ. Nối case P1 hợp lệ vào PM review hiện hành. Giữ mã phân biệt cho nguồn không đủ điều kiện. Kiểm xung đột, sai quyền, hành vi Late Claim.
- [x] Handoff. Tài liệu Mobile/Web, fixture JSON, test backend từ snapshot qua batch/replay đến attempt và PM review. Tách kết quả BE khỏi nghiệm thu Android ở chế độ máy bay. Tự review contract và scope trước bàn giao.

## Hai lượt tự rà soát

1. Đối chiếu quy tắc cấp quyền, thời hạn, replay, quyền theo dự án và chuyển trạng thái. Phát hiện đường START, FINISH, API-157, PM review và Late Claim có thể đánh giá ngày hết hiệu lực của mapping tại thời điểm xử lý. Đã sửa P1 đối chiếu hiệu lực của mapping tại giờ cấp, tiếp tục yêu cầu mapping chưa bị thay thế, cùng ID/hash và nguồn hiện hành hợp lệ. Ca LocalDB có lỗi trước khi sửa và đạt sau khi đồng bộ ngoài cửa sổ thi công.
2. Đối chiếu phạm vi và contract tiêu thụ. API-157 tạo attempt và chuyển item sang SUBMITTED. API-158 đọc chứng cứ cùng batch và xử lý nghiệm thu. Crew đọc package, item và itemVersion từ GET nhiệm vụ. Phát hiện API đọc nguồn ảnh trả 404 cho BEFORE dù item đã trả fileId. Đã nối ảnh BEFORE từ assessment P1 qua route nguồn hiện hành, kiểm đúng item, task, batch đã ký, phiên bản ảnh và quyền người xem. AFTER dùng luồng đọc FIELD hiện hành. Đã cập nhật ví dụ, Swagger và các trích dẫn nguồn. Các trường P1 đều có điều kiện. Phạm vi tệp gồm Offline, Repair, hợp đồng đọc liên quan, kiểm thử và bàn giao.

Agent nội bộ rà riêng PM review, Late Claim và ca kiểm LocalDB. Review GitHub chưa có.

## Bằng chứng thực thi

- LocalDB chạy qua snapshot, Time Anchor, Signed Journal, upload mô phỏng, replay, API-157, đọc nguồn ảnh và API-158. Có ca âm cho ảnh không tồn tại, sai task và Crew gọi API đọc ảnh dành cho PM. Ảnh BEFORE vẫn đọc được sau khi PM duyệt.
- Bản cuối đạt 66/66 ca SQL trong các nhóm drift/replay, Fast Track, Normal offline, Field, Field Discovery và thông báo, 51/51 unit test Fast Track và Time Anchor, 43/43 kiểm thử contract Swagger. Chín ca HTTP dựa trên Testcontainers dừng ở khởi tạo fixture do Docker Desktop Linux chưa chạy.
- Kiểm backend giới hạn ở local. Android chế độ máy bay, Web mở ảnh qua HTTP, storage thật và Ubuntu cần nghiệm thu tích hợp.
