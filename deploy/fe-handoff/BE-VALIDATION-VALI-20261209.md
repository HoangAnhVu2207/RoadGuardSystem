# Bàn giao FE/Mobile: validation BE theo vali.md

Ngày: 09/12/2026. Base source: `a4cc742265e2dee10f49fee3ddf154b123e512e3` (trùng `origin/develop` khi bắt đầu).

Trạng thái: **đã phát hành lên Ubuntu**, release `b8bb9d3117084d92e231eafab9ddf8ec35128c97` từ deploy, kiểm runtime lúc khoảng 03:22 ngày 09/12/2026 giờ Việt Nam. [API public](https://roadguardsystem.tail79aea8.ts.net/health) trả 200 Healthy. CI [develop](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/48147986911) và [deploy](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/48150227805) đều đạt 23/23 trên đúng SHA. Team FE tự cập nhật client nếu cần; gói này không sửa code FE/Mobile. [Spec và bằng chứng](../../planning/development/BE-VALIDATION-VALI-20261209.md) · [Plan](../../planning/development/BE-VALIDATION-VALI-20261209-plan.md).

## API và phần FE cần đối chiếu

| API | Quy tắc | Client xử lý |
|---|---|---|
| `POST /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/accept`, `/reject`, `/cancel`, `/assign`, `/reassign` | `reason` sau trim dài 1–1.000 ký tự; sai trả `400 validation_error` | Đồng bộ maxlength và bộ đếm theo chuỗi sau trim. Giữ nguyên form khi BE từ chối; không coi thao tác đã thành công. |
| `POST /api/v1/uploads` | Role không được luồng upload nhân sự hỗ trợ trả `403 access_forbidden`. Reporter không dùng API này để upload ảnh phản ánh. | Phân biệt lỗi quyền 403 với payload upload sai `422 upload_validation_failed`; không tự retry bằng cùng role. Dùng flow Reporter riêng hiện hành. |
| `POST /api/v1/projects/{projectId}/field-observations/{observationId}/submissions` | Kiểm loại/chiều/đơn vị/số đo và thời gian ảnh; sai trả `400 validation_error` | Gửi bộ đo hợp lệ theo bảng dưới; ảnh không có thời gian thì để null/không gửi, không tự bịa thời gian/GPS. |
| `GET /api/v1/notifications`, `GET /api/v1/notifications/{notificationId}`, `POST /api/v1/notifications/{notificationId}/read` | Actor/role không hợp lệ trả `401 auth_unauthorized` | Dùng session/token hợp lệ và xử lý đăng nhập lại theo flow hiện hành. Đây là guard phòng vệ; không đổi metadata hay API mở nguồn. |

Các API vẫn dùng ID đầy đủ, scope dự án, version/If-Match và Idempotency-Key hiện hành. Phần rút gọn mã hiển thị được giao riêng cho FE trong [audit UI](FE-SHORT-DISPLAY-CODES-AUDIT.md); không dùng mã ngắn thay ID khi gọi API.

## Số đo Field Discovery

| Trường | Giá trị hợp lệ |
|---|---|
| `type` | `DepressionDepth`, `SlabFaultingHeight`, `ShoulderErosionExtent`, `Area`, `DepressionLength` hoặc `DepressionWidth`. Gửi đúng tên enum để khớp chính sách Fast Track hiện hành; không gửi Unknown hoặc tên tự đặt. |
| `dimension` / `unit` | `Area` dùng `AREA` / `m²`. Các loại chiều dài khác dùng `LENGTH` / `mm`, `cm` hoặc `m`. Đơn vị đối chiếu sau trim và chữ thường. Không tự đổi giá trị số giữa các đơn vị. |
| `state: KNOWN` | `value` khác null, từ 0 đến `9999999999999.999999`, tối đa sáu chữ số thập phân có nghĩa; `unknownReason` null. BE từ chối sai precision, không tự làm tròn. |
| `state: UNKNOWN` | `value: null`, có `unknownReason` theo giới hạn hiện hành; vẫn cần type/dimension/unit hợp lệ. |
| `evidence[].capturedAt` | Nullable; nếu gửi thì không được ở tương lai so với đồng hồ BE lúc tiếp nhận. `ObservedAt` đã có kiểm tra riêng. |

Ví dụ một số đo hợp lệ:

```json
{
  "sampleId": "depth-1",
  "type": "DepressionDepth",
  "value": 12.5,
  "state": "KNOWN",
  "dimension": "LENGTH",
  "unit": "mm",
  "instrument": "Thước đo",
  "method": "Đo độ sâu tại hiện trường"
}
```

Ví dụ này chỉ là phần tử trong `measurements`, không phải toàn bộ payload. Những phần còn lại, thời điểm quan sát và quyền nộp vẫn theo contract hiện có.

Thiếu ảnh/GPS/số đo trong trường hợp contract cho phép vẫn gửi PM xem xét ở `PENDING_PM`; không vì thiếu dữ liệu mà tự mở Fast Track. Điều kiện ảnh trước sửa VERIFIED khi PM `KEEP_NEW`, grant, nguồn ảnh và quyền Crew vẫn giữ nguyên. Request validation lỗi không tạo submission hay thay version draft; FE sửa dữ liệu rồi gửi lại đúng contract khóa chống trùng, không tự bỏ If-Match.

Validation đơn vị có đối chiếu sau trim/chữ thường, nhưng chính sách Fast Track hiện có vẫn dùng tên type và đơn vị chuẩn của payload. Client nên gửi chính xác các giá trị trong bảng; BE không tự chuyển đổi đơn vị hoặc sửa số đo để đạt Fast Track.

## Time-anchor

Owner đã chốt: `POST /api/v1/projects/{projectId}/offline/time-anchors` chặn `requestSentMonotonicMilliseconds < 0`, trả `400 validation_error`; 0/dương/null giữ nguyên ý nghĩa. Client phải lấy monotonic clock thực, không dùng thời gian tường, không tự gán 0 để thay giá trị lỗi. Bước đánh giá thời gian cũ vẫn giữ kiểm tra contradictory; GET anchor cũ không bị chặn chỉ vì số âm. Quy tắc đã được áp dụng và kiểm trên runtime release nêu trên.

## Bằng chứng và giới hạn

Kiểm local đạt 1.469/1.469 unit, 40/40 API và 2/2 SQL integration Fast Track. API host thật và SQL cách ly xác nhận status, quyền, replay và dữ liệu không đổi khi request sai. Đọc anchor âm cũ vẫn thành công nếu actor có quyền. Những con số này là các suite được chạy trong phạm vi gói, không phải toàn bộ API/integration suite.

Kiểm bổ sung 42/42 Swagger contract test sau đồng bộ source evidence. Runtime public đạt 15 kiểm tra: đăng nhập đủ năm role và đọc thông báo; Reporter upload trả 403; time-anchor âm trả 400; anonymous notifications trả 401; WebSession đọc PDF cũ đúng checksum và video preview Range 206. Dữ liệu, fingerprint kết quả AI và schema trước/sau khớp. Backup HDD đã qua SQL VERIFYONLY/SHA-256 tại `/srv/roadguard/backups/20261208T200959Z`; không cần seed lại.

Reason boundary, Field Discovery và invalid principal đã kiểm local/CI; không tạo hồ sơ ghi nghiệp vụ trên server chỉ để kiểm lại. Chưa kiểm PUT S3, APK hoặc giao diện FE trực tiếp trong lượt này. Các lỗi môi trường ban đầu về phông PDF và endpoint SQL đã được xử lý trong process test và chạy lại đạt; cảnh báo analyzer/EF sẵn có vẫn được ghi trong spec. Gián đoạn health quan sát khoảng 11 phút 27 giây trong cửa sổ backup/cập nhật.
