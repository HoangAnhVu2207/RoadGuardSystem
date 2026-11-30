# FIELD, lịch bảo hành và metadata thông báo

Ngày 2026-11-30. Owner assignment d064482c; bản source dựa trên develop `976c6451364c45a8c8bb48d9b8040c64dab7ba96`, tích hợp leader deploy `f7737ccb7f66af0eba175badc42893c3dd9977b0` bằng merge `37569767dc9bd504391781a8cc522c20cc27daed`. Giữ cả runbook và bản sửa AI frame budget. Không đổi AI pin/image, không migration mới, không push deploy/rollout hoặc sửa dữ liệu dùng chung.

`CURRENT_VERIFIED` dưới đây là source và các kiểm BE trên SQL cô lập, không phải nghiệm thu UI hoặc bằng chứng binary đang chạy ở server.

## 1. Runtime: điều đã biết và điều chưa xác minh

Owner xác nhận BE từng được deploy. Không sử dụng câu bàn giao cũ “chưa cập nhật runtime” làm kết luận chung. Hai đường SSH có tài liệu (`192.168.1.5:22`, `100.81.253.113:22`) đều timeout khi kiểm bằng BatchMode/strict host verification. Chưa truy cập được active container/image/revision, upstream/mount/config hoặc log của các correlation FE đã cung cấp. Không thay proxy/Funnel/storage/config.

HTTPS bình thường, giữ TLS verification: `https://roadguardsystem.tail79aea8.ts.net/health` trả 200; `/swagger/v1/swagger.json` trả 404 tại lần kiểm. `RoadGuardSystem.API/Program.cs` chỉ bật Swagger khi Development. 404 phù hợp khả năng Swagger tắt nhưng chưa xác định được response do upstream nào; không chứng minh tính năng thiếu hay DB trống. Không bật Development/public Swagger để giải quyết vấn đề này.

Nguồn contract cho FE là [OpenAPI trong cùng commit](openapi.json), không phải chứng cứ capability của active binary. Không thêm endpoint hardcode `supported=true`. Cần quyền đọc server hợp lệ và phiên PM/Supervisor được cấp để nối URL → upstream → binary/image → authenticated response; correlation cũ còn log hay không vẫn UNKNOWN. Các ID fixture trong phần ví dụ là SQL test cô lập, không phải project/lịch nghiệm thu trên server. Chưa có namespace runtime được xác minh để tạo thêm lịch.

## 2. FIELD và coverage đã có sẵn, không viết lại

[Contract FIELD/coverage chi tiết](FIELD-WEB-READBACK-COVERAGE-ACTORS.md) đã có từ `4c1f72c`; bản sửa mô tả Swagger sau đó không đổi nghiệp vụ. Trong đợt này không đổi FIELD filter/status/taskCode hay coverage projection.

Tất cả path sau dưới `/api/v1`. Dùng phiên hiện hành Bearer hoặc Web cookie ở các action đã opt-in; GET không cần CSRF.

| API | FE đọc/gửi | Quy tắc |
|---|---|---|
| GET `/projects/{projectId}/field-inspection-tasks` | `status`, `search`, `limit`, `afterId`; đọc `items[].taskCode` | Quyền project/resource trước pagination. PM/Supervisor và Crew theo guard hiện hành. |
| GET `/projects/{projectId}/field-inspection-tasks/{taskId}` | `taskCode`, status riêng của task | Cùng taskId phải khớp Mobile theo quyền; legacy `taskCode: ""` giữ nguyên, không dựng từ UUID. |
| GET `/projects/{projectId}/road-coverage` | history actor display | `actorDisplay`, `actorDisplaySemantics`, `actorUnavailableReason` là field GET, giữ null khi không resolve được. |

`status` là một tên enum trim/case-insensitive, không nhận số/rỗng/nhiều giá trị. Muốn không lọc thì bỏ tham số. `search` là literal substring taskCode, trim/case-insensitive, tối đa 80 sau trim; `%` không wildcard. Sai → 400 `validation_error`. `limit` 1–100, default 50; SQL task ID ordering. Gửi `nextCursor` vào `afterId`; đổi filter thì về trang đầu. Không dùng cursor Mobile, không suy total/snapshot giữa request.

Task `NewAssigned/Accepted/Rejected/InProgress/SupplementRequired/Submitted/Completed/Cancelled/Unknown` tách khỏi assignmentStatus, acceptanceOutcome và isHistory. Không gom trạng thái để bù lỗi mapping UI.

Coverage actor từ ID mapping và **account hiện tại**, semantics `CURRENT_ACCOUNT`; account active vẫn resolve sau khi rời membership. Thiếu account/tên thì null kèm reason theo contract; không suy SYSTEM, không trả email/SĐT. Batch lookup có sẵn. Rename không đổi facts/hash/ETag/version/receipt. POST/replay giữ facts cũ; GET sau ghi để lấy display.

FE retest bằng phiên PM/Sup: taskCode có key trong list/detail, filter hợp lệ chỉ trả tập đúng, status=3/search 81 ký tự bị 400, `%` không wildcard, paging không mất/trùng khi dữ liệu đứng yên. Coverage giữ đủ key kể cả null; đổi tên account không đổi ETag. `401` là phiên không hợp lệ; `403/404` theo guard resource/project, không biến thành danh sách rỗng thành công.

## 3. BAND_V1: lịch định kỳ và dời đúng một lượt

Luồng đã có: tạo plan → GET plan đọc occurrences → giao từng lượt bằng `planId`/`occurrenceId`. Legacy/non-recurring có thể omit recurrence/occurrences khi null; không tự regenerate dữ liệu cũ hoặc đổi receipt cũ. Plan không lưu frequency riêng. Nếu một series từng tạo đúng nhưng toàn bộ occurrence rows mất, GET hiện cũng omit occurrences; không thể dùng sự vắng mặt đó để phân biệt với non-recurring. Đối chiếu receipt tạo ban đầu và SQL để chẩn đoán, không suy tính năng chưa triển khai. Test cố tình xóa occurrence trong DB cô lập xác nhận GET không tự sinh lại và receipt gốc vẫn nguyên.

PM tạo plan (Web cookie cần `X-CSRF-TOKEN`; Bearer không cần CSRF), header `Idempotency-Key`:

```json
{
  "scope": [{"routeVersionId":"<route-id>","segmentSetId":"<set-id>","segmentIds":["<segment-id>"],"targetBand":"SURFACE"}],
  "plannedAt":"2026-08-31T08:00:00+07:00",
  "surveyType":"PERIODIC",
  "warrantyId":"<warranty-id>",
  "recurrence":{"frequency":"MONTHLY","untilWarrantyEnd":true}
}
```

POST `/projects/{projectId}/survey-plans` trả 201; GET `/survey-plans/{id}` đọc plan, `warrantyId`, `occurrenceCount`, `firstPlannedAt`, `lastPlannedAt`, `occurrences[]`; không có field recurrence/frequency readback riêng trong DTO hiện tại. Không suy frequency chỉ từ khoảng cách giữa các slot vì từng slot có thể đã dời. Đổi frequency thành `WEEKLY` cho tuần. Lịch tính theo UTC+07 Việt Nam; wire UTC. Tuần = 7 ngày từ anchor. Tháng dùng anchor.AddMonths(index): 31/01 → 28/02 (29 năm nhuận) → 31/03, không kéo lệch ngày gốc sau tháng ngắn. Toàn interval phải trong warranty, được kết thúc đúng 00:00 ngày sau ngày cuối warranty. Duration plan hiện có là một giờ. Warranty Active/Planned đúng project/road; thiếu →422 `survey_warranty_required`, lựa chọn chưa rõ →422 `survey_warranty_selection_required`, vượt biên →422 `survey_outside_warranty`. Không dùng quy tắc này để suy DueAt FIELD.

Giao task: POST `/projects/{projectId}/survey-tasks`, `Idempotency-Key`, body `scope`, `surveyType`, `operatorId`, **series `planId` và selected `occurrenceId`**, `dueAt` nếu dùng theo contract hiện hành. BE materialize đúng lượt khi workflow cho phép; task response `planId` là plan thực của lượt. Scope đang bận →409 `survey_schedule_conflict`. Lượt đầu gắn series plan; lượt sau chưa materialize có `surveyPlanId:null`. Không tạo task giả chỉ để dời lịch.

### Mới: dời occurrence chưa materialize

**POST `/survey-plans/{planId}/occurrences/{occurrenceId}/postpone`**. Chỉ PM hiện có quyền project; role Supervisor không được ghi. Bearer hoặc Web cookie + CSRF. Body:

```json
{"plannedAt":"2026-10-01T08:00:00+07:00","reason":"Dời cửa sổ khảo sát của lượt này"}
```

Header `Idempotency-Key` và **`If-Match: "<occurrences[].version>"`** (Base64 rowversion có dấu nháy). Đây là version của occurrence, **không phải plan ETag**. GET plan mới có `occurrences[].version`; plan version giữ ý nghĩa cũ, GET plan `Cache-Control:no-store` để lấy lại lịch con. Response 200 và ETag của occurrence:

```json
{"id":"<occurrence-id>","plannedStartAt":"2026-10-01T01:00:00+00:00","plannedEndAt":"2026-10-01T02:00:00+00:00","status":"SCHEDULED","surveyPlanId":null,"version":"<new-occurrence-version>"}
```

Đây là ví dụ contract; ví dụ response HTTP thật từ fixture cô lập nằm ở phần bằng chứng. Chỉ đổi slot được chọn, giữ duration/warranty/scope và audit/receipt; không đổi các slot khác, không thêm plan/task. Replay đúng key/body/version trả kết quả cũ nhưng kiểm lại quyền PM hiện hành. Hai key cùng version chỉ một chuyển đổi thắng, request còn lại 412.

| HTTP | Code/hành động |
|---|---|
| 400 | `validation_error`, JSON/model binding sai |
| 401/403 | Phiên không hợp lệ / `access_forbidden` hoặc `csrf_failed` |
| 404 | `not_found`, series/occurrence không khớp |
| 409 | `survey_occurrence_materialized`: dùng POST `/survey-plans/{surveyPlanId}/postpone` của **plan lượt** và ETag plan đó; `survey_scope_incompatible` cho legacy; `survey_schedule_conflict` khi trùng slot; `duplicate_request` khi key khác fingerprint |
| 412 | `concurrency_conflict`: GET lại plan, chọn lại occurrence/version, xác nhận trước lệnh mới |
| 422 | Validation/schedule/warranty như trên; không sửa lịch khác để né guard |
| 428 | Thiếu `Idempotency-Key` hoặc `If-Match` |

Với lượt đã materialize dùng route postpone plan đã có. Bản source hiện hành nhận reason và tùy chọn plannedAt/warrantyId theo contract, không khẳng định hướng dẫn reason-only lịch sử vẫn là toàn bộ capability. Không dùng occurrence version cho route plan. Request mất response phải đối soát/replay đúng key/body/If-Match trước khi tạo ý định mới.

## 4. DueAt FIELD: kết quả theo từng producer

Không sửa production logic DueAt. POST đo riêng `/projects/{projectId}/field-inspection-tasks` và POST repair item `/assign` (cả NORMAL/FAST_TRACK) đều dùng input `dueAt` của task:

| Input | Đo riêng | Repair NORMAL/FAST_TRACK |
|---|---|---|
| Thiếu/default | 400 `validation_error` | 400 `validation_error` (RepairProducerService kiểm trước repository) |
| Sai chuỗi datetime | 400 `validation_error` model binding | 400 `validation_error` model binding |
| Quá khứ / đúng clock hiện tại / tương lai | 201 khi các điều kiện nguồn/quyền khác hợp lệ | 201 khi proposal/approval/policy/binding khác hợp lệ |
| Khác offset, cùng instant | Lưu/GET cùng UTC instant | Lưu/GET cùng UTC instant |
| Reassign | Giữ DueAt; reassign không có field DueAt | Không suy rằng đổi Crew là đổi hạn |

Factory chuẩn hóa UTC; không có quy tắc future-only hoặc hạn tối đa mới. Test clock dùng để đối chiếu instant, không đổi giờ sandbox. Reassign measurement phải sang Crew khác có quyền; cùng assignee bị 400 theo guard hiện hành. Assign repair thành công không đồng nghĩa execution-ready/Fast Track eligibility đạt. FE không áp lịch warranty của Survey cho FIELD.

## 5. Notification GET metadata (mới, additive)

GET `/notifications?limit=30` và GET `/notifications/{id}` thêm **`metadata`** có cấu trúc (không thêm field raw payload):

```json
{"eventCode":"field.task.assigned.v1","senderKind":"SYSTEM","projectId":"<project-id>","taskId":"<task-id>","taskProjectId":"<task-project-id>","taskCode":"<stored-code>","datasetId":null,"assessmentId":null}
```

Mã event minh họa không phải enum để FE tự suy; dùng đúng eventCode server trả. Metadata xác minh occurrence, source kind/ID/project, registered canonical event và occurrence key lưu trên notification. `SYSTEM` nghĩa engine hệ thống phát thông báo qua producer đã xác minh, **không phải tên actor ra quyết định**. Không suy từ message hoặc copy Notification.EventType (trường đó có thể là occurrence key).

Mỗi field nullable. Legacy/unresolved không đủ bằng chứng → `metadata` tồn tại với tám field null. taskCode chỉ đọc từ task đã lưu, không dựng UUID; Survey task chưa có mã thì null. `taskProjectId` là scope điều hướng đã xác minh; không lấy project khác từ nội dung. Dataset/assessment chỉ trả nếu nguồn assessment, dataset → survey → task và thời điểm khớp occurrence. Không trả evidence/email/phone.

GET `/notifications/{id}/scope` dùng chung resolver cho eventCode/senderKind. Legacy scope giữ `senderKind:"UNKNOWN"` theo contract cũ, list/detail dùng null; không coi legacy là verified SYSTEM. Quyền recipient/source hiện hành kiểm trước enrichment; mất assignment/membership/role theo source thì không đọc/replay vượt quyền. Supervisor inbox rỗng không tự chứng minh lỗi fanout.

Enrichment batch tối đa 100 notification, sáu nhóm query cố định: scope, occurrence, FIELD, Survey task, current repair binding/task, assessment lineage. Không gọi scope tuần tự cho từng item. Đây là giới hạn phần enrichment mới; không khẳng định toàn bộ backfill/priority legacy có query count cố định hoặc đã load-test production. List giữ cursor/order/filter hiện có; không có server search mới, FE chỉ tìm trong phần đã tải.

Read/ACK/version/priority/hash/receipt không đổi. Response mutation/replay không thêm metadata khi null; muốn display mới GET lại. GET mới không chèn enrichment vào receipt cũ. `401` phiên lỗi, notification ngoài recipient/quyền nguồn bị 404 hoặc bị lọc khỏi list theo contract hiện hành.

## 6. Bằng chứng, giới hạn và FE retest

Không cộng các lượt trùng thành số test duy nhất. Không full CI/API/SQL lanes; không nghiệm thu UI/browser/server. Không cần migration cho thay đổi mới: dùng bảng occurrence/rowversion/index đã có.

Phần còn thiếu: active SHA/image/digest/config và authenticated runtime GET/correlation, fixture recurrence thuộc đúng namespace server, nghiệm thu FE. Không kết luận server đã sửa từ source push hoặc health 200. Khi release được owner cho phép, runtime phải theo đúng source tích hợp; việc phát hành không thực hiện trong task này. Knowledge Space chưa reindex nếu không có Space đích truy cập được; tài liệu repo là bản bàn giao.

### Lượt kiểm local

SDK `global.json`: 10.0.401, Release/analyzer bật, không bỏ analyzer/test/guard; một heavy operation mỗi lượt. API fixture dùng SQL test cô lập, auth pipeline thật; storage không được dùng làm bằng chứng MinIO/server trong task này.

| Lượt | Kết quả PASS/FAIL/SKIP | Phạm vi và xử lý |
|---|---|---|
| first | 53 / 2 / 0 | Notification wire/source/recipient, Survey V2 và inventory đạt; hai test DueAt mới kỳ vọng sai repair default được nhận. Đọc RepairProducerService, sửa test thành 400, không đổi production. |
| second | 5 / 2 / 0 | P2/Swagger đạt; reassign fixture cùng actor bị 400. |
| dueat | 0 / 2 / 0 | Thay clock chưa đủ vì guard cấm reassign cùng assignee; sửa fixture sang Crew khác active cùng project. |
| contracts | 88 / 0 / 0 | Toàn ManualSwaggerContractTests (41), RemainingSourceInboxHttpTests (42), DueAt NORMAL/FT (2), FieldWebRead (1), LD07 coverage (2). |
| final | 7 / 0 / 0 | P2 recurrence tuần/tháng gồm mất membership trước replay (2); ProtectedSourceInbox (4); bulk 103 inbox snapshot/replay/authority (1). |
| boundary | 1 / 0 / 0 | Anonymous/invalid Bearer của route occurrence mới từ snapshot production. |
| incomplete | 2 / 0 / 0 | Hai ca recurrence thêm tình huống mất rows: GET không regenerate, receipt tạo vẫn nguyên, replay sau thu hồi membership bị chặn. Trùng identity của final, không cộng thành test mới. |
| unit | 28 / 0 / 0 | AiVideoWorkRepositoryTests, AiVideoCoordinatorTests (leader integration) và SurveyWarrantyCalendarTests. |

Trên tất cả API identity đã chạy, lấy **kết quả cuối của từng identity**: 101 PASS, không identity nào còn FAIL/SKIP; đây không phải một lượt full suite. Các lượt trùng ở bảng không cộng lại. Log/TRX từng lượt giữ ngoài repo, có thể cung cấp riêng.

Lệnh chính (API dùng filter các class nêu trên, không chạy mọi lane):

```text
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter <focused-filter> --logger trx --results-directory <separate-run-directory>
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter "FullyQualifiedName~AiVideoWorkRepositoryTests|FullyQualifiedName~AiVideoCoordinatorTests|FullyQualifiedName~SurveyWarrantyCalendarTests"
pwsh -File tests/CI/Verify-TestResults.ps1 -ResultsPath <successful-run-directory>
pwsh -File tests/CI/Verify-LaneDiscovery.ps1 -ManifestPath tests/CI/api-lanes.json -AssemblyPath tests/RoadGuardSystem.ApiTests/bin/Release/net8.0/RoadGuardSystem.ApiTests.dll
pwsh -File tests/Tooling/Verify-AgentSetup.ps1
pwsh -File tests/Documentation/Verify-P102Docs.ps1
```

Source excerpts và manual Swagger limits kiểm qua toàn class; scoped OpenAPI lấy từ Swagger runtime fixture cuối. Snapshot bổ sung recurrence schemas đã thiếu từ base cùng schema occurrence version/metadata, không thay request/response ngoài lịch/notification. Inventory thêm đúng route; discovery so sánh **đủ 1813 tên** (gồm MemberData anonymous sinh từ snapshot), không đổi SQL manifest/gate. Handoff không thay thế deployment artifact/capability. Knowledge Space list trả rỗng ở lần kiểm, chưa reindex.

### Self-review (khác external review)

1. Rà nguồn quyền và concurrency: recipient/source filter chạy trước metadata; event code đối chiếu scope/occurrence/registered type và occurrence key, không raw message. Dời slot khóa series/occurrence và kiểm quyền trong transaction kể cả replay; version đúng resource, không đổi series/task khác. Dùng lại guard warranty. Sửa các kỳ vọng fixture DueAt theo guard thật, không sửa lifecycle.
2. Rà compatibility và bàn giao: metadata chỉ GET, legacy nullable và receipt omission giữ nguyên; lịch cũ không regenerate; không migration/AI pin/workflow/server mutation. Refresh đúng source excerpts, scoped snapshot và dynamic test identity. Ví dụ là HTTP/SQL cô lập; không claim runtime SHA hay nghiệm thu UI. External review chưa thực hiện trong lượt này.

## 7. Nội dung gửi FE

> Bản BE tích hợp đã giữ cả runbook và sửa AI frame budget của leader. FIELD taskCode/filter/status cùng coverage actor là contract đã có: đọc taskCode từ GET list/detail, legacy rỗng giữ nguyên; status chỉ nhận một tên enum, search literal tối đa 80 ký tự, sai trả 400. Phân biệt task status với assignment/history. GET road-coverage trả tên account hiện tại và các field nullable, không đổi facts/hash/ETag khi đổi tên.
>
> Lịch BAND_V1 hỗ trợ WEEKLY/MONTHLY tới cuối warranty, tính UTC+07 và serialize UTC. GET plan lấy occurrences; giao task bằng series planId và occurrenceId, task trả planId của lượt thực. Mới có POST `/survey-plans/{planId}/occurrences/{occurrenceId}/postpone` để dời một lượt chưa materialize mà không tạo task giả. Dùng If-Match từ occurrences[].version, Idempotency-Key và reason/plannedAt; lượt đã materialize dùng postpone của surveyPlanId cùng ETag plan. 412 thì tải lại, 409 xử lý theo code, mất response replay đúng request trước khi gửi mới. Legacy có thể không có occurrences; GET không trả frequency riêng.
>
> DueAt FIELD đo riêng và repair NORMAL/FT: thiếu/default/sai datetime trả 400; past/now/future được nhận nếu điều kiện khác hợp lệ, giữ UTC instant. Không có future-only mới. Reassign giữ hạn.
>
> GET notification list/detail mới có metadata nullable: eventCode/senderKind/project/task/taskCode/dataset/assessment đã xác minh theo quyền nguồn. Legacy không đủ bằng chứng trả null; SYSTEM là engine gửi, không phải tên actor. Read/ACK/replay cũ không đổi; GET lại để có display. Chưa có server search mới, chỉ tìm trong phần đã tải.
>
> Web dùng credentials include; GET không CSRF, POST cookie lấy requestToken ở `/auth/web/csrf` rồi gửi X-CSRF-TOKEN. Bearer giữ hỗ trợ; quyền PM/Sup/Crew vẫn theo từng resource. Retest các biên filter/null, lịch tháng ngắn/warranty, version/replay/thu hồi quyền và notification paging theo JSON trong handoff. Đã kiểm BE tập trung trên SQL cô lập, không phải nghiệm thu UI/server. Owner xác nhận từng deploy; lần này SSH timeout nên chưa đối chiếu active revision/image/authenticated response. Health 200 và Swagger 404 không chứng minh capability; không cần bật Development/public Swagger. Không rollout trong đợt này, bản source mới cần qua quy trình release trước khi kết luận runtime có thay đổi mới.

### Ví dụ thu từ HTTP test trên SQL cô lập

Các ID dưới đây chỉ định danh fixture của lượt kiểm, không cấp dữ liệu để thao tác server. Receipt/token/cookie/password không nằm trong ví dụ.

| Frequency | Project ID | Series plan ID | Count | Occurrence đã dời |
|---|---|---|---|---|
| WEEKLY | `d6c5d70e-2f29-437f-bbee-929c31bf9f7e` | `a64c62cb-ed62-4431-a93a-f3f1a6a93f09` | 53 | `b8486814-7c08-440d-b871-459bcd5c9721` |
| MONTHLY | `c6adde50-eb5d-4bfa-b30d-4770dab8ce19` | `c6a59687-aea5-4716-890c-006ebc0e0fda` | 13 | `291b5de5-be4f-4a3c-8312-42e7b0cb09f9` |

Response 200 dời occurrence (MONTHLY), dữ liệu HTTP thật:

```json
{
  "id": "291b5de5-be4f-4a3c-8312-42e7b0cb09f9",
  "plannedStartAt": "2026-11-01T01:00:00+00:00",
  "plannedEndAt": "2026-11-01T02:00:00+00:00",
  "status": "SCHEDULED",
  "surveyPlanId": null,
  "version": "AAAAAAAACGc="
}
```

GET notification FIELD (nguồn producer thật, recipient có quyền), dữ liệu HTTP thật:

```json
{
  "id": "69a523fc-05d3-4b4d-89d6-dbba4a7b932b",
  "message": "A task has been assigned. Open the protected task to review its current scope.",
  "resourceId": "b936c690-f540-4b01-8164-9426791292c1",
  "read": false,
  "occurredAt": "2026-11-30T05:30:33.9906936+00:00",
  "version": "AAAAAAAAB/g=",
  "metadata": {
    "eventCode": "field.task.assigned.v1",
    "senderKind": "SYSTEM",
    "projectId": "2d88d748-eeba-442e-b760-99c313d0f96e",
    "taskId": "b936c690-f540-4b01-8164-9426791292c1",
    "taskProjectId": "2d88d748-eeba-442e-b760-99c313d0f96e",
    "taskCode": "FIELD-13653d1982fb4419a9f5a8090464d8d3",
    "datasetId": null,
    "assessmentId": null
  },
  "priority": "NORMAL",
  "priorityPolicy": "MANDATORY_DEADLINE_V1",
  "priorityReasonCode": "NO_CURRENT_OVERDUE_DEADLINE",
  "priorityEvaluatedAt": "2026-11-30T05:30:35.1361056+00:00"
}
```

## Sources và contract giữ nguyên

- [FIELD repository](../../RoadGuardSystem.Repositories/Implementations/Inspections/FieldInspectionWorkflowRepository.Business.cs) và [repair producer](../../RoadGuardSystem.Services/Implementations/Repairs/RepairProducerService.cs): DueAt/default, reassign guards.
- [Lịch warranty](../../RoadGuardSystem.BusinessObjects/Surveys/SurveyWarrantyCalendar.cs), [warranty validation](../../RoadGuardSystem.Repositories/Implementations/Surveys/SurveyWarrantyPolicy.cs), [schedule projection/materialization](../../RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.Schedule.cs).
- [Occurrence write](../../RoadGuardSystem.Repositories/Implementations/Surveys/SurveyV2PersistenceService.OccurrencePostpone.cs), [action](../../RoadGuardSystem.API/Controllers/SurveyV2Controller.cs), [DTO](../../RoadGuardSystem.DTOs/Surveys/PostponeSurveyOccurrenceRequestDto.cs).
- [Batch metadata](../../RoadGuardSystem.Repositories/Implementations/Messaging/H6ProtectedNotificationRepository.Metadata.cs), [scope](../../RoadGuardSystem.Repositories/Implementations/Messaging/H6ProtectedNotificationRepository.Operations.cs), [public DTO](../../RoadGuardSystem.DTOs/Messaging/NotificationDto.cs).
- [Assigned spec / reviews](../../planning/development/FIELD-SCHEDULE-NOTIFICATION-CLOSEOUT.md), [source expectations](../../tests/RoadGuardSystem.ApiTests/Contracts/swagger-source-expectations.json), [API identities](../../tests/CI/api-lanes.json).

Preflight cuối: build Release/analyzer qua các lệnh test đạt (có warnings hiện hữu, không tuyên bố warning-free); scoped `dotnet format --verify-no-changes --no-restore --include <changed C#>` đạt. Agent/docs, TRX gates từng lượt thành công, source excerpts/Swagger limits, discovery và `git diff --check` đạt. Không sửa workflow/skip whitelist. Không theo dõi CI sau push.
