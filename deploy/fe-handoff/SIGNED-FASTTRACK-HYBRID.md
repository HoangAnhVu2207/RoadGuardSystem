# Signed FastTrack — Hybrid và giới hạn thời gian

**Cập nhật 2026-12-07:** [Policy nghiệm thu kết quả Full Signed](FAST-TRACK-OFFLINE-EVIDENCE-ACCEPTANCE.md) bổ sung đường PM review tường minh và readback/history cho hồ sơ đủ nguồn. Những câu dưới đây nói “chưa có đường recovery/ACCEPT Full Signed” mô tả checkpoint 2026-12-06 và **ACCEPT mặc định không có policy mới**. Giới hạn không xác minh được giờ gốc vẫn giữ nguyên. Không lấy tài liệu lịch sử này để bỏ qua hướng dẫn mới.

Ngày quyết định owner: 2026-12-06. Quyết định mới trong task này, không phải khẳng định tài liệu lịch sử đã cho phép. Base `a0a933a2965469579b5d3a814a5d46fe22137386`. Không migration, không thay guard ghi, không cập nhật Ubuntu hoặc dữ liệu app. Android report `Offline.md` là bằng chứng do Mobile cung cấp; không xác minh binary `4484d55` trong lượt này.

## Luồng được hỗ trợ

| Luồng | PM ACCEPT | Giới hạn |
|---|---|---|
| FT Hybrid: signed assessment → START online → FINISH online → AFTER VERIFIED → submission/attempt → review | Có, khi mọi guard hiện hành đạt | Online timestamp là sự kiện server ghi nhận theo contract, không chứng minh hiện diện/thực hiện vật lý ngoài hệ thống |
| FT START/FINISH signed offline | Không nếu thiếu thời gian gốc đã xác minh | COMMITTED/REPLAYED + durable ACK chỉ chứng minh lưu bền vững; không phải nghiệm thu |
| NORMAL signed offline | Theo `NORMAL_OFFLINE_EVIDENCE_V1` hiện hành | PM đánh giá chứng cứ có xác nhận rõ; Supervisor final riêng. Không áp ngoại lệ này cho FT |

Time Anchor chỉ là server observation + ước tính có điều kiện. `CONSISTENT_UNDER_ASSUMPTIONS`, signature/hash/device/boot count, EXIF, claimed time, receipt/upload/review time không trở thành VerifiedOriginalAt. Không có producer chứng thực độc lập hoặc endpoint PM nhập giờ verified cho full-offline FT. Không hiển thị "đang đối soát" như một workflow đã tồn tại.

## Readback dùng lại, không có endpoint mới

Crew hiện hành: **API-080** `GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}` → `repairContext.executionTime`.

PM có quyền: `GET /api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` → `executionTime` (history dùng item cùng projection). Giữ current authority/project/assignment/binding; không mở lịch sử PM cho Crew. API-080 `version`/ETag là task; `repairContext.itemVersion` mới dùng cho command repair. ETag history không thay item version.

Ví dụ các fragment readback FT; ID và UTC time phải lấy từ response thực, không sao chép mẫu làm lệnh:

```json
{
  "executionTime": {
    "start": {
      "effectId": "<start effect UUID>", "originId": "<client origin UUID>",
      "originalActorId": "<Crew UUID>", "contentHash": "<canonical SHA256>",
      "claimedAt": "2026-12-06T03:00:00Z",
      "serverReceivedAt": "2026-12-06T03:10:00Z",
      "verifiedOriginalAt": null, "timeProvenance": "UNCERTAIN",
      "sync": { "state": "COMMITTED", "durableAcknowledgment": true }
    },
    "missingReasons": ["START_ORIGINAL_TIME_UNVERIFIED", "FINISH_ORIGINAL_TIME_UNVERIFIED", "ATTEMPT_TIME_UNVERIFIED"],
    "reconciliationAvailability": "NO_SUPPORTED_PROOF_SOURCE",
    "fastTrack": {
      "supportedWorkflow": "HYBRID", "timeReadiness": "INCOMPLETE",
      "authorizationId": "<pinned authorization UUID>",
      "originalVerifiedStart": "2026-12-06T02:00:00Z",
      "executionExpiresAt": "2026-12-07T02:00:00Z",
      "windowState": "OPEN", "serverNow": "2026-12-06T03:12:00Z"
    }
  }
}
```

`finish` có cấu trúc thời gian như start. `attempt` pin attemptId/effectiveSubmissionId và thời gian vật lý của attempt; không lấy từ revision khác. `sync` chỉ xuất hiện khi có kết quả signed durable cùng project/effect/origin/actor/task/assignment/hash. `state` là COMMITTED hoặc REPLAYED được lưu; online không có sync fact. Trước khi sync thành công, dùng batch/admission readback hiện hành cho trạng thái chờ/lỗi. `timeAssessment` nếu có vẫn giữ estimate và `originalTimeVerified: false`.

FT không có `normalOfflineReview`. NORMAL giữ nguyên field này. `fastTrack` chỉ thêm vào FT. Thiếu binding hợp lệ có thể không có executionTime; không suy thành READY. `windowState`: UNPROVEN/NOT_YET_OPEN/OPEN/EXPIRED dựa đúng authorization đã pin và `serverNow`; không phải eligibility hoặc cấp thêm window. Lấy thời gian còn lại từ expiresAt/serverNow, server kiểm lại khi ghi. `TIME_SOURCES_ESTABLISHED` chỉ là không còn missingReasons thời gian, **không phải REVIEW_READY**, không thay evidence/readiness/coverage/policy/current authority. GET không ghi/audit hay tạo authorization mới.

Missing reasons: START_NOT_RECORDED, FINISH_NOT_RECORDED, START_ORIGINAL_TIME_UNVERIFIED, FINISH_ORIGINAL_TIME_UNVERIFIED, EXECUTION_SOURCE_MISMATCH, EXECUTION_TIME_ORDER_INVALID, ATTEMPT_SOURCE_MISMATCH, ATTEMPT_TIME_UNVERIFIED, ATTEMPT_EXECUTION_TIME_MISMATCH. `reconciliationAvailability`: NOT_REQUIRED/NO_SUPPORTED_PROOF_SOURCE/SOURCE_NOT_READY; không phải trạng thái persisted.

## Hybrid cho thao tác chưa xảy ra

1. Đăng ký device, lấy snapshot và đồng bộ REPAIR_ASSESSMENT theo protocol signed hiện hành. ACK chưa phải quyền bắt đầu; gọi eligibility hiện hành, kiểm quyền/nguồn/coverage/policy/window.
2. Ngay khi Crew thực sự bắt đầu: `POST .../repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/execution-start`, body `{ "originId":"<new UUID>", "fieldFirstStartId":"<original FIELD first-start>", "claimedAt":"<actual client UTC>", "assessmentId":"<committed assessment effect UUID>" }`.
3. Khi thực sự kết thúc: POST cùng prefix `/execution-finish`, body `{ "originId":"<new UUID>", "executionStartId":"<returned start id>", "claimedAt":"<actual client UTC>" }`. Online responses 201, verifiedOriginalAt server timestamp và provenance theo endpoint hiện hành.
4. Upload AFTER đúng project/task/purpose/owner qua uploads → signed storage PUT → complete → VERIFIED. Không sửa URL đã ký. Nộp FIELD REPAIR_CLAIM rồi POST prefix `/attempts` với fieldSubmissionId, expectedContentHash, executionFinishId.
5. PM POST prefix `/attempts/reviews` với `{ "fieldSubmissionId":"<effective submission UUID>", "decision":"ACCEPT", "reason":"<review reason>" }`. 201 (replay 200) không thay bước final confirmation theo lifecycle hiện hành.

Repair POST dùng Idempotency-Key và strong If-Match của **item**, tải version mới sau mutation. FIELD command dùng task version. Mobile Bearer; PM Web cookie theo opt-in hiện hành + X-CSRF-TOKEN cho POST. Không đổi transport/signature/receipt contract. Mất response: đọc origin/receipt/resource rồi retry đúng key/body; không tạo origin mới để thay sự kiện cũ.

## Hồ sơ full-offline đã COMMITTED

Giữ nguyên event, hash, receipt, evidence, submission và audit. PM ACCEPT vẫn 409 `repair_review_source_insufficient` nếu thiếu thời gian; gửi normalOfflineAcceptance cho FT trả 409 `normal_offline_review_not_applicable`. Diagnostics lấy từ GET, không parse message lỗi. UI: **“Đã đồng bộ hồ sơ; thời điểm thực hiện chưa được xác minh nên chưa đủ điều kiện nghiệm thu FastTrack.”** Không lấy HTTP 200 batch/ACK làm “Hoàn tất/Đã nghiệm thu”.

Có thể đọc/đối soát receipt hiện hành và PM SUPPLEMENT theo state/guard thực tế; SUPPLEMENT không chứng thực thời gian và không chữa thiếu thời gian của attempt. Source `RepairWork.Cancel` cấm cancel Submitted/Reviewed/Confirmed/CorrectionRequired; normal successor yêu cầu Cancelled/CorrectionRequired cùng nguồn hợp lệ. Vì vậy không bàn giao recovery đổi mode/reset/cancel tùy ý cho FT Submitted chưa ACCEPT. Chưa có đường chốt hồ sơ tồn thiếu giờ đã được duyệt; cần quyết định nghiệp vụ/trust producer riêng. Không gửi START/FINISH online mới giả giờ cũ, không kéo dài original window hoặc tạo authorization để né guard.

## Kiểm chứng

### Công cụ fixture persistent hiện có

`scripts/Mobile-SignedFixture.ps1 -Action Journey -StateDirectory <private owned directory> -ApiPort <API port recorded by Start> -StoragePort <storage port recorded by Start> -CaseSet <new bounded name>`.

Chạy Start trên source mới để build đúng API/tool chỉ trong stack do công cụ sở hữu trước, không trỏ sang stack app dùng chung hoặc DB có sẵn. Journey tạo hai case riêng `<name>:hybrid`/`<name>:full-signed`; không dùng case đã prepare cho Mobile. Cùng tên giữ journal/key/body/receipt; không reset DB. Nếu thiếu response/đã lỗi, xem readback và private journal, không xóa origin để retry khác nội dung. Dùng tên mới để có một bộ độc lập; bộ cũ giữ nguyên lịch sử.

Manifest công khai chỉ chứa ID và checks, không chứa key/credential/signed URL. Credential và key CLI nằm trong state/progress riêng ngoài Git; app giữ private key riêng của app. `Smoke` cũ chỉ chứng minh hai visitObservation và FT START; **không** coi là full FT ACCEPT. `Journey` mới kiểm signed assessment → online START/FINISH → actual AFTER upload/VERIFIED → intake → PM ACCEPT/replay và đối chứng full-signed → 409; kết quả ghi `HYBRID_ACCEPTED`/`FULL_SIGNED_BLOCKED`. HTTP status review mới là 201, replay thành công 200. Hybrid cuối là Reviewed, chưa final confirmation/đóng nghĩa vụ. Đọc eligibility mới trước thi công, không dựa manifest cũ để kéo dài window.

### Kết quả thực thi 2026-12-06

`CURRENT_VERIFIED` trên base + diff của commit chứa tài liệu này. Không có migration/model change. Không chạy full API/SQL CI. Các lượt dưới có trùng identity, không cộng thành tổng test mới:

| Lượt | Kết quả thực tế | Xử lý/giới hạn |
|---|---|---|
| API focused (ND01 + toàn class ManualSwagger + anchor + hai FIELD observations) | 45 pass / 3 fail / 0 skip, 48 ca | 40 Swagger pass, hai ND01 cũ pass, hai FIELD pass, anchor pass. Ba failure được sửa và kiểm lại bên dưới; không gọi lượt này PASS |
| Swagger kiểm lại | 1 pass cho CrewTaskBootstrapDocumentsSeparateItemVersionWithoutChangingTaskVersion | Giữ exact set, bổ sung fastTrack/sync và enum/nullability; không giảm assertion. Lượt cùng file TRX còn hai journey đang debug nên không gọi toàn file PASS |
| Journey cuối (ND01 mới và NORMAL signed/anchored, direct + handover) | **6 pass / 0 fail / 0 skip**, TRX gate pass | SQL + MinIO thật, HTTP in-process TestServer qua auth/DI. FT full-signed anchored giữ UNCERTAIN/null và 409; FT Hybrid ACCEPT 201, replay 200/body không đổi; quyền Crew lạ bị 403, Supervisor task read không lộ Crew context, fresh Crew session đọc đúng; GET/review từ chối không đổi audit/receipt/item version |
| SQL ND01 + H5OfflineRepair | **24 pass / 0 fail / 0 skip**, TRX gate pass | Original expiry, backdate/future, membership/assignment/device/project, source/policy/coverage và replay guards |
| Unit OfflineTimeEvaluator + H4RepairContractBoundary | **43 pass / 0 fail / 0 skip**, TRX gate pass | Sai/mất continuity, monotonic/claimed time không trở thành verified, contract/domain guard |
| Tooling | Build/analyzer API tests và MobileFixture đạt; format solution, diff check, 12 lane-gate fixtures đạt | Warnings hiện có không được báo là zero-warning. 2.522 source excerpts còn khớp; discovery 254 classes; bốn ND01 identities từ TRX thật khớp manifest lane 9, toàn manifest 1.846 identity không trùng. Không tuyên bố reconciliation đủ 9 lane trên revision mới |

Các lượt debug ban đầu có failure test-harness đã được chẩn đoán: snapshot cũ sau assessment, nhầm prefix route, Supervisor repairContext null theo quyền hiện hành, wire SERVER_ONLINE của write khác VERIFIED_ONLINE của diagnostics, status review mới 201/replay 200 và state Submitted/Reviewed. Ca NORMAL export lỗi local `export_font_unavailable` do thiếu RG_TEST_UNICODE_FONT; chạy lại bốn ca với font Unicode sẵn có theo cấu hình test đã đạt. Không sửa production để chiều các lỗi test này, không nới assertion/gate.

**HTTP qua TCP thật, SQL và MinIO persistent riêng đã đạt hai ca** (không dùng task của app):

| Ca | Kết quả |
|---|---|
| Hybrid task `c076673a-c050-4188-9545-7eedde225359`, item `a87b1ffc-c84c-493f-b8aa-59b638c1200e` | Signed assessment sync 200/durable; START 201; FINISH 201; AFTER upload 201 → actual signed PUT → complete 202 → verifier VERIFIED; FIELD submission 201; attempt 201; PM ACCEPT 201, replay 200 cùng reviewId; GET Reviewed |
| Full-signed task `1d385905-a2d9-48cf-b2cc-575ddea87bc0`, item `ceebbd92-46e3-4094-9257-0c5e07462aa4` | Assessment/START/FINISH sync 200/durable; AFTER thật VERIFIED, submission/attempt 201; PM ACCEPT **409 repair_review_source_insufficient**, retry vẫn 409; GET Submitted và timeReadiness INCOMPLETE |

Stack do công cụ tạo riêng cho kiểm TCP: API host `http://127.0.0.1:18204/api/v1`, Android Emulator `http://10.0.2.2:18204/api/v1`, signed storage authority `http://10.0.2.2:19204`. Máy host của công cụ kiểm storage qua kết nối được hỗ trợ mà giữ nguyên URL đã ký; không sửa hostname/query sau ký. Đây không phải URL Ubuntu hoặc cấu hình mặc định của app. Manifest/checks và credential riêng ở thư mục evidence ngoài Git, có thể cung cấp riêng.

Image TCP kiểm là `sha256:2568b09aa10c271f180fa9fe1b1cb6065ed663c4647d01837e7d9fe276eeab29`; build label là parent `a0a933a2965469579b5d3a814a5d46fe22137386` cộng source-tree fingerprint `3c4a5c62f12eff491057dbcd738fed351abc38cd896504775c454af2c4e8fec4` của **source production/tool cuối đang review**. Script đối chiếu label/tree trước Journey, từ chối binary cũ; không gọi image này là SHA commit mới sau push. Stack fixture Android cũ không bị reset/tiêu thụ; DB riêng mới và dữ liệu kiểm được giữ lại.

Hai self-review pass: (1) contract/lineage/current authority/không có đường nâng trust hoặc reset giờ; sửa lỗi test và xác minh producer/consumer thật; (2) rà toàn diff, scope OpenAPI chỉ component liên quan (paths/security không đổi, không import Probe), không migration/workflow/secrets và bảo toàn WIP. External review chưa thực hiện. Không SSH, deploy hoặc đổi Ubuntu trong task này.

Giới hạn: không kiểm Android/UI thật, không xác minh runtime Mobile báo 4484d55, không có producer xác minh giờ gốc full-offline FT, không có recovery nghiệp vụ mới cho hồ sơ tồn. Evidence backend/local không phải nghiệm thu Mobile. CI trên SHA mới chưa đọc: **Đã push; chưa xác nhận CI mới** chỉ áp dụng sau khi xác minh push thành công.
