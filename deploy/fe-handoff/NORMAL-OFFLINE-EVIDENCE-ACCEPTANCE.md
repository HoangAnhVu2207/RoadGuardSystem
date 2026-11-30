# NORMAL Offline — PM xác nhận kết quả theo chứng cứ

Ngày 2026-11-30. **TARGET_CONFIRMED: quyết định owner mới trong attachment469f64ea**, cho phép PM đang có quyền review xác nhận kết quả NORMAL Offline dù giờ gốc chưa xác minh độc lập. Quyết định này thay phần chờ chính sách ở [handoff trước](NORMAL-OFFLINE-TIME-READBACK.md), không biến signed Offline thành verified time. Base source `90f094d4b7dce283e94b461ca46fd7d24f862f43`.

## Contract để Mobile/Web nối

Không thêm endpoint. POST dưới `/api/v1`:

`/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews`

Chỉ **PM có quyền review hiện hành đúng item/duty/responsibility project**, không mở toàn project nguồn sau chuyển nghĩa vụ. Crew không gửi quyết định. Supervisor vẫn gửi **final-confirmation NORMAL** riêng sau PM ACCEPT; ACCEPT không tự resolve nghĩa vụ.

```json
{
  "fieldSubmissionId":"<effective-submission-id>",
  "decision":"ACCEPT",
  "reason":"Đã kiểm hồ sơ, xác nhận các chứng cứ sau sửa thuộc kết quả này; hiểu giờ gốc chưa được xác minh",
  "normalOfflineAcceptance":{
    "basis":"NORMAL_OFFLINE_EVIDENCE_V1",
    "evidenceReviewed":true,
    "originalTimeUnverifiedAcknowledged":true,
    "afterEvidenceConfirmed":true
  }
}
```

`normalOfflineAcceptance` là **tùy chọn** để giữ input/hash cũ. Khi gửi nó, cả ba xác nhận phải true, basis đúng enum, decision phải ACCEPT; reason có ít nhất **10 ký tự chữ/số** sau kiểm Unicode và tối đa2000 ký tự, không phải chỉ dấu câu/whitespace. PM phải chủ động kiểm hồ sơ, xác nhận AFTER liên quan đúng kết quả sửa và chấp nhận giới hạn giờ gốc. Không tự tick hộ hoặc tự retry ACCEPT qua nhánh này. Không có `force`, timestamp xác minh, ngưỡng lệch giờ mới.

Headers:

- `Idempotency-Key`: lưu cùng toàn bộ request trước lần gửi đầu.
- `If-Match: "<item-rowversion-base64>"`: ETag **item GET**, hoặc quote `repairContext.itemVersion` từ API-080. Không dùng ETag task/API-080, upload hoặc history.
- Bearer giữ tương thích. Web PM dùng `credentials:"include"`, GET `/auth/web/csrf`, lấy `requestToken`, gửi `X-CSRF-TOKEN` cho POST.

Thành công201 và body cũ `{reviewId,itemId,submissionId,decision,receiptActivation}`; replay đúng key/body/If-Match trả200 cùng review/body/ETag ban đầu. GET hiện hành mới cung cấp căn cứ đã lưu. Không rewrite receipt sync/import/write cũ. Cùng key khác body →409 `idempotency_key_reused`.

Lệnh ACCEPT cũ chưa có xác nhận mới vẫn bị409 khi thiếu verified time. Để PM đổi ý định sau lệnh đã bị từ chối: GET lại item + effective submission, đọc preflight, PM xác nhận rồi tạo **key mới** với body mới và item version hiện hành; không sửa body dưới key cũ. Nếu mất response, replay request cũ trước, tránh tạo quyết định lặp.

## Phạm vi hợp lệ và các guard giữ nguyên

Chỉ FORMAL_REPAIR/NORMAL có proposal/approval/hash/checklist khớp và current binding/assignment đúng Crew; không áp FastTrack, TemporarySafety hay FIELD đo riêng. START và FINISH phải tồn tại thật, được signed admission tiếp nhận, exact origin/effect/hash/actor/task/item/assignment; FINISH trỏ START hiện hành. Reader xác minh chữ ký nguồn, manifest và payload/binding đã lưu cùng durable admission, không chỉ xem row Uncertain. DATA handover giữ original Crew và actual importer riêng; người nhập hộ không trở thành người sửa.

Current attempt phải performed=true, Uncertain và thời gian snapshot null, đúng effective intake link/submission/root/revision/hash; không có revision mới hơn. START/FINISH thiếu hoặc mâu thuẫn, binding đổi/assignment hết hiệu lực, source hash khác, task không ở trạng thái chờ review → chặn. Trạng thái còn lại vẫn theo workflow, không regrant quyền thực thi.

AFTER phải mới, VERIFIED, đúng project/task/assignment/purpose/checklist `POST_REPAIR_CAPTURE`, captureOrigin/evidenceLink/file/version/checksum khớp. Các missing reason độc lập của hồ sơ không được bỏ qua; final payload/capture/location/measurements phải đủ theo guard hiện hành. BEFORE/reuse vẫn là BEFORE, không đổi thành AFTER. Giữ pre-execution assessment identity/hash/firstStart; không nâng mọi assessment incomplete thành ready.

Với nhánh mới, **chỉ kiểm tính nhất quán khai báo**: finish.ClaimedAt không trước start.ClaimedAt; khai báo không sau lúc server nhận chính event; server nhận START → FINISH → submission theo thứ tự. AFTER.CapturedAt không null, không trước FINISH.ClaimedAt, không sau giờ UTC server review; đúng checklist/lineage. Không lấy UploadedAt làm bằng chứng ảnh chụp sau sửa. PM chủ động xác nhận quan hệ chứng cứ AFTER; mọi thời gian điện thoại vẫn là claim. Không đặt tolerance hoặc tự chỉnh timestamp. Nhánh online/verified-time giữ kiểm AFTER theo VerifiedOriginalAt cũ.

## Đọc lại sau F5/phiên mới

GET hiện có, quyền giữ nguyên:

| Nguồn | Field |
|---|---|
| API-080 GET `/projects/{projectId}/field-inspection-tasks/{taskId}` cho Crew đang có assignment/binding | `repairContext.executionTime.normalOfflineReview` |
| GET `/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` cho PM/Sup theo quyền hiện hành | `executionTime.normalOfflineReview` |
| GET item + `/history` | `item.executionTime.normalOfflineReview`; từng `attemptReviews[].normalOfflineAcceptance` giữ snapshot lịch sử |

```json
{
  "eligible":true,
  "missingReasons":[],
  "currentDecision":null
}
```

`eligible` là **preflight dữ liệu** cho nhánh căn cứ mới, không thay quyền actor/If-Match và không tự ACCEPT. Write luôn kiểm lại. Không đủ điều kiện: false và code thật trong missingReasons. Sau ACCEPT: eligible false (`normal_offline_review_not_pending`), `currentDecision` trả basis, PM/role/project trách nhiệm, ReviewedAt server, reason/xác nhận, item/task/binding/assignment, attempt/intake/effective submission revision/hash, START/FINISH origin/effect/hash, admission IDs/actual importer/original Crew và evidence link/file/version/checksum. `originalTimeVerified:false` luôn cho policy này.

`currentDecision` chỉ là PM review hiện hành trên đúng attempt/submission và state Reviewed/Confirmed. Sau supplement clear current review, hoặc correction/reopen mất hiệu lực kết quả, không gắn quyết định cũ thành quyết định của revision mới. History/dossier vẫn giữ quyết định cũ và ID nguồn của nó. Không lấy warning intake bất biến làm trạng thái hiện tại. Task repairContext có thể null khi binding/assignment/quyền không hợp lệ; optional mới có thể omit/null trên receipt/legacy.

`executionTime.start/finish.verifiedOriginalAt`, `attempt.startedAt/finishedAt` vẫn null khi nguồn signed chưa verified; provenance vẫn UNCERTAIN. `reconciliationAvailability:NO_SUPPORTED_PROOF_SOURCE` là về **proof thời gian**, không mâu thuẫn với `normalOfflineReview.eligible:true` về **xác nhận kết quả**. `repairContext.attempt.review` giữ PM review của submission, `finalDecision` là quyết định cuối riêng. Không gọi `eligible:true` là READY để thi công/FastTrack.

## Review lưu ở đâu, không migration

Dùng cột JSON **đã có** `RepairAttemptReview.AssessmentFactsJson`, key tùy chọn `normalOfflineAcceptance` chứa snapshot versioned. Review, FIELD review, audit, receipt, item/task state, clock quyết định được ghi chung transaction/idempotency hiện hành. Không thêm entity/cột/schema, không backfill review cũ thành Offline acceptance. Chỉ review mới chứa căn cứ mới; old JSON không key vẫn đọc null.

Domain có `ReviewNormalOffline` tường minh, chỉ NORMAL và đúng context attempt/evidence; `Review` cũ không bị bỏ điều kiện time. Không EF gán giả giờ/provenance. Snapshot START/FINISH/attempt/submission/signed payload/hash không bị sửa. Review evidence snapshot pin file version/checksum; dossier export mới mang căn cứ và `originalTimeVerified:false`, không xuất thời gian thực hiện thành verified. Export cũ bất biến, tải vẫn kiểm quyền hiện hành.

FinishedDataSync không được tạo từ ClaimedAt, sync, upload, PM review hoặc Supervisor final; original time thiếu thì deadline/lateness tương ứng vẫn UNKNOWN/null. PM review deadline cũ giữ originalDueAt, chỉ complete theo quyết định. SupervisorFinalConfirmation tạo theo lúc PM quyết định như workflow hiện hành; đây là clock quyết định, không phải clock thời gian thi công. Không thay FastTrack window/first-start.

## Mã lỗi FE cần xử lý

| HTTP | Code | Cách xử lý |
|---|---|---|
| 400 | `validation_error` | Input mới sai basis/xác nhận/reason/decision; sửa form, không gửi timestamp xác minh |
| 401 | `unauthorized` | Đăng nhập lại theo luồng hiện hành |
| 403 | `csrf_failed`, `access_forbidden`, `current_review_assignee_required` hoặc guard scope hiện hành | CSRF/actor/duty/project không hợp lệ; không retry đổi role |
| 404 | `not_found` | Resource không khớp project/package/item/task |
| 428 | `precondition_required` | Thiếu Idempotency-Key/If-Match |
| 409 | `repair_review_source_insufficient` | ACCEPT cũ thiếu nguồn, hoặc các nguồn capture/readiness chưa đủ; GET lại diagnostics |
| 409 | `normal_offline_review_not_applicable`, `normal_offline_review_not_pending` | Không đúng NORMAL đang chờ review; không tự áp ngoại lệ |
| 409 | `normal_offline_execution_source_required`, `normal_offline_signed_source_required`, `normal_offline_time_declaration_conflict` | Thiếu/mâu thuẫn execution/admission/claim; yêu cầu đối soát nguồn, không tạo FINISH giả |
| 409 | `normal_plan_not_approved`, `repair_binding_not_current`, `submission_lineage_conflict`, `invalid_state_transition` | Scope/lifecycle/version nguồn thay đổi; GET và xác nhận lại đúng hồ sơ |
| 409 | `repair_review_evidence_source_conflict`, `repair_review_after_evidence_required`, `evidence_pending` hoặc guard evidence hiện hành | Bổ sung đúng chứng cứ/đợi VERIFIED, không thay giờ để né kiểm |
| 409 | `concurrency_conflict`, `idempotency_key_reused` | Tải lại item để PM quyết định ý định mới; không sửa request cũ cùng key |

Mọi error theo ProblemDetails hiện hành có correlationId. `missingReasons` là preflight nguồn, không dump payload ký, credential hoặc thông tin ngoài quyền.

## Luồng hồ sơ đã nộp trước bản sửa

Không yêu cầu Crew tạo lại FINISH/attempt/upload ảnh hợp lệ. Mobile GET API-080, Web PM GET item/history và đúng effective submission; giữ file đã VERIFIED. Khi resource đủ điều kiện, PM kiểm hồ sơ rồi gửi command có xác nhận mới. Đọc lại review mới theo đúng attempt/submission; Supervisor GET item/version mới và POST item `/final-confirmation` với reason/Idempotency-Key/If-Match theo contract hiện hành. PM ACCEPT → Reviewed, nghĩa vụ chưa resolve; Supervisor final hợp lệ → Confirmed/resolve. Nếu yêu cầu bổ sung, revision mới cần review riêng, không mang ACCEPT cũ sang.

## Runtime và giới hạn

Không dùng container label6579f tìm ở lượt trước làm mặc định máy Tùng đang gọi. Chưa có URL app/instance/project thực tế được đối chiếu; không rebuild/restart/migrate/seed stack dùng chung. Source Git mới không đồng nghĩa runtime đã cập nhật. Khi xác định đúng stack local: build từ SHA bàn giao có revision label, dùng Compose/env hiện có, giữ SQL/MinIO/Mailpit, DB/volume/image cũ; chỉ thay API sau khi đọc pending migration thật. Đợt này không thêm migration, nhưng không suy stack rất cũ đã đủ schema; nếu pending cũ phải backup/VERIFYONLY/restore rehearsal trong tác vụ cập nhật riêng. Không init/seeder/reset/down-v.

Không SSH/server hoặc push deploy; GitHub CI không polling.

## Bằng chứng CURRENT_VERIFIED trên bản cuối

Lượt HTTP `CloseoutNormalJourneyHttpTests` cuối: **7 PASS / 0 FAIL / 0 SKIP**. Mỗi ca có SQL riêng; các ca signed Offline có MinIO riêng. START/FINISH qua admission thật, AFTER qua create → part URL → PUT MinIO → complete → production verification → VERIFIED → tải byte khớp. Review/final dùng HTTP auth/DI thật; không chèn proof thời gian SQL để làm ACCEPT. Direct sync và DATA handover đều qua PM ACCEPT201, replay200, Supervisor final201. Kiểm supplement cùng attempt/revision mới, concurrent cùng key, khác body, stale version, CSRF/role, fresh Crew session, mất quyền và correction/readback/history/dossier. PDF thật được render/lưu/tải, byte/manifest cũ giữ nguyên sau correction. Online NORMAL hồi quy dùng storage fixture như trước; không gọi đó là online MinIO happy path mới.

Các kiểm thử trước đã phát hiện lỗi LINQ `IsResolved` không được map; đã sửa bằng hai FK resolution được map. Lượt ghép fixture từng fail ở upload/export do SQL queue dùng chung nhưng MinIO theo ca; đã sửa cách ly SQL theo từng ca, không sửa worker, tăng timeout hay giảm assertion. Lượt test compile/helper và các lượt fail cũ không được tính thành PASS; log còn giữ ngoài repo.

Ảnh/file chưa VERIFIED, thiếu AFTER, claim ảnh trước FINISH →409 và không tạo ACCEPT. Domain kiểm sai item/attempt/task/assignment/Crew và chặn FastTrack với căn cứ này. SQL còn chặn sửa retained hash bằng invariant append-only. Chưa tạo một ma trận HTTP mới riêng cho mọi biến thể corruption START/FINISH/hash; không tuyên bố phủ hết mọi dữ liệu SQL hỏng. Guard nguồn/ký/hash và authority vẫn được giữ và rà source.

Ví dụ response HTTP201 thật (ID chỉ thuộc fixture cô lập, không dùng để gọi app):

```json
{
  "reviewId": "fd319f01-4bb4-4489-8909-d0fb961722aa",
  "itemId": "2eca21ba-97c4-4a0c-9b73-1661c0b7b2b8",
  "submissionId": "2d7c0f86-d30a-4e83-a7bc-30ef27556e2b",
  "decision": "ACCEPT",
  "receiptActivation": "NOT_APPLICABLE"
}
```

Trích `executionTime.normalOfflineReview.currentDecision` sau F5/phiên mới (các field provenance/evidence đầy đủ theo OpenAPI, không phải DTO rút gọn mới):

```json
{
  "reviewId": "fd319f01-4bb4-4489-8909-d0fb961722aa",
  "basis": "NORMAL_OFFLINE_EVIDENCE_V1",
  "actorId": "a0f2a32f-5767-4a33-af72-d0eff052fb44",
  "role": "ProjectManager",
  "responsibilityProjectId": "7f1a1eab-8630-445d-9a2f-8cd2a619936b",
  "reviewedAt": "2026-11-30T08:03:25.4530754+00:00",
  "attemptId": "0910e7b4-2ff5-41a8-97f1-da52acf81d98",
  "submissionId": "2d7c0f86-d30a-4e83-a7bc-30ef27556e2b",
  "submissionRevision": 2,
  "originalCrewId": "fb638c12-7fb2-4225-807a-447b6a5afbb9",
  "startImporterId": "fb638c12-7fb2-4225-807a-447b6a5afbb9",
  "finishImporterId": "fb638c12-7fb2-4225-807a-447b6a5afbb9",
  "originalTimeVerified": false
}
```

Ở cùng response: `start.verifiedOriginalAt:null`, `finish.verifiedOriginalAt:null`, `attempt.startedAt:null`, `attempt.finishedAt:null`, `timeProvenance:"UNCERTAIN"`, `syncClockId:null`. History giữ snapshot có reviewId và đúng submission; correction/reopen làm currentDecision null. Không khẳng định compliance deadline từ các claim.

Các nhóm kiểm được ghi riêng, không cộng các lượt trùng:

| Lượt | Kết quả |
|---|---|
| Unit domain/model/selector/resource-pin/contract | Lượt đầu94 PASS/1 FAIL; fixture FT thiếu authorization đã sửa; chạy lại2/2 PASS. 95 identity đã có kết quả đạt sau đối soát, không phải97 ca mới |
| API ghép Swagger41 + admission7 + journey7 trước sửa fixture |53 PASS/2 FAIL; hai fail journey đã được chạy lại cả class7/7 trên bản cuối. 55 identity tập trung có kết quả đạt, không phải60 ca mới |
| SQL repair/offline |28 PASS/0 FAIL/0 SKIP (`H5OfflineRepairSqlTests` + `H4RepairExecutionSqlTests`); storage của SQL fixture là mock, không thay bằng chứng MinIO của HTTP |
| SDK/Release/analyzer |10.0.401, build không tắt analyzer;0 error, còn warning của repo |
| Swagger/source excerpts |41/41 PASS trong nhóm trên; operation/parameter limits giữ320/250; source evidence cập nhật đúng nguồn |
| Discovery |Manifest khớp compiled discovery1.818 identity; không đổi identity SQL; không sửa gate/whitelist/workflow |

Không chạy full API/SQL lanes hoặc full CI local. Chưa kiểm app Mobile/Web UI, instance/DB của Tùng hoặc server. Chưa có bằng chứng URL/stack Mobile trỏ vào container đã phát hiện. Container cũ quan sát được ở trạng thái exited, revision label `6579f247295cafb8b3d72fdbe5999b5e6f439f3c`, image `sha256:ddf7101cbc3540dbdd2d189372024c8867dc932b6db43c615f8016ac539b365d`; **không cập nhật và không gọi đó là runtime Mobile**. Không seed/reset/migrate dữ liệu dùng chung.

Các lệnh tập trung (đều Release, no-restore, `-m:1 -nr:false -p:UseSharedCompilation=false`, analyzer mặc định):

- `dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --filter FullyQualifiedName~CloseoutNormalJourneyHttpTests` (owned SQL/MinIO).
- Nhóm API trước: filter `ManualSwaggerContractTests|H4RepairExecutionHttpAdmissionTests|CloseoutNormalJourneyHttpTests`.
- Unit: filter `H4RepairFoundationTests|H4RepairContractBoundaryTests|H5OfflinePersistenceModelTests|H5OfflineRepairSelectorTests|H5OfflineRepairResourcePinTests`; chạy lại theory `ExplicitOfflineReviewIsNormalOnlyAndNeverVerifiesAttemptTime` sau sửa fixture.
- SQL: filter `H5OfflineRepairSqlTests|H4RepairExecutionSqlTests` trên IntegrationTests.
- `tests/CI/Verify-TestResults.ps1` trên các TRX đạt, `Verify-LaneDiscovery.ps1`, scoped `dotnet format --verify-no-changes --no-restore --include ...`, docs/agent gates và `git diff --check`.

Source delivery dùng link commit ghim SHA ở tin bàn giao, không suy SHA từ runtime. Không có migration mới. GitHub CI tự chạy sau push, chưa theo dõi/chưa xác nhận; không phải nghiệm thu FE.

## Tin Zalo sẵn gửi

> Đã triển khai căn cứ PM xác nhận kết quả NORMAL Offline theo chính sách mới, không xác minh giờ điện thoại. Mobile giữ FINISH/attempt/ảnh đã nộp; mở lại API-080 lấy executionTime và normalOfflineReview. Web PM lấy effective submission cùng item version, kiểm hồ sơ rồi chủ động gửi normalOfflineAcceptance với basis NORMAL_OFFLINE_EVIDENCE_V1, ba xác nhận true và lý do rõ qua endpoint attempts/reviews hiện có. ACCEPT cũ không có xác nhận vẫn giữ guard.
>
> Sau PM ACCEPT, GET/phiên mới đọc được căn cứ, người quyết định và nguồn chứng cứ đúng attempt/revision. Supervisor vẫn xác nhận cuối NORMAL riêng mới resolve nghĩa vụ. Giờ gốc, snapshot attempt và deadline đồng bộ vẫn UNKNOWN/null khi chưa có proof; không tạo FINISH mới hoặc lấy giờ review làm giờ sửa xong. Nếu supplement/correction thì kiểm lại đúng revision, history giữ nguồn cũ.
>
> Contract và JSON ở handoff ghim SHA; source mới chưa được chứng minh đang chạy trên instance app gọi. Cần đối chiếu đúng URL/stack/revision trước khi retest hồ sơ thực tế. Chưa tự cập nhật runtime hoặc sửa dữ liệu của app, chưa gửi tin cho ai.
