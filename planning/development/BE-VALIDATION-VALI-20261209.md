# BE-VALIDATION-VALI: thống nhất validation theo audit Mobile

Status: LOCAL_VERIFIED, CI_VERIFIED, RUNTIME_VERIFIED. Owner yêu cầu viết spec, lập plan và thực hiện trong chat ngày 2026-12-09; sau bàn giao local đã yêu cầu kiểm lại và cập nhật server. Writer: Anh/Codex; checkout `codex/anh-drone-gps-validation`. Base: `a4cc742265e2dee10f49fee3ddf154b123e512e3`; fetch khi bắt đầu xác nhận origin/develop và origin/deploy cùng SHA này. Dirty ban đầu: chỉ `deploy/fe-handoff/FE-SHORT-DISPLAY-CODES-AUDIT.md` chưa tracked; giữ nguyên phần audit FE. Release ứng dụng: `b8bb9d3117084d92e231eafab9ddf8ec35128c97`, kết quả task 5 bên dưới.

## Mục tiêu và nguồn

- `TARGET_CONFIRMED`: reason tối đa 1.000 ký tự; sửa upload sai role, bổ sung validation Field Discovery và phòng vệ role của Notifications. Chỉ sửa BE và tài liệu bàn giao, không sửa source FE/Mobile.
- `CURRENT_VERIFIED` tại base: `vali.md` do Mobile cung cấp là báo cáo đầu vào, đã đối chiếu các symbol dưới đây. Báo cáo không tự chứng minh lỗi runtime.
- `CURRENT_VERIFIED`: `FieldInspectionWorkflowRepository.Reason` cho 2.000, nhưng `FieldInspectionAssignment.End/Create` và cấu hình SQL chỉ cho 1.000. `UploadService.CreateCoreAsync` trả InvalidInput cho role không được hỗ trợ. `FieldDiscoveryRepository.ValidateSubmission` chưa đối chiếu loại/đơn vị/cận trên/số lẻ/thời gian ảnh. `NotificationsController.MarkRead` gọi parser role có thể throw, dù auth middleware đã chặn JWT role sai.
- `TARGET_CONFIRMED`: owner chốt qua câu trả lời trong chat: chặn time-anchor số âm từ đầu vào; giữ kiểm tra toàn vẹn thời gian phía sau.

## Hành vi và dữ liệu

### 1. Lý do thao tác nhiệm vụ Crew

Các action hiện có dùng `FieldTaskActionInputFact` và helper `Reason` (accept/reject/cancel/assign/reassign) yêu cầu reason không rỗng sau trim, tối đa 1.000 ký tự sau trim. 1.000 hợp lệ, 1.001 trả `400 validation_error`. Payload/route, quyền dự án, ETag, khóa chống trùng và giới hạn domain/DB giữ nguyên. Request bị từ chối không đổi nhiệm vụ, assignment, history hoặc outbox.

### 2. Upload sai role

`POST /api/v1/uploads`: tài khoản đã xác thực nhưng role không được luồng upload này hỗ trợ nhận `403 access_forbidden`, thay vì `422 upload_validation_failed`. Role hợp lệ vẫn kiểm payload theo contract hiện hành. Không mở quyền Reporter vào upload nhân sự; luồng ảnh phản ánh riêng không đổi. Không khởi tạo multipart, không ghi file/upload khi bị từ chối. Không thay tuyến upload offline.

### 3. Field Discovery submissions

`POST /api/v1/projects/{projectId}/field-observations/{observationId}/submissions`:

- `measurements[].type` phải parse được thành `MeasurementType` đã định nghĩa, khác Unknown; tương thích parse hiện có ở intake đo đạc (không phân biệt hoa/thường).
- Type Area đi cùng dimension `AREA`, unit `m²`. Các type khác đi cùng `LENGTH`, unit `mm`, `cm` hoặc `m`; unit được đối chiếu sau trim và chuẩn hóa chữ thường, như domain đo đạc hiện có.
- Value KNOWN: từ 0 đến `9999999999999.999999`, tối đa sáu chữ số thập phân có nghĩa. Không âm, không tự làm tròn. UNKNOWN vẫn có value null và unknownReason theo contract hiện hành; loại/chiều/đơn vị vẫn phải hợp lệ.
- `evidence[].capturedAt` vẫn nullable; nếu có thì không được sau thời điểm server tiếp nhận lần nộp. Không tạo timestamp hoặc GPS thay thế. Không bổ sung yêu cầu bắt buộc GPS/ảnh/số đo nếu contract hiện có cho phép gửi PM xem xét.
- Vi phạm các kiểm tra mới trả `400 validation_error` theo cơ chế lỗi hiện hành. Không persist submission, evidence, defect, task con hoặc outbox. Draft giữ version/state; cùng request thành công gửi lại vẫn replay trước validation mới.
- Các kiểm tra sẵn có về ObservedAt, assignment, defect type đang hoạt động, quyền Crew/dự án, ảnh VERIFIED, grant Fast Track, điều kiện KEEP_NEW, If-Match và idempotency giữ nguyên. Bộ hồ sơ hợp lệ nhưng chưa đủ Fast Track vẫn về PENDING_PM.

### 4. Notifications

Cả GET list, GET detail và POST read phải đọc actor/role qua parser an toàn hiện có (`ProjectRoleClaimParser`). Thiếu/sai role hoặc actor không parse được trả `401 auth_unauthorized` trước khi gọi service. Role hợp lệ giữ quyền sở hữu thông báo, phân trang, metadata, ETag, If-Match và replay. Không thay auth middleware chung hay contract metadata.

### 5. Time-anchor

`POST /api/v1/projects/{projectId}/offline/time-anchors`: nếu `requestSentMonotonicMilliseconds` được gửi và < 0 thì trả `400 validation_error`; 0 và số dương vẫn hợp lệ; nullable giữ như hiện tại. Không ghi anchor/receipt khi payload sai. Giữ đánh giá CONTRADICTORY cho dữ liệu âm cũ và không chặn GET anchor cũ chỉ vì giá trị âm. Gửi lại request tạo mang số âm cũng bị chặn; replay request hợp lệ vẫn theo contract hiện hành.

## Quyền ghi và phạm vi file

Anh/Codex là writer duy nhất trong gói. Không sửa migration, DbContext/snapshot, DI, workflow CI, canonical wire contract hoặc seed. Gói local đã hoàn tất trước yêu cầu phát hành. Bước tích hợp bổ sung đăng ký test vào `tests/CI/api-lanes.json` và đồng bộ bằng chứng source trong `swagger-source-expectations.json`; triển khai theo quy trình hiện có, giữ dữ liệu và cấu hình.

- Production: `FieldInspectionWorkflowRepository.Business.cs` (Reason), `UploadService.cs` (CreateCoreAsync), `FieldDiscoveryRepository.Submissions.cs` (ValidateSubmission và caller), `NotificationsController.cs` (parser actor/role), `OfflineWorkflowRepository.TimeAnchors.cs` (guard tạo anchor).
- Tests: test upload admission unit; test validation API mới trong Inspections/Notifications/Files và Offline nếu có. Tái sử dụng fixture SQL cách ly hiện hành, thêm test partial khi dùng helper có sẵn. Không sửa fixture dùng chung.
- CI integration: đăng ký ba class mới và 22 identity test đã chạy vào các lane API 3/4/9 hiện có; không đổi workflow, số lane, bộ chọn của test cũ hoặc điều kiện gate.
- Docs: spec này, plan cùng thư mục, một bàn giao validation cho FE, README và CHANGELOG Knowledge Space BE, liên kết từ audit FE hiện có.

## Chấp nhận, kiểm thử và bàn giao

- TDD: regression đỏ có nguyên nhân đúng trước sửa; xanh sau sửa. Test thật HTTP/SQL cho status và không ghi dữ liệu; mock storage chỉ xác minh contract upload, không coi là S3 live.
- Reason: boundary 1.000/1.001, trim/rỗng, accept và reject; không có state/outbox thay đổi khi lỗi.
- Upload: Reporter bearer -> 403, không ghi file/upload; staff hợp lệ vẫn chạy. Unit kiểm không gọi repository/storage khi sai role.
- Discovery: type sai/Unknown/numeric enum ngoài miền, dimension/unit sai, value vượt cận/quá precision/âm, CapturedAt tương lai -> 400 và không thay draft/history/child writes. Có ca Area/LENGTH, 0, UNKNOWN, thiếu ảnh/GPS hợp lệ -> PENDING_PM, replay và scope denial.
- Notifications: role sai/rỗng/thiếu trả 401 trên ba action, không throw/call service; valid role không bị chặn. Chạy HTTP regression có auth thực.
- Thực hiện tuần tự các kiểm SQL nặng. Hai lượt tự review: hành vi/quyền/atomicity; sau đó phạm vi/consumer/docs. Ghi riêng review độc lập nếu có. Kết quả local không chứng minh đã deploy hay Mobile đã tích hợp.
- Bàn giao ghi chính xác API/giới hạn/status và phần FE cần đối chiếu. Knowledge Space giữ ngắn, nhật ký ở CHANGELOG, dẫn link bằng chứng thay vì chép log vào nhiều file.

## Kết quả thực hiện

`CURRENT_VERIFIED` trên working tree dựa trên SHA nêu trên, ngày 09/12/2026:

| Kiểm tra | Kết quả cuối |
|---|---|
| Unit toàn dự án test | 1.469 pass, 0 fail, 0 skip; gồm 15 upload admission và 35 time evaluator |
| Reason, upload role, Notifications | 16 API pass, 0 fail, 0 skip; gồm 9 hồi quy Notifications |
| Field Discovery validation/evidence/admission | 23 API pass, 0 fail, 0 skip |
| Time-anchor HTTP | 1 pass, 0 fail, 0 skip; kiểm nhiều request trong một journey, gồm legacy/replay/quyền/revocation |
| Field Discovery Fast Track | 2 SQL integration pass, 0 fail, 0 skip; cả giữ và thu hồi grant |

### Lệnh tái kiểm và điều kiện local

```powershell
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --filter FullyQualifiedName~Anh01UploadAdmissionTests
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --filter 'FullyQualifiedName~CrewActionValidatesTrimmedReasonBeforePersistingEffects|FullyQualifiedName~UploadRoleValidationHttpTests|FullyQualifiedName~NotificationActorValidationTests|FullyQualifiedName~P2NotificationApiTests'
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --filter 'FullyQualifiedName~FieldDiscoveryValidationHttpTests|FullyQualifiedName~FieldDiscoveryHttpEvidenceTests|FullyQualifiedName~FieldDiscoveryHttpAdmissionTests'
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --filter FullyQualifiedName~OfflineTimeAnchorHttpTests
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --filter FullyQualifiedName~OfflineTimeEvaluatorTests
dotnet test tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj --filter FullyQualifiedName~FieldDiscoveryFastTrackSqlTests
```

Các test SQL dùng container/database riêng. Lượt Fast Track đầu có 2 lỗi khởi tạo fixture do biến `ROADGUARD_TEST_SQL_SERVER_CONNECTION_STRING` kế thừa trỏ endpoint không truy cập được; bỏ biến chỉ trong process kiểm thử để fixture tự tạo Testcontainers, chạy lại đạt 2/2. Không dùng DB chung.

Lượt unit tổng hợp đầu có 5 lỗi export vì thiếu biến phông Unicode, còn 1.464 test đạt. Build đã thành công. Cấu hình `RG_TEST_UNICODE_FONT` trỏ DejaVuSans.ttf có sẵn trong runtime local, sau đó chạy cùng binaries bằng lệnh sau đạt 1.469/1.469:

```powershell
# Đặt RG_TEST_UNICODE_FONT tới file DejaVuSans.ttf có sẵn trên máy trước khi chạy.
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --no-build --logger 'trx;LogFileName=vali-unit.trx' --results-directory .superpowers/sdd/BE-VALIDATION-VALI-20261209-plan/unit-final-results -v quiet
```

Regression đã đỏ đúng nguyên nhân trước sửa: accept reason 1.001 được nhận; Reporter upload trả 422; invalid role tới controller Notifications không được chặn an toàn; 12 biến thể số đo sai được nhận và ảnh tương lai tới bước scope 409; time-anchor âm trả 201. Sau sửa các test mới và hồi quy liên quan đều xanh. Reject reason quá dài và số đo âm đã có guard khác ở baseline, được giữ làm đối chứng.

Build còn cảnh báo analyzer có sẵn (`CA1000`, `CA1305`, `CA1512`, `CA1707`, `CA1822`, `CA1861`); test SQL có cảnh báo EF hiện hành. Không coi đây là build không cảnh báo và không sửa ngoài phạm vi để dọn chúng. Bằng chứng chi tiết/log/TRX nằm trong scratch local `.superpowers/sdd/BE-VALIDATION-VALI-20261209-plan/`; các giới hạn cần bàn giao được ghi ngay trong spec này.

`dotnet format RoadGuardSystem.slnx --verify-no-changes --no-restore --include <các file C# thay đổi>` kiểm toàn bộ file code trong gói và chỉ báo một lỗi xuống dòng ở test upload. Sau sửa whitespace, kiểm lại đúng file này đạt exit 0; không đổi logic. `git diff --check` đạt và 11 link tương đối trong spec/plan/handoff/changelog đều có đích tồn tại.

### Hai lượt tự review và review độc lập

1. Hành vi/quyền/atomicity: đọc lại năm production diff và kiểm denial không ghi dữ liệu, trim/boundary, role trước payload, trạng thái PENDING_PM/Fast Track, create-only anchor và receipt/origin replay. Xác nhận GET anchor âm cũ vẫn được bảo vệ bằng digest/quyền/device; evaluator vẫn báo CONTRADICTORY. Các task đều có self-review và sửa test expectation PM upload theo đúng thời điểm tạo multipart hiện hành.
2. Phạm vi/consumer/docs: giữ ID/route/schema, không migration/seed/DI/FE/Mobile/server edits. Tài liệu ghi API/mã lỗi thực tế và phân biệt validator với điều kiện cấp Fast Track. Knowledge Space chỉ thêm chỉ dẫn ngắn, nhật ký ở CHANGELOG. Rà formatter phát hiện một chỗ xuống dòng test upload; sửa định dạng trước bàn giao.

Review độc lập bởi các Codex reviewer sau từng task: cả ba được duyệt, không có lỗi code chặn bàn giao; minor về cảnh báo/giới hạn môi trường được giữ ở trên. Review tổng hợp cuối đã duyệt gói local, không có Critical/Important. Reviewer ghi nhận `Enum.TryParse` giữ khả năng parse chuỗi kết hợp tên nếu giá trị kết hợp thuộc enum đã định nghĩa, tương thích intake hiện hành; client vẫn cần gửi một tên chuẩn theo bàn giao, không mở rộng phạm vi parser trong gói này. Không coi review Codex là review GitHub/ChatGPT bên ngoài.

### Kiểm lại trước phát hành theo yêu cầu owner

Lượt mới ngày 09/12/2026 build và test lại đạt 1.469 unit, 40 API mục tiêu, 2 SQL integration; không fail/skip. Bằng chứng TRX/log có tiền tố `release-` trong scratch cùng gói. CI discovery ban đầu phát hiện ba class mới chưa đăng ký; thêm đúng 25 dòng vào `api-lanes.json` (ba class và 22 identity lấy từ TRX thực thi), sau đó discovery xác nhận 259 class. Verify-CiWorkflow, TRX gate fixtures và 12 lane gate fixtures đều đạt. Đây là bổ sung đăng ký test phục vụ phát hành, không phải thay đổi chức năng.

Preflight SSH xác nhận hostname `roadguardsystem`, release đang chạy `3c919858395fbb21dc3efb99500420d37b9c314e`, API/AI/SQL/MinIO healthy. `/srv/roadguard` gắn `/dev/sdb1` ext4 HDD, còn khoảng 272 GiB; root filesystem còn 61 GiB, MemAvailable khoảng 12,3 GiB, khóa bảo trì rảnh. Script update-reviewed hiện hành có SHA-256 `6f07122f9f32283cf70501505f73dc5f2ce7d462934ee15ea5c50d2fd3e1cb79`, trùng source đã kiểm. Không có migration mới trong gói.

CI develop đầu trên `1785b9222e95dbb6564081c9e2200fe4a62e462c` đạt 21/23 job; API lane 3 và gate tổng hợp fail vì tám trích đoạn source cũ, lặp trong 16 dòng evidence của ba file đã sửa. Tái hiện đúng lỗi trên local (1 fail), chỉ cập nhật evidence/line; không đổi route identity, owner hay điều kiện gate. Kiểm lại toàn bộ `ManualSwaggerContractTests` đạt 42/42, không fail/skip. [CI đầu](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/48144692371).

### Phát hành và xác minh Ubuntu

`CURRENT_VERIFIED` ngày 09/12/2026: commit `b8bb9d3117084d92e231eafab9ddf8ec35128c97` được push nhánh làm việc và develop, sau đó fast-forward deploy. [CI develop](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/48147986911) và [CI deploy](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/48150227805) đều đạt 23/23 job trên đúng SHA. Chỉ đồng bộ source evidence sau lỗi CI đầu; không có bản sửa production phát sinh thêm.

Đã dùng `update-reviewed.sh` với expected `3c919858395fbb21dc3efb99500420d37b9c314e` và target cố định nêu trên; updater exit 0. Backup `/srv/roadguard/backups/20261208T200959Z` nằm trên HDD `/dev/sdb1`, SQL COPY_ONLY/CHECKSUM và RESTORE VERIFYONLY đạt, cả database/archive/RELEASE qua SHA-256. Receipt `release.json` xác nhận sourceBranch `deploy`, target SHA, các image thực tế và `appliedMigrations: []`; kích hoạt lúc 03:21:33 ngày 09/12/2026 giờ Việt Nam. Symlink current, active-release và image API cùng bản; API/AI/SQL/MinIO healthy. Image API `sha256:535ea90793afb90ada42e02bc23921609f2e322761796d472dd285f1564e87b5`.

Recovery check sau phát hành xác nhận nguyên schema `20261207025648_RepairLateClaims`, model checksum, mount dữ liệu và các số lượng: 11 dự án, 16 tài khoản, 19 job, 19 attempt, 1.807 phát hiện, 2.170 artifact đã đăng ký. Fingerprint kết quả hoàn tất trước/sau cùng `671cfc922dec32cf52d57e704735a18af8149120521e08050ac9f26f19438426`. Không reset, seed hoặc sửa dữ liệu nghiệp vụ. HDD còn khoảng 261 GiB, SSD còn 60 GiB.

Smoke qua API public lúc khoảng 03:22 ngày 09/12/2026 đạt 15 kiểm tra: health 200; anonymous notifications 401; đăng nhập và đọc notifications đủ Supervisor/PM/Operator/Crew/Reporter; đọc chi tiết thông báo hiện có; Reporter upload trả 403 `access_forbidden`; time-anchor âm trả 400 `validation_error`, giá trị 0 qua validation rồi 404 vì device fixture không tồn tại. WebSession tải PDF cũ 200 đúng checksum và video preview Range 206. Không tạo dữ liệu nghiệp vụ để smoke. Quan sát health mỗi 5 giây ghi nhận gián đoạn khoảng 687 giây (11 phút 27 giây), phần lớn trong backup HDD. Bằng chứng local: `release-facts.json`, `runtime-before.json`, `runtime-after.json`, `runtime-server-verify.txt`, `health-events.json` trong scratch của gói.

**Giới hạn:** reason boundary, Field Discovery số đo/thời gian ảnh và parser principal sai được kiểm bằng test local/CI; chưa thực hiện lại các thao tác ghi nghiệp vụ đó trên DB server. Storage spy/fixture chỉ chứng minh guard/contract; lượt này không kiểm PUT S3, APK hoặc UI FE trực tiếp. [Bàn giao API cho FE/Mobile](../../deploy/fe-handoff/BE-VALIDATION-VALI-20261209.md).
