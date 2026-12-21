# Worker BE–AI v2

Lượt nhận diện mới dùng v2 theo [spec kiểm tra GPS](../../planning/development/DRONE-GPS-SUPPLEMENT-AND-VALIDATIONS.md). Dữ liệu kết quả đã hoàn thành vẫn đọc được theo phiên bản đã lưu. Trước khi chuyển bản, để các lượt đang xử lý kết thúc và chuyển BE cùng AI theo gitlink của release.

## Tách SRT và gửi nguồn

BE kiểm số byte và SHA-256 của MP4 đã `VERIFIED`. FFprobe xác định stream phụ đề và FFmpeg xuất SRT từ bản gốc trước bước encode preview. Giới hạn ở BE là 45 giây và SRT tối đa 2 MiB. Cache dùng ID video, SHA-256 bản gốc và phiên bản bộ tách. BE so lại hash trước khi gửi. Khi luồng hình kết thúc trước container, BE ghi mốc kết thúc vào manifest để giới hạn cue cuối trong API. Tệp SRT lưu đúng byte do FFmpeg trả. Bản video dùng cho inference là MP4 gốc.

V2 dùng các route private `/internal/v1` và xác thực bằng service Bearer. Admission và result dùng `contractVersion=rg-ai-worker-v2`. Admission mới từ BE có `telemetryInput.outcome=EXTRACTED_VALID` sau khi GPS phủ kín timeline clip. Các trường nhận dạng sidecar gồm:

| Trường | Giá trị |
| --- | --- |
| `outcome` | `EXTRACTED_VALID`, `NO_SUBTITLE_STREAM`, `UNSUPPORTED_STREAM`, `INVALID_TELEMETRY`, `TELEMETRY_AMBIGUOUS` hoặc `EXTRACTION_FAILED` |
| `streamIndex` | Chỉ số track của MP4 gốc. Có thể null khi trích thất bại hoặc thiếu track. |
| `extractorVersion` | Định danh bộ tách. Giữ nguyên giá trị gửi từ BE khi tạo artifact kết quả. |
| `sha256`, `bytes` | Hash và độ dài của SRT gốc khi `EXTRACTED_VALID`. Các kết quả khác dùng null ở cả hai trường. |

Sau admission, BE gửi `PUT /internal/v1/jobs/{attemptId}/telemetry-input` với `Content-Type: application/x-subrip`, `Content-Length` và `X-Content-SHA256`, rồi gửi video qua `PUT /internal/v1/jobs/{attemptId}/input`. Worker lưu xác nhận sau khi đối chiếu kích thước và hash. Gửi lại cùng byte là idempotent. Nếu video tới trước, lượt ở `AWAITING_INPUT` đến khi sidecar đã được xác minh. Checksum hoặc kích thước sai trả `422 INPUT_CHECKSUM_MISMATCH`.

## Kết quả và GPS

Trước khi gọi model, worker kiểm lại byte SRT, cú pháp và phủ GPS trên timeline của video. Thiếu sidecar hợp lệ hoặc timeline hở làm lượt xử lý thất bại trước inference. Kết quả thành công có `outcome=EXTRACTED_VALID` và artifact SRT trùng hash, kích thước, nguồn, chỉ số track và phiên bản bộ tách trong admission. BE xác minh lại artifact và timestamp detection trước khi công bố kết quả. Đọc GPS qua [API telemetry theo work](video-telemetry-v1.md).

Điều kiện ghép là `startMs <= timestampMs < endMs` trên timeline của MP4 gốc. Với lượt lịch sử, GPS có thể rỗng. Vị trí GPS thuộc drone lúc ghi hình. Điểm hư hỏng thực tế được quản lý riêng.

[Fixture chung cho BE và AI](../../tests/fixtures/ai-worker-v2/admission.json) · [Hướng dẫn FE](../../deploy/fe-handoff/VIDEO-FIELD-REVIEW.md)
