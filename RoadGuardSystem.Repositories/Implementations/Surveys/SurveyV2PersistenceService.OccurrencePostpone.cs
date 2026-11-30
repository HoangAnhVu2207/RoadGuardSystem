using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class SurveyV2PersistenceService
{
    private sealed class OccurrenceRejected(int status, string code) : Exception { public SurveyOccurrencePostponementResult Result { get; } = new(status, code); }
    public async Task<SurveyOccurrencePostponementResult> PostponeOccurrenceAsync(SurveyOccurrencePostponementCommand command, CancellationToken token = default)
    {
        async Task Authority(CancellationToken ct)
        {
            await Anh02ReceiptAuthority.LockAsync(_context, command.ActorId, command.ProjectId, ct);
            var day = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
            if (!await new AnhHuyFactsRepository(_context).IsCurrentActorAsync(command.ActorId, UserRoleCode.ProjectManager, ct) ||
                !await _context.ProjectMembers.AnyAsync(x => x.ProjectId == command.ProjectId && x.UserId == command.ActorId && x.RoleCode == UserRoleCode.ProjectManager &&
                    x.Status == ProjectMemberStatus.Active && x.ValidFrom <= day && (x.ValidTo == null || x.ValidTo >= day), ct))
                throw new OccurrenceRejected(403, "access_forbidden");
            var series = await _context.SurveyPlans.FromSqlInterpolated($"SELECT * FROM [SurveyPlans] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={command.SeriesPlanId}").SingleOrDefaultAsync(ct);
            if (series is null || series.ProjectId != command.ProjectId) throw new OccurrenceRejected(404, "not_found");
            if (series.ScopeFormatVersion != "BAND_V1") throw new OccurrenceRejected(409, "survey_scope_incompatible");
            var occurrence = await _context.SurveyPlanOccurrences.FromSqlInterpolated($"SELECT * FROM [SurveyPlanOccurrences] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={command.OccurrenceId}").SingleOrDefaultAsync(ct);
            if (occurrence is null || occurrence.SeriesPlanId != command.SeriesPlanId) throw new OccurrenceRejected(404, "not_found");
        }
        try
        {
            var outcome = await _idempotency.ExecuteSerializableAsync(command.ActorId, command.ProjectId, "SurveyOccurrencePostponed.v1", command.Key, command.Fingerprint, async ct =>
            {
                await Authority(ct);
                var series = await _context.SurveyPlans.SingleAsync(x => x.Id == command.SeriesPlanId, ct);
                var occurrence = await _context.SurveyPlanOccurrences.SingleAsync(x => x.Id == command.OccurrenceId, ct);
                if (!TryDecodeVersion(command.ExpectedVersion, out var expected) || !occurrence.RowVersion.SequenceEqual(expected)) throw new OccurrenceRejected(412, "concurrency_conflict");
                if (occurrence.SurveyPlanId is not null) throw new OccurrenceRejected(409, "survey_occurrence_materialized");
                var end = ScheduledEnd(command.PlannedAt, occurrence.PlannedEndAt - occurrence.PlannedStartAt, "plannedAt");
                var roads = await (from scope in _context.SurveyPlanScopes
                                   join version in _context.RoadSectionVersions on scope.RouteSectionVersionId equals version.Id
                                   where scope.SurveyPlanId == series.Id
                                   select version.RoadSectionId).Distinct().ToArrayAsync(ct);
                await ValidateBandScheduleAsync(command.ProjectId, roads.Length == 0 ? [series.RoadSectionId] : roads, series.WarrantyId, command.PlannedAt, end, ct);
                var before = new { occurrence.PlannedStartAt, occurrence.PlannedEndAt };
                occurrence.Reschedule(command.PlannedAt, end);
                _context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, DateTimeOffset.UtcNow, "survey_occurrence_postponed", "SurveyPlanOccurrence", occurrence.Id,
                    JsonSerializer.Serialize(before), JsonSerializer.Serialize(new { seriesPlanId = series.Id, occurrence.Id, occurrence.PlannedStartAt, occurrence.PlannedEndAt }), command.Reason, "survey-occurrence.v1", command.CorrelationId, ["plannedStartAt", "plannedEndAt"]));
                await _context.SaveChangesAsync(ct);
                return (occurrence.Id, JsonSerializer.Serialize(ToOccurrenceView(occurrence, null)));
            }, token, Authority);
            if (outcome.Status == IdempotencyOperationStatus.Conflict) return new(409, "duplicate_request");
            return new(200, Occurrence: JsonSerializer.Deserialize<SurveyV2OccurrenceView>(outcome.OutcomeJson));
        }
        catch (OccurrenceRejected ex) { _context.ChangeTracker.Clear(); return ex.Result; }
        catch (SurveyScheduleException ex) { _context.ChangeTracker.Clear(); return new(ex.Error.Code == "survey_schedule_conflict" ? 409 : 422, ex.Error.Code, ScheduleError: ex.Error); }
        catch (DbUpdateConcurrencyException) { _context.ChangeTracker.Clear(); return new(412, "concurrency_conflict"); }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex)) { _context.ChangeTracker.Clear(); return new(409, "survey_schedule_conflict"); }
        catch (ArgumentException) { _context.ChangeTracker.Clear(); return new(422, "survey_time_range_invalid"); }
    }
}
