# FIELD-POLICY-AUTHORITY-NORMAL-REUSE — Kế hoạch Backend chi tiết
## Điểm đã giao và lỗi phát sinh: hai chế độ giao việc, authority theo policy, tái dùng đo vào NORMAL

**Quyết định R2 online ngày 22/12/2026** — PM điều phối công việc độc lập trên cùng tuyến. Thiếu Coverage hoặc giao nhau về hình học giữa các công việc khác nhau không tự chặn START. Đối chiếu định danh công việc phía server ở cả hai chiều R2 và NORMAL. Nguồn chưa được PM đối soát có thể được thi công theo policy, vì vậy phải kiểm tra lại khi duyệt và xác nhận để tránh tính trùng. Giữ ràng buộc của P1, offline ký số, lịch sử, quyền và bằng chứng. Xem [hướng dẫn Web và Mobile](../../deploy/fe-handoff/FIELD-POLICY-POINTS.md#r2-online). Quyết định này ưu tiên hơn các mô tả cũ về Coverage và chồng lấn trong tài liệu này.

**Trạng thái thực thi R2** — Đã triển khai trên worktree local. Xem quyết định M0 và [contract tích hợp, phạm vi kiểm chứng](../../deploy/fe-handoff/FIELD-POLICY-POINTS.md). Các mục 1–24 giữ bản kế hoạch ban đầu để truy vết, bao gồm những câu mô tả trạng thái trước khi giao triển khai. Khi khác biệt, ưu tiên quyết định M0 và contract đối chiếu source local.
**Revision kế hoạch:** R2, cập nhật theo FE rev2 ngày 21/12/2026. **Ngày:** 21/12/2026. **Base source:** 9213841e3821d0925b672c15036d80df8147f41c.
**Worktree:** D:\RG-defect-group-batch; branch codex/defect-group-batch. HEAD đúng base; lượt soạn R1 bắt đầu sạch, đầu lượt R2 có chính file plan R1 chưa track và được giữ/cập nhật tại chỗ. Các WIP checkout khác, Mobile và stack fixture Android ngoài phạm vi, không thao tác.
**Phạm vi lượt lập kế hoạch trước khi giao code:** duy nhất file plan này và bản Markdown xuất cho người dùng. Không migration/code/config/API calls/SSH/commit/push/deploy.
**Nguồn yêu cầu:** bản FE mới BE-HANDOFF-FASTTRACK-KHONG-CAP-QUYEN (1).md và bản trước do FE gửi; yêu cầu trực tiếp của chủ hệ thống: tận dụng point/API cũ, tự xác lập quyền theo policy, vượt ngưỡng chuyển NORMAL dùng lại số đo/ảnh, giữ offline cũ. Những câu “đã chốt” trong file FE không tự xác nhận thiết kế wire/schema dưới đây.

## M0 — Quyết định triển khai được giao trong phiên hiện tại

Status: M0 đã chốt cho triển khai local. Chủ hệ thống giao triển khai trọn plan R2, tự chốt M0; chưa push/deploy. Writer: Huy/Codex trong worktree hiện tại; một writer cho schema/DI/contract. HEAD bắt đầu9213841e; WIP ban đầu là chính plan chưa track.
Các nội dung PROPOSED bên dưới giữ để truy vết; quyết định mục này là lựa chọn kỹ thuật triển khai đã chốt theo phạm vi được giao:
1. Assignment intent mới MEASURE_ONLY không tự cấp quyền sửa điểm đã giao/lỗi con. Native NORMAL parent cho discovery context theo project policy, giữ authority của native item.
2. Conditional mode pin immutable policy-set revision gồm rules theo type và phạm vi khi create/dispatch. Không auto-rebind ở START; recheck revocation/current assignment/scope/time.
3. Giữ pending measured-source row cho discovery chưa được nhận; không tự verified Defect. Assigned Defect giữ identity/source thật; không tạo FieldDiscovery giả.
4. Storage policy execution/context riêng để giữ FK/check RuleVersion2. Reuse controllers/services/evidence/admission conventions qua typed adapter; không tháo trigger cũ.
5. Measurement readiness, FT disposition và execution admission tách. Boundary inclusive; unit conversion exact decimal và round-trip; safety/missing facts không thành normal-ready.
6. Normal referral và PM measurement-review là commands riêng có idempotency/versions; accepted typed measurement-source adapter chỉ vào seam đo trước sửa. Không nới REPAIR_CLAIM/POST_REPAIR intake.
7. Offline policy-point schema4 opt-in; V1/V2/V3 giữ bytes/receipts và clock. Original parent window và first-late-START denial không đổi.
8. Không all-items barrier; phần đo/thi công/review/final state độc lập, không fake CONFIRM/Completed.
9. Feature mặc địnhfalse cho mode mới khi code chưa phát hành; không đổi flags production đang bật.
10. Kiểm SQL/MinIO bằng tài nguyên test riêng do fixture sở hữu; không thay Android fixture. Chưa commit/push hay thao tác server.

## 1. Mục tiêu và kết quả cần đạt

**R2 mở rộng phạm vi chính:** không còn chỉ lỗi mới B/C. Bao gồm điểm/Defect đã giao qua task đơn hoặc Measurement Batch; hai chế độ giao việc; policy set có rule theo loại lỗi; policy được pin khi giao; từng điểm đạt được sửa ngay không đợi các điểm khác hoặc PM xác nhận đo trước.
Các thay đổi chính đã được đưa vào phần scope/API/data/test/milestones, không chỉ ghi ở phụ lục24.


PM chọn chế độ giao task/lô → Crew mở điểm đã giao **hoặc** ghi point phát sinh từ task đo/NORMAL được hỗ trợ → thu thập hồ sơ thực → BE đánh giá policy:
1. Hồ sơ đầy đủ + policy phù hợp + mọi guard thi công đạt: BE tự xác lập authority; Crew START/FINISH/nộp; PM hậu kiểm và final. Không cần PM cấp grant theo chuyến.
2. Hồ sơ đo đầy đủ nhưng vượt ngưỡng/ngoài policy/không có policy áp dụng: nộp hồ sơ đo, tạo referral NORMAL idempotent; hiện trong Kho lỗi dưới đúng trạng thái nguồn; dùng lại hồ sơ đã nhận, không bắt đo lại vô cớ.
3. Hồ sơ chưa đủ/sai đơn vị/không thể xác định phạm vi: trả thiếu sót cụ thể, cho bổ sung; không chuyển thành “đo đủ”.
4. Chính sách mâu thuẫn, mất assignment, scope không xác minh hoặc thiếu căn cứ bảo hành/maintenance: khóa START, giữ nguồn/bằng chứng và đường xử lý phù hợp.
5. Luồng cũ V1/V2 và point signed V3 giữ nguyên bytes, authority, receipts và ý nghĩa lịch sử. Thiết kế hỗ trợ offline mới phải version riêng, không lặng lẽ bỏ offline.

Không làm lại UI, không đổi đăng nhập/cookie/CSRF, không public bucket, không bỏ signature/time/evidence/source/coverage/replay/retention. Không sửa completed point hoặc tự mở lại nghĩa vụ đã đóng. Không bật/tắt ReportDuplicateReviewEnabled hoặc DefectGroupsEnabled; hai feature đó độc lập.

## 2. Hiện trạng đã đối chiếu — CURRENT_VERIFIED source tại base

| Seam | Source và hiện trạng | Dùng lại / còn thiếu |
|---|---|---|
| FIELD create mode | FieldInspectionWorkflowDtos.cs / FieldInspectionTask.CreateOperational | DTO hiện chưa có hai assignment modes/policy-set pin; operational TaskMode mặc định MEASURE_ONLY, native NORMAL/CONDITIONAL_FT là association khác. |
| Batch mode mapping | DefectGroupFacts.cs / DefectGroupRepository.FieldCommand | Mỗi item ToField sang create hiện có; phải mở rộng preview+dispatch thật, không chỉ UI field. |
| Point record/read | FieldDiscoveryRepository.Points.cs, FieldRepairPointsController.cs | Đã có point dưới task/assignment; source và execution riêng. RuleVersion hiện2. |
| Grant/capability | PointGrants.cs / HasPointCapabilityAsync | PM tạo FieldDiscoveryGrant + FieldPointGrantCapability; không đáp ứng mục tiêu không cấp thủ công. |
| Assessment/START | PointExecution.cs / PointAdmissionAsync; Submissions.cs / EvaluateAsync | Policy hiện lấy qua grant; thiếu grant còn làm scope resolution thiếu. Không thể chỉ xóa một if grant. |
| Policy | RepairPolicyAndAuthorization.cs; RepairPolicyRepository.cs | Published revisions immutable, revoke, rules decimal, unit, stop. Chưa có resolver chọn policy tự động theo scope đủ cho luồng mới. |
| Boundary | RepairPolicyRevision.Evaluate | Trong miền unit hiện hành: Minimum <= value <= Maximum là đạt; dưới min/trên max không đạt. |
| Time | FieldPointWindowResolver.cs | Cửa sổ từ original durable parent START, tối đa 24h và grant giới hạn; không nhận giờ điện thoại làm căn cứ. Cần tách yếu tố grant cho mode mới. |
| Source | PointSources.cs; Submissions.cs | Submit nguồn không tự tạo Defect; PM KEEP_NEW/LINK_EXISTING tách final result. |
| Chuyển NORMAL | PointExecution.cs / dispose | NORMAL_REQUIRED hiện dành execution có incident/stop/reject; cần source đã được nhận. Chưa có referral đo đủ trước START. |
| NORMAL grouping | NormalDispatchRepository.cs | Đòi FieldInspectionSubmission READY + review CONFIRM, source hash, route/chainage/frame đúng; chưa đọc measured dossier của point. |
| Evidence reuse | FieldInspectionWorkflowController / Evidence.cs | Có API evidence-reuse, kiểm file/provenance. Hiện chủ yếu BEFORE từ REPORTER/DRONE; không tương đương tái dùng cả measurement dossier point. |
| Signed point | PointOffline.cs/PointOfflineApply.cs, OfflineFieldPointProtocol.cs | Snapshot V3 pin grant và cửa sổ; cần mode/protocol mới, giữ nguyên V3. |
| Formal result intake | RepairWorkflowRepository.Producing.cs | Các join FieldInspectionSubmissions ở đây có guard REPAIR_CLAIM, lineage và POST_REPAIR. Không nới chúng để nhập hồ sơ đo trước sửa. |
| NORMAL/group/batch | NormalDispatchRepository.*; DEFECT-GROUP-MEASUREMENT-BATCH.md | Giữ grouping reservation/atomic dispatch, FIELD task độc lập và SUP NORMAL. |

Bằng chứng này là source, không phải test mới hoặc nghiệm thu runtime. Module map cũ có ghi thiếu route/offline ở checkpoint lịch sử; không dùng các dòng đó để phủ nhận producer hiện hành.

## 3. Phân loại các quyết định

### 3.1. TARGET_CONFIRMED từ yêu cầu trực tiếp

- Không có bước PM cấp grant theo từng chuyến cho mode mới.
- Quyền do BE xác lập từ policy, nhiệm vụ/assignment và dữ kiện thật.
- Vượt ngưỡng khi đo đủ phải có đường NORMAL tái dùng hồ sơ.
- Giữ offline cũ và WIP; không triển khai Ubuntu trong lượt kế hoạch.

### 3.2. PROPOSED — thiết kế mặc định để audit M0

- Tái sử dụng point engine/API qua subject adapter cho điểm đã giao và phát sinh; opt-in mode mới, không đổi ngầm task/point cũ.
- BE ghi **authority fact tự động**, không giả PM là người cấp và không biến CLIENT flag thành quyền.
- Nộp nguồn/assessment chưa đủ để có quyền; START vẫn recheck.
- Tách readiness đo, eligibility FastTrack và khả năng START; không gộp mọi fail thành NORMAL.
- Referral có thể hiện Kho lỗi trước khi nguồn được PM xác minh, với resourceKind rõ ràng; không tự đánh dấu Defect VERIFIED.
- Dùng một measured dossier immutable có source adapter để NORMAL đọc, không tạo FIELD submission/review CONFIRM giả.
- Giữ review/final PM hiện có; source review có thể cùng màn Web nhưng là các command/version thật.
- Online và offline mới đều nằm trong đích cuối; có thể checkpoint tuần tự, không coi chỉ online là xong toàn bộ.
- Các tên trường, enum, route và bảng mới bên dưới đều là PROPOSED, cần chốt wire tại M0 trước codegen.

### 3.3. Điểm M0 phải khóa thành contract

Không cần hỏi lại mục tiêu đã giao. M0 phải ghi quyết định cuối và kiểm ảnh hưởng:
1. Cách Kho lỗi thể hiện nguồn chờ xác minh: measured-source row hay Defect trạng thái provisional. Khuyến nghị measured-source row để không làm giả Defect đã xác minh.
2. Miền hiệu lực policy/application binding, supersede/revoke, trường hợp đồng thời nhiều policy.
3. Measurement schema tối thiểu độc lập policy; nếu không có policy vẫn phải biết thế nào là “đo đủ”.
4. Cửa sổ mode mới: giữ hạn original START, cắt bởi task/assignment/policy authority validity; không tạo24h mới.
5. Public compatibility/opt-in version và cách client cũ không thao tác point mới ngoài hiểu biết.
6. Source adapter được những producer NORMAL nào chấp nhận, loại chứng cứ nào được tái dùng.
7. Protocol offline mới, snapshot validity và action referral, giữ semantics late START cũ.
Các quyết định làm thay đổi quyền/dữ liệu/wire phải ghi rõ PROPOSED → quyết định được chủ hệ thống chấp thuận khi giao implementation; không coi file plan tự là migration/contract đã phát hành.

### 3.4. Phạm vi mới từ FE rev2 và điểm không được hiểu nhầm

- Điểm đã có Defect: cập nhật số đo/kết quả vào đúng hồ sơ đó; không tạo Defect/FieldDiscovery mới như thể Crew vừa phát hiện.
- Task đơn/lô có chế độ Chỉ đo hoặc Đo và sửa nếu đạt chính sách. Đây là assignment intent, không là admission START.
- Đo và sửa: yêu cầu published policy set phù hợp trước create/dispatch và pin revision/bindings per task/item. Chỉ đo không cần published FT policy.
- Mỗi point độc lập: item1 đủ điều kiện được sửa khi item2/item3 chưa đo. Atomicity dispatch ban đầu không trở thành barrier khi Crew thực hiện.
- Không PM grant/preapprove/CONFIRM measurement trước START của điểm đủ điều kiện. PM acceptance nguồn/đo cần cho NORMAL grouping hoặc final giữ đúng thời điểm; không chuyển thành gate FT sớm.
- Lỗi mới phát hiện trong NORMAL tiếp tục thuộc scope; không đổi mode/obligation của native NORMAL parent.
- R2 không phải yêu cầu đổi native NORMAL thành FT hoặc chuyển toàn bộ legacy MEASURE_ONLY tasks cũ sang quyền sửa.
- Các nhãn/enum/schema cụ thể vẫn PROPOSED, cần freeze M0 trước codegen.

## 4. Identity, mode và tương thích

### 4.1. Tận dụng các identity đang có

- projectId/taskId/assignmentId/Crew/device như hiện hành.
- DISCOVERED_SOURCE: pointId/sourceId theo flow phát sinh, sourceVersion khác pointVersion. ASSIGNED_DEFECT: executionPointId không được suy là FieldDiscoveryId; giữ defectId, fieldTaskId và original source links thật.
- assessment entry và source submission immutable giữ origin/hash/evidence thật.
- authorityId, measuredSubmissionId, referralId mới có nghĩa riêng; không nhét pointId vào native RepairItem/RepairDecision/FieldInspectionSubmission FK.
- defectId có thật ngay từ binding của ASSIGNED_DEFECT; chỉ DISCOVERED_SOURCE nullable đến khi KEEP_NEW/LINK_EXISTING hợp lệ. Không bắt PM xác minh lại Defect đã được chấp nhận chỉ vì tạo execution context.
- normalGroupId/itemId/obligationId lấy từ producer native thật.
- Các command vẫn key/origin stable; online entryId không tự bằng originId.

### 4.2. Opt-in dự kiến

POST task/repair-points giữ endpoint và hai field cũ. Thêm trường tùy chọn dự kiến authorityMode=PROJECT_POLICY cho client mới.
- Omit: tạo flowVersion2/LEGACY_GRANT như cũ.
- Opt-in hợp lệ + feature được phép: flowVersion3/PROJECT_POLICY.
- Chưa hỗ trợ/flag off: trả explicit feature/version error; không silently downgrade.
- Row mode immutable từ lúc record; không convert point cũ đang ký/đang START.
- GET các view cũ không nhận state lạ ngầm: mode mới phải có reader negotiation/filter mà client cũ không bị đưa sang luồng không biết. Không đổi semantics list cũ hoặc dùng filter để giấu test; có HTTP compatibility cases.
- Không thay body JSON/canonical/hash của operation đã lưu/ký.

Đây là point flowVersion, **không đồng nghĩa offline schemaVersion**.

## 5. Parent là đo đạc hay NORMAL

Điểm chung hiện là FieldInspectionTask + current assignment. Cần audit association của task NORMAL với RepairItem/obligation/native attempt:
- Đo đạc MEASURE_ONLY: record point trong đúng task đang InProgress/SupplementRequired.
- NORMAL execution task: record point vẫn dưới actual FIELD task/assignment, giữ repairContext và nghĩa vụ native.
- Không nhận packageId/itemId như taskId hoặc tạo synthetic task để lách binder.
- Parent “đã nhận nhưng chưa START” chưa đủ để mở execution point; source record theo guard contract rõ ràng.
- Parent Completed/Cancelled/membership mất quyền không cho tạo/START mới.
- Reassign giữ lịch sử actor gốc; không giao lại point cũ cho Crew mới bằng cách sửa FK.
- Point active/performed vẫn tham gia pending-work guards của parent; measured referral đã commit phải không tự giữ parent như “đang sửa” nếu chưa START.
- Không hỗ trợ một loại parent thực tế thì trả code rõ; M0 phải hoàn thành cả hai parent producer trước khi nhận scope done.

### 5.1. R2 — tạo nhiệm vụ/giao lô với hai chế độ

Contract PROPOSED additive cho POST P/field-inspection-tasks và preview/dispatch batch:
- measurementExecutionMode=MEASURE_ONLY (Chỉ đo) hoặc POLICY_CONDITIONAL_REPAIR (Đo và sửa nếu đạt policy).
- Omit giữ semantics legacy measurement-only; không map trực tiếp giá trị mới thành native task TaskMode=CONDITIONAL_FT.
- policySetRevisionId/bindingVersion là selection/pin do BE xác thực; client không có quyền chọn revision đã revoke hoặc rộng hơn scope.
- Chỉ đo dùng measurement schema/type hợp lệ nhưng không yêu cầu FT policy; metric template cần có dù chưa publish policy.
- Conditional mode: trước tạo/giao phải có published/current policy set và binding phù hợp cho Defect/type/route scope. Một item thiếu policy/ambiguous/expired thì cả dispatch fail atomic và details.defectId, không tạo task một phần.
- Preview trả selected policy pins/reasons mỗi item; dispatch recheck trong transaction, không tin eligible cũ.
- Một policy set dự án có nhiều type-rule revisions; lưu setRevision + ruleRevision/binding từng item. Không dùng một threshold/type của item1 cho cả lô.
- Mode và pins nằm trong task/assignment/batch item readback, không chỉ UI hoặc request fingerprint. Batch snapshot immutable; actual task là nơi current rights được kiểm.
- Cấm đổi mode conditional sau khi đã giao bằng một PATCH tùy ý hoặc bằng reassign không có field đó. Muốn thay intent cần command/version/reassignment semantics được M0 chốt, không auto-upgrade existing task.
- Lô bổ sung dùng intent explicit hoặc thừa kế có xác nhận; không tự lấy policy mới rồi sửa M01/pins đã ghi.

### 5.2. R2 — điểm đã giao và identity không nhân đôi

Tận dụng actual FIELD task/assignment và Defect sẵn có; subjectKind dự kiến ASSIGNED_DEFECT, binding khóa project/task/assignment/defect/version/source/frame.
Execution context được tạo/lấy lại idempotent khi mở/ghi nhận kết quả điểm, qua point API mới mode hoặc operation ensure-context đã chốt tại M0. Retry không sinh thêm Defect/task/context.
- Original source REPORTER/SURVEY/FIELD vẫn giữ nguyên. Crew measurement là evidence/measurement mới, không rewrite source gốc thành Crew source.
- Không bắt POST point/source-submissions và PM KEEP_NEW cho một Defect đã tồn tại chỉ để tái dùng code.
- Measurement cùng task có thể dùng native FIELD submissions làm source facts trước PM CONFIRM; **chỉ để evaluate/START theo policy**, không gán đo đã được PM chấp nhận.
- PM hậu kiểm sau Crew submit sửa; source facts sẵn accepted được recheck, không yêu cầu quyết định nguồn mới không có nghĩa.
- Điểm vượt ngưỡng: đo mới gắn same defectId, referral một lần, không qua pending new-source row khi nguồn cũ đã accepted.
- Task/Defect còn native measurement review state cần giữ tách repair state; không fake FIELD CONFIRM/Completed để mở START. Reader trả cả measurementProgress và repairProgress.

### 5.3. R2 — độc lập từng điểm và phạm vi Chỉ đo

Đối với **assignment intent mới** (không đổi hành vi legacy TaskMode/grant), đề xuất MEASURE_ONLY không cho policy START đối với điểm đã giao hoặc lỗi con chỉ dựa việc dự án có policy. Nguồn/đo/referral vẫn được phép theo authority. Nếu FE muốn lỗi phát sinh dưới task Chỉ đo vẫn được sửa, đó là override intent cần quyết định rõ tại M0; không tự cấp ngoài lựa chọn của PM.
POLICY_CONDITIONAL_REPAIR cho từng point đủ policy/evidence/scope/time tự START, không chờ task/lô khác và không chờ PM CONFIRM đo.
Parent NORMAL: giữ native NORMAL authority/SUP của A; điểm mới B dựa policy discovery context cấp dự án/parent task được hỗ trợ, tách khỏi quyền sửa A.
Không tồn tại batch-level canStart hoặc điều kiện mọi điểm đã đo. Task item1 được đi tiếp không phải đợi aggregate batch Completed.
Clock gốc là first-start đúng task/assignment của từng item; không lấy thời điểm tạo batch hoặc START của item1 làm đồng hồ chung. Điểm phát sinh bên trong item1 kế thừa clock item1.

## 6. Resolver policy tự động

### 6.1. Tách resolver khỏi grant

Tạo seam nhỏ (tên dự kiến): ResolveApplicablePointPolicyInTransaction.
Input do BE kiểm: project, defect type, physicalRoad/route/frame/scope đã xác minh, current assignment, parent original START, time server, measurement schema version.
Client không chọn policyRevisionId để tránh hạn chế, không gửi issuedBy/eligible=true/canStart=true.

Tận dụng immutable RepairPolicyRevision và evaluator. Bổ sung application binding tối thiểu nếu schema hiện không biểu đạt route/segment/scope/effective interval. Không thêm rules engine/framework.

### 6.2. Quy tắc lựa chọn

- Chỉ published và chưa revoked, đúng project/type/scope/time; với task conditional đã pin phải evaluate theo set/rule/binding được ghi lúc giao. Không silently rebind mới nhất ở mỗi request.
- Binding có effectiveFrom/effectiveTo và phiên bản; thay thế binding không sửa policy cũ.
- Policy set dự án có rules theo từng type, mỗi rule có metric/unit/threshold/scope/safety và revision. Không ép sửa tất cả task theo một rule chung. Một policy không tự phủ mọi tuyến chỉ vì cùng project; cần binding phạm vi explicit.
- Chọn duy nhất theo binding đã công bố. Nếu cho ưu tiên độ cụ thể, phải công bố thứ tự và validate tại publish; không dùng OrderBy(Id)/latest bất kỳ để giải quyết mâu thuẫn.
- 0 match tại create/dispatch conditional: chặn tạo/giao. 0 match tại evaluate lỗi phát sinh hoặc context đã stale: NO_APPLICABLE_POLICY; đủ schema/scope thì NORMAL candidate theo decision contract, không START. Chỉ đo vẫn tạo/giao được khi không có FT policy.
- >1 match không có quy tắc loại trừ duy nhất: CONFIGURATION_BLOCKED/POLICY_AMBIGUOUS; không START, không gán vượt ngưỡng giả.
- Policy revoked/expired giữa assessment và START: stale/blocked, buộc re-evaluate ý định mới; không tự chọn policy lỏng hơn trong cùng START.
- Policy update sau START không sửa performed facts hoặc reset clock; revoke khẩn cấp dùng stop flow/audit được hỗ trợ.
- Đừng backfill application binding toàn dự án ngầm trong migration.

### 6.2a. Policy pin lúc giao và lúc START

- Create/dispatch lưu pin, không đồng nghĩa cấp execution permission trước khi có số đo.
- START evaluate chính pin đó cùng current revocation/binding/time; pin valid còn áp dụng thì không thay vì có revision mới.
- Pin hết hiệu lực/revoked/scope đổi: block và reason rõ, không tự đổi sang rule lỏng hơn hoặc cấp hồi tố.
- Có cơ chế task policy refresh intent explicit nếu nghiệp vụ cho, key/version/audit đầy đủ và không rewrite snapshot đã dispatch. Không reset original START/window.
- New discovery type khác các điểm đã giao: resolve rule type trong policy set/discovery scope hợp lệ; không dùng rule parent-type sai loại, không mở toàn dự án ngoài reportable scope.

### 6.3. Measurement schema và chuẩn hóa

Tách form/schema đo tối thiểu theo loại lỗi/phiên bản khỏi policy threshold. Có thể tận dụng catalog/schema hiện có sau audit; nếu chưa có, thêm extension nhỏ có version.
- Thiếu schema hoặc không biết required metrics: CONFIGURATION_BLOCKED, không gọi hồ sơ “đo đủ”.
- Numeric decimal, không double khi so ngưỡng. Unit được whitelist theo dimension; chuẩn hóa chính xác, giữ raw và normalized.
- Sai dimension, unit không hỗ trợ, null/UNKNOWN metric bắt buộc, âm không hợp lệ, overflow hoặc precision loss: NEEDS_SUPPLEMENT/validation; không tự sửa đơn vị.
- Không làm tròn giá trị vượt max thành bằng max; giữ giá trị chuẩn hóa đủ chính xác và trả lỗi nếu không lưu lossless.
- Min/max inclusive như evaluator hiện tại. Kiểm đúng min, max, ngay dưới/trên và giá trị sau đổi đơn vị.
- Bắt đủ tất cả metric bắt buộc; không dừng ở metric đầu tiên khi trả explanation. Một metric ngoài miền là không FT.
- Stop observation unknown: cần bổ sung; stop=true có thể là STOP_WORK_REQUIRED theo loại nguy cơ, không gộp thành “NORMAL được làm ngay”.
- Hồ sơ đủ cho FT classification có thể thiếu metric bắt buộc cho phương án NORMAL cụ thể; tái dùng phần hợp lệ, chỉ yêu cầu bổ sung mục thiếu với reason, không ép đo lại toàn bộ.


## 7. Tách ba câu hỏi: đo đủ, hợp policy, được START

Response assessment mới nên có ba lớp, không chỉ eligible boolean:
- measurementReadiness: READY / NEEDS_SUPPLEMENT / CONFIGURATION_BLOCKED.
- fastTrackDisposition: ELIGIBLE / NORMAL_CANDIDATE / BLOCKED.
- executionAdmission: ALLOWED / DENIED / NOT_REQUESTED; authorityId có thể null trước START.

| Dữ kiện | Đường xử lý |
|---|---|
| Thiếu ảnh/metric/unit không hợp lệ | NEEDS_SUPPLEMENT; không referral đo đủ |
| Không xác định schema/policy ambiguity | CONFIGURATION_BLOCKED, giữ hồ sơ; không auto START |
| Đo đủ + một metric vượt ngưỡng | NORMAL_CANDIDATE, cho nộp đo/referral; không START |
| Đo đủ + không có policy áp dụng | NORMAL_CANDIDATE nếu scope/schema hợp lệ; reason NO_APPLICABLE_POLICY |
| Hợp policy nhưng không có warranty/maintenance basis hoặc coverage chưa rõ | BLOCKED authority, giữ hồ sơ cho PM; không NORMAL “sẵn sàng thi công” |
| Location chưa xác minh / geometry stale | BLOCKED/NEEDS_SUPPLEMENT theo reason; không làm giả vị trí |
| Hợp policy nhưng hết cửa sổ/mất assignment | DENIED; không giải quyết bằng chọn policy khác |
| Hợp policy và mọi guard đạt | Có thể yêu cầu START; BE recheck và commit authority |
| Có active/completed repair scope conflict | DENIED, trả reference tối thiểu có quyền; không tạo repair trùng |
| Stop nguy hiểm=true | Dừng/incident theo contract; không cấp FT hoặc NORMAL execution ngầm |

Kết quả trả policyRevisionId, binding/version, measurement schema, raw/normalized facts, rule min/max/unit, từng pass/fail/missing reason, scope fingerprint, evaluatedAt/expiresAt và supported next actions. Không trả các facts ngoài quyền.
Trạng thái “Đã đo · Chờ gom NORMAL” chỉ đúng khi đủ lớp source/measurement acceptance và native prerequisites. Trước đó phải thể hiện “Đã nộp đo · Chờ xác minh nguồn/đo” với groupable=false, không dùng nhãn giống nhau rồi giấu khác biệt trong backend.

## 8. Authority tự động và đồng hồ thực thi

### 8.1. Durable fact thay thao tác PM cấp grant

Tên dự kiến: FieldPointPolicyAuthorization, không tái dùng FieldPointGrantCapability như thể PM đã cấp.
Giữ: id, project/point/task/assignment/Crew/device context, policy revision + binding hash, immutable assessment/measurement hash, scope fingerprint, parentStartOriginId, originalStart/window, issuedAt server, expiry, origin/effect, status/reason.
Issuer provenance=SYSTEM_POLICY_EVALUATION; PM publisher vẫn ở policy revision riêng. Không ghi IssuedBy là PM/empty GUID giả để vượt model invariant.

- Assessment tạo evaluation bất biến, có thể cấp provisional eligibility fact nhưng chưa reservation/permission thực thi.
- START trong transaction recheck policy/assignment/source/evidence/coverage/scope/window; commit authority + START + reservation + receipt/outbox cùng nhau.
- Không cho create “authority service account” hoặc đổi role/session để đi qua PM grant API.
- Replay START phải tìm được typed effect + context/hash/receipt, không chỉ thấy một boolean.
- Quyền tự động vẫn bị policy revoke/current assignment/quyền dự án/time/scope chi phối.

### 8.2. Cửa sổ và nguồn thời gian

Giữ gốc accepted original parent START, không lấy source observedAt/capturedAt/assessment/sync làm mốc.
Đề xuất:
expiresAt = min(originalParentStart+24h, native parent execution expiry nếu có, task/assignment validity rõ ràng, policy application authority expiry, snapshot expiry nếu offline).
Cần audit dueAt thay đổi để không gia hạn authority đã issued; hạn mới chặt hơn recheck theo policy, hạn kéo dài không đổi clock gốc.
Không có original parent time đáng tin: trả reason, không tạo verified time từ giờ máy. Parent NORMAL có auth riêng phải khớp original start/hash, không dùng item first-start của scope khác.
Authority mới không được tự cấp hồi tố; first late START giữ bị chặn như signed cũ.

Policy revision lưu lâu dài không đồng nghĩa authority không hết hạn. Policy update/revoke và time exceptions không rewrite receipt/history.
Nhánh NORMAL referral không yêu cầu START/FINISH thi công: được nộp dữ liệu đo hợp lệ trong phạm vi ghi nhận được phép; không tạo giờ thi công giả.

## 9. Point state và measured referral

### 9.1. Không đổi nghĩa state cũ

Giữ RECORDED/ASSESSED/IN_PROGRESS/FINISHED/PENDING_REVIEW/SUPPLEMENT_REQUIRED/INCIDENT_REVIEW/CONFIRMED và source lifecycle như hiện có cho mode legacy.
Mode mới thêm nhánh trước START:
RECORDED → subject/source đủ điều kiện (assigned Defect thật hoặc discovered source published) → ASSESSED → measured submission/referral → NORMAL_REFERRED (tên dự kiến).
NORMAL_REQUIRED cũ giữ cho incident/disposition sau execution, không đổi thành đồng nghĩa referral chưa START.
Dùng state mới trên reader đã negotiate flow3, không đưa cho client legacy không hiểu.

### 9.2. Command nộp đo/chuyển NORMAL

Đề xuất chỉ thêm một command còn thiếu:
POST B/normal-referrals, với B=P/field-repair-points/{pointId}.
Input dự kiến: originId, assessmentId, subjectVersion {kind,id,version}, reason?; không gửi defectId/groupId/eligible/policy tự chọn.
Header: current strong point If-Match + Idempotency-Key. Body typed subjectVersion khóa Defect/source tương ứng cùng point; không gán Defect version vào sourceVersion legacy.

Điều kiện:
- Current original Crew/assignment và quyền dự án; point flow3.
- Chưa START/FINISH/result execution, không dùng endpoint này sau khi đã thi công.
- ASSIGNED_DEFECT có Defect/source facts thật đúng binding, hoặc DISCOVERED_SOURCE đã publish đúng quy trình; assessment đúng subject/point/current version; BEFORE/MEASUREMENT verified và đủ measurement schema.
- Evaluation là NORMAL_CANDIDATE với reason được hỗ trợ; không biến invalid measurements thành NORMAL.
- Lock/recheck nguồn, policy, file facts, scope, assignment và point; policy đổi mà outcome khác thì stale/conflict, không silently đổi ý định.
- Một active referral theo point/current sealed measurement lineage. Retry trả cùng outcome, không thêm lỗi hoặc nhóm trùng.

Trong một transaction: seal measured submission + provenance/file references → referral row + point entry/state → Kho lỗi projection/outbox → audit/receipt.
Bất kỳ bước nào lỗi thì rollback hết. Không complete A, không tạo START/FINISH/submission sửa, không gán điểm này “đã sửa”.

### 9.3. Sau referral

- Crew đọc receipt và readback: hồ sơ đo đã nhận/chờ xử lý NORMAL; đủ điều kiện không bị bắt chụp AFTER khi chưa sửa.
- PM thấy row trong Kho lỗi đúng dự án kèm measurement/source readiness.
- Correction nguồn hoặc dữ liệu stale có thể làm groupable=false nhưng giữ dossier/referral cũ.
- Cần bổ sung thì tạo revision mới có root/parent/origin/hash, không sửa snapshot đã dùng trong proposal/group.
- Không tự chuyển referral ngược sang FT nếu policy mới rộng hơn; muốn đổi hướng phải có command/quyết định rõ, không đụng execution đã bắt đầu.
- Parent A tiếp tục lifecycle riêng; referral chưa START không bị tính thành performed work đang dở. Các point đã START khác vẫn giữ guard.
- Không tạo Defect Group/Measurement Batch/NORMAL group tự động như side effect gửi hồ sơ.

### 9.4. Bổ sung đo sau referral và parent đã hoàn tất

Referral giữ point state NORMAL_REFERRED, còn measurementReview/readiness là lớp riêng. Không tái dùng point SUPPLEMENT_REQUIRED của kết quả sửa để giả đã FINISH.
- Nếu parent/assignment còn quyền và PM yêu cầu bổ sung: flow3 assessments cho revision đo bổ sung trong nhánh referral, không cho START tự động. normal-referrals nộp revision mới giữ root/previous/referral provenance; receipt cũ không đổi.
- Nếu parent A đã Completed/Cancelled hoặc Crew đã mất assignment: không mở lại A, không đổi original Crew, không dùng quyền cũ để ký revision mới.
- PM xử lý source decision trước. Khi đã có Defect thật và cần bổ sung: tạo/giao task FIELD đo bổ sung bằng producer hiện có; task/assignment/version mới, references đến referral cũ. Accepted native measurement mới có thể bổ sung/supersede measured-source selection theo quyết định có provenance, không sửa dossier cũ.
- Nếu source bị từ chối thì đóng nhánh source/referral theo quyết định thật, giữ evidence; không bắt tạo Defect giả để giao bổ sung.
- Cần thêm đo nhưng chưa thể tạo native follow-up vì source pending: giữ WAITING_SOURCE_REVIEW có lý do, PM giải quyết nguồn; không báo nhầm là đã sẵn sàng gom.
- Source mới và measured acceptance cũ: invalidate groupable khi pin không còn đúng, không âm thầm gắn CONFIRM cũ sang hồ sơ sửa.

## 10. Kho lỗi và ranh giới xác minh nguồn

### 10.1. Phương án đề xuất

Kho lỗi là cách trình bày; không buộc mọi row phải là Defect đã verified.
- DISCOVERED_SOURCE chưa quyết định: resourceKind=FIELD_POINT_MEASUREMENT, sourceId/pointId/referralId, defectId=null, groupable=false, reason SOURCE_REVIEW_REQUIRED.
- ASSIGNED_DEFECT đã accepted: same defectId thật, cập nhật đo/referral vào hồ sơ cũ. DISCOVERED_SOURCE KEEP_NEW/LINK_EXISTING hợp lệ: defectId thật, còn kiểm measurement acceptance/native constraints.
- mapping/link trùng chỉ dựa quyết định có căn cứ; candidate suggestion không tự là quyết định link.
- Nguồn bị REJECT: row chuyển trạng thái từ chối/không đủ điều kiện, không xóa evidence hoặc biến thành Defect cũ.

Nếu chủ nghiệp vụ yêu cầu tự tạo Defect ngay khi Crew nộp đo, phải có trạng thái provisional tách verified, FK/source/reader/statistics rõ ràng và chấp thuận chính sách dữ liệu tại M0. Không tự dùng DefectStatus hiện có sai nghĩa. Đây là lựa chọn công khai cần quyết định, không âm thầm đổi yêu cầu FE.

### 10.2. Tái sử dụng reader/API

GET Defects hiện tại tiếp tục trả Defect đúng schema; không nhét source row null id vào DTO cũ.
Phương án tối thiểu đề xuất: filter/referral list trên point family để Web Kho lỗi ghép tab nguồn đo chờ xử lý; ưu tiên mở rộng point list flow3 với referral/evaluation filters và paging có version.
Nếu cần combined list thật cho tất cả nguồn, đó là route/schema mới phải audit riêng; không lấy việc “tận dụng” làm lý do trả mixed union gây vỡ client cũ.
Kho lỗi readback cần: resource kind/IDs/version, point/source trạng thái, submittedAt/Crew/task, scope/geometry và provenance, metric/raw-normalized/unit/schema, private BEFORE/MEASUREMENT references, policy/rule reasons, acceptance status, normal eligibility, active normal reservation refs có quyền.
Không trả ảnh/signed URL trực tiếp trong page; theo protected file readers.

## 11. Tái dùng measurement vào NORMAL, không giả hồ sơ cũ

### 11.1. Measured dossier bất biến

Tên dự kiến: PointMeasuredSubmission + EvidenceRefs, hoặc point entry typed payload nếu đáp ứng FK/index/immutable guards. M0 chọn representation nhỏ nhất.
Giữ đủ raw/normalized samples, schema/version, scope/frame, original capture/checksum/fileVersion, actor/device/task/assignment, source submission/hash/version, policy evaluation reason, receipt/origin, server time vs claimed time.
Dossier “đã nhận dữ liệu” không tự mang PM CONFIRM.

Bổ sung acceptance decision có actor/lý do/version thực. PM có thể xác minh nguồn và chấp nhận measurement trong cùng thao tác UI nhưng transaction/audit giữ hai nghĩa. Có thể dùng existing source decision payload tùy chọn measurement acceptance nếu wire được chốt và atomic; không tự CONFIRM vì KEEP_NEW. Tách command nếu lifecycle khác.

### 11.2. Native measured-source adapter

Giữ nguyên branch đọc FieldInspectionSubmission READY + CONFIRM hiện tại. Thêm source kind hữu hạn POINT_MEASUREMENT cho mode mới, resolver chung chỉ xuất facts sau acceptance thật.
Input bổ sung dự kiến: measuredSource {kind,id,version,contentHash}. Legacy sourceSubmissionId/sourceHash giữ nguyên; request mới phải chọn đúng một dạng, reject ambiguous.
Các consumer phải audit:
- defect read/assessment và measurement readiness phục vụ kế hoạch;
- plan/proposal chuẩn bị và SUP approval snapshot;
- NormalDispatch grouping-contexts, candidates, create/dispatch;
- reservation/conflict/reassignment/closure và reporting/retention.
Chỉ nơi thực sự cần **đo trước sửa** nhận adapter. Không thay source join của REPAIR_CLAIM/POST_REPAIR intake, repair result/supplement lineage hoặc làm giả native task Completed.
Không insert FieldInspectionSubmission/Review giả để thỏa query cũ.

### 11.3. Dùng lại ảnh có phân quyền

Tái dùng file reference + immutable provenance; không copy object hoặc sửa upload target/uploader cũ.
Mở rộng có kiểm soát evidence-reuse/source resolver hiện có:
- POINT_MEASUREMENT/BEFORE và MEASUREMENT từ accepted dossier, đúng project/Defect/scope/geometry, checksum/fileVersion/hold thật.
- AFTER của lần sửa tương lai vẫn ảnh mới theo workflow, không tái dùng BEFORE thay AFTER.
- Consumer task sau khi đổi Crew chỉ đọc ảnh được cấp qua native assignment/reuse decision; không mở toàn bộ album Crew nguồn.
- Retention thêm reference từ dossier/referral/acceptance/proposal/group, kể cả nguồn corrected/rejected; inventory không là quyền xóa.
- Khi geometry thay, file mất quyền/checksum thay hoặc measurement stale: invalidate đúng pin, trả reason cần bổ sung/tái đo phần nào.
Không áp freshness “N ngày” tùy ý khi nghiệp vụ chưa có; cần cơ chế đánh giá validity có lý do, không expire mọi measurement ngầm.

### 11.4. NORMAL grouping/reservation

Một dossier có thể được tái dùng có kiểm soát qua vòng rework, nhưng không được tạo hai nghĩa vụ/group đang active trùng scope.
Native grouping vẫn cần verified source, approved plan, context SUP, compatible frame/road part/method, reservation và dispatch atomic.
Referral không thay proposal/SUP approval hoặc tạo quyền sửa NORMAL cho Crew.
Trả active native group/item/path khi caller có quyền; conflict khác scope/project phải redacted, không rò ID private.

## 12. Contract/API dự kiến

Mọi đường dẫn mới/field mới trong bảng là PROPOSED. P=/api/v1/projects/{projectId}; T=P/field-inspection-tasks/{taskId}; B=P/field-repair-points/{pointId}.

| Method/path | Tận dụng / bổ sung | Actor và header |
|---|---|---|
| POST P/field-inspection-tasks | Additive assignment mode/policy pin; omit giữ legacy | PM, create headers theo FIELD contract |
| POST P/defect-groups/{groupId}/measurement-batches/preview | Hai mode, từng type/rule pin, fail reasons per item | PM, group If-Match |
| POST P/defect-groups/{groupId}/measurement-batches | Dispatch mode/pins atomic, không đổi snapshot cũ | PM, key + group If-Match |
| POST T/repair-points | Opt-in subject ASSIGNED_DEFECT hoặc DISCOVERED_SOURCE; legacy omit giữ nguyên | Crew, key + parent If-Match |
| GET B / GET point list / history | Flow3 evaluation/authority/referral summaries, typed references | Current scope; history reader quyền riêng |
| POST B/source-submissions | Tận dụng; mode mới decouple resolver khỏi grant | Crew, key + source If-Match |
| POST B/assessments | Tận dụng, trả structured readiness/FT disposition | Crew, key + point If-Match |
| POST B/starts | Tận dụng, tự commit policy authority khi đủ | Crew, key + point If-Match, assessment dependency |
| POST B/finishes / submissions / incidents | Tận dụng identity/evidence/time và response cũ | Crew, key + point If-Match |
| POST B/reviews / final-confirmation | Tận dụng; audit nguồn/đo/review/final tách nghĩa | PM, key + point If-Match |
| POST B/normal-referrals | Command mới cho nộp đo đủ/chuyển nhánh chưa START | Crew, key + point If-Match + typed subjectVersion |
| POST B/measurement-reviews | Command mới nhận/bổ sung/từ chối measured dossier | PM, key + point If-Match + typed subjectVersion |
| Source decisions/corrections | Chỉ áp source cần review, không bắt tạo/review source mới cho assigned Defect accepted | PM, source/point version đúng command |
| T/point-execution-grants | Giữ cho legacy; mode policy không cần gọi | Quyền cũ, không xóa |
| Native NORMAL APIs | Tận dụng; additive measuredSource discriminated ref | PM/SUP quyền cũ, item/group version |
| FIELD evidence-reuse/read | Tận dụng; thêm provider/reader cho accepted point facts | Quyền cũ; không cấp Crew PM command |
| Policy drafts/publish/revoke | Tận dụng; application binding explicit/versioned nếu thiếu | PM đúng scope/key/version; không auto publish policy |
| Offline snapshots/sync/readback/import | Route cũ; opt-in protocol mới được negotiate | Current offline role/device/recipient |

Phương án ưu tiên để khóa wire tại M0: thêm POST B/measurement-reviews (PM), body {originId, measuredSubmissionId, decision, subjectVersion, reason}, key + current strong point If-Match. decision hữu hạn CONFIRM/REQUEST_SUPPLEMENT/REJECT; response 201 là typed measurement decision/referral readback.
CONFIRM yêu cầu actual same-project Defect/source đã được chấp nhận (assigned binding accepted hoặc discovered KEEP_NEW/LINK_EXISTING), measured submission/pins hợp lệ. Source decision có thể cùng màn Web nhưng là command riêng; source decision thành công/measurement decision thất bại thì UI refresh và retry đúng intent, không tạo lại Defect.
Không gọi đây là API đã có. Tại M0 chỉ gộp command vào existing writer nếu chứng minh cùng authority/lifecycle/atomic contract và ghi rõ thay thế, không để FE tự đoán.

### 12.1. Response assessment mode mới — ví dụ shape

~~~json
{
  "entryId": "<assessment-entry-id>",
  "point": {
    "id": "<point-id>",
    "flowVersion": 3,
    "authorityMode": "PROJECT_POLICY",
    "state": "ASSESSED",
    "sourceState": "PENDING_PM",
    "version": "<opaque-current-point-version>"
  },
  "evaluation": {
    "measurementReadiness": "READY",
    "fastTrackDisposition": "NORMAL_CANDIDATE",
    "executionAdmission": "DENIED",
    "policyRevisionId": "<actual-revision-id-or-null>",
    "reasonCodes": ["POLICY_THRESHOLD_EXCEEDED"],
    "normalReferralId": null,
    "nextActions": ["SUBMIT_NORMAL_REFERRAL"]
  }
}
~~~

Placeholder không phải fixture hoặc UUID có thể gửi; enum/field cuối phải qua M0. Cùng family object/page hiện hành, không tự thêm data/success envelope toàn hệ thống.
Không gộp denial do role/thiếu file vào reason threshold của một successful evaluation.

### 12.2. Status/errors dự kiến

- GET200, create/referral/point action201; replay giữ convention riêng của endpoint đã công bố, không mặc định mọi replay200.
- Business evaluation đầy đủ nhưng không FT vẫn là assessment thành công kèm reason; invalid DTO400, auth401/403, hidden404, precondition428, stale/conflict409 hoặc412 theo endpoint.
- Codes đề xuất: policy_application_missing, policy_application_ambiguous, measurement_schema_unavailable, measurement_incomplete, measurement_unit_unsupported, point_policy_evaluation_stale, point_policy_authority_denied, normal_referral_not_allowed_after_start, measurement_acceptance_required, measured_source_stale, normal_source_reserved.
- Error luôn code/correlationId và field details tối thiểu; không phát tokens/files private/SQL stack.
- GET không mutation/CSRF; unsafe Web giữ CSRF; no-store và current role/project/assignment kiểm lại cả replay.
- Query mới chỉ trên negotiated reader; cursor binds actor/project/mode/filter/schema. Không thay query marker của list cũ.


## 13. SQL, concurrency và idempotency

### 13.1. Các dữ kiện lưu mới — tên logic, chưa là DDL đã duyệt

| Dữ kiện | Nội dung và bất biến |
|---|---|
| Task/batch assignment intent | measurementExecutionMode, policy set/rule/binding pins per item, immutable dispatch snapshot |
| Point subject/context | ASSIGNED_DEFECT hoặc DISCOVERED_SOURCE, exact existing Defect/task/assignment hoặc source thật |
| Point mode | discriminator legacy/policy immutable, rule/schema version |
| Policy application | policy revision, explicit scope/effective bounds, publisher/version/supersession; không rewrite revision |
| Policy evaluation entry | assessment/source/schema/policy pins, raw-normalized metrics/result/reasons/evaluatedAt, immutable |
| Automatic authority | original actor/task/assignment/device/policy/window/scope/effect thật, hệ thống là provenance |
| Point measured submission | root/revision/parent, original facts/files/hash/capture/provenance, immutable |
| Measurement acceptance | actor/project/source/pin/reason quyết định thật, supersedes nếu correction được hỗ trợ |
| NORMAL referral | source/point/measurement IDs, disposition/groupable reasons, native references, receipt |
| Native reuse reference | typed sourcekind/sourceId/hash/version để đọc lại facts; không FK giả sang bảng legacy |
| Offline extension | negotiated protocol/snapshot authority hash, operation typed binding mới |

Ưu tiên lưu vào existing immutable entries khi đủ index/FK/retention; chỉ thêm bảng cần truy vấn/unique/ownership. Không quyết định schema chỉ để giảm số file hoặc dựa trên tên V2/V3.

Unique/check/FK tối thiểu cần audit:
- point origin identity và mode không thể đổi;
- origin/effect trong đúng actor/project/action;
- authority đúng point/current assessment, không duplicate active START;
- referral idempotent trên point/measured root/revision và không hai continuation active trái quy tắc;
- typed reference exactly one source form; không Guid.Empty/foreign project;
- measured facts/evidence/version không sửa/xóa; FK Restrict, SQL immutable guards có upgrade/round-trip test;
- native reservation vẫn bao gồm point active/completed và formal scope hiện hành;
- ambiguity/scope overlaps policy không thể giải quyết chỉ bằng unique index đơn giản: validator + transaction/bounded query thực.

### 13.2. Lock/transaction

Một DbContext/transaction sở hữu whole command. Shared authority lock theo convention Anh02ReceiptAuthority; tài nguyên lock thứ tự nhất quán trong các producer policy/point/assignment/native reservation.
Trước START: quyền/project → parent/assignment → point/source/assessment → policy application/revision/revocation → scope/reservations → file facts → authority/effect/outbox/receipt.
Thứ tự cuối phải đối chiếu với revoke/reassign/stop/native group để tránh cycle; không chỉ ghi bảng thứ tự rồi bỏ kiểm race.
Before referral: khóa hai resource versions, sealmeasurement/refs/projection/outbox/receipt cùng commit. Không gọi MinIO/HTTP hoặc AI trong transaction; file verification fact phải có thật trước.
Crash rollback: không task/authority/referral/Defect ghost, không outbox ngoài transaction.

Race cần thực nghiệm:
- policy publish/revoke/replace binding vs assessment/START;
- reassignment/membership revoke vs START/referral/replay;
- hai START cùng point; point vs native NORMAL cùng scope;
- assessment mới vs referral cũ; source correction/link vs acceptance/grouping;
- group dispatch vs source/evidence invalidation;
- hai lần sync/referral cùng root sau response loss.
Không tăng timeout/skip để che deadlock. Dùng execution strategy và bounded retry của repo khi thích hợp; retry transaction phải dùng cùng stable IDs, không side effect ngoài SQL.

### 13.3. Receipt/replay

Fingerprint bao gồm route/action/mode/actor/project/body/expected versions và pins semantic được xác định lúc ý định tạo.
Response loss retry nguyên key/origin/body/version cũ. Nếu effect đã commit, trả đúng original receipt sau current authority check; GET lấy state mới.
Không resolve lại policy mới rồi rewrite outcome receipt cũ. Nếu intent cũ chưa commit và pins stale: explicit conflict; user xác nhận ý định mới với key/version mới.
Nguồn receipt không được tin chỉ flag Durable=true; phải join đúng typed effect/context/hash.
Không tạo key mới nhằm che evidence hoặc policy mismatch.

## 14. Offline mới mà không phá offline cũ

### 14.1. Bất biến legacy

- V1/V2 native và V3 point grant: canonical/signatures/hashes/claim fields/operation kind/descriptor/grant pins/import và receipts không thay.
- Lịch sử grant/PM issuer và snapshot cũ vẫn đọc/verify theo version gốc.
- Không migrate client SQLite, rewrite signed queue hoặc rotate key bắt buộc từ BE.
- Không bỏ signature/hash/coverage/source/time để tránh yêu cầu grant.
- TEST_ONLY vẫn cấm thực thi; source physical clocks vẫn UNCERTAIN nếu chưa có nguồn verified.
- Offline old clients không bị tự opt-in vì server bật feature.
- Khi hỗn hợp batch có phần mới chưa biết version: lỗi xác định theo protocol, không skip operation rồi ACK cả batch.

### 14.2. Đích mới đề xuất

Dành **offline schemaVersion4** cho policy-point, sau M0 xác nhận version chưa bị dùng; không thêm field vào bytes V3 đang lưu.
Tận dụng route/engine/storage/capture/admission/readback đã có, thêm adapter hữu hạn versioned thay engine/framework mới.

Snapshot mới phải gắn:
- actor/device/task/current assignment, issuedAt/expiry, parent original START/window;
- selected policy application revisions/scopes/schema/provenance đủ để local preview, không trao PM quyền;
- supported action set, point mode/versions, source hashes và authority context hash;
- server-issued preparation fact được xác minh theo protocol snapshot hiện hành, không chấp nhận object app tự dựng.

Snapshot có nhiều policy theo type/scope thì bound count/size; vượt giới hạn trả reason/chuẩn bị phạm vi hẹp, không truncate rồi coi đủ.
Không có policy phù hợp vẫn có thể chuẩn bị đường report/measurement/referral nếu đủ schema và quyền, không chứa START permission giả.

Operations dự kiến: 7 point actions hiện hành được map typed cho flow3, cộng POINT_NORMAL_REFERRAL. Không biến PM acceptance/review/link/native dispatch thành action ký Crew.
Không dùng grantId giả/Guid.Empty trong V4; schema authority mới explicit. PointResource/parent binding giữ ý nghĩa; native repairResource không nhận point.
Captures/offline uploads vẫn stage admission → exact signed capture → PUT/complete/VERIFIED → retry original batch. Không đổi endpoint signed URL, purpose/target hoặc original actor/device.

### 14.3. Offline recheck

- Local evaluation là preview. Server recheck policy hiện hành/assignment/captures/source/scope/window khi admission.
- Policy/revocation/assignment đổi giữa snapshot và START: không tự grandfather quyền chỉ vì ký trước; trả conflict/denial đúng reason.
- START đầu thực sự tới BE ngoài cửa sổ gốc vẫn bị chặn; không lấy claimed time làm quyền hồi tố.
- FINISH nhận muộn chỉ theo điều kiện/exception review đã được hỗ trợ; giữ uncertain, không mở mixed-case thêm vì bỏ grant.
- Measured referral không có START: có thể nhận hồ sơ đo theo report/snapshot/current authority rules được chốt, nhưng không suy đó là đã thi công. Việc nộp muộn không tự làm số đo verified time.
- Import/handover dùng original performer + recipient endorsement/grant theo protocol **handover** cũ. Bỏ execution grant thủ công không bỏ handover authorization.
- Dependency chain referral phải phụ thuộc đúng record/source/assessment; phần đã ACK không gửi lại dưới sourceDevice khác.
- Readback đủ để consumer phân biệt waiting uploads, rejected eligibility, normal referred, stale authorization và committed effects.

Không nhận hoàn tất toàn bộ plan khi mới online PASS. Nếu offline mới bị chặn bởi protocol decision, checkpoint phải ghi đúng blocker, tiếp tục việc độc lập; không đổi phạm vi âm thầm.

### 14.4. Tính năng và giới hạn rollout dự kiến

Tên flag mới PROPOSED: Features:FieldPointPolicyAuthorityEnabled, mặc định false. Đây là cờ khác ReportDuplicateReviewEnabled và DefectGroupsEnabled đang dùng.
Bật mới chỉ cho opt-in flow3/protocol mới đã negotiate; không chuyển legacy. Tắt creation gate không che lịch sử hoặc ngăn xử lý an toàn công việc đã START; continuation semantics ở phần15 phải có tests.
Flag không phải quyền; client vẫn phải qua current project/task/assignment/policy/coverage/time checks.

## 15. Migration, dữ liệu lịch sử và rollback

- Migration additive mới tại implementation, không chỉnh migration đã áp. Không tạo migration trong lượt lập plan.
- Defaults/discriminator cho row cũ phải giữ đúng LEGACY_GRANT/flow2. Không biến mọi point cũ thành policy-authorized.
- Không backfill nguồn Crew thành Defect verified, tạo PM decision, START hoặc measurement CONFIRM.
- Schema mới phải đủ immutable triggers/checks cho entries/referral/authority; metadata/model/snapshot/inventory đối chiếu SQL thật.
- Old source trên schema mới phải chạy auth/read/write legacy đại diện, không chỉ health.
- Dữ liệu mới hiện diện: downgrade destructive phải bị chặn với mã SQL theo convention đã audit, không tự chọn trùng error number.
- Rollback ứng dụng chỉ sau rehearsal compatibility; không restore DB đè làm mất dữ liệu phát sinh.
- Feature off đề xuất chặn tạo/START policy work mới, **không** che history/receipt/private evidence hoặc chặn xử lý an toàn point đã START. Phải định nghĩa submit/incident/review/referral continuation để không strand work.
- Không dùng feature tắt để thay đổi các cờ đang bật ReportDuplicateReview/DefectGroups. Không bật flag trên Ubuntu trong task implementation nếu chưa có phạm vi phát hành riêng.
- Backup/runbook/deploy giữ thành công việc phát hành được giao sau; plan này không cấp quyền server.

### 15.1. R2 — constraint vật lý đã xác minh, không chỉ thêm enum

FieldRepairPointConfiguration hiện có CK State AND RuleVersion=2 và composite FK bắt buộc đến FieldDiscovery cùng id/project/task/assignment/Crew; entries/evidence/receipts còn context triggers. Vì vậy assigned Defect không thể được nối bằng cách sửa vài DTO hoặc tạo FieldDiscovery giả.
Phương án ưu tiên PROPOSED: lưu policy execution context mới có typed subject binding, reuse point domain/evidence/time/service/HTTP engine qua adapter; giữ tables/FK/triggers flow2 nguyên nghĩa. Discovery mới trỏ nguồn FieldDiscovery thật; assigned point trỏ actual Defect/task, không cần Crew source giả.
Cần M0 quyết định representation sau schema spike: bảng execution/context/entries mới tối thiểu hay additive migration tổng quát hóa subject mà vẫn giữ constraint legacy. Không giả định chỉ tăng RuleVersion là đủ.
Nếu chọn bảng mới, audit mọi evidence reader/retention/outbox/cursor/reservation/history để bao phủ cả hai; cùng API không có nghĩa dữ liệu tự xuất hiện trong reader.
Không drop FK/trigger bảo vệ lịch sử để giải quyết assigned flow. Tên table/type cuối và signed/resource pins phải đồng bộ trước implementation.

## 16. File ownership và phạm vi code dự kiến

Đây là allowlist module để audit, không là lệnh sửa trong lượt này:
- API: FieldRepairPointsController, DTO Inspections, mapper/service interface, source readers; native NORMAL DTO/controller chỉ phần typed measured source được duyệt.
- Services: FieldRepairPointService; FIELD create + batch preview/dispatch mapping và point policy selection/evaluation orchestrator nhỏ; IProjectScopeGuard/facts seams tái dùng.
- Domain: FieldRepairPoint/StoredFacts/Window, policy application/authority/measurement/referral facts và rules.
- Repositories: FieldDiscoveryRepository.Point* / Submissions; policy publication/resolver; accepted measured-source adapter; native NORMAL grouping/proposal **đúng seam premeasurement**; evidence-reuse và private readers.
- Offline: OfflineWorkflowDtos/protocol/point adapter/snapshot/admission/capture/readback **version mới**, không sửa legacy bytes.
- Data: configurations, migration/snapshot, indexes/triggers; seed coverage/schema inventory.
- Integration: outbox/notification nguồn thực; timeline/reporting/count/retention references; feature flags.
- Tests/CI/contract: HTTP/SQL/unit focused, api-lanes nếu thực sự phát sinh identity, OpenAPI/manual source evidence/Postman/.http/handoff.

Theo AGENTS, Huy là shared schema/contract writer; trước implementation ghi reservation một writer/file cho DbContext, migrations, snapshot, DI, OpenAPI/Postman và CI manifest. Không phân agent làm chồng cùng file. Không động Web/Mobile code, source khác, production config hoặc fixture stack đang dùng.

## 17. Các mốc triển khai sau khi được giao code

| Mốc | Nội dung | Exit gate |
|---|---|---|
| M0 | Audit assigned Defect/task/batch với hai mode và parent đo/NORMAL, wire opt-in/readers, resolver applicability/schema, Kho lỗi pending/verified và acceptance bridge; freeze DTO/examples/status/errors | Decision register + compatibility matrix + finite state/transaction diagram; không còn lựa chọn ngầm đổi quyền/dữ liệu |
| M1 | Task/batch mode/policy pins, subject adapters, domain/evaluator/resolver/automatic authority; additive schema rehearsal SQL riêng | Boundary/units/ambiguity/race/schema integrity đạt; legacy point/grant giữ nghĩa |
| M2 | Online assigned/discovered point assess/START/final + readback authority | HTTP/SQL hai loại subject và parent đo/NORMAL; item1 sửa ngay không đợi cả lô/PM, không manual grant |
| M3 | Seal measured submission/referral, Kho lỗi source acceptance/readiness | Nộp đủ vượt ngưỡng xuất hiện một lần, không fake Defect/CONFIRM/task Completed |
| M4 | NORMAL measured-source adapter/evidence-reuse/proposal/group/reservation | Từ dossier accepted → native plan/SUP → group/dispatch → Crew; không remeasure phần còn hợp lệ |
| M5 | Offline version mới/captures/referral/handover, V1/V2/V3 compatibility | Signed producer/consumer thật, hash/ACK/replay và late START guards đủ |
| M6 | Coupled contracts/catalogs/CI gate/handoff, final source verification | Relevant tests/build/format/discovery/reconciliation đạt, hai self-review; chưa tự publish/deploy |

M2 không phải done toàn scope. Không chỉ báo checkpoint rồi bỏ M3–M6. Khi user giao implementation toàn plan, chạy liền phạm vi đã giao, chỉ dừng dependent blocker thật và tiếp tục phần độc lập.

## 18. Bộ kiểm cần thiết trên SQL cô lập

Kế hoạch kiểm, **chưa chạy test nào trong lượt này**. Không mặc định full API/SQL suite local. Dùng chung fixture cô lập và nhóm filter theo seam để giảm thời gian. Không reset SQL hoặc Android fixture của người dùng.

| Nhóm | Ca kiểm bắt buộc |
|---|---|
| Assignment modes | Chỉ đo thiếu policy vẫn create/dispatch; conditional thiếu/expired/ambiguous policy fail atomic; pin từng type/item |
| Assigned points | Same Defect/source, no duplicate discovery, actual task/evidence reused, item1 START khi item2/3 chưa xong |
| Parent | Đo MEASURE_ONLY và NORMAL task thật; chưa START/đang START/Supplement/Completed/Cancelled; taskId không phải itemId |
| Identity/auth | Wrong Crew/project/role/membership/assignment; point cũ vs mới; replay sau revoke quyền |
| Resolver |0/1/nhiều policy match; wrong project/type/scope; future/revoked/superseded; publish/revoke racing START |
| Schema | Không policy nhưng có schema đo; thiếu schema; metric thừa/trùng/UNKNOWN/null; wrong dimension/unit; precision/overflow |
| Threshold | Min/max inclusive; ngay dưới/trên; unit conversions lossless; nhiều metric một fail; stop unknown/active |
| Evidence |2/3/5/6ảnh theo bộ yêu cầu; BEFORE/MEASUREMENT pinned; wrong target/uploader/fileVersion/checksum/private access |
| Authority | Không manual grant nhưng đủ policy→START; không scope/coverage/basis/location→deny; không synthetic PM issuer |
| Time | Original parent START thật; không có verified source; bound24h/policy/task/snapshot; late first START; dueAt extension không renew |
| State | Source publication độc lập, assessment không tự START, ACCEPT chưa final, point final không đóng Case |
| Referral | Đo đủ vượt ngưỡng/no applicable policy; chưa START; chưa đủ measurement không referral; after START cấm endpoint mới |
| Atomicity | Crash sau seal/before projection/outbox/receipt; rollback sạch; same-origin concurrent retry chỉ một effect |
| Kho lỗi | Pending source hiện đúng kind/status, chưa groupable; KEEP_NEW/LINK đúng pins; duplicate candidate chưa tự link |
| Acceptance | Real PM acceptance; source correction/geometry change làm stale; revision history giữ nguyên |
| Native bridge | Legacy FIELD READY/CONFIRM vẫn đạt; accepted point dossier đúng facts đạt; pending/rejected/foreign/stale dossier bị chặn |
| Không nới hậu kiểm | REPAIR_CLAIM/POST_REPAIR/result/supplement lineage không chấp nhận premeasurement dossier |
| NORMAL | Plan/proposal/SUP context/group/dispatch atomic,100m frame/method, active/completed scope conflict, repeated grouping |
| Reuse | Không copy object/retarget; BEFORE/MEASUREMENT có provenance, không fake AFTER; role reader và retention refs |
| Parent completion | Referral chưa thi công không strand A; performed point pending vẫn guard; no fake cancellation |
| Offline legacy | V1/V2/V3 original canonical bytes/signatures/replay/receipts/grants/handover unmodified |
| Offline mới |7actions + referral; stage/capture/dependency/actor/device; snapshot mismatch; policy revocation/assignment change |
| ACK/loss | HTTP200 ack=false, loss after commit, origin readback, recipient importer khác performer, no queue rewrite |
| Clock offline | Claimed vs admitted time, first late START denied, FINISH late supported exception, mixed still blocked |
| DB | Upgrade populated fixture, model/snapshot/index/filter/trigger inventory, old-code compatibility, safe downgrade denial |
| Contract | DTO strict fields, mode negotiation/old-client list, HTTP headers/no-store/CSRF, cursor scope, error envelope |
| Projection | Outbox dedupe/inbox/readback/counts, groupable fields, no double repair statistics, retention legacy history |

### 18.1. Test anchors tận dụng

- tests/RoadGuardSystem.ApiTests/Inspections/FieldPointExecutionHttpTests.cs và .Offline.cs.
- FieldDiscoveryHttpAdmissionTests/FieldDiscoveryHttpEvidenceTests/FieldDiscoveryValidationHttpTests.
- tests/RoadGuardSystem.ApiTests/Repairs/H4RepairPolicyHttpTests.cs.
- tests/RoadGuardSystem.IntegrationTests/Repairs/H4RepairPolicySqlTests.cs, NormalDispatchSqlTests.cs, FieldDiscoveryFastTrackSqlTests.cs.
- tests/RoadGuardSystem.ApiTests/Inspections/FieldPointOfflineMigrationTests.cs.
- Existing NORMAL/FIELD HTTP source/repair/evidence-reuse fixtures và schema inventory/discovery/gate.

Bổ sung tests vào class hợp lý trước khi tạo fixture nặng mới. Nếu identity đổi: lấy discovery/assembly/TRX thực, đồng bộ toàn expectedNames đúng xUnit display name; rà thiếu/thừa/trùng toàn phần ảnh hưởng.
Dùng artifact CI nguyên bản khi tái sử dụng đủ điều kiện, không sửa/giả TRX. Không cộng số test rerun trùng.
Mọi kiểm functional cuối dùng source/binary cuối; không dùng --no-build sau khi code đổi mà không rebuild.
Chỉ mở rộng full suite khi lỗi/delta đòi hỏi. CI trên GitHub không thay focused SQL atomicity/upgrade proof.

### 18.2. Trình tự kiểm đề xuất

1. Domain/unit nhanh cho evaluator/window/measurement conversion; red/green theo lỗi hoặc rule mới.
2. Một lượt focused HTTP trên SQL cô lập cho online+referral+native bridge; ghi full filter và TRX.
3. Migration/compatibility trên DB riêng, không production; nâng fixture có dữ liệu thật qua workflow.
4. Signed new + legacy regressions với capture/admission provider facts đúng; MinIO stub ghi rõ MOCK_VERIFIED.
5. Build/analyzer project ảnh hưởng, restore phụ thuộc cần thiết, format, git diff --check.
6. Discovery/manifest/reconciliation/source excerpts/schema/seed inventory và tooling tests nếu chúng thay.
7. Final exact-source rerun chỉ phần invalidated; hai self-review rồi handoff.
Không push trong phạm vi lượt kế hoạch; implementation sau chỉ push khi được giao.

## 19. Rủi ro và cách kiểm soát

| Rủi ro | Cách xử lý |
|---|---|
| Xóa grant check nhưng policy/scope vẫn phụ thuộc grant | Tách resolver + source/scope/coverage facts riêng, test thiếu grant thành công và deny cases |
| Policy resolver quá rộng cấp quyền ngoài dự án | Explicit scoped binding, ambiguity fail closed, authority fact audit |
| Mọi fail bị gán NORMAL | Readiness/FT eligibility/execution denial độc lập, reason map hữu hạn |
| Tự verified Defect từ khai báo Crew | Pending source row/acceptance thật, quyết định M0 rõ nếu muốn provisional Defect |
| Gọi ảnh VERIFIED là measurement confirmed | Measurement acceptance riêng và private immutable source adapter |
| Fake FIELD submission để reuse | Typed dossier provider, không insert CONFIRM/task Completed, không nới post-repair intake |
| Đồng hồ mới làm mất giới hạn cũ | Pin original START, no renewal/replay, same late START boundary |
| Offline cũ bị biến nghĩa | New protocol discriminator/version, historical verifier path nguyên vẹn |
| Source đổi sau lập kế hoạch | Pin hash/version, explicit invalidation/re-review, không rewrite snapshot |
| Feature off strand work | Chặn work mới, giữ read/incident/submission/review theo capability safe continuation |
| Double repair/group | Shared physical reservation, transaction/retry/race trên SQL thật |
| Giấy tờ test thành nguồn thật | Không chuyển TEST_ONLY/UNKNOWN/VERIFIED bằng flag; dữ liệu nghiệp vụ phải có căn cứ |

## 20. Điều kiện để gọi “hoàn tất BE”

- M0 decisions/wire/schema đã khóa; không còn policy-only chỉ là bỏ if hoặc client tự quyết quyền.
- Cả assigned Defect qua task/lô và lỗi phát sinh từ đo/NORMAL có journey thật; hai chế độ giao, policy pin và từng điểm độc lập đã kiểm.
- Không manual grant cho new mode nhưng đủ mọi authority/evidence/time/source guard.
- Đo đủ vượt ngưỡng/no policy có referral durable, hiển thị đúng Kho lỗi, accepted facts vào NORMAL thật không remeasure vô cớ.
- Chưa policy vẫn tạo Chỉ đo được, conditional task/batch bị chặn. Policy ambiguity/invalid measurement/coverage/authority/time không bị chuyển thành success.
- Legacy contract/offline lịch sử đọc/verify/replay đúng, new offline hết scope và có captures thật trong điều kiện kiểm.
- Migration safe trên DB cô lập, không FK/type fake; native SUP approval và final giữ nguyên.
- Handoff Web/Mobile có API/enum/payload/errors/readback/retry, sơ đồ state, ví dụ đủ; Postman/.http/OpenAPI đúng source.
- Tests/build/format/gates có evidence exact SHA,0fail/skip ngoài scope được giải thích; số kiểm không cộng trùng.
- Hai self-review thực:1actor/policy/data/time/evidence/atomicity;2legacy/protocol/consumer/schema/contract/race.
- External review, Web/Android, live storage và deployment ghi riêng; chưa kiểm thì UNKNOWN, không suy BE PASS thành app PASS.
- Không tự cập nhật Ubuntu hoặc bật flag từ việc hoàn tất code.

## 21. Ví dụ nghiệp vụ dùng để nghiệm thu sau này

### Ví dụ A — Đạt policy, không cấp grant theo chuyến

Nam làm A đo đạc, gặp B đúng scope. Có policy project/type/route, đủ BEFORE/MEASUREMENT và measurement schema.
BE assessment trả ELIGIBLE; START recheck và tự ghi authority hệ thống, không có PM grant command.
Nam FINISH/AFTER/submit; PM source acceptance nếu còn pending, review ACCEPT rồi final. B CONFIRMED, A/Case không tự đóng.

### Ví dụ B — Vượt một ngưỡng

B có metric đúng unit/đầy đủ, một giá trị lớn hơn max. Assessment READY + NORMAL_CANDIDATE, START không được.
Nam nộp normal-referral, nhận measuredSubmissionId/referralId cùng receipt; không AFTER/FINISH giả.
PM mở Kho lỗi thấy nguồn đo chờ xác minh hoặc đã chấp nhận theo trạng thái thật. Sau acceptance, dùng cùng đo/ảnh lập NORMAL. Nếu phương án NORMAL cần metric khác, yêu cầu bổ sung riêng metric đó với lý do.

### Ví dụ C — Không policy và không schema

Không tìm thấy policy không đủ để gọi hồ sơ “đo đủ”. Nếu schema type có sẵn và scope hợp lệ: có thể referral.
Nếu không có required measurement schema: CONFIGURATION_BLOCKED, giữ dữ liệu, PM sửa cấu hình đúng quyền. Không tạo NORMAL groupable tự động.

### Ví dụ D — PM thay policy lúc Crew đang đo

Assessment dùng policy R1. Trước START, R1 bị revoke/thay binding R2. START cũ trả stale/deny, không tự sửa request thành R2.
Crew GET/re-assess ý định mới, giữ audit R1/R2. Nếu đủ NORMAL vẫn dùng phần measurement hợp lệ, không xóa ảnh cũ.

### Ví dụ E — NORMAL đang làm gặp lỗi mới

A là FIELD task của native NORMAL item, Nam gặp B khác scope không conflict. B đi point flow3 nếu đủ policy/guards, không đổi mode hoặc obligation của A.
Nếu B overlap active/completed reservation: block, không coi khác pointId là khác công việc vật lý.
Nếu B vượt policy: referral dưới parent A, không tự nhét B vào native group A đang chạy.

### Ví dụ F — Offline cũ và mới

Queue V3/grant đã ký tiếp tục xử lý nguyên version. New mode chuẩn bị V4 khi được hỗ trợ, pin policy authority/window.
START đầu sau expiry bị chặn dù claimed time sớm; đo đủ có thể nộp referral theo report authority, không giả thi công.
Import giữ người thực hiện gốc, không phát quyền PM cho người đưa package lên.

## 22. Nguồn pin và bàn giao của lượt kế hoạch

Tất cả link dưới pin base 9213841e; tên mới trong plan là PROPOSED.

| Chủ đề | Nguồn |
|---|---|
| HTTP point | [Controller](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.API/Controllers/FieldRepairPointsController.cs), [DTO](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.DTOs/Inspections/FieldRepairPointDtos.cs) |
| Point domain | [FieldRepairPoint](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/Repairs/FieldRepairPoint.cs) |
| Authority cũ | [PointGrants](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PointGrants.cs) |
| Admission/result/disposition | [PointExecution](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PointExecution.cs) |
| Policy immutable/rules | [Domain](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/Repairs/RepairPolicyAndAuthorization.cs), [Repository](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Repairs/RepairPolicyRepository.cs) |
| Grant-dependent evaluation | [Submissions](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.Submissions.cs) |
| Source publication | [PointSources](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PointSources.cs) |
| Original window | [Resolver](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldPointWindowResolver.cs) |
| Offline | [PointOffline](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PointOffline.cs), [Protocol](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/Offline/OfflineFieldPointProtocol.cs) |
| Reuse hiện tại | [Evidence](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldInspectionWorkflowRepository.Evidence.cs), [Controller](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.API/Controllers/FieldInspectionWorkflowController.cs) |
| NORMAL accepted measurement | [NormalDispatchRepository](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Repairs/NormalDispatchRepository.cs) |
| Native result lineage cần giữ | [Producing](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.Producing.cs) |
| Reservation | [FormalRepairScopeAdmission](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/Repairs/FormalRepairScopeAdmission.cs) |
| Contract nền | [FIELD-POINT-CONTRACT-LOCAL](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/planning/development/FIELD-POINT-CONTRACT-LOCAL.md), [group/batch](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/deploy/fe-handoff/DEFECT-GROUP-MEASUREMENT-BATCH.md) |

**Lượt này chưa thực thi acceptance test, build, migration hoặc HTTP.** Chỉ kiểm source có liên quan và kiểm tài liệu. Không claim toàn bộ source audit hoặc contract cuối đã được chốt từ số link hợp lệ.
Không thay code, source default, cờ production, dữ liệu, nhánh Git hay WIP khác.


## 23. Tự rà plan và trạng thái thực thi

- Self-review1: đối chiếu grant/capability, grant-dependent scope resolver, policy min/max và source/measurement/result independence. Bổ sung authority fact hệ thống, rule classification hữu hạn và no-fake native submission.
- Self-review2: phân biệt premeasurement adapter với REPAIR_CLAIM/POST_REPAIR; explicit measurement-review command và xử lý bổ sung khi parent đã kết thúc; mode/protocol opt-in giữ legacy; kiểm các nguồn liên quan và phạm vi docs-only.
- Hai lượt trên là tự rà thiết kế, không là external review, không chứng minh runtime/app hoặc tests.
- Những lựa chọn M0 còn nêu trong plan là các quyết định contract/data cần ghi nhận khi giao implementation; không tự coi chúng đã được duyệt hoặc triển khai.
- Chưa có test nghiệp vụ/build/SQL/HTTP/deploy mới trong lượt này. Không thay production flags, kể cả cờ hàng chờ phản ánh trùng đã được yêu cầu giữ bật.

## 24. Bổ sung R2 — truy vết bản FE mới và tiêu chí end-to-end

### 24.1. Chín thay đổi so với plan R1

1. Bổ sung điểm đã giao của task đơn/Measurement Batch, không chỉ B/C phát sinh.
2. PM chọn hai assignment modes ngay create/preview/dispatch.
3. Policy set có rule theo từng loại lỗi, scope/unit/safety và revisions; pin trước giao conditional.
4. Không có policy: Chỉ đo vẫn hợp lệ; conditional create/dispatch phải bị chặn.
5. Item1 đủ điều kiện được sửa trước item2/item3, không all-items barrier.
6. Không cần grant/duyệt điểm/xác nhận số đo trước START của conditional point đủ guard.
7. Assigned Defect cập nhật chính hồ sơ đó; không tạo Crew source hoặc Defect trùng.
8. Đo đủ vượt ngưỡng hoàn thành **phần đo**, có continuation NORMAL; không đồng nghĩa phần sửa xong.
9. Parent/task mode, subject binding, snapshot/progress/readers và test matrix đều cần mở rộng; không chỉ thay một grant validator.

### 24.2. Luồng điểm đã giao

PM có policy set R7 gồm rule ổ gà/lún/... → giao conditional batch M01 cho Nam với A/B/C, pin từng type.
Nam accept/start task A và đo đủ A → BE đánh giá A theo pin, không chờ B/C → nếu đủ START repair A với authority hệ thống → FINISH/AFTER/result → PM hậu kiểm/final.
- Original Defect A và source links giữ nguyên. Source acceptance adapter lấy actual accepted source facts; không gán KEEP_NEW cho source không tồn tại để vượt PointReviewReady.
- Task start đo và repair execution START là facts khác nhau; đồng hồ lấy đúng original start của task theo contract, không tự reset khi bấm sửa.
- Các ảnh BEFORE/MEASUREMENT đã nộp đúng FIELD task/assignment được reuse làm facts assessment qua provenance adapter, không bắt upload lại chỉ để đổi target thành executionPointId.
- Nếu dùng online upload trực tiếp cho policy execution context mới, BE công bố purpose/target riêng; không retarget file đã tồn tại. Signed upload vẫn theo declared parent/capture context của protocol mới.
- Task/point readback trả linked defect/task/execution context và measurement/repair progress riêng; batch item mở đúng task cũ.

### 24.3. Luồng Chỉ đo

PM không có FT policy vẫn tạo/giao MEASURE_ONLY theo measurement schema hợp lệ.
Crew nộp số đo/ảnh theo FIELD cũ; source/review/Completed của phần đo giữ contract riêng. Không bật repair START vì một policy được publish sau đó.
Có nhu cầu chuyển hướng NORMAL thì giữ accepted measurement source qua native flow hoặc referral được cấp quyền; không buộc tạo policy trước khi làm Chỉ đo.

### 24.4. Điểm đã giao vượt ngưỡng

A có Defect thật → Crew đo đủ vượt ngưỡng → nộp đo/referral cùng Defect A → phần đo được ghi nhận, START FT bị chặn, Kho lỗi đọc được measurement/policy reasons.
Không tạo A2 hoặc duplicate source chỉ để nối point code. PM không phải thao tác cấp grant để “cho chuyển NORMAL”.
Các phép xác minh/review đo cần cho kế hoạch NORMAL thực hiện sau nộp; không biến chúng thành prerequisite START FT của trường hợp đạt policy.
Task progress phải phân biệt MEASUREMENT_SUBMITTED/ACCEPTED và NORMAL_CONTINUATION, không giả sửa Completed.

### 24.5. Subject-aware DTO và metadata

Các DTO mới có tagged subject:
- ASSIGNED_DEFECT: actual defectId/version, fieldTaskId/current assignment, existing source lineage và measurement source refs.
- DISCOVERED_SOURCE: actual observation/sourceId/version, optional defectId sau quyết định nguồn.
Body/header của writer legacy không đổi. Assessment mode mới phải nhận subject/measurement facts tương ứng; không bắt assigned point bịa FieldDiscoverySubmitInput để gọi assessment cũ.
Normal-referral/measurement-review pin subjectVersion typed (kind,id,version) cùng point ETag; sourceVersion chỉ có nghĩa đúng cho DISCOVERED_SOURCE, không nhét Defect rowversion vào sourceVersion legacy.
GET mới trả subjectKind/subjectVersion, assignment intent/policy pins, evaluation/authority/referral và nextActions đúng quyền.
Những ví dụ point.sourceState/sourceVersion ở R1 là ví dụ cho DISCOVERED_SOURCE; ASSIGNED_DEFECT phải có representation riêng/nullable rõ, không trả state PENDING_PM giả cho Defect accepted.
Native result lineage/RepairItem FK/FieldDiscovery source IDs không thay để chiều schema DTO.

### 24.6. Progress và checkpoint từng điểm

Batch create atomic; execution independent. Group item states không khóa lẫn nhau.
Task A measurement chưa accepted nhưng dữ liệu đầy đủ và conditional guard đạt vẫn có thể repair START; chỉ quyền/state được BE trả mới bật nút.
Đo đủ đã submit không tự là PM measurement CONFIRM. Repair submit không là ACCEPT/final. Final point không tự đóng Defect/Case hoặc task khác.
Khi A đi NORMAL, “xong phần đo” phải có acknowledgment/progress riêng; nếu FIELD Completed hiện yêu cầu PM review thì giữ review đó hoặc thiết kế transition mới explicit, không bypass/fake.
Không đóng cả batch chỉ vì một điểm CONFIRMED. Không cộng referral đo như completed repair.

### 24.7. Offline/policy pins bổ sung

Snapshot mới chứa assignment intent, policy set/rule/binding pins từng item và subject discriminator, không lấy một global grant hoặc flag cho cả lô.
Đổi pin/rule của itemB không cho replay A đổi policy. Một item stale không biến cả batch ACK thành success.
MEASURE_ONLY snapshot không có START permission, vẫn hỗ trợ measurement/report legacy đúng quyền.
Assigned files/captures trỏ context thật, không trộn target/source key với discovered point.
Batch task IDs và policy pins phải được dựng từ producer đã commit; không tạo task local/authority giả khi preview chưa dispatch.
Offline cũ giữ byte semantics; offline schema4 mới/point flow3 policy subject mapping phải chốt cùng M0, không dựa cùng số version để suy equivalence.

### 24.8. Ca nghiệm thu bổ sung từ FE rev2

| ID | Ca | Tiêu chí |
|---|---|---|
| R2-01 | Dự án chưa policy | Chỉ đo tạo/giao được; conditional task/batch bị chặn trước commit |
| R2-02 | Lô3điểm, A đủ trước | A START repair khi B/C chưa đo, không grant/PM CONFIRM measurement |
| R2-03 | Assigned A vượt | Same defectId, một measured referral, không tạo Defect/FieldDiscovery giả |
| R2-04 | New B dưới conditional task | Rule theo type/scope đúng, không lấy type của A; đủ thì tự authority |
| R2-05 | New B dưới native NORMAL | A mode/obligation/SUP rules giữ nguyên; B độc lập, conflict scope vẫn chặn |
| R2-06 | Publish/revoke trong preview→dispatch | Dispatch recheck tất cả; một fail rollback cả task/batch/outbox/receipt |
| R2-07 | Policy đổi assessment→START | Giữ pinned evaluation hoặc stale/deny theo hiệu lực; không silently chọn R mới |
| R2-08 | Multi-type policy set | Mỗi item đúng metric/unit/rule/revision; no threshold leakage |
| R2-09 | Đúng min/max, metric sai/thiếu | Boundary inclusive; invalid data không auto NORMAL “đo đủ” |
| R2-10 | Retry/referral/đổi Crew | Không duplicate, current authority được kiểm, lịch sử không đổi |
| R2-11 | PM supplement/ACCEPT/final | Đúng subject/submission/version; không có gate PM trước START |
| R2-12 | Có native group active | Trả ref có quyền và chặn gom trùng, không đổi state cũ |
| R2-13 | Conditional batch bổ sung M02 | Pins/intent explicit, không rewrite M01 hoặc đổi clock |
| R2-14 | Source/measurement chưa verified | Hiển thị đúng readiness; không fake groupable hoặc sửa source accepted |
| R2-15 | Chỉ đo rồi publish policy | Không auto-upgrade quyền task/queue đã giao |
| R2-16 | Client cũ / schema cũ | Không nhận state/mode không hiểu, signed bytes/replay lịch sử giữ nguyên |

### 24.9. Các lựa chọn còn cần freeze trước code

- MEASURE_ONLY có cấm FT cho cả lỗi phát sinh hay có discovery authorization riêng? Đề xuất cấm auto-upgrade; FE cần thấy điểm này rõ, không nhận đã thống nhất nếu chưa.
- Assigned policy execution representation và reader union: bảo toàn FK/triggers legacy, không synthetic FieldDiscovery.
- Policy set/application binding/version semantics và explicit refresh task intent.
- “Hoàn thành phần đo” là measured submitted hay PM accepted trong từng reader; phải công bố cả hai, không gộp.
- Kho lỗi nguồn phát sinh chưa được xác minh: pending source row hay provisional Defect có trạng thái riêng. Plan vẫn khuyến nghị không tự verified.
Những điểm này là thiết kế cần M0 ghi quyết định trước implementation, không chặn việc soạn/audit plan; không có câu hỏi xin quyền sửa server trong lượt này.

### 24.10. Nguồn mới đã đối chiếu ở R2

| Seam | Source pin base9213841e |
|---|---|
| Create FIELD DTO | [FieldInspectionWorkflowDtos](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.DTOs/Inspections/FieldInspectionWorkflowDtos.cs) |
| Operational task/mode | [FieldInspectionTask](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/Inspections/FieldInspectionTask.cs) |
| Create/preview common path | [Business](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/FieldInspectionWorkflowRepository.Business.cs) |
| Batch DTO | [DefectGroupDtos](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.DTOs/Inspections/DefectGroupDtos.cs) |
| Batch→FIELD mapping | [DefectGroupFacts](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.BusinessObjects/PersistenceFacts/DefectGroupFacts.cs) |
| Atomic batch validation | [DefectGroupRepository](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Implementations/Inspections/DefectGroupRepository.cs) |
| Point FK/check constraints | [FieldRepairPointConfiguration](https://github.com/HoangAnhVu2207/RoadGuardSystem/blob/9213841e3821d0925b672c15036d80df8147f41c/RoadGuardSystem.Repositories/Configurations/FieldRepairPointConfiguration.cs) |

Self-review R2 lần1: bổ sung assigned subject, hai assignment modes, policy pin/per-type và independent point admission vào nội dung chính.
Self-review R2 lần2: phát hiện composite FK FieldDiscovery/RuleVersion2 không cho wrap assigned bằng DTO đơn giản; ghi schema/adapter spike cần thiết, typed subject versions và không auto-upgrade Chỉ đo.
HISTORICAL — Kết thúc lượt soạn plan, trước khi được giao triển khai.

## 25. Thực thi R2 trên worktree local ngày 21/12/2026

M0–M1. Chốt giao chỉ đo và sửa có điều kiện, pin policy-set bất biến, schema riêng cho point mới. Task NORMAL chỉ hỗ trợ phát sinh B/C, không đổi A. Nếu chưa gắn set cho NORMAL, chỉ chọn khi có duy nhất một set dự án đang hiệu lực. Không có set thì chỉ đo, nhiều set thì chặn chọn ngầm.

M2–M4. Đã triển khai record, đánh giá, START và nghiệm thu độc lập, hồ sơ đo, hàng chờ PM và tái sử dụng nguồn đã chấp nhận đến PRE_EXECUTION của NORMAL. Hàng chờ dùng list flowVersion=3 và normalReferral.state. Không thêm API cấp quyền thủ công. Không đổi yêu cầu AFTER và nghiệm thu cuối NORMAL.

M5. Signed schema 4 opt-in, kiểm capture theo binding cả khi Crew tự upload. Giữ adapter cũ, cửa sổ gốc, chữ ký, receipt và replay. Thời gian vật lý offline vẫn UNCERTAIN.

M6. Xem [handoff và TRX mục 15](../../deploy/fe-handoff/FIELD-POLICY-POINTS.md#15-nghiệm-chứng). Đã kiểm 143 test duy nhất trên source local, không suy diễn thành full CI hay app PASS.

- Tự rà lần 1 về quyền, trạng thái, thời gian, nguồn và cạnh tranh. Đã chặn đổi nhiệm vụ NORMAL A thành FastTrack, khóa assessment chờ duyệt/đã nhận và kiểm cạnh tranh START, coverage, assignment và quyền đọc.
- Tự rà lần 2 về tương thích, schema, signed capture và contract. Đã khôi phục schema fixture sau negative downgrade, giữ nguyên assertion rollback, kiểm ràng buộc ảnh gốc, đồng bộ source evidence và đối chiếu toàn bộ tên test trong lane.
- Chưa review ngoài, commit, push, đổi cấu hình hay triển khai Ubuntu. Không thay đổi Web, Mobile hoặc fixture Android.
