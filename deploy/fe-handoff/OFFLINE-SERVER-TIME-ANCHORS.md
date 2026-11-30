# Mốc server và đánh giá thời gian Offline — Mobile/Web

Owner chốt ngày2026-11-30 (attachment0c889f94-f910-4b1e-ba46-c03f96bea1f4). Base `f0ed00704b8ef9357dcf64fd5755a610210029e5`. Đây là bổ sung tiếp theo [nghiệm thu NORMAL Offline](NORMAL-OFFLINE-EVIDENCE-ACCEPTANCE.md); không làm lại hoặc thay chính sách đó. Link bàn giao commit phải ghim SHA mới; không coi source đã push là runtime đã cập nhật.

## 1. Protocol lấy mốc

Dưới `/api/v1/projects/{projectId}/offline`:

| Method/path | Quyền và hành vi |
|---|---|
| POST `/time-anchors` | PM/Crew đang có quyền project, sở hữu registration đúng role; project phải Active. Lưu mốc server bằng receipt/audit trong transaction hiện có.201 lần đầu,200 replay |
| GET `/time-anchors/{anchorId}` | Chính owner còn quyền project/device.200 cùng nguồn/version đã lưu; không tạo/gia hạn. Unknown/wrong-project ID404; owner khác403 |

Dùng registration `id` từ POST `/devices`, không dùng deviceId thay registrationId. Một mốc theo actor/device/project, dùng cho nhiều task cùng scope; không cấp mốc theo từng task. Không cần If-Match. POST cần `Idempotency-Key` (printable ASCII,1–150), lưu cùng body trước gửi. Bearer giữ nguyên; phiên Web dùng `credentials:"include"`, GET `/api/v1/auth/web/csrf`, lấy `requestToken` và gửi `X-CSRF-TOKEN` cho POST. GET không cần CSRF. Response private,no-store.

```json
{
  "deviceRegistrationId":"<registration-id>",
  "requestSentMonotonicMilliseconds":10000,
  "unit":"MILLISECONDS",
  "continuityKind":"ANDROID_BOOT_COUNT",
  "continuityValue":"7"
}
```

Server trả `id`, `schemaVersion:1`, `projectId`, `actorId`, `deviceRegistrationId`, `deviceId`, `deviceRevision`, public `keyFingerprint`, `serverObservedAt`, `serverIssuedAt`, request counter/continuity đã khai, `version` SHA256, `validity:"CURRENT_DEVICE_REGISTRATION"`, `expiresAt:null`. Client không gửi server timestamp/anchor ID trong request. Unknown fields bị400. `serverObservedAt` là lúc repository nhận thao tác sau auth/pipeline, `serverIssuedAt` là clock lúc dựng mốc trước commit/response; không phải lúc điện thoại nhận response.

Không đặt TTL/tuổi mốc nghiệp vụ tùy ý. Mốc không được dùng khi registration bị revoke; GET và replay create bị409 `offline_key_revoked`. Current actor/project quyền vẫn kiểm mỗi command/replay. Nguồn phải còn ở receipt authoritative; mất/corrupt nguồn không được tự dựng lại. Anchor receipt/audit không phải token đăng nhập, không có signing secret mới. Không tự prune nguồn đang cần cho đối soát. Nguồn cũ không cấp lại quyền task hoặc kéo dài execution window.

`version` của anchor là hash nội dung bất biến, không phải rowversion item/task. Chỉ đặt vào `anchorVersion` dưới đây, không dùng làm If-Match nghiệp vụ.

## 2. Mobile thu và ký metadata

Giữ riêng wall-clock claim (`repair.start/finish.claimedAt`) và monotonic. Android dùng elapsedRealtime milliseconds **bao gồm deep sleep**, cùng boot count thực mà nền tảng cung cấp; boot count là khai báo chưa attested, không phải bằng chứng phần cứng. Không dùng DateTime.now cho monotonic, uptime bỏ sleep, hoặc random app UUID làm boot ID. Không đọc được continuity: `continuityKind:"UNAVAILABLE", continuityValue:null`; không ép người dùng bịa dữ liệu.

Trước POST lưu request-send counter và request/key. Khi nhận response **gốc**201, lưu ngay anchor/version, counter nhận và continuity. Nếu mất response/counter nhận, GET/replay chỉ giúp đối soát nguồn đã tạo, **không lấy counter nhận mới ghép với request-send cũ**. `originalExchangeObserved:false` (mặc định) hoặc counter null →INSUFFICIENT, không estimate. Muốn lấy mốc cho các sự kiện tương lai, bắt đầu exchange mới/key mới; không sửa request cũ dưới cùng key. Nếu original exchange đã được ghi bền, vẫn giữ nó khi đọc lại mốc.

START/FINISH mới có thể dùng **envelope schemaVersion2**, bổ sung `timeObservation` ở cuối envelope:

```json
{
  "anchorId":"<server-anchor-id>",
  "anchorVersion":"<anchor-version-sha256>",
  "unit":"MILLISECONDS",
  "anchorReceivedMonotonicMilliseconds":10100,
  "eventMonotonicMilliseconds":11100,
  "continuityKind":"ANDROID_BOOT_COUNT",
  "continuityValue":"7",
  "originalExchangeObserved":true
}
```

Đây là object `operations[].timeObservation`, không phải body riêng của execution-start/finish. Envelope vẫn cần originId/effectId, originalActorId, sourceDeviceId, snapshot/task/assignment/taskVersion, corePayloadHash, dependencies và typed `repair` như [protocol H5](OFFLINE-ADMISSION-UPLOAD-RESUME.md) và source `OfflineWorkflowEngine`/`OfflineContractMapping`. Schema2 chỉ cho `REPAIR_EXECUTION_START`/`REPAIR_EXECUTION_FINISH`; assessment/FIELD giữ schema1. Có thể trộn assessment1 với START/FINISH2 trong cùng batch.

Core hash của command repair không đổi. **Envelope hash ký cả schema2 và timeObservation**; manifest schema1 hiện có ký descriptor/envelopeHash, attached payload giữ nguyên ký tự/bytes theo canonicalizer. Không append metadata/ID server vào batch cũ đã ký. Null timeObservation bị omit để bytes/hash schema1 giữ nguyên; schema1 gửi metadata mới hoặc schema2 dùng kind không hỗ trợ bị400. Client cũ không gửi gì vẫn theo protocol1 và nghiệm thu bình thường. Retry cùng origin phải giữ toàn bộ metadata/hash/signature; đổi metadata dưới cùng origin bị409 `origin_content_conflict`.

DATA handover giữ anchor/registration/device/original actor nguồn. Importer PM không cấp mốc thay cho sự kiện trên máy Crew. Anchor của importer hoặc thiết bị khác bị409 trước effect. Grant/assignment/project/source checks vẫn theo workflow hiện hành.

## 3. Ý nghĩa đánh giá

`algorithm:"OFFLINE_MONOTONIC_ESTIMATE_V1"`, assessment schemaVersion1. Tính một lần tại admission, lưu `ScopeFactsJson.timeAssessment`; không ghi đè assessment trước. Readback có admissionId/anchorId/version/signedObservation và thời điểm server quan sát đánh giá. Các nguồn nhập khác nhau có admissionId riêng; đây không phải sửa căn cứ của review lịch sử. Status này là kết quả lúc admission, không phải quyền dùng mốc hiện tại: revoke về sau không viết lại snapshot cũ; command/GET anchor mới và quyền đọc resource vẫn kiểm hiện hành.

| Status | Ý nghĩa |
|---|---|
| METADATA_MISSING | Không có metadata mới; legacy không bị backfill mốc |
| INSUFFICIENT | Thiếu counter/original exchange, continuity không có/mất, hoặc thiếu metadata START để đối chiếu FINISH |
| CONSISTENT_UNDER_ASSUMPTIONS | Khai báo không mâu thuẫn với các kiểm đã công bố; có estimate có điều kiện |
| CONTRADICTORY | Counter âm/lùi, event trước lúc nhận mốc, FINISH trước START, overflow, server order/RTT hoặc estimate sau server observation không nhất quán |
| SOURCE_INVALID | Nguồn không còn đủ điều kiện dùng trong đánh giá; không phải thời gian verified. Scope/version/ID mốc giả hoặc không khớp là lỗi409 admission, không tạo effect |

Công thức, đơn vị ms (implementation dùng checked ticks):

`rtt = anchorReceivedMono - requestSentMono`

`serverInterval = serverIssuedAt - serverObservedAt`

`estimatedAt = serverIssuedAt + (eventMono - anchorReceivedMono) + (rtt - serverInterval)/2`

Chỉ có estimate nếu đủ metadata, khai báo continuity khớp và các quan hệ không mâu thuẫn. Giả định **tốc độ monotonic danh định, continuity được khai trung thực, phần độ trễ chưa quan sát cân xứng và clock server đúng theo báo cáo**. Interval server chỉ là phần đo tại repository, không bao trùm toàn bộ pipeline/commit. Không giả định issue trùng lúc Mobile nhận. RTT/serverInterval là diagnostic, không phải khoảng sai số đã chứng minh.

Drift, network/pipeline asymmetry và tampering chưa có mô hình/chứng nhận: `uncertaintyMilliseconds:null`, `uncertaintyStatus:"UNKNOWN"`, `trust:"UNATTESTED_DEVICE_ESTIMATE"`, `originalTimeVerified:false`. Không đưa ra ±vài giây, confidence hoặc độ chính xác giả. ClaimedMinusEstimateMilliseconds chỉ là chênh claim với projection, không phải kết luận gian lận hay thời gian thật. Đổi wall clock không đổi công thức estimate; wall-clock claim gốc vẫn giữ.

Mốc reconnect không xác minh ngược lịch sử: event monotonic trước counter nhận mốc bị CONTRADICTORY. Không có hardware attestation nên không bảo đảm thiết bị không bịa counter/continuity; kể cả CONSISTENT cũng **không xác minh giờ sửa chữa vật lý**.

Dữ liệu timing thiếu/mâu thuẫn chỉ là diagnostic, không trở thành gate mới để khóa nghiệm thu NORMAL. Guard chữ ký/schema/source identity sai vẫn từ chối; quyền/lineage/evidence/readiness độc lập vẫn giữ. Không dùng estimate làm VerifiedOriginalAt/VerifiedOffline, không sửa attempt/submission, không tạo FinishedDataSync, reset deadline, kết luận đúng/trễ hạn, mở FastTrack hoặc tự PM ACCEPT/final.

## 4. Mobile/Web đọc ở đâu

- API-080: `repairContext.executionTime.start.timeAssessment` và `.finish.timeAssessment`, theo assignment/binding hiện hành.
- Item GET cho PM/Sup đúng phạm vi: `executionTime.start/finish.timeAssessment`.
- Item history: `item.executionTime` hiện hành; review lịch sử vẫn pin đúng admission/submission/revision và source của quyết định. Không sửa lịch sử chỉ vì có mốc mới.
- Sync/import và GET batch/origin: `items[].admission.timeAssessment`/admission tương ứng khi có snapshot mới; source identity/quyền đọc cũ giữ nguyên.

Schema1 không thay JSON admission/receipt cũ. Execution readback của event signed legacy dựng trạng thái METADATA_MISSING từ nguồn admission gốc, không lưu fake anchor hoặc write khi GET. Online không có nguồn admission tương ứng thì timeAssessment null/omit. Luôn dùng ID/version từ đúng resource; thời gian hiển thị không phải permission.

PM vẫn đọc `executionTime.normalOfflineReview`, đánh giá đủ hồ sơ rồi chủ động POST:

`/api/v1/projects/{projectId}/repair-packages/{packageId}/items/{itemId}/tasks/{taskId}/attempts/reviews`

```json
{
  "fieldSubmissionId":"<effective-submission-id>",
  "decision":"ACCEPT",
  "reason":"Đã đối chiếu hồ sơ và chứng cứ sau sửa, hiểu giờ gốc chưa xác minh",
  "normalOfflineAcceptance":{
    "basis":"NORMAL_OFFLINE_EVIDENCE_V1",
    "evidenceReviewed":true,
    "originalTimeUnverifiedAcknowledged":true,
    "afterEvidenceConfirmed":true
  }
}
```

Header `If-Match:"<itemVersion>"` + `Idempotency-Key`; Web cookie + X-CSRF-TOKEN khi dùng phiên Web. Không lấy task ETag, history ETag hoặc anchorVersion thay itemVersion. Reason tối thiểu10 ký tự chữ/số, tối đa2000.201/200 replay như handoff f0ed007. Supervisor final NORMAL riêng; estimate không thay ba xác nhận. Legacy đã nộp không cần tạo lại FINISH/attempt/file hợp lệ. Supplement/correction đọc đúng effective revision; review cũ không tự áp sang bản mới.

## 5. Mã lỗi và retry

ProblemDetails có `code`, `correlationId` theo Offline workflow:


- 401: session/JWT không hợp lệ;403 `access_forbidden` hoặc CSRF guard hiện hành: không có scope/owner/role, không retry đổi source actor.
- 428 `idempotency_key_required`;400 `validation_error` (shape/unit/schema/unknown field/ID format), `offline_signature_invalid` (signature sai).
- 404 `not_found`: không có source/resource trong project đọc.
- 409 `idempotency_key_reused`, `origin_content_conflict`, `offline_time_anchor_invalid`, `offline_key_revoked`, `server_clock_order_invalid`, `project_not_active` hoặc guard task/admission hiện hành.

Timeout: đối soát/replay **đúng request đã lưu**; không thay body/metadata/key giữa các lần retry của cùng ý định. Metadata invalid source không có effect; đối soát batch/origin và quyền trước khi tạo ý định mới, không tự downgrade/viết lại batch đã ký để né lỗi. Khi nguồn còn hợp lệ nhưng timing INSUFFICIENT/CONTRADICTORY, giữ ACK/evidence workflow và hiển thị diagnostic; không tự chỉnh timestamp/Math.Clamp.

## 6. Persistence, triển khai và kiểm chứng

Không thêm entity/cột/migration. Anchor authoritative ở `IdempotencyRecord` operation `h5.offline.time-anchor-create.v1`, resource ID=OperationId, outcome immutable qua API, version xác minh server-owned source; audit source là registration. Assessment mới nằm JSON admission đã có, ký metadata vẫn ở retained envelope, receipt cũ không rewrite. Không có secret/config mail/AI mới. Không có TTL mới hoặc điều kiện tuổi mốc mở quyền.

Chưa xác định URL/stack Mobile/Web đang gọi; **chưa cập nhật runtime**, chưa kiểm pending migration của DB app. Không lấy container cũ làm mặc định. Khi quản trị xác định đúng instance: kiểm revision/env/Compose và pending thực tế; build từ SHA bàn giao có revision label, giữ image/DB/volume cũ, chỉ thay API theo quy trình stack. Đợt này không có migration mới; nếu runtime thiếu migration cũ thì phải backup/VERIFYONLY/restore rehearsal trước khi áp qua tác vụ được phép, không init/seeder/reset/down-v. Web sử dụng server; không yêu cầu FE pull/build BE để thay runtime. Không deploy/SSH hoặc push deploy trong task này.

Bằng chứng cuối và số lượt kiểm được ghi dưới đây; JSON thật và hai self-review nằm trong handoff/spec cùng commit. Test backend mô phỏng metadata không phải kiểm Android thực. Không chạy full API/SQL lanes hoặc full CI local, không polling GitHub CI.

## A. Tin sẵn gửi Mobile/Tùng

> Luồng PM xác nhận NORMAL Offline từ f0ed007 vẫn giữ nguyên; hồ sơ cũ không cần tạo lại FINISH/attempt/ảnh hợp lệ. Mobile đọc API-080 executionTime/normalOfflineReview để đối soát. Phần mới có POST/GET offline/time-anchors theo project/device, sau đó ký timeObservation trong envelope schema2 cho START/FINISH. Cần lưu counter gửi/nhận response gốc và counter lúc sự kiện bằng elapsedRealtime gồm sleep, boot count nền tảng nếu lấy được. Không có continuity hoặc mất response gốc thì khai UNAVAILABLE/null/originalExchangeObserved:false, không bịa boot ID hay ghép counter nhận của replay. Retry/handover giữ đúng signed request và source device/actor; PM nhập hộ không cấp mốc thay máy nguồn. Anchor chỉ hỗ trợ estimate có giả định, không biến giờ gốc thành verified. Cần kiểm Android thật: đổi giờ, offline, app restart, reboot, reconnect và handover; backend fixture chưa chứng minh các thao tác máy thật. Cần xác minh instance đã cập nhật SHA mới trước khi retest.

## B. Tin sẵn gửi Web PM/Giám sát

> PM NORMAL_OFFLINE_EVIDENCE_V1 đã có từ f0ed007: đọc đúng effective submission/item version, kiểm hồ sơ rồi chủ động gửi attempts/reviews với ba xác nhận true và lý do; dùng If-Match item, Idempotency-Key và CSRF khi gọi bằng Web cookie. Supervisor vẫn xác nhận cuối NORMAL riêng. Phần mới bổ sung timeAssessment ở executionTime để hiển thị claim, estimate có điều kiện, status/reason và sai số UNKNOWN. CONSISTENT không phải thời gian đã verified hoặc đúng deadline; không tự tick checkbox hoặc tự ACCEPT từ diagnostic. Hồ sơ cũ không có mốc vẫn xử lý theo chính sách đã có; supplement/correction phải đọc đúng revision và không kế thừa review cũ. Source mới chưa chứng minh server FE đang gọi đã cập nhật; không yêu cầu Web pull/build backend. Contract/JSON và giới hạn ở handoff ghim SHA.


## JSON thực từ HTTP fixture cô lập

ID chỉ có ý nghĩa trong fixture test, không phải tài khoản/task runtime. Anchor response201:

```json
{
  "id": "06f0a20e-c105-4a59-8c6e-1f9ae763c1ef",
  "schemaVersion": 1,
  "projectId": "c1d22c30-00c1-44cc-b2be-9a464ffd9a29",
  "actorId": "9dd966a2-0393-4348-939d-9c708a2120bc",
  "deviceRegistrationId": "ca85c16f-ca66-4c1a-acdb-aa675a3535ba",
  "deviceId": "4e215dd1-0867-4270-b021-65bfc2411ad8",
  "deviceRevision": 1,
  "keyFingerprint": "c7b73d8adbdd5d50e0d2edd7bf062357f70c923aa203323f55717f9cb1a6786d",
  "serverObservedAt": "2026-11-30T08:42:47.5267555+00:00",
  "serverIssuedAt": "2026-11-30T08:42:47.5267555+00:00",
  "requestSentMonotonicMilliseconds": 10000,
  "unit": "MILLISECONDS",
  "continuityKind": "ANDROID_BOOT_COUNT",
  "continuityValue": "7",
  "version": "0d718485f00fe0c5a5e6cb576a0bce82d5a933bbcf29807c522f00db7be3fb91",
  "validity": "CURRENT_DEVICE_REGISTRATION",
  "expiresAt": null
}
```

Trích START readback sau PM ACCEPT (thời gian gốc vẫn null/UNCERTAIN):

```json
{
  "effectId": "e3bb486c-3989-4771-9567-bd9b48a44f2c",
  "originId": "e3bb486c-3989-4771-9567-bd9b48a44f2c",
  "originalActorId": "449271a1-af52-415f-b318-04022f1470f2",
  "contentHash": "73756a50a59556b19204a59928ab04ab891dc5f1811793b6115454e9d8257604",
  "claimedAt": "2026-11-30T08:41:05.7890514+00:00",
  "serverReceivedAt": "2026-11-30T08:42:04.7890514+00:00",
  "verifiedOriginalAt": null,
  "timeProvenance": "UNCERTAIN",
  "timeAssessment": {
    "algorithm": "OFFLINE_MONOTONIC_ESTIMATE_V1",
    "schemaVersion": 1,
    "status": "CONSISTENT_UNDER_ASSUMPTIONS",
    "reasons": [
      "UNATTESTED_CONTINUITY",
      "CLOCK_DRIFT_UNKNOWN",
      "NETWORK_ASYMMETRY_UNKNOWN"
    ],
    "anchorId": "8b89ec0d-1421-43c8-bd7e-af7345d23400",
    "anchorVersion": "d6d92ee587d664bc5975f9ee0e325a1e00d318b35f57544de1bb6e281c4d103a",
    "signedObservation": {
      "anchorId": "8b89ec0d-1421-43c8-bd7e-af7345d23400",
      "anchorVersion": "d6d92ee587d664bc5975f9ee0e325a1e00d318b35f57544de1bb6e281c4d103a",
      "unit": "MILLISECONDS",
      "anchorReceivedMonotonicMilliseconds": 10100,
      "eventMonotonicMilliseconds": 11100,
      "continuityKind": "ANDROID_BOOT_COUNT",
      "continuityValue": "7",
      "originalExchangeObserved": true
    },
    "serverObservedAt": "2026-11-30T08:42:04.7890514+00:00",
    "estimatedAt": "2026-11-30T08:41:05.8390514+00:00",
    "roundTripMilliseconds": 100,
    "serverProcessingMilliseconds": 0,
    "claimedMinusEstimateMilliseconds": -50,
    "uncertaintyMilliseconds": null,
    "uncertaintyStatus": "UNKNOWN",
    "trust": "UNATTESTED_DEVICE_ESTIMATE",
    "originalTimeVerified": false,
    "admissionId": "d849a4fa-cb7d-4d97-9fd8-1e52f4604e7e"
  }
}
```

Cùng ca này PM ACCEPT201, Supervisor final201; finalStatus trong evidence = 201. Estimate không được chép vào VerifiedOriginalAt hoặc attempt snapshot.


## Kiểm chứng cuối — CURRENT_VERIFIED, không phải nghiệm thu FE

| Lượt | PASS / FAIL / SKIP | Nội dung/giới hạn |
|---|---|---|
| HTTP đầu |1 /1 /0|Bearer dùng clock test tương lai gặp401; sửa fixture clock, không sửa JWT guard |
| API tập trung ban đầu |45 /0 /0|Anchor/2journey có metadata, Swagger/inventory; bị bao phủ/trùng các lượt sau |
| API hồi quy trung gian |16 /1 /0|History test dùng Last khi nhiều review cùng clock; sửa lookup đúng reviewId, không giảm assertion |
| API delivery bị ngắt |CHƯA CÓ KẾT QUẢ CUỐI|Có source-excerpt mismatch sau format; log giữ lại, không coi là PASS |
| **API cuối** |**60 /0 /0**|Toàn CloseoutNormalJourneyHttpTests10ca, anchor1, admission7, ManualSwagger41, route inventory1 |
| **Anonymous boundary mới** |**2 /0 /0**|Sinh từ snapshot cho hai route mới, chạy riêng; không chạy lại toàn bộ boundary theory |
| Unit đầu |119 /0 /0|Trùng với unit cuối, trước bổ sung guard originalExchangeObserved |
| **Unit cuối** |**120 /0 /0**|Evaluator theo identity trong TRX; domain NORMAL/FastTrack, legacy canonical hash, source resource pin, model regression. Không cộng với119 |
| **SQL tập trung** |**28 /0 /0**|H5OfflineRepairSqlTests + H4RepairExecutionSqlTests; SQL test cô lập, storage mock của SQL fixture |
| Gates |PASS|TRX final, docs/agent, compiled discovery249classes/1824identities; format file sửa, git diff--check |

Không cộng các lượt trùng thành số ca mới. Lượt API cuối dùng fixture SQL riêng từng journey và MinIO thật riêng cho signed Offline; upload/partPUT/complete/production verifier/byte readback, signed admission, NORMAL explicit review và Sup final thực thi. Fixture mô phỏng metadata/clock, không phải Android/hardware attestation hoặc giờ sửa chữa thực tế. Online NORMAL trong cùng class vẫn dùng storage fixture như baseline. SQL28 không thay bằng chứng MinIO của HTTP.

Hai ca journey có estimate (direct/handover), một ca UNAVAILABLE vẫn ACCEPT/final, legacy direct/handover giữ nhánh f0ed007. Kiểm fake/version/foreign-device/foreign-actor anchor, signature lỗi, signed metadata khác cùng origin, retry, CSRF/owner/project/revoke, fresh session, uncertainty null, current decision/history, supplement/correction/PDF và deadline không tạo verified time. Unit kiểm counter âm/lùi/overflow, boot mismatch, replay exchange, thiếu metadata, độ trễ/server order, wall clock đổi, FINISH/START order và estimate sau thời điểm server quan sát.

Release build/analyzer trên API/Unit/IntegrationTests không tắt analyzer;0error, warning repo vẫn có. Không đổi model/migration, không sửa workflow/gate/skip/timeout. Source excerpt đồng bộ theo file hiện hành; OpenAPI chỉ thêm2path và7schema liên quan, route cũ giữ nguyên. Chưa chạy full API/SQL lanes/local CI, Android thực, Web UI hoặc runtime/server FE.

**Source đã push sẽ không đồng nghĩa runtime đã cập nhật.** CI tự chạy, chưa theo dõi/chưa xác nhận. Dùng link commit ghim SHA trong bàn giao, không lấy CI cũ làm kết quả SHA mới.
