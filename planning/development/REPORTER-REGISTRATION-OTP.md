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
