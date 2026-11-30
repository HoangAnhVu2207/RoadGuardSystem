# Web: telemetry cookie, occurrence version và metadata thông báo

2026-11-30. Base `7cbe920c62a1a8cfb8cb31409ed2761e56a2a7f9`. Handoff của commit bàn giao được ghim SHA ở tin cuối. Chỉ push source develop, không rollout/server mutation, không push huy-review/deploy. Giữ NORMAL Offline/time-anchor đã có.

## 1. GET telemetry — sửa source đã tái hiện

`GET /api/v1/projects/{projectId}/ai-videos/{workId}/telemetry`

Cũ: action Get thiếu WebCookieEligible, trong khi Discover/ListDetections đã opt-in. HTTP có PM active + membership hiện hành + existing completed REAL work với verified video, Web login hợp lệ nhưng GET401 `auth_unauthorized` đã tái hiện trên SQL cô lập. Sửa: chỉ thêm attribute ở action GET; không mở cookie cho POST telemetry-revisions/toàn controller.

Web dùng `credentials:"include"`; GET không cần CSRF. Bearer giữ nguyên. PM cần membership project hiện hành; Supervisor/Operator vẫn theo guard cũ (Supervisor theo account/role scope đã có; Operator cần assignment nguồn hiện hành). Work phải đúng project và nguồn REAL đủ điều kiện. ETag vẫn là head revision GUID có quote, không đổi sang dataset rowversion. Không có telemetry thì200 với `status:"MISSING_TELEMETRY"`, không phải lỗi auth. Giữ `positionMeaning:"DRONE_REFERENCE_NOT_GROUND_LOCATION"`; tọa độ drone không phải điểm hư hỏng đất.

Ví dụ shape:

```json
{"workId":"<work-id>","attemptId":"<attempt-id>","sourceVideoFileId":"<file-id>","headRevisionId":"00000000-0000-0000-0000-000000000000","status":"MISSING_TELEMETRY","positionMeaning":"DRONE_REFERENCE_NOT_GROUND_LOCATION","intervals":[],"revisions":[],"measuredTelemetryStatus":"MISSING_TELEMETRY","warning":"error when get srt"}
```

401 `auth_unauthorized` khi thiếu/invalid/revoked session, JSON ProblemDetails không redirect.403 `access_forbidden` khi PM ngoài project/mất membership.404 `not_found` khi resource sai/missing.409 `telemetry_source_not_ready`/`telemetry_changed_retry_read` theo guard nguồn/head hiện hành. Không thêm CSRF hoặc nới CORS/cookie. POST revision vẫn Bearer theo contract cũ, không được mở bằng cookie trong đợt này.

FE retest: Web PM đúng project GET200 + head/ETag; PM ngoài project403; phiên bị logout/revoke401; POST cookie vẫn không được mở. Không tự đổi GPS semantics.

## 2. GET plan — BE đã có version từ074ee598

`GET /api/v1/survey-plans/{planId}` (BAND_V1), quyền PM/Sup/Operator theo scope hiện hành; Web cookie/Bearer giữ nguyên. Đường source: ReadPlanAsync → ReadOccurrencesAsync → ToOccurrenceView dùng Base64 của chính `SurveyPlanOccurrence.RowVersion` → SurveyV2Service.ToPlan truyền item.Version → SurveyPlanOccurrenceDto.Version → HTTP JSON. Không thêm field trùng, không tạo/backfill occurrence hoặc sửa row khi GET.

```json
{"occurrences":[{"id":"<occurrence-id>","plannedStartAt":"2026-09-30T01:00:00+00:00","plannedEndAt":"2026-10-01T01:00:00+00:00","status":"SCHEDULED","surveyPlanId":null,"version":"<base64-occurrence-rowversion>"}]}
```

Đây là shape minh họa; JSON HTTP fixture thật kèm bên dưới. Nếu legacy không có occurrences thì giữ omit/null/không có lượt theo response hiện hành, không tự sinh lịch.

Dời lượt chưa materialize: `POST /api/v1/survey-plans/{planId}/occurrences/{occurrenceId}/postpone`, PM có quyền project. Body `{"plannedAt":"<UTC-or-offset-instant>","reason":"<reason>"}`; `Idempotency-Key` và `If-Match:"<occurrences[].version>"`, cookie + `X-CSRF-TOKEN` lấy từ `/api/v1/auth/web/csrf`. Không dùng plan/task version hoặc version từ receipt cũ thay GET mới. Replay đúng key/body/If-Match giữ kết quả cũ; ý định mới GET và key mới. Version cũ412 `concurrency_conflict`; lượt đã materialize409 `survey_occurrence_materialized`, dùng POST plan lượt `/postpone` và ETag plan đó (contract V2 chỉ reason). Giữ lỗi schedule/warranty/CSRF/permission hiện hành.

FE retest bằng GET mới (phiên mới sau reload), lấy version đúng id, postpone, GET lại; đúng slot đổi version/nội dung, slot khác giữ nguyên. Không yêu cầu mọi version bắt buộc khác nhau như một quy tắc business. Case FE báo correlation `9d93ad50-f3f6-4b56-9eb6-d60eeeb9f5d9` chưa nối được log instance, không kết luận do legacy.

## 3. Notification GET metadata — BE đã đáp ứng từ074ee598

`GET /api/v1/notifications?limit=30` và `GET /api/v1/notifications/{notificationId}`. Bearer/Web session theo cơ chế hiện hành; GET không CSRF. Recipient và nguồn/quyền project/task giữ guard cũ. Active DI là H6ProtectedNotificationRepository: list/detail đều enrich ReadMetadataAsync theo batch sau Visible; NotificationService map DTO. Null DTO property chỉ omit trên receipt/nhánh không có enrichment, không sửa receipt lịch sử.

Mọi notification mà GET cho đọc đều có object này, đủ8key kể cả null:

```json
{"metadata":{"eventCode":null,"senderKind":null,"projectId":null,"taskId":null,"taskProjectId":null,"taskCode":null,"datasetId":null,"assessmentId":null}}
```

Legacy/unresolved không suy SYSTEM/code/ID từ message. Nguồn verified occurrence/lineage mới có từng field tương ứng; taskCode lấy task lưu, không tạo từ UUID. Không thêm lookup scope tuần tự từng row, không đổi priority/read/ACK/version/hash. Recipient khác/mất nguồn quyền giữ404/filter/403 theo route cũ; lỗi GET notification missing `notification_not_found`. Mutation/replay cũ không bị rewrite để thêm metadata; sau đánh dấu đọc luôn GET mới để lấy projection hiện hành.

FE retest cả list/detail cùng id, so đủ key/null, đánh dấu đọc rồi fresh GET. Dùng `/scope` để mở nguồn theo contract cũ; metadata không cấp thêm quyền. Case FE báo correlation `51861e0e-889a-44d6-b2a5-fa8b43a8f164` chưa nối được instance/log, không mặc định DB trống hoặc legacy vì FE báo dữ liệu mới.

## Runtime: UNKNOWN, không gọi cả ba mục đã FIXED trên server

Hostname kiểm `https://roadguardsystem.tail79aea8.ts.net`; `/health` trả200 Healthy với TLS verification bình thường lúc kiểm2026-11-30. DNS public resolve được. Điều này chỉ chứng minh reachability/health. Không xác minh active release SHA, container ID/image digest/revision label hoặc binary đang xử lý ba GET.

Đường quản trị repo ghi `dev@100.81.253.113`: SSH strict host-key + BatchMode + bounded ConnectTimeout bị timeout port22. Không truy cập Funnel/proxy/upstream/container/active-release/receipt, không tìm được hai correlation trong log, không có session test deploy được xác minh cho ba GET trong phiên này. Không dump env/secret hoặc dò/reset account. Không retry rollout/restart hay thay config. Cần đường quản trị hiện hành truy cập được và phiên test được cấp đúng project để nối request→instance; sau đó đối chiếu response cùng correlation và revision. Chưa đủ căn cứ phân loại hai mục source đã đúng thành runtime cũ hay route/DI khác; giữ trạng thái chưa xác minh server.

Không migration/config mới. Source update chưa đồng nghĩa server cập nhật. Server dùng automation/release được duyệt, không yêu cầu FE pull/build BE local. Nhánh deploy không được thay trong đợt này.

## Tin sẵn gửi FE, chưa tự gửi

> BE đã sửa opt-in Web cookie cho đúng GET telemetry; Bearer giữ nguyên, GET không cần CSRF và POST revision không được mở thêm. Với kế hoạch, GET plan hiện trả occurrences[].version từ rowversion đúng lượt: dùng giá trị này cho If-Match khi dời lượt chưa materialize; lượt đã materialize dùng plan lượt/ETag tương ứng. Notification list/detail có metadata đủ8key nullable; đọc lại bằng fresh GET sau đánh dấu đọc, không lấy mutation/replay làm projection hiện hành. Hai phần readback đã có từ074ee598 và được kiểm lại HTTP/SQL, không thêm API hay nới guard. Source sẽ bàn giao trên develop; server đang phục vụ chưa được xác minh SHA/image vì SSH quản trị timeout, health200 không chứng minh bản sửa đã rollout. Nhờ retest bằng phiên mới, giữ URL/correlation của response còn thiếu để đối chiếu đúng upstream.


## JSON HTTP thật từ fixture cô lập

Các ID sau không phải ID runtime/server; không dùng làm request FE.

Telemetry GET200:

```json
{
  "workId": "33ab810b-4a47-4b87-9191-d56e457c52b0",
  "attemptId": "f9e1faa2-6bf1-4ae2-8124-85ccaae833cd",
  "sourceVideoFileId": "290f68f9-10be-4c18-92e5-f90489b83963",
  "headRevisionId": "00000000-0000-0000-0000-000000000000",
  "status": "MISSING_TELEMETRY",
  "positionMeaning": "DRONE_REFERENCE_NOT_GROUND_LOCATION",
  "intervals": [],
  "revisions": [],
  "measuredTelemetryStatus": "MISSING_TELEMETRY",
  "warning": "error when get srt"
}
```

Một occurrence chưa materialize từ GET plan mới (có đối chiếu RowVersion SQL):

```json
{
  "id": "841b6162-0598-4175-a7de-6c062fe70856",
  "plannedStartAt": "2026-10-31T01:00:00+00:00",
  "plannedEndAt": "2026-10-31T02:00:00+00:00",
  "status": "SCHEDULED",
  "surveyPlanId": null,
  "version": "AAAAAAAACIM="
}
```

Notification GET trong phiên Web mới, legacy/unresolved đủ8key null:

```json
{
  "id": "b7c80d23-ca9b-4cd7-9a36-dfd931ebebbb",
  "message": "Finite inbox body",
  "resourceId": "9edfeeec-786b-47b4-a9c5-453ad1188dfc",
  "read": false,
  "occurredAt": "2026-11-30T13:05:41.9582945+00:00",
  "version": "AAAAAAAAB+E=",
  "metadata": {
    "eventCode": null,
    "senderKind": null,
    "projectId": null,
    "taskId": null,
    "taskProjectId": null,
    "taskCode": null,
    "datasetId": null,
    "assessmentId": null
  },
  "priority": "UNKNOWN",
  "priorityPolicy": "MANDATORY_DEADLINE_V1",
  "priorityReasonCode": "DEADLINE_SOURCE_INCOMPLETE",
  "priorityEvaluatedAt": "2026-11-30T13:06:43.5209317+00:00"
}
```


## Kết quả local và giới hạn

- Repro ban đầu0PASS/1FAIL ở fixture thiếu six-class catalog: đã sửa fixture đúng source contract; không sửa production để bỏ guard AI.
- Repro hợp lệ0PASS/1FAIL tại đúng GET telemetry401 khi Web PM có membership/work thật; sau đó mới thêm action eligibility.
- Nhóm HTTP/SQL đầu71ca:69PASS/2FAIL/0SKIP. Hai fail là helper nhầm current GET với mutation receipt và test logout thiếu Idempotency-Key; đã sửa fixture/assertion đúng contract, giữ exact wire và kiểm giá trị.
- **Lượt cuối46PASS/0FAIL/0SKIP**: TelemetryWebReadSqlHttpTests1, NotificationWireAcceptanceHttpTests2, recurrence WEEKLY/MONTHLY2, ManualSwaggerContractTests41. Có overlap với lượt71; không cộng thành117 ca mới. Các nhóm AiVideoTelemetryHttpTests/P2SurveyV2ApiTests/ProtectedSourceInboxHttpTests/RemainingSourceInboxHttpTests không bị sửa vẫn dùng kết quả PASS còn phù hợp từ lượt71.
- Survey legacy Rf1003SameRowSurveyTests chạy riêng:2PASS/0FAIL/0SKIP. Không sửa source tương thích.
- TRX gate final, docs/agent, compiled discovery250classes/1825exactidentities và format file sửa/diff check đạt. Thêm1identity HTTP trong lane7; không đổi identity SQL, workflow, skip, timeout hoặc test gates.
- Release build/analyzer API cùng dependency:0error; còn warning repo, không tắt analyzer. Không chạy full API/SQL lanes/local CI. HTTP mới dùng SQL migration fixture cô lập với work/file verified/persistence production; không chạy inference AI thật, không cần đọc MinIO cho ca telemetry MISSING. Nhóm HTTP telemetry cũ dùng repository/storage fake có ghi rõ trong source test. Không gọi các test fake là E2E AI.

Lệnh chính: `dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter ...`; nhóm đầu filter6class nêu trên, lượt cuối4nhóm46ca; Rf1003 dùng --no-build. TRX/log/JSON gốc ngoài repo có thể cung cấp riêng; không dùng correlation fixture làm bằng chứng runtime. Không có migration/config mới, không thay đổi dữ liệu server hoặc rollout.

**Đã push develop; GitHub CI tự chạy, chưa theo dõi/chưa xác nhận.** Runtime image/release/correlation server vẫn UNKNOWN; cần đầu vào quản trị/phiên test đọc đúng instance để chốt nguyên nhân hai phản ánh readback trên server. Không gắn nhãn cả ba mục FIXED runtime.

## Điều tra tiếp telemetry 401 — 2026-11-30

Base điều tra `b969cf4b551671d20bbc9a9ff95787015fd470ac`. Attachment owner `689f72c9-5726-4831-bf14-bcc19102e187` chỉ cho kiểm đọc runtime; nếu có thay đổi source/test thì push develop, không push huy-review/deploy. Quyền phát hành deploy ở lượt trước không phải quyền restart/rollout trong lượt này.

### Kết nối và runtime

`CURRENT_VERIFIED`: Windows Tailscale thấy node Shared-in; `tailscale ping 100.81.253.113` có pong trực tiếp 11 ms. `Test-NetConnection ... -Port 22` trả `TcpTestSucceeded=False`, `PingSucceeded=True`. SSH user `dev` theo runbook, BatchMode + StrictHostKeyChecking=yes + ConnectTimeout=8 trả **connect timeout trước SSH handshake**. Vì vậy đây là node tới được nhưng TCP22 chưa tới được từ máy kiểm, không phải bằng chứng SSH authentication bị từ chối; chưa xác định ACL, firewall, sshd hay nguyên nhân khác. Không đổi mạng/key/host verification. Public `/health` vẫn HTTP200, TLS verification bật.

Chưa đọc được Funnel/upstream, active release, image ID/digest, binary hay logs. Ba correlation `a658528b-629c-4e4b-984d-15cd50b05ef6`, `1bbcd1f7-7b91-4c0d-a069-64f495feafd5`, `8be2904c-c762-4510-b535-866fd13273a9` **chưa nối được**, không kết luận log hết retention. SHA các nhánh không chứng minh SHA runtime. Nguyên nhân 401 thực tế vẫn `UNKNOWN`; chưa có chuỗi authenticated session/telemetry/session trên server do không có phiên test được cấp và đường quản trị chưa truy cập được. Không dùng correlation local thay correlation FE.

### Session200 không đủ kết luận telemetry đã qua auth

Source `WebAuthController.Session` chọn trực tiếp scheme RoadGuardWeb, `TouchWebSessionAsync(...allowMustChangePassword:true)`. `WebCookieConfiguration` chọn Bearer khi có Authorization header (kể cả rỗng); khi không có header này, chọn cookie nếu endpoint eligible và có cookie đúng tên. Telemetry GET đã có attribute; không thêm lại. Cookie validator kiểm sub/sid/role và authoritative account/session. `MustChangePassword` chỉ được miễn ở các route cho đổi mật khẩu/session/CSRF/logout/me, không ở telemetry.

Test SQL/HTTP mở rộng giữ cùng identity cũ kiểm cùng cookie, không Authorization, GET không CSRF: account bình thường `session200(false) → telemetry200 → session200(false)`; thay flag **chỉ trên DB fixture cô lập**: `session200(true) → telemetry401 auth_unauthorized (không Location) → session200(true)`; khôi phục flag fixture thì telemetry200. Đây là tái hiện chính sách, **không phải xác nhận flag của PM trên server**. Invalid ticket, anonymous, logout/revoked, membership hết hiệu lực, PM ngoài project, Bearer và POST revision cookie tiếp tục được kiểm. Không đổi production guard, request/response/security/OpenAPI hoặc migration.

FE đọc `mustChangePassword` của session đang dùng: nếu true, dùng luồng đổi mật khẩu đã xác thực hiện hành rồi đăng nhập lại; không tự reset/clear flag. Nếu false, loại nhánh đó và tiếp tục trace instance/scheme; không đổi sang Bearer hoặc thêm CSRF cho GET để chữa triệu chứng. Không gửi cookie/password/token vào chat.

### Bước còn cần người quản trị

Cho phép TCP22 từ node Windows tới server theo đường quản trị được duyệt (kiểm ACL/firewall/sshd từ phía server; không mở Internet tùy tiện). Khi vào được, đối chiếu Funnel → upstream → container → image/revision/binary, rồi tìm ba correlation và chỉ ghi metadata auth không chứa credential. Nếu binary cũ: dùng quy trình release được duyệt với expected active SHA và target đã kiểm, bảo toàn image/key ring/DB; chỉ rollout khi có quyền vận hành riêng. Nếu binary đúng: đối chiếu path/endpoint metadata, presence của Authorization/cookie, scheme, validator outcome và instance/session store. Không restart, sửa proxy, DB, migration hay rollout trong lượt điều tra này. Không tuyên bố FIXED runtime khi chưa GET lại đúng instance.

### Kiểm chứng bổ sung, chốt 2026-12-01

Lượt đầu hai class: **7 PASS / 1 FAIL / 0 SKIP**. Fail telemetry ở fixture trước HTTP: `now` lấy trước khâu tạo work; `PrepareAsync` dùng UTC hiện hành cho NextPollAt, nên `ClaimAsync(now+1s)` có thể chưa tới thời điểm được claim. Sửa test lấy giờ sau prepare và assert work khác null; không tăng timeout hoặc đổi production. Chạy lại toàn class telemetry (1 identity): **1 PASS / 0 FAIL / 0 SKIP**; 7 ca `Huy01WebTransportTests` không đổi giữ kết quả trước, không cộng các lượt thành test mới. Test mới kiểm thành công cả chuỗi200/200/200 và200/401/200 nêu trên với SQL thật cô lập, actual HTTP/auth/DI/repository. Không chạy AI inference hoặc MinIO; không cần chúng cho dữ liệu MISSING_TELEMETRY.

SDK10.0.401; `dotnet test ... -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~TelemetryWebReadSqlHttpTests` build analyzer bật đạt (còn warnings repo), TRX gate `Verify-TestResults.ps1` đạt cho lượt cuối. Format verify file sửa trên `RoadGuardSystem.slnx`, docs/agent guidance và diff check đạt. Lệnh format đầu dùng nhầm tên `.sln` không tồn tại đã chạy lại đúng `.slnx`; không sửa source để bỏ kiểm. Không thêm/đổi identity, manifest hoặc snapshot OpenAPI. Không full API/SQL lane, không kiểm runtime authenticated.

## SSH được cấp mới: nguồn capture chưa chứng minh live — 2026-12-01

Theo owner attachment `83916a2c-b085-4969-b3c1-7bc4adfa573e`, dùng user `huy`, key riêng `roadguard-huy`, `IdentitiesOnly=yes`, `BatchMode=yes`, `StrictHostKeyChecking=yes`. Không đọc private key hoặc dò quyền shell/sudo/Docker. Hai command được cấp `status` và `logs` **đều exit0**. Điều này thay thế blocker truy cập cũ bằng `dev`; không còn báo mọi đường SSH đều timeout.

| Bằng chứng | Thời điểm Asia/Saigon | Kết quả và giới hạn |
|---|---|---|
| Gọi `status` | 2026-12-01 01:33:27–28 +07 | Output ghi capture `2026-11-30T18:26:25Z`, tức01:26:25 +07; active release7cbe920, API tag7cbe920, tên containerroadguard-server-api-1; bốn service healthy trong tập trả về |
| Gọi `logs` | 01:33:28 +07 | Cùng capture/release; last24h bounded tail, filtered API/AI counts; `No matching events in the captured window` |
| Gọi lại `status` | 01:34:26 +07 | Capture/time/release/container output không đổi; không có bằng chứng command đã refresh nguồn |
| HTTPS health trực tiếp | 01:34:39 +07 | HTTP200 với TLS verification; không chứng minh image/binary/request instance |

Đây là **tập trạng thái có timestamp cũ hơn lúc gọi**, không được xem là live capture mới. Chưa có source wrapper/refresh protocol để kết luận cơ chế cache, lịch refresh hay nguồn dữ liệu bên trong. Tìm trong repo `deploy`, `planning`, `.github` không thấy key/wrapper hay các chuỗi output capture này. `manage.sh status` trong repo chạy TLS health + compose ps; `manage.sh logs` trả compose tail100 API/AI/SQL/MinIO, khác output đã lọc có timestamp của đường SSH được cấp. Không tự gọi manage.sh, shell, help hoặc lệnh không được liệt kê để vượt giới hạn wrapper. “No matching events” không chứng minh request không tới server, log hết retention hoặc không có lỗi; chưa biết predicate/filter thực tế hay correlation có nằm trong tập đầu vào không.

Fetch tại lượt này: develop `081321b96ff1230c42c0f3d5838bf600aa4dbf67`, deploy `b969cf4b551671d20bbc9a9ff95787015fd470ac`, huy-review `204180b01ad75e7d63de86071c08f9f201c16a2c`. Source diff7cbe920→b969cf4 xác nhận bổ sung action attribute GET telemetry; **nếu** binary thực sự là7cbe920 chưa sửa thì không có opt-in này. Tag/release trong capture chưa chứng minh binary đang phục vụ FE; chưa có image ID/digest/revision label, mapping Funnel→upstream, receipt hoặc request→instance.

### Automation đã đọc một lần

[Run push deploy46428900941](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/46428900941) đúng SHA b969cf4, kết thúc SUCCESS lúc2026-11-30T13:37:45Z; danh sách23job đều success. Đây là `RoadGuard Continuous Integration`, không có job build/activate/rollout server trong danh sách này. Workflow repo hiện hành `.github/workflows/ci.yml` chạy kiểm source/unit/API/SQL; runbook hướng dẫn reviewed updater nhưng không cung cấp cấu hình live của trigger bên ngoài. **Không kết luận automation chưa trigger, thất bại hoặc rollback** khi chưa có log/receipt của cơ chế đó. Không rerun/polling CI, không push deploy hoặc chạy updater. CLI GitHub ở phiên này chưa có credential; bằng chứng run/jobs được đọc qua GitHub connector đã cấp quyền, không tìm hoặc in token.

### Kết luận và đầu vào đọc tối thiểu còn thiếu

Ba correlation FE chưa được nối tới request/instance; flag MustChangePassword của phiên FE vẫn UNKNOWN. Kết luận 401 runtime chưa khép kín. Không sửa lại attribute, không đổi guard/auth/DB và không tạo bản sửa production giả. Kết quả SQL HTTP từ081321b còn phù hợp, không chạy lại test hay full suite cho lần chỉ cập nhật tài liệu này.

Cần leader cung cấp output đọc mới hoặc cấp command read-only được whitelist cho:

1. Source/tài liệu wrapper: command được phép, snapshot lấy từ đâu, timestamp/freshness, cách refresh chính thức và predicate/window/tail của logs. Không cần nội dung key/authorized_keys chứa credential.
2. Capture live có UTC server: public Funnel/proxy→upstream→container; current/active-release; receipt chọn release, thời gian; container ID, image immutable ID/digest/revision label và bằng chứng binary GET telemetry có attribute. Có bao nhiêu instance/upstream phục vụ hostname.
3. Trạng thái/log release automation cho target b969cf4 (trigger/job/lock/error/rollback/receipt), chỉ trường vận hành cần thiết, không config/env/secret dump.
4. Log đúng instance cho ba correlation đã nêu và thời điểm request FE; nếu cửa sổ không còn, ghi đúng retention. Chỉ sự hiện diện header/cookie, route/metadata/scheme, auth outcome và validator outcome; không raw credential/claims. Với session, chỉ cần `mustChangePassword` của chính phiên FE để loại/xác nhận nhánh chính sách, không yêu cầu gửi cookie/password.

Nếu live xác nhận release cũ, leader xử lý cơ chế release hiện hành theo reviewed target/expected-active và backup/rollback của runbook; không chạy rollout thứ hai song song. Sau đó kiểm lại session→telemetry→session trên đúng instance. Nếu flagtrue, dùng luồng đổi mật khẩu hiện hành rồi đăng nhập lại; nếu false, tiếp tục trace, không ép Bearer/CSRF GET. Lượt này **chỉ cập nhật tài liệu**, không restart/rollout/migrate/config/DB hoặc nghiệp vụ runtime; chưa xác nhận server FIXED.
