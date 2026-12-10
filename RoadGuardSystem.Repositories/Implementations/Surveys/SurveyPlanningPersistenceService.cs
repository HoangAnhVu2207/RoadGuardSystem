using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Surveys;

/// <summary>
/// Persists already-authorized survey planning commands with one durable audit and idempotency outcome.
/// Authorization and HTTP error mapping remain in Services/API.
/// </summary>
public sealed class SurveyPlanningPersistenceService : ISurveyPlanningRepository
{
    private const string PlanOperation = "SurveyPlanCreated";
    private const string RequestOperation = "SurveyRequestCreated";
    private const string PostponementOperation = "SurveyPlanPostponed";
    private readonly RoadGuardDbContext _context;
    private readonly IdempotencyOperationService _idempotency;
    private readonly SurveyScopePolicy _scopePolicy;

    public SurveyPlanningPersistenceService(
        RoadGuardDbContext context,
        IdempotencyOperationService idempotency)
    {
        _context = context;
        _idempotency = idempotency;
        _scopePolicy = new(context);
    }

    public async Task<SurveyPlanPersistenceResult> CreatePlanAsync(
        SurveyPlanCreationPersistenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ActorUserId == Guid.Empty || request.ProjectId == Guid.Empty ||
            request.RoadSectionId == Guid.Empty || request.RoadSectionVersionId == Guid.Empty ||
            request.OperationId == Guid.Empty)
        {
            return new(SurveyPlanPersistenceStatus.InvalidInput);
        }

        try
        {
            var outcome = await _idempotency.ExecuteWithWriteLockAsync(
                request.ActorUserId,
                request.ProjectId,
                PlanOperation,
                request.IdempotencyKey,
                request.RequestFingerprint,
                token => _scopePolicy.LockRoadAsync(request.ProjectId, request.SurveyType, request.RoadSectionId, token),
                async operationCancellationToken =>
                {
                    await EnsureProjectAndRoadSectionAsync(
                        request.ProjectId,
                        request.RoadSectionId,
                        request.RoadSectionVersionId,
                        operationCancellationToken);
                    // This legacy route stores opaque output requirements, so it cannot prove scopes are disjoint.
                    await _scopePolicy.CheckAvailableAsync(request.ProjectId, request.SurveyType,
                        [request.RoadSectionId], null, operationCancellationToken);
                    var warranty = await SurveyWarrantyPolicy.ValidateAsync(
                        _context, request.ProjectId, request.RoadSectionId, request.WarrantyId,
                        request.PlannedStartAt, request.PlannedEndAt, "plannedStartAt", operationCancellationToken);
                    var plan = SurveyPlan.Create(
                        Guid.NewGuid(),
                        request.ProjectId,
                        request.RoadSectionId,
                        request.PlannedStartAt,
                        request.PlannedEndAt,
                        request.SurveyType,
                        SurveyPlanStatus.Planned,
                        request.OutputRequirements,
                        request.RoadSectionVersionId);
                    plan.SetWarranty(warranty.Id);
                    _context.SurveyPlans.Add(plan);
                    var now = DateTimeOffset.UtcNow;
                    _context.AuditLogs.Add(AuditLog.Create(
                        Guid.NewGuid(),
                        request.ActorUserId,
                        now,
                        "survey_plan_created",
                        "SurveyPlan",
                        plan.Id,
                        null,
                        PlanAuditSnapshot(plan),
                        "Survey plan created",
                        "P1-22.persistence",
                        request.CorrelationId,
                        ["projectId", "roadSectionId", "roadSectionVersionId", "plannedStartAt", "plannedEndAt", "surveyType", "outputRequirementsHash"]));
                    var view = ToPlanView(plan);
                    return (request.OperationId, JsonSerializer.Serialize(view));
                },
                cancellationToken);
            return new(
                outcome.Status == IdempotencyOperationStatus.Executed
                    ? SurveyPlanPersistenceStatus.Success
                    : outcome.Status == IdempotencyOperationStatus.Replayed
                        ? SurveyPlanPersistenceStatus.Replayed
                        : SurveyPlanPersistenceStatus.IdempotentConflict,
                Deserialize<SurveyPlanPersistenceView>(outcome.OutcomeJson));
        }
        catch (SurveyScopeRejected exception)
        {
            return new(SurveyPlanPersistenceStatus.Conflict, ScopeProblem: exception.Problem);
        }
        catch (ScopeNotFoundException)
        {
            return new(SurveyPlanPersistenceStatus.NotFound);
        }
        catch (ScopeConflictException)
        {
            return new(SurveyPlanPersistenceStatus.ScopeConflict);
        }
        catch (SurveyScheduleException exception)
        {
            var error = exception.Error;
            var start = request.PlannedStartAt.ToUniversalTime();
            var pointsToEnd = error switch
            {
                { Code: "survey_time_range_invalid" } => start != default,
                { Code: "survey_outside_warranty", WarrantyId: { } id, WarrantyStartDate: { } firstDay, WarrantyEndDate: { } lastDay } =>
                    SurveyWarrantyCalendar.Contains(new(id, firstDay, lastDay), start, start.AddTicks(1)),
                _ => false
            };
            return new(SurveyPlanPersistenceStatus.InvalidInput, ScheduleError: pointsToEnd ? error with { Field = "plannedEndAt" } : error);
        }
        catch (ArgumentException)
        {
            return new(SurveyPlanPersistenceStatus.InvalidInput);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            return new(SurveyPlanPersistenceStatus.Conflict);
        }
    }

    public async Task<SurveyRequestPersistenceResult> CreateRequestAsync(
        SurveyRequestCreationPersistenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ActorUserId == Guid.Empty || request.ProjectId == Guid.Empty ||
            request.RoadSectionId == Guid.Empty || request.RoadSectionVersionId == Guid.Empty ||
            request.OperationId == Guid.Empty)
        {
            return new(SurveyRequestPersistenceStatus.InvalidInput);
        }

        try
        {
            var outcome = await _idempotency.ExecuteAsync(
                request.ActorUserId,
                request.ProjectId,
                RequestOperation,
                request.IdempotencyKey,
                request.RequestFingerprint,
                async operationCancellationToken =>
                {
                    await EnsureProjectAndRoadSectionAsync(
                        request.ProjectId,
                        request.RoadSectionId,
                        request.RoadSectionVersionId,
                        operationCancellationToken);
                    if (request.SurveyPlanId is { } planId)
                    {
                        var plan = await _context.SurveyPlans.SingleOrDefaultAsync(
                            candidate => candidate.Id == planId,
                            operationCancellationToken) ?? throw new ScopeNotFoundException();
                        if (plan.ProjectId != request.ProjectId || plan.RoadSectionId != request.RoadSectionId ||
                            plan.RoadSectionVersionId != request.RoadSectionVersionId ||
                            plan.SurveyType != request.SurveyType)
                        {
                            throw new ScopeConflictException();
                        }

                        if (plan.ScopeFormatVersion == "BAND_V1" && plan.SurveyType == SurveyType.Periodic)
                            throw new LegacyPeriodicRequestConflictException();

                        if (request.HasExplicitDueAt && plan.WarrantyId is Guid warrantyId)
                        {
                            var dueAt = request.DueAt.ToUniversalTime();
                            var instantEnd = dueAt < DateTimeOffset.MaxValue ? dueAt.AddTicks(1) : dueAt;
                            await SurveyWarrantyPolicy.ValidateAsync(_context, request.ProjectId, request.RoadSectionId, warrantyId,
                                dueAt, instantEnd, "dueAt", operationCancellationToken);
                        }
                    }

                    var now = DateTimeOffset.UtcNow;
                    var surveyRequest = SurveyRequest.Create(
                        Guid.NewGuid(),
                        request.ProjectId,
                        request.RoadSectionId,
                        request.SurveyPlanId,
                        request.ActorUserId,
                        request.SurveyType,
                        SurveyRequestStatus.NewAssigned,
                        now,
                        request.DueAt,
                        request.OutputRequirements,
                        request.RoadSectionVersionId);
                    _context.SurveyRequests.Add(surveyRequest);
                    _context.AuditLogs.Add(AuditLog.Create(
                        Guid.NewGuid(),
                        request.ActorUserId,
                        now,
                        "survey_request_created",
                        "SurveyRequest",
                        surveyRequest.Id,
                        null,
                        RequestAuditSnapshot(surveyRequest),
                        "Survey request created before operator assignment",
                        "P1-22.persistence",
                        request.CorrelationId,
                        ["projectId", "roadSectionId", "roadSectionVersionId", "surveyPlanId", "surveyType", "requestedAt", "dueAt", "outputRequirementsHash"]));
                    var view = ToRequestView(surveyRequest);
                    return (request.OperationId, JsonSerializer.Serialize(view));
                },
                cancellationToken);
            return new(
                outcome.Status == IdempotencyOperationStatus.Executed
                    ? SurveyRequestPersistenceStatus.Success
                    : outcome.Status == IdempotencyOperationStatus.Replayed
                        ? SurveyRequestPersistenceStatus.Replayed
                        : SurveyRequestPersistenceStatus.IdempotentConflict,
                Deserialize<SurveyRequestPersistenceView>(outcome.OutcomeJson));
        }
        catch (LegacyPeriodicRequestConflictException)
        {
            return new(SurveyRequestPersistenceStatus.Conflict);
        }
        catch (ScopeNotFoundException)
        {
            return new(SurveyRequestPersistenceStatus.NotFound);
        }
        catch (ScopeConflictException)
        {
            return new(SurveyRequestPersistenceStatus.ScopeConflict);
        }
        catch (SurveyScheduleException exception)
        {
            return new(SurveyRequestPersistenceStatus.InvalidInput, ScheduleError: exception.Error);
        }
        catch (ArgumentException)
        {
            return new(SurveyRequestPersistenceStatus.InvalidInput);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            return new(SurveyRequestPersistenceStatus.Conflict);
        }
    }

    public async Task<SurveyPlanPostponementPersistenceResult> PostponePlanAsync(
        SurveyPlanPostponementPersistenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ActorUserId == Guid.Empty || request.ProjectId == Guid.Empty ||
            request.SurveyPlanId == Guid.Empty || request.OperationId == Guid.Empty)
        {
            return new(SurveyPlanPostponementPersistenceStatus.InvalidInput);
        }

        try
        {
            var outcome = await _idempotency.ExecuteAsync(
                request.ActorUserId,
                request.ProjectId,
                PostponementOperation,
                request.IdempotencyKey,
                request.RequestFingerprint,
                async operationCancellationToken =>
                {
                    var plan = await _context.SurveyPlans.SingleOrDefaultAsync(
                        candidate => candidate.Id == request.SurveyPlanId,
                        operationCancellationToken) ?? throw new ScopeNotFoundException();
                    if (plan.ProjectId != request.ProjectId)
                    {
                        throw new ScopeConflictException();
                    }

                    if (request.NewPlannedStartAt is { } newStart &&
                        plan.Status is not (SurveyPlanStatus.Completed or SurveyPlanStatus.Cancelled))
                    {
                        await ValidateDatedPostponementAsync(plan, newStart, request.WarrantyId, operationCancellationToken);
                    }

                    var now = DateTimeOffset.UtcNow;
                    plan.Postpone(request.NewPlannedStartAt);
                    var postponement = SurveyPlanPostponement.Create(
                        Guid.NewGuid(),
                        plan.Id,
                        now,
                        request.Reason,
                        request.NewPlannedStartAt);
                    _context.SurveyPlanPostponements.Add(postponement);
                    _context.AuditLogs.Add(AuditLog.Create(
                        Guid.NewGuid(),
                        request.ActorUserId,
                        now,
                        "survey_plan_postponed",
                        "SurveyPlan",
                        plan.Id,
                        null,
                        JsonSerializer.Serialize(new
                        {
                            planId = plan.Id,
                            status = plan.Status,
                            newPlannedStartAt = request.NewPlannedStartAt,
                            reasonHash = Hash(request.Reason)
                        }),
                        "Survey plan postponed",
                        "P1-22.persistence",
                        request.CorrelationId,
                        ["planId", "status", "newPlannedStartAt", "reasonHash"]));
                    var view = new SurveyPlanPostponementPersistenceView(
                        plan.Id,
                        plan.Status,
                        request.NewPlannedStartAt?.ToUniversalTime(),
                        postponement.Id);
                    return (request.OperationId, JsonSerializer.Serialize(view));
                },
                cancellationToken);
            return new(
                outcome.Status == IdempotencyOperationStatus.Executed
                    ? SurveyPlanPostponementPersistenceStatus.Success
                    : outcome.Status == IdempotencyOperationStatus.Replayed
                        ? SurveyPlanPostponementPersistenceStatus.Replayed
                        : SurveyPlanPostponementPersistenceStatus.IdempotentConflict,
                Deserialize<SurveyPlanPostponementPersistenceView>(outcome.OutcomeJson));
        }
        catch (ScopeNotFoundException)
        {
            return new(SurveyPlanPostponementPersistenceStatus.NotFound);
        }
        catch (ScopeConflictException)
        {
            return new(SurveyPlanPostponementPersistenceStatus.ScopeConflict);
        }
        catch (SurveyScheduleException exception)
        {
            return new(SurveyPlanPostponementPersistenceStatus.InvalidInput, ScheduleError: exception.Error);
        }
        catch (ArgumentException)
        {
            return new(SurveyPlanPostponementPersistenceStatus.InvalidInput);
        }
        catch (InvalidOperationException)
        {
            return new(SurveyPlanPostponementPersistenceStatus.Conflict);
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            return new(SurveyPlanPostponementPersistenceStatus.Conflict);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception) &&
            exception.GetBaseException().Message.Contains("IX_SurveyPlanOccurrences_SeriesPlanId_PlannedStartAt", StringComparison.Ordinal))
        {
            return new(SurveyPlanPostponementPersistenceStatus.Conflict, ScheduleError:
                new("survey_schedule_conflict", "newPlannedStartAt", RequestedStartAt: request.NewPlannedStartAt));
        }
    }

    private async Task ValidateDatedPostponementAsync(
        SurveyPlan plan, DateTimeOffset newStart, Guid? warrantyId, CancellationToken token)
    {
        var occurrence = await _context.SurveyPlanOccurrences.SingleOrDefaultAsync(row => row.SurveyPlanId == plan.Id, token);
        var selectedWarrantyId = warrantyId ?? plan.WarrantyId;
        if (occurrence is not null)
        {
            var seriesWarrantyId = occurrence.SeriesPlanId == plan.Id
                ? plan.WarrantyId
                : await _context.SurveyPlans.Where(row => row.Id == occurrence.SeriesPlanId)
                    .Select(row => row.WarrantyId).SingleAsync(token);
            if (warrantyId is not null && warrantyId != seriesWarrantyId)
                throw new SurveyScheduleException(new("survey_recurrence_invalid", "warrantyId",
                    seriesWarrantyId, RequestedStartAt: newStart, RequestedEndAt: plan.PlannedEndAt));
            selectedWarrantyId = seriesWarrantyId;
        }

        var selected = await SurveyWarrantyPolicy.ValidateAsync(
            _context, plan.ProjectId, plan.RoadSectionId, selectedWarrantyId,
            newStart, plan.PlannedEndAt, "newPlannedStartAt", token);
        if (plan.ScopeFormatVersion == "BAND_V1")
        {
            var additionalRoads = await (from scope in _context.SurveyPlanScopes
                                         join version in _context.RoadSectionVersions on scope.RouteSectionVersionId equals version.Id
                                         where scope.SurveyPlanId == plan.Id && version.RoadSectionId != plan.RoadSectionId
                                         select version.RoadSectionId).Distinct().ToListAsync(token);
            foreach (var roadSectionId in additionalRoads)
            {
                var warranty = await SurveyWarrantyPolicy.ValidateAsync(
                    _context, plan.ProjectId, roadSectionId, selectedWarrantyId,
                    newStart, plan.PlannedEndAt, "newPlannedStartAt", token);
                if (selected.Id != warranty.Id)
                    throw new SurveyScheduleException(new("survey_warranty_selection_required", "warrantyId",
                        RequestedStartAt: newStart, RequestedEndAt: plan.PlannedEndAt));
            }
        }

        plan.SetWarranty(selected.Id);
        occurrence?.Reschedule(newStart, plan.PlannedEndAt);
    }

    private async Task EnsureProjectAndRoadSectionAsync(
        Guid projectId,
        Guid roadSectionId,
        Guid roadSectionVersionId,
        CancellationToken cancellationToken)
    {
        var scope = await (
                from project in _context.Projects.AsNoTracking()
                join roadSection in _context.RoadSections.AsNoTracking()
                    on project.Id equals roadSection.ProjectId
                join version in _context.RoadSectionVersions.AsNoTracking()
                    on roadSection.Id equals version.RoadSectionId
                where project.Id == projectId && roadSection.Id == roadSectionId &&
                      version.Id == roadSectionVersionId
                select new { project.Id })
            .SingleOrDefaultAsync(cancellationToken);
        if (scope is null)
        {
            var projectExists = await _context.Projects.AsNoTracking()
                .AnyAsync(project => project.Id == projectId, cancellationToken);
            throw projectExists ? new ScopeConflictException() : new ScopeNotFoundException();
        }
    }

    private static SurveyPlanPersistenceView ToPlanView(SurveyPlan plan) => new(
        plan.Id,
        plan.ProjectId,
        plan.RoadSectionId,
        plan.RoadSectionVersionId,
        plan.PlannedStartAt,
        plan.PlannedEndAt,
        plan.SurveyType,
        plan.Status,
        plan.OutputRequirements);

    private static SurveyRequestPersistenceView ToRequestView(SurveyRequest request) => new(
        request.Id,
        request.ProjectId,
        request.RoadSectionId,
        request.RoadSectionVersionId,
        request.SurveyPlanId,
        request.RequestedByUserId,
        request.SurveyType,
        request.Status,
        request.RequestedAt,
        request.DueAt,
        request.OutputRequirements);

    private static string PlanAuditSnapshot(SurveyPlan plan) => JsonSerializer.Serialize(new
    {
        projectId = plan.ProjectId,
        roadSectionId = plan.RoadSectionId,
        roadSectionVersionId = plan.RoadSectionVersionId,
        plannedStartAt = plan.PlannedStartAt,
        plannedEndAt = plan.PlannedEndAt,
        surveyType = plan.SurveyType,
        outputRequirementsHash = Hash(plan.OutputRequirements)
    });

    private static string RequestAuditSnapshot(SurveyRequest request) => JsonSerializer.Serialize(new
    {
        projectId = request.ProjectId,
        roadSectionId = request.RoadSectionId,
        roadSectionVersionId = request.RoadSectionVersionId,
        surveyPlanId = request.SurveyPlanId,
        surveyType = request.SurveyType,
        requestedAt = request.RequestedAt,
        dueAt = request.DueAt,
        outputRequirementsHash = Hash(request.OutputRequirements)
    });

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static T Deserialize<T>(string json)
        => JsonSerializer.Deserialize<T>(json) ?? throw new InvalidOperationException("Stored survey planning outcome is invalid.");

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        Exception? current = exception;
        while (current is not null)
        {
            if (current is SqlException { Number: 2601 or 2627 })
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }

    private sealed class ScopeNotFoundException : Exception;

    private sealed class ScopeConflictException : Exception;

    private sealed class LegacyPeriodicRequestConflictException : Exception;
}
