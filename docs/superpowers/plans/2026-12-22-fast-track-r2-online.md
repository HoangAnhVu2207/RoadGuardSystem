# Fast Track R2 Online Implementation Plan

> **For agentic workers:** Use Superpowers executing-plans to execute this plan task by task.

**Goal:** Implement the owner-confirmed Fast Track R2 online admission rules while preserving legacy/offline safety and existing HTTP contracts.

**Architecture:** Add an internal admission-path distinction for online versus signed-offline policy evaluation. Add an online-only identity-aware scope check that protects same defect/source/formal obligation while allowing geometric overlap between independent work items. Keep shared legacy callers and public DTOs unchanged.

**Tech Stack:** C#, ASP.NET Core, EF Core, SQL Server, xUnit, PowerShell, GitHub Actions.

**Spec:** `C:/Users/HoangAnhVu/Downloads/FASTTRACK-R2-PM-DISPATCH-BE-PLAN-v2.md`

## Global Constraints

- Preserve pre-existing dirty files and stage only files in this package.
- Do not change public URLs, DTOs, status codes, ETag, `If-Match`, `Idempotency-Key`, permissions, or replay behavior.
- Keep offline, P1, signed, legacy, policy, evidence, assignment, dueAt, time-window, safety and receipt protections.
- Do not modify Drone, AI, Reporter, UI, schema or deployment in this package.
- Do not run data-writing tests against shared databases.

## Task 1: Baseline and focused regression

**Files:** `tests/RoadGuardSystem.ApiTests/Inspections/FieldPolicyPointHttpTests.Online.cs`, related existing fixtures only as required.

- Record current branch, HEAD, dirty paths and baseline.
- Add or refine isolated tests for no Coverage and partial Coverage, preserving missing-photo, revoked and stale-version cases.
- Add assertions for exactly one START and no Coverage reason on the online success path.
- Run the focused tests on isolated SQL/Testcontainers and record failures before implementation.

## Task 2: Online admission path

**Files:** `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PolicyCommands.cs`, `...PolicyAdmission.cs`, `...PolicyOfflineApply.cs` only if signature propagation requires it.

- Add an internal admission-path enum with `DirectOnline` and `SignedOffline`.
- Derive the path from the existing transport boundary. Direct online calls have no offline transport, while offline apply remains signed.
- Pass the path through assess, start, normal-referral and measurement-review evaluation.
- Apply `FIELD_COVERAGE_UNVERIFIED` only outside `DirectOnline`.
- Preserve stored history, replay and all other reasons.
- Run the focused online/offline regressions.

## Task 3: Online identity-aware scope admission

**Files:** `RoadGuardSystem.Repositories/Implementations/Inspections/FieldDiscoveryRepository.PolicyAdmission.cs`, `RoadGuardSystem.Repositories/Implementations/Repairs/RepairWorkflowRepository.FieldDiscovery.cs`, `...PointReservations.cs`, and focused tests.

- Resolve server-side identity for assigned points, discovered sources, confirmed points and formal obligations within the project.
- Add an explicit online-only check that rejects same work, same source linked to the same defect, same formal obligation, unknown identity and already-started operation.
- Allow only geometric overlap between independent identified work items.
- Preserve existing broad checks for signed offline, legacy and P1 callers.
- Keep `LockDiscoveryRoadAsync` and transaction ordering intact.
- Add normal-referral, measurement-review, insertion-order and concurrent same-work regressions.

## Task 4: Full verification and CI lane tuning

- Run focused API/unit/SQL tests with isolated resources.
- Run `dotnet build RoadGuardSystem.slnx --no-restore --nologo -v:minimal`.
- Run CI validators and preflight.
- Re-run API lanes 8 and 9 after business tests stabilize. Do not remove tests. Only rebalance execution if measured resource contention or timeout is demonstrated.
- Inspect final diff twice, stage scoped files only, and commit on the current branch.
- Push current branch and run GitHub CI on exact SHA. Integrate into `develop` only after green exact-SHA evidence. Deployment remains a separate reviewed step.

## Acceptance evidence

Report exact base/HEAD, changed files, focused test counts, build result, CI validator result, lane 8/9 result, local resource limitations, two self-review passes, and whether external/deployment verification was performed.
