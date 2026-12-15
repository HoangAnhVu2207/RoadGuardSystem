# Handover PDF: verification queue latency

Updated 13/12/2026 (Asia/Ho_Chi_Minh). Scope: backend code and isolated HTTP/SQL/MinIO checks. Production and browser behavior are **UNKNOWN** in this task; no server access or rollout.

## Flow and cause

`CURRENT_VERIFIED` at baseline `d6bfe1626ce2ba1a934a32db5a8737c14b1506f0`:

1. Supervisor calls `POST /api/v1/projects/handover-upload-intents`.
2. Client obtains part URLs, then PUTs bytes directly to the original signed storage URL with the required Content-Type. Do not send API cookies/Bearer/CSRF to storage or alter the signed URI.
3. `POST /api/v1/uploads/{uploadId}/complete` commits parts, VERIFYING, audit and the idempotency receipt. Its 202 is an acknowledgement, **not VERIFIED**.
4. Worker assembles the private object, reads and hashes it, checks exact size, SHA-256, MIME and admission policy, then persists terminal status. Project creation still requires the owner's eligible VERIFIED handover file and its current strong ETag.
5. FE reads status, then creates the project with that fileId/ETag.

Source: `RoadGuardSystem.API/Controllers/UploadsController.cs`, `RoadGuardSystem.Services/Implementations/Files/UploadService.cs`, `RoadGuardSystem.Repositories/Implementations/Files/UploadPersistenceService.cs` (`CompleteAsync/VerifyAsync`), `RoadGuardSystem.Repositories/Idempotency/IdempotencyOperationService.cs` (`ExecuteAttemptAsync`), `RoadGuardSystem.Repositories/Implementations/Storage/MinioUploadObjectStorage.cs`, `RoadGuardSystem.Repositories/Implementations/Projects/ProjectCreationPersistenceService.cs`.

The old `UploadVerificationWorker` processed one candidate per 30-second tick. Its cached round also delayed new arrivals; an unexpected candidate exception could retain the same cursor. The isolated baseline demonstrates scheduler delay; it does not identify the exact cause of a production request without its uploadId/fileId/correlationId and timeline.

## Backend change

- Coalesced process-local wake hint after durable complete/replay; denied/conflicting/rolled-back operations do not signal. SQL remains the durable queue.
- Startup discovery and 30-second fallback remain. Dropped signals or API restart do not lose VERIFYING work.
- Sequential batches of at most 20 attempts / approximately 2 seconds between rediscoveries, without a 30-second gap between healthy files. One individual storage call may exceed that budget.
- Retryable or exceptional candidates get a 30-second cooldown; cursor advances before verification. Completed/removed IDs are pruned from cooldown state. Discovery/DI failures retain a whole-worker fallback delay; candidate exceptions use their own cooldown so a batch of poison rows cannot repeatedly block healthy followers.
- No new parallel verification, lease, broker, dependency, schema or migration. Existing rowversion protection remains; multiple instances can still repeat expensive reads before one terminal write wins. A large read can still delay a small PDF in the same worker.
- No HTTP routes, DTOs, status/error mapping, authentication, CSRF, CORS, signatures, checksum/size/MIME guards, replacement publication or project acceptance changes.

## FE handling

Read-only consumer evidence: `D:/DO_AN/FE_Drone_Web`, branch `feature/roadguard-ui-performance`, SHA `543c33f2ccb66d91610622dbf12c34345da11ec8`, `src/api/services/handoverUploadService.ts`. This is checkout evidence, not proof of the deployed FE binary.

That implementation polls 40 times at 1,500 ms and accepts only VERIFIED. No mandatory contract/status mapping change is needed for this optimization. Polling can add up to approximately one interval plus HTTP/render time after backend completion; this was not measured in a browser. Keeping the UI waiting on 202 is correct while status is VERIFYING. A 60-second UI polling limit can still be exceeded by dependency outages or large-file queues: retain uploadId and provide a status retry rather than treating timeout as successful verification or blindly reuploading the same document.

If GET already returns VERIFIED but the screen still waits, collect redacted intent/PUT/complete/status/project request timings with uploadId, fileId and correlationId. Do not share signed URLs, document content, tokens or cookies.

## Measurements and verification

Final measured results and exact local checks are recorded in [the assigned spec](../../planning/development/HANDOVER-UPLOAD-VERIFICATION-LATENCY.md). The owned fixture is `UploadVerificationTcpTests.KestrelSqlMinioMeasuresIdleQueueFailureVideoAndDurableRestart`; it uses real loopback Kestrel, SQL Server 2019 and MinIO, synthetic 64 KiB PDFs / a 16 MiB MP4, and a controlled dependency gateway for 503/delay/cancellation cases. These checks are **BE verified**, not Web/Android or production acceptance.

| Complete ACK to observed terminal status, isolated workload | Before | After |
|---|---:|---:|
| Idle 64 KiB PDF, median of 3 | 29.793 s | 0.073 s |
| Four queued PDFs, range | 29.168–119.128 s | 0.021–0.083 s |
| PDF arriving during a video read deliberately gated for 3 s | 28.378 s | 3.163 s |

The first verifier storage request is a measurement proxy after worker SQL reads, not the exact worker method entry. Terminal time is the first test read of VERIFIED/FAILED; it includes up to a 50 ms probe interval and HTTP/SQL overhead. The storage-start-to-terminal interval includes multipart assembly, hashing, validation, persistence and that probe overhead; it is not a pure hash CPU benchmark. No production SLA follows from one local workload run.

## Message ready for FE (draft only)

BE đã tối ưu hàng đợi xác minh biên bản: complete commit xong sẽ đánh thức worker, xử lý liên tiếp theo batch; vẫn kiểm đủ file trước VERIFIED và vẫn có polling/recovery khi restart. FE giữ luồng signed PUT → complete → GET đến VERIFIED → tạo project, không coi 202 là hoàn tất. Poll hiện tại 1,5 giây dùng được; khi timeout cần cho đọc lại status theo uploadId. Bản này mới được kiểm backend cô lập, chưa rollout hoặc nghiệm thu browser. Xem handoff này cùng số liệu trong spec.
