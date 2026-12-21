# FastTrack: hồ sơ START offline đến sau khi quyền hết hạn

Ngày cập nhật: 07/12/2026 (Việt Nam). Phạm vi BE; chưa nghiệm thu Web/Android hoặc production. Spec: `planning/development/FT-LATE-CLAIM-REVIEW.md`. Base `41f2b506da257346d116286ee9afa5686ad9d891`. API mới cần phát hành riêng và migration `20261207025648_RepairLateClaims`; lượt phát triển này không cập nhật Ubuntu.

## Ý nghĩa nghiệp vụ và UI

START mới được server nhận sau hạn vẫn bị từ chối `fast_track_offline_authority_not_activated`; `durableAcknowledgment=false`. Mobile giữ nguyên kết quả sync và dữ liệu nguồn. Luồng mới tiếp nhận **hồ sơ khai báo muộn**, cho Crew giải trình/bổ sung và PM quyết định kết quả. Không tự chạy lại START/FINISH hoặc dependency chưa commit.

`ACCEPTED_RESULT_ONLY` nghĩa là PM ghi nhận kết quả theo ngoại lệ, **không phải** đã xác minh giờ thi công hay hoàn tất sửa chữa chính thức. Mọi response/history giữ `originalTimeVerified=false`, `executionAuthorizationCreated=false`, `formalRepairResolved=false`. Không đổi thành `VERIFIED`, không hồi tố quyền, không đóng Item/Obligation/Case/Defect, không tạo RepairAttempt/Review/Final. UI hiển thị song song trạng thái hồ sơ và trạng thái sửa chữa; không ánh xạ ngoại lệ này thành formal ACCEPT/Resolved. Nếu cần giải quyết nghĩa vụ chính thức, PM xử lý theo workflow sửa chữa hiện hành; hồ sơ này không tự thực hiện bước đó.

Chữ ký chứng minh nguồn khai báo và tính toàn vẹn, không chứng minh giờ thi công vật lý. Hồ sơ cũ không còn nguồn chữ ký/admission hoặc không có cửa sổ quyền gốc đã xác lập sẽ không được nhận. Mixed online/offline đã có START hợp lệ dùng luồng reconciliation trước đó, không dùng late-claim để đổi outcome. Delegated Field Discovery vẫn yêu cầu START online.

### P0 — Batch đến trước hạn, ảnh BEFORE được xác minh sau hạn

Nếu assessment chờ ảnh, `POST /api/v1/projects/{projectId}/offline/sync` trả `PENDING_DEPENDENCY`. Hoàn tất upload ảnh BEFORE, chờ `VERIFIED`, rồi gửi lại đúng batch đã ký. BE giữ thời điểm nhận và admission ban đầu. Nếu START được áp dụng sau hạn và hết hạn là lý do duy nhất ngăn thực thi, START vẫn trả `CONFLICT`, code `fast_track_offline_authority_not_activated`, `durableAcknowledgment=false`. FINISH phụ thuộc START tiếp tục chờ. Crew có thể dùng chính `startOriginId` để tạo hồ sơ khai báo muộn theo API dưới đây.

Nếu BE trả mã về eligibility, binding hoặc quyền, hiển thị nguyên nhân và giữ hồ sơ nguồn. Nếu tạo hồ sơ trả `late_claim_source_invalid`, giữ dữ liệu, hiển thị lỗi và ghi correlation ID. Bản ghi lỗi trước bản vá có thể replay đúng batch để BE kiểm lại. Thay đổi P0 dùng route, payload, header và bảng hiện có. Khi nhận cùng code hết hạn, kết quả POST tạo hồ sơ là căn cứ xác nhận nguồn đủ điều kiện mở hồ sơ.

## Routes và actor

Tiền tố `P=/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/late-claims`.

| Method/path | Actor hiện tại | Kết quả |
|---|---|---|
| POST P | Crew gốc, assignment hiện hành | Tạo DRAFT từ START ký đã được giữ lại và bị từ chối do hết hạn |
| GET P?limit=50&afterId={id}&state=DRAFT | Crew gốc hoặc PM đúng project/duty | Trang `items,nextAfterId`; limit 1–100, ID tăng ổn định; state phân biệt hoa/thường |
| GET P/{claimId} | Crew gốc hoặc PM đúng project/duty | Chi tiết, toàn bộ lịch sử, version + strong ETag |
| POST P/{claimId}/submissions | Crew gốc, assignment/binding hiện hành | DRAFT/SUPPLEMENT_REQUIRED → PENDING_PM |
| POST P/{claimId}/decisions | PM đúng project/duty | PENDING_PM → SUPPLEMENT_REQUIRED / REJECTED / ACCEPTED_RESULT_ONLY |

List cursor phải là một claim có thật trong đúng scope/filter đang dùng; không dùng lại cursor khi đổi filter. Terminal không có sửa/xóa/reopen. Không tự tạo claim thứ hai cho cùng binding/startOriginId. Dùng GET tìm claim cũ nếu `late_claim_exists`.

Bearer hoặc Web Cookie chỉ trên controller này. Authorization sai không được fallback cookie. Cookie ghi bắt buộc CSRF đúng session, lấy từ `/api/v1/auth/web/csrf`; GET không cần CSRF. Giữ Secure/HttpOnly, current session, mustChangePassword, membership và duty guard. Không mở quyền Supervisor/role khác.

Mọi POST bắt buộc `Idempotency-Key` (1–150 ký tự ASCII hiển thị, không dấu phẩy). Submission/decision cần `If-Match: "<claim.version>"` từ GET mới nhất; không dùng version của RepairItem, không bỏ `W/` để biến weak thành strong. Cùng key và đúng body/version trả 200, body/ETag của thao tác đã commit; không thêm entry/audit. Đổi body/version với cùng key trả 409. Replay vẫn kiểm quyền hiện tại, assignment/binding/duty. POST mới thành công trả 201, Location trỏ detail, ETag. Response `private,no-store`.

## Request và flow Crew → PM

1. Sync giữ nguyên signed batch/operation. Nếu START bị từ chối do hết hạn lúc áp dụng, Crew gửi yêu cầu tạo hồ sơ:

```json
{"startOriginId":"<retained-start-origin-id>","explanation":"Lý do đồng bộ muộn và nội dung đề nghị đối soát"}
```

BE đối chiếu batch/admission/binding, snapshot/task/assignment/device, chữ ký manifest, envelope/core hash, assessment và cửa sổ quyền gốc. Không nhận timestamp gõ tay thay nguồn đã ký.

2. Upload ảnh AFTER bằng workflow task hiện hành: create upload → signed parts → PUT đúng URL → complete → VERIFIED. Không gửi credential API đến storage, không sửa host/path/query đã ký. Sau đó gửi submission, lấy strong If-Match từ claim:

```json
{
  "finishOriginId":"<retained-signed-finish-origin-id>",
  "claimedCompleted":true,
  "explanation":"Giải trình hoàn tất và chứng cứ kết quả",
  "evidence":[{"fileId":"<verified-task-after-file-id>","checksumSha256":"<sha256-64-hex>","capturedAt":"<claimed-UTC-time>"}]
}
```

FINISH phải cùng task/assignment/Crew/device, trỏ đúng START và có dependency dẫn đến START; nguồn được giữ lại dạng `PENDING_DEPENDENCY`, không được thực thi. Có thể gửi `finishOriginId:null`, `claimedCompleted:false`, `evidence:[]` để PM yêu cầu bổ sung hoặc từ chối. `history[].missingReasons` cho biết thiếu gì; không đủ điều kiện ACCEPT_RESULT.

Tối đa 30 file, không trùng ID; kiểm đúng owner/task/project/purpose AFTER, VERIFIED, checksum và file version. `capturedAt` vẫn là giờ khai báo, không phải giờ vật lý đã xác minh. Không nhận file tương lai hoặc trước giờ hoàn tất được khai báo. Source/evidence pins được chụp lại vào lịch sử.

3. PM đọc detail/history và private evidence qua endpoint task/file hiện hành; giữ quyền project. Sau đối soát:

```json
{
  "decision":"ACCEPT_RESULT",
  "reason":"Căn cứ đối soát kết quả và lý do ngoại lệ",
  "evidenceReviewed":true,
  "originalTimeUnverifiedAcknowledged":true,
  "noRetroactiveAuthorityAcknowledged":true
}
```

`REQUEST_SUPPLEMENT` / `REJECT` cần reason; ba acknowledgement chỉ bắt buộc cho ACCEPT_RESULT. Crew GET version mới rồi bổ sung submission mới sau SUPPLEMENT_REQUIRED. PM không được tự tạo bằng chứng thay Crew.

ACCEPT_RESULT kiểm lại declaration đầy đủ, FINISH, thứ tự START/FINISH và giờ khai báo trong cửa sổ quyền gốc, metadata thời gian không mâu thuẫn, AFTER/file version, key không revoked, binding/assignment hiện hành, assessment/policy/location và coverage REAL_SOURCE hợp lệ. Chỉ bỏ điều kiện cửa sổ **hiện tại** đã hết hạn cho quyết định kết quả này. Không mở lại cửa sổ thực thi. TEST_ONLY và nguồn không đủ vẫn bị chặn.

## Response và lỗi

Chi tiết gồm `id,projectId,packageId,itemId,taskId,crewId,startOriginId,state,revision,latestSubmissionId,version,history` và ba false flags ở trên. History có `id,previousEntryId,kind,actorId,reason,recordedAt,contentHash,source,evidence,missingReasons`. Source chỉ chứa ID/hash/cửa sổ và giờ khai báo/giờ nhận; không chứa raw signature, signed package hoặc token. Entry/audit/receipt cùng transaction; head có SQL rowversion, lịch sử append-only.

| HTTP | Code/tình huống |
|---|---|
| 400 | `validation_error`: body/unknown fields/header/cursor/state/weak ETag không hợp lệ |
| 401 | Chưa đăng nhập hoặc Bearer không hợp lệ theo auth middleware |
| 403 | `access_forbidden`, `csrf_failed`, `current_review_assignee_required`, `repair_binding_not_current`, `repair_assignment_not_current`; quyền hiện tại không đạt |
| 404 | `not_found`: claim hoặc resource không đúng scope |
| 409 | `late_claim_source_invalid`: không chứng minh được nguồn signed late failure |
| 409 | `late_claim_exists`: binding/startOriginId đã có hồ sơ |
| 409 | `late_claim_sources_incomplete`: không đủ nguồn/evidence/current prerequisite để ACCEPT_RESULT |
| 409 | `late_claim_binding_not_current`, `project_not_active`, `invalid_state_transition` |
| 409 | `concurrency_conflict` hoặc `idempotency_key_reused` |
| 409 | `late_claim_evidence_time_conflict`, `evidence_pending`, `evidence_version_mismatch`; thêm lỗi evidence hiện hành tùy file |
| 428 | `precondition_required`: thiếu key hoặc If-Match |

ProblemDetails có `code,correlationId`; giữ correlationId khi báo lỗi, không gửi token/key/signature riêng tư. Khi 409 concurrency, GET lại claim/version và yêu cầu người dùng đối soát trước lệnh mới; không tự ghi đè quyết định đối thủ.

## Phát hành và bảo toàn dữ liệu

Migration thêm hai bảng RepairLateClaims/RepairLateClaimEntries, không đổi dữ liệu cũ. FK restrict giữ nguồn START/FINISH; trigger giữ scope, lineage, transition/head, cấm sửa/xóa history. Downgrade bị chặn khi có claim/entry; không drop hoặc xóa dữ liệu để rollback. Không dọn nguồn sync/audit liên quan. Binary/runtime cũ không tự có API mới chỉ vì tài liệu đã được cập nhật.

Nguồn code: `RepairLateClaimsController`, `RepairLateClaimService`, `RepairLateClaimRepository{,.Facts}`, `RepairLateClaimSource`, `RepairWorkflowRepository.LateClaimAuthority`, migration nêu trên. Nguồn kiểm: `ND01OriginalWindowHttpTests.LateClaim`, `ND01OriginalWindowSqlTests.LateClaim`, `RepairLateClaimTests`, `ManualSwaggerContractTests.LateClaimsExposeSeparateResultDispositionStrongVersionAndCookieBoundary`.

## Tin sẵn gửi Tùng (chưa gửi)

Tùng tích hợp luồng late-claim riêng khi signed START lần đầu đến sau hạn: giữ sync failure/unacknowledged, Crew tạo hồ sơ từ startOriginId đã lưu, bổ sung signed FINISH + AFTER VERIFIED; PM yêu cầu bổ sung/từ chối/ACCEPT_RESULT với strong claim If-Match, Idempotency-Key và CSRF nếu dùng cookie. ACCEPTED_RESULT_ONLY chỉ là ghi nhận kết quả ngoại lệ; không hiển thị giờ đã VERIFIED hay tự đóng sửa chữa. API cần phát hành + migration riêng trước khi dùng trên Ubuntu. Xem `FAST-TRACK-LATE-CLAIMS.md`; Android chưa nghiệm thu.
