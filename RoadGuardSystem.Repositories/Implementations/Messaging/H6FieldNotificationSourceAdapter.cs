using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.Repositories.Implementations.Inspections;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed class H6FieldNotificationSourceAdapter(RoadGuardDbContext db) : IH6NotificationSourceAdapter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public bool Supports(string sourceKind) => sourceKind is "FieldTask" or "FieldObservation";
    public IQueryable<H6SourceScope> ScopeQuery()
        => from task in db.FieldInspectionTasks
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
           };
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
    private async Task<H6SourceResolution> ResolveObservationAsync(H6DispatchPlan plan, CancellationToken token)
    {
        var source = plan.Source;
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
