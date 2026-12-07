# Bàn giao Web · Kiểm GPS và validation nghiệp vụ

Gói này bổ sung trạng thái GPS trước AI và lỗi theo từng thao tác. Trạng thái kiểm thử và phát hành được ghi tại [nhật ký Knowledge Space](../../docs/RoadGuard-Backend-Official/CHANGELOG.md).

## PM · Rà soát GPS và yêu cầu bay bổ sung

1. Đọc `GET /api/v1/survey-tasks/{taskId}` để biết nhiệm vụ và version. Đọc `GET /api/v1/survey-tasks/{taskId}/datasets` để tìm dataset của lần nộp. Dùng `GET /api/v1/datasets/{datasetId}` để cập nhật `videoGpsChecks` bằng WebSession. API chi tiết có `Cache-Control: no-store`, `ETag` vẫn biểu diễn version nghiệp vụ của dataset.
2. Ghép `videoGpsChecks[].videoFileId` với tệp nguồn tương ứng. Một dataset có thể có cả clip đạt và clip cần bay bổ sung. Clip đạt có thể có lượt AI riêng. Khi nộp, `POST /api/v1/survey-tasks/{taskId}/datasets` tiếp tục trả `201` nếu upload và manifest hợp lệ. Kết quả kiểm GPS đến sau.

| `status` | `reasonCode` | Hiển thị và thao tác |
| --- | --- | --- |
| `PENDING` | `null` | Đang kiểm tra GPS. Đọc lại khi màn còn mở. |
| `PASSED` | `null` | GPS đạt. Đọc tiến trình AI theo API xử lý hiện hành. |
| `SUPPLEMENT_REQUIRED` | `NO_SUBTITLE_STREAM`, `INVALID_TELEMETRY` hoặc `GPS_COVERAGE_GAP` | Cần bay bổ sung. Mở thao tác trên nhiệm vụ vừa nộp clip lỗi. |
| `SYSTEM_RETRY` | `SRT_CHECK_RETRY` | Đang thử kiểm GPS lại. |
| `SYSTEM_ERROR` | `SRT_CHECK_FAILED` | Lỗi kiểm GPS trên hệ thống. Hiện mã tham chiếu của request để BE tra cứu. |

`videoGpsChecks: []` là dữ liệu chưa có bản ghi kiểm GPS. Khi nguồn đạt, đọc job qua `GET /api/v1/processing-jobs/{jobId}`. `POST /api/v1/processing-jobs/{jobId}/retry` có thể trả `202` cùng `gpsRecheckDatasetId`, `gpsRecheckVideoFileId` và `Location` khi cần kiểm lại video nguồn. Theo dõi clip đó trên GET dataset.

Để tạo lượt bay bổ sung, gọi `POST /api/v1/survey-tasks/{taskId}/supplements` bằng WebSession và header CSRF hiện hành. Gửi `If-Match` từ chính nhiệm vụ vừa nộp lỗi và `Idempotency-Key`. Body gồm `operatorId`, `reason` và `scope[]` có `routeVersionId`, `segmentSetId`, `segmentIds` và `targetBand` đúng phạm vi lượt nộp. `dueAt` là tùy chọn nếu hạn cũ còn hiệu lực. Nếu BE trả `422 survey_supplement_due_at_required`, nhập hạn mới trong cửa sổ khảo sát được phép.

Đọc `supplementTaskId` hoặc `Location` trong response `201` để mở nhiệm vụ mới. Khi retry cùng yêu cầu, gửi lại khóa và nội dung cũ. Khi gặp `412`, đọc lại nhiệm vụ và version. Khi gặp `409 survey_invalid_state_transition`, làm mới dữ liệu để kiểm tra lượt bổ sung đã được tạo hoặc trạng thái đã đổi. Nếu lượt A cần bổ sung, tạo lượt B từ A. Nếu B vẫn thiếu GPS, tạo lượt C từ B. Khi C đạt, PM duyệt dataset của C và tiếp tục luồng hoàn tất.

| API | Dùng khi |
| --- | --- |
| `POST /api/v1/datasets/{datasetId}/assessments` | Duyệt dataset. `409 survey_gps_not_ready` hoặc `survey_gps_supplement_required` dẫn về chi tiết GPS. |
| `POST /api/v1/projects/{projectId}/baseline-selections` | Chọn baseline từ dataset đã đạt và đủ điều kiện nghiệp vụ. Dùng cùng hai mã lỗi GPS. |
| `POST /api/v1/survey-tasks/{taskId}/complete` | Hoàn tất nhiệm vụ. Đọc `code` khi còn thiếu bằng chứng GPS. |
| `POST /api/v1/survey-plans/{planId}/complete` | Hoàn tất kế hoạch. Nếu `409 survey_plan_completion_blocked`, đọc thêm `reasonCode`. |

Operator tiếp tục nhận nhiệm vụ qua `GET /api/v1/me/survey-tasks` và thông báo `survey.task.supplement_requested.v1`, rồi upload và nộp video DJI gốc bằng màn hình cũ. Các API này dùng contract Mobile hiện hành. Trạng thái kiểm APK thực tế có trong nhật ký phát hành.

## PM · Hiển thị GPS tham chiếu của ảnh AI

1. Dùng `GET /api/v1/projects/{projectId}/ai-videos?datasetId={datasetId}` để lấy `workId` và `jobId` của clip.
2. Dùng `GET /api/v1/projects/{projectId}/ai-jobs/{jobId}/detections` để tải danh sách. Khi mở ảnh, đọc `GET /api/v1/projects/{projectId}/ai-candidates/{detectionId}` để lấy `timestampMs` và `frameFileId`. Tải ảnh theo `GET /api/v1/files/{frameFileId}/content` bằng WebSession.
3. Đọc `GET /api/v1/projects/{projectId}/ai-videos/{workId}/telemetry` bằng WebSession và tìm khoảng có `startMs <= timestampMs < endMs`. Nếu `intervals` rỗng hoặc không có khoảng khớp, hiện **Chưa có GPS**. Với `positionMeaning=DRONE_REFERENCE_NOT_GROUND_LOCATION`, gắn nhãn **Vị trí drone lúc ghi hình**. FE dùng vị trí khiếm khuyết từ contract riêng cho điều hướng Crew.

## PM · Duyệt phát hiện Crew và giao nhiệm vụ

| Thao tác | API | Lỗi và vị trí hiển thị |
| --- | --- | --- |
| Tạo mới khiếm khuyết từ phát hiện Crew | `POST /api/v1/projects/{projectId}/field-observations/{observationId}/decisions`, `decision=KEEP_NEW` | `409 field_observation_before_photo_required`. Hiện ở nút **Tạo khiếm khuyết**. Giữ **Yêu cầu bổ sung** để Crew nộp ảnh `BEFORE` đã `VERIFIED` trong lần nộp mới. |
| Giao đo đạc mới | `POST /api/v1/projects/{projectId}/field-inspection-tasks` | `422 due_at_must_be_future` ở `dueAt`. |
| Giao sửa Normal hoặc Fast Track | `POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/assign` | `422 due_at_must_be_future` ở `task.dueAt`. |

Giữ form khi hạn bị từ chối. Hiển thị giờ Việt Nam và gửi timestamp có offset. BE so với thời điểm nhận request. Lưu `correlationId` khi báo lỗi tích hợp.

## Supervisor · Tạo dự án và lịch khảo sát bảo hành

`POST /api/v1/projects` yêu cầu trường `warrantyEndDate` theo payload hiện hành hoặc `endDate` theo payload cũ. Thiếu ngày trả `400` kèm tên trường. Ngày hết bảo hành trước ngày bàn giao trả `422 warranty_dates_invalid`. Nếu khoảng ngày dự án bị đảo, API trả `422 project_dates_invalid` với `field=endDate`. Dùng `field` để hiển thị lỗi tại đúng ô nhập. Lịch tuần và tháng dùng cửa sổ bảo hành của dự án. Khi tạo hoặc dời lượt ra ngoài cửa sổ, hiển thị lỗi lịch từ API hiện hành.
