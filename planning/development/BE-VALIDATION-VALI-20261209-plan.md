# BE validation audit — Implementation Plan

> Thực hiện tuần tự theo Superpowers, có kiểm spec và chất lượng sau mỗi task. Không dừng hỏi lại các bước đã được owner giao.

Goal: sửa các điểm vali đã xác minh, giữ API và luồng hiện có, cung cấp bằng chứng local trước bàn giao.

Architecture: guard ở seam hiện có; reuse parser role và quy tắc đo đạc, không thêm route/schema/dependency.

Tech stack: .NET 8, xUnit, EF Core SQL Server, Testcontainers; SDK local 10.0.401.

Spec: [BE-VALIDATION-VALI-20261209](BE-VALIDATION-VALI-20261209.md).

## Global Constraints

- Base `a4cc742265e2dee10f49fee3ddf154b123e512e3` trùng origin/develop lúc fetch. Giữ file audit FE chưa commit.
- Chỉ BE, test và docs; không sửa FE/Mobile, migration, shared DI hay auth middleware chung.
- Test local không ghi DB chung. SQL fixture tự tạo/xóa database riêng. Chỉ một lượt test SQL nặng tại một thời điểm. Task 5 mới thực hiện vận hành theo yêu cầu bổ sung của owner.
- Không đổi UUID, route, permissions, idempotency, ETag, state transitions hoặc yêu cầu trường tùy chọn.
- Tasks 1–4 hoàn thiện diff local trước. Sau bàn giao, owner yêu cầu kiểm lại và cập nhật server; task 5 thực hiện phát hành theo SHA cố định. Owner đã chốt chặn time-anchor số âm ngay đầu vào.

### Task 1: Reason, upload role và Notifications input guards

Files:
- Modify `RoadGuardSystem.Repositories/Implementations/Inspections/FieldInspectionWorkflowRepository.Business.cs`.
- Modify `RoadGuardSystem.Services/Implementations/Files/UploadService.cs`.
- Modify `RoadGuardSystem.API/Controllers/NotificationsController.cs`.
- Modify `tests/RoadGuardSystem.UnitTests/Files/Anh01UploadAdmissionTests.cs`.
- Create `tests/RoadGuardSystem.ApiTests/Inspections/H3FieldInspectionWorkflowHttpTests.Validation.cs` (partial class, tái sử dụng Seed/Login/Post).
- Create `tests/RoadGuardSystem.ApiTests/Notifications/NotificationActorValidationTests.cs`.
- Create `tests/RoadGuardSystem.ApiTests/Files/UploadRoleValidationHttpTests.cs`.

Checklist:
- [x] Viết regression: accept reason 1.001 hiện được nhận; Reporter upload hiện InvalidInput; Notifications role sai hiện được đọc hoặc throw khi read. Run focused tests, lưu RED đúng nguyên nhân.
- [x] Reason trim max 1.000, kiểm reject 1.000 success và 1.001/no-state-change; rỗng invalid. Helper chung vẫn dùng cho các action hiện có.
- [x] Tách unsupported role -> Forbidden trước kiểm payload CreateCoreAsync; không mở quyền Reporter. Unit spy khẳng định không ghi/storage call; HTTP bearer -> 403, không ghi upload/files.
- [x] Notifications dùng ProjectRoleClaimParser cho actor/role cả ba action; actor/role sai trả 401 trước service; role hợp lệ/replay/ownership không đổi.
- [x] Run unit admission, các test API mới, `P2NotificationApiTests` regression; xem kết quả và diff.
- [x] Tự review spec + chất lượng, sửa nếu cần; chỉ chuyển task khi test liên quan đã đạt hoặc giới hạn môi trường được ghi rõ.

### Task 2: Field Discovery measurement và photo-time validation

Files:
- Modify `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.Submissions.cs`.
- Create `tests/RoadGuardSystem.ApiTests/Inspections/FieldDiscoveryValidationHttpTests.cs`.

Checklist:
- [x] Đọc admission/transaction/replay, GroundTruthMeasurement.CreateCaptured, FieldInspectionWorkflowRepository.Intake để đối chiếu quy tắc.
- [x] Viết HTTP regression invalid type/Unknown/out-of-range numeric enum, dimension/unit mismatch, negative/overflow/excess decimals, future CapturedAt. Kiểm draft version/state/history/submission/child writes không đổi. Run RED.
- [x] Validate type Enum.IsDefined khác Unknown, Area/AREA/m², các type khác LENGTH/mm,cm,m; unit trim/case như domain. Value <=9999999999999.999999, Round(value,6)==value (không sửa value). Capture time nullable <= clock.GetUtcNow của lần tiếp nhận.
- [x] Không làm mất UNKNOWN measurement, nullable GPS/ảnh, valid submission -> PENDING_PM; không thay grant/ảnh VERIFIED/KEEP_NEW. Có test positive boundaries, replay và wrong actor/project.
- [x] Run new validation, FieldDiscoveryHttpEvidenceTests, FieldDiscoveryHttpAdmissionTests và FieldDiscovery Fast Track integration nếu môi trường cho phép.
- [x] Review spec + atomicity/compatibility trước task tiếp.

### Task 3: Chặn time-anchor số âm

Files: `RoadGuardSystem.Repositories/Implementations/Offline/OfflineWorkflowRepository.TimeAnchors.cs`, `tests/RoadGuardSystem.ApiTests/Offline/OfflineTimeAnchorHttpTests.cs`.

- [x] Owner chốt chặn số âm từ đầu vào qua câu trả lời trong chat.
- [x] RED HTTP negative -> hiện Created; guard create input <0 trả 400 validation_error không ghi AuditLog/receipt; 0/positive/null giữ contract. Replay request hợp lệ vẫn theo contract hiện có; không xóa/sửa hoặc chặn GET anchor cũ chỉ vì số âm.
- [x] GREEN HTTP negative, valid boundaries, ownership/revocation/replay; evaluator vẫn CONTRADICTORY với dữ liệu âm cũ. Review trước tiếp.

### Task 4: Kiểm tổng hợp và cập nhật Knowledge Space / bàn giao

- [x] Build và run focused tests trên diff cuối; không lặp suite đã đạt nếu không có thay đổi liên quan.
- [x] Hai self-review pass theo spec; ghi các fix, test counts, failed/skipped/not-run, giới hạn external/server.
- [x] Tạo `deploy/fe-handoff/BE-VALIDATION-VALI-20261209.md`: API, field limits, error statuses, ví dụ và FE impact; chỉ là bàn giao FE tự sửa.
- [x] Link spec/handoff từ `docs/RoadGuard-Backend-Official/README.md`; một entry CHANGELOG trỏ bằng chứng. Audit FE link kết quả mới, tránh chép log.
- [x] `git diff --check`, inspect `git status`, verify không có FE/schema/server edits. Bàn giao local result cho owner.

Kết quả tại mốc bàn giao local: 1.469 unit, 40 API mục tiêu và 2 SQL integration đạt; ba review theo task và review tổng hợp đã duyệt. Giới hạn môi trường và bằng chứng chi tiết nằm trong spec. Phát hành được theo dõi ở task 5.

### Task 5: Tái kiểm local, phát hành và xác minh Ubuntu

- [x] Fetch origin/develop/deploy, xác nhận base không trôi; kiểm lại 1.469 unit, 40 API và 2 integration SQL trên diff phát hành.
- [x] Đăng ký ba class mới và 22 test identity vào các lane CI hiện có; discovery và các gate fixtures đạt. Tự review delta 25 dòng, giữ nguyên assignment cũ.
- [x] Đọc SERVER-RULES, preflight đúng host/release, khóa bảo trì, RAM, HDD và checksum updater; không đổi hạ tầng/schema/seed.
- [x] CI đầu phát hiện source evidence cũ; tái hiện RED, chỉ đồng bộ 16 dòng evidence/line trong Swagger source expectations. Self-review không đổi route/owner/gate; kiểm lại 42/42 Swagger contract test đạt.
- [x] Commit bản vá, push nhánh làm việc và develop; CI xanh 23/23 trên `b8bb9d31`. Fast-forward deploy đúng SHA; CI deploy cũng đạt 23/23.
- [x] Dùng update-reviewed với expected `3c919858` và target SHA cố định `b8bb9d31`. Build trước downtime, backup HDD `/srv/roadguard/backups/20261208T200959Z` có SQL VERIFYONLY/SHA-256; activation exit 0, không cần rollback. Chỉ một job bảo trì nặng.
- [x] Kiểm public health, release/container/image/receipt, 15 runtime smoke checks và fingerprint dữ liệu trước/sau. Ghi giới hạn trong spec/handoff; downtime quan sát khoảng 687 giây. Cập nhật Knowledge Space và bàn giao.

Kết quả runtime và các link CI nằm ở [spec](BE-VALIDATION-VALI-20261209.md#phát-hành-và-xác-minh-ubuntu). Commit bàn giao sau phát hành chỉ cập nhật tài liệu; SHA ứng dụng đang chạy là `b8bb9d3117084d92e231eafab9ddf8ec35128c97`.
