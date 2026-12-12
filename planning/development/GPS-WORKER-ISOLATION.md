# GPS worker source isolation

ASSIGNED by the owner on 2026-12-12: investigate and fix the GPS/AI delay in Backend only. Writer: Codex, `codex/signed-field-visit`; base `509d17efc86336094dd9cd53032a59cc5a546a16`, initially clean. The WIP in `D:/DO_AN/RoadGuardSystem` and Mobile is outside this package.

## Evidence and scope

CURRENT_VERIFIED incident evidence from 2026-12-11: dataset `d329e2a5-ae64-4a00-b715-47f3435d6f47` was received at 05:01:35 UTC, its source SRT cache had `EXTRACTED_VALID` at 05:01:52, GPS PASSED/job creation committed at 05:15:04, and ingestion completed at 05:15:37. The worker logged 141 generic iteration failures during the wait. Two older datasets advanced immediately before this one. The historical triggering exception remains UNKNOWN because the catch discarded its diagnostic facts; do not claim reproduction of that exact exception.

CURRENT_VERIFIED source risk: `AiVideoCoordinator.TickAsync` catches extraction failures but lets unexpected preparation/commit exceptions escape. `AiRealVideoWorker` retries after five seconds; `NextSourceAsync` chooses the oldest eligible source again. A failed source can therefore prevent later sources from being considered.

Allowed files: the coordinator and its scoped retry/diagnostic helpers; `IAiVideoWorkRepository`/`AiVideoWorkRepository` source exclusion only; worker/AI DI registrations; related unit and owned-SQL tests; SQL lane identities for new tests; this spec and a scoped FE/operations handoff. One writer for these files. No migration, new public route, contract weakening, Mobile edit, production data/config change, rollout or restart is authorized. The initial checkpoint excluded remote push; the owner's subsequent instruction on 2026-12-12 explicitly authorizes committing this fix and pushing normally to `origin/develop` after applicable checks. It does not authorize a deploy-branch update or server rollout.

## Implementation and verification plan

- Reproduce an unexpected preparation exception with a later healthy video, including two videos in the same dataset.
- Continue after the failed source and apply a bounded process-local cooldown shared across coordinator scopes. Durable SQL work/GPS facts remain authoritative; a restart only resets the optimization and must not duplicate an effect.
- Log only source/dataset IDs, a fixed stage/reason, exception type and numeric diagnostic facts. Never log exception messages/stacks, object paths, coordinates, tokens or service payloads.
- Preserve GPS proof, checksum, current source/geometry/catalog checks, leases, transaction fencing and replay. Expected GPS failures retain their existing durable retry/supplement lifecycle.
- Run focused unit regression, owned SQL discovery/fencing checks when Docker is available, affected analyzer builds/format/diff checks and relevant lane discovery. Record environmental blockers and actual counts; do not claim production or Android acceptance.

Open business decisions: none; GPS verification and accepted lifecycle are preserved. External review: not performed. Self-review and executed evidence will be recorded at completion.

## Delivery evidence, 2026-12-12 (UTC+7)

At the initial local checkpoint, base/HEAD was `509d17efc86336094dd9cd53032a59cc5a546a16` with uncommitted changes on `codex/signed-field-visit`. A subsequent fetch before delivery confirmed `origin/develop` still equals this base. Only the scoped production/test files above, this spec and `deploy/fe-handoff/GPS-WORKER-RECOVERY.md` belong to this package. Main checkout WIP was observed separately (7 tracked and 9 untracked paths, covering CaseReportDetails and existing reporter/upload/docs work); no main-checkout or Mobile files were edited by this package. The delivered revision is the commit containing this spec; remote SHA verification is reported in the delivery message. No server change is part of delivery.

`CURRENT_VERIFIED`: RED before implementation reproduces the starvation mechanism (1 failed); final full unit run has **1497 passed / 0 failed / 0 skipped**, including **36** coordinator/recovery cases (a subset, not additional tests). Initial expanded unit run failed 5 unrelated export tests because no font path was configured; setting the existing `RG_TEST_UNICODE_FONT` hook to Windows Arial produced the passing final run without test/code changes. SQL Testcontainers run has **7 passed / 0 failed / 0 skipped**, covering source exclusion, submission intent, mixed GPS/stale proof, concurrent preparation, configured SQL retry, quarantine and malformed discovery. No shared/production DB is eligible in this SQL fixture.

Executed commands (from this worktree):

```powershell
# RED: before production implementation
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --filter FullyQualifiedName~UnexpectedPreparationFailureDoesNotBlockAnotherVideoInTheSameDataset --logger 'trx;LogFileName=gps-red.trx' --results-directory artifacts/gps-worker-20261212 --verbosity quiet

# Final unit: built from final code; formatter subsequently made no code changes
$env:RG_TEST_UNICODE_FONT = 'C:/Windows/Fonts/arial.ttf'
dotnet test tests/RoadGuardSystem.UnitTests/RoadGuardSystem.UnitTests.csproj --no-build --logger 'trx;LogFileName=unit.trx' --results-directory artifacts/gps-worker-20261212/unit-final --verbosity quiet

dotnet build tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj --verbosity quiet
dotnet test tests/RoadGuardSystem.IntegrationTests/RoadGuardSystem.IntegrationTests.csproj --no-build --filter 'FullyQualifiedName~AiVideoWorkRepositoryTests&(FullyQualifiedName~SourceCooldownExcludes|FullyQualifiedName~Discovery_Requires|FullyQualifiedName~GpsGatePersistsMixed|FullyQualifiedName~ConcurrentPreparation|FullyQualifiedName~ConfiguredSqlRetries|FullyQualifiedName~Quarantine_Skips|FullyQualifiedName~DiscoveryMalformedEntry)' --logger 'trx;LogFileName=gps-sql.trx' --results-directory artifacts/gps-worker-20261212/sql --verbosity quiet
dotnet build RoadGuardSystem.API/RoadGuardSystem.eAPI.csproj --verbosity quiet
pwsh -NoProfile -File tests/CI/Verify-SqlLaneDiscovery.ps1
pwsh -NoProfile -File tests/CI/Verify-TestResults.ps1 -ResultsPath artifacts/gps-worker-20261212/unit-final
pwsh -NoProfile -File tests/CI/Verify-TestResults.ps1 -ResultsPath artifacts/gps-worker-20261212/sql
git diff --check
```

API/IntegrationTests builds: 0 errors, existing analyzer warnings remain. `dotnet format whitespace RoadGuardSystem.slnx --no-restore --include <the 10 changed C# files> --verbosity quiet` succeeded without changing the code diff. SQL discovery passed: 124 classes and 54 individually assigned methods. All 915 global SQL expectedNames have no blank/duplicate entries; all 7 actual TRX identities have exactly one owning lane, with the new Fact in lane 9. Full 10-lane reconciliation was NOT RUN; no TRX was synthesized or modified. No API/OpenAPI change requires boundary theory identity updates.

Self-review pass 1: checked cancellation propagation, per-video fairness (including same dataset), shared scoped retry state, bounded work/memory and unchanged expected GPS failure lifecycle. SQL transaction code was inspected: each mutation/retry owns a fresh tracker, so a failed preparation does not leak pending writes into preparation of another source. Existing GPS proof, source/current catalog validation, unique job identity, leases and receipt fencing remain intact; focused SQL tests pass.

Self-review pass 2: checked final interface/DI consumers, safe diagnostic allowlist, manifests against actual TRX, file scope, no new migration/contract/config/dependency, and WIP/production boundaries. Cooldown reset on process restart is explicitly documented; no claim of a durable retry authority or historical root-exception reproduction. No unresolved in-scope review finding. External/peer review NOT PERFORMED. Ubuntu and Android verification NOT PERFORMED; separate release required.

Handoff: [GPS worker recovery](../../deploy/fe-handoff/GPS-WORKER-RECOVERY.md).

## Pre-push checks after owner authorization

`CURRENT_VERIFIED`: `git fetch --recurse-submodules=no origin` still resolved develop and deploy to the base SHA above. No integration changes invalidated the executed unit/SQL evidence. API test project build succeeded (0 errors; baseline warnings); the additional `ServerDeploymentTests` run passed **12 / 0 / 0**, including production composition with the real worker registered. Its TRX gate also passed, at `artifacts/gps-worker-20261212/prepush-startup/startup.trx`. These are distinct API cases, not additional unit/SQL executions.

The exact CI format command (`dotnet format RoadGuardSystem.slnx --verify-no-changes --no-restore --verbosity quiet`) passed across the solution. API discovery passed for 262 classes, SQL discovery remained 124 classes / 54 separately assigned methods, and SQL manifest identity checks against the real 7-case TRX remained valid. No workflow, gate, filter or existing assertion was relaxed.

The documentation gate initially saw an undeclared `AGENTS.md` inside an old ignored local artifact (`artifacts/release-15917215/old-api-compat/AGENTS.md`). The artifact was preserved. A clean source snapshot was exported from base Git content with all 13 scoped candidate files overlaid, excluding ignored/unrelated artifacts as a CI checkout would. Unmodified `Verify-P102Docs.ps1`, `Verify-AgentSetup.ps1`, `Verify-CiWorkflow.ps1`, `Verify-TestResults.Tests.ps1` and `Verify-TestLanes.Tests.ps1` all passed there. Logs are `artifacts/gps-worker-20261212/prepush-*.log`. Only this delivery note and the corresponding handoff summary were added after that snapshot; final local link/diff checks cover them.

Repository workflows were inspected before delivery: develop pushes run CI and publish a candidate only after the required gates succeed. Rehearsal is manually dispatched on a disposable runner. No production rollout is triggered by the inspected repo workflows; external automation was not queried. No new CI result is claimed and no polling, rerun or server access is part of this delivery.
