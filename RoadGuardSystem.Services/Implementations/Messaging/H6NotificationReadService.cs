using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Messaging;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.DirectoryQueries;
using RoadGuardSystem.Services.Staff;

namespace RoadGuardSystem.Services.Messaging;

public sealed class H6NotificationReadService(IH6NotificationOperationsRepository repository, IRoutingCursorCodec cursors)
{
    private sealed record InboxPosition(DateTimeOffset OccurredAt, Guid Id);

    public async Task<NotificationPageServiceResult> SearchInboxAsync(Guid actor, UserRoleCode role, Guid? project,
        bool? read, DateTimeOffset? from, DateTimeOffset? to, string? search, string? cursor, int limit, CancellationToken token, string? sort = null)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor))
            return new(NotificationServiceStatus.Forbidden);
        search = DirectorySearch.Normalize(search);
        from = from?.ToUniversalTime();
        to = to?.ToUniversalTime();
        var filter = new NotificationInboxFilter(project, read, from, to, search, sort);
        var scope = new { Operation = "web-notification-inbox-v1", actor, role, filter };
        if (sort is not (null or "oldest" or "newest") || limit is < 1 or > 100 || search?.Length > 255 || project == Guid.Empty || from >= to ||
            !DirectoryCursor.TryDecode<InboxPosition>(cursors, cursor, scope, out var position))
            return new(NotificationServiceStatus.InvalidInput);

        var page = await repository.SearchInboxAsync(actor, role, filter, position?.OccurredAt, position?.Id,
            limit, token);
        if (page is null) return new(NotificationServiceStatus.Unauthorized);
        var next = page.NextOccurredAtUtc is DateTimeOffset at && page.NextId is Guid id
            ? DirectoryCursor.Encode(cursors, new InboxPosition(at, id), scope)
            : null;
        return new(NotificationServiceStatus.Success, new(page.Items.Select(NotificationService.ToDto).ToArray(), next, page.AsOf, page.UnreadCount));
    }

    public Task<H6BulkReadFact> MarkManyReadAsync(Guid actor, UserRoleCode role, MarkNotificationsReadRequest input,
        string? key, CancellationToken token)
    {
        if (input.ProjectId == Guid.Empty || input.Limit is < 1 or > 100 || input.Through == default || input.Through > DateTimeOffset.UtcNow ||
            string.IsNullOrWhiteSpace(key) || key.Length > 150 || key.Any(c => c is < '!' or > '~'))
            return Task.FromResult(new H6BulkReadFact(400, "validation_error", 0, false, input.Through));
        if (input.SnapshotVersion is not null)
        {
            try { if (Convert.FromBase64String(input.SnapshotVersion).Length != 8) return Task.FromResult(new H6BulkReadFact(400, "validation_error", 0, false, input.Through)); }
            catch (FormatException) { return Task.FromResult(new H6BulkReadFact(400, "validation_error", 0, false, input.Through)); }
        }
        return repository.MarkManyReadAsync(actor, role, input.Through.ToUniversalTime(), input.Limit, key, input.SnapshotVersion, token, input.ProjectId);
    }
    public async Task<WeeklyDigestView?> WeeklyDigestAsync(Guid actorId, UserRoleCode role, Guid projectId, Guid digestId, CancellationToken token)
    {
        var fact = await repository.WeeklyDigestAsync(actorId, role, projectId, digestId, token);
        return fact is null ? null : new(fact.Id, fact.ProjectId, fact.RecipientId, fact.ScheduledAtUtc, fact.RecoveredAtUtc,
            fact.PendingAtRecovery.Select(d => new WeeklyDigestDutyView(d.ClockId, d.TargetId, d.Kind, d.OriginEventId,
                d.OriginAtUtc, d.DueAtRecoveryUtc)).ToArray(), fact.RecoveryPeriods);
    }
    public async Task<H6NotificationScopeDto?> ScopeAsync(Guid actorId, UserRoleCode role, Guid notificationId,
        CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || notificationId == Guid.Empty || role == UserRoleCode.Unknown) return null;
        var fact = await repository.ScopeAsync(actorId, role, notificationId, cancellationToken);
        return fact is null ? null : new(fact.NotificationId, fact.ProjectId, fact.OccurrenceId,
            fact.Classification, fact.SourceKind, fact.SourceId, fact.EventType, fact.ResolverVersion,
            fact.Title, fact.PriorityPolicy, fact.SenderKind, fact.Deadlines?.Select(row => new NotificationDeadlineReference(row.ClockId, row.DueAt, row.CompletedAt)).ToArray())
        {
            EventCode = fact.EventCode,
            TaskId = fact.TaskId,
            TaskProjectId = fact.TaskProjectId,
            DatasetId = fact.DatasetId,
            AssessmentId = fact.AssessmentId,
            SubmissionId = fact.SubmissionId,
            Priority = fact.Priority?.Value ?? "UNKNOWN",
            PriorityReasonCode = fact.Priority?.ReasonCode,
            PriorityEvaluatedAt = fact.Priority?.EvaluatedAt
        };
    }

    public async Task<H6ClockPage> ClocksPageAsync(Guid actorId, UserRoleCode role, Guid projectId,
        H6ClockCursor? cursor, int limit, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || projectId == Guid.Empty || role == UserRoleCode.Unknown || limit is < 1 or > 100)
            return new("CURSOR_INVALID", []);
        var fact = await repository.ClocksPageAsync(actorId, role, projectId,
            cursor is null ? null : new(cursor.ActorId, cursor.ProjectId, cursor.Role, cursor.AfterDueAtUtc, cursor.AfterClockId),
            limit, cancellationToken);
        var views = fact.Items.Select(row => new H6ClockView(row.Id, row.ProjectId, row.Kind, row.TargetId,
            row.OriginEventId, row.OriginAt, row.OriginalDueAt, row.CurrentDueAt, row.Overdue, row.CompletedAt,
            row.AcknowledgedAt, row.Version,
            row.Extensions.Select(extension => new H6ClockExtensionView(extension.Id, extension.ActorId, extension.At,
                extension.PreviousDueAt, extension.NewDueAt, extension.Reason, extension.PreviousDeadlineBreached)).ToArray(),
            row.Breaches.Select(breach => new H6ClockBreachView(breach.Id, breach.DueAt, breach.ObservedAt)).ToArray(),
            row.PendingCapabilities)
        { AppointedActorId = row.AppointedActorId, AppointedRole = row.AppointedRole, Appointments = row.Appointments }).ToArray();
        var next = fact.Continuation;
        return new(fact.Status, views, next is null ? null : new(next.ActorId, next.ProjectId, next.Role,
            next.AfterDueAtUtc, next.AfterClockId));
    }
}
