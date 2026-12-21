# Defect Group + Measurement Batch — BE local completion

**Status: CURRENT_VERIFIED — implementation and focused local BE gates complete.**
**Develop delivery authorised after final diff review; feature defaults OFF; no deploy/Ubuntu update.** Web/Android end-to-end, live storage and new GitHub CI are **NOT VERIFIED** by this task.

## CI repair for develop run #708

CURRENT_VERIFIED: [run #708, attempt 1](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/50623192710) ran on `develop` at `420e9026767ded0703f9db433860f5f411a0e134`. The 20 original TRX files report 40 failures. SQL lane 4 also failed the Development Seeder CLI step. The two aggregate failures followed the lane failures.

- Map API DTOs in Services to repository persistence facts. Keep the HTTP DTOs, serialized idempotency inputs and receipts, and FIELD admission inputs intact.
- Sync the Sandbox and Development seed catalogs with the isolated SQL schema (225 application tables and 34 migrations). The five operational group and batch tables are assessed and intentionally left empty in generic seed. Sync the affected migration inventory assertions and add the 12 current controller routes to the route ledger.
- Put the group HTTP tests in a dedicated SQL collection. Group rows retained by the new downgrade guard no longer appear in the fixture that verifies legacy FIELD point downgrade guards.
- No migration, OpenAPI operation, test identity, CI job, or gate changed. All 1,996 API and 931 SQL identities from the original TRXs match the current lane manifests. That comparison verifies identity coverage only.

CURRENT_VERIFIED locally: API/SQL builds and discovery passed. The TRX result gate verified 1,544 Unit, 42 focused API and 27 focused SQL cases with zero failures or skips. Matching test names against the original TRX confirms all 40 prior failures passed, including the 10 FIELD point cases and both seeder hooks. The CLI ran twice on isolated SQL with stable project ID and 226 assessments including EF history. Schema inventory regeneration changed only the four affected source hash entries. Two self-reviews covered DTO mapping and receipt compatibility, then fixture isolation, measured catalog deltas and preserved assertions. External review and new GitHub CI are unverified.

## Baseline, scope and preservation

- Baseline/HEAD: `4db6bad996e67854f971a5c4031c571eb88988ea`. Branch `codex/defect-group-batch`; worktree `D:/RG-defect-group-batch`. Owner subsequently authorised commit and normal push to develop only; no deploy/Ubuntu change.
- The earlier task worktree was incorrectly based on `7be7ffcd`; eight task files and its binary Git patch were backed up at `D:/RG-defect-group-batch-resume-backup-20261221` before fast-forwarding only this task worktree to the plan baseline. Its obsolete unapplied task migration is retained in that backup, not used for completion evidence.
- Main `D:/DO_AN/RoadGuardSystem` remains `huy-review@7be7ffcd`, with its original 35 dirty/untracked paths. The `RoadGuardSystem-develop-355` worktree remains at 4db6 with its four original untracked documents. No stash/reset/clean of these worktrees occurred. Android fixtures were not modified.
- One writer in this task owns the new group/batch vertical slice, its additive DI, preview seam, new migration/snapshot, contract examples and focused tests. No old applied migration, business source outside this seam, deployment branch, server config or user data was modified.
- Owner authorization: implement the audited BE plan on isolated SQL, decide routine in-scope details, preserve WIP, finish checks/handoff, **develop commit/push now authorised after final review; no deploy/Ubuntu update**.

## Decisions and final implementation

| Stage | Result | Source |
|---|---|---|
| M0 contract | Closed locally: atomic dispatch, current project authority, strong group ETags, durable receipt, scoped Guid pagination, feature default false | `DefectGroupDtos.cs`, `DefectGroupOperationFilter.cs`, handoff |
| M1 schema | Five additive tables; active-member uniqueness, unique batch/Defect and task binding; Restrict FKs; immutable batch/item/history; guarded downgrade | Migration `20261220112707_DefectGroupMeasurementBatch`, configuration/snapshot, real SQL inventory |
| M2 groups | Create/list/detail/add/soft-remove/close/history | `DefectGroupsController` → `IDefectGroupService` → `IDefectGroupRepository` |
| M3 batches | Read-only preview; atomic multi-point FIELD creation; supplementary parent; current Crew read scope; persisted progress; replay and concurrency | `DefectGroupRepository` / `.Reads`, FIELD preview seam |
| M4 links | Read-only references to actual repair package/item/NORMAL dispatch and current Case/Report/publication sources | `GroupViewAsync`, existing repair/Case APIs remain authoritative |
| M5 local gates | Build/analyzer, SQL script/round-trip/model/schema, HTTP regression, source evidence, OpenAPI parity, manifests, format/diff and two self-reviews complete | Commands/TRX below |

Policy decisions:

- Group is an organisational label within one project, **not** source admission, repair authority, Reporter publication or FastTrack permission. A Defect can be referenced by another group; a batch must still reject an already open conflicting FIELD task.
- Group states ACTIVE/CLOSED. Group changes touch group RowVersion; batch creation also touches it. Soft member removal preserves old batch/task references. Close is explicit and requires all linked tasks Completed/Cancelled; no implicit Defect/Case closure. No reopening/archive/draft workflow is invented.
- Each batch snapshot is immutable and creates one existing FIELD task per distinct point. E is added to the group after its existing source workflow, then assigned in a new batch whose parent belongs to the same project/group. M01/M02 denominators remain separate.
- No generic 100 m measurement grouping restriction is added. Existing NORMAL grouping constraints are untouched and must be evaluated by the NORMAL APIs.
- Preview and create share `PrepareCreateAsync` through the same source/geometry/version/assignee validator. REPORTER, SURVEY and existing FIELD_OBSERVATION handling remain intact. Direct FIELD create keeps its original business guards.
- PM commands; PM/SUP group/history reads; Crew batch list/detail only for **current active task assignments**, with filtered items and VISIBLE_TASKS denominator. Original batch Crew ID is historical metadata, not ongoing authority.
- Current actor/project/membership authority is locked/rechecked for writes and replay. Fingerprint includes project/group/resource/action/body/precondition. A concurrent identical request rereads the durable receipt after authority locks, before evaluating a now-stale ETag.
- Dispatch rechecks every point and rolls back all batch/task/outbox/receipt effects on rejection. Per-point problems expose `details.defectId`. Preview performs no Save/Emit. Existing unrelated FIELD tasks are never cancelled or deleted by this slice.
- Progress derives from FIELD tasks/submissions/reviews, separating submitted, PM reviewed, rework, completed and cancelled. Completed FIELD measurement does not mean repaired Defect or closed Case. No duplicated persisted item-state machine.
- `Features:DefectGroupsEnabled` defaults false. No environment on Ubuntu has been enabled. Signed bytes, replay/receipt protocol, offline source/time/evidence/TEST_ONLY guards and ordinary FIELD evidence rules are unchanged.

## Wire and handoff

- [Web/Mobile contract and examples](../../deploy/fe-handoff/DEFECT-GROUP-MEASUREMENT-BATCH.md)
- [Postman feature collection](../../deploy/fe-handoff/DEFECT-GROUP-MEASUREMENT-BATCH.postman_collection.json)
- [HTTP examples](../../deploy/fe-handoff/DEFECT-GROUP-MEASUREMENT-BATCH.http)
- [Pinned OpenAPI](../../deploy/fe-handoff/openapi.json): exactly **12 additive operations**, all existing pinned operations preserved byte-equivalent as JSON values. Feature operations and request/response schemas are checked against a runtime host with test-only Probe controllers excluded. No claim of whole legacy-snapshot/runtime parity is made.
- Request DTOs reject unknown fields, validate required values through MVC/domain guards and publish bounded arrays/type codes. `JsonUnmappedMemberHandling.Disallow` rejects unknown properties; it does not by itself reject missing values.
- Full actor/body/header/error/retry/progress contracts and a message drafted for the group (not sent) are in the handoff.

## Executed checks and reproducible commands

Completion artifacts: `artifacts/defect-group-batch/completion/`. Original TRX files are not edited or fabricated.

| Latest distinct execution | Passed / Failed / Skipped | Evidence |
|---|---|---|
| API regression: 44 ManualSwagger + 11 H3 FIELD + 20 FIELD discovery + 8 group/batch cases | **83 / 0 / 0** | `api-final.trx` |
| New advertised anonymous/invalid-Bearer boundaries | **12 / 0 / 0** | `boundary-final.trx` |
| Runtime routing/binding inventory + authentication OpenAPI persistence-boundary gate | **2 / 0 / 0** | `runtime-inventory-final.trx` |
| Existing Crew photo/source positive regression: KEEP_NEW / LINK_EXISTING / REQUEST_SUPPLEMENT | **3 / 0 / 0** | `crew-source-regression.trx` |
| Actual migrated SQL/model/snapshot/index/trigger inventory | **1 / 0 / 0** | `schema-final.trx` |
| Clean runtime Swagger / pinned feature parity, rerun after export cleanup | **1 / 0 / 0**, already included by identity above | `../contract-parity/contract-parity.trx` |

**101 unique executed identities** across the completion TRX set. The contract rerun is a replacement check, not a 102nd test. Earlier failed/superseded runs are diagnostic history, not additional PASS counts.

Group cases verify:

1. Cookie/CSRF and missing headers; group create/replay/changed-body conflict; concurrent same-key creates; current PM receipt access after revocation; assigned vs unrelated Crew.
2. Four independent FIELD task IDs; preview has no writes; one E supplementary batch; original M01 membership retained after removing a label member; current Crew reassignment; real incomplete submission + PM SUPPLEMENT; submitted/reviewed/rework counts remain distinct from complete/cancelled; history pagination and immutable item deletion guard.
3. Injected failure **after the real FIELD SaveChanges**: no batch/task/outbox/dispatch history/receipt remains, group ETag unchanged; retry same key succeeds with four tasks.
4. Conflict created through direct FIELD API after preview: atomic dispatch reports the exact point and leaves only the pre-existing task.
5. Concurrent same-key dispatch: exactly one 201 and one 200 replay, same batch, four tasks.
6. Wrong-project references, wrong PM, Crew group reads, SUP writes, and feature-disabled behavior.
7. A fresh isolated DB runs the generated linear upgrade SQL, empty downgrade and upgrade again; HasPendingModelChanges is false. A retained group makes downgrade fail **53291** without dropping data. SQL inventory observes migration **34**, latest `20261220112707_DefectGroupMeasurementBatch`.
8. Runtime feature operation/security/schema/header/error contract and pinned feature parity.

Commands:

```powershell
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --no-restore --filter 'FullyQualifiedName~DefectGroupHttpTests|FullyQualifiedName~H3FieldInspectionWorkflowHttpTests|FullyQualifiedName~ManualSwaggerContractTests|FullyQualifiedName~FieldDiscoveryHttpAdmissionTests|FullyQualifiedName~FieldDiscoveryValidationHttpTests'
dotnet test tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj --no-restore --filter FullyQualifiedName~Rf06aSchemaInventoryTests.MigratedSchema_MatchesModelAndSnapshot_AndWritesInventory
dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --no-build --filter 'FullyQualifiedName~Milestone2AnonymousBoundaryHttpTests&(DisplayName~defect-groups|DisplayName~measurement-batches)'
pwsh -NoProfile -File tests/CI/Verify-TestResults.ps1 -ResultsPath artifacts/defect-group-batch/completion
pwsh -NoProfile -File tests/CI/Verify-LaneDiscovery.ps1 -ManifestPath tests/CI/api-lanes.json -AssemblyPath tests/RoadGuardSystem.ApiTests/bin/Debug/net8.0/RoadGuardSystem.ApiTests.dll
pwsh -NoProfile -File tests/CI/Verify-SqlLaneDiscovery.ps1
git diff --check
```

Build/analyzers passed for affected API/dependency/test projects (existing advisory warnings remain; no analyzer gate disabled). Focused whitespace formatting passed. Postman JSON has 12 operations and empty configuration variables. Handoff contains no signed URL/private key. Linear migration scripts are at `artifacts/defect-group-batch/migration/`; they are not generic idempotent deployment/reset scripts.

Discovery reconciliation used actual `dotnet test --no-build --list-tests` output for all display names, including custom Fact names and exact xUnit theory formatting:

- API **1,996** names; SQL **931** CI names (the separately declared REAL AI opt-in class stays outside SQL lanes).
- **0 missing / 0 excess / 0 duplicate** in both full manifests.
- **20 added expectedNames relative to 4db6**, copied from original executed TRX: eight group test names and twelve anonymous-boundary theory names in each owning lane. The initial group Fact was already present in incoming WIP; reconciliation added the other 19. Baseline order of unrelated entries is preserved. No existing identity removed, filter/gate weakened or SQL manifest changed unnecessarily.
- Class/method lane discovery passed: API 268 classes; SQL 128 classes and 54 split methods.
- This is **local discovery/identity reconciliation**, not nine-lane CI execution or a new GitHub CI PASS.

## Two self-review passes

**Pass 1 — acceptance/security/transaction:** checked all commands against role/project/source/evidence/version rules, current-assignment reads, preview side effects, receipt replay and concurrency, caller-owned transaction, outbox rollback, parent membership and progress. Fixed the missing per-point error detail and receipt-vs-stale-ETag race; HTTP/SQL tests above pass. Kept ordinary FIELD handover requirements; corrected the cancellation test instead of bypassing them.

**Pass 2 — integration/history/diff:** checked shared DI/interface seam, unchanged FIELD admission, immutable schema and safe downgrade, wire compatibility, source evidence, manifests, docs/examples, original WIP and no server operations. Restored 14 pre-existing owned-FK Restrict annotations lost by EF scaffolding; SQL round-trip and inventory now pass. Updated exactly seven whole-file source evidence references while retaining all 2,538 distinct excerpts. Preserved old OpenAPI operations, removed test-host Probe export contamination, and rechecked all twelve new operations against runtime. Format and diff checks pass. External review: **NOT REQUESTED**, these are self-reviews, not peer review.

## Integration acceptance boundaries

The U01–U13 examples in the FE proposal mix backend behavior with Android/Web screens, storage and complete repair/publication journeys. This task completes the new BE group/batch capabilities and focused guards; it does **not** label those cross-application scenarios fully accepted.

- U01–U03/U12/U13: new BE multi-task, retry/concurrency/conflict, scope and legacy standalone FIELD regressions verified; Android rendering/network-loss transport still external.
- U04/U10: group reads persisted FIELD progress; actual incomplete submission/PM rework and sibling independence verified. Existing H3 completion flow is regression-tested. A full four-Crew-submission / three-complete-one-rework UI demonstration is not claimed.
- U05/U06: existing source admission/decision/replay rules remain authoritative; a supplementary batch with E is verified. Crew source positive regression also verifies private evidence and retained parent task for KEEP_NEW/LINK_EXISTING/REQUEST_SUPPLEMENT (3 cases). No new offline discovery protocol was invented. Full physical Android offline capture → sync → new E → lô is external acceptance.
- U07–U09/U11: existing NORMAL/FastTrack/Case APIs keep their current gates and ownership; group adds references, never a second writer or publication command. No new whole-repair/publication/UI end-to-end acceptance is claimed from measurement tests.
- No MinIO upload changes or real device/Web acceptance were required to prove this additive orchestration. Existing evidence regression fixtures may use their established storage stubs; that is MOCK_VERIFIED storage only, not a real MinIO upload. No production VERIFIED state was fabricated. No fake TRX, role bypass, security relaxation, timeout increase or skip increase was used.
- New CI, production migration/rollout and feature activation remain outside the explicitly authorised local task. The task is ready for review/integration; it is not a production release receipt.

**Verified at:** 2026-12-20T19:06:49+07:00. Source hashes and dirty delta are recorded in `artifacts/defect-group-batch/completion/source-fingerprint.json`. The implementation commit is identified by Git history; local gates precede that commit. New CI must be read for its exact SHA before claiming success. Deploy/Ubuntu remain unchanged.

## Develop delivery review

Fetch before commit confirmed `origin/develop` and `origin/deploy` at the tested baseline 4db6bad9; no upstream integration was required at that point. Final source fingerprints and SQL inventory input hashes match the executed evidence. Stage only this task's code/schema/tests/contract/handoff. Keep unrelated worktrees/WIP untouched. The repo workflows run CI/rehearsal, with no server updater/SSH rollout on develop push found; external automation is not verified. Owner permits normal develop push only, not deployment or a deploy-branch update. No new CI PASS is asserted.

<details>
<summary>Historical proposed plan and intermediate checkpoints — superseded by the completion record above</summary>

# Active implementation checkpoint — group/batch

This checkpoint supersedes proposed choices and stale source assertions below; the original plan is retained as history.

- Baseline CURRENT_VERIFIED: `4db6bad996e67854f971a5c4031c571eb88988ea`, task worktree `D:/RG-defect-group-batch`, branch `codex/defect-group-batch`. The task originally started on `7be7ffcd`; all eight task files and tracked patch were copied to `D:/RG-defect-group-batch-resume-backup-20261221` before fast-forwarding only the task branch. Main checkout WIP was untouched.
- Scope TARGET_CONFIRMED: owner asked to finish the audited plan on isolated SQL, without updating Ubuntu. No push/server operation is included.
- Single writer: this task owns group DTO/domain/repository/service/controller/tests, its new migration/snapshot, additive DI and FIELD preview seam. Other worktrees are preserved.
- Atomic dispatch: one receipt + transaction owns immutable batch/items and existing FIELD create core; no HTTP loopback or nested receipt. Any rejection aborts all task/outbox effects. Preview shares FIELD preparation validators without Save/Emit.
- Group is an organisational label, not source authority. Same-project defects + exact current version are required to add members. FIELD admission still independently checks OPEN/source/route/geometry/assignee at dispatch, including existing FIELD_OBSERVATION support. No generic 100 m measurement restriction is introduced.
- PM commands; PM/SUP group reads; Crew only current-assigned batch items. Current actor/project scope is checked under receipt authority locks, including replay. Reassignment uses current FIELD assignments, not original batch assignee.
- Group ACTIVE/CLOSED only. Member removal is soft, leaves existing batch snapshots/tasks intact. Group closes only after all linked tasks Completed/Cancelled. Supplementary batches require a parent in the same project/group and never mutate it.
- Progress derives from actual FIELD tasks/submissions/reviews. Submitted, PM reviewed, completed, rework and cancelled remain separate. Crew denominator is VISIBLE_TASKS; PM/SUP denominator is ENTIRE_BATCH.
- Feature toggle `Features:DefectGroupsEnabled`, default false. Tests explicitly enable it. Existing FIELD/offline/repair routes remain authoritative. No feature activation on a server has occurred.
- JSON unknown fields are rejected by DTO attributes; missing fields require explicit validation (the historical claim below about JsonUnmappedMemberHandling rejecting missing fields is incorrect).
- Read pagination: afterId + limit 1..100, SQL Guid order, nextCursor is the last returned ID when another row exists.
- Mutation: Idempotency-Key (1..150 printable ASCII); If-Match strong group ETag for add/remove/close/preview/dispatch. Create has no If-Match; preview requires no idempotency receipt. Fingerprint covers project/group/resource/action/body/precondition. 201 new, 200 replay, 409 key conflict, 412 stale group/defect version, 428 absent precondition, scoped 403/404. FIELD errors are preserved.
- Group routes: POST/GET `/projects/{projectId}/defect-groups`; GET detail/history; POST members, members/{defectId}/remove, close, measurement-batches/preview, measurement-batches. Batch routes: GET `/projects/{projectId}/measurement-batches` (optional groupId), GET `{batchId}`, GET `{batchId}/history`.
- DTO authority: `RoadGuardSystem.DTOs/Inspections/DefectGroupDtos.cs`. Each batch point carries the complete FIELD source/geometry pins; common assignee/dueAt are mapped into existing FieldTaskCreateInput. No inferred source or client-supplied verified state.
- Migration `20261220112707_DefectGroupMeasurementBatch` is additive on 4db6, replacing only an obsolete uncommitted task migration made on 7be7. Its old SQL DB is historical smoke only. New tables have restricted FKs, active-member uniqueness, unique batch/defect and unique task binding, rowversions, immutable batch/item/history triggers. Downgrade refuses retained groups. This is not production migration acceptance.
- Verification in progress: first HTTP execution failed in test-host configuration (NullReference before endpoints); fixed test-only dependency configuration. Do not count that as a business failure or PASS. Current TRX/logs under `artifacts/defect-group-batch`; completion, concurrency, four-point/parent/progress, schema inventory, OpenAPI and final self-review remain gates until executed and recorded.

---

## Executed verification at this checkpoint

CURRENT_VERIFIED, latest distinct executions only:

- API and test project build succeeded (existing analyzer warnings remain).
- `DefectGroupHttpTests.GroupAndBatchUseRealFieldAdmissionAndDurableReplay`: 1 passed / 0 failed / 0 skipped in `defect-group-http-concurrency.trx`. Covers real Web cookie/CSRF, isolated migrated SQL, missing key, create/replay/conflict, two simultaneous creates with same key returning one identity, no-write preview, rejected mixed valid/invalid batch retaining no task/batch, successful single-point dispatch + replay, stale group ETag, assigned/unassigned Crew reads, revoked PM receipt access. Earlier executions are superseded, not extra test counts.
- `Rf06aSchemaInventoryTests.MigratedSchema_MatchesModelAndSnapshot_AndWritesInventory`: 1 passed / 0 failed / 0 skipped in `group-schema-inventory.trx`. Real isolated SQL schema/model/snapshot/index/trigger reconciliation. It generated `docs/backend/data/current-schema.inventory.json` from actual schema.
- API lane class discovery: passed, 268 classes, 0 split methods. New test assigned beside H3 FIELD class; no existing expectedNames removed.
- `git diff --check`: passed. Focused whitespace format executed for controller/repository/config/preview.
- No production/Android fixture writes, push, or Ubuntu action.

Still open (do not call full plan DONE): four-point + supplementary batch HTTP journeys, injected mid-dispatch failure/rollback after a saved task, parent/member changes/progress/reassignment/project-boundary matrix, migration downgrade/upgrade rehearsal, complete wire/OpenAPI/source evidence reconciliation, repair/Case read links, full manifest identity reconciliation, focused FIELD regression, final two self-review passes and handoff. The currently tested malformed batch is rejected in validation BEFORE task writes; it is not proof of mid-write rollback.

## Historical proposed plan (not current completion evidence)

# RoadGuard BE plan — Defect Group và Measurement Batch

**Trạng thái:** PROPOSED — kế hoạch tích hợp; chưa sửa code, chưa tạo migration và chưa cập nhật server.  
**Baseline:** BE 4db6bad996e67854f971a5c4031c571eb88988ea.  
**Consumer:** FE Web PM/Supervisor và Mobile Crew.  
**Nguồn:** ROADGUARD-BAN-GIAO-GOM-LOI-BE-MOBILE.md, source/controller/OpenAPI tại baseline.

## 1. Mục tiêu

Bổ sung lớp DefectGroup và MeasurementBatch để PM gom nhiều Defect và giao một lô đo gồm nhiều task FIELD. Mỗi điểm vẫn là một hồ sơ độc lập, dùng lại workflow hiện có: tạo task, Crew thực hiện, upload/evidence, PM review, NORMAL, Fast Track và hậu kiểm.

Không biến một task FIELD thành task nhiều Defect; không đưa quyền nghiệp vụ sang FE; không tự xác minh GPS/thời gian; không bypass Fast Track; không rewrite lịch sử.

Nhãn bằng chứng: CURRENT_VERIFIED (đã thấy trong source/OpenAPI), TARGET_CONFIRMED (owner đã chốt), PROPOSED (cần chốt trước wire contract), UNKNOWN (chưa đủ bằng chứng).

## 2. Phạm vi

### Làm

- Nhóm Defect theo một project, thành viên và history.
- Preview điều kiện giao đo theo từng điểm.
- Lô đo gồm nhiều dòng điểm; mỗi dòng tạo hoặc liên kết đúng một task FIELD.
- Đọc lô theo PM/SUP/Crew được phân công.
- Tiến độ derive từ task/submission/review thật.
- Liên kết tới Repair Package, Repair Item, dispatch group, Fast Track và Reporter publication khi hồ sơ gốc đã tồn tại.

### Không làm

- Không đổi wire hoặc state của task FIELD, Repair Package, Fast Track, Reporter.
- Không tạo B6/Drone route mới.
- Không đổi chính sách GPS, offline, signed protocol, thời gian hoặc quyền nghiệm thu.
- Không tự động gom theo khoảng cách ở slice đầu.
- Không apply migration, ghi dữ liệu production hay cập nhật Ubuntu trong gói này.

## 3. API và workflow hiện có cần tái sử dụng

| Năng lực | Bằng chứng | Cách dùng |
|---|---|---|
| Defect read/list | GET /api/v1/projects/{projectId}/defects, GET .../defects/{defectId} | Kiểm project/status/version trước khi thêm group. |
| Defect assessment/verification | .../assessments, .../verification-decisions | Không copy decision; chỉ nhận Defect đủ điều kiện. |
| Tạo FIELD | POST /api/v1/projects/{projectId}/field-inspection-tasks | Tạo từng task qua service/repository hiện có. |
| FIELD read/actions | list/detail/history/geometry/accept/assign/start/submissions/reviews/evidence | Giữ ETag, idempotency, source/evidence và role guard. |
| Repair/NORMAL | /projects/{projectId}/repair-packages và items/dispatch | Group chỉ giữ reference/deep-link. |
| Fast Track | eligibility, start, submission, review, final confirmation | Group chỉ đọc status; item/task vẫn là authority. |
| Reporter publication | /cases/{caseId}/publications | Group không tự publish hoặc mở rộng evidence. |

CURRENT_VERIFIED: FE Web hiện tạo một task FIELD cho một Defect tại src/api/services/fieldCreateCommands.ts. Batch mới cần orchestration BE; không gửi nhiều Defect vào một task.

## 4. Mô hình dữ liệu đề xuất

Các tên dưới đây là PROPOSED; writer DbContext/migration chốt theo convention.

### DefectGroup

- Id, ProjectId, DisplayName, Status, CreatedBy, CreatedAt, ClosedAt?, RowVersion.
- Status: DRAFT | ACTIVE | CLOSED | ARCHIVED.
- Chỉ một project.
- Group CLOSED không sửa thành viên; round mới dùng batch bổ sung theo policy.

### DefectGroupMember

- Id, GroupId, DefectId, DefectVersionAtAdd, AddedBy, AddedAt, RemovedAt?, RemovalReason?.
- Unique active (GroupId, DefectId).
- Giữ history; không xóa vật lý member đã tham gia lô.
- FK/project được kiểm tra cùng transaction.

### MeasurementBatch

- Id, ProjectId, GroupId, ParentBatchId?, AssignedCrewId, DueAt, Instructions, Status, CreatedBy, CreatedAt, RowVersion.
- Status: DRAFT | PREVIEWED | DISPATCHED | PARTIAL | COMPLETED | CANCELLED.
- Lô bổ sung dùng ParentBatchId; không sửa snapshot lô gốc.

### MeasurementBatchItem

- Id, BatchId, DefectId, DefectVersionAtDispatch, FieldTaskId?, RequiredMeasurementType, MeasurementScope, Instructions, Status, ReasonCode?, RowVersion.
- Unique (BatchId, DefectId).
- Status: PENDING | BLOCKED | TASK_CREATED | SUBMITTED | PM_REVIEWED | REWORK_REQUIRED | COMPLETED | CANCELLED.
- FieldTaskId immutable sau khi liên kết.

### History và receipt

- History append-only cho create/add/remove/preview/dispatch/link/close.
- Mutation có Idempotency-Key, fingerprint và durable receipt.
- Receipt phải có group/batch, từng defect, fieldTask, status/reason; không báo toàn bộ thành công khi chỉ một phần thành công.

Migration additive, có FK/index/filtered unique index; không backfill group giả cho task cũ.

## 5. Contract mới đề xuất

Các route dưới đây là PROPOSED, chưa được FE gọi trước khi xuất hiện trong OpenAPI active.

### Group

| Method/path | Actor | Ý nghĩa |
|---|---|---|
| POST /api/v1/projects/{projectId}/defect-groups | PM | Tạo group và danh sách Defect ban đầu. |
| GET /api/v1/projects/{projectId}/defect-groups | PM/SUP | Danh sách cursor/filter. |
| GET /api/v1/projects/{projectId}/defect-groups/{groupId} | PM/SUP | Chi tiết, members, progress, links. |
| POST /api/v1/projects/{projectId}/defect-groups/{groupId}/members | PM | Add member(s), kiểm version. |
| POST /api/v1/projects/{projectId}/defect-groups/{groupId}/members/{defectId}/remove | PM | Remove member, ghi history. |
| GET /api/v1/projects/{projectId}/defect-groups/{groupId}/history | PM/SUP | History phân trang. |

Mutation dùng Idempotency-Key; resource mutation dùng If-Match; response có ETag mới và correlationId. Không dùng PATCH tùy ý nếu command convention hiện tại yêu cầu POST.

### Preview và batch

| Method/path | Actor | Ý nghĩa |
|---|---|---|
| POST /api/v1/projects/{projectId}/defect-groups/{groupId}/measurement-batches/preview | PM | Chỉ kiểm tra; không tạo task/notification. |
| POST /api/v1/projects/{projectId}/defect-groups/{groupId}/measurement-batches | PM | Tạo lô và các task FIELD. |
| GET /api/v1/projects/{projectId}/measurement-batches | PM/SUP/Crew được phân công | Danh sách theo actor/cursor. |
| GET /api/v1/projects/{projectId}/measurement-batches/{batchId} | PM/SUP/Crew được phân công | Chi tiết item/task/status/progress. |
| GET /api/v1/projects/{projectId}/measurement-batches/{batchId}/history | PM/SUP | Audit lô. |

Request lô tối thiểu:

    {
      "assignedToUserId": "<crew-id>",
      "dueAt": "<RFC3339>",
      "instructions": "<optional>",
      "sourceBatchId": "<optional-parent-batch-id>",
      "items": [
        {
          "defectId": "<id>",
          "defectVersion": "<opaque-version>",
          "requiredMeasurementType": 1,
          "measurementScope": "<contract-defined>",
          "instructions": "<optional>",
          "routeVersionId": "<server-checked>",
          "segmentSetId": "<optional-published-set>"
        }
      ]
    }

FE không gửi verified, authority, trạng thái hoặc project scope thay cho server facts.

### Status/error

- Preview: 200 với eligible/blocked items, reasonCodes và input versions; không có task ID.
- Create: 201 mới, 200 replay cùng key/body, 409 conflict, 412 stale ETag, 428 thiếu precondition, 403/404 theo scope.
- 202 chỉ dùng nếu có durable command status/readback rõ; không hiển thị “đã giao” chỉ từ 202.
- Error dùng application/problem+json, code ổn định, correlationId và reason từng item.

## 6. Orchestration

### Create group

1. Resolve actor/role/project.
2. Load Defect/current version dưới transaction.
3. Kiểm status, source/verification và project.
4. Insert group/member/history atomic.
5. Trả ETag và readback.

### Preview batch

1. Load group members và versions.
2. Reuse validator của FieldInspection workflow; không HTTP loopback.
3. Kiểm Crew active membership, geometry/segment publication, measurement type, dueAt và conflict.
4. Trả kết quả từng điểm; không tạo task/notification.

### Dispatch batch

1. Sắp xếp items deterministic.
2. Recheck mọi điều kiện sau preview.
3. Gọi application service tạo FIELD task hiện có trong cùng transaction nếu cùng DbContext.
4. Ghi item.FieldTaskId, receipt, history và outbox notification.
5. Nếu không thể transaction chung, dùng durable batch command với state từng item; không trả atomic success giả.
6. Chỉ phát notification sau commit.

### Liên kết workflow

- Group giữ reference tới Repair Package/Item/dispatch group, không copy business state.
- Fast Track vẫn gọi eligibility của item/task gốc.
- NORMAL dùng package/dispatch API hiện có và giữ SUP gate.
- Reporter publication dùng Case/Report API; group không tự publish.
- Defect phát sinh từ Crew phải đi qua source/decision flow trước khi thêm group/batch bổ sung.

## 7. Quyền

| Actor | Quyền |
|---|---|
| PM | Tạo/sửa group, add/remove, preview/dispatch, đọc task/progress trong project. |
| SUP | Đọc group/batch; duyệt NORMAL/closeout theo workflow hiện hành. Không tự mutation group nếu chưa được chốt. |
| Crew | Chỉ đọc batch/task được phân công; mutation qua endpoint FIELD của task. |
| Reporter | Chỉ đọc publication/update của Report mình sở hữu. |

Kiểm actor/project/membership/revocation sau await và trên mọi mutation. Client fields không phải authority.

## 8. Progress và lifecycle

BE derive từ MeasurementBatchItem và task readback:

- assignedCount: snapshot item của lô.
- submittedCount: task có submission hợp lệ.
- pmConfirmedCount: PM review đạt.
- reworkCount: cần bổ sung/làm lại.
- completedCount: workflow tương ứng xác nhận hoàn tất.

Không gộp lô gốc/bổ sung vào mẫu số không ghi phạm vi. Item bị loại giữ history/reason; không giảm mẫu số âm thầm.

## 9. Migration và bảo toàn

- Migration additive; không sửa applied migration cũ.
- Index/FK/filtered unique cho project, active member, batch/group, item/defect, task và history sequence.
- FK Restrict hoặc policy tương ứng để không xóa Defect/task có history.
- Không backfill group/batch cũ khi chưa có owner mapping.
- Không rewrite task/package/report/upload/evidence/offline journal.
- SQL isolated upgrade/rollback rehearsal; feature flag mặc định tắt.
- Production chỉ nhận schema sau CI, SQL và release receipt được duyệt.

## 10. Kiểm thử

### Unit/domain

- Cross-project, duplicate member, stale version.
- State transition group/batch/item.
- Parent batch không sửa lô gốc.
- Progress không tính blocked/rework thành completed.

### API/auth

- PM đúng project pass; PM khác project, SUP/Crew mutation sai quyền, Reporter đọc group đều fail.
- Thiếu Idempotency-Key/If-Match trả 428.
- Replay cùng key/body trả cùng receipt; key khác body conflict.
- Concurrent add/remove và dispatch trùng.

### SQL/integration

- Upgrade baseline và kiểm schema/index/FK/rowversion.
- Dispatch 4 điểm tạo 4 task đúng lineage.
- Atomic mode rollback toàn bộ; durable mode giữ per-item receipt.
- Timeout sau create đọc receipt trước retry, không tạo task thứ hai.
- Batch bổ sung giữ parentBatchId.
- Regression task/package/report hiện có.

### Acceptance

Chạy U01–U13 trong bàn giao FE bằng API thật, ghi riêng HTTP/SQL/receipt/Web/Mobile. Không dùng mock/TRX giả để gọi end-to-end.

## 11. Lộ trình

### M0 — chốt decision/contract

Chốt 100 m, group closure, SUP role, atomic hay durable, member sau dispatch và history/retention. Pin OpenAPI/DTO/error matrix.

### M1 — domain/schema

Entities/configuration/migration/repository/read model; unit + isolated SQL.

### M2 — group slice

Create/list/detail/add/remove/history; auth, ETag, idempotency và readback.

### M3 — batch slice

Preview/dispatch, reuse Field service, task creation, receipt/outbox/progress; API/SQL tests.

### M4 — workflow links

Read links tới NORMAL/Fast Track/Reporter; Web deep-link và Mobile read-only batch/task.

### M5 — release gate

Build/analyzer, targeted API/SQL, OpenAPI reconciliation, diff/secret checks, two self-review passes và CI đúng SHA. Feature flag vẫn tắt cho tới khi rollout được giao.

## 12. Điều kiện bàn giao

- OpenAPI pin cùng SHA với source/controller/DTO.
- Migration + SQL inventory + isolated upgrade/rollback evidence.
- Role matrix PM/SUP/Crew/Reporter.
- Receipt/readback/idempotency/ETag evidence.
- U01–U13 kết quả thật; phân biệt BE verified, mock verified và external/deployment not verified.
- Danh sách API tái sử dụng và API mới.
- Chưa có thao tác production/server trong gói plan.

## 13. Decisions còn thiếu

1. Giới hạn 100 m là policy bắt buộc hay đề xuất UI?
2. Group đóng khi mọi item hoàn tất hay cho phép đóng một phần?
3. Dispatch atomic toàn bộ hay durable per-item?
4. SUP chỉ duyệt NORMAL/closeout hay được mutation group?
5. Có sửa member sau dispatch không?
6. Slice đầu cần link Repair Package/dispatch ngay hay chỉ deep-link/reference?
7. Khi nào owner cho phép apply migration/rollout?

Chưa chốt các điểm này thì chỉ làm discovery/contract draft và read-only; không tự chọn hành vi để đưa vào production.

## 14. Giới hạn

Kế hoạch dựa trên source/OpenAPI tại 4db6bad996e67854f971a5c4031c571eb88988ea. Chưa có code mới, migration, test mới, runtime verification hoặc Ubuntu update. Các route defect-groups và measurement-batches là PROPOSED, chưa tồn tại trong BE hiện tại.


## 15. Audit checkpoint — đối chiếu API hiện có với source

Audit đọc source tại baseline 4db6 và kiểm lại working checkout. Các kết luận phải được chốt trước khi implement.

### 15.1 Baseline và WIP

- Plan ghi baseline 4db6bad996e67854f971a5c4031c571eb88988ea.
- Working checkout hiện ở huy-review@7be7ffcdff7d5e55a3f1369c3375308c1a2f9768 và có nhiều dirty/untracked paths ngoài plan.
- Trước implementation phải pin một source SHA duy nhất và ghi dirty manifest. Không lấy source dirty làm bằng chứng contract.
- OpenAPI phải được reconcile từ đúng SHA sau khi source contract hoàn thiện.

### 15.2 Defect API

DefectsController hiện có:

- GET /api/v1/projects/{projectId}/defects với status, type, segmentId, pageSize, cursor.
- GET /api/v1/projects/{projectId}/defects/{defectId}.
- POST .../defects/{defectId}/assessments.
- POST .../defects/{defectId}/verification-decisions.

Hai mutation cuối bắt buộc Idempotency-Key và If-Match, trả Defect mới cùng ETag. Controller có Authorize nhưng không có WebCookieEligible; group endpoint phải chốt auth riêng, không mặc định CSRF/cookie như FIELD.

Group preview phải resolve Defect/current version/source facts ở server. Không nhận verified, status hoặc source authority từ request.

### 15.3 FIELD API và DTO đầy đủ

FieldInspectionWorkflowController hiện có:

- POST/GET /projects/{projectId}/field-inspection-tasks.
- GET task, history, start-origin, geometry.
- POST accept, reject, assign, reassign, cancel, start, submissions, reviews, location-impact-decisions, evidence-reuse.
- GET submission, evidence metadata và evidence content.

Role hiện hành:

- PM: create, assign, review, cancel, reassign, reuse, impact.
- Crew: accept, reject, start, submit.
- PM/SUP/Crew: read theo project/assignment guard.

FieldTaskCreateInput không chỉ gồm Defect, Crew và hạn. Nó có DefectId, DefectVersion, SurveyId, SourceKind, RouteVersionId, SegmentSetId, LayoutRevisionId, SlabId, Purpose, RequiredMeasurementType 1–6, MeasurementScope, Instructions, AssignedToUserId, DueAt, MapPublicationId, CrsProfileRevisionId và FieldDiscoveryId.

JsonUnmappedMemberHandling.Disallow làm body thiếu/sai field bị từ chối. MeasurementBatchItem phải lưu đủ lineage hoặc server phải resolve rõ từng field trước khi gọi FIELD. Không cho FE gửi body rút gọn rồi suy đoán.

FIELD list dùng afterId + limit. Batch list có thể dùng cursor mới, nhưng phải chốt format/token binding trong OpenAPI.

### 15.4 Header và precondition theo operation

Không áp một rule chung cho mọi mutation:

- FIELD create yêu cầu Idempotency-Key; action khác yêu cầu version theo service.
- Defect assessment/verification bắt buộc Idempotency-Key + If-Match.
- Repair package/lifecycle nhận Idempotency-Key tùy operation; If-Match có thể nullable.
- Reporter publication create/withdraw bắt buộc Idempotency-Key nhưng controller hiện không yêu cầu If-Match.
- GET không gửi mutation headers; ETag/read version ghi theo từng resource.

Contract group/batch phải có operation matrix riêng.

### 15.5 Repair, NORMAL, Fast Track và Reporter

Repair controller hiện có:

- POST projects/{projectId}/repair-packages.
- POST package/items, approve, assign, final-confirmation.
- GET item, history, eligibility.
- Lifecycle cancellations và normal-successors.

Fast Track routes nằm dưới package/item/task, như tasks/{taskId}/assessment, execution-start, execution-finish, attempts, supplements và reviews. Không có route chung group/{id}/fast-track.

Publication routes hiện có:

- POST /projects/{projectId}/defects/{defectId}/publications.
- POST /projects/{projectId}/publications/{publicId}/withdraw.
- GET /public/publications/{publicId}.

Group chỉ lưu reference/deep-link và read status; không copy repair state, tự cấp Fast Track hoặc tự publish.

### 15.6 Transaction, idempotency và partial failure

FieldInspectionWorkflowRepository có caller-owned transaction qua ApplyInTransactionAsync, serializable execution strategy và receipt idempotency từng FIELD operation.

Batch phải gọi application seam nội bộ này, không lặp HTTP và không gọi public service tạo transaction lồng. Cần chọn một mode:

- Atomic batch: một transaction tạo group/batch/items/tasks; item fail thì rollback toàn bộ.
- Durable batch: batch command có receipt riêng, state từng item và retry/reconcile; item ACK không POST lại.

Không trả 201 cho batch còn item chưa có receipt. Outbox/notification chưa được xác minh trong audit; nếu dùng phải chỉ rõ seam thật.

### 15.7 Source admission và mapping còn thiếu

FIELD create kiểm source, geometry, Crew membership, route/segment publication và version. Plan phải thêm SourceResolution vào preview/read model:

- source kind và source ID/version;
- SurveyId hoặc FieldDiscoveryId;
- route/segment/layout/CRS/map publication references;
- reason khi source chưa sẵn sàng, stale hoặc conflict.

Client không được chuyển source hint hoặc Defect status thành authority. Preview và create phải dùng cùng validator.

## 16. Chốt trước implementation

Blocker dependency:

1. Source SHA và WIP manifest.
2. Auth group: WebCookieEligible, bearer-only như Defects, hay contract riêng.
3. Defect admission: OPEN, VERIFIED hay cả hai; FIELD source decision vẫn bắt buộc.
4. Đủ mapping FieldTaskCreateInput, gồm SurveyId, SourceKind, Purpose, geometry, CRS, map publication và FieldDiscoveryId.
5. Atomic hay durable batch; operation/idempotency namespace và receipt schema.
6. Batch pagination: cursor mới hay afterId.
7. Group closure, member remove sau dispatch và parent batch policy.
8. 100 m là policy hay UI hint.
9. SUP read-only group hay có command trên group.
10. Outbox/notification seam thật hay bỏ notification khỏi slice đầu.
11. Repair/Fast Track link chỉ deep-link/read model hay cần reference table.
12. Retention/audit cho history và receipts.

### Implementation boundary

Chỉ bắt đầu M1 khi OpenAPI đủ method/path/actor/body/header/status/error; DTO batch map đủ sang FieldTaskCreateInput; transaction/idempotency mode được chọn; schema/index/FK/rowversion được review; và không còn claim route hiện có sai method/path/header.

CURRENT_VERIFIED: audit chỉ đọc source/OpenAPI và working tree. Chưa sửa code, chưa tạo migration, chưa chạy test mới và chưa cập nhật server.



### 15.8 Current FIELD admission rule

CURRENT_VERIFIED from FieldInspectionWorkflowRepository.Business.CreateTaskAsync:

- Defect must be in the same project, status OPEN, route version must match, and DefectVersion must equal current row version.
- SourceKind is only REPORTER or SURVEY.
- REPORTER requires an active KEEP_NEW source link and no SurveyId.
- SURVEY requires SurveyId in the same project/route and an active KEEP_NEW AI source link with matching detection/data version.
- Geometry/segment/layout/CRS/map publication pins are rechecked server-side.
- RequiredMeasurementType is 1–6; Purpose is resolved from PRE_MEASUREMENT, POST_REPAIR or VERIFICATION.

Therefore the first batch slice must admit only Defect rows that satisfy this existing FIELD create rule. VERIFIED defects are not admitted by the current FIELD producer unless a separate owner-approved contract changes the rule. The group preview must return these exact reason codes instead of inventing a group-only eligibility rule.


</details>
