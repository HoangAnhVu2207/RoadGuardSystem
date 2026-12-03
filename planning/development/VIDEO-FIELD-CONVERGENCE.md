# Kế hoạch tích hợp khảo sát, minh chứng và kiểm tra hiện trường

Phạm vi local của nhánh `anh`, BE `4cacd1e4d132de60cdb05d518e66948a2f08d8f6`. Đọc cùng [đặc tả](VIDEO-REVIEW-DJI0162.md) và [số liệu thực nghiệm](VIDEO-REVIEW-DJI0162-LOCAL.md). Bốn README đã sửa và hai tài liệu video đã có trong checkout lúc bắt đầu.

## Phân tích và thứ tự

GPS và bbox mô tả lần quan sát. Quyết định của PM, hồ sơ Crew và kết luận Case có quyền, phiên bản và lịch sử riêng. Luồng đọc FE phải phục hồi trạng thái từ BE. Tách phép đo video khỏi kết luận chất lượng nhận diện. Triển khai phần không phụ thuộc quyết định chính sách trước. Mỗi task đối chiếu spec, chạy regression trước/sau, kiểm quyền và tác động dữ liệu, rồi mới ghi trạng thái đạt.

| Task | Công việc và vị trí sửa | Điều kiện chấp nhận |
| --- | --- | --- |
| A. Baseline | Fast-forward develop vào anh, kiểm trạng thái, submodule và Docker. | Ghi SHA, phạm vi local và kết quả kiểm thật. |
| B. Chuyến bay và GPS | Survey V2, AiVideoTelemetryService và bộ test telemetry. Chạy test nộp theo scope, GPS gián đoạn, quyền và sửa telemetry. | Operator nộp video gốc. Thiếu SRT vẫn phân tích được. Flight record 13:55:49 chỉ là ứng viên. Nhập TXT cần mốc quay đã đối chiếu. |
| C. Crew chưa tìm thấy | FieldInspectionWorkflowRepository, DTO intake/review và adapter offline liên quan. Phân biệt chưa thể tới nơi và đã kiểm tra chưa thấy. | Không cần số đo giả. Chỉ Crew đang được giao được nộp, PM yêu cầu bổ sung; hai lần gửi chỉ tạo một kết quả. Không tự kết luận Case/Defect hoặc mở sửa. Smoke nguồn Reporter và AI. |
| D. Hai API đọc | CandidatesController và read path defect. Tìm theo sourceId và trả các nguồn thật của defect, minh chứng đo đạc, tọa độ và CRS nếu có. | WebSession có quyền, lọc đúng dự án, phân trang, nhiều nguồn cùng defect; kiểm 401/403, chưa quyết định, từ chối và dữ liệu cũ. |
| E. Preview và hiệu suất | Worker/đường đọc file. Tích hợp MP4 im tiếng có Range, dùng video gốc cho inference, kiểm cache, retry và dọn vùng tạm. | Kiểm cùng timeline, tệp private, không nhân job. Dùng phép đo 0162 3/5 fps làm baseline. Chỉ đổi mặc định sau khi PM so defect thực. |
| F. Độ phủ Fast Track | Metadata tệp, RoadCoverageRepository, resolver và read projection. Bổ sung tên gốc, liên kết thật của nghĩa vụ, nhận diện warranty và kiểm nguồn khi ghi. | Giữ hash cho trường hiển thị. Test scope chuyển giao, file thiếu phân loại và hai nguồn thực xung đột. Chủ sản phẩm chốt chứng cứ tái xác nhận tài liệu cũ và khóa phân biệt hợp đồng trước khi thay guard/chống trùng. |
| G. Hội tụ | Build solution; chạy unit, API, integration bằng SQL local dùng một lần. Kiểm inventory CI, contract và knowledge space. | Đối chiếu theo từng task; ghi số ca, lỗi, phần chưa kiểm và cách FE test. Kiểm qua SQL/MinIO/AI thật trước kết luận E2E hoặc phát hành. |

## Checklist thực thi

- [x] A. Đối chiếu baseline nhánh `anh` với develop đã fetch. Submodule AI `308f0dcb4e7e77aa17b1b09f911c72c48350f6e3`, kiểm SHA-256 FT95 đạt.
- [x] B. API khảo sát và telemetry đạt. Operator nộp DJI_0162 gốc qua MinIO local, BE trích SRT nhúng, tra được 192 khoảng telemetry. GPS của frame là vị trí tham chiếu drone. Vị trí mặt đường ở Defect đã kiểm vẫn `UNKNOWN`.
- [x] C. Crew nộp được `DEFECT_NOT_OBSERVED` hoặc `SITE_INACCESSIBLE`. Tích hợp SQL kiểm hồ sơ đã nhận, quyền Crew, gửi lặp, ca gắn nguồn AI và PM yêu cầu bổ sung. SDK Mobile và lần nộp có chữ ký từ thiết bị thực ở trạng thái NOT RUN.
- [x] D. Hai API đọc phục vụ PM. Ca API kiểm WebSession độc lập, Bearer, quyền và đọc nguồn Reporter nhiều trang. Smoke AI thật dùng Bearer, kiểm quyết định trước/sau và tải được ảnh gốc với bbox và GPS theo frame.
- [x] E. MP4 local ở trạng thái `READY`, một stream H.264 1280 × 720, 17.409.063 byte. Range 0–1023 trả 206 trong khoảng 38 ms qua loopback. Upload và xác minh tệp 837.890.547 byte mất 27,55 giây qua mạng local. Gửi lại request tạo dataset cùng key giữ một dataset và một job. Lượt worker riêng đạt 801 phát hiện ở 3 fps và 1.393 ở 5 fps. Đối chiếu chất lượng theo từng lỗi thực tế ở trạng thái NOT RUN. 3 fps chỉ áp dụng cho stack đo.
- [x] F. API và SQL kiểm tài liệu `MAINTENANCE_BASIS`, tên gốc, phiên bản nguồn và nghĩa vụ. Quy tắc tái xác nhận hồ sơ thật từng đánh dấu `TEST_ONLY` và khóa nhận diện cùng hợp đồng đang chờ quyết định chủ sản phẩm.
- [x] G. Đối chiếu build, format, kiểm thử liên quan, phân lane CI và tài liệu bàn giao. Sau khi publish và khởi động lại API local, đọc lại được cùng job, 801 phát hiện, 192 khoảng telemetry, quyết định PM và preview Range 206.

## Kết quả hội tụ

| Kiểm tra | Pass | Fail | Skip |
| --- | ---: | ---: | ---: |
| Unit toàn bộ | 1.371 | 0 | 0 |
| API theo phạm vi | 134 | 0 | 1 |
| SQL tích hợp H3 và LD07 trên Testcontainers | 51 | 0 | 0 |

Build đạt và verifier cấu hình CI đạt. Kiểm discovery đủ 251 lớp API, 120 lớp SQL và 51 phương thức SQL được chia lớp nhỏ. SQL Windows không kết nối ở lượt đầu. Lượt Testcontainers thành công dùng cơ sở dữ liệu dùng một lần. Ca API MinIO cấu hình ngoài bị skip. Lượt Docker thật riêng đã qua upload multipart, xác minh và tải kết quả từ MinIO.

Lượt rà soát chức năng sửa lỗi dịch truy vấn EF trên SQL khiến preview trả 500. Sau khi lọc và phân trang trước bước projection, smoke thật đọc được preview. Lượt rà soát thứ hai kiểm truy cập chéo dự án, provenance, idempotency, hợp đồng FE và manifest. Đã cập nhật trích đoạn Swagger và sửa hai chỗ analyzer trong worker preview. Review độc lập, toàn bộ matrix CI, FE trên thiết bị thật và Ubuntu ở trạng thái NOT RUN.

Hai mục chờ quyết định gồm điều kiện để Supervisor xác nhận lại tài liệu gốc có lịch sử `TEST_ONLY` kèm lý do audit, và ID hoặc số hợp đồng dùng để xác định hai bản ghi warranty trỏ cùng một hợp đồng. Hai ngày giống nhau chưa đủ căn cứ.

## Ảnh thu nhỏ WebP cho phát hiện AI

- [x] Contract đọc. Danh sách phát hiện trả `frameFileId` từ frame đã đăng ký của đúng job và lượt xử lý. API ảnh kiểm quyền tệp theo dự án trước khi đọc cache. WebSession và Bearer áp dụng theo quyền đọc ảnh gốc.
- [x] Nén và lưu. BE tạo WebP từ frame JPEG AI thật khi có yêu cầu đầu, cạnh dài tối đa 640 px và chất lượng 80. Dùng lại một tệp theo checksum và profile. Volume `/files` của Docker bàn giao lưu bản nén, tách khỏi vùng tạm của AI. Ảnh gốc vẫn phục vụ popup PM và minh chứng.
- [x] Kiểm với DJI_0162. Job có 801 phát hiện, tương ứng 296 frame có phát hiện. Mẫu 24 frame từ 10,45 MiB xuống 0,59 MiB, giảm 94,31%. Ảnh WebP lớn nhất 38,35 KiB. Kiểm kích thước ảnh, tỷ lệ, bbox mẫu và quyền truy cập. Sau khi khởi động lại BE local, tải lại 24 ảnh cho cùng SHA-256 và thời điểm cập nhật cache.
- [x] Hai lượt tự rà soát. Lượt đầu kiểm quyền, nguồn ảnh và đường lưu mặc định, đồng thời bổ sung volume `/files` cho Compose bàn giao. Lượt hai kiểm diff, tương thích contract đọc, build, format và hướng dẫn FE. API đạt 22 pass, 0 fail và 2 skip ở các bài upload MinIO ngoài bộ lọc cấu hình. SQL đạt 1 pass, 0 fail, 0 skip. Đã kiểm đọc ảnh thật qua MinIO local riêng. Review độc lập, FE trên thiết bị thật và phát hành Ubuntu ở trạng thái NOT RUN.

[Hướng dẫn FE](../../deploy/fe-handoff/VIDEO-FIELD-REVIEW.md) · [Benchmark local](VIDEO-REVIEW-DJI0162-LOCAL.md) · [Biên bản smoke DJI_0162](E:/RoadGuardTestsTemp/convergence-20261203/dji0162-e2e.json) · [Kiểm đọc lại sau khi khởi động API](E:/RoadGuardTestsTemp/convergence-20261203/dji0162-restart.json)
