# Tùng — signed FIELD visit and local Fast Track fixture

2026-12-06 update: [Signed FastTrack Hybrid and time diagnostics](SIGNED-FASTTRACK-HYBRID.md) defines the owner-approved path to PM ACCEPT. The original fixture below proves signed START admission only; it is not full-offline FT acceptance. Persistent fixture `Journey` now uses separate cases to verify Hybrid ACCEPT and full-signed rejection. FIELD behavior below is unchanged.

2026-12-06. Base `3cbf203d18265a60c149c88e0e9390e38f5868d0`; the commit containing this document must be built before retest. Source revision is not proof of the Docker image actually running. Inspect the app image revision/immutable ID on the test machine. Android's reported `6e5199f` is not verified here.

## FIELD fix; wire unchanged

The signed gate previously rejected every empty evidence list with `evidence_declaration_required`, even when online intake accepted a visit. The no-image exception now calls the same validation as online intake. It applies only to task mode **MEASURE_ONLY**, purpose **VERIFICATION/PRE_MEASUREMENT**, captureType **MEASUREMENT**, no measurements and no repair-claim fields. It does not apply to NORMAL/CONDITIONAL_FT/POST_REPAIR repair tasks.

These are the `fieldSubmission` fragments, not complete independently signed requests:

```json
{
  "originId": "<new client origin UUID>",
  "startOriginId": "<FIELD_START effectId>",
  "parentSubmissionId": null,
  "measurements": [], "evidence": [], "locationProof": null,
  "captureType": "MEASUREMENT", "repaired": null, "unrepairedReason": null,
  "deviceId": "<registered client device UUID>",
  "visitObservation": {
    "outcome": "DEFECT_NOT_OBSERVED",
    "occurredAt": "2026-12-06T02:00:00Z",
    "detail": "Đã kiểm phạm vi được giao, chưa quan sát thấy hư hỏng.",
    "inspectedArea": "Phạm vi đoạn đã được giao và kiểm tra"
  }
}
```

For an inaccessible site replace only the observation (use actual event time, not the example's timestamp):

```json
{
  "outcome": "SITE_INACCESSIBLE",
  "occurredAt": "2026-12-06T02:00:00Z",
  "detail": "Không thể tiếp cận hiện trường vì đường đang phong tỏa.",
  "inspectedArea": null
}
```

`detail` is nonblank, max 1000 characters; `inspectedArea` max 500, required/nonblank for DEFECT_NOT_OBSERVED and null/omitted for SITE_INACCESSIBLE. occurredAt must be present/nondefault; existing signed time validation remains authoritative. Mixed measurements, repair fields, unknown outcomes and invalid task purpose/mode do not qualify. Evidence supplied with an observation still goes through the ordinary hash/owner/scope/upload/VERIFIED checks.

### Signing, order and readback

Bearer Crew, current project membership and exact current task assignment. POST uses `Idempotency-Key` according to existing action conventions; do not send Web CSRF instead of Bearer for mobile. Online actions require their current task If-Match; signed operations carry snapshot/task/assignment/version and retain their original signed values.

1. `POST /api/v1/projects/{projectId}/offline/devices`: register public keys; response id is deviceRegistrationId, distinct from deviceId.
2. `POST .../offline/snapshots` with deviceRegistrationId/taskId: pin the actual task/assignment/version. Retain the downloaded policy and clock data required by the chosen operation.
3. Create FIELD_START and FIELD_SUBMISSION, submission `startOriginId = start.effectId`, dependencies `[start.originId]`. Use `OfflineWorkflowEngine.FieldCoreHash`, `Describe`, `CanonicalManifest` and `OfflinePackageAuthentication.SignClaim`; retain the exact batch, signed core and key securely. The observation is already included in the signed hash. Do not hash arbitrary JSON, change property order, recompute the payload after staging, or put server admission IDs into signed core.
4. `POST .../offline/sync` with sourceBatchId/deviceRegistrationId/operations/signature as in the existing `OfflineSignedBatchInput`. See executable example `H5OfflinePositiveHttpTests.VisitObservation.cs` and [the upload protocol](OFFLINE-ADMISSION-UPLOAD-RESUME.md). Existing handover/import still needs the original package, grant and recipient endorsement.
5. HTTP 200 is batch transport status: inspect each item. A successful observation has `durableAcknowledgment: true`, admission `COMMITTED`, captures `[]`. Do not upload placeholder images or wait for verification of nonexistent captures. Uncommitted dependencies still block the operation; empty captures do not bypass them.
6. `GET .../offline/origins/{originId}` or `GET .../offline/batches/{serverBatchId}` discovers durable results under current rights. Retry the identical signed batch after lost response, not a new origin/body. New Crew session can read its authorized receipt.
7. `GET /api/v1/projects/{projectId}/field-inspection-tasks/{taskId}/submissions/{submissionId}` returns the saved observation. Readiness stays `INCOMPLETE`, including the observation outcome and other applicable missingReasons. PM CONFIRM/NO_DEFECT stays blocked (`409 field_result_insufficient`); PM can SUPPLEMENT through `POST .../{taskId}/reviews` with submissionId/decision/reason and current task If-Match. A supplement creates a new revision/parent link, never overwrites the old visit or closes the Case/Defect automatically.

Normal image-free FIELD without an observation remains rejected (`evidence_declaration_required`, item not durable). Invalid observation shape returns `400 validation_error`. Do not treat rejected/stale/conflict/waiting items as durable success. Existing signature, snapshot, authority and evidence error contracts are unchanged.

## Fast Track: sources and reproducible Docker harness

**Persistent Android follow-up:** use [the persistent fixture guide](../mobile-signed/README.md) and `scripts/Mobile-SignedFixture.ps1`. The Testcontainers harness below remains useful for regression, but is no longer the only supplied option. Persistent Start/AddCases/Smoke/Status/Cleanup operate a separate owned Compose project and retain API/data for Android after the command exits. No existing local stack is reset.

Run from the repository with Docker Desktop Linux containers, .NET 8 runtime/compatible SDK, SQL Server test image available and a locally approved MinIO image:

```powershell
./scripts/Test-SignedFieldAndFastTrack.ps1 -MinioImage '<approved disposable MinIO image>' -ResultsPath '<new directory outside repo>'
```

The command creates only Testcontainers-owned SQL/MinIO and a generated database, runs the production HTTP pipeline in **in-process TestServer**, then disposes those owned resources. It does not reuse or reset the app's Docker database. It is an executable backend fixture, **not a persistent Kestrel/Android endpoint** and not Android acceptance. Rerun creates fresh isolated IDs, not duplicate objects in a shared database. Do not copy its synthetic sources into a live database.

Producers:

| Prerequisite | Producer and evidence |
|---|---|
| Actors/memberships/road/segment set/Reporter source lineage | `H5OfflinePositiveHttpTests.SeedAsync`; explicitly bootstrapped SQL foundation, not real-world survey evidence |
| Policy draft/publish, formal obligation, FT item/assignment, accepted task and first FIELD start | `ND01OriginalWindowFixture.Prepare`, production repositories; no guard mock, current IDs/versions read back |
| BEFORE image and handover PDF | `ND01OriginalWindowHttpTests.UploadVerified`: HTTP upload → part URL → actual MinIO PUT → complete → real verifier → VERIFIED; no fabricated verified row in this HTTP fixture |
| Handover and active WARRANTY | Local domain bootstrap retaining project/road/document/date bindings. Synthetic local PDF is explicitly identified, not an authentic acceptance certificate. No existing TEST_ONLY source or mapping is relabelled |
| Coverage | GET current road-coverage scope/source/aggregate versions, Supervisor HTTP POST confirmation; a deliberate stale handoverVersion must return 409 coverage_source_stale before valid confirmation |
| Assessment and eligibility | Production repair repository checks real saved local facts; eligibility must have no missingReasons |
| Device/snapshot/key/batch | Prepare creates local key/registration and production snapshot. Keys never go to tracked docs; signed REPAIR_EXECUTION_START traverses actual HTTP admission/execution. Restarted app-host case and identical retry assert one start and one durable result |

The local mapping wire `REAL_SOURCE` tests source-linked execution guards with **controlled synthetic inputs**; it is not a certification of external document authenticity. TEST_ONLY remains non-executable. There is no production bypass, flag rewrite or conversion of TEST_ONLY history. Use actual authorized handover + warranty/maintenance records when preparing the app's own reusable demo environment; this harness does not provision that environment.

The signed execution fixture retains `timeProvenance: UNCERTAIN` and a null independently verified original timestamp. A committed start does not certify the device clock or extend the authorization window. Controlled-TimeProvider SQL tests cover expiry without sleeping or changing the host clock.

### Diagnosing coverage_source_stale

`RoadCoverageRepository.ConfirmAsync` emits the same code for distinct conditions:

- First comparison: handover/source missing or the requested source version differs from `RoadCoverageResolver.Source` now.
- Transaction re-read: source fails the stricter source resolver. A MAINTENANCE_BASIS file must be verified PDF, target the project itself, and have matching upload/scope purpose MAINTENANCE_BASIS (or explicit TEST_ONLY test coverage). A generic DOCUMENT file ID is not a maintenance basis.

GET `road-coverage` again after upload/verification/attach or warranty updates; use matching `sources[].kind/id/version`, selected `scopes[].scopeHash`, current aggregate ETag and correct effective dates. Handover source ID is document ID; warranty ID is warranty ID; maintenance source ID is file ID. They are not interchangeable. Do not substitute a document version for aggregate If-Match.

Other guards remain distinct: `synthetic_source_cannot_activate`, `scope_stale`, `warranty_scope_time_mismatch`, aggregate concurrency conflicts and eligibility missingReasons. Source changes after confirmation make eligibility `SOURCE_STALE`, not a right to rewrite pinned versions in place. No request/correlation from Tùng's failed confirmation was supplied, so its exact branch is **UNKNOWN**; the stale-version branch is independently reproduced in this fixture. Do not diagnose that external request solely from the shared code string.

## Verification record

Executed on the final production diff, 2026-12-06:

| Run | Result | Scope/overlap |
|---|---|---|
| Initial signed observations | 2 PASS / 0 FAIL / 0 SKIP | Both outcomes; subsequently included below |
| Initial real-MinIO FT | 2 PASS / 0 FAIL / 0 SKIP | Subsequently included below |
| Focused API | 13 PASS / 0 FAIL / 0 SKIP | H5OfflinePositiveHttpTests, ND01OriginalWindowHttpTests, LD07RoadCoverageHttpTests, H5OfflineHttpAdmissionTests |
| Final changed API cases | 4 PASS / 0 FAIL / 0 SKIP | Re-ran the two observation cases after adding dependency/evidence negatives and the two FT cases after adding GET receipt assertions; overlaps focused API, not four extra distinct tests |
| Focused SQL | 97 PASS / 0 FAIL / 0 SKIP | H3FieldInspectionWorkflowSqlTests, H5OfflineCanonicalRegistrySqlTests, ND01OriginalWindowSqlTests; includes authority, bindings, reuse, rollback, TEST_ONLY/stale/missing coverage and policy guards, controlled-clock expiry tests |
| Focused unit | 149 PASS / 0 FAIL / 0 SKIP | H5Offline classes and H4RepairTaskFactoryTests, including purpose/task-mode guards and legacy/current canonical hashes |

TRX gates passed separately for focused API, final delta, SQL and unit. API discovery: all **1844** actual compiled xUnit display identities match manifest expectedNames, no missing/unexpected/duplicate entries; exactly two new theory identities added to lane 9. SQL discovery passes (120 classes, 51 separately assigned methods), SQL manifest unchanged. This is discovery plus focused TRX verification, **not execution/reconciliation of all nine API lanes**.

API build/analyzer succeeds; the final incremental build reports 0 warnings / 0 errors. Earlier test compilation reports existing analyzer warnings elsewhere in the repository. Changed C# files pass whitespace format verification; `git diff --check` passes. The wrapper script passes PowerShell AST parsing; its underlying dotnet-test scopes have been executed as above. The wrapper itself was not used to produce an additional separate result set. Evidence TRX/logs are stored outside Git and can be provided separately without credentials.

No migration, OpenAPI schema/security change, new route or production configuration change. No Ubuntu action. No Android/UI acceptance or full CI claim. Testcontainers SQL and MinIO are real dependencies; TestServer is in-process HTTP, fixture business documents/geometry are synthetic.

## Persistent fixture + CI repair follow-up

The same worktree continued from `4a3b124e81d13684be07cd2a6a73dc2f7f648651`. This follow-up supplies **persistent Docker Kestrel HTTP**, in addition to the earlier in-process tests. See [complete Start/AddCases/Smoke/Status/Cleanup instructions](../mobile-signed/README.md). No new production behavior, public contract or migration is introduced.

### CI diagnosis, exact evidence

Run [#531 / 47615370012](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47615370012), attempt **1**, head SHA **4a3b124e81d13684be07cd2a6a73dc2f7f648651**, completed/failure:

| Failure | Evidence / cause / correction |
|---|---|
| API lane 3, [job 145974177516](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47615370012/job/145974177516), Run API tests | Original [artifact 15973665987](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47615370012/artifacts/15973665987): 180 pass / 1 fail. `ManualSwaggerContractTests.ProductionInventoryAndEvidenceExcerptsMatchCurrentSource`, line 1045, expected the old full `FieldInspectionWorkflowRepository.Intake.cs` text, first exposed by SWG-041. The validator extraction changed that source. Updated seven exact evidence copies (SWG-041/043/044/045/051/055/056); inventory and exact-source assertions remain unchanged. No business/security fix or identity change was needed. |
| API aggregate, [job 145975851720](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47615370012/job/145975851720) | Log stops at `Verify-TestLanes.ps1:11`, `api matrix result was failure`; it fails on the child lane, before identity checking. Not evidence of a manifest mismatch. |

All nine original API TRX were downloaded and read without editing: **1842 PASS / 1 FAIL / 1 SKIP**. Skip: `RoadGuardSystem.ApiTests.Files.UploadApiTests.UploadEndpoints_CompleteMultipartUploadAgainstConfiguredMinio`, explicitly optional when `ROADGUARD_MINIO_SMOKE != 1`, already allowed by the unchanged gate. Unit, source contracts, all ten SQL lanes and SQL aggregate succeeded in that run. No workflow, allow-skip list or gate was changed.

Local CI checks on the corrected source evidence:

- Full `ManualSwaggerContractTests`: **41 PASS**, included in the later lane; not 41 extra unique tests.
- Corrected lane 3 through `Invoke-ApiLane.ps1`, real SQL/MinIO and configured licensed Unicode font: **181 PASS / 0 FAIL / 0 SKIP**. The first local lane attempt had two export failures because `RG_TEST_UNICODE_FONT` was missing (`InvalidOperationException: A licensed Unicode font is required`); setting the existing test dependency resolved them without production/assertion changes. An interrupted font-enabled attempt yielded no completed TRX and is not counted as PASS.
- `Verify-ApiLanes.ps1` passes against **eight unchanged original GitHub TRX + the completed local lane-3 TRX**: 1844 exact unique identities, 1843 passed and the existing optional skip. Copy hashes were checked. This is local mixed-evidence reconciliation, **not a new all-lane execution or proof that new GitHub CI passed**.
- No tests were added/renamed in the API assembly in this follow-up, and no OpenAPI operation/security changed; `api-lanes.json` and SQL manifest remain unchanged.

### Persistent HTTP verification and limits

The owned local stack uses host API `http://127.0.0.1:18194/api/v1`, Android Emulator API `http://10.0.2.2:18194/api/v1` and signed MinIO authority `http://10.0.2.2:19194`. These are **local machine addresses**, not Ubuntu or an Internet endpoint. Another developer runs Start on their own machine to obtain their own IDs/private accounts; no shared machine path or credentials are required.

The initial prepare used real HTTP for six unmodified signed URL PUTs, ETag/complete and worker VERIFIED, including Reporter photos, BEFORE evidence, handover PDF and MAINTENANCE_BASIS. The storage socket probe preserves the signed authority/path/query and reaches the host-published port through Docker's host alias. It does not validate Android networking by itself.

The initial three tasks remain reserved for the app: two MEASURE_ONLY tasks accepted, and one CONDITIONAL_FT task with first FIELD start, READY assessment and eligibility missingReasons `[]`; repair execution has not been started on that initial item. A separate `smoke-online-001` set was created and consumed over Kestrel HTTP: both image-free signed observation batches and signed Fast Track REPAIR_EXECUTION_START returned 200/durable acknowledgment; the same signed payload was replayed and GET origin read back a durable receipt. SQL checks assert exactly one durable result per origin and one FT execution-start. Observations remain INCOMPLETE/Submitted. This verifies signed **start**, not the entire repair finish/PM/final-confirmation journey.

Start was rerun against the same persistent volumes and reused existing IDs/credentials without reset. Adding the second case set exposed a fixture bug (`409 handover_document_exists`): the tool now reuses exactly its journal-produced handover file/source rather than trying to create another project document; no guard, existing mapping or source record was changed. Additional sets have disjoint exact road scopes and independent obligations/items; use them after a positive consumes state or its original window expires.

Private-init tooling tests: **5/5 pass** (idempotent state, partial-state refusal, owner/endpoint mismatch, invalid authority/port and missing credentials). Docker cleanup test passes conflicting-owner refusal before deletion, preservation of unrelated resources, owned-only deletion and repeat cleanup. API/CI Compose/source-guidance gates, build/analyzer, changed-file format and diff checks are recorded with the final delivery. No full API/SQL local suite was repeated for this tooling/evidence-only follow-up.

`AddCases android-round-002` also completed through HTTP with READY assessment and coverage confirmation, reusing the exact owned handover. Thus the persistent DB retains **nine tasks in three sets**: six reserved for Android (`initial`, `android-round-002`) and three consumed by the separate CLI signed smoke. AddCases replay and Status readback preserve the original task IDs and do not generate another set. Runtime build evidence records the parent source SHA plus a fingerprint of the actual final API/tool/build inputs; source HEAD and image labels must not be conflated when testing an uncommitted build. The script checks the running image labels/fingerprint before declaring a subsequent action valid.

Final tool/API image build succeeds with analyzers; a clean tool build retains the allowed CA1861 array-allocation warning and no errors. Changed-tool `dotnet format --verify-no-changes --no-restore` succeeds. Docker Compose/environment verification, CI workflow verification and agent guidance verification pass; the complete exact-source scan checks **2522 distinct excerpts**, none stale. No test filter/gate/skip-list was changed. Local evidence is retained outside Git, including raw original artifacts and separately labelled mixed reconciliation.

The manifest exposes IDs/current versions/roles/status and sanitized HTTP evidence only. Random passwords remain in a separate local private accounts file; SQL/storage secrets and CLI private key remain in owned private volumes. App private keys are generated and retained by the app; fresh app device registration/snapshot is required. Synthetic PDFs explicitly identify themselves; local wire REAL_SOURCE coverage only exercises source-linked guards under controlled synthetic input, never promotes TEST_ONLY or certifies a real-world document. No production data or configuration changed.

No Android device/emulator app was available for acceptance. No Android/UI/Funnel/Ubuntu or real-world repair acceptance is claimed. On GitHub, push triggers CI normally; **Đã push; chưa xác nhận CI mới** until a later explicit check of the new SHA.

### Formatting CI correction after 2e092e68

Both [develop run 47619453358](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47619453358) and [deploy run 47619958158](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47619958158) failed on exact SHA `2e092e68202500a72e13ef8a0649cbd4b399bef7`, attempt 1. The sole failing job was Verify source contracts → `dotnet format --verify-no-changes --no-restore`: 33 WHITESPACE diagnostics across the tool's Fixture.Prepare.cs, Fixture.Smoke.cs and Program.cs. Unit, all nine API lanes, ten SQL lanes and both aggregate jobs succeeded. This was not another Swagger assertion, fixture-business failure or manifest identity error.

The correction applies the standard C# formatter only. Roslyn confirms identical ordered token kind/text sequences, including string literals and serialized property order. Direct tool-project formatting and the complete unfiltered solution format command now exit 0; tool build/analyzers succeed with zero errors and existing allowed warnings. Nine unmodified original API TRX from develop run 47619453358 reconcile locally: 1844 unique identities, 1843 passed and one existing whitelisted configured-MinIO skip. No API/SQL tests were rerun unnecessarily and no execution counts are added to prior results.

No API contract, signed hash/canonicalization, ownership/cleanup rule, production guard, migration, test identity, workflow or gate changed. The Android fixture stack and its unconsumed app data were not touched, restarted, rebuilt or reset. Existing local image labels/fingerprints remain the previously verified build; a new source commit is not a claim that any runtime was updated. FE has no new integration work from this formatting-only correction. Repository workflow still runs CI only on deploy push; external automation/webhooks remain unverified. The release is not server deployment authorization.

The existing app can continue using the running API and saved manifest. Formatting changes the byte-based source fingerprint, so running fixture commands from the new checkout against the old fixture image correctly requests an explicit Start/build synchronization. That guard is retained; no such synchronization is performed in this CI repair, and no app cases are consumed.
