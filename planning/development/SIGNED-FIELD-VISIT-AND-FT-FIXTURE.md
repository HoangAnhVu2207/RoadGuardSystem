# Signed FIELD visit and isolated Fast Track fixture

Owner assignment: 2026-12-06, attachment `62cdb677-f542-4451-b17c-a9de63893a86`, with Tùng's `Signed Offline.md` as external reproduction report. Scope is admission parity, isolated fixtures, verification and Mobile handoff; no server operations.

Base: `origin/develop` / `3cbf203d18265a60c149c88e0e9390e38f5868d0`. Working branch: `codex/signed-field-visit`, existing worktree `D:\RG-local-cors`. Main checkout's 16 dirty/untracked CaseReport paths are reserved and untouched. Single writer for this package.

## Authority and implementation

- TARGET_CONFIRMED: allow image-free signed visits only under the existing online MEASURE_ONLY rules; do not change readiness, PM authority, signed hashes, source provenance or Fast Track eligibility.
- CURRENT_VERIFIED: `FieldInspectionWorkflowRepository.Intake.ValidateMeasurements` already validates the observation; `OfflineWorkflowRepository.AdmissionReadback.RequireUploadedEvidenceAsync` previously rejected all image-free FIELD_SUBMISSION operations before that validation.
- Implementation: extract the same shape check into `FieldVisitObservationValidation`, call it from online intake and the narrow signed no-evidence branch. Keep all subsequent declaration/verified upload checks and current authority checks.
- No DTO, canonical serializer, route, schema or migration changes. OpenAPI schema/security and existing clients remain unchanged.
- Fixture sources: `ND01OriginalWindowFixture`, `ND01OriginalWindowHttpTests`, `LD07RoadCoverageHttpTests`, `RoadCoverageRepository.ConfirmAsync`, `RoadCoverageResolver.Source/File/Resolve`.
- UNKNOWN: actual Docker image/binary used by Tùng, reported as `6e5199f` with upstream `3cbf203`. This environment has no access to that Android/Docker instance. No Android acceptance claimed.

## Verification and reviews

Focused HTTP uses the production app pipeline with in-process TestServer, real isolated SQL, and real disposable MinIO for upload cases. Foundation geometry/source lineage and fixture policy/item setup are explicitly bootstrapped, not accepted real-world road records. No TEST_ONLY source is promoted. Final executed counts and commands are recorded in [the handoff](../../deploy/fe-handoff/SIGNED-FIELD-VISIT-AND-FAST-TRACK.md).

Self-review pass 1: compare online and signed task mode/purpose/capture/measurement/observation/repair-field constraints; verify incomplete readiness and PM SUPPLEMENT; preserve authenticated batch/origin/dependency/transaction/replay boundaries.

Self-review pass 2: check fixture provenance, actual upload verification, source versions and stale coverage error; review wire/manifest identities, file scope and main-checkout WIP preservation. External review and Android acceptance are not performed in this package.
