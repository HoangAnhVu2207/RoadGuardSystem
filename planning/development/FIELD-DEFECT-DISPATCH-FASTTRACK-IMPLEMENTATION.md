# FIELD-DEFECT-DISPATCH-FASTTRACK — implementation record

Status: ASSIGNED by owner message20/12/2026: implement the unified backend flow, reuse355, preserve existing offline mechanism and all WIP, no Ubuntu update.

- Base/initial HEAD:355e70daf2a347d752fe239c65403ea6c8379d02.
- Branch/worktree: codex/continue-develop-355, D:\DO_AN\RoadGuardSystem-develop-355.
- Entry spec: ROADGUARD-LUONG-KET-HOP-THONG-NHAT.md; technical delta: FIELD-DEFECT-DISPATCH-FASTTRACK-PLAN.md.
- Initial dirty files, preserved: ROADGUARD-DE-XUAT-KET-HOP-LUONG-CU-VA-MOI.md; ROADGUARD-LUONG-KET-HOP-THONG-NHAT.md; RoadGuard_355_Main_Flows_Audit.md; planning/development/FIELD-DEFECT-DISPATCH-FASTTRACK-PLAN.md (all untracked).
- Writer: Codex in this isolated worktree; no other agent delegated. No edits to main checkout, FE/Mobile or fixture stack. Shared model/DI/contract writes sequential in this worktree only; recheck before merging.
- No Git push/merge, server access, source rollout, production config/data changes or migration application authorized by this implementation record.

Latest delivery status: **CURRENT_VERIFIED locally with focused backend checks**; see [final checkpoint](#final-local-checkpoint). Earlier IN_PROGRESS checkpoints below are chronological implementation history. External review, Web/Android and deployment remain unverified.

## Delivery sequence

1. Pure business rules: deterministic100m grouping and exclusions, point admission and typed evidence sets. Focused unit verification.
2. Source/read contract reuse and source-decision separation, non-destructive point/group persistence, DTO/service/repository/controller seams and atomic receipts/audit/outbox.
3. Parent-point execution integration and three evidence sets, preserving current authority/policy/coverage/window and existing signed/offlineV1. Any additive signed operations must not change canonical bytes/receipt identity of V1.
4. NORMAL coordination through existing approval/execution/final rules; timeline/read counts and notification dedupe.
5. Fresh/populated SQL migration tests, focused HTTP/MinIO and signed replay regression, runtime/schema/snapshot/source evidence and discovery/manifests, final build and two self-review passes.

## Invariants

- New flow: no new FieldInspectionTask/assignment for each discovered repair point. Legacy child tasks retain IDs/history/executors.
- No fake PM verification of a Crew source. Source decisions and repair result review retain distinct state/actor/version.
- MEASURE_ONLY never grants repair; NORMAL item does not acquire FastTrack permission merely from a discovery. Explicit parent capability and actual authority required.
- Original authorization window must be reused from authoritative facts; never create a new24h window from discovery/sync/file receipt.
- Before/measurement evidence persisted before the dependent operation; evidence grouping cannot prove physical UTC time by itself. UNCERTAIN stays UNCERTAIN.
- Existing fixture/TEST_ONLY/source/coverage/retention guards remain. No synthetic success, weakened assertions or gate skips.

## Verification evidence

See the dated implementation checkpoint below. Prior355 audit is baseline only and must not be counted as new acceptance.

## Design checkpoints

Owner subsequently delegated these design choices; the window decision below is closed. Remaining contract/data adapters must preserve the unified flow and existing proof. Do not ask the owner to repeat that delegation or bypass proof when adapting core. Record each implementation decision and its evidence; no fabricated authority, time or verification.


## Owner-delegated decisions20/12/2026

Owner explicitly delegated remaining choices after the window question: decide the best option carefully, do not ask again. Decision: every new point inherits the accepted original parent-task window; effective expiry=min(parent original expiry, pre-issued point grant expiry). A new observation, sync, retry, dueAt change or point START cannot renew it. Unknown parent time does not gain verified provenance; existing offline admission/review guards remain.

Point window is an immutable factory-created value; no public record constructor/with expression can manufacture a later expiry. Source pending/verification remains distinct from execution. New writers use the parent task and its current actual assignment; legacy child-task execution remains unchanged.

## Implementation checkpoint20/12/2026 — IN_PROGRESS

Implemented locally, not published:

- Deterministic100m maximum-total-span grouping rule with partition/version/exclusion facts. Suggestions do not reserve work or authorize writes.
- Immutable inherited parent/grant window; resolver reads actual first-start and authorization in the admission transaction. No guessed clock from dueAt, client timestamp or sync receipt.
- New point entity and typed append-only entries. Additive `20261219202254_FieldRepairPoints` migration, restrictive composite FKs, rowversion, immutable context/time/history guards and unsafe-downgrade stop53311. No old applied migration changed and no production migration applied.
- Create/list/detail HTTP slice, scoped/current actor, strong preconditions, protected cursor, cookie CSRF, atomic audit/receipt; no child task or automatic Defect creation. Source version is independent from point version. Source mutations touch the point rowversion so its representation ETag changes.
- Source-submission HTTP slice reusing actual source evidence/PM decision/outbox family. A source can enter PENDING_PM without admitting repair. A new point cannot use legacy submit to create a child task. Legacy observations retain their original workflow.
- Separate photo-count/purpose/scope/uploader/verification rules; identical file content cannot count as separate BEFORE/MEASUREMENT/AFTER captures. This pure rule is not yet wired into full point upload/execution.
- Four additive audited routes SWG-239–242 and local contract `FIELD-POINT-CONTRACT-LOCAL.md`. Source excerpt inventory is expanded, never weakened. New test classes assigned once in existing API9/SQL8 lanes; contract test belongs to existing API3 owner.

Executed evidence so far (runs repeated during development supersede earlier counts):

- `point-domain.trx`:21 PASS/0 FAIL/0 SKIP, includes14 point/group domain checks and7 existing signed-canonical regression cases. Not Android evidence.
- `point-persistence.trx`:4 PASS/0 FAIL/0 SKIP on fresh fixture-owned SQL2019, including round-trip, append-only/FK/destructive-downgrade guards, real original window/capped grant and unverified offline root denial.
- `point-http-contract-final.trx`:68 PASS/0 FAIL/0 SKIP on the final slice source/binary, for point HTTP (including source-ETag changes and supplementation), legacy observation admission/validation and all44 ManualSwagger contracts. Supersedes earlier `point-http-contract.trx` and3/4 HTTP runs; do not add repeated counts.
- Full current API/SQL assembly class/method discovery passed after adding new classes. Full9API/10SQL lane reconciliation has not run; no fabricated or edited TRX.
- `dotnet format whitespace` applied only to new task C# files; verification passed for those files and both touched existing implementation/test files. Final source excerpts and `git diff --check` passed for this slice. Focused TRX result gates passed; existing analyzer warnings remain, no warnings suppressed. Whole-package verification remains pending while work continues.

Development failure retained: a clock-forgery test first observed no SQL denial. Catalog definition and DLL literal checks proved the process loaded a stale repository binary without the new trigger condition. After explicit repository Rebuild, DLL included the guard and the four SQL checks above passed. The earlier failed TRX is retained separately and not counted as PASS. A source-excerpt mismatch during concurrent edits similarly requires final-source regeneration/check; no assertion is removed.

### Remaining implementation — not accepted or advertised as complete

Point assessment + typed MEASUREMENT/AFTER durable links/upload scope, online START/FINISH/result submit/review/final writers, additive signed/offline point operations and dependencies, common source matching/read model, persistent NORMAL grouping/reservations/core orchestration, parent completion/reassignment rules and timeline/notification/retention adapters. Full MinIO/HTTP integration, migration inventory, final regressions and two final self-review passes remain. No full feature, Web, Mobile, CI or deployment PASS is claimed.

Slice self-review pass1 found and fixed legacy-submit bypass, repeated-content photo counting, stale source ETag and cursor bound validation. Slice pass2 checked DI scope sharing, actual current actor/project guards, replay access checks, point/source version separation, unchanged legacy execution and additive-only OpenAPI/manifest deltas. Existing paths and schema objects remain semantically identical; test manifest removed no previous identity/class assignment. Whole-package review/integrated acceptance remains pending. External review: NOT REQUESTED. All WIP/main checkout/FE/Mobile/Android fixture and Ubuntu remain untouched. No commit or push.

Additional focused checks: all22,957 source excerpt references matched the current filesystem in a read-only comparison. Full assembly discovery: API265 classes, SQL127 classes plus54 separately assigned methods. Full ManualSwagger class44 identities, anonymous boundary319, point HTTP4 and point SQL4 match their owning lanes exactly from original TRX; no hand-built identities. Boundary319 cases passed in `point-http-contract-boundary.trx`, whose one independent source-excerpt failure is retained and must not be called a successful full run. The final focused68-test rerun after source-ETag fix/excerpt refresh passed; its result supersedes the overlapping68 cases from the earlier run. Whole9/10-lane reconciliation remains NOT RUN.

## Resumed implementation checkpoint — IN_PROGRESS, not full acceptance

The owner requests completion of the entire assigned flow and delegates remaining design choices. No additional approval is needed for covered local implementation. Do not advertise the foundation or online point tests as whole-flow completion.

- Added explicit immutable point-execution capability, issued atomically alongside a native grant. Existing legacy grants are not upgraded; a MEASURE_ONLY parent remains measurement-only for its original target. The separately issued capability binds B/C point execution to its actual assignment, source policy and scope. B/C never receive a fresh original clock.
- Point photo purposes now have real private upload admission, typed retained file/capture/hash/version references and independent BEFORE/MEASUREMENT/AFTER sets. Source upload state is read from actual storage/upload records; callers cannot supply VERIFIED.
- Added online assessment, START, FINISH, result submission, PM review/supplement/final routes, immutable entry receipts and durable origin replay. Parent operations that would strand started points are guarded. Source verification is still separate from result review and native obligation resolution.
- Added supported point notification event identities/source proof and retention evidence references. Actual dispatch/inbox acceptance is still pending.
- `artifacts/unified-flow/point-execution-http.trx`: **7 PASS / 0 FAIL / 0 SKIP**, before the NORMAL model additions. Real owned SQL/MinIO, private signed upload→complete→verification, online execution and source review, negative legacy/revoked/expired capability, incomplete/wrong-scope photos, stale version. Earlier overlapping attempts are superseded. Not Android/offline acceptance.
- New additive migrations: FieldPointEvidenceAndReceipts, FieldPointGrantCapabilities, NormalDispatchGroups. No applied historical migration edited. Normal coordination work is in progress: accepted measurement/plan context, atomic group reservation, retained membership, per-member progress and durable dispatch intents through native NORMAL assignment. Source contract, migration guards and integration checks are not final.
- Current API build after initial NORMAL wiring: **0 errors**, existing warnings retained. This is compilation evidence only.
- `point-persistence-current.trx`: **2 PASS / 2 FAIL**, both failures are the retained `HasPendingModelChanges()` assertions. Migration application and earlier actual SQL guards ran, but model/snapshot discrepancy must be diagnosed and fixed. No assertion removed. The older4-PASS persistence run is historical for the smaller model and cannot establish current migration acceptance.

Remaining whole-package gates: NORMAL full SQL/HTTP acceptance and recovery paths; additive signed point admission/snapshot/capture/dependency/receipt/handover integration with unchanged V1 bytes; formal point-result reconciliation; safe history/timeline/readback; notification dispatch/retry; final contracts/source evidence/discovery/manifest; full focused migration regressions and two final self-reviews. No commit, push, main-checkout edits, fixture-stack changes or Ubuntu operations performed.

### NORMAL dispatch decision and current SQL evidence

The initial in-progress multi-step dispatch design was superseded before publication. Reason: a partially applied immutable intent could become permanently blocked when a remaining member's source/version changes. The implemented design instead composes the existing native NORMAL assignment core in **one caller-owned transaction**, with one outer durable receipt and retained per-member intent/step records. Every member must pass native current authority, source, scope, approval, version and Crew guards; one denial rolls back all assignments, steps, outbox effects and the success receipt. Retrying a committed request uses the exact original outer key/body/version and returns its original outcome. No separate resume mutation is exposed. A progress GET reads committed step history.

`RepairWorkflowRepository.AssignItemCoreAsync` is shared with the existing single-item producer; its original command hash, body, guard block and standalone receipt path are unchanged. This is scoped composition, not an alternative permission implementation.

- `normal-point-sql-atomic.trx`: **19 PASS / 0 FAIL / 0 SKIP**:4 NORMAL group cases,4 point persistence/migration checks and11 native producer regressions. Supersedes the overlapping earlier SQL runs. Actual owned SQL2019; accepted FIELD source→Defect verification→NORMAL proposal→SUP approval→group context→group reservation→native assignment. Valid, stale-member, incompatible-method and final-native-command denial cases are covered. The last case proves the first member's writes/intent/task do not survive a later member denial, then applies the corrected request without resetting data.
- Migration/model root cause was UTF-8 handling of the Unicode `m²` unit in a newly scaffolded snapshot, not a business unit change. Restored exact UTF-8 and retained all14 owned Restrict mappings. No check constraint or assertion relaxed. `unified-model-notifications.trx`:4 PASS (model-only consistency +3 notification catalog tests), before the later dispatch-step trigger metadata addition; the latest SQL19 run independently confirms current model/snapshot consistency.
- A group closure test caught EF ordering releasing member reservations before persisting its closed parent. Fixed by saving the closed group first, then releasing members in the **same** outer transaction. Triggers still reject rewriting/deleting history, premature release, fake completed groups and destructive downgrade53322.
- Point history and role-aware timeline readers plus real point-notification HTTP/dispatch checks are now being integrated. They are not covered by the SQL19 result above. New-point signed/offline acceptance and formal obligation reconciliation remain unfinished. Do not mark the full package complete.


## Continued implementation checkpoint — 20/12/2026 (IN_PROGRESS)

Base/branch unchanged: 355e70daf2a347d752fe239c65403ea6c8379d02, codex/continue-develop-355. WIP and other worktrees remain preserved. No commit, push, shared fixture cleanup or Ubuntu action.

Owner-delegated incident decision: a started execution may stop without a fabricated FINISH. Original Crew records an incident; PM may reject the exact submitted result. Both enter INCIDENT_REVIEW. PM must separately decide the source before recording NORMAL_REQUIRED or SOURCE_REJECTED against exact incident/source/point versions. No renewed window, accepted result, automatic Case/Defect close or fabricated native repair/task is introduced. NORMAL continuation goes through the actual existing package/proposal/SUP approval/assignment workflow. Terminal disposition releases only this execution reservation; original parent handover still requires its own retained performed-work facts.

Implemented in `FieldRepairPoint`, `FieldDiscoveryRepository.PointExecution/Points/Reads`, parent pending-point guard, native `PointReservations`, role-aware protected file reader and the finite notification producer/catalog/source adapter/retry chain. History/retention retains all new entries/evidence/receipts. Migration `20261219231605_FieldPointIncidentDispositions` is additive and unpublished; guards 53323/53324 prevent rewriting the disposition or destructive downgrade. Snapshot preserves all 14 existing restrictive owned FK declarations; model/unit and actual SQL verification apply.

The NORMAL dispatch progress reader now proves each committed step against actual native ASSIGNED lifecycle event, source item version, binding, assignment, requested Crew and PM; a stored COMMITTED flag alone is not sufficient. Domain group closure validates reason/time before mutating state; historical closure cannot be rewritten.

The point-only grant cannot enter the legacy automatic child-task producer. HTTP regression proves a legacy observation with the new grant has exactly FIELD_POINT_WORKFLOW_REQUIRED, can receive a separate PM KEEP_NEW source decision, and creates no repair/task/assignment. Legacy grants remain legacy and cannot authorize the new point writer.

Intermediate verification (superseded where final source is rebuilt below): resume/api/api-focused.trx 76 passed; resume/sql/sql.trx 14 passed. Initial incident/API run exposed one overlong description and three test assertions using uppercase native enums / HTTP200 instead of the actual unchanged native PascalCase / HTTP201 contract. Kept every assertion/gate and corrected those expectations. incident-final/api/api-focused.trx then passed all79; incident/sql/sql.trx passed20 including schema/model/index/filter/trigger inventory and native producer regressions. Do not add those repeated runs to later totals.

Self-review pass1 for this slice: identified that PM incident/history file references also need the real protected reader, while SUP must stay limited to effective confirmed submission files; fixed role-aware lookup and added actual private-file HTTP checks. Pass2 for this slice: checked migration chain/down safety, immutable original window and finish, no fabricated NORMAL approval, native dispatch proof, source excerpts and actual theory identities. Whole-package final self-reviews remain open until the signed-new-point and cross-source work below is complete. External review NOT REQUESTED; app/deployment acceptance NOT RUN.

### Remaining whole-package work (not accepted as complete)

1. Wire new-point signed/offline operations through real snapshot, identity binding, capture upload/verification, dependency, durable receipt and authorized handover/import. Preserve canonical V1 bytes and scope finite new operations explicitly. Current old signed FIELD/repair support does not imply this adapter exists.
2. Complete cross-source matching/link/unlink/correction reconciliation, retaining actual repair graph and history. Existing Reporter/AI/Field source readers are reusable, but Reporter-only possible-match results do not prove unified matching.
3. Complete metric/retention/legacy/migration acceptance coverage driven by those remaining deltas, final contract/tooling checks and two complete-package reviews. Web/Mobile actual app and production rollout remain a separate acceptance boundary.


### Latest executed evidence on the current source

All paths below are under `artifacts/unified-flow/current/`; each TRX is the original test-runner output, unedited. These supersede overlapping earlier runs and are not added to them.

| Check | Actual result | Evidence |
|---|---|---|
| Current HTTP/source contracts/private MinIO |79 passed /0 failed /0 skipped | `api/api-focused.trx` |
| Protected operations anonymous/invalid bearer |338 passed /0 failed /0 skipped | `boundary/boundary.trx` |
| Focused SQL/native producers/migration/schema/model/index/filter/trigger inventory |20 passed /0 failed /0 skipped | `sql/sql.trx`; `schema-inventory.json` |
| Point/group domain, notification catalog, model and existing canonical compatibility |32 passed /0 failed /0 skipped | `unit/unit.trx` |
| Original TRX result gate over the four nonoverlapping runs |469 unique passed,0 skipped | `pwsh -NoProfile -File tests/CI/Verify-TestResults.ps1 -ResultsPath artifacts/unified-flow/current` |
| API compiled class discovery |266 classes,0 split methods; PASS | Verify-LaneDiscovery against current API assembly |
| SQL compiled class/method discovery |128 classes,54 split methods; PASS | Verify-SqlLaneDiscovery against current SQL assembly |
| Manifest identities |417 actual API names match6 complete selected classes;20 actual SQL names match manifest,3 complete selected SQL classes exact; global duplicate ownership/name checks PASS | Actual current TRX parsed against api-lanes.json/sql-lanes.json |
| Format | PASS for all task C# paths | `dotnet format RoadGuardSystem.slnx --verify-no-changes --include <task paths> --no-restore`; `current-format-verify.log` |
| Whitespace diff | PASS | `git diff --check` |

Not a full9-API/10-SQL lane reconciliation or CI run. API manifest now owns all11 actual point-execution names in lane9 and all338 actual boundary names in lane2; SQL lane8 keeps its4 actual NORMAL coordination names. No theory identity was invented or removed to reduce expectations. Contracts contain261 audited operations; only owned operations SWG239–261 and the native SWG148 conflict descriptions are updated in the handoff; all baseline schema objects are semantically preserved.49 task-owned schema objects are reachable from the current operations. No unrelated historical documents were bulk-regenerated.

Additional review finding still open: the implemented incident writer is original-Crew initiated; PM can reject a submitted result. A started point with no submission and unavailable original Crew still needs a distinct, audited PM stop/disposition path (with source handling and Crew notification), without impersonating Crew or inventing a finish. Do not advertise universal incident recovery until this closes. The new-point signed/offline adapter, cross-source correction reconciliation and whole-package metric/retention coverage remain open. These are implementation work, not a request to repeat the owner's delegated decisions.


## Owner-authorized staged checkpoints — continuing 20/12/2026

Owner explicitly requested `git add` completed portions for review/control, while continuing until the whole flow is implemented. This authorizes staging only; no commit/push/Ubuntu action. The index started empty. Group1 stages16 NORMAL implementation/test/migration files by explicit path. It is a review subset and depends on shared point/DI/model integration files; it is not represented as an independently buildable commit.

### PM stop recovery (supersedes the open PM-stop finding above)

- New PM-only POST `.../field-repair-points/{pointId}/stop-orders`, SWG262, typed `{originId,startOriginId,reason}`; strong point If-Match, stable key, exact start dependency, actual current PM/project scope. Entry kind STOP_ORDER stores the PM actor. Original Crew/start/window remain; no fabricated FINISH or accepted result. Crew receives `field.point.stopped.v1` through verified outbox/dispatcher/inbox. PM may then record the current explicit source-dependent non-success disposition.
- START now requires the source to have actually been published (PENDING_PM/KEEP_NEW/LINK_EXISTING). This publishes no PM approval; it prevents new started work from remaining an inaccessible unpublished draft. A source rejected or still awaiting supplement cannot authorize START.
- Recovery of an unavailable source supplement is narrowly scoped: PM may REJECT that source only when the point is in INCIDENT_REVIEW and has a real STOP_ORDER. No automatic KEEP_NEW, fabricated measurement or approval is enabled. Legacy source flows retain their existing guards.
- Disposed points no longer hold the other-point preview reservation forever; native creation already uses the same terminal-state exclusion. A real HTTP test prepares another point/its6 private photos after disposition and proves it previews without the disposed reservation, while creating no new START. Actual native NORMAL continuation still needs SUP approval.
- Updated the last **unpublished draft** point-incident migration's allowed entry kinds/trigger checks to retain STOP_ORDER as well. Historical applied355 migrations are untouched. The draft has only been applied to owned disposable test databases in this task.
- Executed: pm-stop/api/api.trx82 passed; pm-stop/unit/unit.trx34 passed; pm-stop/sql/sql.trx20 passed. After fixing the separate reservation read, pm-stop-final/api/api.trx58 passed (all14 point/NORMAL HTTP cases and44 source/contract checks). Earlier overlapping runs are not added to these counts. The unaffected24 legacy/source HTTP cases from the82-test run remain separate reusable evidence, not an edited TRX.
- Runtime OpenAPI exported from this actual test host:262 audited operations, new owned SWG262,50 reachable task-owned schemas; baseline schema objects preserved. Final boundary/discovery/manifest checks are recorded after execution.

Offline next phase: `OfflineFieldPointProtocol.cs` and its9 passing shape tests are currently **unwired and unstaged**. They are a finite V3 transport design under development, not adopted wire support, signed sync acceptance, upload admission or Android readiness. Do not infer full offline support from these9 pure tests. Existing V1 bytes/engine have not been changed at this checkpoint.


PM-stop checkpoint closure: final boundary339/339 PASS; latest two original API TRX (58 focused +339 boundary) gate397 unique passed,0 skipped. Actual manifest synchronization adds3 point execution theory identities (14 total in lane9) and1 boundary identity (339 total in lane2). Compiled API discovery266 classes and SQL discovery128 classes/54 split methods PASS. Existing20 SQL and34 domain/canonical tests above apply; no counts from repeated82/58 runs are added together. Both review passes checked PM-vs-Crew actor, source supplement rejection scope, receipts/replay, immutable time/window, actual notification delivery, scope release and unsafe downgrade. No external review or app/deployment acceptance.

Group2 stages the verified online point/shared integration, contracts, migration draft and tests by explicit path, alongside Group1. This is the full online implementation checkpoint, not whole unified-flow completion. The four initial unrelated/WIP documents and the two new unwired V3 protocol files remain unstaged. The stage path inventory is recorded locally in `artifacts/unified-flow/staged-online-paths.json`; index contents can be reviewed with `git diff --cached`. No commit/push was made.

### Group3 — signed point V3, locally verified

This supersedes the unwired V3 status above. Actual point command/admission adapters now use the existing offline engine. V1/V2 omitted-field bytes and established upload/handover mechanisms remain. Opt-in `prepareFieldPoints` pins actual pre-issued grants, original parent window, actor/device/assignment and existing point versions. `pointResourceId` is separate from the native RepairItem FK. Typed captures resolve actual admitted private VERIFIED bytes; original Crew and actual importer/uploader remain distinct. Result photos reuse the immutable assessment selection. Nested duplicate JSON, competing native bodies and unsigned takeover of bound origins are rejected. Shared cores require the caller transaction. Replay checks actual typed effects/context/hash.

V3 readback distinguishes server admission timestamps from signed claims (`OFFLINE_UNCERTAIN`). Snapshot refresh preserves context/window and concurrency. First START admitted outside the inherited window is denied. Late FINISH requires explicit V2 timing-exception review when applicable; physical time remains unverified. The shared primitive-fact reconciler keeps the native wrapper and equality regressions. Mixed device/transport remains fail-closed.

Draft migration6 adds explicit point binding checks and typed-result trigger validation, retaining native effect checks and the RepairItem FK. Unknown trigger shape stops53326; retained point bindings stop downgrade53325. Historical355 migrations are unchanged. Schema tooling recognizes only the exact read-only trigger assertion against the retained prior definition; the separate ALTER supplies the actual new definition/history. Negative tooling cases reject altered predicates and extra statements.

Final checkpoint evidence (original TRX, no overlapping run totals):

- `point-offline/final-api2/api.trx`:73 PASS,0 FAIL,0 SKIP. All point HTTP and legacy source/signed capture checks, migration test and44 source/contract tests selected by the recorded filter. Five new signed scenarios: refreshed snapshot, whole batch/one snapshot, genuine handover with PM uploader/Crew actor, late FINISH with V2, denied late START. Real private MinIO PUT/ETag/complete/VERIFIED, durable retries, protected PM bytes, anonymous/pre-confirmation SUP denial, confirmed SUP reads and no new Crew task. Handover checks9 actual capture owners. Original TRX defines precise membership.
- `point-offline/final-sql2/sql.trx`:15 PASS,0 FAIL,0 SKIP, including7 schema/tooling checks,4 point persistence and4 NORMAL SQL cases. Fresh/populated/empty round-trip checks use owned SQL only. Inventory stays under artifacts.
- `point-offline/unit/unit.trx`:70 PASS,0 FAIL,0 SKIP, protocol/model/domain/evidence/grouping/time reconciliation plus existing canonical/wire filters.
- All three original successful TRX passed the result gate. Compiled discovery:267 API classes;128 SQL classes plus54 split methods. Actual names add5 signed cases and1 migration class/name in API9, and1 schema-tooling name in SQL4. Full9/10-lane reconciliation remains NOT RUN.
- Runtime OpenAPI changes only task operations/new schemas and four explicit additive point properties on existing offline schemas. Other baseline schemas remain semantically unchanged. Active source excerpts match current files; historical docs are not broadly regenerated.

Self-review1 covered actor/project/device/snapshot/grant, hash/origin, actual evidence, independent source/result, time/window and replay. Fixed missing typed DB receipt support, online-origin takeover, insufficient replay checks, nested JSON ambiguity and snapshot refresh. Self-review2 covered migration evidence/FKs, protected Web reads and test ordering. Fixed an empty extension remaining downgraded after an older test guard stopped; that owned test restores current schema. Web PM/SUP reads for offline point purposes still pass actual point authority. Test JWT lifetime validation follows the same injected clock, retaining expiration checks; production authentication/CSRF is unchanged.

This is not whole-flow completion. Common Crew source matching, link/correction reconciliation and final integrated package review remain. No app, remote CI or deployment acceptance; no commit/push/Ubuntu action. Initial WIP documents remain unstaged. Group3 paths are recorded under artifacts when staged after format/diff verification.


### Group4 — actual Crew matching, target concurrency and source correction

CURRENT_VERIFIED locally on HEAD355 plus the staged/working task diff. FIELD_OBSERVATION matching now reads the actual published source, parent route/set and current target versions through the existing PM candidate route. Crew coordinates/checklists remain declarations, distance is null/manual-review and no confidence score is invented. Incomplete historical geometry metadata is explicitly a manual review condition, never geometric write authority. Existing REPORT/AI transport/authority checks remain covered.

New-point LINK_EXISTING requires the actual target version (428 missing,409 stale); the source and actual target are locked. PM source-corrections are append-only UNLINK/RELINK/REJECT with current strong point version, source version and current superseded decision. STARTed work must first enter incident review. Confirmed mappings stay immutable. No correction rewrites a Defect/history, resumes construction or renews authority. Source response ETag versions the source; refresh point after the command. Actual durable source-review/correction outbox events dispatch to original Crew and survive dispatcher retry.

Executed original TRX under artifacts/unified-flow/source-matching:
- final-api2/api.trx:92 PASS,0 FAIL,0 SKIP; actual SQL/MinIO/private upload and signed scenarios, source matching/correction, transport and contract regression.
- boundary/boundary.trx:341 PASS,0 FAIL,0 SKIP; actual anonymous/invalid-bearer operations. Adds2 actual boundary identities, no fabricated names.
- final-unit/unit.trx:197 PASS,0 FAIL,0 SKIP; combined domain/model/protocol/canonical/time/notifications/matching filter, not added to overlapping earlier unit runs.
- final-contract/contract.trx:44 PASS after adding the active-project error description. This supersedes the44 overlapping contract tests in final-api2 for that metadata edit; do not add them to an aggregate total.
- Each successful TRX passed Verify-TestResults separately. Compiled discovery267 API classes and128 SQL classes/54 methods PASS. Global manifest duplicate checks and all433 observed API identities (including partial selections from2 legacy classes) match; exact complete-class sets checked for the8 wholly selected API classes. All15 reused SQL identities match; complete-class comparison for3 SQL classes. This is not full9/10-lane reconciliation.
- Lane9 point class now22 actual identities (+3); lane2 boundary341 (+2). SQL names unchanged. OpenAPI264 audited operations,28 selected operations/54 reachable owned schemas; unaffected baseline schemas preserved.
- Format verification for all task C# paths PASS; working and cached diff whitespace checks PASS.

Self-review1 checked matching visibility, real EF metadata, stale cursor/target/source versions and correction atomicity; fixed an invented route RowVersion read to use actual route/set metadata and preserved actual404 invisible-project behavior. Self-review2 checked legacy serialization (optional omitted target version), source/result separation, current decision receipt, original Crew notification, concurrent correction (one success/one conflict), immutable confirmation and exact operation inventory. Both are self-review, no external review/app acceptance.

Group4 is staged as a verified checkpoint. Remaining whole-package audit includes source-only evidence retention, metrics/recurrence boundaries, final regression/acceptance mapping. No commit/push, server or Android fixture-stack change.


## Final package acceptance mapping

The rows below map the unified-flow matrix to implementation/checks. They are backend scope on synthetic owned fixtures, not Web/Android or provider acceptance. Final original TRX outcomes are recorded in the final checkpoint below; the mapping is limited to executed backend conditions.

| Unified-flow IDs | Implementation and focused evidence |
|---|---|
| SRC01/SRC02/DUP01 | Existing per-source Reporter/AI decisions retained; FIELD_OBSERVATION candidate reader and per-observation PM decision preserve independent sources. Existing MatchingConfirmationPreservesEvidenceScopeVersionsReplayAndCurrentAuthority and AiCandidateReadBoundaryAcceptanceTests selected with actual Crew link-existing case. AI provider itself is not revalidated. |
| SRC03/SRC04 | FieldRepairPointHttpTests and point SQL persistence: two identities under the original task/assignment, wrong Crew/project/role denied, no child task. |
| DUP02 | source-unlink-before-start races actual HTTP corrections; exactly one commits, one conflicts. Signed source-correction preserves old decision, performed START/FINISH and explicit disposition. |
| DUP03 | CandidateMatchingService.Field and PointRecurrence: no measured distance/confidence from declarations; confirmed predecessor checked separately. Recurrence opens a new NORMAL workflow, never silently reopens a confirmed point. |
| FLD01 | FieldInspectionWorkflowRepository.Business/Handover guard pending started points; actual parent cancel blocked while a point is unfinished. New grants use actual current assignment. Old actor/start/window retained. |
| FLD02 | Existing FIELD intake/evidence guard preserved; legacy signed H5 positive HTTP and source-boundary checks selected. Observation does not auto-complete a Case/Defect. |
| FT01/FT02 | Online point valid, legacy-grant, revoked, expired and source-unpublished cases: explicit capability, current policy/coverage/parent window and actual source publication required. |
| FT03/FT04/FT05 | FieldPointRulesTests + actual MinIO point HTTP: distinct3–5 per purpose,2 measurement denial, wrong-point photo denial, checksum/version/uploader proof and VERIFIED dependency. |
| FT06/FT07 | Started assessment immutable, action origin/dependency/point identity checks, multi-point SQL and signed single-batch tests. |
| FT08/FT09 | Source decision separate from result; missing source blocks review, PM reviews/finalizes exact current submission/review; SUP denied for FT. Supplement, rejected result, Crew incident and PM-stop/disposition retain facts. |
| NOR01/NOR02 | Existing native NORMAL proposal/approval/assignment/review/SUP-final producer retained. Focused actual NORMAL journey selected; group count uses effective native resolutions, not group status or a source decision. |
| GRP01/GRP02 | RepairGroupingTests prove partition/method/max-total-span100m (80m group versus160m chain); missing facts produce explicit exclusions. |
| GRP03/TX01 | NormalDispatchSqlTests use real native assignments, stale member/method denial and last-member assignment denial; transaction rollback leaves no partial intent/tasks/success receipt. Source correction races and durable replay also covered. |
| OFF01/OFF02 | Signed point valid/single-batch/handover with actual capture admission/MinIO verification, stable IDs/dependencies, refreshed snapshot, durable receipts and current actor authority. |
| OFF03/OFF04 | V1/V2 omitted bytes/canonical/wire regressions, finite opt-inV3, no first late START, explicit late FINISHV2 exception; physical time remains UNCERTAIN. |
| AUTH01 | Real WebCookie CSRF/strong ETag, Bearer read boundary, wrong actor/project/role and341-operation anonymous/invalid-bearer suite. |
| EVT01 | Actual dispatcher/inbox/timeline with role-specific visibility and duplicate-dispatch zero delivery; source decisions/corrections target original Crew. |
| LEG01 | Legacy source/photo/signed HTTP paths retained; new point cannot use legacy child-task producer; legacy grant cannot enter new point execution. No historical task/source rewrite. |
| MIG01 |6 additive unpublished migrations; fresh/populated/round-trip, unsafe downgrade and native trigger/index/filter/schema inventory tests on owned SQL. No applied355 migration changed. |
| APP01 | NOT RUN: actual Web and Android integration, device camera/network/offline UI and production rollout are separate acceptance work. |

Counting boundary: point confirmation is not native obligation/Defect/Case closure. Existing Defect statistics count distinct Defect IDs, coordination counts native members and point/source readers retain their own identities. Unknown quantities are not filled from declared Crew GPS/measurement. No new period/cohort KPI policy is inferred.


## Final local checkpoint

Recorded 2026-12-20T09:05:04.683214+07:00. Current base/HEAD remains355e70daf2a347d752fe239c65403ea6c8379d02 on codex/continue-develop-355 plus this staged task diff. This is a local backend implementation/checkpoint, not a published commit or deployed runtime. Owner authorized git add by completed portions; no commit/push was made.

Group 5 closes the remaining backend audit findings:

- Source-only evidence was absent from the retained reference inventory. H4H5RetentionSources now joins actual FieldDiscoveryEvidence/Entries/Discoveries for every submission, alongside typed point evidence, without filtering to the current association. HTTP/SQL tests verify source-only private bytes are inventoried, wrong-project enumeration does not expose them, and source correction retains source/point references. No retention duration, hold, cleanup or deletion permission changed.
- New-point KEEP_NEW can pin an optional previousPointConfirmationId. It validates a real immutable confirmed point/receipt and a later-created source of the same project/type/overlapping frame. Old observation claims/nonfinal or unknown references are denied. History retains the reference; a new Defect and independently authorized NORMAL workflow preserve the old result and do not create a new FastTrack window. No point ID is substituted for a native RepairDecision FK. Omitted optional fields keep exact legacy JSON, covered by a compatibility test.
- Actual signed V3 incident is exercised before FINISH, with real six-photo private admission, durable retry and original Crew/parent authority. PM separately verifies source and disposes NORMAL_REQUIRED. FINISH/confirmation remains absent and no child task or success event is manufactured.
- Actual Defect-statistics HTTP confirms new source/point/native package coordination does not count the same Defect repeatedly; one newly verified recurrence adds exactly one distinct Defect. Existing NORMAL HTTP journey reaches native final while retaining SUP authority.
- The current integration contract removes superseded online-only/pending-PM-stop descriptions. The chronological checkpoints in this record remain evidence of development, not current missing work.

Final original TRX, nonoverlapping identities only:

| Check | Actual outcome | Original evidence |
|---|---|---|
| Final API | 106 PASS /0 FAIL /0 SKIP | `artifacts/unified-flow/final-package3/api/api.trx` |
| Final unit | 198 PASS /0 FAIL /0 SKIP | `artifacts/unified-flow/final-package/unit/unit.trx` |
| Final SQL/schema/retention | 16 PASS /0 FAIL /0 SKIP | `artifacts/unified-flow/final-package/sql/sql.trx` |
| Reusable unchanged anonymous boundary | 341 PASS /0 FAIL /0 SKIP | `artifacts/unified-flow/source-matching/boundary/boundary.trx` |

These four original files contain 661 unique passing identities. This is focused local acceptance, not the complete API/SQL suites or full 9-API/10-SQL lane reconciliation. The 341 boundary cases are reused because the subsequent source-only changes introduce no route/security/authentication change; the two newly advertised source routes had already been executed in that original boundary run. Do not present this as remote CI.

Earlier final-package/api/api.trx contained 104 PASS/1 FAIL: the added recurrence assertion assumed every DECISION history entry contained an optional predecessor, including REQUEST_SUPPLEMENT. Corrected the assertion to find the exact real predecessor field while retaining its expected identity. The 105-pass interim run and individual recurrence/incident reruns are superseded by final 106 and are not added to its count. The initial quoted filter producing zero tests remains a failed verification attempt, not passing evidence. No TRX was edited or synthesized.

Final tooling: each original TRX passes Verify-TestResults; all observed names match the owning manifests, global duplicates and class/method assignment checks pass, qualified manifest names and all executed TRX definitions match their actual lane owners, and complete executed classes are compared as sets. Point class 23 actual names in API9, boundary 341 in API2; no expectation removed. Compiled discovery 267 API classes and 128 SQL classes /54 split methods. Current source evidence: 264 audited operations, 23050 excerpts against 287 distinct source files. No theory identity was invented. Format verification and working/cached diff checks pass.

Build/analyzer checks compiled affected production and test projects successfully with 0 build errors. Existing style/performance warnings remain (including CA1707/CA1861); none was suppressed to pass a gate. Final source/binary fingerprint covers 119 task C# files and 7 built assemblies and was checked unchanged after verification. Six additive unpublished migrations are unchanged from the verified schema checkpoint; Group 5 adds no migration. The owned SQL schema inventory is under artifacts/unified-flow/final-package/schema-inventory.json. Applied355 migration history was not edited.

Whole-package self-review 1: checked source/point/result independence, actual role/project/device/assignment authority, strict versions, real capture/VERIFIED bytes, original clock/window, late START/FINISH, replay, pending-parent protection, incident disposition and mutual native/point reservations. Closed source-only retention and explicit recurrence lineage gaps; finite signed incident got an actual HTTP regression. Physical device time remains UNCERTAIN by design; it is never relabeled verified.

Whole-package self-review 2: checked optional-wire compatibility, old V1/V2 canonical behavior, typed result/source receipts, append-only/unsafe downgrade guards and real schema/model/index/filter/trigger inventory, outbox/inbox/timeline privacy, retry counts, manifest identities and final staged scope. Corrected the recurrence test's mixed-history assumption, cleaned obsolete contract statements and verified final source/binary stability. These are two Codex self-review passes, not peer or external review. External ChatGPT/GitHub review: NOT REQUESTED.

All backend slices in the acceptance mapping are implemented and have the stated focused evidence. Remaining verification limits: actual Web/Android integration and camera/network UX, external AI/provider acceptance, full remote CI/lane reconciliation and production migration/rollout are NOT RUN. No physical UTC proof is claimed for an offline device assertion; mixed/unproven authority remains fail-closed. Recurrence on a confirmed point uses a new source/NORMAL workflow, not automatic reopening or duplicate FastTrack authority.

Group 5 stages only these completed task changes with explicit paths. Main checkout, the four initial WIP documents, FE/Mobile, persistent Android fixture stack and Ubuntu are preserved. No remote branch, server configuration, production data or volume changed.


## Pre-push checkpoint

Owner authorized execution of the agreed pre-push plan. Recorded 2026-12-20T10:02:20.559012+07:00. Fetched origin: develop and deploy both remain355e70daf2a347d752fe239c65403ea6c8379d02; the task has no remote delta to integrate. Only develop is the publication destination. Keep deploy/huy-review, main checkout, original WIP documents and Android/server resources unchanged.

- Source/index and all119 task C# files /7 assembly fingerprints still match the verified final implementation. Reuse the106 API,16 SQL and341 unaffected boundary checks; no business/API/SQL suite rerun was needed.
- Full unit suite:1544 PASS,0 FAIL,0 SKIP; original `artifacts/unified-flow/prepush/unit-final/unit.trx`, Verify-TestResults PASS. This supersedes the overlapping198-test focused unit set; do not add198 to1544. The first full-unit attempt had5 export failures because the new PowerShell process lacked the required Unicode font variable. Setting RG_TEST_UNICODE_FONT to the existing licensed DejaVuSans fixture resolved all5 without code/assertion changes.
- CI documentation/guidance/readiness checks PASS: Verify-P102Docs, Verify-AgentSetup, test_readiness(11), test_guidance(7), test_repository_readiness(4), verify_repository_readiness. Verify-CiWorkflow, Verify-TestResults.Tests and Verify-TestLanes.Tests(12 fixtures) PASS. These are local checks, not a remote CI result.
- All447 observed API identities and16 SQL identities match their manifests/actual TRX owners; global duplicate/assignment checks pass, with11 complete API-class sets and4 complete SQL-class sets compared. Full9/10-lane aggregate reconciliation remains NOT RUN.
- The already-started whole-solution format command returned0 but warned that MobileFixture references were not restored. It is not claimed as complete solution-wide format validation. Prior format verification on the task-owned C# paths remains valid; no source changed afterward. No broad restore or unrelated fixture change was introduced to mask that limitation.
- Final cached diff whitespace/scope review PASS. Commit only the126 task paths already staged, including this record. Four initial WIP documents remain outside the index.

Commit summary: add independent field-source/point execution, source matching/corrections, explicit original-window capability, real private evidence and finite signedV3 admission/replay; coordinate NORMAL members through native approvals/atomic assignments; retain notifications/history/retention and explicit new-damage lineage. Six additive unpublished migrations preserve old355 data/history and guard unsafe downgrade. Both implementation self-review passes and focused evidence are above. Public Web/Android acceptance, full new CI and production rollout remain unverified. No deploy/Ubuntu action is authorized here.


## CI follow-up — run50573471166, attempt1

Recorded 2026-12-20T10:26:42.350510+07:00. Original run https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/50573471166 completed/failure, branch develop, exact head_sha c8c387cf9de1c63d69ac3eab0b87e65e98099835. Read completed job/step metadata, raw API/Seeder logs and original artifacts for all9 API/10 SQL lanes plus unit. API9 was still running at the first diagnostic read; its original artifact was collected after completion, not replaced by a local result. No CI rerun/watch was used.

Actual failures:29 test results, plus the SQL4 Seeder entry-point step. API2/3/6/8/9 and SQL1/3/5/6/8/9/10 had test failures; SQL4 tests themselves passed but its Seeder step failed. API/SQL aggregate failures follow these dependencies. One original MinIO provider smoke NotExecuted in API4 is the gate's established optional skip, not a new failure or a changed skip policy.

Verified causes and scoped fixes:
1. Sandbox catalog still pinned210 tables and the355 schema signature/migration list. The6 new migrations intentionally add10 tables and extend offline binding metadata. A fresh fixture-owned migrated SQL database independently produced220 tables,33 migrations, signature EE9828FF6C666F4F22F0977A21EE49302A41A952E22775EA5665EA222F3F54A2, exactly the failing CI runtime signature; no old table/migration was removed. Updated only sandbox/seeds/v1/table-coverage.json's current exact schema pin and added honest NOT_COVERED classifications. Guard implementation, target ownership, pristine-data checks and strict schema comparisons are unchanged.
2. tools/RoadGuardSystem.Seeder/SeedCoverageCatalog.json lacked the10 new tables, causing the Development seed coverage test and CI Validate Seeder entry point to fail. Added producer/source/prerequisite assessment for every new table, derived from the existing SQL FK inventory. Generic seed still leaves point capability/execution/evidence/receipt and NORMAL reservation/dispatch rows empty; no fake signatures, grants, VERIFIED files, confirmations or committed steps were seeded.
3. H0RetentionMigrationTests retained the previous exact27-migration inventory; appended the6 actual current migrations, retaining the full explicit list, upgrade/round-trip/data preservation and model assertions.
4. SandboxOfflineRouteCatalogTests retained its historical264-operation ledger plus earlier explicit additions but lacked25 new point/NORMAL controller routes. Added those exact literal method/path pairs from current audited OpenAPI/controller routes; the historical ledger, count and all missing/unexpected/duplicate route assertions remain.
5. Sandbox runtime and SafetyResolutionMigrationTests still asserted210 current tables after migrating latest. Updated to220; sandbox also explicitly asserts all10 new tables. Safety's historical obligation/round-trip assertions remain.
6. Two SandboxSyntheticSeedTests timed out waiting for insert barriers because the initializer had already rejected the stale schema catalog before reaching the barrier. Both pass with the corrected catalog, without changing timeouts, barriers, assertions or production behavior.

Original failing test identities (raw ErrorInfo and stacks remain under ignored artifacts/ci-50573471166/all-failures.json):
- `RoadGuardSystem.ApiTests.Sandbox.SandboxNotificationConcurrencyTests.SuspendedRecipientCannotReplayCommittedReadWithExistingBearer`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxNotificationConcurrencyTests.EndedProjectMembershipCannotReplayReadOrExposeScopeWithExistingBearer`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxNotificationConcurrencyTests.TwoCurrentVersionWritersCommitOneReadAndRejectTheStaleWriter`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxProjectBoundaryTests.ProjectUpdateRequiresSupervisorAndPreservesDeniedTargets`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxProjectBoundaryTests.ProjectMembershipSeparatesAAndBAfterRealLogin`
- `RoadGuardSystem.ApiTests.Authentication.SandboxSyntheticActorTests.ActiveActorsAuthenticateAndSuspendedActorCannotCreateSession`
- `RoadGuardSystem.ApiTests.Cases.ReporterRepairProgressMigrationTests.PreviousMigrationPreservesLegacyPublicationAndMatchesSandboxCatalog`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxProjectReplayTests.CurrentVersionSucceedsThenStaleAndChangedReplayCannotMutateProject`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxOfflineRouteCatalogTests.LedgerExactlyMatchesCurrentControllerMethodRoutes`
- `RoadGuardSystem.ApiTests.Sandbox.SandboxNotificationBoundaryTests.RecipientPrivacyCurrentVersionReplayAndStaleVersionPreserveSqlEffects`
- `RoadGuardSystem.ApiTests.Repairs.SafetyResolutionMigrationTests.ImmediateUpgradePreservesLegacyObligationsWithoutInventingResolution`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.LostCommitAcknowledgementRetriesAgainstMatchingMarker`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.NonCooperatingWriterCannotEnterBetweenPristineCheckAndCommit`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.CanonicalBootstrapIsAcceptedWithoutChangingRolesOrConcurrencyStamps`
- `RoadGuardSystem.IntegrationTests.Seeding.SeederTests.DevelopmentSeed_PreservesSupportedProjectUpdate_AndAssessesEveryTable`
- `RoadGuardSystem.IntegrationTests.Retention.H0RetentionMigrationTests.Fresh_and_populated_Huy_upgrade_preserve_history_and_model_parity`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.ConcurrentInitializationCommitsOnceAndWrongBundleIsRefused`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.RuntimeSchemaAndExtendedPropertyRollbackGate`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.CancellationBeforeInsertLeavesPristineDatabaseAndNoMarker`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "normalized-name")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "null-stamp")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "inactive")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "empty-stamp")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "name")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.AlteredCanonicalBootstrapIsRejectedWithoutSeedDataOrReadyMarker(mutation: "missing")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.CompletedVersionPreservesDeveloperEdits`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.WrongTargetSchemaVersionAndNonPristineAreRefused(kind: "row", expected: "NonPristine")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.WrongTargetSchemaVersionAndNonPristineAreRefused(kind: "partial-role", expected: "NonPristine")`
- `RoadGuardSystem.IntegrationTests.Seeding.SandboxSyntheticSeedTests.WrongTargetSchemaVersionAndNonPristineAreRefused(kind: "version", expected: "VersionMismatch")`

Focused executed verification, original local TRX (no repeated totals):10 API in local/api/api.trx,1 additional SandboxNotificationBoundary test in local/notification/notification.trx,26 SQL in local/sql/sql.trx;37 unique PASS,0 FAIL,0 SKIP. This includes all affected sandbox scope/privacy/replay classes, both migration readers, Developer seed preservation/all-table coverage and all sandbox negative/transaction/barrier/rollback tests on owned isolated SQL. The earlier one-test schema probe overlaps the26 and is not added.

CI original identity reconciliation: all9 API lanes (1976 names) and10 SQL lanes (931 names) exactly match their current manifest expectedNames, including failed test outcomes. This proves identity sets only, not successful lane execution. No test identity changed in this patch, so neither manifest was edited. No TRX was edited/synthesized. Existing full-unit1544 success and unaffected point/API/domain/migration evidence remain applicable; no full API/SQL suite was repeated. Changed test projects and embedded Seeder catalog rebuilt successfully; scoped format verification and diff checks pass.

Self-review1: checked actual SQL schema against the intended6 migrations and retained all existing catalog/classification entries; kept new workflows unseeded and ownership/non-pristine/schema guards strict. Self-review2: checked complete route/migration sets, negative tests and barrier failures, no manifest/workflow/filter/skip/timeout change, and preserved four initial WIP files and Android/production resources. No external review claimed. This patch changes no business service/controller/entity/migration or public wire contract; new CI after push is not yet confirmed. deploy/Ubuntu are unchanged. Web/Mobile handoff is pinned to the final pushed SHA separately.
