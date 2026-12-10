# Bàn giao Mobile và Web — Fast Track offline P1

Áp dụng cho nhiệm vụ sửa Fast Track PM đã giao tại vị trí xác định. Mobile dùng lại Signed Offline, SQLite, journal, queue ảnh và recovery. Web dùng lại giao việc và nghiệm thu của PM. Phạm vi P1 loại trừ NORMAL, FIELD và Field Discovery. Bản này dành cho tích hợp BE trên nhánh `anh-review` và kiểm thử local. Trạng thái Ubuntu cần được xác nhận ở đợt phát hành riêng.

## 1. Mobile chuẩn bị khi Crew có mạng

1. Dùng đăng ký thiết bị hiện hành. Gọi `POST /api/v1/projects/{projectId}/offline/snapshots` với Bearer và `Idempotency-Key`.

   ```json
   {
     "deviceRegistrationId": "<registration-id>",
     "taskId": "<field-task-id>",
     "prepareFastTrackOffline": true
   }
   ```

2. Lưu snapshot, đoạn/vị trí và policy xuống SQLite trước khi hiện **Sẵn sàng làm offline**. Quyền nằm tại `snapshot.fastTrackOfflineAuthority` với `authorityId`, `snapshotId`, `projectId`, `itemId`, `taskId`, `bindingId`, `assignmentId`, `crewId`, `deviceRegistrationId`, `locationVersion`, `policyRevisionId`, `policyContentHash`, `checklistVersion`, `coverageMappingId`, `coverageSourceHash`, `issuedAt`, `executionExpiresAt`, `syncDueAt`.
3. Gọi `POST /api/v1/projects/{projectId}/offline/time-anchors` theo [contract Time Anchor](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ea3b0d50e4e81a461c9b7680afb375d0ad3f424e/deploy/fe-handoff/OFFLINE-SERVER-TIME-ANCHORS.md). Lưu monotonic time lúc gửi và nhận, phiên boot, anchor ID và version. Cần cùng anchor và cùng phiên monotonic liên tục cho START/FINISH. Khi thiết bị thay đổi hoặc mất dữ liệu liên tục của đồng hồ, giữ nhật ký và báo Crew rằng hồ sơ cần xử lý khi có mạng.
4. `executionExpiresAt` là mốc sớm nhất giữa giờ cấp + 24 giờ, `dueAt` và các hạn quyền nguồn/coverage đang áp dụng. START và FINISH phải ở trước mốc này. Cùng key replay có thể trả 200. Key mới có thể trả 201 với cùng snapshot và hạn gốc. Giờ còn hiệu lực hiển thị từ dữ liệu server. Khi đồng bộ và nghiệm thu, BE kiểm lại lần giao, policy, vị trí và coverage. Phạm vi hết hạn tự nhiên chỉ đóng cửa sổ thi công. Hồ sơ đã thi công đúng hạn vẫn có thể đồng bộ trong thời hạn tiếp nhận. BE chặn áp dụng nếu phạm vi bị thay thế, nguồn mất hiệu lực nghiệp vụ hoặc quyền/phạm vi giao việc thay đổi. Nếu tài khoản hoặc thiết bị bị thu hồi, gửi có thể trả 403. Mobile giữ hồ sơ gốc để đối soát.

### Đo và kiểm tại vị trí

- Đọc `snapshot.repair.policy.measurements[]` để hiện `code`, `unit`, `minimum`, `maximum`. Mỗi mã số đo dùng đúng mã FIELD và đơn vị do policy cung cấp. Gửi một giá trị đã biết cho mỗi mã, trong khoảng gồm cả hai biên. Ví dụ kiểm thử `DepressionDepth` từ 0 đến 3 mm. Giá trị thực tế lấy theo policy của nhiệm vụ.
- Hiện đủ `stopConditions[]`. Crew xác nhận rõ `false` cho từng điều kiện dừng để tiếp tục. Giá trị `true` hoặc chưa xác định thì dừng thi công và giữ kết quả đo.
- Dùng bằng chứng vị trí theo checklist và `snapshot.location`. Với `POSITION_CHECKLIST`, dùng lựa chọn phù hợp nhiệm vụ như `SLAB_MARKINGS_CONFIRMED`, `SEGMENT_MARKINGS_CONFIRMED` hoặc `ROUTE_CHAINAGE_MARKINGS_CONFIRMED` và gửi ID/vị trí quan sát tương ứng.
- Chụp ít nhất một ảnh BEFORE trước START và ít nhất một ảnh AFTER từ FINISH trở đi. Khi checklist, vị trí hoặc số đo chưa đạt, Crew dừng trước START, giữ bản nháp và dùng luồng đánh giá hoặc báo vướng mắc hiện hành khi có mạng. Batch P1 yêu cầu chuỗi thi công đầy đủ.

## 2. Một batch đã ký cho toàn bộ hồ sơ

Gọi `POST /api/v1/projects/{projectId}/offline/sync` theo [contract Signed Offline và upload](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ea3b0d50e4e81a461c9b7680afb375d0ad3f424e/deploy/fe-handoff/OFFLINE-ADMISSION-UPLOAD-RESUME.md). Giữ một `batchId`, một snapshot P1 và một thiết bị nguồn. `effectId` của từng operation mới bằng `originId`. Gắn đúng task, assignment, Crew, device, task version và core hash đã ký.

| Thứ tự | Operation | Dữ liệu và ràng buộc |
|---|---|---|
| 1 | `FIELD_ACCEPT` | Đưa vào batch nếu Crew chưa nhận nhiệm vụ trước lúc mất mạng. |
| 2 | `FIELD_START` | Đưa vào nếu chưa có first start. Nếu batch có ACCEPT thì START phụ thuộc origin ACCEPT. |
| 3 | `REPAIR_ASSESSMENT` | `repair.action=assessment`. Gửi first-start ID, `measurements`, `locationProof`, `stopConditions`, ảnh BEFORE. Nếu FIELD_START cùng batch thì phụ thuộc origin FIELD_START. |
| 4 | `REPAIR_EXECUTION_START` | `repair.action=execution-start`. Gửi cùng first-start ID, `assessmentId`, `claimedAt`. Phụ thuộc ASSESSMENT. Gửi `schemaVersion=2` và `timeObservation`. |
| 5 | `REPAIR_EXECUTION_FINISH` | `repair.action=execution-finish`. Gửi `executionStartId`, `claimedAt`. Phụ thuộc START. Gửi `schemaVersion=2` và `timeObservation`. |
| 6 | `FIELD_SUBMISSION` | `captureType=REPAIR_CLAIM`, `repaired=true`, cùng first-start ID, ảnh AFTER, `parentSubmissionId=null`. Điền `measurements` và `locationProof` từ lần đo đã lưu trong assessment. Phụ thuộc FINISH. |

BE tiếp nhận đầy đủ chuỗi này khi kết nối trở lại. Mobile có thể hoàn tất các bước tại hiện trường mà không gọi API eligibility/API-146 giữa chừng.

Khai báo ảnh trong operation tương ứng với `captureOriginId`, `fileId:null`, `purpose`, `checksumSha256`, `mediaType` (`image/jpeg` hoặc `image/png`), `sizeBytes`, `capturedAt` và `attemptChecklist` (`POST_REPAIR_CAPTURE` cho AFTER). Tọa độ ảnh dùng contract cũ khi có. Mobile lưu ảnh gốc và hash trước khi ký.

## 3. Có mạng trở lại

1. Gửi nguyên batch đã lưu. HTTP 200 trả trạng thái theo từng item. Khi chờ ảnh, BE giữ các admission và trả `PENDING_DEPENDENCY`. `fastTrackOfflineIntake` trong kết quả sync và `GET /offline/batches/{batchId}` có `authorityId`, `admittedAt`, `syncDueAt`, `evidenceDueAt`.
2. Upload BEFORE theo admission của ASSESSMENT. Upload AFTER theo admission của FIELD_SUBMISSION. Dùng `POST /api/v1/offline/uploads` rồi part URLs → PUT → complete → VERIFIED. Nếu mất mạng, dùng queue/recovery cũ để tiếp tục cùng file/capture. Hạn tiếp nhận batch chính thức là trước `syncDueAt` (hạn thi công + 72 giờ). Gửi complete cho mọi ảnh trước `evidenceDueAt` (lần tiếp nhận + 24 giờ). Xác minh trên server có thể hoàn tất sau thời điểm này.
3. Gửi lại batch gốc sau khi ảnh VERIFIED. Giữ nguyên payload, ID và chữ ký. Soát các `durableAcknowledgment`. START/FINISH đã commit vẫn có thời gian `UNCERTAIN`, `verifiedFinishedAt=null`, `verifiedSyncDueAt=null`. Time Anchor chỉ cung cấp ước lượng theo monotonic.
4. Queue Mobile tự gọi API-157 `POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts` sau khi FINISH và FIELD_SUBMISSION đã có durable acknowledgment. Crew dùng `GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` để lấy `repairContext.packageId`, `repairContext.itemId` và `repairContext.itemVersion`. Gửi `Idempotency-Key` và `If-Match: "<itemVersion>"`. Body gồm `fieldSubmissionId` lấy từ `effectId` của FIELD_SUBMISSION, `expectedContentHash` lấy từ `outcome.contentHash` của cùng operation và `executionFinishId` lấy từ `effectId` của FINISH. Lưu key/body/version cho retry. Nếu mất response, gọi lại với cùng key. Khi API-157 thành công, item `SUBMITTED` tương ứng **Chờ PM duyệt**. Mobile giữ bước API-157 trong queue cho tới khi có xác nhận.

## 4. PM xem và duyệt chính thức

Dùng màn nghiệm thu hiện hành. Gọi `GET /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` và đọc `executionTime.fastTrack.timeReconciliation.status=OFFLINE_AUTHORITY_BATCH_ADMITTED`, `executionTime.fastTrack.offlineAuthority` và `executionTime.fastTrack.reconciledReview.eligible`. Dùng `reconciledReview.eligible` để hiển thị khả năng nghiệm thu P1. Trạng thái sẵn sàng của hồ sơ FIELD thô có thể còn lý do về liên kết ảnh AFTER theo luồng cũ.

Lấy từng `fileId` trong `offlineAuthority.beforeEvidence[]` và `offlineAuthority.afterEvidence[]`. Tải ảnh qua WebSession bằng `GET /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/source-tasks/{taskId}/evidence/{fileId}/content`. Request dùng cookie session như các GET có quyền hiện tại. Endpoint kiểm scope của nhiệm vụ và trả nội dung ảnh với `Cache-Control: no-store`.

Khi PM đã đối chiếu ảnh, số đo và quyền offline, dùng `POST .../items/{itemId}/tasks/{taskId}/attempts/reviews`, header `Idempotency-Key`, `If-Match` của item và CSRF với WebSession.

```json
{
  "fieldSubmissionId": "<field-submission-effect-id>",
  "decision": "ACCEPT",
  "reason": "Đã đối chiếu số đo, ảnh trước sau và cửa sổ quyền offline.",
  "fastTrackOfflineAcceptance": {
    "basis": "FT_RECONCILED_EVIDENCE_REVIEW_V2",
    "evidenceReviewed": true,
    "originalTimeUnverifiedAcknowledged": true,
    "afterEvidenceConfirmed": true,
    "authorizationWindowReviewed": true,
    "timingExceptionAcknowledged": true
  }
}
```

PM dùng `SUPPLEMENT` trên API review khi hồ sơ cần bổ sung. Xác nhận cuối qua `POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/final-confirmation` với version mới sau review.

## 5. Ngoại lệ và cách hiển thị

| Code | Cách xử lý |
|---|---|
| `fast_track_offline_not_applicable`, `fast_track_offline_policy_unavailable`, `fast_track_offline_coverage_unavailable`, `fast_track_offline_authority_not_activated` | Chuẩn bị không thành công. Hiện lý do ở nhiệm vụ. |
| `fast_track_offline_authority_device_conflict` | Quyền thuộc thiết bị đã tải lần đầu. Dùng lại thiết bị nguồn hoặc liên hệ PM. |
| `fast_track_offline_batch_invalid`, `fast_track_offline_batch_already_bound`, `origin_content_conflict` | Kiểm tra chuỗi/identity đã ký. Dùng recovery với đúng batch đã lưu. |
| `evidence_upload_required`, `evidence_verification_pending` | Tiếp tục upload hoặc chờ VERIFIED rồi replay. |
| `fast_track_offline_evidence_deadline_exceeded` | Hết hạn nộp ảnh. Giữ hồ sơ và báo PM. |
| `fast_track_offline_execution_expired`, `fast_track_offline_time_unproven`, `offline_time_anchor_invalid` | Giữ journal và ảnh. Hồ sơ cần đối soát vì nằm ngoài cửa sổ hoặc thiếu căn cứ thời gian. |
| `fast_track_prerequisites_not_met` | Kiểm lại số đo, vị trí, BEFORE và điều kiện dừng. |
| `fast_track_offline_assignment_conflict`, `stale_snapshot`, `fast_track_offline_authority_revoked`, `fast_track_offline_authority_source_invalid`, `access_forbidden` | Giữ hồ sơ gốc. Nhiệm vụ đổi người, quyền/phạm vi đã đổi hoặc nguồn không còn đủ điều kiện. PM xử lý theo nhiệm vụ hiện hành. |
| `fast_track_offline_sync_deadline_exceeded` trên START | Có thể mở Late Claim sau khi BE kiểm đầy đủ chuỗi, thời gian, BEFORE/AFTER và phạm vi. |
| `dependency_not_committed` | Xử lý mã gốc của operation phía trước trong cùng batch. |

Late Claim dùng [route và DTO hiện hành](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/ea3b0d50e4e81a461c9b7680afb375d0ad3f424e/deploy/fe-handoff/FAST-TRACK-LATE-CLAIMS.md). Crew lấy `startOriginId`, `finishOriginId` và ảnh AFTER từ đúng batch được giữ. PM có thể ghi nhận `ACCEPTED_RESULT_ONLY`. Hiển thị trạng thái này riêng với nghiệm thu chính thức; nghĩa vụ sửa và trạng thái Defect vẫn theo workflow hiện hành. Web dùng strong ETag của claim. Hồ sơ P1 cho phép tối đa 100 ảnh AFTER đã ký trên lượt nộp. Giới hạn P0 là 30.

## 6. Kịch bản nghiệm thu Mobile và Web

- PM giao Fast Track đủ policy và coverage. Crew tải snapshot và anchor online.
- Bật chế độ máy bay trước assessment. Nhận nhiệm vụ nếu cần, đối chiếu vị trí, nhập số đo, chụp BEFORE, START, FINISH, chụp AFTER. Tắt mở ứng dụng để kiểm SQLite/recovery.
- Bật mạng. Xác minh hai ảnh, replay và API-157 thành công. PM thấy **Chờ PM duyệt**, mở đúng ảnh, đọc đúng giờ khai báo và có thể review bằng màn hiện tại.
- Thử ngắt mạng khi upload, giữa các lần replay và ngay sau API-157. Kiểm tra mỗi effect và attempt chỉ xuất hiện một lần.
- Thử số đo ngoài ngưỡng, đổi thiết bị, đổi Crew, thu hồi policy và hồ sơ đến muộn. Kiểm lại NORMAL và FIELD bằng cùng phiên bản app.

Spec triển khai nằm tại planning/development/FT-OFFLINE-P1.md trên nhánh anh-review.

## Bằng chứng backend

- LocalDB RgFastTrackP1 đã chạy luồng P1 hoàn chỉnh với storage mô phỏng. Replay giữ cùng payload, hai ảnh được xác minh, API-157 trả 201 và item chuyển sang **Chờ PM duyệt**. BE đọc được cả hai nguồn ảnh đúng phạm vi và API-158 trả 201 khi PM gửi ACCEPT.
- Kết quả local đạt 66/66 ca SQL, 51/51 unit test và 43/43 kiểm thử contract Swagger. Nhóm SQL có hồi quy NORMAL, FIELD, Field Discovery, Fast Track P0, Late Claim và thông báo.
- Android ở chế độ máy bay, mở ảnh qua HTTP trên Web thật, Ubuntu và storage provider thật chờ nghiệm thu tích hợp.
