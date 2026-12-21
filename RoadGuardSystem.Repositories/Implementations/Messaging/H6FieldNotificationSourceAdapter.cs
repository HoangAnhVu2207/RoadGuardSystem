using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Inspections;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed class H6FieldNotificationSourceAdapter(RoadGuardDbContext db) : IH6NotificationSourceAdapter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool Supports(string sourceKind) => sourceKind is "FieldTask" or "FieldObservation" or "FieldRepairPoint";
    public IQueryable<H6SourceScope> ScopeQuery()
        => (from task in db.FieldInspectionTasks
            join assignment in db.FieldInspectionAssignments.Where(row => row.Status == FieldInspectionAssignmentStatus.Active && row.EndedAt == null)
                on task.Id equals assignment.FieldInspectionTaskId into assignments
            from assignment in assignments.DefaultIfEmpty()
            select new H6SourceScope
            {
                SourceKind = "FieldTask",
                SourceId = task.Id,
                ProjectId = task.ProjectId,
                AssignedProjectId = task.ProjectId,
                ProjectAuthorityVerified = false,
                AssignedUserId = assignment == null ? null : assignment.AssignedToUserId
            }).Concat(db.Set<FieldRepairPoint>().Select(point => new H6SourceScope
            {
                SourceKind = "FieldRepairPoint",
                SourceId = point.Id,
                ProjectId = point.ProjectId,
                AssignedProjectId = point.ProjectId,
                AssignedUserId = point.CrewId,
                ProjectAuthorityVerified = false
            })).Concat(db.Set<FieldPolicyPointExecution>().Select(point => new H6SourceScope
            {
                SourceKind = "FieldRepairPoint",
                SourceId = point.Id,
                ProjectId = point.ProjectId,
                AssignedProjectId = point.ProjectId,
                AssignedUserId = point.CrewId,
                ProjectAuthorityVerified = false
            })).Concat(db.Set<FieldDiscovery>().Select(source => new H6SourceScope
            {
                SourceKind = "FieldObservation",
                SourceId = source.Id,
                ProjectId = source.ProjectId,
                AssignedProjectId = source.ProjectId,
                AssignedUserId = source.CrewId,
                ProjectAuthorityVerified = false
            }));
    public async Task<H6SourceResolution> ResolveAsync(H6DispatchPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Source proof requires the caller's transaction.");
        if (!Supports(plan.Source.SourceKind)) return new("REJECTED", "notification_source_kind_invalid");
        var source = plan.Source;
        // Transport identity may differ from the business origin only when an actual durable
        // outbox envelope binds every claimed source fact. Caller DTOs are not source evidence.
        var transport = await db.OutboxMessages.FromSqlInterpolated($"SELECT * FROM [OutboxMessages] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={source.EventId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (transport is null || !MatchesTransport(transport, plan))
            return new("REJECTED", "notification_transport_relation_invalid");
        if (source.SourceKind == "FieldObservation") return await ResolveObservationAsync(plan, cancellationToken);
        if (source.SourceKind == "FieldRepairPoint") return await ResolvePointAsync(plan, cancellationToken);
        var task = await db.FieldInspectionTasks.FromSqlInterpolated($"SELECT * FROM [FieldInspectionTasks] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={source.SourceId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var sourceEvent = await db.FieldInspectionTaskEvents.FromSqlInterpolated($"SELECT * FROM [FieldInspectionTaskEvents] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={source.OriginEventId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (task is null || sourceEvent is null) return new("REJECTED", "notification_source_not_found");
        var assignment = sourceEvent.AssignmentId is Guid assignmentId
            ? await db.FieldInspectionAssignments.FromSqlInterpolated($"SELECT * FROM [FieldInspectionAssignments] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={assignmentId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken) : null;
        FieldInspectionSubmission? submission = null; FieldInspectionReview? review = null;
        if (source.SourceRevisionId is Guid revisionId)
        {
            submission = await db.FieldInspectionSubmissions.FromSqlInterpolated($"SELECT * FROM [FieldInspectionSubmissions] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={revisionId}")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (source.Kind is "SUPPLEMENT" or "REVIEWED")
                review = await db.FieldInspectionReviews.AsNoTracking().Where(row => row.SubmissionId == revisionId &&
                    row.TaskId == task.Id && row.ProjectId == task.ProjectId && row.ActorId == sourceEvent.ActorId && row.OccurredAt == sourceEvent.OccurredAt &&
                    (source.Kind == "SUPPLEMENT" ? row.Decision == "SUPPLEMENT" || row.Decision == "REJECT"
                        : row.Decision == "CONFIRM" || row.Decision == "NO_DEFECT"))
                    .OrderBy(row => row.Id).FirstOrDefaultAsync(cancellationToken);
        }
        var claim = new NotificationFieldSourceClaim(source.EventId, source.OriginEventId, source.ProjectId,
            source.SourceId, source.Kind, source.OccurredAtUtc, source.SourceRevisionId, source.ResponsibleUserId);
        if (!NotificationFieldSourceProof.Verify(claim, task, sourceEvent, assignment, submission, review))
            return new("REJECTED", "notification_source_relation_invalid");
        var appointed = source.Kind == "SUBMITTED" ? await db.Set<DeadlineClock>().Where(c => c.ProjectId == task.ProjectId &&
            c.TargetId == task.Id && c.Kind == DeadlineClockKind.ProjectManagerReview && c.CompletedAt == null)
            .Select(c => c.AppointedActorId).SingleOrDefaultAsync(cancellationToken) : null;
        return new("VERIFIED", TaskId: task.Id, AssignmentId: assignment?.Id, ResponsibleUserId: appointed ?? source.ResponsibleUserId,
            ResponsibleRole: source.Kind is "SUPPLEMENT" or "ASSIGNMENT_ENDED" ? UserRoleCode.RepairCrew : appointed != null ? UserRoleCode.ProjectManager : null,
            BodyOverride: source.Kind == "SUBMITTED" ? FieldLocationComparison.WarningBody(submission, task.RepairItemId is not null) : null);
    }
    private async Task<H6SourceResolution> ResolvePointAsync(H6DispatchPlan plan, CancellationToken token)
    {
        var source = plan.Source;
        var kind = plan.MessageType switch
        {
            "field.point.submitted.v1" when source.Kind == "SUBMITTED" => "SUBMISSION",
            "field.point.supplement_requested.v1" when source.Kind == "SUPPLEMENT" => "SUPPLEMENT_REQUIRED",
            "field.point.stopped.v1" when source.Kind == "STOPPED" => "STOP_ORDER",
            "field.point.incident.v1" when source.Kind == "INCIDENT" => "INCIDENT",
            "field.point.result_rejected.v1" when source.Kind == "RESULT_REJECTED" => "RESULT_REJECTED",
            "field.point.disposition.v1" when source.Kind == "DISPOSITION" => "DISPOSITION",
            "field.point.confirmed.v1" when source.Kind == "CONFIRMED" => "CONFIRMED",
            _ => ""
        };
        if (kind.Length == 0 || source.EventId != source.OriginEventId || source.SourceRevisionId != source.EventId)
            return new("REJECTED", "notification_source_relation_invalid");
        var point = await db.Set<FieldRepairPoint>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == source.SourceId && x.ProjectId == source.ProjectId, token);
        var entry = await db.Set<FieldRepairPointEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == source.EventId &&
            x.PointId == source.SourceId && x.ProjectId == source.ProjectId && x.Kind == kind && x.RecordedAt == source.OccurredAtUtc, token);
        if (point is null)
        {
            var policy = await db.Set<FieldPolicyPointExecution>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == source.SourceId && x.ProjectId == source.ProjectId, token);
            var effect = await db.Set<FieldPolicyPointEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == source.EventId && x.PointId == source.SourceId && x.ProjectId == source.ProjectId &&
                (x.Kind == kind || kind == "SUBMISSION" && x.Kind == "NORMAL_REFERRAL") && x.RecordedAt == source.OccurredAtUtc, token);
            if (policy is null || effect is null || kind is "SUBMISSION" or "INCIDENT" && effect.ActorId != policy.CrewId ||
                (kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER"
                    ? source.ResponsibleUserId != policy.CrewId : source.ResponsibleUserId is not null) ||
                kind == "CONFIRMED" && (policy.State != "CONFIRMED" || policy.ConfirmedAt != effect.RecordedAt))
                return new("REJECTED", "notification_source_relation_invalid");
            return new("VERIFIED", TaskId: policy.ParentTaskId, AssignmentId: policy.AssignmentId,
                ResponsibleUserId: kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? policy.CrewId : null,
                ResponsibleRole: kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? UserRoleCode.RepairCrew : null,
                ResponsibleIsSupervisor: kind == "CONFIRMED");
        }
        if (entry is null || (kind is "SUBMISSION" or "INCIDENT" && entry.ActorId != point.CrewId) ||
            (kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? source.ResponsibleUserId != point.CrewId : source.ResponsibleUserId is not null) ||
            (kind == "CONFIRMED" && (point.State != "CONFIRMED" || point.ConfirmedAt != entry.RecordedAt || point.ConfirmedBy != entry.ActorId)))
            return new("REJECTED", "notification_source_relation_invalid");
        return new("VERIFIED", TaskId: point.ParentTaskId, AssignmentId: point.ParentAssignmentId,
            ResponsibleUserId: kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? point.CrewId : null,
            ResponsibleRole: kind is "SUPPLEMENT_REQUIRED" or "RESULT_REJECTED" or "DISPOSITION" or "STOP_ORDER" ? UserRoleCode.RepairCrew : null,
            ResponsibleIsSupervisor: kind == "CONFIRMED");
    }
    private async Task<H6SourceResolution> ResolveObservationAsync(H6DispatchPlan plan, CancellationToken token)
    {
        var source = plan.Source;
        if (plan.MessageType == "field.observation.reviewed.v1")
        {
            var entryKind = source.Kind switch { "REVIEWED" => "DECISION", "CORRECTED" => "CORRECTION", _ => "" };
            if (entryKind.Length == 0 || source.EventId != source.OriginEventId || source.SourceRevisionId != source.EventId)
                return new("REJECTED", "notification_source_relation_invalid");
            var facts = await (from observation in db.Set<FieldDiscovery>().AsNoTracking()
                               join entry in db.Set<FieldDiscoveryEntry>().AsNoTracking() on observation.Id equals entry.ObservationId
                               where observation.Id == source.SourceId && observation.ProjectId == source.ProjectId &&
                                   entry.Id == source.EventId && entry.ProjectId == source.ProjectId && entry.Kind == entryKind &&
                                   entry.RecordedAt == source.OccurredAtUtc && entry.OutcomeJson != null
                               select new { observation.CrewId, observation.ParentTaskId, observation.ParentAssignmentId }).SingleOrDefaultAsync(token);
            if (facts is null || source.ResponsibleUserId != facts.CrewId) return new("REJECTED", "notification_source_relation_invalid");
            return new("VERIFIED", TaskId: facts.ParentTaskId, AssignmentId: facts.ParentAssignmentId,
                ResponsibleUserId: facts.CrewId, ResponsibleRole: UserRoleCode.RepairCrew);
        }
        if (plan.MessageType != "field.observation.submitted.v1" || source.Kind != "SUBMITTED" ||
            source.EventId != source.OriginEventId || source.SourceRevisionId != source.OriginEventId ||
            source.ResponsibleUserId is not null)
            return new("REJECTED", "notification_source_relation_invalid");

        var reasonsJson = await (from observation in db.Set<FieldDiscovery>().AsNoTracking()
                                 join entry in db.Set<FieldDiscoveryEntry>().AsNoTracking() on observation.Id equals entry.ObservationId
                                 join task in db.FieldInspectionTasks.AsNoTracking() on observation.ParentTaskId equals task.Id
                                 join assignment in db.FieldInspectionAssignments.AsNoTracking() on observation.ParentAssignmentId equals assignment.Id
                                 where observation.Id == source.SourceId && observation.ProjectId == source.ProjectId &&
                                     observation.LatestSubmissionId != null && observation.State != "DRAFT" &&
                                     entry.Id == source.OriginEventId && entry.ProjectId == observation.ProjectId &&
                                     entry.ActorId == observation.CrewId && entry.Kind == "SUBMISSION" && entry.RecordedAt == source.OccurredAtUtc &&
                                     task.ProjectId == observation.ProjectId && assignment.FieldInspectionTaskId == task.Id &&
                                     assignment.AssignedToUserId == observation.CrewId
                                 select entry.ReasonsJson).SingleOrDefaultAsync(token);
        if (reasonsJson is null) return new("REJECTED", "notification_source_relation_invalid");

        try
        {
            // Admission reasons are written only for a submission routed to PM.
            // Read the event's revision so retries still work after PM review or a newer submission.
            if (JsonSerializer.Deserialize<string[]>(reasonsJson, Json) is { Length: > 0 } reasons &&
                reasons.All(reason => !string.IsNullOrWhiteSpace(reason)))
                return new("VERIFIED");
        }
        catch (JsonException)
        {
            return new("REJECTED", "notification_source_relation_invalid");
        }
        return new("REJECTED", "notification_source_relation_invalid");
    }

    internal static bool MatchesTransport(OutboxMessage transport, H6DispatchPlan plan)
    {
        if (plan.Source.SchemaVersion != 1 || transport.Id != plan.Source.EventId ||
            !string.Equals(transport.MessageType, plan.MessageType, StringComparison.Ordinal) ||
            transport.OccurredAtUtc != plan.Source.OccurredAtUtc ||
            transport.PayloadJson.Length > 65536) return false;
        try
        {
            using var document = JsonDocument.Parse(transport.PayloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) return false;
            var stored = JsonSerializer.Deserialize<H6StoredEvent>(transport.PayloadJson, Json);
            return stored is not null && JsonSerializer.Serialize(stored, Json) == JsonSerializer.Serialize(plan.Source, Json);
        }
        catch (JsonException) { return false; }
    }
}
