# FIELD policy point R2 — contract tích hợp BE/Web/Mobile

## R2 online

Áp dụng cho lệnh trực tuyến khi dự án đã bật tính năng. Kiểm tra phiên bản triển khai trước khi nghiệm thu. Không thay URL, DTO, quyền hoặc cơ chế phát lại.

- **Web PM** có thể giao các việc độc lập trên cùng tuyến. Không yêu cầu SUP tạo Coverage trước. PM tự điều phối nhân sự và thời gian. Vị trí trùng nhau không chứng minh hai nguồn là cùng một lỗi. Lập NORMAL vẫn cần kiểm cả `eligible` và lý do khi API kiểm tra trả 200.
- **Mobile Crew** dùng kết quả assessment hiện hành, ETag và đúng chuỗi ID bên dưới. Đừng tự chặn theo Coverage cũ. Lệnh START đánh giá lại điều kiện và không sửa lịch sử. Chỉ đo hoặc vượt ngưỡng thì dùng nhánh chuyển NORMAL khi đủ điều kiện. Không tạo START thay thế. Giữ kiểm tra GPS, vị trí, ảnh, hạn và thiết bị. Quy tắc offline ký số không thay đổi.
- **Nguồn phát sinh** có thể còn `PENDING_PM` lúc START. Trước ACCEPT, PM phải đối soát nguồn. Nếu nhận `409 point_source_decision_required`, đọc lại nguồn và quyết định trước khi duyệt. Hai nguồn khác nhau có thể đã được thi công trước khi biết chúng trùng nhau.
- **PM duyệt và xác nhận** từng kết quả. Khi một kết quả đã xác nhận cho cùng lỗi và cùng phần việc, lần xác nhận trùng trả `409 point_admission_denied` với `FIELD_SCOPE_CONFLICT`. Đọc lại điểm và lịch sử, đối chiếu ảnh và khối lượng, dùng REJECT kèm lý do cho kết quả trùng. Giữ cả hai hồ sơ. SUP không duyệt thay PM. Nếu mất phản hồi, đọc lại trước khi thử lại, giữ nguyên khóa và nội dung cho cùng lệnh.

Trạng thái: BE local, cờ mặc định tắt, chưa push hoặc deploy. Base `9213841e3821d0925b672c15036d80df8147f41c`; worktree `D:\RG-defect-group-batch`. Bản này chỉ mô tả opt-in mới; xem phạm vi đã kiểm tại mục 15. Không hiểu tài liệu này là production đã bật.

## 1. Quyết định M0 và cách tận dụng luồng cũ

- Giữ màn giao đo/task/batch, upload, point, review, NORMAL và cơ chế offline hiện hữu. Không yêu cầu xây lại Web/Mobile.
- PM giao `measurementExecutionMode=MEASURE_ONLY`: chỉ đo. Không cần policy FastTrack; publish policy sau đó không tự đổi quyền của task này.
- PM giao `POLICY_CONDITIONAL_REPAIR`: phải chọn immutable `policySetRevisionId` đã publish, còn hiệu lực, có rule đúng loại lỗi và bao toàn bộ phạm vi giao. Batch dùng chung mode/set; từng item được kiểm riêng, lỗi một item thì dispatch không tạo dở.
- Một set có nhiều rule trỏ immutable RepairPolicyRevision có sẵn, phân biệt defect type/route/segment/phạm vi/hiệu lực. Không tự publish policy và không chọn rule thuận lợi khi nhiều rule cùng áp dụng.
- Assigned Defect dùng lại Defect thật của task; không tạo FieldDiscovery giả. Lỗi mới B/C có FieldDiscovery thật, PM xác minh nguồn riêng.
- Từng điểm đủ điều kiện được START, không chờ đo hết lô và không gọi API cấp grant tay. BE vẫn kiểm assignment, membership, file VERIFIED, vị trí, policy, coverage, phạm vi và cửa sổ gốc.
- Đo đủ vượt ngưỡng/không có policy phù hợp có thể nộp referral NORMAL. Referral không phải FIELD CONFIRM, không tự hoàn tất task và không tự cấp quyền sửa NORMAL.
- NORMAL vẫn qua gói/plan và SUP duyệt. Hồ sơ đo được PM chấp nhận là nguồn typed riêng, không chèn submission/review FIELD giả.
- Point flow3 và signed protocol4 là hai discriminator khác nhau. Không đổi body/hash của queue V1/V2/V3 đã tồn tại.

## 2. Feature và tài nguyên

Cờ mới: `Features:FieldPointPolicyAuthorityEnabled`, mặc định false khi chưa cấu hình. Chỉ đề xuất bật sau nghiệm chứng và phát hành riêng. Không đổi cờ/config Ubuntu trong task này.

Feature tắt chặn tạo point policy/START mới. History, receipt, kết quả đã thực hiện và xử lý an toàn vẫn cần đọc/tiếp tục trong quyền hiện hành.

Tài nguyên mới local:
`FieldPolicySetRevisions`, `FieldPolicyTaskIntents`, `FieldPolicyPointExecutions`, `FieldPolicyPointEntries`, `FieldPolicyNormalReferrals`, `FieldPolicyNormalPlanSources`.
Bảng/grant/point legacy giữ nghĩa cũ. SQL giữ immutable history, context/pointer checks và guard downgrade khi đã có dữ liệu.

## 3. Quy ước HTTP

P = `/api/v1/projects/{projectId}`; T = `P/field-inspection-tasks/{taskId}`; B = `P/field-repair-points/{pointId}`.

- Bearer Mobile hoặc cookie Web theo API hiện có. Cookie unsafe request vẫn cần CSRF.
- Command có `Idempotency-Key` ổn định cho đúng ý định; không đổi body khi retry key cũ.
- `If-Match` dùng strong quoted ETag của đúng tài nguyên. Task ETag lấy từ GET task; ETag của một kết quả lệnh không mặc định là ETag task.
- `version`, `sourceVersion`, `subjectVersion.version`, fileVersion và storage ETag khác mục đích. Không dùng thay nhau.
- Response private/no-store; lỗi ProblemDetails có code và correlationId. 201 là effect committed, không tự mang nghĩa “đã sửa xong”.
- Giữ UUID đầy đủ khi gọi API.

## 4. Publish/chọn policy set

Tận dụng API policy draft/publish/revoke cũ để có RepairPolicyRevision thật. Sau đó:

| API | Role/header | Nghĩa |
|---|---|---|
| POST P/field-policy-sets | PM + key | Publish immutable binding set |
| GET P/field-policy-sets | PM/SUP | Danh sách theo dự án, state/search/afterId/limit. Xem [hướng dẫn Web mục 3.2](ROADGUARD_WEB_FASTTRACK_R2.md) |
| GET P/field-policy-sets/{setId} | PM/SUP; Crew trong assignment | Đọc rules và version |
| POST P/field-policy-sets/{setId}/revocations | PM + key + set If-Match | Chặn quyền START mới |

Body publish:

```json
{
  "originId": "<stable-set-id>",
  "name": "Policy sửa nhỏ tuyến đang phụ trách",
  "effectiveFrom": "<UTC ISO-8601>",
  "effectiveTo": "<UTC ISO-8601>",
  "rules": [{
    "policyRevisionId": "<published-repair-policy-revision>",
    "routeVersionId": "<current-route-version>",
    "segmentId": "<actual-segment>",
    "fromMeters": 100,
    "toMeters": 200,
    "offsetFromMeters": 0,
    "offsetToMeters": 3
  }]
}
```

Không wildcard scope. Không dùng routeId thay routeVersionId. Rule overlap cùng type/route/segment bị chặn. Set expire/revoke hoặc revision revoke không được START mới; không rewrite performed facts.

## 5. Giao task/lô đo

POST task và preview/dispatch measurement batch cũ thêm hai field optional:
`measurementExecutionMode`, `policySetRevisionId`.

Omit cả hai: giữ legacy. MEASURE_ONLY không gửi policySetRevisionId. Conditional phải gửi set; `measurementScope` là JSON string chứa đủ pin:

```json
{
  "physicalRoadId": "<road>",
  "routeVersionId": "<route-version>",
  "segmentSetId": "<segment-set>",
  "segmentId": "<segment>",
  "fromMeters": 110,
  "toMeters": 115,
  "offsetFromMeters": 0.5,
  "offsetToMeters": 1.5
}
```

Các pin phải khớp field route/set ngoài body task. Không dùng `"{}"` cho conditional. Không mở lại writer/slab BTXM ngoài contract.

GET task và từng task trong GET batch đọc lại mode/set đã pin. Không suy mode từ nhãn UI, taskMode legacy hay feature flag.

## 6. Record point — đúng subject

POST T/repair-points giữ route, key và parent task If-Match:

```json
{
  "clientObservationId": "<stable-point-id>",
  "assignmentId": "<current-assignment>",
  "flowVersion": 3,
  "subjectKind": "ASSIGNED_DEFECT"
}
```

`ASSIGNED_DEFECT`: DefectId luôn là Defect thật của task. Một point trong context assignment/Defect. `DISCOVERED_SOURCE`: tạo nguồn mới thật với ID point; phải publish source bằng source-submissions.

Omit flowVersion/subjectKind giữ flow2. Không đổi point legacy thành flow3. Parent NORMAL có thể record lỗi phát sinh mới theo policy được pin rõ, không đổi mode/nghĩa vụ của task A.

Với task NORMAL gốc A, chỉ nhận DISCOVERED_SOURCE. BE chọn set của dự án đang hiệu lực tại lúc record nếu có đúng một set. Không có set thì chỉ đo. Có nhiều set thì dừng với policy_application_ambiguous, không tự chọn theo thứ tự. Từng rule vẫn phải bao đúng điểm B. Gửi ASSIGNED_DEFECT cho NORMAL hoặc chọn parent mode ngoài phạm vi trả 409 point_parent_mode_not_supported. B dùng START gốc của A, không đổi nghĩa vụ, ảnh hoặc phiên bản A.

## 7. Publish source cho lỗi phát sinh

POST B/source-submissions, key + source If-Match.
Chỉ DISCOVERED_SOURCE dùng lệnh này. Body FieldDiscoverySubmitInput cũ, grantId=null; ảnh BEFORE verified đúng point, loại lỗi/thời điểm/vị trí/số đo thật.

Nguồn lên PENDING_PM. PM dùng source decisions cũ KEEP_NEW/LINK_EXISTING/REQUEST_SUPPLEMENT/REJECT. LINK_EXISTING có target defectVersion hiện hành. Source correction cũ giữ supersedesDecisionId/reason/source+point version; sau START phải stop/incident trước; nguồn của kết quả confirmed không được đổi.

Không gọi source-submissions cho ASSIGNED_DEFECT, không yêu cầu PM xác minh lại nguồn Reporter/Drone đã accepted chỉ để cấp quyền.

## 8. Assessment và ba kết luận độc lập

POST B/assessments dùng point If-Match:

```json
{
  "originId": "<stable-assessment-origin>",
  "source": null,
  "photos": ["<FieldPointPhotoInput BEFORE/MEASUREMENT đúng contract>"],
  "policyFacts": {
    "defectTypeCode": "<actual-active-code>",
    "severity": "<enum theo OpenAPI>",
    "observedAt": "<UTC>",
    "locationProof": {
      "kind": "POSITION_CHECKLIST",
      "checklist": "SEGMENT_MARKINGS_CONFIRMED",
      "longitude": null,
      "latitude": null,
      "observedSegmentId": "<segment>",
      "observedRouteVersionId": "<route-version>",
      "observedChainageMeters": 112
    },
    "scope": "<RepairActualScopeData đầy đủ>",
    "measurements": ["<RepairFieldMeasurementData thực tế>"],
    "stopConditions": {"<policy-code>": false},
    "checklistVersion": "<pinned-policy-checklist>"
  }
}
```

Ví dụ là sơ đồ shape; các chỗ placeholder phải thay bằng object thật theo OpenAPI, không gửi nguyên chuỗi mẫu.

Flow2 vẫn gửi source legacy. Flow3 gửi source=null + policyFacts; không gửi đồng thời hai loại body.

- measurementReadiness: READY / NEEDS_SUPPLEMENT / CONFIGURATION_BLOCKED.
- fastTrackDisposition: ELIGIBLE / NORMAL_CANDIDATE / BLOCKED.
- reasonCodes của action/readback nêu điều kiện còn thiếu. ELIGIBLE riêng không phải START đã được cấp; server recheck admission khi START.
- Ngưỡng min/max inclusive. Chuẩn hóa decimal chính xác theo đơn vị cùng chiều; không round để lách ngưỡng. Thiếu/trùng/UNKNOWN/sai unit hoặc schema không biến thành “vượt ngưỡng hợp lệ”.
- GPS_CAPTURE đơn lẻ không chứng minh vị trí scope theo contract point hiện hành. Không auto tick position checklist; Crew thực sự đối chiếu segment/route/chainage và khai đúng.

Ảnh: 3–5 BEFORE + 3–5 MEASUREMENT cho assessment; khi nộp kết quả thêm 3–5 AFTER. Không trùng file/capture/checksum, không dùng ảnh B cho C. FileVersion lấy metadata sau VERIFIED.

## 9. Sửa và nghiệm thu từng điểm

Tận dụng starts/finishes/submissions/reviews/final-confirmation/incidents/stop-orders/dispositions.

1. starts body {originId,dependencyId=assessmentId}; key + point If-Match.
2. START recheck policy/schema/source/current assignment/coverage/scope/evidence/time, commit authority bằng facts thực tế.
3. finishes dependencyId=startOriginId. Không fake FINISH khi dừng sự cố.
4. submissions giữ assessmentId/startOriginId/finishOriginId và đúng BEFORE/MEASUREMENT đã pin, bổ sung AFTER.
5. PM reviews ACCEPT/REQUEST_SUPPLEMENT/REJECT. ACCEPT không tự final.
6. PM final-confirmation pin reviewId/version hiện hành. SUP không final FastTrack.
7. DISCOVERED_SOURCE phải có nguồn KEEP_NEW/LINK_EXISTING đúng loại/tuyến trước ACCEPT/final. Nguồn và kết quả là hai quyết định riêng.
8. Task cha không tự Completed vì point confirmed. Điểm đang sửa/chưa xử lý xong ngăn kết thúc công việc cha theo guard hiện hành.

Cửa sổ lấy parent START gốc đã được BE chấp nhận, tối đa 24 giờ, còn bị chặn bởi task/policy/snapshot/native authority. Không lấy lúc phát hiện B, sync, record point, snapshot mới hoặc retry làm START gốc. First START nhận ngoài cửa sổ bị chặn; không cấp hồi tố.

## 10. Chuyển đo đủ sang NORMAL

POST B/normal-referrals:
```json
{"originId":"<origin>","assessmentId":"<current-assessment>","subjectVersion":{"kind":"ASSIGNED_DEFECT","id":"<actual-defect>","version":"<raw-current-subject-version>"}}
```

Crew + key + point If-Match. Chỉ trước START, measurement READY. Một dossier cho assessment hiện hành; retry giữ receipt. Không giả AFTER/FINISH hoặc FIELD Completed.

GET point trả normalReferral {id,measuredSubmissionId,assessmentId,state,defectId,version,measurementAccepted,...}.
Kho lỗi Web có thể ghép tab nguồn đo từ GET point list `?flowVersion=3&state=NORMAL_REFERRED`; không nhét row defectId=null vào DTO Defects cũ.
Discovered pending source có thể có dossier nhưng chưa groupable; PM phải quyết định nguồn và measurement riêng.

POST B/measurement-reviews (PM + key + current point If-Match):
```json
{"originId":"<origin>","measuredSubmissionId":"<referral-id>","decision":"CONFIRM","subjectVersion":{"kind":"ASSIGNED_DEFECT","id":"<actual-defect>","version":"<subject-version>"},"reason":"Đã đối chiếu phạm vi, ảnh và số đo gốc"}
```

Decision CONFIRM/REQUEST_SUPPLEMENT/REJECT. CONFIRM cần actual accepted Defect/source và facts hợp lệ; không biến KEEP_NEW thành CONFIRM đo. PM có thể xử lý hồ sơ đo còn lưu sau khi task cũ kết thúc/đổi assignment; điều đó không phục hồi quyền Crew START.

### 10.1. Hàng chờ PM và thao tác lại

1. GET `/api/v1/projects/{projectId}/field-repair-points?flowVersion=3&state=NORMAL_REFERRED&limit=50`. Nếu cần lọc một task, thêm parentTaskId. Gửi nextCursor vào cursor với cùng tài khoản, project, limit và bộ lọc. SUP chỉ đọc point CONFIRMED, không dùng danh sách SUP làm hàng chờ PM. Không suy hàng chờ rỗng từ một trang đã lọc.
2. Đọc normalReferral.state để phân biệt PENDING_REVIEW, SUPPLEMENT_REQUIRED, REJECTED, ACCEPTED. Chỉ hiện nút xét đo khi PENDING_REVIEW. Đọc GET chi tiết mới nhất trước khi duyệt, nhất là ngay sau khi xác minh nguồn. Không dùng ETag của danh sách hoặc của file.
3. Khi chờ duyệt hoặc đã ACCEPTED, assessment đang ghim không cho ghi đè (409 point_measurement_sealed). Nếu PM yêu cầu bổ sung hoặc từ chối, Crew còn quyền có thể lập assessment mới rồi gửi referral mới. Không gửi lại cùng assessment với key khác (point_measurement_already_submitted). Đối chiếu normalReferral.assessmentId với latestAssessmentId trước khi hiển thị.
4. Sau CONFIRM đo tải lại chi tiết. Dùng id, version và contentHash của normalReferral được chấp nhận để lập gói. Khi có 409/412 lấy lại nguồn, point và phiên bản hiện hành trước khi quyết định tạo lệnh mới. Timeout chưa biết kết quả thì retry nguyên key, body và origin.

### 10.2. Trạng thái để dựng trên màn cũ

```text
RECORDED → ASSESSED
  ├─ START → IN_PROGRESS → FINISHED → PENDING_REVIEW
  │    ├─ ACCEPT → PENDING_REVIEW với latestReviewId → PM final → CONFIRMED
  │    ├─ REQUEST_SUPPLEMENT → SUPPLEMENT_REQUIRED → nộp lại
  │    └─ REJECT hoặc sự cố hợp lệ → INCIDENT_REVIEW → NORMAL_REQUIRED / SOURCE_REJECTED
  └─ Nộp đo trước START → NORMAL_REFERRED (trạng thái point)
       ├─ referral PENDING_REVIEW → ACCEPTED → gói NORMAL → SUP duyệt → giao Crew
       └─ SUPPLEMENT_REQUIRED / REJECTED → assessment mới → referral mới
```

Ví dụ một lô hai điểm cùng set. Điểm thứ nhất đo đủ, đạt ngưỡng và qua START thì Crew sửa ngay. Điểm thứ hai vượt ngưỡng thì nộp đo cho PM. Không chờ điểm thứ hai để START điểm thứ nhất. Khi PM chấp nhận số đo điểm thứ hai, chỉ tái dùng thông tin còn đúng scope và ảnh gốc đã kiểm trong NORMAL, không cộng thêm một lần thi công.

## 11. Native NORMAL và tái dùng

`measuredSource={kind:"POINT_MEASUREMENT",id:referralId,version:referralVersion,contentHash:assessmentContentHash}`.

- POST package cũ tạo nghĩa vụ scope thật bằng actual Defect/current version.
- POST item proposal cũ mode=NORMAL thêm measuredSource. Nguồn accepted phải bao scope nghĩa vụ, đúng frame/Defect/type.
- SUP approve cũ; BE recheck source. Không bỏ SUP.
- Grouping-contexts cũ chọn đúng một nguồn: legacy sourceSubmissionId/sourceHash; hoặc measuredSource, sourceSubmissionId=UUID rỗng và sourceHash="". Không gửi đồng thời hai nguồn hợp lệ.
- BE lưu sourceSubmissionId=null và measuredSourceId/version cho nhánh mới, giữ FK legacy và FK referral riêng.
- Assign/dispatch cũ recheck plan/source/reservation. PM assignment tạo explicit private reuse decisions cho BEFORE/MEASUREMENT của dossier; không đổi owner/target/storage object cũ.
- Crew native PRE_EXECUTION assessment có thể gửi measuredSource, measurements/evidence/locationProof rỗng/null để nhận facts gốc đã được chấp nhận. Đây là adoption, không phải khai Crew mới vừa chụp/đo lại.
- Nếu tự gửi số đo/ảnh mới thì dùng body native cũ. Không trộn adoption với claim mới.
- AFTER của lần sửa NORMAL vẫn chụp mới, và result/formal intake/REPAIR_CLAIM/POST_REPAIR/PM review/SUP final giữ nguyên.
- Đổi geometry, nguồn bị unlink/reject, checksum/fileVersion thay, pin không hiện hành hoặc scope conflict: invalidate và trả lỗi; không đặt freshness N ngày tùy ý.

## 12. Offline V4

API snapshot cũ thêm `prepareFieldPolicyPoints:true`, không bật cùng prepareFieldPoints/prepareFastTrackOffline. Snapshot có `fieldPolicyPointAuthority.schemaVersion=4`, actor/device/assignment, mode/set/revision/schema/scope, parentStartOriginId/originalWindowStartedAt/windowExpiresAt và point versions.

Không có parent window pin thì đo/báo/referral vẫn theo capability thực tế; không tự coi có START permission.
Snapshot mới không renew cửa sổ. Nguồn đồng hồ vật lý offline vẫn UNCERTAIN.

Envelope `schemaVersion=4`, point body/captures theo type versioned:
record/source/assess/start/finish/submit/incident/normal-referral.
Core hash thêm schemaVersion4 domain separation, không dùng hash V3.
- record body thêm flowVersion3/subjectKind.
- assess body source=null, policyFacts thật, photos=[]; capture declarations nằm trong envelope.
- source body evidence=[]; admitted BEFORE captures tạo file references thật.
- submit body photos=[]; BE dùng đúng assessment photos đã pin + admitted AFTER.
- START/FINISH có occurredAt UTC claimed; source device/actor/assignment/dependency/current authority được BE kiểm.
- Referral có thể pin subjectVersion.version="ASSESSMENT_SUBJECT" chỉ trong V4 khi dependency trỏ assessment origin đã commit và kind/id khớp subject assessment. Online phải gửi raw version thật.
- Lưu và retry nguyên exact signed envelope; ACK từng item chỉ sau effect/capture/receipt commit. Không tạo origin mới để tránh conflict.
- Handover giữ actual uploader/importer riêng original actor và signed device. Không viết lại ảnh người khác thành ảnh Crew hiện tại.
- Signed result review dùng explicit FastTrackOfflineAcceptance cũ; giờ gốc vẫn unverified. Mixed transport, thiếu durable receipt hay late first START không được hợp thức hóa.
- V1/V2/V3 tiếp tục đúng canonical payload cũ; queue cũ không tự đổi protocol.

## 13. Readback và lỗi FE cần xử lý

GET B trả flowVersion3/authorityMode/subjectKind/subjectVersion/mode/set/evaluation/referral và executionTimeBasis (NOT_STARTED/ONLINE_SERVER_OBSERVED/OFFLINE_UNCERTAIN/MIXED_UNVERIFIED).
GET list opt-in flowVersion3 dùng cursor bảo vệ, không trộn cursor flow2. History giữ immutable entry payload/hash; protected file route không trả public bucket URL.

Các nhóm lỗi cần refresh đúng tài nguyên hoặc yêu cầu bổ sung:
- precondition_required / concurrency_conflict / idempotency_key_reused / origin_content_conflict.
- feature_disabled / published_policy_set_required / applicable_policy_required / policy_application_ambiguous / policy_set_not_active.
- point_subject_changed / point_dependency_mismatch / point_admission_denied.
- evidence_scope_mismatch / point_evidence_incomplete / point_started_evidence_immutable.
- point_source_decision_required / point_confirmed_source_scope_mismatch.
- point_measurement_incomplete / point_measurement_not_current / accepted_measurement_source_required.
- point_offline_acceptance_required / point_mixed_transport_not_supported / point_offline_time_bounds_unavailable.
- field_point_work_pending / active/completed scope conflict.

## 14. Nguồn đối chiếu

- Controllers/FieldRepairPointsController.cs; DTOs/Inspections/FieldRepairPointDtos.cs.
- Repositories/Interfaces/Inspections/IFieldPolicyPointRepository.cs.
- FieldDiscoveryRepository.Policy*.cs; FieldPolicyAssignmentAdmission.cs.
- BusinessObjects/Repairs/FieldPolicy*.cs; Offline/OfflineFieldPolicyPointProtocol.cs.
- AcceptedPointMeasurementSource.cs; RepairWorkflowRepository.PointMeasurements.cs; NormalDispatchRepository.cs.
- FieldInspectionWorkflowRepository.RepairCapture.cs / Evidence.cs.
- OfflineAdmissionValidator.PolicyPoints.cs; offline snapshot/sync adapter hiện hành.
- Test FieldPolicyPointHttpTests.* và FieldPolicyPointRulesTests.cs.
- Kế hoạch gốc: planning/development/FIELD-POLICY-AUTHORITY-NORMAL-REUSE-BE-PLAN.md.

## 15. Nghiệm chứng

**CURRENT_VERIFIED · local 21/12/2026** — Worktree trên base nêu đầu tài liệu, chưa commit. Thay đổi chưa có SHA phát hành. Chỉ tính ba TRX gốc của lượt cuối trong `artifacts/policy-authority-implementation/verified-r2/`.

| Bằng chứng local | Kết quả | Phạm vi |
|---|---:|---|
| final-http.trx | 95/95 | Test host ASP.NET Core, SQL Server và MinIO cô lập. Gồm R2, regression point cũ, migration, ManualSwagger và kiểm anonymous/invalid bearer cho 5 operation mới |
| final-sql.trx | 13/13 | Rf06aSchemaInventoryTests, NormalDispatchSqlTests, FieldDiscoveryFastTrackSqlTests |
| final-unit.trx | 35/35 | Evaluator, signed protocol V4 và V3, UnifiedFlowModelTests |
| Verify-TestResults.ps1 | 143 đạt, 0 lỗi, 0 bỏ qua | 143 định danh duy nhất. Không cộng các lượt chạy trước |
| Discovery | API 2.022, SQL 931 | Khớp expectedNames, không thiếu/thừa/trùng. AI real opt-in tách riêng theo manifest, chưa chạy |
| Build và kiểm tĩnh | 0 lỗi | Build API tests còn 432 cảnh báo analyzer, gồm CA1861 tại test R2. Scoped format whitespace, git diff --check và 12 ví dụ HTTP/Postman khớp method/path OpenAPI |

**Ca nghiệp vụ tiêu biểu.** Đã kiểm lô hai điểm độc lập, lô bổ sung, từ chối conditional thiếu policy, khóa số đo chờ duyệt/đã nhận, PM đọc hàng chờ và SUP không đọc được hồ sơ chờ. Luồng vượt ngưỡng đã tới bước Crew nhận lại sáu ảnh và số đo trong PRE_EXECUTION sau gói NORMAL, SUP duyệt và giao việc. Kiểm lỗi B bắt đầu trong khi A vẫn NORMAL. Chưa chạy riêng hành trình NORMAL từ nguồn đo mới đến SUP đóng đợt trên ứng dụng.

**Offline.** Đã kiểm V4 gồm đồng bộ một gói, bàn giao, referral, replay, START đến muộn, FINISH đến muộn và từ chối đổi captureOriginId. Giờ thi công vật lý khi offline vẫn chưa được xác minh. Không tự chuyển quyền cũ sang policy mới.

**Trước khi phát hành riêng.** Ba migration theo thứ tự FieldPolicyPointAuthority, FieldPolicyNormalSourceReuse, OfflineFieldPolicyPointBindings. Có guard từ chối downgrade dữ liệu đã phát sinh. Không xóa dữ liệu để ép rollback. Cờ mặc định tắt. Chưa chạy toàn bộ CI, chưa có external review, chưa nghiệm thu Web/Android hoặc hạ tầng production.
