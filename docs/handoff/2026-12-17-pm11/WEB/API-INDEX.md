# PM11 · Bàn giao Web PM

Phần bổ sung cho Web Đợt 06. Giữ operationId và màn hình hiện có. OpenAPI trong thư mục này mô tả các thao tác bị ảnh hưởng. Ví dụ là dữ liệu mock. Trạng thái kiểm thử và triển khai xem ở tài liệu bàn giao PM11 cấp trên.

| OperationId | Thao tác | Phạm vi PM11 |
|---|---|---|
| W14 | GET /api/v1/projects/{projectId}/defects/worklist?routeId=… | Thêm `canAssignMeasurement` và `measurementBlockReason` trên từng dòng. Giữ lịch sử, lọc, phân trang và ETag. |
| W19 | POST /api/v1/projects/{projectId}/crew-tasks | Lập nháp `MEASURE` cho một tuyến với các `defectIds` PM xác nhận. BE lưu dấu đối chiếu theo ID. HTTP 201 trả DRAFT và ETag. |
| W18 | GET /api/v1/projects/{projectId}/crew-tasks/{taskId} | Đọc nháp, phân công, `pendingCount`, lịch sử chuyến và `incidents[]` cho PM. |
| W20 | POST /api/v1/projects/{projectId}/crew-tasks/{taskId}/assign | Gửi `crewId`, `expectedRevisionId`, If-Match lấy từ W18 và Idempotency-Key. HTTP 200 với OFFERED xác nhận giao thành công. |
| W22 | GET /api/v1/projects/{projectId}/results?taskId=… | Duyệt kết quả nghiệp vụ đã đồng bộ. Sự cố chưa có resultId nằm trên W18. |
| W23 | POST /api/v1/projects/{projectId}/results/{resultId}/review | Giữ W23 cho kết quả thường. `VERIFY_AGAIN` dùng `sourceResultId` và `pointId` để lập FIELD khi tuyến sẵn sàng. |
| W18IncidentRequestVerification | POST /api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents/{incidentId}/request-verification | PM gửi `reason` khi `actions` có `REQUEST_VERIFICATION`. BE tạo lượt xác minh mới trong cùng phân công. |
| W18IncidentConclude | POST /api/v1/projects/{projectId}/crew-tasks/{taskId}/incidents/{incidentId}/conclude | PM gửi `decision`, `reason` và `severity` khi cần cho lỗi mới chuyển NORMAL. Chỉ hiện khi `actions` có `CONCLUDE`. |
| M06 | GET /api/v1/projects/{projectId}/crew-tasks/{taskId}/evidence/{fileId} | PM lấy `contentUrl` theo `conditionEvidence[].fileId` hoặc bằng chứng xác minh trong lịch sử. |
| CrewTaskEvidenceContent | GET /api/v1/projects/{projectId}/crew-tasks/{taskId}/evidence/{fileId}/content | PM dùng nguyên `contentUrl` của M06 cùng cookie phiên Web. |

## Giao đo và giữ lựa chọn

Chọn tuyến và tải W14. Chỉ bật dòng có `canAssignMeasurement=true`. Trên BE cũ thiếu cờ, chỉ gợi ý dòng VERIFIED có tọa độ hợp lệ rồi để BE xác thực. Cột lý do dùng `measurementBlockReason`. Trạng thái đoạn, chính sách W02, tuyến bận và nhân sự W40 xuất hiện ở đúng nhóm thao tác. Dùng `defectId` để giữ lựa chọn khi đổi trang hoặc lọc. Lỗi đang chờ PM duyệt có lý do `measurement_pending_review`.

W19 dùng `kind=MEASURE`, `routeId`, `defectIds`, `verificationTargets=[]` và `endsAt`. Năm lỗi VERIFIED trên hai đoạn có thể vào một nháp nếu cùng tuyến và còn đủ điều kiện. Tạo xong nháp, đọc W18 rồi xác nhận người nhận và chính sách trước W20.

Khi có `issues[]`, dùng `section`, `field` và `defectId` để mở đúng điều khiển. Ví dụ D02 đã xử lý và D04 đổi điểm giữa W19 và W20 trả 409 `task_scope_changed`. Đánh dấu hai dòng trên bản đồ và danh sách, kể cả khi dòng đang bị lọc ẩn. Giữ lựa chọn còn lại. Đọc lại W14 và W18. PM xác nhận lại phạm vi rồi lập W19 mới khi dữ liệu lỗi, hình học hoặc thời hạn của nháp cần đổi. Dùng W20 lại với nháp cũ sau khi PM xác nhận Crew hoặc phiên bản chính sách cập nhật.

| Nhóm và điều khiển | Phản hồi và thao tác tiếp theo |
|---|---|
| `defects.defectIds` | `empty`, `duplicate`, `out_of_scope`, `not_verified`, `defect_resolved`, `defect_closed`, `unavailable`, `section_changed`, `section_expired`, `measurement_pending_review`. Dùng ID để đánh dấu dòng và đọc lại dữ liệu của dự án. |
| `defects.point`, `defects.code`, `defects.severity`, `defects.photoFileIds` | `invalid_point`, `point_changed`, `type_not_measurable`, `type_changed`, `severity_changed`, `evidence_changed`. Hiện dữ liệu mới cho PM đối chiếu trước khi lập lại nháp. |
| `route.routeId`, `route.geometryVersion` | `route_unavailable`, `warranty_expired`, `geometry_changed`, `route_busy`. Đọc W39. Khi bận, dùng `heldByTaskId` để mở W18 nếu có quyền. |
| `policy.expectedRevisionId` | `policy_incomplete`, `stale_policy`, `required`. Mở W02 và chờ PM xác nhận phiên bản. |
| `crew.crewId`, `schedule.endsAt`, `task.taskId` | `crew_ineligible`, `deadline_elapsed`, `not_draft`, `snapshot_outdated`. Đọc W40 hoặc W18 và giữ dữ liệu đang nhập. Nháp cũ thiếu dấu cần lập lại. |

Lỗi 412 yêu cầu đọc lại phiên bản. Khi thiếu `issues[]`, xử lý theo `code` và hiện `correlationId` nếu cần đối soát. Khi mất phản hồi, phát lại đúng thân yêu cầu, If-Match và Idempotency-Key của lần gửi. Dùng khóa mới sau khi sửa ý định. Mỗi lần làm mới cần một thao tác xác nhận của PM trước khi giao.

## Sự cố sau Fast Track

Luồng áp dụng khi M07 từ chối bộ ảnh trước của hồ sơ `FAST_TRACK` với `recoveryAction=CHECK_BEFORE_SOURCE` và Crew báo sự cố đủ điều kiện. Trên W18 hiển thị thẻ cho PM theo `incidentId` và gắn về dòng qua `defectId`, `localDefectId` hoặc `verificationTargetId`. Thẻ có thể xuất hiện trước khi có resultId. Hiện `reason`, `rejectionCode`, `beforeLockProven`, `point`, `conditionEvidence` và lịch sử lượt xác minh. Supervisor chỉ thấy số lượng chờ trong phần tiến độ. Dùng chính `actions[]` do BE cấp. Nếu W18 từ phiên bản cũ thiếu `incidents[]`, giữ chức năng xem, giao và duyệt đang chạy theo Đợt 06.

| Trạng thái | Xử lý Web |
|---|---|
| OPEN | Hiện bằng chứng còn kiểm được và vị trí nếu có. Khi có `REQUEST_VERIFICATION`, PM ghi lý do để yêu cầu chính Crew xác minh. |
| VERIFY_REQUIRED | Hiện đang chờ Crew nộp bộ ảnh hiện trạng của lượt `verificationAttemptId`. |
| REVIEW_REQUIRED | Mở riêng 3–5 ảnh hiện trạng qua M06. PM có thể yêu cầu lượt mới hoặc kết luận nếu BE cấp thao tác. |
| CONCLUDED | Hiện quyết định `CONDITION_REPAIRED` hoặc `NEEDS_NORMAL`, lý do và lịch sử. Đọc lại tiến độ W18. Với `NEEDS_NORMAL`, dùng cùng mã lỗi trong quy trình NORMAL khi tuyến rảnh. |
| RECOVERED | Hiện hồ sơ gốc đã đồng bộ thành công. Mở kết quả thông thường trên W22 khi có. |

Hai lệnh sự cố dùng Web cookie, CSRF và Idempotency-Key. If-Match lấy từ `incidents[].version` và đặt trong dấu ngoặc kép. Nếu 409 hoặc 412, đọc lại thẻ qua W18. Lưu ETag mới sau HTTP 200. Trong vòng đang mở, các thao tác khắc phục diễn ra ở chính nhiệm vụ hiện tại. W22/W23 tiếp tục cho các dòng thường. Trình bày kết luận hiện trạng độc lập với phê duyệt khối lượng, ảnh trước thi công và công bố Reporter. Khi kết luận thiếu căn cứ, dùng Yêu cầu xác minh lại nếu được cấp hoặc giữ hồ sơ mở.

## Mẫu QA Web

- D01–D05 cùng tuyến. Sau W19 đổi D02 sang Resolved, dịch D04. W20 trả hai issues ở hai dòng, W18 vẫn DRAFT với ETag cũ. PM thấy thông báo `Chưa giao nhiệm vụ. D02 đã được xử lý. Vị trí D04 đã thay đổi.`
- Đổi riêng chính sách, Crew, thời hạn, tuyến, phiên bản nháp và thử hai lần giao cùng tuyến. Kiểm focus đúng nhóm, một nhiệm vụ giữ tuyến và `heldByTaskId` đúng quyền. Thử lại một phản hồi giao bị mất bằng cùng khóa.
- D03 có bộ trước mất vĩnh viễn và M07 trả `CHECK_BEFORE_SOURCE` cho hồ sơ FAST_TRACK. Trên W18 lần lượt kiểm OPEN, VERIFY_REQUIRED, REVIEW_REQUIRED, CONCLUDED hoặc RECOVERED. Mở từng tệp bằng PM cookie, thay phiên bản để thử 412, và kiểm quyền Supervisor/Reporter. Thử lại lượt xác minh, kết luận khi thiếu chứng cứ và kiểm các dòng W22/W23 hợp lệ vẫn xử lý được.
