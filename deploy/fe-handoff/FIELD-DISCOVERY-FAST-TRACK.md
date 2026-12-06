# FE — Crew ghi nhận lỗi phát sinh

Phạm vi là lỗi Crew nhìn thấy khi đang đo đạc hoặc sửa chữa. Crew mở ghi nhận từ nhiệm vụ đang thực hiện. BE lưu ảnh và nội dung rồi trả hướng xử lý. PM xem hồ sơ cần đối chiếu và có thể cấp trước quyền Fast Track theo chuyến.

## Gọi API

Các đường dẫn trong bảng dùng tiền tố `/api/v1/projects/{projectId}`. Web gửi cookie phiên cùng `X-CSRF-TOKEN` trên POST. Mobile dùng bearer token. Mọi POST trong bảng cần `Idempotency-Key`. Khi bảng yêu cầu `If-Match`, dùng nguyên ETag có dấu ngoặc kép hoặc đặt dấu ngoặc kép quanh `version` lấy từ đúng đối tượng trả về.

| Vai trò | API | Dùng để |
| --- | --- | --- |
| PM | `POST /field-inspection-tasks/{taskId}/observation-grants` | Cấp quyền. Gửi `assignmentId`, `policyRevisionId`, `segmentId`, `scope`, `repairPlan`, `startsAt`, `endsAt`. HTTP 201. |
| PM, Crew | `GET /field-inspection-tasks/{taskId}/observation-grants` | Đọc quyền đã cấp. Crew xem quyền của assignment hiện hành của mình. Dùng `checklistVersion`, `measurements` và `stopConditions` để dựng form. Quyền có thể nằm ngoài thời hạn hoặc đã có `revokedAt`. |
| PM | `POST /field-inspection-tasks/{taskId}/observation-grants/{grantId}/revoke` | Thu hồi. Gửi `reason` và `If-Match` của grant. HTTP 200. |
| Crew | `POST /field-inspection-tasks/{taskId}/observations` | Khởi tạo nháp. Gửi UUID `clientObservationId`, lưu `id` và `version` từ HTTP 201. |
| Crew | `POST /field-observations/{observationId}/submissions` | Nộp hồ sơ hoặc bổ sung hồ sơ. Gửi `If-Match` của ghi nhận. HTTP 201 chứa trạng thái và kết quả. |
| PM, Crew | `GET /field-observations?state=PENDING_PM&limit=50&afterId={id}` | Đọc danh sách. Dùng `nextAfterId` cho trang kế tiếp. Bỏ các bộ lọc khi muốn xem tất cả hồ sơ trong quyền. |
| PM, Crew | `GET /field-observations/{observationId}` | Đọc trạng thái mới nhất, lịch sử `history`, phiên bản, `reasonCodes`, `defectId` và `repair` nếu có. |
| PM | `POST /field-observations/{observationId}/decisions` | Quyết định hồ sơ đang chờ. Gửi `originId`, `decision`, `reason` và `If-Match` của ghi nhận. Gửi `defectId` cho `LINK_EXISTING`. HTTP 201. |
| PM | `GET /defects/{defectId}/sources` | Đọc nguồn `FIELD_OBSERVATION` đã liên kết và minh chứng theo khiếm khuyết. |

## Ảnh và nội dung nộp

1. Crew tạo nháp rồi gọi `POST /api/v1/uploads` với `purpose: "FIELD_OBSERVATION_BEFORE"`, `targetId` là ID ghi nhận, `projectId`, `fileName`, `mediaType`, `sizeBytes` và `checksumSha256`. Nhận JPEG hoặc PNG tối đa 20 MiB. Dùng luồng multipart hiện có để lấy URL, PUT, complete và đợi `VERIFIED`.
2. Gửi `originId` riêng cho mỗi lần nộp cùng `description`, `defectTypeCode`, `severity` và `observedAt`. `severity` dùng giá trị số 1 (nhẹ), 2 (trung bình), 3 (cao) hoặc 4 (nghiêm trọng). Trong `evidence[]`, dùng `fileId` và `checksumSha256` của ảnh VERIFIED. `longitude`, `latitude` và `capturedAt` là dữ liệu chụp nếu có. PM tải ảnh đã nộp bằng `GET /api/v1/files/{fileId}/content` trong phiên có quyền.
3. Nếu muốn BE xét Fast Track, gửi thêm `grantId`, `scope`, `locationProof`, `checklistVersion`, `measurements[]` và `stopConditions`. `scope` dùng `physicalRoadId`, `routeVersionId`, `segmentSetId`, `layoutRevisionId`, `slabId`, `fromMeters`, `toMeters`, `offsetFromMeters`, `offsetToMeters`. Các giới hạn đo dùng mét. `locationProof` cho Fast Track dùng `kind: "POSITION_CHECKLIST"`, `checklist: "SEGMENT_MARKINGS_CONFIRMED"`, `observedRouteVersionId`, `observedSegmentId`, `observedChainageMeters` và các trường GPS/slab để null. BE đối chiếu cách định vị theo mốc đoạn tuyến. Hồ sơ scope theo tấm bê tông hoặc chỉ có GPS ảnh chuyển PM.
4. Mỗi số đo có `sampleId`, `type` theo mã điều kiện policy, `dimension`, `unit`, `instrument`, `method` và `state`. Gửi `value` cho `KNOWN`, hoặc `unknownReason` và `value: null` cho `UNKNOWN`. `stopConditions` là object theo mã trả về trên grant. Gửi `true` nếu có điều kiện dừng, `false` nếu đã kiểm và không thấy, `null` khi chưa xác minh.

Giữ `originId` và payload khi retry cùng lần nộp. Có thể nhận lại kết quả ban đầu qua `Idempotency-Replayed: true`. Tải GET để lấy tình trạng mới nhất. Khi bổ sung theo yêu cầu PM, lấy version mới và tạo `originId` mới. Khi offline, Mobile lưu nháp và ảnh trong máy rồi đồng bộ lúc có mạng.

## Hiển thị kết quả

- `PENDING_PM` là đã nộp thành công và đang chờ PM. Dùng `reasonCodes` để giải thích. Thường gặp `FIELD_GRANT_REQUIRED`, `FIELD_GRANT_NOT_ACTIVE`, `FIELD_GRANT_SCOPE_MISMATCH`, `FIELD_LOCATION_UNVERIFIED`, `FIELD_COVERAGE_UNVERIFIED`, `FIELD_BEFORE_EVIDENCE_REQUIRED`, `FIELD_SCOPE_CONFLICT`, `FIELD_CHECKLIST_VERSION_MISMATCH`, `STOP_CONDITION_OBSERVATION_UNKNOWN` và `POLICY_*`. PM nhận thông báo **Lỗi phát sinh cần xem xét** với nguồn `FieldObservation`. Dùng ID nguồn để mở chi tiết.
- `SUPPLEMENT_REQUIRED` cho phép Crew gửi một bản nộp bổ sung. `KEEP_NEW` và `LINK_EXISTING` trả `defectId`. PM tiếp tục xử lý trên Defect. `REJECT` giữ hồ sơ cùng lý do.
- `FAST_TRACK_READY` trả `repair.packageId`, `repair.itemId`, `repair.taskId`, `repair.assignmentId` và `repair.version`. GET nhiệm vụ con trả `fieldDiscoveryId` để mở lại hồ sơ nguồn. Nếu hạng mục đã hủy và binding không còn hiệu lực, GET hồ sơ giữ lịch sử và trả `repair: null`. Mở **nhiệm vụ con**. Crew gọi `POST /field-inspection-tasks/{taskId}/accept`, rồi `POST /field-inspection-tasks/{taskId}/start`. Sau đó dùng nhóm route `/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}` để gửi `POST /assessment` và `POST /execution-start`. Bước assessment có thể dẫn lại ảnh BEFORE đã nộp bằng đúng file ID và checksum. Crew chỉ nhận quyền thi công khi `execution-start` thành công.
- Kết thúc theo luồng Fast Track hiện có. Gọi `POST /execution-finish`, tải ảnh AFTER theo nhiệm vụ con, nộp `POST /field-inspection-tasks/{taskId}/submissions` với chứng cứ sửa, rồi tạo `POST /attempts`. PM đánh giá qua `POST /attempts/reviews` và xác nhận qua `POST /repair-packages/{packageId}/items/{itemId}/final-confirmation`.
- Khi bắt đầu, BE kiểm lại quyền chuyến, Crew, coverage và vị trí. Nếu nhận `409 field_observation_grant_not_active`, `field_observation_parent_assignment_changed`, `field_observation_location_changed` hoặc `field_observation_online_start_required`, hiển thị lý do và trạng thái cần xử lý. Chỉ mở thao tác bắt đầu sửa khi có kết nối và phản hồi thành công.
- `428 precondition_required` báo thiếu header. `409 concurrency_conflict` cần GET lại đúng tài nguyên. `409 origin_content_conflict` báo payload khác được gửi bằng origin đã dùng. `409 evidence_scope_mismatch` yêu cầu kiểm ảnh đúng hồ sơ và checksum. Đọc `code` và `correlationId` trong ProblemDetails khi cần báo BE.

[Spec và checklist kiểm thử](../../planning/development/FIELD-DISCOVERY-FAST-TRACK-20261207.md)
