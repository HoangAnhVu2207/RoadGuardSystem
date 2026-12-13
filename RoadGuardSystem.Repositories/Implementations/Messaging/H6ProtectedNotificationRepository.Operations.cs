using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Messaging;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Clocks;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed partial class H6ProtectedNotificationRepository
{
    public Task<WeeklyDigestReadFact?> WeeklyDigestAsync(Guid actorId, UserRoleCode role, Guid projectId, Guid digestId, CancellationToken token)
        => ReadAsync<WeeklyDigestReadFact?>(actorId, async (currentRole, ct) =>
        {
            if (role != currentRole || role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor)) return null;
            var digest = await db.Set<WeeklyReviewDigest>().AsNoTracking().Include(d => d.Duties).SingleOrDefaultAsync(d =>
                d.Id == digestId && d.ProjectId == projectId && d.RecipientRole == currentRole &&
                (d.RecipientId == actorId || d.RecipientId == null && db.Notifications.Any(n => n.SourceEntityId == d.Id &&
                    n.SourceEntityType == "ReviewDigest" && n.RecipientUserId == actorId)), ct);
            if (digest is null) return null;
            foreach (var captured in digest.Duties)
            {
                var duty = await db.Set<DeadlineClock>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == captured.ClockId &&
                    row.ProjectId == digest.ProjectId && row.TargetId == captured.TargetId && row.OriginEventId == captured.OriginEventId, ct);
                if (duty is null || !await BusinessDutyRepository.CurrentAuthority(db, clock, actorId, role,
                    await new H6DeadlineNotificationSourceAdapter(db, clock).ResponsibilityProjectAsync(duty, ct), ct)) return null;
            }
            var periods = await db.Set<WeeklyReviewRecoveryPeriod>().Where(p => p.ProjectId == projectId &&
                p.RecoveredAtUtc == digest.RecoveredAtUtc).OrderBy(p => p.ScheduledAtUtc).Select(p => p.ScheduledAtUtc).ToArrayAsync(ct);
            return new(digest.Id, digest.ProjectId, digest.RecipientId, digest.ScheduledAtUtc, digest.RecoveredAtUtc,
                digest.Duties.OrderBy(d => d.ClockId).Select(d => new WeeklyDigestDutyFact(d.ClockId, d.TargetId, d.Kind,
                    d.OriginEventId, d.OriginAtUtc, d.DueAtRecoveryUtc)).ToArray(), periods);
        }, () => null, token, role);
    public Task<H6ScopeFact?> ScopeAsync(Guid actorId, UserRoleCode authenticatedRole, Guid notificationId, CancellationToken cancellationToken)
        => ReadAsync<H6ScopeFact?>(actorId, async (role, token) =>
        {
            var notification = await Visible(actorId, role).AsNoTracking().SingleOrDefaultAsync(row => row.Id == notificationId, token);
            if (notification is null) return null;
            var metadata = (await ReadMetadataAsync([notification], token))[notificationId];
            var scope = await db.Set<H6NotificationScopeRow>().AsNoTracking().SingleOrDefaultAsync(row => row.NotificationId == notificationId, token);
            var occurrence = scope?.OccurrenceId is Guid occurrenceId
                ? await db.Set<H6NotificationOccurrenceRow>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == occurrenceId, token) : null;
            var originEventId = occurrence?.OriginEventId;
            var deadlines = scope?.ProjectId is Guid project ? await db.Set<DeadlineClock>().AsNoTracking()
                .Where(row => row.ProjectId == project && (row.TargetId == scope.SourceId || originEventId.HasValue && row.OriginEventId == originEventId.Value))
                .OrderBy(row => row.CurrentDueAt).ThenBy(row => row.Id)
                .Select(row => new H6DeadlineReference(row.Id, row.CurrentDueAt, row.CompletedAt)).ToArrayAsync(token) : [];
            Guid? navigationTask = null; Guid? navigationProject = null;
            if (notification.SourceEntityType is "FieldTask" or "FieldInspectionTask")
            {
                var target = await db.FieldInspectionTasks.AsNoTracking().Where(x => x.Id == notification.SourceEntityId).Select(x => new { x.Id, x.ProjectId }).SingleOrDefaultAsync(token);
                navigationTask = target?.Id; navigationProject = target?.ProjectId;
            }
            else if (notification.SourceEntityType == "SurveyTask")
            {
                var target = await db.SurveyRequests.AsNoTracking().Where(x => x.Id == notification.SourceEntityId).Select(x => new { x.Id, x.ProjectId }).SingleOrDefaultAsync(token);
                navigationTask = target?.Id; navigationProject = target?.ProjectId;
            }
            else if (notification.SourceEntityType == "RepairWork")
            {
                var target = await (from item in db.RepairItems.AsNoTracking()
                                    join binding in db.Set<RoadGuardSystem.BusinessObjects.Repairs.RepairFieldTaskBinding>().AsNoTracking() on item.CurrentBindingId equals (Guid?)binding.Id
                                    join task in db.FieldInspectionTasks.AsNoTracking() on binding.TaskId equals task.Id
                                    where item.Id == notification.SourceEntityId && task.RepairItemId == item.Id && task.ProjectId == item.ProjectId && binding.ItemId == item.Id
                                    select new { task.Id, task.ProjectId }).SingleOrDefaultAsync(token);
                navigationTask = target?.Id; navigationProject = target?.ProjectId;
            }
            Guid? datasetId = null; Guid? assessmentId = null;
            if (occurrence?.EventType == "survey.dataset.assessed.v1" && occurrence.SourceKind == "SurveyTask" && navigationTask == occurrence.SourceId && navigationProject == occurrence.ProjectId)
            {
                var source = await (from review in db.Set<RoadGuardSystem.BusinessObjects.Surveys.DatasetAssessment>().AsNoTracking()
                                    join dataset in db.SurveyDataVersions.AsNoTracking() on review.DatasetId equals dataset.Id
                                    join survey in db.Surveys.AsNoTracking() on dataset.SurveyId equals survey.Id
                                    where review.Id == occurrence.OriginEventId && review.ReviewedAt == occurrence.OccurredAtUtc && survey.SurveyRequestId == navigationTask && survey.ProjectId == navigationProject
                                    select new { DatasetId = dataset.Id, AssessmentId = review.Id }).SingleOrDefaultAsync(token);
                datasetId = source?.DatasetId; assessmentId = source?.AssessmentId;
            }
            Guid? submissionId = null;
            if (role == UserRoleCode.ProjectManager && occurrence is { EventType: "field.task.submitted.v1", SourceKind: "FieldTask" } &&
                navigationTask == occurrence.SourceId && navigationProject == occurrence.ProjectId)
            {
                var source = await db.FieldInspectionTaskEvents.AsNoTracking().SingleOrDefaultAsync(row =>
                    row.Id == occurrence.OriginEventId && row.TaskId == navigationTask && row.ProjectId == navigationProject &&
                    row.Kind == "SUBMITTED" && row.OccurredAt == occurrence.OccurredAtUtc, token);
                if (source is not null)
                {
                    using var facts = JsonDocument.Parse(source.FactsJson);
                    if (facts.RootElement.TryGetProperty("submissionId", out var value) && value.ValueKind == JsonValueKind.String &&
                        value.TryGetGuid(out var id) && await db.FieldInspectionSubmissions.AnyAsync(row => row.Id == id &&
                            row.TaskId == source.TaskId && row.ProjectId == source.ProjectId && row.OriginalActorId == source.ActorId, token))
                        submissionId = id;
                }
            }
            return new(notificationId, scope?.ProjectId, scope?.OccurrenceId, scope?.Classification ?? "UNRESOLVED",
                scope?.SourceKind ?? notification.SourceEntityType, scope?.SourceId ?? notification.SourceEntityId,
                notification.EventType, scope?.ResolverVersion ?? "legacy-visible.v1", notification.Title,
                NotificationPriorityFact.Policy, metadata.SenderKind ?? "UNKNOWN", deadlines,
                (await ReadPrioritiesAsync([notificationId], clock.GetUtcNow().ToUniversalTime(), token))[notificationId])
            {
                DatasetId = datasetId,
                AssessmentId = assessmentId,
                SubmissionId = submissionId,
                TaskId = navigationTask,
                TaskProjectId = navigationProject,
                EventCode = metadata.EventCode
            };
        }, () => null, cancellationToken, authenticatedRole);
    public Task<H6ClockPageFact> ClocksPageAsync(Guid actorId, UserRoleCode authenticatedRole, Guid projectId,
        H6ClockCursorFact? cursor, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        return ReadAsync(actorId, async (role, token) =>
        {
            var now = clock.GetUtcNow().ToUniversalTime(); var day = DateOnly.FromDateTime(now.UtcDateTime);
            if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
                !await db.Projects.AsNoTracking().AnyAsync(project => project.Id == projectId, token) ||
                (role != UserRoleCode.Supervisor && !await db.ProjectMembers.AnyAsync(member => member.ProjectId == projectId && member.UserId == actorId && member.RoleCode == role &&
                    member.Status == ProjectMemberStatus.Active && member.ValidFrom <= day && (!member.ValidTo.HasValue || member.ValidTo >= day), token)))
                return new H6ClockPageFact("DENIED", []);
            var query = db.Set<DeadlineClock>().AsNoTracking().Where(row => row.ProjectId == projectId);
            if (cursor is not null)
            {
                if (cursor.ActorId != actorId || cursor.ProjectId != projectId || cursor.Role != role.ToString() ||
                    cursor.AfterClockId == Guid.Empty || cursor.AfterDueAtUtc == default || cursor.AfterDueAtUtc.Offset != TimeSpan.Zero)
                    return new H6ClockPageFact("CURSOR_INVALID", []);
                if (!await query.AnyAsync(row => row.Id == cursor.AfterClockId && row.CurrentDueAt == cursor.AfterDueAtUtc, token))
                    return new H6ClockPageFact("CURSOR_STALE", []);
                query = query.Where(row => row.CurrentDueAt > cursor.AfterDueAtUtc ||
                    row.CurrentDueAt == cursor.AfterDueAtUtc && row.Id.CompareTo(cursor.AfterClockId) > 0);
            }
            var rows = await query.OrderBy(row => row.CurrentDueAt).ThenBy(row => row.Id).Take(limit + 1)
                .Include(row => row.Extensions).Include(row => row.Breaches).Include(row => row.Appointments).AsSplitQuery().ToArrayAsync(token);
            var more = rows.Length > limit; var selected = rows.Take(limit).ToArray();
            var items = selected.Select(row => new H6ClockFact(row.Id, row.ProjectId, row.Kind.ToString(), row.TargetId, row.OriginEventId,
                row.OriginAt, row.OriginalDueAt, row.CurrentDueAt, row.IsOverdueAt(now), row.CompletedAt, row.AcknowledgedAt,
                Convert.ToBase64String(row.RowVersion), row.Extensions.OrderBy(extension => extension.OccurredAt).ThenBy(extension => extension.Id)
                    .Select(extension => new H6ClockExtensionFact(extension.Id, extension.ActorUserId, extension.OccurredAt,
                        extension.PreviousDueAt, extension.NewDueAt, extension.Reason, extension.PreviousDeadlineBreached)).ToArray(),
                row.Breaches.OrderBy(breach => breach.DueAt).ThenBy(breach => breach.Id)
                    .Select(breach => new H6ClockBreachFact(breach.Id, breach.DueAt, breach.ObservedAt)).ToArray(),
                ["EXTENSION_NUMERICAL_LIMIT_POLICY_PENDING", "ADDITIONAL_FT_OFFLINE_AUTHORIZATION_PENDING"])
            {
                AppointedActorId = row.AppointedActorId,
                AppointedRole = row.AppointedRole?.ToString(),
                Appointments = row.Appointments.OrderBy(a => a.EffectiveAt).Select(a => (object)new
                { a.Id, a.PreviousActorId, a.CurrentActorId, role = a.Role.ToString(), a.DecisionActorId, a.Reason, a.EffectiveAt }).ToArray()
            }).ToArray();
            var last = more ? selected[^1] : null;
            return new H6ClockPageFact("READY", items, last is null ? null : new(actorId, projectId, role.ToString(), last.CurrentDueAt, last.Id));
        }, () => new H6ClockPageFact("DENIED", []), cancellationToken, authenticatedRole);
    }
}
