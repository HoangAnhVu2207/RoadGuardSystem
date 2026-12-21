# Kế hoạch giữ GPS của video DJI trên từng ảnh AI

Mục tiêu là để PM tra được GPS tham chiếu của drone cho mọi ảnh AI có timestamp nằm trong một khoảng SRT hợp lệ. Operator nộp một video DJI gốc. BE tách SRT trước bước tạo preview. AI nhận video gốc và SRT. Ảnh và GPS vẫn đọc được khi preview lỗi hoặc được tạo lại.

Đặc tả kế thừa luồng video, quyền và lưu trữ đã duyệt. Checkout triển khai là nhánh `anh`, đã fast-forward đến `origin/develop` tại `a54bbc95fb9444a4fe4a99710aca9014d0a36990` và giữ các tệp đang sửa. Worker v1 cho AI tách SRT. Worker v2 chuyển bước tách sang BE. [Đặc tả video](VIDEO-REVIEW-DJI0162.md) · [Hợp đồng worker v1](../../contracts/ai/worker-v1.md) · [Hợp đồng API telemetry](../../contracts/ai/video-telemetry-v1.md)

## Phạm vi và chuẩn nghiệm thu

- **TARGET_CONFIRMED.** Operator chỉ nộp clip DJI gốc. BE trích SRT từ clip đã xác minh trước khi tạo preview và cấp SRT cho AI cùng video gốc. Nếu thiếu hoặc lỗi trích, phát cảnh báo `error when get srt` và tiếp tục inference. Chỉ công bố GPS khi timestamp của ảnh thật khớp cue đo được.
- **CURRENT_VERIFIED trên baseline.** Nhánh `anh` của checkout local ở `54e74bee52da5629c4cb3737a79c720bfa4ea441` và chứa `origin/develop` đã fetch ở `4cacd1e4d132de60cdb05d518e66948a2f08d8f6`. BE trên Docker là bản publish preview 1080p có assembly metadata base `4cacd1e4d132de60cdb05d518e66948a2f08d8f6` và SHA-256 `08fd3093cc6dfae47d7f794e051c1115177e22939660b29c1e3968cf1a565189`. AI runner khớp mã của gitlink `308f0dcb4e7e77aa17b1b09f911c72c48350f6e3`. Stack local dùng cổng loopback 38081 và 38443.
- **CURRENT_VERIFIED trên bản local.** BE kiểm SHA-256 và số byte trước khi dùng FFmpeg, giữ kết quả theo ID video, SHA-256 nguồn và phiên bản bộ tách. Preview bắt đầu encode sau bước trích có giới hạn thời gian. Hợp đồng worker v2 mở rộng admission nội bộ. FE tiếp tục đọc ID, ảnh và timeline qua API hiện hành. [Hợp đồng worker v2](../../contracts/ai/worker-v2.md)
- **Cách thể hiện.** Ảnh phát hiện liên kết GPS qua `workId`, `attemptId`, `sourceVideoFileId`, `frameFileId` và `timestampMs`. Giao diện đặt tọa độ cạnh ảnh và đánh dấu nguồn. Tệp JPEG/WebP giữ nội dung chứng cứ đã lưu. `positionStatus` mô tả vị trí hư hỏng trên mặt đường và độc lập với GPS của drone.
- **Phạm vi bàn giao.** Mỗi task chạy checkpoint trước khi chuyển sang task phụ thuộc. Chỉ chuyển trạng thái đạt khi có kết quả thực. Mốc baseline dùng worker v1. Nghiệm thu thay đổi dùng worker v2 trên Docker local cô lập. Phát hành Ubuntu là checkpoint riêng.

## Tasks và checkpoint

### 1. Xác nhận baseline bằng video thật · Đạt

- [x] Xác minh SHA-256, kích thước, track `DJI.Subtitle` và thời lượng luồng hình bằng FFprobe. Trích lại SRT bằng FFmpeg từ chính `DJI_0162.MP4` đã chọn.
- [x] Đọc kết quả thật qua BE local. Đối chiếu `sourceVideoFileId`, `workId`, `attemptId`, `frameFileId` và timestamp của ảnh. So sánh toàn bộ ảnh phát hiện với cue từ SRT vừa trích. Lưu ảnh thực đầu, giữa và cuối, bbox, tọa độ và cue để người xem kiểm lại.
- [x] Báo rõ bản đang kiểm, việc phân tích được chạy mới hay đọc lại và credential loại nào đã dùng. Bằng chứng baseline chỉ xác nhận luồng tách SRT hiện hành.

Kết quả đọc lại từ Docker local ngày 04/12/2026. Video gốc 837.890.547 byte có track phụ đề mov_text DJI ở stream 2. Luồng hình dài 191,566375 giây và có tốc độ trung bình 24000/1001 fps. FFmpeg trích được 192 cue. Tiến trình kiểm đối chiếu toàn bộ 192 khoảng API với SRT và ghép đúng 801/801 phát hiện trên 296/296 ảnh có phát hiện. Ba ảnh JPEG mẫu có SHA-256 khớp với API, thumbnail WebP trả HTTP 200. PM đúng dự án và phiên Web mới đọc được kết quả. PM dự án khác nhận 403, yêu cầu ẩn danh nhận 401. Job đã lưu là `d7ba3c98-f8c5-4838-aa8e-3ebce3994e3d`.

Kết quả chạy mới với Operator nộp MP4 gốc, gửi `telemetryFileIds: []` và mất 35,74 giây để tải lên và xác minh. Gửi lại yêu cầu nộp trả cùng dataset ID. Job `c5e05b51-c24d-4bea-9bd2-ca9e26f53758` hoàn tất ở lượt thứ ba `638a298b-4281-4040-8c9d-1f2a05a4b8c3`. Sau 367,93 giây chờ, BE báo `Ingested`. Kết quả mới cũng có 296/296 ảnh, 801/801 phát hiện khớp SRT và cùng kết quả phân quyền. Bằng chứng gồm `fresh-gps.png`, `fresh-evidence.json`, `fresh-all-detections.json` và `DJI_0162-source.srt`.

Hai lượt đầu gặp `MEDIA_TIMEOUT`. Quan sát ở lượt thứ hai cho thấy `ffprobe -show_frames` chạm giới hạn 120 giây. Lượt ba dùng timeout 300 giây trong một bản sao runner gắn riêng vào Docker local và tắt preview trong phép đo. Cấu hình gốc của worker và preview đã được khôi phục. HTTPS local được giữ để kiểm đọc từ WebSession. Sau khi khôi phục, `GET /ready` trả HTTP 200 và phiên Web PM mới tải được cùng 192 khoảng GPS cùng ảnh JPEG có SHA-256 khớp.

Tự rà soát lượt một đã đối chiếu định danh video, job và lượt chạy, mọi timestamp và quyền đọc qua phiên Web. Lượt hai đã kiểm phạm vi diff, liên kết tài liệu, tính toàn vẹn của ảnh mẫu và đọc lại bằng chứng sau khi khôi phục cấu hình. Review độc lập chưa yêu cầu. Các checkpoint tiếp theo cần bản triển khai của luồng BE tách SRT.

### 2. BE tách SRT từ nguồn đã xác minh · Đạt

- [x] Dùng nguồn private đã `VERIFIED` của video khảo sát. Đọc đúng checksum và byte count trước khi tách. Dùng FFprobe chọn track subtitle có GPS DJI hợp lệ và FFmpeg xuất SRT, với giới hạn thời gian và dung lượng của xử lý nền.
- [x] Lưu SRT cùng `sourceVideoFileId`, checksum nguồn, checksum SRT, chỉ số track và trạng thái trích xuất. Dùng lại kết quả cho cùng video và phiên bản bộ tách khi retry. Chỉ công bố artifact đã kiểm toàn vẹn.
- [x] Đặt xử lý nền sau nộp dataset. AI và preview chỉ cần chờ kết quả tách hoặc hết thời hạn thử. Lỗi hoặc thiếu SRT chuyển sang trạng thái cảnh báo `error when get srt` và cho phép phân tích tiếp.
- [x] Checkpoint kiểm nguồn đúng, checksum sai, không có track, track mơ hồ, SRT hỏng, hết thời hạn, restart và retry. Tệp gốc cùng lịch sử lượt xử lý phải còn nguyên.

Kết quả BE Release publish kiểm được trên container. Bộ kiểm tập trung đạt 86 unit, 20 API và 1 API với SQL Server cô lập. Trong đó có 19 ca kiểm bộ tách, gồm cache hỏng, tranh chấp hai caller, timeout, thiếu track và restart. Với clip DJI thật, BE chọn stream 2 và lưu 31.182 byte SRT. SHA-256 SRT là `c0948c9453602e1554c048ef8c17de8f722592d7d2a7a0b539f32afb55c3ad0f`.

### 3. Bàn giao SRT từ BE sang AI · Đạt

- [x] Cập nhật hợp đồng giữa `AiVideoCoordinator`, `AiWorkerClient`, `AiWorkerWireContract` và AI `be_worker.py`, `be_worker_contract.py`, `be_worker_runner.py`. Worker hỗ trợ admission v1 đã lưu và admission v2.
- [x] BE gửi SRT trước video gốc, kèm định danh video/lượt xử lý và checksum của hai tệp. AI xác minh SRT độc lập. SRT thiếu, hỏng hoặc sai checksum cho phép xử lý video đã xác minh và ghi mã nguyên nhân.
- [x] Kiểm fixture hợp đồng BE/Python, truyền qua HTTP nội bộ, replay, từ chối tệp sai checksum và đọc kết quả v1.

Lượt v2 mới của clip thật dùng job `9c5f338d-ccae-491a-b12c-c2a1bf59542c`, attempt `3ec063df-2041-41b5-a1ae-918d2cc2352d`. Operator chỉ nộp MP4. Nộp lại cùng yêu cầu trả cùng dataset ID và chỉ có một job. Tệp SRT 31.182 byte có cùng SHA-256 tại BE, admission, tệp AI nhận và artifact AI trả. Test HTTP worker gửi dữ liệu sai checksum xác nhận AI vẫn có thể nhận và phân tích video.

### 4. Ghép GPS theo thời gian và kiểm quyền đọc · Đạt

- [x] Dùng PTS của ảnh trên timeline nguồn. Ghép cue thỏa `startMs <= timestampMs < endMs`. Kiểm mốc biên, khoảng hở, VFR, PTS khác 0, thứ tự longitude/latitude và cue cuối dài hơn luồng hình.
- [x] Dùng API danh sách phát hiện, chi tiết và telemetry để PM tải ảnh và vị trí drone. Ảnh WebP và JPEG dùng chung `frameFileId` của ảnh nguồn.
- [x] Kiểm PM đúng dự án từ phiên Web mới, PM ngoài dự án `403`, ẩn danh `401`, preview lỗi và retry. Đối chiếu lại ảnh, GPS và quyết định PM đã lưu sau khi khởi động lại BE local.

Clip thật có 192 cue, 575/575 khung AI lấy mẫu thuộc cue hợp lệ và 296/296 ảnh có phát hiện khớp GPS, gồm 801 phát hiện. Cue cuối trong SRT đến 192.000 ms. API giới hạn về 191.566 ms theo luồng hình và giữ SRT gốc. Ca thiếu SRT vẫn có ảnh AI với cảnh báo `error when get srt`. Ca SRT gián đoạn có tám ảnh mẫu nằm ngoài cue, giữ GPS trống. Ca preview lỗi giữ GPS và SHA-256 ảnh gốc sau retry. Preview của clip thật `READY`, dung lượng 417.608.994 byte, giảm 50,2% so với nguồn và đáp ứng Range bằng HTTP `206`.

### 5. Nghiệm thu tích hợp và bàn giao · Đạt local

- [x] Thực hiện Operator → upload `VERIFIED` → BE tách SRT → AI thật → PM đọc ảnh và tọa độ. Kiểm thêm ca thiếu SRT, sidecar sai hash, SRT có khoảng hở và preview lỗi.
- [x] Lưu định danh build, checksum nguồn, toàn bộ timestamp/cue và ảnh mẫu đầu, giữa, cuối. Mã AI dùng commit `f928f67bc6a26054d9eace5a2ec1d6200a018d29`.
- [x] Rà soát hai lượt và cập nhật [hướng dẫn FE](../../deploy/fe-handoff/VIDEO-FIELD-REVIEW.md), [knowledge BE](../../docs/RoadGuard-Backend-Official/README.md) và [knowledge AI](../../docs/HoangHaiWarrantySystem-Official/07_AI-FastAPI/README.md).

AI chạy CPU ở 3 khung hình/giây nguồn. Worker mất 662,46 giây trong lượt clip thật. Upload và xác minh mất 62,01 giây, sau nộp chờ đến `Ingested` mất 727,17 giây. Thư mục bằng chứng local là `E:/RoadGuardTestsTemp/gps-proof-20261204`. `v2-provenance.json` ghi hash assembly của lượt chạy thật, image AI và checksum tệp. `v2-evidence.json`, `v2-all-sampled-frames.json` và `v2-gps.png` chứa kết quả đối chiếu. `v2-negative-evidence.json` và `v2-after-restart.json` lưu các ca lỗi và restart.

Trên base `a54bbc9`, dotnet publish Release đạt. SHA-256 assembly BE trong container trùng bản publish. `/ready` trả 200 và đọc lại đúng attempt, GPS, ảnh và quyết định PM. Job v1 đã lưu vẫn trả 192 cue. Một job v2 chạy mới từ clip 10 giây cho kết quả `Ingested` và cue cuối được giới hạn từ 12.000 ms xuống 10.010 ms. Chi tiết hai ca và thông số preview 1920 × 1080, 24000/1001 fps nằm trong `v2-final-base-evidence.json`.

`unit-a54.log` đạt 138/138 test. `api-a54.log` đạt 27/27 test gồm telemetry WebSession với SQL Server, Drone Registry và preview store. AI `ai-worker-tests-with-ffmpeg.log` đạt 85/85 test. Chuyển `TEMP` và `TMP` của phiên unit sang ổ E để đáp ứng kiểm tra dung lượng spool.

**Tự rà soát lần một.** Đối chiếu SHA-256 nguồn và SRT, PTS/cue, biên luồng hình, phân quyền theo dự án và khả năng đọc ảnh khi preview lỗi. **Tự rà soát lần hai.** Đối chiếu fixture v1/v2, replay, restart, hai phía BE–AI và phạm vi thay đổi sau khi cập nhật develop. Review độc lập chưa được yêu cầu.

**Phát hành Ubuntu đang chờ.** Commit AI cần có trên remote để checkout BE tải được submodule và build. Khi phát hành, triển khai AI hỗ trợ v1/v2 trước khi BE bắt đầu gửi admission v2. Bằng chứng ở đây thuộc Docker local.
