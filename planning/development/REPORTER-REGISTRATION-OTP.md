# Reporter registration OTP expiry, errors and Pending recovery

Owner assignment2026-12-02: attachmentcd0da05a-53b0-4a2e-a295-24295431b883 and explicit Pending recovery decision in chat. Base610d9f56b29e1a4ad85e12773b53b17a8e015472; origin/develop and deploy equal after fetch. Main D:/DO_AN/RoadGuardSystem on7be7ffc/huy-review has16dirty/untracked CaseReport paths, preserved. Existing clean linked worktree D:/RG-offline-time-anchors reused, task branchcodex/reporter-otp-expiry. Single writer Codex; read AGENTS, evidence/delivery/safety/review and Identity module route. User directs normal push develop ONLY after checks, no deploy/runtime/SMTP/shared-DB operations.

## Scope and authority

TARGET_CONFIRMED: API010Register and011Resend add persisted UTCexpiresAt. API012Verify distinguishes invalid OTP, expired, missing, consumed and attempt exhaustion; input validation remains separate. Replays preserve committed generation/expiry and do not send email/create activation/session again. Consumed has priority over expired after successful receipt replay lookup.

Owner decision: same persisted ExpiresAt currently bounds OTP AND intent, no separate longer intent window. Before expiry resend after cooldown. After expiry register again using original email/password. Only unverified ReporterPending with current PasswordHasher proof can reuse user; keep password/profile/ReporterType, no account overwrite/reactivation/deletion. Create new intent atomically, invalidate old activation links, preserve cooldown/rate/attempt/idempotency. Wrong password/active/other role retain opaque response behavior. Decision is new authority, not attributed to historical docs.

Implementation scope: onboarding DTO/view/controller/constants; service and repository interfaces/results/persistence; same registration entity and existing idempotency outcome JSON (no migration); existing onboarding API/SQL tests, focused added API identities in lane2; runtime Swagger/manual contracts/schema/source evidence/scoped OpenAPI snapshot; current error catalog and Mobile handoff. No password reset/invitation lifecycle change, unrelated refactor, workflow/gate/skip change or server credential use.

## Design

- Service verifies original password with injected current PasswordHasher without rehash; internal proof uses userId+rowversion. Repository rechecks Pending/Reporter/unconfirmed/current version under transaction and email application lock. No verified account can be reactivated.
- Shared hashed-email applock serializes registration/recovery/resend/verify. Recover only when all previous real linked intents are unconsumed and expired; preserve stored ReporterType, clear their UserId activation links, create one new linked intent. Generic cooldown applies to real/opaque registration attempts before account-specific branches; concurrent new-key registration during cooldown gets429, replay receipt wins first.
- Opaque intent follows expiry/cooldown/attempt/invalid-OTP behavior but can never activate or issue credentials, even if its delivered code is submitted. No account-existence-specific code.
- New registration/resend receipts snapshot expiry, resendAvailableAt and generation in existing OutcomeJson. Legacy receipts lacking snapshot fields use persisted intent data, never now+TTL; original past generation expiry cannot be reconstructed after later resends and is not fabricated/backfilled.
- Wrong attempts are recorded inside the same lock/transaction; remove unsafe post-concurrency retry that could mutate a different generation or consumed record. All mutations retain rowversion guards.

## Verification plan and evidence

ControlledTimeProvider, HTTP/auth/DI/SQL fixture and capturing mail sink; exact/before/afterexpiry, wrong/malformed/missing/consumed, limits/cooldown/resend-generation, replay/key-conflict, Pending correct/wrong-password recovery/profile preservation, opaque active/email guard, concurrency verify/resend/re-register/wrong attempts. Existing SQL identity tests updated for precise statuses, names retained; no new SQL identity. Unit Authentication group, runtime Swagger/source gates, Release/analyzer, scoped format, TRX/discovery/diff/staged review. No live SMTP or Mobile/Ubuntu execution.

Actual results and two final self-review passes appended before commit. External review NOT_PERFORMED. No claim local checks equal CI or Mobile/runtime acceptance.

## Final executed checks (CURRENT_VERIFIED)

- API onboarding class: 7 passed, 0 failed, 0 skipped. Final two new HTTP/SQL cases plus ManualSwaggerContractTests: 43 passed, 0 failed, 0 skipped; two cases overlap the first run. These are separate runs, not 50 unique API cases.
- Authentication unit group: 58 passed, 0 failed, 0 skipped. Identity persistence/boundary SQL group: 6 passed, 0 failed, 0 skipped on isolated real SQL.
- Release builds/analyzers through those test commands passed. Scoped solution format and verify-no-changes passed. All four TRX directories independently pass Verify-TestResults.ps1; no skip/gate changes.
- Compiled API lane discovery: 250 classes, 0 separately assigned methods. Compiled SQL lane discovery: 120 classes, 51 separately assigned methods. Two added API names assigned to existing lane 2; existing SQL identities unchanged.
- Verify-P102Docs.ps1 and Verify-AgentSetup.ps1 passed. Runtime Swagger scoped paths/schemas equal handoff OpenAPI. Diff check and staged review required again at commit.
- Evidence retained outside Git under D:/RG-local-upgrade/20261202-reporter-otp. No full API/SQL lanes, actual SMTP, Mobile app, Ubuntu runtime or external review performed. No migration, deploy/runtime update or shared data operation.

## Final self-review passes

1. Lifecycle/security review: checked exact expiry boundary, receipt-before-state ordering, consumed priority, wrong-attempt persistence, same email transaction lock, account rowversion proof and original profile/type preservation. Opaque/active/other-role requests cannot activate. Expired recovery clears former activation links; verify/resend/recovery races retain one activation. No invitation or reset workflow change.
2. Compatibility/scope review: checked DTO, precise error codes, runtime Swagger, scoped snapshot and Mobile handoff against final tests; no schema/migration change, temporary files, credential data, workflow/skip relaxation or unrelated source changes. Receipt snapshot only applies to new receipts; legacy generation expiry cannot be reconstructed and this limitation is documented. Main checkout WIP remains outside the task.

External review: NOT_PERFORMED. Source verification is not deployed/Mobile acceptance. Last fetched origin/develop and origin/deploy remain base 610d9f56b29e1a4ad85e12773b53b17a8e015472 before task commit.

## CI follow-up after source delivery 3c29e1f (2026-12-02)

Owner assigned continuation: repair stale Reporter OTP assertions, run three failing classes plus onboarding regression and API lanes 2/9, then normal push develop only. Active worktree codex/reporter-otp-expiry remains D:/RG-offline-time-anchors, initially clean at 3c29e1f933b5c880932e73b68ba472d66122ec4d. Main checkout's 16 dirty/untracked CaseReport paths remain untouched. Latest fetched develop matches task base; deploy remains 610d9f5 and is not updated.

CURRENT_VERIFIED evidence: GitHub run 46920097420, attempt 1, develop exact 3c29e1f, completed failure. Downloaded api-results-lane-2 (artifact 15627371932) and api-results-lane-9 (15628895084), parsed actual TRX ErrorInfo and stack traces outside Git. API aggregate fails from child lanes; no identity/manifest fault evidenced.

| Failure | Actual TRX assertion | Fix |
|---|---|---|
| Rf1001IdentityCharacterizationTests.ReporterOtp_ClockExpiryReuseAndRateGuards_PreserveIntentState | line 326 expected NotFound, actual Gone | 410 + registration_otp_expired; later consumed assertion 409 + registration_intent_consumed; deterministic wrong OTP and exact invalid/attempt-limit codes |
| W01OtpBoundaryHttpTests.InvalidOrExpiredOtpCannotActivateOrCreateCredentials(expired: True) | line 39 expected NotFound, actual Gone | 410 + registration_otp_expired; nonexpired wrong OTP still 400 + registration_otp_invalid |
| W01OtpBoundaryHttpTests.ConsumedOtpRejectsNewKeyButSameKeyReplaysExactlyOneSession | line 78 expected NotFound, actual Conflict | 409 + registration_intent_consumed; retain same-key replay and one session/refresh credential checks |
| SandboxMailpitTests.ReporterOtpTravelsThroughMailpitAndVerificationCommitsOnce | line 85 expected NotFound, actual Conflict | 409 + registration_intent_consumed; real pinned Mailpit retained, explicit error code and one refresh credential assertion |

No production/request/response/migration change in this follow-up. Existing approved wire behavior is retained. No workflow, skip list, timeout, lane identity or source snapshot changes. Remaining NotFound assertions in registration-containing files belong to invitation preview or genuinely absent intents and remain unchanged. Final local evidence and two review passes follow below after execution. No Ubuntu/runtime, deploy or shared database operation.

### Final follow-up verification (CURRENT_VERIFIED)

- `dotnet build tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --no-restore --no-incremental -m:1 -nr:false -p:UseSharedCompilation=false`: exit 0, analyzers enabled, 0 errors (647 warnings in repository build). SDK 10.0.401.
- `dotnet test tests/RoadGuardSystem.ApiTests/RoadGuardSystem.ApiTests.csproj --no-build --nologo -v q --filter 'FullyQualifiedName~Rf1001IdentityCharacterizationTests|FullyQualifiedName~W01OtpBoundaryHttpTests|FullyQualifiedName~SandboxMailpitTests|FullyQualifiedName~V2IdentityOnboardingFlowTests'`: 16 passed / 0 failed / 0 skipped. Real owned SQL 2019 and pinned Mailpit SMTP capture. Verify-TestResults.ps1 passed.
- `pwsh -File tests/CI/Invoke-ApiLane.ps1 -Lane 2 -ResultsPath <outside-repo>/lane2`: 472 passed / 0 failed / 0 skipped, test duration 3m36s. Runner's TRX gate passed.
- Same runner for lane 9: 84 passed / 0 failed / 0 skipped, duration 3m25s. Runner's TRX gate passed; real Mailpit and relevant disposable MinIO dependencies ran.
- API lane discovery passed (250 classes, 0 separately assigned methods). Each lane TRX exactly matches unchanged expectedNames; the two lanes have 556 distinct identities. All 16 focused identities are contained in those lanes, not 16 additional unique tests.
- Environment: Windows host with Linux Docker, repository SQL 2019 image and cached roadguard-ci/minio:source-pinned. RG_TEST_UNICODE_FONT used C:/Windows/Fonts/arial.ttf instead of Ubuntu DejaVuSans. This is local runner execution, not GitHub/Ubuntu acceptance. No full API/SQL matrix or live SMTP/server test.
- Scoped `dotnet format RoadGuardSystem.slnx --no-restore --include <three changed test files> --verify-no-changes`: exit 0. Git diff/staged checks before commit; no test identities, gates or skip lists changed. Logs/TRX/failure evidence retained outside repo at D:/RG-local-upgrade/20261202-reporter-otp-ci.

### Follow-up self-review

1. Contract/lifecycle: compared all four actual TRX failures and both later characterization branches with approved OTP error contract; added exact codes/content type, preserved inactive user/failed-attempt/session/replay checks and Mailpit. Wrong OTP selected against captured actual OTP. Missing-intent and invitation/reset semantics untouched; production unchanged.
2. Scope/delivery: reviewed three test diffs plus existing spec evidence; no secret, temporary artifact, migration, workflow or unrelated change staged. Source OpenAPI/handoff already describes the correct contract and needs no regeneration. Main WIP preserved. Direct develop push is owner-authorized; no deploy/runtime/huy-review push. External review NOT_PERFORMED. New GitHub CI is not inspected or claimed PASS.
