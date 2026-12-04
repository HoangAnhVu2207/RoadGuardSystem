# Worker BE–AI v2

**CURRENT_VERIFIED trên local.** Tài liệu bổ sung [hợp đồng v1](worker-v1.md) theo [spec GPS DJI](../../planning/development/VIDEO-GPS-BE-AI-PLAN-20261204.md). v1 vẫn dùng cho các admission đã lưu. Khi phát hành, AI cần hỗ trợ cả hai phiên bản trước khi BE tạo admission v2.

## Tách SRT và gửi nguồn

BE kiểm số byte và SHA-256 của MP4 đã `VERIFIED`. FFprobe xác định stream phụ đề và FFmpeg xuất SRT từ bản gốc trước bước encode preview. Giới hạn ở BE là 45 giây và SRT tối đa 2 MiB. Cache dùng ID video, SHA-256 bản gốc và phiên bản bộ tách. BE so lại hash trước khi gửi. Khi luồng hình kết thúc trước container, BE ghi mốc kết thúc vào manifest để giới hạn cue cuối trong API. Tệp SRT lưu đúng byte do FFmpeg trả. Bản video dùng cho inference là MP4 gốc.

V2 giữ các route private `/internal/v1` và xác thực bằng service Bearer. Admission và result đổi `contractVersion` thành `rg-ai-worker-v2` và bổ sung object `telemetryInput` với đúng năm trường.

| Trường | Giá trị |
| --- | --- |
| `outcome` | `EXTRACTED_VALID`, `NO_SUBTITLE_STREAM`, `UNSUPPORTED_STREAM`, `INVALID_TELEMETRY`, `TELEMETRY_AMBIGUOUS` hoặc `EXTRACTION_FAILED` |
| `streamIndex` | Chỉ số track của MP4 gốc. Có thể null khi trích thất bại hoặc thiếu track. |
| `extractorVersion` | Định danh bộ tách. BE hiện gửi `be-ffmpeg-dji-v1`. |
| `sha256`, `bytes` | Hash và độ dài của SRT gốc khi `EXTRACTED_VALID`. Các kết quả khác dùng null ở cả hai trường. |

Sau khi admission được chấp nhận, BE gửi `PUT /internal/v1/jobs/{attemptId}/telemetry-input` với Content-Type `application/x-subrip`, Content-Length và X-Content-SHA256, rồi gửi video qua `PUT /internal/v1/jobs/{attemptId}/input`. AI chỉ nhận SRT đúng kích thước và hash đã khai báo. Gửi lại cùng SRT là idempotent. Thiếu sidecar hoặc sidecar sai vẫn cho phép xử lý video hợp lệ.

## Kết quả và GPS

AI kiểm cú pháp cùng timeline. Nếu hợp lệ, AI trả `telemetry.source=EMBEDDED`, `outcome=EXTRACTED_VALID` và artifact SRT có đúng hash và kích thước đã nhận. Kết quả ràng buộc với SHA-256 của video, chỉ số track và phiên bản bộ tách. Nếu SRT thiếu hoặc lỗi, AI trả `source=NONE` và outcome tương ứng. Đọc GPS qua [API telemetry theo work](video-telemetry-v1.md). Khi không có GPS đo được, GET telemetry trả `warning: "error when get srt"`.

Điều kiện ghép là `startMs <= timestampMs < endMs` trên timeline của MP4 gốc. Thiếu cue hợp lệ thì giữ GPS trống. Có thể dùng cùng ảnh gốc, thumbnail và tọa độ bất kể trạng thái preview. Vị trí GPS này thuộc drone lúc ghi hình. Điểm hư hỏng thực tế được quản lý riêng.

[Fixture chung cho BE và AI](../../tests/fixtures/ai-worker-v2/admission.json) · [Hướng dẫn FE](../../deploy/fe-handoff/VIDEO-FIELD-REVIEW.md)
