# NORMAL Offline: thời gian sửa chữa và readback

> HISTORICAL policy checkpoint: owner đã chốt căn cứ PM xác nhận kết quả ngày2026-11-30. Đọc [NORMAL-OFFLINE-EVIDENCE-ACCEPTANCE](NORMAL-OFFLINE-EVIDENCE-ACCEPTANCE.md) cho command mới; mọi giới hạn xác minh giờ gốc trong tài liệu này vẫn áp dụng.

Ngày 2026-11-30; base `074ee5984d23909ede7f93cbd2ae27afad000d51`. Phạm vi owner e7977a9e. `CURRENT_VERIFIED` là source/BE trên fixture SQL cô lập; không phải hồ sơ thực tế hoặc nghiệm thu Mobile.

## Kết luận và khoảng thiếu còn lại

Đã tái hiện bằng HTTP thật qua auth/DI với SQL và MinIO test riêng: NORMAL được proposal/approval/assign → Crew nhận/bắt đầu FIELD → signed repair assessment/START/FINISH được durable ACK → upload AFTER/complete/worker xác minh VERIFIED → FIELD submission và attempt được tiếp nhận → PM ACCEPT bị `409 repair_review_source_insufficient`.

Trong fixture, nguồn ảnh, capture/assignment/binding, effective submission và hash hợp lệ; điều kiện time bị chặn là `RepairAttempt.FinishedAt == null`, FINISH `VerifiedOriginalAt == null`, provenance `Uncertain`. START cũng chưa có giờ gốc xác minh; domain `RepairItem.Review` còn kiểm riêng provenance/StartedAt/FinishedAt. Không thể chỉ cập nhật một projection FINISH để hoàn tất review. Chưa có task/package/submission/correlation và phiên bản backend của hồ sơ lỗi thực tế, nên **không kết luận mọi 409 này đều do thời gian**.

`OfflineOriginTimeVerification` có model/persistence nhưng chưa có producer hoặc consumer nghiệp vụ trong production. Trigger scope đòi đúng binding/canonical origin/effect/hash/actor và một source server vốn đã có verified time. Với `REPAIR_FINISH_SERVER_ORIGIN`, source phải chính là effect FINISH ấy và `f.VerifiedOriginalAt == OriginalOccurredAtUtc`. Đây không phải nguồn độc lập có thể xác minh một FINISH hoàn toàn Offline chưa biết giờ. Model cũng không có source riêng cho repair execution START. Không chèn SQL proof, giả PM attestation thành server origin hoặc mở API nhận timestamp/Verified=true.

`POST /projects/{projectId}/offline/starts/reconcile` hiện là FIELD_START/persisted batch workflow; **không dùng để xác minh repair execution START/FINISH**. Việc FIELD đã bắt đầu online không chứng minh đúng thời điểm Crew bắt đầu/kết thúc sửa chữa.

### Cần owner chốt trước khi khép kín NORMAL Offline

Hai hướng **PROPOSED**, chưa triển khai quyền/lifecycle mới:

1. Nguồn thời gian độc lập thực sự, kiểm được trên server, pin chính xác project/item/task/binding/assignment/original actor/origin/effect/hash, đủ chứng minh cả START và FINISH. Phải chốt nguồn, mức chứng minh (instant hay khoảng), adapter và actor có quyền đối soát. Khi có nguồn, thiết kế proof append/audit và effective facts cho cả attempt đã nộp trước đó; không ghi đè payload/attempt/receipt hoặc lấy lúc đối soát làm giờ gốc. Clock chỉ dùng original time đã chứng minh, không gia hạn.
2. Chính sách PM xác nhận nghiệp vụ riêng cho hồ sơ chưa xác minh giờ gốc. Cần quyết định rõ điều kiện, quyền, mức chứng cứ, trách nhiệm và deadline khi original time vẫn UNKNOWN. Đây không phải `VerifiedOffline` và không được tự bypass guard ACCEPT hiện hành.

Hiện chưa có đường supported để PM nghiệm thu trọn luồng một attempt có thời gian Uncertain. Không gửi execution-finish online lần nữa để tạo một FINISH giả; không tự tạo attempt mới/bổ sung chỉ để thay thời gian. Giữ hồ sơ đã ACK, chờ chính sách/nguồn hợp lệ; review SUPPLEMENT không tự xác minh thời gian.

## Phần mới: GET diagnostics, không đổi lệnh ghi

Không endpoint mới. Chỉ bổ sung readback cho **NORMAL**, giữ Fast Track và guard hiện hành:

| Người đọc | API dưới `/api/v1` | Field |
|---|---|---|
| Crew đang có assignment/membership hợp lệ và đúng current binding | GET `/projects/{projectId}/field-inspection-tasks/{taskId}` (API-080) | `repairContext.executionTime` |
| PM/Supervisor theo quyền item hiện hành | GET `/projects/{projectId}/repair-packages/{packageId}/items/{itemId}` | `executionTime` |
| PM/Supervisor theo quyền lịch sử hiện hành | GET đường trên + `/history` | `item.executionTime`; `attempts[]` giữ snapshot lịch sử |

Không mở API review/history của PM/Supervisor cho Crew. Crew khác, sai task/project, mất assignment/binding không nhận context vượt quyền; task đọc được theo quyền lịch sử có thể có `repairContext:null`. Resource ngoài quyền trả 403/404 theo guard hiện hành. 401 là phiên không hợp lệ.

GET không cần CSRF; Bearer/Web cookie theo opt-in của route hiện có, cookie dùng `credentials:"include"`. Receipt response ghi/sync cũ không thêm diagnostics khi null. Sau khi mất response, replay/đối soát request đã lưu trước khi gửi mutation mới; GET không phải lý do tạo lại FINISH.

### Field và null semantics

- `bindingId/taskId/assignmentId`: đúng binding hiện hành đã qua guard. Không chọn binding/attempt bằng timestamp mới nhất.
- `start/finish`: có effect thì trả `effectId`, `originId`, `originalActorId`, `contentHash`, `claimedAt`, `serverReceivedAt`, `verifiedOriginalAt`, `timeProvenance`. Chưa ghi thì null. Các trường này đọc source thực đã lưu, không dựng từ ảnh/notification.
- `claimedAt`: Crew khai; `serverReceivedAt`: server nhận; `verifiedOriginalAt`: giờ gốc đã xác minh hoặc null. Serialize theo dữ liệu UTC đã lưu, không dùng offset để nâng mức tin cậy.
- `timeProvenance`: `VERIFIED_ONLINE`, `VERIFIED_OFFLINE`, `UNCERTAIN`, hoặc `UNKNOWN` khi không nhận diện. Đây là convention của readback/history; response execution cũ vẫn dùng `SERVER_ONLINE` / `VERIFIED_ORIGINAL_SOURCE` / `UNKNOWN`, sync receipt vẫn có `UNCERTAIN` / `VERIFIED_ORIGINAL`.
- `attempt`: nullable, đọc snapshot vật lý từ đúng current attempt và effective link/submission, đối chiếu task/assignment/actor/root/hash. `startedAt/finishedAt` có thể null dù FINISH đã được tiếp nhận; không âm thầm sửa snapshot theo thời gian hiện tại.
- `missingReasons`: chỉ chẩn đoán **thời gian/lineage**, không thay readiness/review/evidence/eligibility toàn hồ sơ.
- `reconciliationAvailability`: `NO_SUPPORTED_PROOF_SOURCE` khi còn thời gian chưa xác minh; `SOURCE_NOT_READY` khi chưa có/mâu thuẫn source; `NOT_REQUIRED` khi không có missing reason của phần chẩn đoán này. Không có giá trị nào tự cho phép ACCEPT.
- `syncClockId/originalSyncDueAt`: clock thực gắn đúng original finish nếu có; thiếu thì null. GET không tạo clock, reset deadline hoặc suy lateness từ ClaimedAt/ServerReceivedAt.
- Chưa có NORMAL binding hợp lệ, Fast Track hoặc receipt cũ: `executionTime` có thể omitted/null theo compatibility, không suy thành VERIFIED. `proof reference` khả dụng hiện tại là effect/origin/hash nguồn; bản signed Uncertain **không có verification record hợp lệ mới** và không có thời điểm reconciled mới để trả.

Các missing reason hữu hạn của reader:

| Code | Ý nghĩa |
|---|---|
| `START_NOT_RECORDED`, `FINISH_NOT_RECORDED` | Chưa đọc được source hiện hành hợp lệ |
| `START_ORIGINAL_TIME_UNVERIFIED`, `FINISH_ORIGINAL_TIME_UNVERIFIED` | Giờ gốc chưa được xác minh |
| `EXECUTION_SOURCE_MISMATCH`, `EXECUTION_TIME_ORDER_INVALID` | START/FINISH không nhất quán |
| `ATTEMPT_SOURCE_MISMATCH` | Current link/submission/attempt không khớp lineage |
| `ATTEMPT_TIME_UNVERIFIED`, `ATTEMPT_EXECUTION_TIME_MISMATCH` | Snapshot attempt chưa có/không khớp thời gian execution |

## Mobile và PM thực hiện

1. Sau sync, dùng receipt từng operation để biết durable ACK, effect/origin và actual importer. Không diễn giải ACK thành proof thời gian.
2. Đọc upload/file để biết AFTER VERIFIED. API-096 và source submission giữ evidence lineage; file verification chứng minh file, không chứng minh giờ FINISH.
3. Mở API-080 để lấy `repairContext.attempt` và `executionTime`; PM đọc item detail/history. Hiển thị riêng “Đã nhận kết thúc” với “Chưa xác minh thời gian gốc”. Với `NO_SUPPORTED_PROOF_SOURCE`, không hiển thị một nút xác minh timestamp giả hoặc hướng dẫn gọi FIELD starts/reconcile.
4. Review vẫn là POST `/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews`, body `{ "fieldSubmissionId":"<effective-submission-id>", "decision":"ACCEPT", "reason":"..." }`, `Idempotency-Key` và `If-Match` từ **item GET ETag**. Web PM lấy `requestToken` tại `/auth/web/csrf`, gửi `X-CSRF-TOKEN`; Bearer giữ contract cũ. API-080 ETag là task version, `repairContext.itemVersion` là item version, không trộn upload/history version.
5. Nếu 409 `repair_review_source_insufficient`, GET mới để chẩn đoán; không tự retry key mới hàng loạt. Code tương thích cũ được giữ, có thể còn lỗi missingReasons/capture/performed/evidence khác. Version cũ vẫn 409 `concurrency_conflict`, thiếu preconditions vẫn 428 theo action; không thay các mã lỗi này.

| Tín hiệu | Chứng minh | Không chứng minh |
|---|---|---|
| File VERIFIED | Bytes/hash/file scope được kiểm theo upload contract | Thời gian thực hiện sửa chữa |
| Durable signed sync ACK | Effect/payload được tiếp nhận, identity/integrity theo admission | Giờ điện thoại là giờ gốc đúng |
| Verified original time | Nguồn thời gian phù hợp mức chứng minh | PM đã review/ACCEPT |
| PM ACCEPT | Quyết định review hợp lệ đúng attempt/submission | Xác nhận cuối NORMAL của Supervisor đã xảy ra |

## Runtime local và cách cập nhật

Chỉ kiểm Docker đọc, không khởi động/cập nhật stack. Container lưu lại `rg-step23-local-api-1` đang **exited**, image ID `sha256:ddf7101cbc3540dbdd2d189372024c8867dc932b6db43c615f8016ac539b365d`, container/image revision label `6579f247295cafb8b3d72fdbe5999b5e6f439f3c`. Đây là image lưu trên máy kiểm, không phải bằng chứng app Tùng hiện đang gọi nó. Chưa xác minh base URL/instance của Mobile hoặc hồ sơ lỗi cụ thể; không coi source mới là runtime đã cập nhật.

Compose file thực được tìm qua label `com.docker.compose.project.config_files` của container, giữ riêng trong bằng chứng local. Khi được giao cập nhật: đối chiếu URL app → stack đó trước; dùng đúng Compose/env hiện có và source SHA bàn giao để build API có revision label, giữ image cũ/volume/DB, chỉ recreate service cần thiết và kiểm API. Không dùng nhầm CI/test stack, không chạy init/seeder/reset. Đợt này không migration mới nên không có lệnh nâng schema mới cần chạy. Nếu runtime cần các migration cũ từ revision rất cũ, phải đối chiếu history/pending/backup trong tác vụ cập nhật riêng; không suy pending=0 từ việc task không thêm migration.

## Bằng chứng, kiểm thử và giới hạn

Kết quả từng lượt và JSON HTTP thật được ghi dưới đây. Không full CI/API/SQL lanes; không SSH/server/deploy, không sửa shared DB hoặc bảo hành/nghiệm thu. Có kiểm actual multipart/worker/private content qua MinIO cô lập; không dùng SQL proof chèn tay làm E2E. Chưa nghiệm thu app, chưa chạy reconciliation → ACCEPT thành công vì chưa có source/policy hợp lệ. Ca kiểm proof sai nguồn/concurrent reconciliation chưa áp dụng: không tạo command reconciliation mới để thử một khả năng không tồn tại.

## Tin nhắn sẵn gửi

> Đã tái hiện NORMAL Offline trên HTTP với SQL và MinIO test thật: signed START/FINISH được ACK, ảnh AFTER VERIFIED, submission/attempt lưu được nhưng PM ACCEPT vẫn bị 409 do giờ gốc chưa xác minh và attempt còn thời gian null. Đây không phải bằng chứng mọi hồ sơ lỗi đều cùng nguyên nhân.
>
> Bản sửa bổ sung executionTime ở API-080 trong repairContext cho Crew hiện hành, và item detail/history cho PM theo quyền cũ. Đọc riêng claimedAt, serverReceivedAt, verifiedOriginalAt, provenance, snapshot attempt và missingReasons. NO_SUPPORTED_PROOF_SOURCE nghĩa hiện chưa có đường xác minh hợp lệ; ACK hoặc ảnh VERIFIED không thay proof thời gian. Giữ nguyên guard, receipt và deadline, không tạo FINISH/attempt mới để vượt chặn.
>
> Phần còn cần owner chốt là nguồn thời gian độc lập cho đúng original START/FINISH, hoặc một cơ chế PM xác nhận nghiệp vụ riêng vẫn giữ original time UNKNOWN. Chưa thể bàn giao NORMAL Offline đã ACCEPT trọn luồng. Khi có code ở runtime phù hợp, mở lại task/item để đọc diagnostics; PM lấy If-Match từ item, không dùng ETag task/upload. Cập nhật BE chỉ thêm diagnostics, không tự làm hồ sơ cũ được ACCEPT. Bản source này chưa được cập nhật lên stack dùng chung; cần xác định đúng URL/revision app đang gọi trước khi retest. Chưa tự gửi tin hoặc thay đổi dữ liệu của app.

## Nguồn

- [Signed time admission](../../RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.Offline.cs), [execution sources/clocks](../../RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.Execution.cs).
- [Attempt intake/review](../../RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.Producing.cs), [domain review](../../RoadGuardSystem.BusinessObjects/Repairs/RepairWork.cs).
- [Time proof model](../../RoadGuardSystem.BusinessObjects/Offline/OfflineOriginTimeVerification.cs), [baseline scope trigger](../../RoadGuardSystem.Repositories/Migrations/20261008171739_BaselineCurrentSchema.cs), [FIELD reconciliation](../../RoadGuardSystem.Repositories/Implementations/Offline/OfflineWorkflowRepository.Transfer.cs).
- [New guarded reader](../../RoadGuardSystem.Repositories/Implementations/Repairs/RepairExecutionTimeReadback.cs), [read fact](../../RoadGuardSystem.BusinessObjects/PersistenceFacts/RepairExecutionTimeFacts.cs), [OpenAPI](openapi.json).
- [HTTP journey](../../tests/RoadGuardSystem.ApiTests/Repairs/CloseoutNormalJourneyHttpTests.cs), [signed/handover SQL tests](../../tests/RoadGuardSystem.IntegrationTests/Offline/H5OfflineRepairSqlTests.cs), [spec/reviews](../../planning/development/NORMAL-OFFLINE-TIME-READBACK.md).

## JSON và ID HTTP thật trên DB/storage test cô lập

Không dùng các ID này như ID của app hoặc môi trường deploy.

```json
{
  "projectId": "5cf1a723-e71b-4e33-9ce3-ba11fa4704bf",
  "packageId": "015d36f1-3a2b-4b42-b0fe-32f5c79bfefe",
  "itemId": "0460c23d-86a4-4246-a684-908259abd9da",
  "taskId": "9cfe6fb5-fc0f-44ae-8ecf-b4f8bf5ced71",
  "bindingId": "e8eceb2a-6333-42b0-8ccd-58a4106ee4cd",
  "originalActorId": "9a5a42ef-3725-43e4-8235-273c1020b407",
  "actualImporterId": "9a5a42ef-3725-43e4-8235-273c1020b407",
  "submissionId": "f5cde303-873c-40d7-871d-8699cf8e6c9e",
  "attemptId": "9d51e256-1c1d-4eb2-872b-791339f81d86",
  "fileId": "a2850399-26c2-4f0d-937b-64081e47db41",
  "acceptStatus": 409,
  "assignmentId": "548b823a-6f84-4e05-a854-3dfeccc4ae3b"
}
```

`executionTime` sau intake, GET mới từ Crew/PM cùng kết quả:

```json
{
  "bindingId": "e8eceb2a-6333-42b0-8ccd-58a4106ee4cd",
  "taskId": "9cfe6fb5-fc0f-44ae-8ecf-b4f8bf5ced71",
  "assignmentId": "548b823a-6f84-4e05-a854-3dfeccc4ae3b",
  "start": {
    "effectId": "6593d9bc-f75b-4860-91dc-c64d3a4f54f0",
    "originId": "6593d9bc-f75b-4860-91dc-c64d3a4f54f0",
    "originalActorId": "9a5a42ef-3725-43e4-8235-273c1020b407",
    "contentHash": "77e116a48af68dd76f507d34696f41c22252d50a282a795b868b4914f57bf940",
    "claimedAt": "2026-11-30T04:06:06.6295277+00:00",
    "serverReceivedAt": "2026-11-30T07:06:07.6077754+00:00",
    "verifiedOriginalAt": null,
    "timeProvenance": "UNCERTAIN"
  },
  "finish": {
    "effectId": "cb2a8e4d-b8b7-4f65-98b0-16b21fdb032e",
    "originId": "cb2a8e4d-b8b7-4f65-98b0-16b21fdb032e",
    "originalActorId": "9a5a42ef-3725-43e4-8235-273c1020b407",
    "contentHash": "c6a2911acbf65833254a69daf98c29a57d397fbad0ecc04bfea928869859cfd1",
    "claimedAt": "2026-11-30T05:06:06.6295277+00:00",
    "serverReceivedAt": "2026-11-30T07:06:08.0243373+00:00",
    "verifiedOriginalAt": null,
    "timeProvenance": "UNCERTAIN"
  },
  "attempt": {
    "attemptId": "9d51e256-1c1d-4eb2-872b-791339f81d86",
    "effectiveSubmissionId": "f5cde303-873c-40d7-871d-8699cf8e6c9e",
    "startedAt": null,
    "finishedAt": null,
    "timeProvenance": "UNCERTAIN"
  },
  "missingReasons": [
    "START_ORIGINAL_TIME_UNVERIFIED",
    "FINISH_ORIGINAL_TIME_UNVERIFIED",
    "ATTEMPT_TIME_UNVERIFIED"
  ],
  "reconciliationAvailability": "NO_SUPPORTED_PROOF_SOURCE",
  "syncClockId": null,
  "originalSyncDueAt": null
}
```

HTTP fixture: devices201 → snapshot201 → signed sync200 (3 durable ACK, cùng key replay nguyên response) → uploads201 → part-urls200 → storage PUT thành công → complete202 → verification worker → file GET200 VERIFIED/content byte-equal → submission201 → attempt201 → GET080/item200 → Web PM ACCEPT409. Gửi FINISH mới sau intake bị409, SQL vẫn một FINISH/một attempt, không có time verification record hoặc FinishedDataSync clock. Crew mới đọc lại đúng; Crew khác/sai project/mất assignment không nhận context vượt quyền.

## Kết quả local trên nội dung bàn giao

SDK10.0.401 theo global.json; Release/analyzer bật, không giảm assertion, skip, timeout hoặc sửa workflow. Các lượt độc lập có thể trùng identity:

| Lượt | PASS / FAIL / SKIP | Bằng chứng/phạm vi |
|---|---|---|
| Repro đầu | 1 / 0 / 0 | HTTP signed NORMAL + owned MinIO AFTER + ACCEPT409, sau đó thêm negative cases/read schema |
| Journey/admission cuối | 10 / 0 / 0 | Toàn CloseoutNormalJourneyHttpTests và H4RepairExecutionHttpAdmissionTests; online NORMAL đi hết review/final, Offline vẫn chặn; phiên mới/quyền/scope/replay |
| Swagger class | 40 / 1 / 0 | Exact schema list Crew context còn kỳ vọng 11 field, nay 12. Giữ exact assertion, thêm executionTime và kiểm đủ shape/nullability/enum. |
| Swagger kiểm lại | 2 / 0 / 0 | Ca exact-schema đã sửa và ca capture runtime Swagger; có trùng journey. 40 ca còn lại giữ nguyên kết quả vì source không đổi. |
| SQL H5 | 2 / 0 / 0 | Signed assessment/start/finish giữ original Crew/Uncertain; handover assessment giữ source declaration/hash/current importer authority. Không phải toàn chuỗi FINISH handover qua HTTP. |
| Unit | 82 / 0 / 0 | H4RepairFoundationTests, H4RepairContractBoundaryTests, H5OfflinePersistenceModelTests; không coi supplied domain VerifiedOffline fact là production proof producer. |

Lấy kết quả cuối theo từng API identity đã chạy: **51 PASS**, không còn identity fail/skip; không cộng lượt trùng và không gọi đây là full API suite. Có hai lỗi compile fixture đầu (tên biến/phạm vi) được sửa trước các lượt đạt. TRX gate chuẩn repo đạt cho các lượt thành công (journey, contract-fix, SQL, unit); TRX Swagger cũ có fail được giữ làm bằng chứng, không sửa/xóa để gọi đạt.

Lệnh chính (log/TRX ngoài repo, có thể cung cấp riêng):

```text
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~CloseoutNormalJourneyHttpTests|FullyQualifiedName~H4RepairExecutionHttpAdmissionTests"
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~ManualSwaggerContractTests
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~CrewTaskBootstrapDocumentsSeparateItemVersionWithoutChangingTaskVersion|FullyQualifiedName~CrewReviewReasonSwaggerIsNullableAndExistingDtoDefaultsRemainCompatible"
dotnet test tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~H5OfflineRepairSqlTests
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~H4RepairFoundationTests|FullyQualifiedName~H4RepairContractBoundaryTests|FullyQualifiedName~H5OfflinePersistenceModelTests"
pwsh -File tests/CI/Verify-TestResults.ps1 -ResultsPath <successful-run-directory>
pwsh -File tests/CI/Verify-LaneDiscovery.ps1 -ManifestPath tests/CI/api-lanes.json -AssemblyPath tests/RoadGuardSystem.ApiTests/bin/Release/net8.0/RoadGuardSystem.ApiTests.dll
```

Source excerpts/manual Swagger descriptions, typed nullable schema, scoped snapshot và exact contract đã kiểm; chỉ thay schema liên quan, toàn bộ path giữ nguyên, không thêm Probe route. API discovery/manifest đủ1814 identity; thêm một API test, hai SQL identity giữ nguyên nên SQL manifest không đổi. Verify-AgentSetup/Verify-P102Docs, scoped dotnet format --verify-no-changes --no-restore và git diff --check đạt. Không entity/migration/model snapshot/catalog change; model unit checks vẫn đạt. Build có warnings hiện hữu, không tuyên bố warning-free.

Self-review1: giữ nguyên time producer/admission/domain review/clock; không có nguồn độc lập được hỗ trợ nên không dựng command/actor policy hoặc effective proof giả. Reader chỉ đọc Normal sau guard hiện hành, pin binding/assignment/source actor và current attempt/link/submission root/hash. Không cập nhật snapshot lịch sử, signed receipt hoặc dùng thời gian GET/PM review làm FINISH.

Self-review2: kiểm DTO omission cho receipt cũ, schema nullable và exact wire, item/task/history/upload version khác nhau; snapshot/source excerpts/manifest đúng phạm vi. Không thêm quyền đọc nguồn, command, FastTrack capability, runtime mutation, migration hoặc file bí mật. External review chưa thực hiện. Source push không phải runtime upgrade hoặc nghiệm thu Mobile.
