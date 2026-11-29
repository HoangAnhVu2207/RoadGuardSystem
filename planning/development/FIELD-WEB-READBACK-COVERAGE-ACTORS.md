# FIELD Web readback and coverage actors

Owner assignment 2026-11-29, attachment 9214fe27-ca2e-4c2c-89aa-163260c0fe61. Sole writer Codex/Huy. Base dd38465a493823456bb80c1a9b5e1d08c1ed7ffd, fast-forwarded existing clean codex/field-real-export-timeline-guards worktree. Main checkout 16 WIP paths preserved. origin/huy-review initially b6d5694, origin/develop dd38465; retain leader's report possible-matches work.

Scope: verify existing FIELD proof/GPS/currentRepair; GET Web taskCode and SQL status/search filtering; road-coverage GET-only current account actor names, separated from immutable facts, receipts and aggregate token. No lifecycle/authority/signed serialization/schema change. No runtime/deploy/CI polling.

Focused verification: HTTP null/zero/proof readback, coverage actor/membership/name/token/replay, Web/Mobile task code and status/filter/pages; isolated SQL fixtures only. Release/analyzer, format, Swagger/source excerpts, exact UTF-8 lane identities and diff preflight. Two self-reviews before ordinary huy-review push and safe develop FF; no deploy push.
## Delivery and executed evidence

Production scope: FieldInspectionWorkflowController/List -> query fact -> repository SQL filter and GET-only task code; both FieldTaskView boundary conversions. RoadCoverageRepository/ReadAsync batch actor lookup -> service -> typed GET view. Domain RoadCoverageMapping/ReadCore/hash/POST receipt and signed FIELD input types are unchanged. No DI/route/schema migration. Existing Supervisor coverage authority remains global; PM requires project membership. No new writer or unrelated file.

Self-review 1 (completed): traced authority and current task/assignment, list SQL translation/filter-before-Take, null/zero proof and direct/source same body, coverage account display isolation, rowversion/aggregate token and command receipts. Found and fixed a stale replay test expectation (200, not 201), a temporary mapper/static factory compile error, and model binding that erased whitespace-only status. Empty supplied status now reaches enum validation rather than silently dropping the filter. Incorrect post-revocation Mobile assertion was corrected to assert the task stays hidden; no guard changed.

Self-review 2 (completed): reread all 25 scoped source/test/contract/doc files, both DTO conversions, legacy TaskCode/receipt omission, current-account null reasons, docs/Swagger and scope. Removed unrelated empty-array/object JSON formatting churn from OpenAPI. Only 3 GET operations and their schemas are refreshed from final runtime test. Updated task source excerpts and nested coverage evidence; no broad unrelated source repair. Exact UTF-8 identity delta: old proof Fact replaced with two numeric theory cases; new FIELD list and Swagger tests. Other identities unchanged. No workflow/skip/gate/index/migration changes; no credentials/temp files. External peer review: NOT REQUESTED, self-review is not external approval.

Executed on isolated owned SQL test containers (not shared runtime DB), SDK from global.json, Release/analyzers enabled:

- Initial focused run: 6 pass / 2 fail / 0 skip. Replay assertion corrected; MinIO test needed RG_MINIO_IMAGE=roadguard-ci/minio:source-pinned.
- Second focused run: 6 pass / 2 fail / 0 skip. Fast Track fixture failed before new assertion because RG_TEST_UNICODE_FONT was absent; exception explicitly said Test font required. Retried with local test font, no production change.
- Lifecycle class run: 13 pass / 2 fail / 0 skip. All 4 AssignSourceResponsibility and 3 FieldEvidenceLocation cases passed, plus 6 H3 cases. Two new H3 assertions incorrectly expected a revoked Crew to see Completed; fixed to preserve authority. Final run below covers those two again.
- Final focused API: 47 pass / 0 fail / 0 skip: all 40 ManualSwaggerContractTests, 2 LD07 coverage, 2 CloseoutNormalJourney, 2 affected H3 lifecycle theory cases and 1 FIELD list. SQL persistence and real HTTP test pipeline; coverage/photo fixture storage is mock except explicit owned MinIO GPS/FT tests.
- Additional boundary run: 5 pass / 1 fail / 0 skip: detected whitespace status binder bug. Final boundary retry after fix: 4 pass / 0 fail / 0 skip (FIELD list, scoped Swagger schema, production source excerpts and independent operation audit). These overlap the 47 and are not extra distinct total.
- Unit: 27 pass / 0 fail / 0 skip: H3 workflow (18), H3 service (6), offline wire compatibility (1), offline canonical fixture (2). Legacy byte/hash assertions passed.
- Build through Release dotnet test, --no-restore -m:1 -nr:false -p:UseSharedCompilation=false: passed with analyzers active (existing analyzer warnings remain). No RunAnalyzers=false. Initial explicit API build also passed after in-scope fixes.
- dotnet format RoadGuardSystem.slnx --verify-no-changes --no-restore --include <changed C# files>: exit 0. All changed files were formatted, including new test.
- Verify-LaneDiscovery.ps1 on Release API assembly: 247 classes, 0 split methods, PASS. --list-tests only (no full test execution) matched all 1809 expectedNames across nine lanes; no missing/extra/duplicate identities, including 69 custom DisplayName names.
- Verify-TestResults.ps1 separately on final API, boundary retry and unit TRX: 47 / 4 / 27 passed, zero skips. No gate changes.
- Verify-AgentSetup.ps1 and Verify-P102Docs.ps1: PASS. git diff --check: PASS.

Commands: dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --filter <classes/cases above> --logger trx; corresponding UnitTests command with the four listed classes. Logs/TRX retained outside repo, not committed. Explicit test-only environment supplied for owned MinIO and font; no secrets in docs.

Limits: no full API/suites/SQL lane execution; no browser/app/F5 acceptance. Unknown status mapping is verified from enum/projection, not a fabricated Unknown live workflow. Suspended actor verifies unavailable policy; physical orphan actor not inserted against FK. Proof with nullable chainage verified via direct HTTP; source/direct comparison covers numeric zero/nonzero and absent proof through shared projection. No backfill or historical reconstruction. Knowledge Space list returned no available Spaces; repo handoff completed, Space not synced. No image build/runtime update/deploy push; no shared DB writes. CI is not queried/watched in this assignment.

Fresh fetch before commit: origin/develop dd38465, origin/huy-review b6d5694, origin/deploy dd38465. Develop already contains leader commits 6a7c1c4, 7dfa26d, dd38465; all preserved. Push only task HEAD to huy-review then safe fast-forward develop, verifying ancestry again before each push. Keep main checkout at its original WIP/HEAD.
