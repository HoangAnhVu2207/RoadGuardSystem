# Phạm vi chồng lấn và giới hạn 3 km cho đợt bay RoadGuard

TARGET_CONFIRMED theo quyết định của Anh ngày 10/12/2026. BE làm trên `anh-review` từ `7b7d81545ec727ba8b37f5d651dee656de20a3c4` trong `D:/RG-anh-review`. Worktree BE sạch lúc bắt đầu. Web PM dùng worktree riêng `D:/RG-web-survey-scope` từ `39f8ec87b46c5bc1cb57cdd693445879765c8f21`. Bước cập nhật Ubuntu chờ Anh duyệt sau khi xem kết quả local.

## Nghiệp vụ

- Bay cơ sở, đột xuất và định kỳ xét theo cùng dự án, tuyến và loại khảo sát. Hai đợt đang mở chồng lấn một khoảng có chiều dài dương trả `409 survey_scope_overlap`, kể cả khi khác `targetBand`. Phạm vi chỉ chạm đầu mút được tạo. Phép so dùng offset trên phiên bản tuyến đã lưu. Nếu một phạm vi cũ thiếu dữ liệu hoặc hai phiên bản chưa có căn cứ quy đổi, trả `409 survey_scope_comparison_required`.
- Kế hoạch và nhiệm vụ sinh ra từ kế hoạch là một đợt. Một kế hoạch định kỳ có một nhiệm vụ cho mỗi lượt và dùng toàn bộ phạm vi đã ghim. Tuần hoặc tháng và điều kiện chờ bổ sung áp dụng theo từng kế hoạch. Ví dụ hai kế hoạch Km 0–3 và Km 3–6 có lịch riêng và đều có thể giao.
- Mỗi nhiệm vụ mới có giới hạn 3.000 m. BE cộng chiều dài của các đoạn đã chọn, tính mỗi đoạn một lần qua các dải và bỏ qua khoảng trống. Đúng 3.000 m được nhận. Vượt giới hạn trả `422 survey_scope_length_exceeded`. Kiểm cả lúc tạo kế hoạch định kỳ. Cùng mức trần áp dụng khi tạo kế hoạch cơ sở và đột xuất có phạm vi chuẩn vì cơ chế hiện tại cần một nhiệm vụ gốc đủ phạm vi để chốt đợt.
- Nhiệm vụ đã giao tiếp tục nộp một bộ hồ sơ có thể gồm nhiều clip và được duyệt theo đợt. Lượt định kỳ cũ chưa giao hoặc hồ sơ GPS cần bổ sung toàn bộ phạm vi trên 3 km trả phạm vi và ID liên quan khi bị chặn. Mobile giữ luồng nộp hiện tại.

## BE và Web PM

1. BE áp dụng chính sách khi tạo kế hoạch, giao nhiệm vụ từ kế hoạch, giao đột xuất trực tiếp và yêu cầu bổ sung. Đường tạo kế hoạch cũ dùng chung khóa ghi. Khóa SQL theo dự án, tuyến và loại được giữ trong transaction ghi nghiệp vụ và receipt chống trùng. Migration đổi chỉ mục phạm vi sang chỉ mục lọc không duy nhất.
2. Web PM hiện tổng chiều dài khi chọn phạm vi. `409 survey_scope_overlap` có `existingPlanId` hoặc `existingTaskId` và `conflicts[]` chứa đoạn giao nhau. `409 survey_scope_comparison_required` chỉ rõ đợt cần kiểm tra. `422 survey_scope_length_exceeded` có `selectedLengthMeters`, `maxLengthMeters`, `scope` và ID theo ngữ cảnh gồm `planId`, `occurrenceId` hoặc `taskId`. Web tiếp tục dùng các route và quyền đang có.
3. Với kế hoạch cũ `PLANNED` chưa giao, `CompletePlan` trả `409 survey_plan_completion_blocked` và `reasonCode=plan_not_in_progress`. Hoàn thành cần `IN_PROGRESS` và hồ sơ có đánh giá. Web hiện có dời lượt cho kế hoạch và hủy cho nhiệm vụ. Kết thúc một lượt chỉ cập nhật kế hoạch của lượt đó. Cách ngừng lịch cũ để tạo các kế hoạch thay thế cần chủ dự án chốt riêng.

### Tích hợp Web PM

- Dùng `POST /api/v1/projects/{projectId}/survey-plans` và `POST /api/v1/projects/{projectId}/survey-tasks`. Mỗi kế hoạch định kỳ giữ lịch tuần hoặc tháng và tập phân đoạn đã ghim của chính nó. Khi giao, gửi `planId`, `occurrenceId` và đủ phạm vi kế hoạch. Retry cùng thao tác bằng `Idempotency-Key` đã lưu, kể cả khi nhận `503 survey_scope_busy`.
- Hiện tổng mét theo offset của các phân đoạn thực tế. Quyết định nhận yêu cầu dựa vào kết quả BE. Giữ dữ liệu form để PM chọn lại phạm vi khi có `409` hoặc `422`.
- Đọc trực tiếp các trường bổ sung ở cấp ngoài cùng của `ProblemDetails`. Khi BE trả `existingPlanId` hoặc `existingTaskId`, Web hiện mã ngắn và cho PM mở bản ghi. Mỗi phần tử `conflicts` có ID của hai phân đoạn, phiên bản tuyến và khoảng giao theo offset. Dùng lý trình khi có `startStationMeters` và `endStationMeters`.
- Lỗi `422 survey_scope_length_exceeded` có thể đến từ một lượt cũ hoặc yêu cầu bổ sung, kể cả khi người dùng chọn ít đoạn hơn phạm vi nguồn mà nghiệp vụ yêu cầu. Hiện cả chiều dài, giới hạn và tham chiếu kế hoạch, lượt hoặc nhiệm vụ khi có.
- Bộ chọn Web hiện dùng một khoảng liên tục cho mỗi kế hoạch. BE nhận nhiều đoạn qua contract phạm vi hiện hành và đã kiểm tổng chiều dài khi các đoạn rời nhau.

## Kiểm thử local

- Kiểm hai kế hoạch định kỳ liền kề. A đang chờ bổ sung thì lượt sau của A bị chặn. B vẫn giao được lượt của B.
- Kiểm hai yêu cầu tạo chồng lấn đồng thời chỉ ghi một đợt. Kiểm trùng toàn bộ, chồng lấn một phần, tiếp giáp, nhiều đoạn, khác dải cùng đoạn, dữ liệu lịch cũ thiếu phạm vi và tuyến đổi phiên bản. Kiểm retry cùng khóa trả lại kết quả đã lưu.
- Kiểm đúng 3.000 m, 3.001 m, hai đoạn rời và đoạn lặp ở nhiều dải. Kiểm nộp, duyệt, bổ sung và việc chặn nhiệm vụ mới cho lượt định kỳ hoặc hồ sơ GPS cũ trên 3 km.

### Kết quả đã chạy

- Build dự án kiểm thử API thành công. Nhóm unit Survey và Idempotency đạt 58/58.
- Toàn bộ nhóm HTTP `Surveys` đạt 44/44 trên ASP.NET TestServer và SQL Server LocalDB. Nhóm kiểm thử tập trung có thêm các ca idempotency, đạt 21/21. Bộ chạy cô lập dùng schema migration, cookie WebSession và các route thật, với fixture LocalDB thay cho Docker. [Nhóm Surveys](D:/RG-anh-review-survey-results/survey-api-full-local.trx) · [Nhóm tập trung](D:/RG-anh-review-survey-results/survey-api-final.trx)
- Nhóm SQL migration và schema đạt 4/4. Migration cho phép lưu hai kế hoạch liền kề. Rollback bị SQL từ chối khi dữ liệu đã có nhiều kế hoạch cùng khóa duy nhất cũ, và các hàng đang có được giữ lại. [Kết quả migration](D:/RG-anh-review-survey-results/survey-migrations.trx)
- Nhóm contract Swagger đạt 43/43, gồm tài liệu các phản hồi mới và phép đối chiếu trích đoạn nguồn. [Kết quả Swagger](D:/RG-anh-review-survey-results/survey-swagger-final.trx)
- Trên trình duyệt, PM tạo và giao kế hoạch A Km 0–3 và B Km 3–6. PM tiếp tục giao lượt 2 của B trong khi nhiệm vụ của A ở `SUPPLEMENT_REQUIRED`. Trạng thái chờ bổ sung của A và trạng thái hoàn tất lượt 1 của B được chuẩn bị trong cơ sở dữ liệu kiểm thử. Việc tạo kế hoạch và giao việc chạy qua Web PM kết nối BE local thật. [Màn giao lượt B](D:/RG-survey-web-evidence/04-periodic-B-second-assigned.png) · [Trạng thái lưu](D:/RG-anh-review-survey-results/browser-survey-persisted-state.txt)
- Trên Web, chọn 6.000 m làm nút tạo bị khóa. Chọn Mép trái Km 0–3 nhận `409` từ BE vì trùng với Mặt đường của A. Nút trong thông báo mở đúng A. Build Web và script kiểm phạm vi đạt. Script UI đọc cũ dừng ở mock thiếu `mapConcurrent`, một import đã có trên Web `main`. [Giới hạn chiều dài](D:/RG-survey-web-evidence/05-scope-over-limit.png) · [Kế hoạch xung đột](D:/RG-survey-web-evidence/07-overlap-open-conflicting-plan.png)
- Rà soát lần 1 đối chiếu phạm vi và đường ghi cũ/mới, khóa ghi và migration. Rà soát lần 2 đối chiếu quy tắc từng lượt, đường bổ sung và payload lỗi Web. Review độc lập phát hiện các đường bypass và trường hợp kế hoạch quá dài không thể giao đủ. Các ca hồi quy liên quan đã được chạy cùng bộ HTTP.

## Cập nhật server

Người dùng đã duyệt cập nhật Ubuntu. Updater dừng BE cũ và kiểm backup trên HDD trước khi đổi chỉ mục. Bản cũ phụ thuộc vào ràng buộc duy nhất ở SQL. Vì vậy, bước rollback dừng BE mới rồi chạy `deploy/server/rollback-survey-active-scope.sql` cho đúng khoảng schema của gói này. SQL khôi phục chỉ mục và migration history trong một transaction. Khi đã có nhiều kế hoạch cùng khóa cũ, SQL hủy transaction và giữ dữ liệu. Trường hợp đó cần duy trì bản mới và sửa tiến thay vì chạy lại bản BE cũ. Fixture LocalDB đã chạy trực tiếp cùng file SQL để kiểm cả hai kết quả.

Kiểm health, SHA, migration và chỉ mục thực tế trên Ubuntu. Hai kế hoạch liền kề và phép thử tạo chồng lấn đã có bằng chứng trên môi trường local cô lập.
