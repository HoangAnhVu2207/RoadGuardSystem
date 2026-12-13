using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Idempotency;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class SurveyV2PersistenceService : ISurveyV2Repository
{
    private readonly RoadGuardDbContext _context;
    private readonly IdempotencyOperationService _idempotency;
    private readonly SurveyScopePolicy _scopePolicy;

    public SurveyV2PersistenceService(RoadGuardDbContext context, IdempotencyOperationService idempotency)
    {
        _context = context;
        _idempotency = idempotency;
        _scopePolicy = new(context);
    }

    public async Task<SurveyV2PlanPersistenceResult> CreatePlanAsync(SurveyV2PlanCreationRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var outcome = await _idempotency.ExecuteWithWriteLockAsync(request.ActorUserId, request.ProjectId, "SurveyPlanV2Created", request.IdempotencyKey, request.RequestFingerprint,
                token => LockSurveyScopeAsync(request.ProjectId, request.SurveyType, request.RouteVersionId, request.Scope, token), async token =>
            {
                var scope = await ResolveScopeAsync(request.ProjectId, request.RouteVersionId, request.Scope, token);
                var selections = SurveyScopePolicy.ReadScope(request.ScopeJson) ?? throw new ScopeConflictException();
                var ranges = await _scopePolicy.ReadRangesAsync(selections, token);
                SurveyScopePolicy.CheckLength(ranges, selections);
                await _scopePolicy.CheckAvailableAsync(request.ProjectId, request.SurveyType,
                    scope.Items.Select(item => item.RoadSectionId).Distinct().ToArray(), ranges, token);

                var end = ScheduledEnd(request.PlannedAt, TimeSpan.FromHours(1), "plannedAt");
                var warranty = await ValidateBandScheduleAsync(request.ProjectId, scope.Items.Select(item => item.RoadSectionId), request.WarrantyId, request.PlannedAt, end, token);
                var slots = request.RecurrenceFrequency is null ? [] :
                    SurveyWarrantyCalendar.Generate(warranty, request.PlannedAt, end, request.RecurrenceFrequency);
                if (request.RecurrenceFrequency is not null && slots.Count == 0)
                    throw new SurveyScheduleException(new("survey_recurrence_empty", "recurrence",
                        warranty.Id, warranty.StartDate, warranty.EndDate, request.PlannedAt, end));

                var plan = SurveyPlan.Create(Guid.NewGuid(), request.ProjectId, scope.RoadSectionId, request.PlannedAt, end, request.SurveyType, SurveyPlanStatus.Planned, request.ScopeJson, scope.Items[0].RouteVersionId);
                plan.SetBandScope();
                plan.SetWarranty(warranty.Id);
                _context.SurveyPlans.Add(plan);
                _context.SurveyPlanScopes.AddRange(scope.Items.Select(item => SurveyPlanScope.Create(
                    Guid.NewGuid(),
                    plan.Id,
                    item.RouteVersionId,
                    item.SegmentSetId,
                    item.SegmentIdsJson,
                    item.TargetBand)));
                var occurrences = slots.Select((slot, index) => SurveyPlanOccurrence.Create(plan.Id, slot, index == 0 ? plan.Id : null)).ToArray();
                _context.SurveyPlanOccurrences.AddRange(occurrences);
                _context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), request.ActorUserId, DateTimeOffset.UtcNow, "survey_plan_created", "SurveyPlan", plan.Id, null, "{}", "V2 survey plan created", "p2-54", request.CorrelationId, ["projectId", "routeVersionId", "surveyType"]));
                await _context.SaveChangesAsync(token);
                var view = ToPlanView(plan) with
                {
                    Occurrences = occurrences.Length == 0 ? null : occurrences.Select(occurrence =>
                        ToOccurrenceView(occurrence, occurrence.SurveyPlanId is null ? null : plan.Status)).ToArray()
                };
                return (Guid.NewGuid(), JsonSerializer.Serialize(view));
            }, cancellationToken);
            return MapPlanOutcome(outcome);
        }
        catch (SurveyScopeRejected exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScopeProblem: exception.Problem); }
        catch (ScopeNotFoundException) { return new(SurveyV2PersistenceStatus.NotFound); }
        catch (ScopeConflictException) { return new(SurveyV2PersistenceStatus.SourceScopeConflict); }
        catch (SurveyScheduleException exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScheduleError: exception.Error); }
        catch (ArgumentException) { return new(SurveyV2PersistenceStatus.InvalidInput); }
        catch (DbUpdateException exception) when (IsActivePlanUniqueViolation(exception))
        {
            _context.ChangeTracker.Clear();
            return await ReadActivePlanConflictAsync(request, cancellationToken);
        }
    }

    public async Task<SurveyV2PlanPersistenceResult> PostponePlanAsync(SurveyV2PlanPostponementRequest request, CancellationToken cancellationToken = default)
    {
        var format = await _context.SurveyPlans.AsNoTracking().Where(p => p.Id == request.PlanId).Select(p => new { p.ScopeFormatVersion }).SingleOrDefaultAsync(cancellationToken);
        if (format is null) return new(SurveyV2PersistenceStatus.NotFound);
        if (format.ScopeFormatVersion != "BAND_V1") return new(SurveyV2PersistenceStatus.ScopeIncompatible);
        try
        {
            var outcome = await _idempotency.ExecuteAsync(request.ActorUserId, null, "SurveyPlanV2Postponed", request.IdempotencyKey, request.RequestFingerprint, async token =>
            {
                var plan = await _context.SurveyPlans.SingleOrDefaultAsync(candidate => candidate.Id == request.PlanId, token) ?? throw new ScopeNotFoundException();
                if (plan.ScopeFormatVersion != "BAND_V1") return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredPlanOutcome(SurveyV2PersistenceStatus.ScopeIncompatible, null)));
                if (!TryDecodeVersion(request.ExpectedVersion, out var expectedRowVersion) || !plan.RowVersion.SequenceEqual(expectedRowVersion))
                {
                    return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredPlanOutcome(SurveyV2PersistenceStatus.ConcurrencyConflict, null)));
                }

                _context.Entry(plan).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;

                var now = DateTimeOffset.UtcNow;
                if (request.PlannedAt is { } start)
                {
                    var end = ScheduledEnd(start, plan.PlannedEndAt - plan.PlannedStartAt, "plannedAt");
                    var occurrence = await _context.SurveyPlanOccurrences.SingleOrDefaultAsync(row => row.SurveyPlanId == plan.Id, token);
                    if (occurrence is not null && request.WarrantyId is { } requestedWarranty && requestedWarranty != plan.WarrantyId)
                        throw new SurveyScheduleException(new("survey_recurrence_invalid", "warrantyId"));

                    var roads = await (from scope in _context.SurveyPlanScopes
                                       join version in _context.RoadSectionVersions on scope.RouteSectionVersionId equals version.Id
                                       where scope.SurveyPlanId == plan.Id
                                       select version.RoadSectionId).Distinct().ToArrayAsync(token);
                    var warranty = await ValidateBandScheduleAsync(plan.ProjectId, roads.Length > 0 ? roads : [plan.RoadSectionId],
                        request.WarrantyId ?? plan.WarrantyId, start, end, token);
                    plan.Reschedule(start, end, warranty.Id);
                    occurrence?.Reschedule(start, end);
                }
                else
                {
                    plan.Postpone(null);
                }
                var postponement = SurveyPlanPostponement.Create(
                    Guid.NewGuid(),
                    plan.Id,
                    now,
                    request.Reason,
                    request.PlannedAt);
                _context.SurveyPlanPostponements.Add(postponement);
                _context.AuditLogs.Add(AuditLog.Create(
                    Guid.NewGuid(),
                    request.ActorUserId,
                    now,
                    "survey_plan_postponed",
                    "SurveyPlan",
                    plan.Id,
                    null,
                    JsonSerializer.Serialize(new { planId = plan.Id, status = plan.Status, reasonHash = Hash(request.Reason) }),
                    "V2 survey plan postponed",
                    "p2-55",
                    request.CorrelationId,
                    ["planId", "status", "reasonHash"]));
                await _context.SaveChangesAsync(token);
                var view = ToPlanView(plan) with { Occurrences = await ReadOccurrencesAsync(plan.Id, token) };
                return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredPlanOutcome(SurveyV2PersistenceStatus.Success, view)));
            }, cancellationToken);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(SurveyV2PersistenceStatus.IdempotentConflict);
            var stored = JsonSerializer.Deserialize<StoredPlanOutcome>(outcome.OutcomeJson) ?? throw new InvalidOperationException("Invalid survey plan outcome.");
            return new(outcome.Status == IdempotencyOperationStatus.Replayed && stored.Status == SurveyV2PersistenceStatus.Success ? SurveyV2PersistenceStatus.Replayed : stored.Status, stored.Plan);
        }
        catch (ScopeNotFoundException) { return new(SurveyV2PersistenceStatus.NotFound); }
        catch (SurveyScheduleException exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScheduleError: exception.Error); }
        catch (DbUpdateConcurrencyException) { _context.ChangeTracker.Clear(); return new(SurveyV2PersistenceStatus.ConcurrencyConflict); }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            return new(SurveyV2PersistenceStatus.Conflict, ScheduleError: new("survey_schedule_conflict", "plannedAt"));
        }
        catch (InvalidOperationException) { return new(SurveyV2PersistenceStatus.Conflict); }
    }

    public async Task<SurveyV2TaskPersistenceResult> CreateTaskAsync(SurveyV2TaskCreationRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var outcome = await _idempotency.ExecuteWithWriteLockAsync(request.ActorUserId, request.ProjectId, "SurveyTaskV2Created", request.IdempotencyKey, request.RequestFingerprint,
                token => LockSurveyScopeAsync(request.ProjectId, request.SurveyType, request.RouteVersionId, request.Scope, token), async token =>
            {
                SurveyPlan? plan = null;
                if (request.PlanId is Guid planId)
                {
                    plan = await _context.SurveyPlans.SingleOrDefaultAsync(
                        row => row.Id == planId && row.ProjectId == request.ProjectId, token) ?? throw new ScopeNotFoundException();
                    if (plan.ScopeFormatVersion != "BAND_V1" || plan.SurveyType != request.SurveyType)
                        throw new PlanMismatchException();
                    if (plan.SurveyType == SurveyType.Periodic)
                    {
                        var plannedScope = SurveyScopePolicy.ReadScope(plan.OutputRequirements) ?? throw new PlanMismatchException();
                        var plannedRanges = await _scopePolicy.ReadRangesAsync(plannedScope, token);
                        SurveyScopePolicy.CheckLength(plannedRanges, plannedScope, planId, request.OccurrenceId);
                        if (!await ScopeContainsAsync(request.ScopeJson, plan.OutputRequirements)) throw new PlanMismatchException();
                        if (request.OccurrenceId is null && await _context.SurveyPlanOccurrences.AsNoTracking().AnyAsync(
                                occurrence => occurrence.SeriesPlanId == planId || occurrence.SurveyPlanId == planId, token))
                            throw new SurveyScheduleException(new("survey_recurrence_invalid", "occurrenceId"));
                    }
                }

                var scope = await ResolveScopeAsync(request.ProjectId, request.RouteVersionId, request.Scope, token);
                var operatorIsEligible = await _context.Users.AsNoTracking().AnyAsync(
                    user => user.Id == request.OperatorId &&
                            user.RoleCode == UserRoleCode.DroneOperator &&
                            user.Status == UserStatus.Active,
                    token);
                if (!operatorIsEligible || !await HasMembershipAsync(request.OperatorId, request.ProjectId, token)) throw new OperatorNotFoundException();
                var accessPoint = request.AccessPointJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(request.AccessPointJson);
                var payload = JsonSerializer.Serialize(new { scope = JsonSerializer.Deserialize<JsonElement>(request.ScopeJson), accessPoint });
                var now = DateTimeOffset.UtcNow;
                var selections = SurveyScopePolicy.ReadScope(request.ScopeJson) ?? throw new ScopeConflictException();
                var ranges = await _scopePolicy.ReadRangesAsync(selections, token);
                var selectedPlanId = request.PlanId;
                if (selectedPlanId is null)
                {
                    SurveyScopePolicy.CheckLength(ranges, selections);
                    if (request.SurveyType == SurveyType.Periodic)
                        throw new SurveyScheduleException(new("survey_recurrence_invalid", "planId"));
                    await _scopePolicy.CheckAvailableAsync(request.ProjectId, request.SurveyType,
                        scope.Items.Select(item => item.RoadSectionId).Distinct().ToArray(), ranges, token);
                }
                if (plan is not null)
                {
                    if (plan.SurveyType != SurveyType.Periodic)
                        SurveyScopePolicy.CheckLength(ranges, selections, plan.Id, request.OccurrenceId);
                    if (!await ScopeContainsAsync(plan.OutputRequirements, request.ScopeJson)) throw new PlanMismatchException();
                    if (request.OccurrenceId is { } occurrenceId)
                    {
                        plan = await ResolveOccurrencePlanAsync(plan, occurrenceId, token);
                        if (await _context.SurveyRequests.AsNoTracking().AnyAsync(
                                task => task.SurveyPlanId == plan.Id && task.ParentTaskId == null, token))
                            throw new PlanStateException();
                    }
                    if (plan.Status != SurveyPlanStatus.Planned) throw new PlanStateException();
                    await ValidateBandScheduleAsync(plan.ProjectId, scope.Items.Select(item => item.RoadSectionId),
                        plan.WarrantyId, plan.PlannedStartAt, plan.PlannedEndAt, token);
                    if (request.DueAt is DateTimeOffset due && plan.WarrantyId is Guid warrantyId)
                        await ValidateBandScheduleAsync(plan.ProjectId, scope.Items.Select(item => item.RoadSectionId),
                            warrantyId, due, ScheduledEnd(due, TimeSpan.FromTicks(1), "dueAt"), token, "dueAt");
                    plan.MarkTaskCreated();
                    selectedPlanId = plan.Id;
                }
                var task = SurveyRequest.Create(Guid.NewGuid(), request.ProjectId, plan?.RoadSectionId ?? scope.RoadSectionId,
                    selectedPlanId, request.ActorUserId, request.SurveyType, SurveyRequestStatus.NewAssigned, now, request.DueAt,
                    payload, plan?.RoadSectionVersionId ?? scope.Items[0].RouteVersionId);
                task.SetBandScope();
                var assignment = SurveyAssignment.Create(Guid.NewGuid(), task.Id, request.OperatorId, request.ActorUserId, now, null, null, null, null, null);
                _context.SurveyRequests.Add(task);
                _context.SurveyAssignments.Add(assignment);
                EmitMobileAssignment(task, assignment);
                _context.SurveyRequestScopes.AddRange(scope.Items.Select(item => SurveyRequestScope.Create(
                    Guid.NewGuid(),
                    task.Id,
                    item.RouteVersionId,
                    item.SegmentSetId,
                    item.SegmentIdsJson,
                    item.TargetBand)));
                _context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), request.ActorUserId, now, "survey_task_created", "SurveyRequest", task.Id, null, "{}", "V2 survey task created", "p2-11", request.CorrelationId, ["projectId", "routeVersionId", "operatorId", "surveyType"]));
                await _context.SaveChangesAsync(token);
                var view = ToTaskView(task, assignment.OperatorUserId);
                return (Guid.NewGuid(), JsonSerializer.Serialize(view));
            }, cancellationToken);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(SurveyV2PersistenceStatus.IdempotentConflict);
            var view = JsonSerializer.Deserialize<SurveyV2TaskPersistenceView>(outcome.OutcomeJson) ?? throw new InvalidOperationException("Invalid survey task outcome.");
            return new(outcome.Status == IdempotencyOperationStatus.Replayed ? SurveyV2PersistenceStatus.Replayed : SurveyV2PersistenceStatus.Success, view);
        }
        catch (SurveyScopeRejected exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScopeProblem: exception.Problem); }
        catch (ScopeNotFoundException) { return new(SurveyV2PersistenceStatus.NotFound); }
        catch (ScopeConflictException) { return new(SurveyV2PersistenceStatus.SourceScopeConflict); }
        catch (SurveyScheduleException exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScheduleError: exception.Error); }
        catch (PlanMismatchException) { return new(SurveyV2PersistenceStatus.TaskPlanMismatch); }
        catch (PlanStateException) { return new(SurveyV2PersistenceStatus.PlanStateConflict); }
        catch (OperatorNotFoundException) { return new(SurveyV2PersistenceStatus.OperatorNotFound); }
        catch (ArgumentException) { return new(SurveyV2PersistenceStatus.InvalidInput); }
        catch (DbUpdateConcurrencyException) when (request.OccurrenceId is not null)
        {
            _context.ChangeTracker.Clear();
            return new(SurveyV2PersistenceStatus.Conflict, ScheduleError: new("survey_schedule_conflict", "occurrenceId"));
        }
        catch (DbUpdateException exception) when (request.OccurrenceId is not null && IsUniqueConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            return new(SurveyV2PersistenceStatus.Conflict, ScheduleError: new("survey_schedule_conflict", "occurrenceId"));
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception)) { return new(SurveyV2PersistenceStatus.Conflict); }
    }

    public async Task<SurveyV2TaskPersistenceView?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var row = await (
            from task in _context.SurveyRequests.AsNoTracking()
            join assignment in _context.SurveyAssignments.AsNoTracking() on task.Id equals assignment.SurveyRequestId
            where task.Id == taskId
            orderby assignment.EndedAt == null descending, assignment.AssignedAt descending, assignment.Id descending
            select new { task, assignment.OperatorUserId, assignment.EndedAt, assignment.RejectedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        // Multiple direct rounds are allowed; the singular field has no approved precedence.
        var children = await (from child in _context.SurveyRequests
                              join supplement in _context.SupplementarySurveyRequests on child.SupplementRequestId equals (Guid?)supplement.Id
                              where child.ParentTaskId == taskId && child.ProjectId == row.task.ProjectId &&
                                  child.SurveyType == SurveyType.Supplementary && supplement.SurveyRequestId == taskId
                              select child.Id).Take(2).ToArrayAsync(cancellationToken);
        Guid? supplementTaskId = children.Length == 1 ? children[0] : null;

        var scopeRows = await _context.SurveyRequestScopes
            .AsNoTracking()
            .Where(scope => scope.SurveyRequestId == taskId)
            .OrderBy(scope => scope.Id)
            .ToListAsync(cancellationToken);

        if (scopeRows.Count == 0) return ToTaskView(row.task, row.OperatorUserId) with
        {
            AssignmentIsActive = row.EndedAt is null,
            AssignmentWasDeclined = row.RejectedAt is not null,
            SupplementTaskId = supplementTaskId
        };

        JsonElement? accessPoint = null;
        try
        {
            using var payload = JsonDocument.Parse(row.task.OutputRequirements);
            if (payload.RootElement.TryGetProperty("accessPoint", out var accessPointElement) && accessPointElement.ValueKind != JsonValueKind.Null)
            {
                accessPoint = accessPointElement.Clone();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        var scopes = scopeRows.Select(scope => new
        {
            routeVersionId = scope.RouteSectionVersionId,
            segmentSetId = scope.SegmentSetId,
            segmentIds = JsonSerializer.Deserialize<JsonElement>(scope.SegmentIdsJson),
            targetBand = scope.TargetBand
        });
        var normalizedPayload = JsonSerializer.Serialize(new { scope = scopes, accessPoint });
        return ToTaskView(row.task, row.OperatorUserId, normalizedPayload) with
        {
            AssignmentIsActive = row.EndedAt is null,
            AssignmentWasDeclined = row.RejectedAt is not null,
            SupplementTaskId = supplementTaskId
        };
    }

    public async Task<SurveyV2TaskPagePersistenceResult> ListMyTasksAsync(Guid operatorUserId, string? cursor, int limit, RoadGuardSystem.Repositories.Mobile.MobileTaskListFilter? filter = null, CancellationToken cancellationToken = default)
    {
        if (operatorUserId == Guid.Empty || limit is < 1 or > 100) throw new ArgumentException("Survey task list parameters are invalid.");
        filter = (filter ?? new()).Normalize(true);
        var binding = filter.Binding(operatorUserId, "operator-survey", limit);
        var decoded = RoadGuardSystem.Repositories.Mobile.MobileTaskListFilter.Decode(cursor, binding);
        var cursorRequestedAt = decoded.At;
        var cursorId = decoded.Id ?? Guid.Empty;
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
        var query =
            from task in _context.SurveyRequests.AsNoTracking()
            join assignment in _context.SurveyAssignments.AsNoTracking() on task.Id equals assignment.SurveyRequestId
            join project in _context.Projects.AsNoTracking() on task.ProjectId equals project.Id
            where assignment.OperatorUserId == operatorUserId && assignment.EndedAt == null && task.ScopeFormatVersion == "BAND_V1"
            where _context.ProjectMembers.Any(m => m.ProjectId == task.ProjectId && m.UserId == operatorUserId && m.RoleCode == UserRoleCode.DroneOperator &&
                m.Status == ProjectMemberStatus.Active && m.ValidFrom <= today && (m.ValidTo == null || m.ValidTo >= today))
            where !cursorRequestedAt.HasValue || task.RequestedAt > cursorRequestedAt.Value || task.RequestedAt == cursorRequestedAt.Value && task.Id.CompareTo(cursorId) > 0
            select new { task, assignment.OperatorUserId, ProjectName = project.Name };
        if (filter.Status is not null)
        {
            var taskStatus = Enum.Parse<SurveyRequestStatus>(filter.Status.Replace("_", ""), true);
            query = query.Where(x => x.task.Status == taskStatus);
        }
        if (filter.StatusGroup == "WAITING") query = query.Where(x => x.task.Status == SurveyRequestStatus.NewAssigned || x.task.Status == SurveyRequestStatus.Reassigned);
        if (filter.StatusGroup == "IN_PROGRESS") query = query.Where(x => x.task.Status == SurveyRequestStatus.Accepted || x.task.Status == SurveyRequestStatus.InProgress);
        if (filter.StatusGroup == "SUBMITTED") query = query.Where(x => x.task.Status == SurveyRequestStatus.Submitted);
        if (filter.StatusGroup == "SUPPLEMENT_REQUIRED") query = query.Where(x => x.task.Status == SurveyRequestStatus.SupplementRequired);
        if (filter.StatusGroup == "COMPLETED") query = query.Where(x => x.task.Status == SurveyRequestStatus.Completed);
        if (filter.StatusGroup == "OTHER") query = query.Where(x => x.task.Status != SurveyRequestStatus.NewAssigned && x.task.Status != SurveyRequestStatus.Reassigned && x.task.Status != SurveyRequestStatus.Accepted && x.task.Status != SurveyRequestStatus.InProgress && x.task.Status != SurveyRequestStatus.Submitted && x.task.Status != SurveyRequestStatus.SupplementRequired && x.task.Status != SurveyRequestStatus.Completed);
        if (filter.Search is not null) query = query.Where(x => EF.Functions.Collate(x.task.Id.ToString(), "Latin1_General_100_CI_AS").Contains(filter.Search) || EF.Functions.Collate(x.ProjectName, "Latin1_General_100_CI_AS").Contains(filter.Search));
        var rows = await query.OrderBy(x => x.task.RequestedAt).ThenBy(x => x.task.Id).Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        var taskIds = rows.Select(row => row.task.Id).ToArray();
        var scopeRows = await _context.SurveyRequestScopes.AsNoTracking()
            .Where(scope => taskIds.Contains(scope.SurveyRequestId))
            .OrderBy(scope => scope.Id)
            .ToListAsync(cancellationToken);
        var scopesByTask = scopeRows.GroupBy(scope => scope.SurveyRequestId).ToDictionary(group => group.Key, group => group.ToArray());
        var items = rows.Select(row =>
        {
            if (!scopesByTask.TryGetValue(row.task.Id, out var scopes) || scopes.Length == 0) return ToTaskView(row.task, row.OperatorUserId) with { ProjectName = row.ProjectName, ParentTaskId = row.task.ParentTaskId };
            var payloadScopes = scopes.Select(scope => new
            {
                routeVersionId = scope.RouteSectionVersionId,
                segmentSetId = scope.SegmentSetId,
                segmentIds = JsonSerializer.Deserialize<JsonElement>(scope.SegmentIdsJson),
                targetBand = scope.TargetBand
            });
            return ToTaskView(row.task, row.OperatorUserId, JsonSerializer.Serialize(new { scope = payloadScopes })) with { ProjectName = row.ProjectName, ParentTaskId = row.task.ParentTaskId };
        }).ToArray();
        var nextCursor = hasMore && rows.Count > 0 ? RoadGuardSystem.Repositories.Mobile.MobileTaskListFilter.Encode(binding, rows[^1].task.RequestedAt, rows[^1].task.Id) : null;
        return new(items, nextCursor, DateTimeOffset.UtcNow);
    }

    public async Task<SurveyV2TaskPersistenceResult> MutateTaskAsync(SurveyV2TaskMutationRequest request, CancellationToken cancellationToken = default)
    {
        if (request.ActorUserId == Guid.Empty || request.TaskId == Guid.Empty) return new(SurveyV2PersistenceStatus.InvalidInput);
        var projectId = await _context.SurveyRequests.AsNoTracking()
            .Where(task => task.Id == request.TaskId)
            .Select(task => (Guid?)task.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);
        if (projectId is null) return new(SurveyV2PersistenceStatus.NotFound);
        if (!await _context.SurveyRequests.AsNoTracking().AnyAsync(t => t.Id == request.TaskId && t.ScopeFormatVersion == "BAND_V1", cancellationToken))
            return new(SurveyV2PersistenceStatus.ScopeIncompatible);

        try
        {
            var outcome = await ExecuteTaskMutationAsync(request, projectId.Value, async token =>
            {
                // Serialize supplement commands even after the parent is already SUPPLEMENT_REQUIRED.
                var taskQuery = request.Operation == "supplement"
                    ? _context.SurveyRequests.FromSqlInterpolated($"SELECT * FROM [SurveyRequests] WITH (UPDLOCK, HOLDLOCK) WHERE [Id]={request.TaskId}")
                    : _context.SurveyRequests;
                var task = await taskQuery.SingleOrDefaultAsync(candidate => candidate.Id == request.TaskId, token)
                    ?? throw new ScopeNotFoundException();
                if (task.ScopeFormatVersion != "BAND_V1") return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.ScopeIncompatible, null)));
                var assignment = await _context.SurveyAssignments
                    .Where(candidate => candidate.SurveyRequestId == task.Id)
                    .OrderByDescending(candidate => candidate.EndedAt == null)
                    .ThenByDescending(candidate => candidate.AssignedAt)
                    .FirstOrDefaultAsync(token)
                    ?? throw new ScopeNotFoundException();
                if (!TryDecodeVersion(request.ExpectedVersion, out var expectedRowVersion) || !task.RowVersion.SequenceEqual(expectedRowVersion))
                {
                    return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.ConcurrencyConflict, null)));
                }

                _context.Entry(task).Property(value => value.RowVersion).OriginalValue = expectedRowVersion;
                var now = DateTimeOffset.UtcNow;
                Guid? supplementTaskId = null;
                switch (request.Operation)
                {
                    case "complete":
                        if (assignment.EndedAt != null) throw new InvalidOperationException("Current assignment required for completion.");
                        await CompleteTaskInTransactionAsync(request, task, token);
                        break;
                    case "accept":
                        if (assignment.EndedAt is not null || assignment.OperatorUserId != request.ActorUserId) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Conflict, null)));
                        assignment.Accept(now);
                        task.Accept();
                        break;
                    case "decline":
                        if (assignment.EndedAt is not null || assignment.OperatorUserId != request.ActorUserId || string.IsNullOrWhiteSpace(request.Reason)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Conflict, null)));
                        assignment.Reject(now, request.Reason);
                        task.MarkRejected();
                        break;
                    case "cancel":
                        var hasServerConfirmedDataset = await (
                            from survey in _context.Surveys.AsNoTracking()
                            join dataVersion in _context.SurveyDataVersions.AsNoTracking() on survey.Id equals dataVersion.SurveyId
                            where survey.SurveyRequestId == task.Id && dataVersion.Status == SurveyDataVersionStatus.ServerConfirmed
                            select dataVersion.Id)
                            .AnyAsync(token);
                        if (hasServerConfirmedDataset) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Conflict, null)));
                        task.Cancel(request.Reason ?? string.Empty, now);
                        break;
                    case "reassign":
                        if (await _context.Surveys.AsNoTracking().AnyAsync(survey => survey.SurveyRequestId == task.Id, token) ||
                            await _context.SurveyRequests.AsNoTracking().AnyAsync(childTask => childTask.ParentTaskId == task.Id, token))
                            return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Conflict, null)));
                        if (request.OperatorId is null || string.IsNullOrWhiteSpace(request.Reason)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.InvalidInput, null)));
                        var eligible = await _context.Users.AsNoTracking().AnyAsync(user => user.Id == request.OperatorId.Value && user.RoleCode == UserRoleCode.DroneOperator && user.Status == UserStatus.Active, token);
                        if (!eligible || !await HasMembershipAsync(request.OperatorId.Value, task.ProjectId, token)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.OperatorNotFound, null)));
                        if (request.DueAt is DateTimeOffset updatedDueAt)
                            await ValidatePinnedTaskInstantAsync(task, updatedDueAt, "dueAt", token);
                        if (assignment.EndedAt is null) assignment.EndForReassignment(now, request.Reason);
                        var replacement = SurveyAssignment.Create(Guid.NewGuid(), task.Id, request.OperatorId.Value, request.ActorUserId, now, null, null, null, null, null);
                        _context.SurveyAssignments.Add(replacement);
                        task.MarkReassigned();
                        if (request.DueAt is { } reassignedDueAt) task.ChangeDueAt(reassignedDueAt);
                        assignment = replacement;
                        EmitMobileAssignment(task, replacement);
                        break;
                    case "supplement":
                        if (request.OperatorId is null || string.IsNullOrWhiteSpace(request.Reason) || string.IsNullOrWhiteSpace(request.ScopeJson)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.InvalidInput, null)));
                        var supplementOperatorEligible = await _context.Users.AsNoTracking().AnyAsync(user => user.Id == request.OperatorId.Value && user.RoleCode == UserRoleCode.DroneOperator && user.Status == UserStatus.Active, token);
                        if (!supplementOperatorEligible || !await HasMembershipAsync(request.OperatorId.Value, task.ProjectId, token)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.OperatorNotFound, null)));
                        if (!await IsDatasetScopeWithinTaskAsync(task.Id, request.ScopeJson, token)) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.InvalidInput, null)));
                        var surveyId = await _context.Surveys.AsNoTracking().Where(survey => survey.SurveyRequestId == task.Id).Select(survey => (Guid?)survey.Id).SingleOrDefaultAsync(token);
                        if (surveyId is null) return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.NotFound, null)));
                        var childScopes = JsonSerializer.Deserialize<DatasetScopeItem[]>(request.ScopeJson, DatasetScopeJsonOptions) ?? [];
                        if (await GpsSupplementConflictAsync(task, surveyId.Value, childScopes, request.DueAt, now, token))
                            return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Conflict, null)));
                        await CheckSupplementLengthAsync(task.Id, childScopes, token);
                        if (request.DueAt is { } supplementDueAt)
                            await ValidatePinnedTaskInstantAsync(task, supplementDueAt, "dueAt", token);
                        var round = (await _context.SupplementarySurveyRequests.AsNoTracking().Where(item => item.SurveyId == surveyId.Value).MaxAsync(item => (int?)item.RoundNo, token) ?? 0) + 1;
                        var supplement = SupplementarySurveyRequest.Create(Guid.NewGuid(), surveyId.Value, task.Id, request.ActorUserId, request.Reason, JsonSerializer.Serialize(new { scope = JsonSerializer.Deserialize<JsonElement>(request.ScopeJson), operatorId = request.OperatorId }), round, SupplementarySurveyRequestStatus.Requested, null, null, "Original source remains immutable.");
                        _context.SupplementarySurveyRequests.Add(supplement);
                        var child = SurveyRequest.Create(Guid.NewGuid(), task.ProjectId, task.RoadSectionId, null, request.ActorUserId, SurveyType.Supplementary,
                            SurveyRequestStatus.NewAssigned, now, request.DueAt ?? task.DueAt, JsonSerializer.Serialize(new { scope = JsonSerializer.Deserialize<JsonElement>(request.ScopeJson), accessPoint = ReadAccessPoint(task.OutputRequirements) }), task.RoadSectionVersionId);
                        child.SetBandScope(task.Id, supplement.Id);
                        _context.SurveyRequests.Add(child);
                        var childAssignment = SurveyAssignment.Create(Guid.NewGuid(), child.Id, request.OperatorId.Value, request.ActorUserId, now, null, null, null, null, null);
                        _context.SurveyAssignments.Add(childAssignment);
                        EmitMobileAssignment(child, childAssignment);
                        _context.SurveyRequestScopes.AddRange(childScopes.Select(s => SurveyRequestScope.Create(Guid.NewGuid(), child.Id, s.RouteVersionId, s.SegmentSetId, JsonSerializer.Serialize(s.SegmentIds), s.TargetBand)));
                        supplementTaskId = child.Id;
                        task.MarkSupplementRequired();
                        break;
                    default:
                        return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.InvalidInput, null)));
                }

                _context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), request.ActorUserId, now, $"survey_task_{request.Operation}", "SurveyRequest", task.Id, null, request.Operation == "complete" ? JsonSerializer.Serialize(new { operation = request.Operation, taskId = task.Id, datasetId = request.DatasetId, assessmentId = request.AssessmentId }) : JsonSerializer.Serialize(new { operation = request.Operation, taskId = task.Id }), request.Operation == "complete" ? request.Reason : "V2 survey task workflow transition", $"p2-{request.Operation}", request.CorrelationId, ["operation", "taskId", "datasetId", "assessmentId"]));
                await _context.SaveChangesAsync(token);
                var view = ToTaskView(task, assignment.OperatorUserId) with { SupplementTaskId = supplementTaskId };
                return (Guid.NewGuid(), JsonSerializer.Serialize(new StoredTaskOutcome(SurveyV2PersistenceStatus.Success, view)));
            }, cancellationToken);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(SurveyV2PersistenceStatus.IdempotentConflict);
            var stored = JsonSerializer.Deserialize<StoredTaskOutcome>(outcome.OutcomeJson) ?? throw new InvalidOperationException("Invalid survey task outcome.");
            return new(outcome.Status == IdempotencyOperationStatus.Replayed && stored.Status == SurveyV2PersistenceStatus.Success ? SurveyV2PersistenceStatus.Replayed : stored.Status, stored.Task);
        }
        catch (SurveyScopeRejected exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScopeProblem: exception.Problem); }
        catch (TaskGpsCompletionBlocked exception) { return new(SurveyV2PersistenceStatus.Conflict, ReasonCode: exception.Message); }
        catch (JsonException) when (request.Operation == "complete") { return new(SurveyV2PersistenceStatus.Conflict); }
        catch (SurveyScheduleException exception) { return new(SurveyV2PersistenceStatus.InvalidInput, ScheduleError: exception.Error); }
        catch (UnauthorizedAccessException) { return new(SurveyV2PersistenceStatus.Forbidden); }
        catch (ScopeNotFoundException) { return new(SurveyV2PersistenceStatus.NotFound); }
        catch (DbUpdateConcurrencyException) { _context.ChangeTracker.Clear(); return new(SurveyV2PersistenceStatus.ConcurrencyConflict); }
        catch (ArgumentException) { return new(SurveyV2PersistenceStatus.InvalidInput); }
        catch (InvalidOperationException) { return new(SurveyV2PersistenceStatus.Conflict); }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception)) { return new(SurveyV2PersistenceStatus.Conflict); }
    }

    public Task<Guid?> GetPlanProjectIdAsync(Guid planId, CancellationToken cancellationToken = default)
        => _context.SurveyPlans.AsNoTracking().Where(plan => plan.Id == planId).Select(plan => (Guid?)plan.ProjectId).SingleOrDefaultAsync(cancellationToken);

    public async Task<SurveyV2PlanPersistenceView?> ReadPlanAsync(Guid id, CancellationToken token = default)
    {
        var plan = await _context.SurveyPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.ScopeFormatVersion == "BAND_V1", token);
        if (plan is null) return null;
        var basis = await _context.AuditLogs.AsNoTracking().Where(x => x.EntityId == id && x.EntityType == "SurveyPlan" && x.EventType == "survey_plan_completed").Select(x => x.AfterSnapshot).SingleOrDefaultAsync(token);
        return ToPlanView(plan) with
        {
            Completion = basis is null ? null : JsonSerializer.Deserialize<SurveyPlanCompletionRecord>(basis, DatasetScopeJsonOptions),
            Occurrences = await ReadOccurrencesAsync(plan.Id, token)
        };
    }

    private Task LockSurveyScopeAsync(Guid projectId, SurveyType surveyType, Guid routeVersionId,
        IReadOnlyList<SurveyV2ScopeRequest>? scope, CancellationToken token)
        => _scopePolicy.LockRouteVersionsAsync(projectId, surveyType,
            scope?.Select(item => item.RouteVersionId).Distinct().ToArray() ?? [routeVersionId], token);

    private async Task<ScopeResolution> ResolveScopeAsync(Guid projectId, Guid routeVersionId, IReadOnlyList<SurveyV2ScopeRequest>? requestedScope, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || routeVersionId == Guid.Empty || requestedScope is not { Count: > 0 })
        {
            throw new ScopeConflictException();
        }

        var items = requestedScope;
        if (!items.Any(item => item.RouteVersionId == routeVersionId))
        {
            throw new ScopeConflictException();
        }

        var routeVersionIds = items.Select(item => item.RouteVersionId).Distinct().ToArray();
        var resolved = await (from project in _context.Projects.AsNoTracking()
                              join section in _context.RoadSections.AsNoTracking() on project.Id equals section.ProjectId
                              join version in _context.RoadSectionVersions.AsNoTracking() on section.Id equals version.RoadSectionId
                              where project.Id == projectId && routeVersionIds.Contains(version.Id) && version.IsCurrent
                              select new { RouteVersionId = version.Id, RoadSectionId = section.Id })
            .ToDictionaryAsync(value => value.RouteVersionId, value => value.RoadSectionId, cancellationToken);
        if (resolved.Count != routeVersionIds.Length)
        {
            var projectExists = await _context.Projects.AsNoTracking().AnyAsync(project => project.Id == projectId, cancellationToken);
            throw projectExists ? new ScopeConflictException() : new ScopeNotFoundException();
        }

        var resolvedItems = new List<ResolvedScopeItem>(items.Count);
        foreach (var item in items)
        {
            Guid[] segmentIds;
            try
            {
                segmentIds = JsonSerializer.Deserialize<Guid[]>(item.SegmentIdsJson) ?? [];
            }
            catch (JsonException)
            {
                throw new ScopeConflictException();
            }

            var publishedSet = await _context.RoadSegmentSets.AsNoTracking()
                .AnyAsync(set => set.Id == item.SegmentSetId &&
                                 set.RoadSectionVersionId == item.RouteVersionId &&
                                 set.Status == "PUBLISHED", cancellationToken);
            if (!publishedSet || segmentIds.Length == 0)
            {
                throw new ScopeConflictException();
            }

            var segmentCount = await _context.RoadSegments.AsNoTracking()
                .CountAsync(segment => segment.SegmentSetId == item.SegmentSetId &&
                                       segment.RoadSectionVersionId == item.RouteVersionId &&
                                       segmentIds.Contains(segment.Id), cancellationToken);
            if (segmentCount != segmentIds.Distinct().Count())
            {
                throw new ScopeConflictException();
            }

            resolvedItems.Add(new ResolvedScopeItem(
                item.RouteVersionId,
                item.SegmentSetId,
                item.SegmentIdsJson,
                item.TargetBand,
                resolved[item.RouteVersionId]));
        }
        return new ScopeResolution(resolvedItems[0].RoadSectionId, resolvedItems);
    }

    private static SurveyV2PlanPersistenceResult MapPlanOutcome(IdempotencyOperationResult outcome)
    {
        if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(SurveyV2PersistenceStatus.IdempotentConflict);
        var view = JsonSerializer.Deserialize<SurveyV2PlanPersistenceView>(outcome.OutcomeJson) ?? throw new InvalidOperationException("Invalid survey plan outcome.");
        return new(outcome.Status == IdempotencyOperationStatus.Replayed ? SurveyV2PersistenceStatus.Replayed : SurveyV2PersistenceStatus.Success, view);
    }

    private static SurveyV2PlanPersistenceView ToPlanView(SurveyPlan plan)
        => new(plan.Id, plan.ProjectId, plan.OutputRequirements, plan.PlannedStartAt, plan.Status.ToString(), Version(plan), SurveyTypeWire.Code(plan.SurveyType), WarrantyId: plan.WarrantyId);

    private static SurveyV2TaskPersistenceView ToTaskView(SurveyRequest task, Guid operatorId)
        => ToTaskView(task, operatorId, task.OutputRequirements);

    private static SurveyV2TaskPersistenceView ToTaskView(SurveyRequest task, Guid operatorId, string outputRequirements)
        => new(task.Id, task.ProjectId, outputRequirements, operatorId, task.Status.ToString(), Version(task), task.DueAt, ReadAccessPoint(task.OutputRequirements)?.GetRawText()) { ParentTaskId = task.ParentTaskId, SurveyType = SurveyTypeWire.Code(task.SurveyType) };
    private static JsonElement? ReadAccessPoint(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("accessPoint", out var point) && point.ValueKind != JsonValueKind.Null ? point.Clone() : null;
    }

    private static string Version(SurveyPlan plan) => Convert.ToBase64String(plan.RowVersion);
    private Task<bool> HasMembershipAsync(Guid actor, Guid project, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return _context.ProjectMembers.AsNoTracking().AnyAsync(m => m.ProjectId == project && m.UserId == actor && m.RoleCode == UserRoleCode.DroneOperator &&
            m.Status == ProjectMemberStatus.Active && m.ValidFrom <= today && (m.ValidTo == null || m.ValidTo >= today), token);
    }
    private static Task<bool> ScopeContainsAsync(string parent, string child)
    {
        var parents = JsonSerializer.Deserialize<DatasetScopeItem[]>(parent, DatasetScopeJsonOptions) ?? [];
        var children = JsonSerializer.Deserialize<DatasetScopeItem[]>(child, DatasetScopeJsonOptions) ?? [];
        return Task.FromResult(children.Length > 0 && children.All(c => parents.Any(p => p.RouteVersionId == c.RouteVersionId && p.SegmentSetId == c.SegmentSetId && p.TargetBand == c.TargetBand && c.SegmentIds.All(p.SegmentIds.Contains))));
    }
    private static string Version(SurveyRequest task) => Convert.ToBase64String(task.RowVersion);
    private static string Hash(string value) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool TryDecodeVersion(string value, out byte[] rowVersion)
    {
        try
        {
            rowVersion = Convert.FromBase64String(value.Trim().Trim('"'));
            return rowVersion.Length > 0;
        }
        catch (FormatException)
        {
            rowVersion = [];
            return false;
        }
    }

    private static string EncodeCursor(DateTimeOffset requestedAt, Guid id)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new TaskCursor(requestedAt, id))));

    private static TaskCursor? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var decoded = JsonSerializer.Deserialize<TaskCursor>(json);
            if (decoded is null || decoded.Id == Guid.Empty || decoded.RequestedAt == default)
            {
                throw new ArgumentException("Cursor is invalid.");
            }

            return decoded;
        }
        catch (FormatException exception) { throw new ArgumentException("Cursor is invalid.", exception); }
        catch (JsonException exception) { throw new ArgumentException("Cursor is invalid.", exception); }
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        Exception? current = exception;
        while (current is not null)
        {
            if (current is SqlException { Number: 2601 or 2627 }) return true;
            current = current.InnerException;
        }
        return false;
    }

    private sealed record StoredPlanOutcome(SurveyV2PersistenceStatus Status, SurveyV2PlanPersistenceView? Plan);
    private sealed record StoredTaskOutcome(SurveyV2PersistenceStatus Status, SurveyV2TaskPersistenceView? Task);
    private sealed record TaskCursor(DateTimeOffset RequestedAt, Guid Id);
    private sealed record ResolvedScopeItem(Guid RouteVersionId, Guid SegmentSetId, string SegmentIdsJson, string TargetBand, Guid RoadSectionId);
    private sealed record ScopeResolution(Guid RoadSectionId, IReadOnlyList<ResolvedScopeItem> Items);
    private sealed class ScopeNotFoundException : Exception;
    private sealed class ScopeConflictException : Exception;
    private sealed class PlanMismatchException : Exception;
    private sealed class PlanStateException : Exception;
    private sealed class OperatorNotFoundException : Exception;
}
