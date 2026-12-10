# Khôi phục upload multipart ảnh trong hồ sơ offline đã ký

Base `420e434ea41e7726e688b43c8a82e10c31b9376f` trên `anh-review`. Working tree sạch khi bắt đầu.

## Phạm vi và nguyên nhân

BE cấp phiên thay thế cho ảnh BEFORE hoặc AFTER có phiên `FAILED`, `multipart_restart_required` và `TERMINAL`. Phiên và quyền tiếp tục theo admission phải còn hạn. Giữ ảnh, checksum SHA‑256, loại, kích thước, phạm vi dự án, nhiệm vụ, admission, capture và gói đã ký. Hồ sơ production người dùng báo được bảo toàn trong mọi kiểm thử.

`CURRENT_VERIFIED` Trên fixture local, phương án cập nhật `Files.StorageUri` dẫn đến HTTP 500 vì EF và trigger SQL bảo vệ danh tính của bản ghi file. Nguyên nhân sự cố multipart ban đầu trên Ubuntu chưa xác định.

## Thiết kế

- Thêm `UploadSessions.SupersededByUploadId` để lưu lịch sử, giữ liên kết capture đến phiên đầu, chọn phiên hiện hành có successor rỗng khi đọc, xác minh và đối chiếu evidence. Khóa theo actor/dự án, thao tác tạo phiên, liên kết lineage, audit và receipt dùng cùng giao dịch. Hai yêu cầu đến đồng thời nhận cùng một phiên đang hoạt động.
- Mỗi phiên thay thế có storage key riêng. Worker xác minh byte thực tế từ MinIO rồi copy ảnh sang khóa bất biến của file trước khi ghi `VERIFIED`. Retry sau gián đoạn sử dụng ảnh còn ở khóa riêng. Cleanup phiên cũ chỉ làm việc trên khóa thuộc phiên đó. Worker dọn các object tạm sau kết quả SQL và giữ lịch quét qua khoảng trễ sau hết hạn.
- Migration chỉ thêm cột nullable, khóa ngoại và index. Flag `UploadSession:OfflineMultipartRestartEnabled` tắt theo mặc định. Triển khai và kiểm runtime trước khi bật tạo phiên mới. Sau khi đã phát sinh lineage, dùng cùng bản tương thích với flag tắt để dừng tạo trong khi các phiên đã cấp vẫn có thể đọc và hoàn tất.

## Contract Mobile

1. Khi API part URL trả `409` với `reason: multipart_restart_required`, hoặc readback admission có capture `uploadFailureCode: multipart_restart_required`, lấy `uploadId` của phiên cần thay thế và kiểm ảnh gốc còn lưu.
2. Gọi `POST /api/v1/offline/uploads` với body tạo ảnh cũ và trường top-level `restartUploadId`. Lưu một `Idempotency-Key` mới cho thao tác restart và dùng lại đúng key/body nếu mất phản hồi.
3. `201` trả `id` của upload mới và cùng `fileId`. Lưu mapping và xóa receipt/ETag/phần tải của riêng phiên cũ. Tiếp tục API part URLs, PUT và complete hiện có trên ID mới.
4. Chờ `VERIFIED`, rồi gửi lại nguyên batch đã ký. Admission tiếp tục áp dụng quyền, hạn và điều kiện Fast Track đã có. Ảnh sai byte không thể dùng để commit.
5. `404 upload_session_not_found` bao gồm trường hợp hồ sơ hoặc ảnh không khớp, quyền không hợp lệ, phiên đã hết hạn, mã thất bại khác hoặc cờ đang tắt. Với `POST /api/v1/offline/uploads`, `409 duplicate_request` báo xung đột khi dùng lại key với payload khác. Khi xin URL part, xung đột key trả `409 idempotency_key_reused`. Tải lại trạng thái khi không thể tiếp tục.

Mobile `a91042b2` đã được đối chiếu mã. Hàng đợi hiện dùng lại upload ID đã lưu và chưa xử lý `restartUploadId` hoặc `uploadFailureCode`. Cần bổ sung nhánh restart nhỏ trong queue và kiểm trên thiết bị. Thay đổi BE này sử dụng contract upload và receipt hiện có.

```json
{
  "admissionId": "<ID từ admission hiện có>",
  "captureOriginId": "<ID của ảnh đã khai báo>",
  "restartUploadId": "<ID phiên terminal>",
  "upload": {
    "purpose": "BEFORE",
    "projectId": "<ID dự án>",
    "targetId": "<ID nhiệm vụ>",
    "fileName": "before.png",
    "mediaType": "image/png",
    "sizeBytes": 41860,
    "checksumSha256": "<SHA-256 của byte ảnh gốc>"
  }
}
```

Phiên mới vẫn hết hạn vào thời điểm của phiên cũ. Mobile chỉ thử khi còn ảnh gốc và phiên hiện tại còn hạn. Nếu quyền hoặc phiên đã hết hạn, dùng trạng thái admission để hiển thị hướng xử lý hiện hành.

## Tự review

- Lượt 1 đối chiếu actor, dự án, nhiệm vụ, capture, grant, checksum và thời hạn tại đường ghi. Receipt và lineage dùng cùng giao dịch. Request trễ thao tác theo ID phiên ban đầu. Worker dùng từng khóa object cụ thể và chỉ công bố ảnh đã xác minh.
- Lượt 2 rà các truy vấn đọc file và admission, kiểm tương thích khi migration đã áp mà chưa phát sinh lineage, xác định ảnh hưởng đến queue Mobile và giữ nguyên đường tải của nguồn ngoài hồ sơ đã ký. Sau khi có lineage, đường lui là tắt tạo phiên mới trên runtime tương thích. Review độc lập chưa thực hiện.
- Rà lại các đường tìm một phiên theo `fileId` khi lineage đã có hai phiên. Guard Reporter và hai đường staging PDF lấy phiên hiện hành trước khi xác thực scope. Ca kiểm HTTP đã tái hiện Reporter nhận 500 trước sửa do truy vấn khớp hai phiên. Sau sửa, kiểm yêu cầu Reporter chạm cả phiên cũ và phiên mới phải nhận 404, đồng thời ảnh vẫn tiếp tục được tải và đồng bộ bởi Crew.

## Kiểm thử và phát hành

- [x] Xác định lỗi bất biến trên fixture và bỏ đường cập nhật `Files`.
- [x] Kiểm HTTP qua SQL Server và MinIO thật. Hai yêu cầu đồng thời nhận cùng một phiên thay thế và `fileId` cũ. Replay cùng key, sai phạm vi/checksum, quyền đã thu hồi và request trễ đều có kết quả theo contract. Worker từ chối ảnh đổi byte, dọn multipart cũ và object tạm, rồi trả đúng byte ảnh gốc qua API nội dung. Kiểm EF không còn pending model changes. Lượt tập trung đạt 8/8, gồm migration và Swagger.
- [x] Tải lại ảnh BEFORE trong cửa sổ thực hiện, đạt `VERIFIED` rồi phát lại nguyên batch đã ký. BE ghi nhận bền vững cả `ASSESSMENT`, `START`, `FINISH`. Phát lại lần nữa trả receipt và SQL vẫn chỉ có một START và một FINISH. Kiểm riêng 1/1. Ca ngoài cửa sổ tiếp tục sử dụng Late Claim theo nghiệp vụ hiện hành.
- [x] Regression trước lần siết điều kiện thông báo lỗi đạt 84 ca FIELD, H5, multipart và Swagger. Một ca MinIO bổ sung bị skip trong lượt chạy này.
- [x] Chạy 2 ca HTTP qua API nguồn `420e434e` trên SQL đã áp migration mới, gồm replay và tải nội dung qua SQL, cùng cạnh tranh cancel/complete của Crew. Storage của hai ca tương thích dùng fixture. Kiểm thử nâng cấp riêng dùng dữ liệu cũ trước migration và giữ shape đọc/ghi cũ.
- [x] NORMAL review/export đạt 10 ca. Ca smoke MinIO riêng cần cấu hình phía ngoài bị skip trong lượt đó. Các lượt restart ở trên đã chạy với MinIO thật. Chưa chạy ca restart AFTER riêng hoặc thử trên thiết bị Mobile.
- [x] Kiểm lại rollback migration phạm vi khảo sát trên SQL cô lập, đạt 1/1 khi dừng schema ở đúng migration đang kiểm. Fixture lịch sử của Field Measurement, Safety Resolution và Report Matching ghi theo schema của migration đang kiểm. Migration production của các luồng này giữ nguyên.
- [x] Lượt local cuối đạt 79/79, gồm đường HTTP restart với Reporter nhận 404 trên cả phiên cũ và mới, replay gói đã ký sau `VERIFIED`, các ca lịch sử đã sửa fixture và hồi quy upload. Kết quả ở `offline-release-candidate-api.trx` và `offline-survey-migration-guard.trx`. Kiểm whitespace các file C# đã thay đạt.
- [ ] Kiểm CI đúng SHA trên develop và deploy, xác minh migration và quy trình rollback. Backup HDD, đối chiếu SHA/image, health Ubuntu và cờ runtime.
