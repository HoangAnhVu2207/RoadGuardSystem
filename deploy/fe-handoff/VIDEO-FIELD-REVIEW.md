# Bàn giao FE cho khảo sát, minh chứng và xác minh hiện trường

Các endpoint dưới đây đã được kiểm trên BE local trong phạm vi ở checklist. Web dùng WebSession và cookie hiện hành trên cùng đường dẫn API qua proxy của FE. Các lệnh ghi hỗ trợ WebSession tiếp tục yêu cầu `X-CSRF-TOKEN` theo contract của từng endpoint. Mobile gửi Bearer theo luồng hiện hành.

## Kết nối và chuẩn bị ca test

API Ubuntu dùng base URL `https://roadguardsystem.tail79aea8.ts.net`. Kiểm tra `GET /health` trước khi mở luồng. Web dùng proxy cùng origin và chuyển tiếp cookie WebSession. Mobile dùng base URL Ubuntu với Bearer token.

Môi trường sau reset khởi tạo 14 tài khoản thử nghiệm gồm 2 Supervisor, 2 PM, 2 Operator, 4 Crew và 4 Reporter. Lấy thông tin đăng nhập qua kênh nội bộ của nhóm. Supervisor tạo dự án và phân công PM. PM thêm tim tuyến, thành viên và nhiệm vụ khảo sát để FE có dữ liệu kiểm thử. Operator nhận nhiệm vụ và nộp clip drone gốc. PM kiểm tra phát hiện, GPS tham chiếu và bản phát trước khi điều phối Crew.

## Operator nộp video và PM xem tuyến

| Endpoint | FE dùng để |
| --- | --- |
| `GET /api/v1/projects/{projectId}/ai-videos?datasetId={datasetId}` | Lấy các lượt video với `workId`, `sourceVideoFileId`, `jobId` và trạng thái. |
| `GET /api/v1/projects/{projectId}/ai-jobs/{jobId}/detections?offset=0&limit=50` | Liệt kê phát hiện của job. Mỗi mục có thể có `frameFileId` để tải hình thu nhỏ. Tải tiếp theo `hasMore`, tăng `offset` theo số mục đã nhận. |
| `GET /api/v1/projects/{projectId}/ai-candidates/{detectionId}` | Mở chi tiết một phát hiện để lấy frame, bbox, timestamp và phiên bản nguồn cho bước PM quyết định. |
| `GET /api/v1/files/{fileId}/thumbnail/content` | Tải ảnh WebP của frame AI thật. Dùng `frameFileId` từ danh sách để hiển thị từng card. |
| `GET /api/v1/files/{fileId}/content` | Mở ảnh JPEG gốc khi PM bấm xem chi tiết, dùng cùng `frameFileId`. |
| `GET /api/v1/projects/{projectId}/ai-videos/{workId}/telemetry` | Đọc track theo `workId`, trạng thái SRT và nguồn vị trí tham chiếu. |
| `GET /api/v1/files/{fileId}/preview` | Đọc trạng thái bản xem trước của `sourceVideoFileId`. |
| `GET /api/v1/files/{fileId}/preview/content` | Phát MP4, hỗ trợ `Range`, `206` và tua theo timestamp. Dùng `contentPath` khi `READY`. |
| `POST /api/v1/files/{fileId}/preview/retry` | PM hoặc Supervisor có quyền đọc tệp yêu cầu thử lại bản xem trước đã lỗi. |

Operator nộp video gốc theo nhiệm vụ và scope đã giao. Một video có thể đi qua nhiều đoạn trong scope. Operator gửi MP4 DJI gốc với `telemetryFileIds: []`. BE kiểm checksum, trích SRT bằng FFmpeg trước khi tạo preview và gửi riêng SRT cùng bản gốc cho AI. BE phục vụ timeline GPS để FE ghép với từng ảnh theo timestamp của video nguồn. [Kết quả kiểm GPS trên Docker local](../../planning/development/VIDEO-GPS-BE-AI-PLAN-20261204.md) Bản phát là một MP4 H.264 im tiếng, tối đa 1080p, giữ timeline và nhắm khoảng một nửa dung lượng gốc. FE gắn `contentPath` cùng origin cho player Web với `preload="metadata"`. Tôn trọng màn hình chờ khi `PENDING` hoặc `PROCESSING`. Với `ABSENT` hoặc `FAILED`, cho người dùng mở nguồn gốc theo nhu cầu. `409 preview_not_ready` yêu cầu lấy lại metadata. Với clip có audio, mã `preview_audio_policy_unset` cho biết profile hiện tại chỉ xử lý clip im tiếng. Nếu bản nén bằng hoặc nặng hơn nguồn, BE trả `FAILED` với `preview_not_smaller`. Preview chạy nền khi `VideoPreview__Enabled=true`.

Tải WebP khi card đến gần vùng nhìn. Web dùng URL cùng origin qua proxy có WebSession. Mobile dùng Bearer và giới hạn số ảnh đang tải đồng thời. GET ảnh dùng phiên xác thực hiện hành. Khi `frameFileId` là null hoặc API trả `404` thì dùng ảnh giữ chỗ. Với `503 thumbnail_unavailable`, cho thử lại theo nhu cầu. Xử lý `401` và `403` theo phiên và quyền dự án.

BE tạo WebP ở lần đọc đầu, cạnh dài tối đa 640 px, chất lượng 80 và giữ tỷ lệ ảnh. Các lần đọc sau dùng lại một tệp theo SHA-256 và thông số nén trong volume `/files`. Dùng cùng bbox chuẩn hóa trên vùng ảnh thực khi hiển thị hai kích cỡ. Popup dùng JPEG gốc để PM phóng to kiểm tra vết nứt nhỏ.

Khi mở ảnh, lấy `workId` và `sourceVideoFileId` từ mục video. Lấy `timestampMs` từ chi tiết `ai-candidates/{detectionId}`. So khớp `attemptId` và `sourceVideoFileId` giữa telemetry và chi tiết phát hiện trước khi ghép GPS với `frameFileId`. Chọn đúng khoảng `startMs <= timestampMs < endMs`. Nếu thiếu khoảng hợp lệ, để GPS của ảnh là `null` và hiển thị **Không có GPS tại thời điểm này**. Khi API trả `warning: "error when get srt"`, vẫn hiển thị ảnh và các phát hiện đã có. Nếu `status` là `OPERATOR_ESTIMATE`, ghi rõ nguồn là ước lượng của Operator.

Hiển thị GPS đo được của frame với nhãn **Vị trí drone tham chiếu**. FE dùng `timestampMs` để nhảy tới mốc video. `location` từ API nguồn là thông tin vị trí khiếm khuyết. Khi trạng thái `UNKNOWN`, UI ghi **Chưa xác định vị trí trên mặt đường** và giữ landmark, đoạn tuyến cùng ảnh để PM chuẩn bị giao xác minh.

Docker local đã xác minh bằng `DJI_0162.MP4` thật với 296/296 ảnh phát hiện khớp GPS, ảnh và track đọc được sau khi retry preview hoặc restart BE. Dùng dữ liệu này để đối chiếu FE khi bản BE–AI tương ứng được phát hành. [Biên bản nghiệm thu local](../../planning/development/VIDEO-GPS-BE-AI-PLAN-20261204.md)

## Đọc quyết định và nguồn minh chứng cho PM

`GET /api/v1/projects/{projectId}/candidate-decisions?sourceKind=REPORT&sourceId={reportId}` cũng nhận `sourceKind=AI_DETECTION` với `sourceId={detectionId}`. Gọi lại khi mở một nguồn hoặc chuyển thiết bị. Kết quả `200 UNDECIDED` mở luồng ra quyết định hiện hành. Kết quả `200 DECIDED` mang `decisionId`, `decision`, `defectId`, `reason`, `actorId`, `decidedAt`, `version`. Hiển thị liên kết Defect khi có ID. Với `REJECT`, hiển thị quyết định và lý do. Giữ riêng trạng thái lỗi của `400`, `401`, `403`, `404` hoặc `503`. Trả về `404` khi không tìm thấy nguồn trong phạm vi dự án. Endpoint ghi quyết định tiếp tục dùng contract hiện hành.

`GET /api/v1/projects/{projectId}/defects/{defectId}/sources?pageSize=50` nhận `pageSize` từ 1 đến 100. Đọc `items[]` theo từng nguồn, gửi nguyên giá trị `nextCursor` với query `cursor` để lấy trang tiếp. Dừng khi `nextCursor=null`. `measurementEvidence[]` là danh sách cấp Defect, trả cùng mỗi trang. UI nên dùng `evidenceId` để tránh hiển thị lặp.

| Trường | Cách hiển thị |
| --- | --- |
| `REPORT` | Mỗi mục có `caseId`, `reportId`, `description`, `receivedAt`, `supplements[]` và `evidence[]`. Giữ ảnh gốc và ảnh bổ sung dưới đúng phản ánh. |
| `AI_DETECTION` | Mỗi mục có `detectionId`, `jobId`, `mode` và ảnh `AI_FRAME` nếu đã sẵn sàng. Bbox là `[x,y,width,height]` chuẩn hóa trên toàn ảnh. Dùng `frameWidth` và `frameHeight` để căn overlay vào vùng ảnh thật. |
| `measurementEvidence` | Nhóm ảnh đo theo `taskId`, `submissionId`. Dùng `contentPath` được trả từ BE khi có để đọc đúng scope. |
| `capturedAt`, `receivedAt`, `detectedAt`, `timestampMs` | Hiển thị riêng thời điểm chụp, tiếp nhận, thời điểm phát hiện tuyệt đối và thời gian tương đối trong video. Trường tuyệt đối có thể null. |
| `location` và `evidence[].gps` | Tách vị trí hư hỏng và vị trí từng minh chứng. Dùng `wkt`, `srid`, `authority`, `axisOrder`, `unit`, `profilePath` khi cần đổi hệ tọa độ. Khi `CRS_UNRESOLVED`, ghi trạng thái và chờ dữ liệu CRS trước khi vẽ bản đồ. Giữ null cho tọa độ và accuracy còn thiếu. |

Đọc ảnh qua đường dẫn `contentPath` và phiên đã xác thực. Khi ảnh chưa sẵn sàng, UI vẫn giữ mục nguồn để PM biết dữ liệu nào đang thiếu. Hai API đọc này áp dụng cho PM có quyền dự án. Dùng chung phần hiển thị khi đối chiếu nguồn hoặc mở Defect từ màn đo đạc, Normal và Fast Track bằng phiên PM.

## Crew xuống hiện trường và PM yêu cầu bổ sung

Sau khi nhận và bắt đầu nhiệm vụ xác minh hoặc đo, Crew nộp `POST /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/submissions`. Gửi `captureType: "MEASUREMENT"`, `measurements: []` và `visitObservation` theo trường hợp thực tế.

| Nút trên Mobile | Payload `visitObservation` |
| --- | --- |
| Đã kiểm tra nhưng chưa thấy lỗi | `outcome: "DEFECT_NOT_OBSERVED"`, `occurredAt`, `detail`, `inspectedArea`. |
| Chưa tiếp cận được vị trí | `outcome: "SITE_INACCESSIBLE"`, `occurredAt`, `detail`. Để trống `inspectedArea`. |

Gửi ảnh thật trong `evidence` khi có. Dùng `originId`, `startOriginId`, `parentSubmissionId`, ETag và `Idempotency-Key` theo luồng FIELD hiện hành. Khi đồng bộ offline, giữ `visitObservation` trong payload đã ký. PM đọc `GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/submissions/{submissionId}` và hiển thị `readiness: "INCOMPLETE"` cùng `missingReasons`. PM gửi `POST /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/reviews` với `decision: "SUPPLEMENT"` và lý do để Crew kiểm tra lại. `CONFIRM` và `NO_DEFECT` trên hai hồ sơ này trả `409 field_result_insufficient`. Hồ sơ Case và Defect tiếp tục chờ xử lý theo luồng hiện hành. [Ví dụ submit, ETag và offline](CREW-SAFETY-AND-REVIEW.md)

## Căn cứ độ phủ Fast Track

Supervisor dùng `POST /api/v1/uploads` để nộp PDF `purpose: "MAINTENANCE_BASIS"`, `projectId` và `targetId` cùng là ID dự án, tối đa 20 MiB. Gửi `fileName`, `mediaType: "application/pdf"`, `sizeBytes`, `checksumSha256` theo luồng upload hiện có. Sau `VERIFIED`, `GET /api/v1/files/{fileId}` trả `originalName` khi hệ thống còn metadata tên tệp gốc.

Đọc `GET /api/v1/projects/{projectId}/road-coverage` để lấy `scopes[]` cùng package, defect, lý trình và phiên bản gắn với nghĩa vụ thật. Dùng `sources[]` và `warranty` để trình bày hồ sơ, thời hạn và phạm vi. Dùng `history[]` để xem xác nhận trước đây. Xác nhận độ phủ vẫn dùng POST cùng đường dẫn với ETag và `Idempotency-Key`. Upload tài liệu chỉ đưa tệp vào danh mục, bước xác nhận vẫn do Supervisor thực hiện. `TEST_ONLY` hiện tiếp tục bị chặn trước thi công.

## Checklist để FE kiểm khi ghép giao diện

- [ ] PM mở lại phản ánh và phát hiện AI đã xử lý từ phiên Web mới. Kiểm `KEEP_NEW`, `LINK_EXISTING`, `REJECT` và `UNDECIDED`.
- [ ] Mở Defect có nhiều phản ánh, mở đúng ảnh gốc và ảnh bổ sung của từng người. Cuộn qua trang tiếp, đối chiếu ảnh đo đạc với lần nộp.
- [ ] Mở phát hiện tại mốc có và thiếu GPS. Kiểm ảnh gốc, bbox và player tại cùng `timestampMs`. Thử tua qua proxy Web và một thiết bị Mobile.
- [ ] Cuộn danh sách phát hiện để kiểm tra card tải `image/webp` theo vùng nhìn. Mở popup và kiểm ảnh JPEG gốc, bbox, quyền đọc và ảnh giữ chỗ.
- [ ] Crew nộp hai kết quả hiện trường và PM trả bổ sung. Kiểm gửi lại cùng payload, đăng nhập Crew khác và xác minh trạng thái trên màn PM.
- [ ] Supervisor nộp PDF đúng mục đích, đối chiếu tên gốc và hiển thị nghĩa vụ Fast Track. Kiểm hồ sơ thử bị chặn ở bước thi công.

Tình trạng chạy và các mục chờ quyết định nằm trong checklist của gói. [Kế hoạch và biên bản](../../planning/development/VIDEO-FIELD-CONVERGENCE.md)
