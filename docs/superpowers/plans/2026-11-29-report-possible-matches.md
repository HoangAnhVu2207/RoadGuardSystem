# Report Possible Matches Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans or superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox syntax for tracking.

**Goal:** Add a server-owned, read-only Report candidate search and connect it to the existing Case grouping and Candidate decision flows without introducing automatic duplicate decisions.

**Architecture:** Refresh an isolated worktree from the latest `origin/develop`, then add a PM-scoped read service and controller for Report-to-Report candidates. Use SQL Server WGS84 geography for point-to-point distance, reuse existing Case report links and Candidate decisions, and add a narrow accepted-repair guard for `LINK_EXISTING`.

**Tech Stack** ASP.NET Core, C#, EF Core, SQL Server geography, NetTopologySuite, existing RoadGuard API, API tests, SQL integration tests, Markdown handoff documents.

**Spec** `docs/superpowers/specs/2026-11-29-report-possible-matches-design.md`

## Execution record

The [verification report](../reports/2026-11-29-report-possible-matches-verification.md) records the B0 through B8 gates, test results and implementation differences from the planned file layout. The checklist below records the approved planning scope.

## Global Constraints

- Start from a fresh fetch of `origin/develop` and record the full SHA before any implementation.
- Work in a separate worktree. Preserve the current worktree's unrelated dirty paths.
- Use the owner-approved server radius of 100 metres.
- Use `report-match-v1` as the initial algorithm version.
- Missing GPS returns an empty candidate list with an explicit status. Never invent coordinates or accuracy.
- PM access is limited to the current project.
- Do not add AI similarity, automatic grouping, automatic Defect decisions, notifications, seed data, deployment, or server writes.
- Do not add a migration unless a verified schema blocker requires one.
- Do not force push or alter `main`, `deploy`, or shared server data.

## Review Focus

- Dirty worktree and stale `develop` base. Verify the implementation starts from the recorded fetched SHA and leaves unrelated paths untouched in the original worktree.
- GPS and CRS correctness. Test WGS84 point-to-point metres, invalid coordinates, missing GPS, and missing accuracy.
- Project and role isolation. Test PM access to the assigned project and rejection of another project, Reporter, and Crew.
- Pagination and replay. Test deterministic cursor results, stale cursor rejection, and no writes from GET.
- Completed repair protection. Test that an accepted repair blocks `LINK_EXISTING` while `KEEP_NEW` remains explicit and idempotent.

---

### Task B0: Refresh the implementation base

**Files**
- No product files. Use a new sibling worktree and a baseline report outside the current dirty worktree.

**Interfaces**
- Produces the full `origin/develop` SHA used by every later task.

- [ ] Record `git status --short --branch`, current HEAD, and all dirty paths in the original worktree.
- [ ] Run `git fetch origin develop --prune` in the isolated execution worktree.
- [ ] Create a new branch worktree from the fetched `origin/develop` SHA. Do not reset or stash the original dirty worktree.
- [ ] Record the new worktree branch, full HEAD SHA, and clean status.
- [ ] Run the existing focused build and API test baseline that is practical without Docker.
- [ ] Check that the recorded SHA is unchanged after baseline verification.
- [ ] Review the baseline report. Stop if `origin/develop` moved during the refresh or if unrelated work appears in the new worktree.

**Task gate** The later tasks may start only when the new worktree is clean, the SHA is recorded, and baseline failures are classified.

### Task B1: Freeze DTO and error contracts

**Files**
- Create `RoadGuardSystem.DTOs/Reports/ReportPossibleMatchesDtos.cs`.
- Modify `RoadGuardSystem.DTOs/BoundaryFactMappings.cs` only if the repository uses a persistence fact mapping for the new response.
- Test `tests/RoadGuardSystem.ApiTests/Authentication/ManualSwaggerContractTests.cs` or a focused contract test file.

**Interfaces**
- Return the source DTO and item DTOs in the page DTO, which also carries the search metadata.
- Produces stable fields `reportId`, `caseId`, `evidenceId`, `submittedAt`, `latitude`, `longitude`, `accuracyMeters`, `distanceMeters`, `timeDeltaSeconds`, `reasonCodes`, `relationship`, `locationStatus`, `radiusMeters`, `algorithmVersion`, and `nextCursor`.

- [ ] Write failing contract tests for the response schema, `GPS_MISSING`, `ACCURACY_UNAVAILABLE`, and no-store response requirements.
- [ ] Define the DTOs with unmapped-member rejection where existing DTO conventions require it.
- [ ] Define error mappings for `auth_unauthorized`, `access_forbidden`, `not_found`, `validation_error`, and `candidate_stale`.
- [ ] Verify the generated Swagger path and schemas contain only the approved fields.
- [ ] Run the focused contract test and verify it passes.

**Task gate** No service or controller work starts until the response fields and error codes are fixed.

### Task B2: Implement the read repository and distance calculation

**Files**
- Create `RoadGuardSystem.Repositories/Interfaces/Reports/IReportPossibleMatchesRepository.cs`.
- Create `RoadGuardSystem.Repositories/Implementations/Reports/ReportPossibleMatchesRepository.cs`.
- Create the repository fact or query projection file beside the new repository if required by existing conventions.
- Modify the production dependency registration file used by the existing Huy01 extensions.
- Test `tests/RoadGuardSystem.IntegrationTests/Reports/ReportPossibleMatchesSqlTests.cs`.

**Interfaces**
- Produces `Task<ReportPossibleMatchesReadFact> ReadAsync(Guid projectId, Guid reportId, Guid evidenceId, int radiusMeters, int pageSize, ReportPossibleMatchesCursor? cursor, CancellationToken ct)`.

- [ ] Write SQL tests for a valid source evidence point, a candidate inside 100 metres, a candidate outside 100 metres, missing candidate GPS, invalid coordinates, and a candidate from another project.
- [ ] Query only active evidence in the requested project and exclude the source report.
- [ ] Use SQL Server `geography::Point(latitude, longitude, 4326).STDistance(...)` for point-to-point metres.
- [ ] Return the candidate evidence that produced the smallest valid distance and calculate absolute submitted-time difference.
- [ ] Order by distance, time difference, and report ID.
- [ ] Encode and validate a cursor containing project, source report, source evidence, radius, algorithm version, and offset or last sort key.
- [ ] Return explicit location status for missing or invalid source GPS without writing data.
- [ ] Run the SQL integration tests and verify no rows are inserted, updated, or deleted.

**Task gate** The repository must prove metre calculation and read-only behavior before the service is added.

### Task B3: Add the PM-scoped application service

**Files**
- Create `RoadGuardSystem.Services/Interfaces/Candidates/IReportPossibleMatchesService.cs`.
- Create `RoadGuardSystem.Services/Implementations/Defects/ReportPossibleMatchesService.cs`.
- Modify the service registration extension.
- Test `tests/RoadGuardSystem.UnitTests/Reports/ReportPossibleMatchesServiceTests.cs`.

**Interfaces**
- Produces `Task<ReportPossibleMatchesResult> ReadAsync(Guid actor, UserRoleCode role, Guid projectId, Guid reportId, Guid evidenceId, int pageSize, string? cursor, CancellationToken ct)`.

- [ ] Write failing unit tests for PM success, non-PM rejection, invalid page size, missing source, missing GPS, and stale cursor.
- [ ] Enforce PM role and project membership through the existing `IProjectScopeGuard`.
- [ ] Enforce `pageSize` between 1 and 50.
- [ ] Read radius from a server-owned options object with default 100 and never accept a radius query parameter.
- [ ] Map repository facts to the approved DTOs and preserve nullable accuracy.
- [ ] Run the focused unit tests and verify they pass.

**Task gate** The service must have no write dependency and no path that accepts client coordinates or radius.

### Task B4: Expose the API endpoint

**Files**
- Create `RoadGuardSystem.API/Controllers/ReportPossibleMatchesController.cs`.
- Modify API dependency registration and options binding only where required.
- Test `tests/RoadGuardSystem.ApiTests/Reports/ReportPossibleMatchesApiTests.cs`.

**Interfaces**
- Produces `GET /api/v1/projects/{projectId}/reports/{reportId}/possible-matches`.

- [ ] Write failing HTTP tests for 200 success, 401, 403, 404, 400, cursor conflict, and `Cache-Control: no-store`.
- [ ] Bind `evidenceId`, `limit`, and `cursor` from the query string.
- [ ] Return the service's status and problem-details `code` format used by existing controllers.
- [ ] Set no-store cache headers.
- [ ] Verify the endpoint does not accept or expose a client radius.
- [ ] Run focused API tests and Swagger contract tests.

**Task gate** The API route, authentication, authorization, pagination, and error body must be stable before lifecycle changes.

### Task B5: Guard `LINK_EXISTING` for completed repairs

**Files**
- Modify `RoadGuardSystem.Services/Implementations/Defects/CandidateDecisionService.cs`.
- Modify the narrow existing candidate repository interface and implementation if a read-only repair-state query is required.
- Reuse the existing `ReporterRepairProgress` projection in `RoadGuardSystem.Repositories/Implementations/Cases/ReporterRepairProgress.cs` rather than inventing a second repair status source.
- Test `tests/RoadGuardSystem.ApiTests/Reports/ReportPossibleMatchesDecisionApiTests.cs` and `tests/RoadGuardSystem.IntegrationTests/Repairs/ReportCandidateRepairGuardSqlTests.cs`.

**Interfaces**
- Produces the existing `CandidateDecisionService.DecideAsync` behavior with `409 repaired_defect_requires_recurrence_review` for an accepted repair target.

- [ ] Write failing tests for accepted repair target, active repair target, stale target version, and idempotent replay.
- [ ] Resolve the target Defect and its existing repair projection under the same source/target locks used by candidate decisions.
- [ ] Reject only the completed repair case. Preserve `KEEP_NEW`, `REJECT`, and valid `LINK_EXISTING` behavior.
- [ ] Preserve audit records and idempotency receipts.
- [ ] Run focused API and SQL tests, then run the existing CandidateDecision test group to detect regressions.

**Task gate** No decision behavior is considered complete until the existing AI and Report candidate decision tests remain green.

### Task B6: Verify Case grouping and end-to-end behavior

**Files**
- Test `tests/RoadGuardSystem.ApiTests/Cases/ReportPossibleMatchesCaseLinkApiTests.cs`.
- Test `tests/RoadGuardSystem.IntegrationTests/Reports/ReportPossibleMatchesEndToEndSqlTests.cs`.
- Do not modify Case workflow code unless a test exposes a contract defect in the existing path.

**Interfaces**
- Consumes the API from Tasks B4 and the existing Case link and Candidate decision endpoints.

- [ ] Test two reports in the same project and different source Cases being grouped into the target Case.
- [ ] Verify old active links are ended, new links are active, and report history remains.
- [ ] Verify stale Case ETag and source Case version return `412 concurrency_conflict`.
- [ ] Verify grouping preserves the target Case status and creates no Defect, task, notification or publication. The existing workflow moves an emptied source Case to Linked.
- [ ] Run the complete focused report and case API/SQL groups.

**Task gate** This task proves the new read API does not create an unintended workflow side effect.

### Task B7: Update FE handoff and project knowledge

**Files**
- Add the new endpoint and integration guide to the tracked deploy/fe-handoff/README-FOR-FE.md index.
- Create `deploy/fe-handoff/REPORT-POSSIBLE-MATCHES.md` as the focused Web/Mobile contract.
- Update the existing RoadGuardSystem-Development Knowledge Space entry for BE report matching with a concise append-only change log. Keep the Markdown spec, plan, and verification report as the source files in the repository.
- Do not place credentials, live IDs, or full test payload secrets in these files.

**Interfaces**
- Produces the FE request sequence, response examples, error handling, and explicit non-goals.

- [ ] Document source evidence selection and the new GET route.
- [ ] Document `radiusMeters` as server-owned and `GPS_MISSING` as a manual-review state.
- [ ] Document Case grouping and Report-to-Defect decisions separately.
- [ ] Document version, idempotency, replay, and conflict behavior.
- [ ] Document that FE must not calculate or override distance.
- [ ] Run Markdown/link checks and review for secret or live-data leakage.

**Task gate** FE can implement the flow from the handoff without reading BE source code.

### Task B8: Full verification and handoff report

**Files**
- No product code unless an in-scope verification fix is required.
- Create `docs/superpowers/reports/2026-11-29-report-possible-matches-verification.md`.

**Interfaces**
- Produces the exact base SHA, final SHA, test counts, skipped tests, and known limitations.

- [ ] Run `dotnet build` for the affected solution.
- [ ] Run focused unit, API, and SQL integration tests.
- [ ] Run `dotnet format --verify-no-changes --no-restore` for changed C# files.
- [ ] Run `git diff --check`.
- [ ] Verify the final diff contains only the approved matching feature and documentation.
- [ ] Run a two-pass self-review against the spec and this plan.
- [ ] Record any Docker, AI, deployment, or shared-server checks as `NOT RUN` unless explicitly performed later.
- [ ] Stop before push, deploy, seed, or server testing and present the report for owner review.

**Task gate** The work is ready for a separate owner decision about merge, CI, and deployment. It is not automatically deployed.

## Execution policy

After owner approval, execute B0 through B8 sequentially. At the end of each task, compare the implementation and tests with its task gate. Continue automatically only when the gate passes. Stop and report when a test, contract decision, schema decision, or ownership decision fails. Do not begin deployment or seed work as part of this plan.
