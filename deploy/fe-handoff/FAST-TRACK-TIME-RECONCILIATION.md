# FastTrack — đối soát thời gian, mixed sources và FINISH sync muộn

> Bổ sung 07/12/2026: START lần đầu đến sau hạn vẫn bị từ chối thực thi. Có luồng hồ sơ khai báo muộn tách riêng để Crew giải trình và PM disposition kết quả; xem [FAST-TRACK-LATE-CLAIMS.md](FAST-TRACK-LATE-CLAIMS.md). ACCEPTED_RESULT_ONLY không xác minh UTC, không hồi tố quyền hoặc đóng nghĩa vụ sửa chữa chính thức; cần phát hành/migration riêng.

Ngày 07/12/2026 (UTC+07:00). Bổ sung trên base `ba42fe735bafbe5e1f97c4c4e815ce1db03873f3`. Đây là contract source của lượt phát triển kế tiếp, **chưa xác nhận production/Android hoặc CI mới**. Không deploy/SSH trong task. Không có migration mới trong delta này.

## Kết quả và giới hạn bằng chứng

BE đã bổ sung đối soát riêng từng START/FINISH, giữ mốc online đã ghi nhận, kiểm retained signature của mốc offline và đối chiếu với cửa sổ cấp quyền gốc. Ngoài Full Signed V1, PM có đường review tường minh V2 cho cả hai hướng mixed và signed FINISH được tiếp nhận sau hạn khi START đã được BE tiếp nhận hợp lệ trong hạn.

Đây là **nghiệm thu kết quả với ngoại lệ thời gian có ghi nhận**, không phải chứng thực giờ thực hiện vật lý. Digital event và việc sửa ngoài hiện trường là hai nguồn khác nhau. Backend hiện không có trusted producer chứng minh lúc Crew thực sự sửa đường trong thời gian offline. Không đổi `VerifiedOriginalAt`, không gán estimate thành verified, không cấp lại quyền START hoặc đặt claimed time thành giờ server.

| Ca | Kết quả |
| --- | --- |
| Online START + online FINISH trong hạn | Review chuẩn hiện có |
| Signed START + signed FINISH đều được tiếp nhận trong hạn | V1 giữ nguyên; có thể chọn V2 tường minh |
| Online START + signed FINISH | V2 nếu source/quyền/evidence/cửa sổ khai báo đủ |
| Signed START + online FINISH trong hạn | V2 nếu source/quyền/evidence đủ; giữ chính xác mốc online |
| START đã tiếp nhận trong hạn, signed FINISH sync sau hạn nhưng khai báo hoàn thành trong hạn | V2, PM xác nhận ngoại lệ thời gian; không suy ra đã chứng minh giờ hoàn thành |
| Online FINISH ngoài hạn hoặc claimed FINISH ngoài hạn/thứ tự sai | Vẫn bị chặn khỏi policy này, không backdate |
| START đầu tiên chỉ được gửi sau khi quyền đã hết hạn | Không ghi START/không cấp quyền hồi tố bằng claimed time; cần nguồn gốc có thể chứng minh admission hợp lệ |
| Thiếu/invalid signature, source, authority, evidence, coverage hoặc policy | Không tự ACCEPT; trả missingReasons/code đúng nguồn |
| Field Discovery có delegated grant | Vẫn bắt buộc START online; không dùng V2 để bỏ guard |

## Readback — không có route mới

Crew GET `/api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` → `repairContext.executionTime.fastTrack`.

PM GET `/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` → `executionTime.fastTrack`.

Giữ `offlineReview` cho V1. Thêm hai field nullable/additive:

```json
{
  "timeReconciliation": {
    "eventPattern": "MIXED",
    "status": "FINISH_RECEIVED_AFTER_WINDOW",
    "suggestedAction": "EXPLICIT_RECONCILED_RESULT_REVIEW",
    "startSource": "SERVER_ONLINE",
    "finishSource": "SIGNED_CLAIM",
    "originalTimeVerified": false,
    "physicalExecutionTime": "NOT_VERIFIED",
    "timingExceptionRequired": true
  },
  "reconciledReview": {
    "eligible": true,
    "missingReasons": [],
    "currentDecision": null
  }
}
```

Ví dụ chỉ là trích đoạn. `timeReconciliation` phân loại nguồn/thời gian, **không phải eligibility tổng**. Chỉ `reconciledReview.eligible` mới tổng hợp các guard của đường V2, vẫn là preflight; POST kiểm lại trong transaction. `SIGNED_CLAIM` không có nghĩa đồng hồ thiết bị đã được attested. Các `timeAssessment` cũ vẫn giữ nguyên estimate/reasons/trust tại mỗi event.

| `status` | Ý nghĩa / hành động |
| --- | --- |
| `START_SOURCE_REQUIRED` | Chưa có original START trong current binding; phục hồi đúng source, không tạo START mới để reset |
| `FINISH_SOURCE_REQUIRED` | Chưa có FINISH; sync/record đúng original event theo workflow |
| `SOURCE_CONTRADICTORY` | Source/order/provenance hoặc time metadata mâu thuẫn; xử lý conflict, không tự sửa giờ |
| `AUTHORITY_WINDOW_UNPROVEN` | Thiếu căn cứ window gốc; phục hồi source authority |
| `START_ADMISSION_OUTSIDE_WINDOW` | START không được tiếp nhận trong original window; không cấp quyền hồi tố |
| `DECLARATION_OUTSIDE_WINDOW_OR_ORDER` | Khai báo/order không đạt, hoặc online FINISH đã quá hạn |
| `SERVER_EVENTS_IN_WINDOW` | Hai event server trong hạn; dùng review chuẩn, chưa chứng minh thời gian vật lý |
| `ADMISSIONS_IN_WINDOW` | Có nguồn offline/mixed, các admission trong hạn; có thể xét V2 theo chứng cứ |
| `FINISH_RECEIVED_AFTER_WINDOW` | START trong hạn, signed FINISH nhận muộn và khai báo trong hạn; cần ngoại lệ V2 |

`eventPattern`: `INCOMPLETE`, `ONLINE`, `FULL_SIGNED`, `MIXED`. Nguồn từng mốc: `MISSING`, `SERVER_ONLINE`, `SIGNED_CLAIM`, `INVALID`. Action có thể là `RECOVER_ORIGINAL_START_SOURCE`, `SYNC_OR_RECORD_ORIGINAL_FINISH`, `RESOLVE_SOURCE_CONFLICT`, `RECOVER_AUTHORITY_SOURCE`, `RESOLVE_ORIGINAL_START_AUTHORITY`, `RESOLVE_TIME_DECLARATION`, `USE_STANDARD_REVIEW`, `EXPLICIT_RECONCILED_RESULT_REVIEW`. Các action hướng dẫn đối chiếu nguồn; không hàm ý đã có endpoint xác minh hộ giờ gốc.

## PM request V2

Route hiện có:

```http
POST /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews
Content-Type: application/json
Idempotency-Key: <key-cho-lần-review>
If-Match: "<strong-item-version>"
```

```json
{
  "fieldSubmissionId": "<current-effective-submission-UUID>",
  "decision": "ACCEPT",
  "reason": "Đã đối chiếu nguồn START, FINISH và chứng cứ kết quả; chấp nhận kết quả với ngoại lệ thời gian được ghi nhận rõ.",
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

PM phải xem nguồn và chủ động xác nhận **cả năm** mục; không tự tick hoặc tự chuyển V1→V2 để vượt 409. V2 thiếu/false `timingExceptionAcknowledged` trả 400. V1 yêu cầu **bỏ field mới**, không gửi true/false. Field nullable mới được bỏ khỏi serialization khi null, giữ fingerprint/replay body cũ.

Bearer PM hoặc Web cookie hợp lệ + `X-CSRF-TOKEN` trên POST. GET không yêu cầu CSRF. Giữ current authority/membership/duty/mustChangePassword. `If-Match` của **repair item**, không dùng task ETag; không bỏ W/ để coi weak là strong. Không gửi `normalOfflineAcceptance` cùng object FT.

201 khi commit mới, 200 khi replay chính xác cùng key/body/If-Match gốc; không thêm review/audit. Khi stale version 409, GET lại nguồn rồi PM xác nhận/request mới. Role đã mất bị từ chối kể cả replay. Sau Reviewed, PM dùng final-confirmation FT hiện có; không thêm Supervisor final cho FT.

## Lưu nguồn và lịch sử

V2 vẫn lưu `originalTimeVerified: false`, `executionTimeCompliance: NOT_VERIFIED` cùng `timeReconciliation` bất biến của lúc quyết định. Review pin đúng source effects/hashes, submission/revision, actor/project, original authority/policy/coverage và evidence. Online event phải khớp canonical origin + durable online receipt + server timestamp/provenance, không chỉ dựa non-null verified field. Offline event phải qua retained signed-envelope/snapshot/device/batch/admission checks.

`startAdmissionId` hoặc `finishAdmissionId` trong decision có thể null cho **event online**. Không dùng Guid.Empty hoặc tạo admission giả. Với V1 cả hai vẫn là ID signed admission như cũ. Attempt giữ đúng mỗi timestamp/provenance của source hiện có; không rewrite original records để làm cho chúng trông đầy đủ.

Giữ các canonical origins, signed source/admission, online idempotency receipts và audit/source pins phục vụ đối soát; không dọn chúng như một bước “sửa” hồ sơ. Khi nguồn đã không còn đủ để kiểm, BE trả missing source, không suy từ timestamp đơn lẻ rằng đã xác minh.

Read `offlineReview.currentDecision` / `reconciledReview.currentDecision` và `attemptReviews[].fastTrackOfflineAcceptance` để hiển thị quyết định; `basis` cho biết V1 hay V2. Correction/reopen/submission mới làm current decision không còn hiệu lực; history cũ không bị xóa. AFTER vẫn phải VERIFIED và đúng lineage/checksum/owner/purpose/scope.

## Các ca nguồn chưa đủ — không bỏ hồ sơ hoặc giả verified

Nếu START/FINISH đã COMMITTED nhưng chưa review, reload current submission và `reconciledReview`; không reset/reupload nguồn còn hợp lệ. Với signed FINISH đã lưu muộn, V2 có thể xử lý chính hồ sơ đó nếu các guard còn đạt. Rejected new late START không phải COMMITTED; durableAcknowledgment false không được hiển thị “đã ghi nghiệp vụ”. Client giữ package/key/origin/retry journal và code, không tự xóa hoặc tạo clock mới.

Nếu thiếu chứng cứ/quyền/coverage, UI hiển thị đúng missingReasons và chuyển người có quyền đối chiếu nguồn theo workflow hiện có. Không có nút “force verified”. Time reconciliation không thể tạo lại một event vật lý đã mất bằng cách nhập một timestamp vào API.

## Mobile phải thu thập gì cho đối soát thời gian

Đối với sự kiện tương lai, dùng [protocol Time Anchor](OFFLINE-SERVER-TIME-ANCHORS.md): trước khi offline tạo original exchange bằng device registration của app; lưu bền counter lúc gửi, lúc nhận response gốc, anchor ID/version và monotonic counter lúc từng sự kiện. Android dùng elapsedRealtime gồm deep sleep; boot count nền tảng nếu có. Không có continuity phải khai UNAVAILABLE; không bịa boot ID hoặc ghép counter nhận của replay vào exchange cũ. Ký nguyên `timeObservation` vào envelope schema2, giữ dependency/actor/device/snapshot/hash khi sync và handover.

Các dữ liệu này giúp tính estimate/nhận diện contradiction, reboot/clock change; **chưa phải chứng thực phần cứng về thời gian**. Android Keystore signature/key integrity tự nó không chứng minh giờ UTC hoặc lúc sửa đường. Để xác minh giờ gốc độc lập, cần producer thực sự chứng nhận liên kết event hash + device/session + occurrence time có trust/continuity xác minh được. Repo hiện chưa có producer đó. RFC3161 timestamp của package lúc reconnect chỉ chứng minh package tồn tại khi được đóng dấu, không chứng minh sự kiện đã xảy ra trước expiry. Không bật provider giả hoặc nhập PM timestamp để lấp khoảng này.

## Phân biệt START đã ACK và hồ sơ khai báo muộn

- START đã ACK đi qua luồng thực thi và đối soát hiện hành. Sau FINISH, upload AFTER đến `VERIFIED`, nộp `REPAIR_CLAIM` (API-095), đọc đúng revision (API-096), gắn attempt (API-157) và đọc lại nguồn/version trước khi báo đã gửi hồ sơ.
- START chưa ACK do hết hạn đi qua Late Claim nếu nguồn hợp lệ. Trường hợp batch đã nhận trước hạn, BE xác nhận lần áp dụng chỉ vướng hạn sau khi ảnh BEFORE đạt `VERIFIED`. FINISH ký có thể làm nguồn khai báo khi còn chờ START. Xem [Fast Track Late Claims](FAST-TRACK-LATE-CLAIMS.md).
- `HYBRID` mô tả workflow hỗ trợ. `FULL_SIGNED` mô tả mẫu sự kiện đã ký. Chứng cứ thời gian, trạng thái hồ sơ và trạng thái sửa chữa vẫn được đọc riêng.

## Retest cần thực hiện

- V1 Full Signed trong hạn vẫn nhận body cũ/replay như cũ; online FT/NORMAL và visitObservation không hồi quy.
- Hai hướng mixed; signed FINISH nhận sau expiry với START đã được tiếp nhận trước expiry.
- V2 thiếu/false confirmation bị 400; V1 gửi field V2 bị 400; stale ETag, key khác payload, role/current authority, cookie thiếu/sai CSRF vẫn bị từ chối.
- Giữ mốc online, mốc offline UNCERTAIN/null; audit/history V2 có source pins và reconciliation; replay/concurrent same-key chỉ một effect/audit.
- Final/correction, history bất biến và currentDecision sau correction; không dùng quyết định của revision cũ.
- New late START, claimed FINISH quá hạn, reversed order, invalid/contradictory metadata hoặc thiếu evidence/source vẫn fail closed.
- Android thật: offline, đổi wall clock, sleep, app restart, reboot, mất response gốc, reconnect sau hạn và sync retry. Backend test không được gọi Android PASS.

## Bằng chứng thực thi

`CURRENT_VERIFIED` trên source cuối của package, base ba42fe73 + delta này:

| Kiểm | Kết quả cuối | Bằng chứng local ngoài Git |
| --- | --- | --- |
| Focused API, SQL/MinIO thật, HTTP TestServer/auth/DI | **66/66, 0 fail/skip** | `D:/RG-evidence/ft-reconcile/final/api.trx`, 6,4883 phút |
| Unit policy/reconciliation/anchor/contract | **76/76, 0 fail/skip** | `D:/RG-evidence/ft-reconcile/unit-final/unit.trx` |
| SQL original-window guards | **22/22, 0 fail/skip** | `D:/RG-evidence/ft-reconcile/sql/sql.trx` |
| TRX gates, build/analyzer, format solution verify, diff check | Đạt | Build logs `ft-reconcile-build-confirm.log`, `ft-reconcile-unit-final-build.log`, `ft-reconcile-sql-build.log`; format log `ft-reconcile-format-final.log` |
| Source/manifest/OpenAPI | 2.525 cặp file/excerpt, 0 stale; discovery 256 class; 1.856 expected identity không trùng | Bốn identity mới lấy nguyên từ TRX đầu đã chạy và thuộc lane 9; paths/security OpenAPI không đổi |

Không cộng các vòng kiểm trùng. API initial 4/4 là lượt sớm, không cộng thêm vào 66. Một regression trung gian 65/66 có lỗi excerpt V1 cũ trong output build; đã cập nhật source evidence và rebuild rồi chạy sạch 66/66. Build vẫn có analyzer warnings (các lượt incremental/cache có số khác nhau: API confirm 235, unit 636 và SQL 453 warnings), không coi là build sạch warning. Không chạy toàn bộ API/SQL suite hoặc đủ mọi lane reconciliation; kiểm manifest mới là exact affected-identity/discovery check, không nhận full nine-lane PASS.

Các journey mới đi qua real MinIO upload/complete/production verification, signed sync, online canonical receipt, preflight, invalid policy/confirmations, wrong role/current authority, stale item version, cookie thiếu/sai CSRF, concurrent same-key 201+200/one review/audit, replay, PM final-confirmation và correction/history. Late case chỉ inject TimeProvider của repository/adapter/validator FIELD trong fixture SQL cô lập; không đổi giờ máy, TTL hay dữ liệu production. Original-window SQL giữ late new START/backdate/revocation/policy/coverage/replay guards.

Hai self-review Codex đã thực hiện: (1) quyền/source/time-window/integrity/atomicity và giữ attempt provenance; (2) serialization V1, basis-specific V2, nullable online admission, history/current decision, Swagger/source/manifest/docs và preservation. Không có external review. Không chạy app Android, browser UI hoặc TCP persistent fixture mới trong lượt V2; SQL/MinIO thật qua TestServer không thay các bằng chứng đó. Stack fixture Android/persistent cũ không bị thay đổi.

Không SSH, rollout, restart, thay CORS/config, áp migration hay dữ liệu server. Chưa đọc CI đúng SHA giao thì trạng thái là **Đã push; chưa xác nhận CI mới**. Không xác nhận Ubuntu có V2 từ develop ref hoặc health. Commit giao chứa tài liệu này cùng source; lấy SHA từ commit/remote verification khi bàn giao.

Source chính: `FastTrackTimeReconciliation.cs`, `FastTrackOnlineExecutionSource.cs`, `NormalOfflineReviewSource.cs`, `FastTrackOfflineReviewSource.cs`, `RepairExecutionTimeReadback.cs`, `RepairWorkflowRepository.Producing.cs`, `ND01OriginalWindowHttpTests.Acceptance.cs` và các theory V2 trong cùng class. Handoff V1 là [FAST-TRACK-OFFLINE-EVIDENCE-ACCEPTANCE.md](FAST-TRACK-OFFLINE-EVIDENCE-ACCEPTANCE.md).
