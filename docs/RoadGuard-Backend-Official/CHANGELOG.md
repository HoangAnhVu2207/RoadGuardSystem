# Nhật ký thay đổi Backend

## 17/12/2026 · PM11 đo nhiều lỗi và phục hồi hồ sơ Crew

- Web chọn nhiều lỗi VERIFIED cùng tuyến cho một Crew. BE kiểm lại từng dòng lúc giao và trả `issues` tại vị trí PM cần xử lý. M05 trả quy tắc số đo ghim theo phân công. Mobile tính m³ ổ gà từ ba kích thước và dùng M08 để đối soát các lỗi còn thiếu.
- Bộ BEFORE đã khóa gặp mất tệp vĩnh viễn có thể mở sự cố trên cùng nhiệm vụ. PM yêu cầu cùng Crew xác minh hiện trạng và kết luận riêng. Chỉ nhận ảnh hiện trạng mới đúng lượt, giữ lịch sử và quyền đọc nội bộ. [Bàn giao Web, Mobile và ca QA](../handoff/2026-12-17-pm11/README.md)
- Nghiệp vụ PM11 đang ở worktree nhánh `anh`. Xem hồ sơ kiểm thử để phân biệt kết quả SQL/API cô lập với nghiệm thu thiết bị và môi trường máy chủ. [Kế hoạch PM11](../superpowers/plans/2026-12-17-pm11-crew.md)

## 16/12/2026 · Tuyến giao việc R4 và vị trí quay B6

- Tuyến có mã ổn định dùng cho Crew, Reporter và Operator. BE tự tạo từ bộ phân đoạn đã công bố khi dự án chưa có tuyến và các đoạn tạo thành một đường liên tục duy nhất. PM có thể chọn thứ tự và chiều cho dự án cũ hoặc có nhánh, rồi đọc mã thật qua danh sách tuyến hoặc W39.
- PM chọn vị trí quay trong từng chặng tối đa 3.000 m khi giao nhiệm vụ. Web gửi `MISSION_POSITIONS` qua W32. Mobile dùng cùng khoảng lý trình để nhóm chặng và giữ `legId` riêng cho từng MP4. BE đối chiếu GPS dọc tuyến. Web giữ xác nhận bề rộng bằng hình ảnh. [Luồng và ca nghiệm thu Web/Mobile](../handoff/2026-12-16-route-setup/README.md)
- Đã kiểm luồng publish và ánh xạ R4 trên SQL cô lập, kế hoạch 9 km qua API và GPS nhúng từ MP4 thật. Ca video còn khoảng hở GPS được ghi nhận chưa đủ độ phủ. [Đặc tả và kết quả kiểm chứng](../../planning/development/RC4-ROUTE-SETUP.md#kiểm-chứng-trước-phát-hành)

## 09/12/2026 · Giới hạn yêu cầu xác thực

- Gói bổ sung `429 rate_limited`, `Retry-After` và `retryAfterSeconds` cho đăng nhập và các thao tác OTP/email xác thực. Limiter dùng địa chỉ chuyển tiếp đơn chỉ khi kết nối đến từ đúng proxy cấu hình. Ubuntu cấp cấu hình này qua `RG_AUTH_TRUSTED_PROXY` sau khi đối chiếu IP kết nối thực tế. [Hướng dẫn FE](../../deploy/fe-handoff/AUTH-RATE-LIMIT-20261209.md) · [Bằng chứng kiểm thử](../../planning/development/API-VALIDATION-AUDIT-20261209-plan.md)

## 09/12/2026 · Validation theo audit Mobile

- Thống nhất reason 1–1.000 ký tự sau trim; upload sai role trả 403; Field Discovery kiểm type/dimension/unit, cận số đo, precision và thời gian ảnh; Notifications đọc actor/role an toàn.
- Time-anchor mới chặn số âm với `400 validation_error`; 0/null, replay hợp lệ và đọc anchor cũ giữ contract. Không thêm trường hoặc migration.
- Local trên base `a4cc7422`: 1.469 unit, 40 API và 2 integration Fast Track đạt. CI đầu phát hiện source evidence cũ; đã đồng bộ và kiểm local 42/42 Swagger contract test. Release `b8bb9d3117084d92e231eafab9ddf8ec35128c97` đạt CI develop/deploy 23/23 và đã chạy trên Ubuntu; 15 runtime smoke checks đạt, dữ liệu/fingerprint AI trước/sau khớp. Backup HDD `/srv/roadguard/backups/20261208T200959Z` qua SQL VERIFYONLY/SHA-256; không migration/seed. Chưa kiểm APK/UI FE hoặc PUT S3 trong lượt này. [Spec, lệnh kiểm và giới hạn](../../planning/development/BE-VALIDATION-VALI-20261209.md) · [Bàn giao API cho FE/Mobile](../../deploy/fe-handoff/BE-VALIDATION-VALI-20261209.md).

## 08/12/2026 · GPS trước AI và validation nghiệp vụ

- Kiểm GPS từng clip trước khi tạo job AI. PM dùng luồng bay bổ sung hiện hành đến khi có clip đạt. Web đọc `videoGpsChecks` để hiển thị trạng thái từng clip.
- `KEEP_NEW` từ phát hiện của Crew cần ảnh trước sửa đã `VERIFIED` trong lần nộp mới nhất. Tạo dự án cần ngày hết bảo hành. Hạn giao Crew mới phải sau thời điểm server nhận yêu cầu.
- Worker `1d101f5bd97c9c0041f98b7b9f2e0c724e11c21f` xác minh sidecar GPS trước khi suy luận. Thay đổi BE đi kèm nằm trong các commit theo từng task. [Kế hoạch và bằng chứng](../superpowers/plans/2026-12-07-drone-gps-supplement-and-validations.md#kết-quả-thực-hiện-và-tự-review)
- Kiểm local với FT95 ở 3 fps ghi nhận 578 khung hình và 806 phát hiện từ bốn clip DJI_0162. BE ghép được GPS cho toàn bộ khung hình và phát hiện. Kiểm tích hợp BE, AI, SQL và MinIO xác nhận clip hở GPS 1 ms bị chặn khi nộp cùng clip hợp lệ. Hình học tuyến trong phép kiểm này dùng fixture.
- BE `16014172` đạt 1.467/1.467 unit test cục bộ và 23/23 job CI trên `develop`. Tài liệu lỗi khớp mã `warranty_dates_invalid` của API tạo dự án. [CI develop](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47882816020)
- Kiểm hồi quy hạn giao việc đạt 10/10 API test sau khi chụp thời điểm tiếp nhận command trước truy vấn SQL. Gửi lại cùng khóa sau hạn vẫn nhận kết quả đã lưu.
- Xác nhận tương thích Mobile ở lớp API. APK chưa được kiểm trực tiếp trong lượt này. Runtime Ubuntu đã được smoke sau phát hành `3c919858395fbb21dc3efb99500420d37b9c314e`: PDF cũ tải `200`, preview video Range `206`, anonymous `401`, PM đọc được 6 dataset và 6/6 có `videoGpsChecks`.
- Smoke runtime đầy đủ trên project `WEB-DEMO-MX9OVSU7` xác nhận `due_at_must_be_future` `422` với Defect thật, clip hở GPS trả `SUPPLEMENT_REQUIRED/GPS_COVERAGE_GAP` và 0 AI work item, tạo task bổ sung và notification Operator, clip DJI_0162 đạt `PASSED`, AI `Ingested`, ảnh có telemetry GPS. Upload S3 từ Web origin `https://localhost:3000` đạt `OPTIONS 204`, `PUT 200` và expose `ETag`. Backup trước phát hành đã verify tại `/srv/roadguard/backups/20261207T185546Z`. Downtime quan sát được khoảng 572 giây do backup HDD.
- [Bàn giao Web](../../deploy/fe-handoff/DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS-WEB.md)
