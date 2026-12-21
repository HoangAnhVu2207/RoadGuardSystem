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

## Persistent fixture and CI follow-up — 2026-12-06

Owner continued the same task from `4a3b124e81d13684be07cd2a6a73dc2f7f648651`, authorizing a persistent isolated Android fixture and CI repairs, then normal push **only develop**. Checkout/branch remain the same. Main-checkout WIP remains reserved; no production deploy/config/data action.

CURRENT_VERIFIED CI evidence: run [47615370012](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47615370012), push develop, exact head SHA `4a3b124e81d13684be07cd2a6a73dc2f7f648651`, attempt 1, completed/failure. API lane 3 job `145974177516` had 180 pass / 1 fail; original artifact `15973665987` reports `ManualSwaggerContractTests.ProductionInventoryAndEvidenceExcerptsMatchCurrentSource`, test line 1045, stale full-file evidence for `FieldInspectionWorkflowRepository.Intake.cs` (first reported SWG-041). Seven expectations shared that excerpt: SWG-041/043/044/045/051/055/056. Update only these exact source excerpts; preserve the inventory/exact-source assertion. No production API or test identity change is needed. Aggregate job `145975851720` stops at Verify-TestLanes.ps1 line 11 (`api matrix result was failure`), before identity reconciliation. Unit/source contracts/all ten SQL lanes and SQL aggregate succeeded. All nine original API TRX contain 1842 passed, one failed and the sole explicitly optional configured-MinIO smoke skip.

Scope extension: `deploy/mobile-signed/`, `scripts/Mobile-SignedFixture.ps1`, `tools/RoadGuardSystem.MobileFixture/`, solution/Docker build allowlist, existing handoff and those source expectations. Real Kestrel API/SQL/MinIO/Mailpit, uniquely owned named resources, durable journal and manifest; separate private credentials. CLI smoke set is separate from Android initial cases. Startup, AddCases and Cleanup must never adopt or reset an existing external DB/stack. Source-linked local synthetic inputs are documented, no TEST_ONLY promotion or guard changes.

Follow-up self-review 1: ownership at host/Compose/live SQL/journal boundaries; freeze command/key/body before mutation; capabilities only in memory; app private keys remain app-owned; no fake VERIFIED. Real HTTP found adding a second handover is forbidden: corrected the fixture to reuse its exact prior journal-owned handover while keeping mappings/source history unchanged.

Follow-up self-review 2: inspect final files and credential exclusions, exact source evidence, source-tree/image tracking, receipt/one-effect SQL checks, cleanup foreign-owner refusal and repeat safety. Read final verification results and limitations in the handoff; self-review is not external review. No new public route/schema/migration or production runtime change.

## Formatting CI correction after 2e092e68 — 2026-12-06

Owner authorized correcting CI, normal push develop, then fast-forward deploy without waiting for new CI, provided repository automation does not roll out the server. No Ubuntu operation or change to the persistent Android stack is authorized.

CURRENT_VERIFIED: `develop` run [47619453358](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47619453358) and `deploy` run [47619958158](https://github.com/HoangAnhVu2207/RoadGuardSystem/actions/runs/47619958158), both attempt 1, exact SHA `2e092e68202500a72e13ef8a0649cbd4b399bef7`, completed/failure. The sole failed job in each is Verify source contracts, at `dotnet format --verify-no-changes --no-restore` (jobs 145986999618 / 145988572596). Raw logs show the same 33 WHITESPACE diagnostics: Fixture.Prepare.cs 24, Fixture.Smoke.cs 1, Program.cs 8. Unit, all API/SQL lanes and both aggregates succeeded; no failed-test assertion or manifest mismatch is indicated.

Reproduced against the tool project before editing: formatter exit 2 with the same whitespace errors. Applied the standard formatter to those three files; Roslyn compares the complete ordered token kind/text sequences before/after (3012 / 1429 / 2530 tokens), all unchanged. This is formatting only, preserving payload property order, signed bytes, workflow, ownership and cleanup logic. Prior directory-scoped format evidence was insufficient; this correction verifies both the project directly and the full solution using the CI command without an include filter.

Final checks: tool project formatter exit 0; full-solution `dotnet format --verify-no-changes --no-restore` exit 0; tool build/analyzers exit 0 (234 allowed analyzer warnings across dependencies, zero errors). All nine original, unedited API TRX from develop run 47619453358 pass Verify-ApiLanes: 1844 unique identities, 1843 passed and the unchanged explicitly optional configured-MinIO skip. These are CI artifacts reconciled locally, not new local API executions or a claim about the next SHA. No test names, manifests, gates, workflows, production code, schema or source-excerpt changes are needed. No functional tests or persistent fixture operations are repeated for token-equivalent formatting.

Self-review 1 confirms token equivalence and matching diagnostics on both branches. Self-review 2 confirms the three-file formatting scope plus documentation, unchanged source evidence/identities, WIP preservation and no stack/server interaction. Repository automation remains CI only; automation/webhooks outside the repository are not verified. Push and subsequent remote SHA verification are reported in the delivery; new CI is not polled or presumed successful.
