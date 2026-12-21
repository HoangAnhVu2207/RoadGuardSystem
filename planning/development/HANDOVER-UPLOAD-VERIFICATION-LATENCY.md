# Handover upload verification latency

ASSIGNED by owner 13/12/2026 in the attached request. Writer: Codex, branch `codex/handover-upload-latency`, worktree `D:/RG-local-cors`; initial source tree clean. HEAD/origin/develop/origin/deploy baseline `d6bfe1626ce2ba1a934a32db5a8737c14b1506f0`; fetch found no remote delta. Main `huy-review` CaseReportDetails/reporter/upload/docs WIP, Mobile package-lock and the persistent Android fixture are reserved and untouched.

## Goal and sources

Reduce queue delay after durable complete without changing upload verification, authorization or project admission. Inspect `UploadsController` → `UploadService` → `UploadPersistenceService` / `IdempotencyOperationService` / `MinioUploadObjectStorage`, `UploadVerificationWorker`, `UploadVerificationRound`, and existing upload/recovery/staging tests. Product upload/evidence boundaries: `docs/product/data-and-quality.md` and confirmed decision 38. No business requirement change.

`CURRENT_VERIFIED` source at base: worker executes once immediately, then one candidate per 30-second PeriodicTimer tick. Round retains the initial candidate list; unexpected VerifyAsync exception leaves its index unchanged. Complete only commits VERIFYING + parts + audit + durable receipt; multipart assembly/read/checksum occurs in the verifier. MinIO reads the complete object and verifies size/SHA-256/MIME. VerifyAsync uses rowversion conflict handling, not a distributed claim/lease; no new parallel verifier is planned.

FE source read-only: `D:/DO_AN/FE_Drone_Web`, branch `feature/roadguard-ui-performance`, HEAD `543c33f2ccb66d91610622dbf12c34345da11ec8`, clean. `src/api/services/handoverUploadService.ts` uses signed PUT with Content-Type, then complete, GET session every 1,500 ms for 40 attempts, accepts only VERIFIED and passes verified ETag/fileId into project creation. Second checkout `D:/DO_AN/roadguard-frontend` main `44d819e756c00c66868a6beeefe2d75d0d6ab746` inspected only for source identification. `UNKNOWN`: the deployed FE binary and the reported live request timeline; no SSH/browser/production requests in this assignment.

## Behavior, ownership and verification plan

- Reserve upload worker/round, optional process-local wake signal + DI and post-commit notification, focused API/unit/SQL tests, affected source evidence, exact lane manifest additions, this spec and one FE handoff. No other writer or subagent. No broker/dependency/schema/migration, HTTP route/DTO/error/OpenAPI change is intended.
- First run a baseline on real Kestrel TCP, fixture-owned SQL and MinIO with synthetic PDF/video; repeat the same workloads after the change. Record intent, URL, PUT, complete, first verifier storage request, VERIFIED readback, correlationId/fileId/uploadId. A controlled storage gateway can delay/fail requests while successful verification still reads the real private MinIO object; label fault injection separately.
- Workloads: repeated idle 64 KiB PDF, queued PDFs, PDF arriving during a larger video read, invalid/transient storage candidate with a valid follower, cancellation/restart and same-key complete replay. Keep all credentials/signed URIs in process memory; no request logging of storage queries, token/cookie or document contents.
- Preferred optimization: notify only after idempotency transaction returns committed success/replay, bounded coalescing signal, durable DB rediscovery at startup + fallback polling, sequential bounded batches with refreshed candidates, backoff per failed candidate. No HTTP checksum blocking, background scoped-service capture or optimistic VERIFIED state.
- Preserve current size/SHA-256/MIME/object identity and replacement publication, authority, idempotency, cancellation, recovery, rowversion and project VERIFIED guard. Prove current-authority replay, no notification from failed commits and no duplicate terminal effect with competing verifier scopes using focused SQL tests. No concurrency increase without claim/lease evidence.
- Build/analyzer/format/diff checks, focused worker/signal/round tests, upload/staging/recovery API/SQL regressions and source evidence/discovery/lane reconciliation as affected. Reuse unchanged business evidence; do not run full CI locally or weaken gates. Two actual self-review passes and final revision evidence to be appended.
- Push only origin/develop after checks, fetch-verify. No deploy/huy-review push, SSH, server/config/data change, FE/Mobile edit or Android fixture reset. No post-push CI watch/rerun. HTTP fixture is not Web/Android acceptance; live root cause remains UNKNOWN without live correlation.

## Implementation and measured results

`CURRENT_VERIFIED` in the task worktree, 13/12/2026 (Asia/Ho_Chi_Minh):

- `IUploadVerificationSignal` / `UploadVerificationSignal`: bounded capacity-one coalescing channel, nonblocking Notify, awaited cancellation-safe wait with 30-second fallback. No fire-and-forget work or scoped capture.
- `UploadPersistenceService.CompleteAsync`: notify only after ExecuteAsync returns durable success/authorized replay and decoded VERIFYING view. Atomic mutation/audit/receipt and current authority checks are unchanged. Keep the existing offline-admission constructor and chain a new seven-argument DI constructor through it, preserving offline guards.
- `UploadVerificationWorker` / `UploadVerificationRound`: one verification at a time, at most 20 attempts or approximately 2 seconds before candidate rediscovery/yield; advance before awaiting; 30-second per-candidate cooldown for retryable/conflict/exception outcomes. Discovery/DI failures wait for hint/fallback. Poison candidates do not force a whole-worker pause that would keep retrying the same first batch.
- Cooldown state is pruned against current VERIFYING IDs. Candidate queries still enumerate current VERIFYING IDs; this is not a paged/leased distributed queue. No concurrency increase, lease, broker, dependency or migration. A single large storage request can exceed the batch budget and delay following PDFs; multiple API instances can repeat expensive reads before one terminal rowversion write wins.
- HTTP routes/DTOs/errors/OpenAPI security and schema unchanged. Only one stale active CompleteAsync excerpt in `tests/RoadGuardSystem.ApiTests/Contracts/swagger-source-expectations.json` was updated. All 2,526 unique active excerpts match source. No historical checkpoint, schema inventory or snapshot was regenerated.

### Real dependency measurements

Baseline production source is the base commit. Its immutable API DLL SHA-256 was `29418c1552ef0d2b4d226042af2e7ccd732d1016b84044e626e3dede8122ef2b`. Baseline production DLLs were preserved while compiling the TCP harness; child restarts used those same preserved DLLs. Corrected baseline: `artifacts/handover-latency-20261213/baseline-corrected.trx` and `baseline-corrected.json`.

Optimized API DLL SHA-256: `174f0742add23d47204c9cb720f487090acd33b44d8c05cba5999ca75d454f1f`; repositories `096fb71a935b1f78c3c75920dbbf74c517b1909d318757b28e58c973fe090536`; services `4cac28821c9834ad429e342349f0c9991cace87927b3370178aee30e31ca113a`. Measured by `tcp-final/optimized-confirmed.trx` and `optimized-confirmed.json`. A subsequent solution build confirmed these production binaries unchanged; API checks were repeated after formatting; the final TCP fixture also synchronizes its fault-control state.

Both runs use real loopback Kestrel/TCP, owned SQL Server `2019-CU18-ubuntu-20.04`, private MinIO image `sha256:de57c89de3f918c48f803a3b721ada93240b42d30d09a0179ed91f7d4ce79d28`, synthetic 65,536-byte PDFs and 16 MiB MP4. Only test-owned API processes, containers/databases and temporary files/key directories are disposed. A TCP dependency gateway preserves S3 signed Host/path/query/content headers, forwards real object operations, and injects the stated 503 / 3-second GET gate. Client signed PUT goes directly to the unchanged owned MinIO URL.

The start marker is the first verifier storage operation (CompleteMultipart POST with uploadId or object GET), after worker SQL reads, not exact worker entry. Terminal is a test GET at 50 ms probe intervals, not an exact DB commit timestamp. Start-to-terminal includes assembly/read/hash/MIME/size validation, SQL persistence and observer overhead. Recovery rows also include failed attempts/backoff or restart; they are not pure hash timings. No timestamps were clamped. This is a small local comparison, not production p95/SLA or Internet/browser throughput. Earlier instrumentation mistakenly included initiation; that first run's start markers are excluded entirely from this table.

| Idle 64 KiB PDF, median of 3 | Baseline (ms) | Optimized (ms) |
|---|---:|---:|
| IntentMs | 26.82 | 19.32 |
| PartUrlsMs | 139.76 | 125.06 |
| PutMs | 9.69 | 7.25 |
| CompleteMs | 25.62 | 33.73 |
| CompleteToStorageStartMs | 29744.04 | 6.67 |
| StorageStartToObservedTerminalMs | 47.11 | 61.93 |
| CompleteToTerminalMs | 29793.12 | 72.85 |

| Workload | Baseline ACK to verifier storage (ms) | Optimized ACK to verifier storage (ms) | Baseline ACK to terminal read (ms) | Optimized ACK to terminal read (ms) |
|---|---:|---:|---:|---:|
| idle-pdf-64KiB-0 | 27844.0 | 25.0 | 27891.2 | 74.5 |
| idle-pdf-64KiB-1 | 29755.4 | 3.9 | 29793.1 | 72.8 |
| idle-pdf-64KiB-2 | 29744.0 | 6.7 | 29802.9 | 68.6 |
| queued-pdf-0 | 29156.1 | 3.8 | 29167.6 | 82.9 |
| queued-pdf-1 | 59140.2 | 3.6 | 59172.9 | 62.3 |
| queued-pdf-2 | 89116.5 | 3.5 | 89182.1 | 38.9 |
| queued-pdf-3 | 119104.6 | 3.2 | 119127.9 | 20.7 |
| checksum-mismatch | 29709.6 | 3.6 | 29765.2 | 29.3 |
| valid-after-checksum-error | 59697.1 | 3.3 | 59763.2 | 74.4 |
| storage-503-then-recovery | 29669.7 | 3.5 | 89665.8 | 30853.2 |
| valid-after-storage-503 | 59653.1 | 754.8 | 59717.6 | 787.0 |
| video-16MiB-controlled-3s-read | 29501.8 | 4.2 | 34238.5 | 3332.4 |
| pdf-arrives-during-video | 28337.1 | 3091.3 | 28378.5 | 3163.2 |
| cancelled-read-restart-and-complete-replay | 29750.2 | 2.9 | 32887.8 | 3250.9 |

The dominant measured change is queue wait, not upload bandwidth or relaxed verification. Healthy small PDFs no longer wait for one 30-second tick each. The PDF arriving while a video GET is deliberately held still waits behind that read (~3.16 seconds here). The 503 candidate remains VERIFYING during backoff; a healthy follower proceeds, and the recovered file eventually verifies.

Safe correlation example, optimized first idle PDF: upload `fddeac23-4a53-4a6f-8109-5b5b8b1ff996`, file `ae3a2ff3-2513-41db-9385-0244defc6af1`, correlation `1253a6f3-7356-4adb-baa4-1ab529a07fc2`. Complete per-workload IDs and phase durations are in the local JSON/TRX artifacts. No signed query, credential, document body or token is included in this handoff.

### Focused verification

Final executed checks (count each identity once; baseline/earlier attempts are not added):

| Scope | Result | Actual TRX / command filter |
|---|---|---|
| Unit Files (including five scheduler/signal tests) | 22 passed | `unit-final/files.trx`; FullyQualifiedName~RoadGuardSystem.UnitTests.Files |
| Real TCP/SQL/MinIO, 14 upload scenarios | 1 passed | `tcp-final/optimized-confirmed.trx`; FullyQualifiedName~UploadVerificationTcpTests |
| API/source evidence/upload/staging/recovery/composition + 3 worker tests | 85 passed, 1 existing optional smoke skip | `api-final/api-final.trx`; UploadApiTests, ProjectHandoverStagingHttpTests, MultipartRecoveryHttpTests, UploadWorkerCompositionTests, UploadVerificationWorkerTests, ManualSwaggerContractTests |
| SQL/upload/competing verifiers/rollback/storage recovery | 36 passed | `sql-final/sql-final.trx`; UploadPersistenceSqlTests, Anh01StorageRecoveryTests, PrivateMultipartRetrySqlTests, MultipartRecoveryStateSqlTests |

Total distinct focused identities: 144 passed, 0 failed, 1 existing optional configured-external-MinIO smoke skipped. The owned MinIO TCP flow and existing owned MinIO upload test actually executed. No new skip, relaxed assertion, timeout increase or workflow/gate change.

TCP assertions include valid real upload/project creation, wrong checksum -> FAILED followed by valid -> VERIFIED, 503 -> durable VERIFYING -> recovery, PDF behind gated video, project rejection while VERIFYING (`409 handover_file_not_ready`), cancellation during object read, immediate restart discovery and byte-identical same-key complete replay with one request audit/receipt/file. SQL assertions prove durable state/audit/receipt visible from a separate context at Notify, no signal/receipt/partial state on rollback, stale-version rejection, idempotency replay/conflict and one winning terminal outcome across separate verifier scopes. Existing recovery HTTP checks cover current authority/cancellation/replay and upload roles.

Build/analyzer: affected API, integration and unit projects; final `dotnet build RoadGuardSystem.slnx --no-restore` succeeded with 0 errors and repository-allowed existing warnings (no diagnostics for the new scheduling/fixture files). Scoped `dotnet format --verify-no-changes --no-restore --include <changed C# files>` and `git diff --check` passed. No schema/migration change; integrated model/snapshot composition test remains passing.

TRX gates use `tests/CI/Verify-TestResults.ps1` on each disjoint final results directory (only the configured existing MinIO smoke skip is allowed). Compiled `Verify-LaneDiscovery.ps1` and `Verify-SqlLaneDiscovery.ps1` passed: 264 API classes; 126 SQL classes + 54 split methods. API manifest additions: three actual worker Fact display names in lane 1, one actual TCP Fact in MinIO-enabled lane 4. SQL lane 8 adds two actual rollback/competing-verifier Fact names. Names came from executed TRX, not hand-built theory strings.

Base CI artifact provenance: [run 49004101652](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/49004101652), develop, attempt 1, exact head `d6bfe1626ce2ba1a934a32db5a8737c14b1506f0`, conclusion success. Downloaded 9 API + 10 SQL original TRX; official Verify-ApiLanes/Verify-SqlLanes with the base manifests passed 1,917 / 920 identities. Current identity inventory was reconciled against those immutable base identities plus actually passed local additions: exactly 1,921 API / 922 SQL, no missing/extra/duplicate identities. This mixed evidence is an identity inventory check, not a full new suite or CI run. No TRX was modified/generated to fake execution. No new CI was polled/watched/rerun.

Earlier scaffolding probes failed before a usable baseline (Docker unavailable, missing child host options, default password-hash format mismatch, gateway dropping a signed Content-Type). The first optimized probe exposed constructor ambiguity. Those issues were fixed; failed probes are not counted as passing checks or used as baseline latency evidence.

### Two self-review passes

1. Correctness/acceptance: reviewed durability, shared post-commit path, replay authority, shutdown/lost hint, rowversion and batch fairness. Found and fixed >one-batch poison starvation and the collision with the existing six-argument offline-admission constructor; added actual-worker and DI regression tests. SQL rollback and separate-context commit observation passed. No guard, VERIFIED boundary, replacement publication, signed protocol or historical data policy changed.
2. Delivery/interface/safety: reread the final diff, checked API/FE status contract, source excerpts, exact manifest ownership, redaction and owned cleanup boundaries, source/binary hashes and disjoint counts. Kept main/Mobile/FE worktrees and Android fixture untouched; no production call or branch deployment. External review: NOT REQUESTED; Web/Android/production acceptance: UNKNOWN. Only the assigned files are staged for the owner's requested normal develop push.

### Handoff and release

[FE handoff](../../deploy/fe-handoff/HANDOVER-UPLOAD-VERIFICATION-LATENCY.md) explains polling detection delay and the 202/VERIFYING/VERIFIED distinction. FE's 1,500 ms interval can add roughly one interval plus HTTP/render time; actual browser detection was not measured. Production binary/root cause and deployed FE remain unverified. Large-file sequential head-of-line delay and 30-second fallback/backoff remain explicit limits. No migration or config change is needed for this code; any later server release is a separate authorized task.

Delivery target: normal push of the resulting commit to origin/develop only, then fetch full-SHA verification. Develop/deploy at assignment start were both the base SHA; deploy must remain unchanged. Final pushed SHA is reported in the delivery message/Git history rather than a self-referential commit field in this file.
