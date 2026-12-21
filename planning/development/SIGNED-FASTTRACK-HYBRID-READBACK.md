# Signed FastTrack: Hybrid acceptance and truthful time readback

Owner decision received 2026-12-06 in this task (attachment 0332ac7b). `TARGET_CONFIRMED`: supported FastTrack path to PM ACCEPT is signed assessment + online execution START/FINISH + existing AFTER/intake/review. Full signed execution may be durably committed while original times remain unverified. No new time trust policy, reconciliation command, NORMAL exception for FT, replacement execution events or production data repair is authorized.

Base: `a0a933a2965469579b5d3a814a5d46fe22137386`, branch `codex/signed-field-visit`, worktree `D:/RG-local-cors`, initially clean. Main checkout's 16 CaseReport WIP paths are outside scope and preserved. Remote develop/deploy at base on initial fetch. Owner explicitly authorizes normal push to develop only after focused checks. No deployment/server/fixture-stack changes.

Single writer: Codex for execution-time facts/read projection, associated Swagger schemas, ND01 journey tests/lane identities and handoff/tool descriptions. No schema/domain mutation or migration intended. Existing NORMAL acceptance, FIELD observations and admission guards remain authoritative.

Evidence sources: `C:/Users/dell/Downloads/Offline.md` is Mobile-reported evidence, not runtime independently verified by this task. Claimed runtime `4484d55` is not this task's runtime verification. Current source: `RepairWorkflowRepository.Offline.cs` (`RepairExecutionTime`), `.Execution.cs`, `.Producing.cs`, `RepairWork.cs`, `RepairExecutionTimeReadback.cs`, `OfflineTimeAssessmentReadback.cs`, `OfflineTimeAssessment.cs`. See final FE handoff for executed evidence and limitations.

Implementation: extend the existing item GET and API-080 executionTime projection to FT; preserve claimed/received/verified values; discover durable result separately; expose original authorization window and time-only readiness. Current errors stay unchanged; structured diagnostics are on authorized GETs, not a new write endpoint. No persisted "reconciling" status. No REVIEW_READY claim.

Verification: focused ND01 journeys with isolated SQL/MinIO and HTTP auth/DI; existing NORMAL/anchor/FIELD regressions; runtime Swagger/schema assertions; exact lane discovery/TRX identity check. No full CI default. Final two self-review passes and actual results recorded in the handoff; external review not performed here.
