using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.DirectoryQueries;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed partial class H6ProtectedNotificationRepository : INotificationRepository, IH6NotificationOperationsRepository
{
    private const string ReadOperation = "NotificationRead";
    private static readonly JsonSerializerOptions ReadJson = new() { PropertyNameCaseInsensitive = true };
    private readonly RoadGuardDbContext db;
    private readonly IdempotencyOperationService receipts;
    private readonly TimeProvider clock;
    private readonly IH6NotificationSourceAdapter[] sources;
    public H6ProtectedNotificationRepository(RoadGuardDbContext context, IdempotencyOperationService receipts,
        TimeProvider clock, IEnumerable<IH6NotificationSourceAdapter>? sources = null)
    { db = context; this.receipts = receipts; this.clock = clock; this.sources = (sources ?? []).ToArray(); }

    public Task<NotificationReadView?> GetAsync(Guid recipientUserId, Guid notificationId, CancellationToken cancellationToken = default)
        => ReadAsync<NotificationReadView?>(recipientUserId, async (role, token) =>
        {
            var row = await Visible(recipientUserId, role).AsNoTracking().SingleOrDefaultAsync(row => row.Id == notificationId, token);
            if (row is null) return null;
            var view = (await AuthorizedViewsAsync(recipientUserId, [row], token))[0];
            var metadata = await ReadMetadataAsync([row], token);
            var priority = await ReadPrioritiesAsync([view.Id], clock.GetUtcNow().ToUniversalTime(), token);
            return view with { Priority = priority[view.Id], Metadata = metadata[view.Id] };
        }, () => null, cancellationToken);

    public Task<NotificationPageReadResult> ListAsync(Guid recipientUserId, DateTimeOffset? beforeOccurredAtUtc,
        Guid? beforeId, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1); ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        return ReadAsync(recipientUserId, (role, token) =>
            ReadInboxPageAsync(recipientUserId, role, null, beforeOccurredAtUtc, beforeId, limit, token),
            () => new NotificationPageReadResult([], null, null, clock.GetUtcNow()), cancellationToken);
    }

    public Task<NotificationPageReadResult?> SearchInboxAsync(Guid actor, UserRoleCode role, NotificationInboxFilter filter,
        DateTimeOffset? before, Guid? beforeId, int limit, CancellationToken token)
        => ReadAsync<NotificationPageReadResult?>(actor, async (validatedRole, ct) =>
            await ReadInboxPageAsync(actor, validatedRole, filter, before, beforeId, limit, ct), () => null, token, role);

    private async Task<NotificationPageReadResult> ReadInboxPageAsync(Guid recipientUserId, UserRoleCode role,
        NotificationInboxFilter? filter, DateTimeOffset? beforeOccurredAtUtc, Guid? beforeId, int limit, CancellationToken token)
    {
        IQueryable<Guid>? projectSelection = null;
        if (filter?.ProjectId is Guid projectId)
            projectSelection = db.Projects.Where(row => row.Id == projectId).Select(row => row.Id);
        var query = Visible(recipientUserId, role, projectSelection).AsNoTracking();
        if (filter?.From is DateTimeOffset from)
            query = query.Where(row => row.OccurredAtUtc >= from);
        if (filter?.To is DateTimeOffset to)
            query = query.Where(row => row.OccurredAtUtc < to);
        if (filter?.Search is string search)
        {
            var pattern = DirectorySearch.FoldStroke(search)!;
            var matchingProjects = db.Projects.Where(row => (!filter.ProjectId.HasValue || row.Id == filter.ProjectId) &&
                (EF.Functions.Collate(row.ProjectCode, DirectorySearch.Search).Contains(pattern) ||
                 EF.Functions.Collate(EF.Functions.Collate(row.Name, DirectorySearch.Binary)
                     .Replace("\u0110", "D").Replace("\u0111", "d"), DirectorySearch.Search).Contains(pattern)))
                .Select(row => row.Id);
            var projectMatches = Visible(recipientUserId, role, matchingProjects).Select(row => row.Id);
            query = query.Where(row => projectMatches.Contains(row.Id) ||
                EF.Functions.Collate(EF.Functions.Collate(row.Body, DirectorySearch.Binary)
                    .Replace("\u0110", "D").Replace("\u0111", "d"), DirectorySearch.Search).Contains(pattern));
        }
        int? unread = filter is null ? null : await query.CountAsync(row => row.ReadAt == null, token);
        if (filter?.Read is bool read)
            query = query.Where(row => (row.ReadAt != null) == read);
        var oldest = filter?.Sort == "oldest";
        if (beforeOccurredAtUtc.HasValue && beforeId.HasValue)
        {
            var at = beforeOccurredAtUtc.Value;
            var id = beforeId.Value;
            query = oldest
                ? query.Where(row => row.OccurredAtUtc > at || row.OccurredAtUtc == at && row.Id.CompareTo(id) > 0)
                : query.Where(row => row.OccurredAtUtc < at || row.OccurredAtUtc == at && row.Id.CompareTo(id) < 0);
        }
        var rows = await (oldest ? query.OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.Id)
            : query.OrderByDescending(row => row.OccurredAtUtc).ThenByDescending(row => row.Id)).Take(limit + 1)
            .ToListAsync(token);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(rows.Count - 1);
        var last = more ? rows[^1] : null;
        var now = clock.GetUtcNow().ToUniversalTime();
        var priorities = await ReadPrioritiesAsync(rows.Select(row => row.Id).ToArray(), now, token);
        var metadata = await ReadMetadataAsync(rows.ToArray(), token);
        var views = await AuthorizedViewsAsync(recipientUserId, rows, token);
        return new NotificationPageReadResult(views.Select(view => view with { Priority = priorities[view.Id], Metadata = metadata[view.Id] }).ToArray(),
            last?.OccurredAtUtc, last?.Id, now, unread);
    }

    public Task<NotificationMarkReadPersistenceResult> MarkReadAsync(Guid recipientUserId, Guid notificationId,
        string idempotencyKey, string requestFingerprint, string expectedVersion, CancellationToken cancellationToken = default)
        => MarkReadAsync(recipientUserId, notificationId, idempotencyKey, requestFingerprint, expectedVersion, null, cancellationToken);

    public async Task<NotificationMarkReadPersistenceResult> MarkReadAsync(Guid recipientUserId, Guid notificationId,
        string idempotencyKey, string requestFingerprint, string expectedVersion, UserRoleCode? authenticatedRole,
        CancellationToken cancellationToken = default)
    {
        IdempotencyOperationResult result;
        try
        {
            result = await receipts.ExecuteSerializableAsync(recipientUserId, null, ReadOperation, idempotencyKey,
                requestFingerprint, async token =>
                {
                    var notification = await AuthorizedRowAsync(recipientUserId, notificationId, authenticatedRole, true, token);
                    if (notification is null) return (Guid.NewGuid(), Serialize(NotificationMarkReadPersistenceStatus.NotFound, null, notificationId));
                    if (Convert.ToBase64String(notification.RowVersion) != expectedVersion)
                        return (Guid.NewGuid(), Serialize(NotificationMarkReadPersistenceStatus.StaleConcurrency, null, notificationId));
                    notification.MarkRead(clock.GetUtcNow()); await db.SaveChangesAsync(token);
                    return (Guid.NewGuid(), Serialize(NotificationMarkReadPersistenceStatus.Success,
                        (await AuthorizedViewsAsync(recipientUserId, [notification], token))[0], notificationId));
                }, cancellationToken, async token =>
                {
                    var notification = await AuthorizedRowAsync(recipientUserId, notificationId, authenticatedRole, false, token);
                    var receipt = await db.IdempotencyRecords.AsNoTracking().SingleAsync(row => row.ActorUserId == recipientUserId &&
                        row.ProjectId == null && row.Operation == ReadOperation && row.IdempotencyKey == idempotencyKey.Trim(), token);
                    var original = JsonSerializer.Deserialize<StoredOutcome>(receipt.OutcomeJson, ReadJson);
                    // Old successful receipts carry their original resource in the copied view. New
                    // outcomes also pin stale/missing targets; an unproven legacy target stays protected.
                    var originalId = original?.TargetNotificationId ?? original?.Notification?.Id;
                    if (originalId is not Guid target || target == Guid.Empty)
                        throw new AccessDenied(NotificationMarkReadPersistenceStatus.NotFound);
                    var originalRow = target == notificationId ? notification :
                        await AuthorizedRowAsync(recipientUserId, target, authenticatedRole, false, token);
                    if (originalRow is null && original?.Status != NotificationMarkReadPersistenceStatus.NotFound ||
                        notification is null && (target != notificationId || original?.Status != NotificationMarkReadPersistenceStatus.NotFound))
                        throw new AccessDenied(NotificationMarkReadPersistenceStatus.NotFound);
                });
        }
        catch (AccessDenied exception) { db.ChangeTracker.Clear(); return new(exception.Status); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new(NotificationMarkReadPersistenceStatus.StaleConcurrency); }
        if (result.Status == IdempotencyOperationStatus.Conflict) return new(NotificationMarkReadPersistenceStatus.IdempotentConflict);
        var stored = JsonSerializer.Deserialize<StoredOutcome>(result.OutcomeJson, ReadJson)
            ?? throw new InvalidOperationException("Notification receipt outcome is invalid.");
        return new(result.Status == IdempotencyOperationStatus.Replayed && stored.Status == NotificationMarkReadPersistenceStatus.Success
            ? NotificationMarkReadPersistenceStatus.Replayed : stored.Status, stored.Notification);
    }

    private async Task<Notification?> AuthorizedRowAsync(Guid actor, Guid id, UserRoleCode? expectedRole, bool tracking, CancellationToken token)
    {
        var role = await PrincipalAsync(actor, expectedRole, token);
        if (role is null) throw new AccessDenied(NotificationMarkReadPersistenceStatus.Unauthorized);
        var query = db.Notifications.FromSqlInterpolated($"SELECT * FROM [Notifications] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}");
        var row = await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(token);
        if (row is null) return null;
        if (row.RecipientUserId != actor || !await Visible(actor, role.Value).AnyAsync(value => value.Id == id, token))
            throw new AccessDenied(NotificationMarkReadPersistenceStatus.NotFound);
        return row;
    }

    private async Task<T> ReadAsync<T>(Guid actor, Func<UserRoleCode, CancellationToken, Task<T>> action, Func<T> denied, CancellationToken token,
        UserRoleCode? expectedRole = null)
    {
        async Task<T> Read()
        {
            var role = await PrincipalAsync(actor, expectedRole, token);
            if (role is null) return denied();
            await BackfillOwnedScopesAsync(actor, token);
            return await action(role.Value, token);
        }
        if (db.Database.CurrentTransaction is not null) return await Read();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            try
            {
                var value = await Read();
                await transaction.CommitAsync(token);
                return value;
            }
            catch
            {
                // The owned transaction also writes legacy scope sidecars. A retry must reload
                // from SQL after rollback instead of reusing the failed attempt's tracked rows.
                db.ChangeTracker.Clear();
                throw;
            }
        });
    }
    private async Task<UserRoleCode?> PrincipalAsync(Guid actor, UserRoleCode? expectedRole, CancellationToken token)
    {
        await Anh02ReceiptAuthority.LockAsync(db, actor, null, token);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == actor, token);
        if (user is null || user.Status != UserStatus.Active || user.MustChangePassword || user.RoleCode == UserRoleCode.Unknown ||
            expectedRole.HasValue && user.RoleCode != expectedRole.Value ||
            !await db.Roles.AsNoTracking().AnyAsync(row => row.Code == user.RoleCode && row.IsActive, token)) return null;
        await db.ProjectMembers.FromSqlInterpolated($"SELECT * FROM [ProjectMembers] WITH (UPDLOCK,HOLDLOCK) WHERE [UserId]={actor} ORDER BY [ProjectId],[Id]")
            .AsNoTracking().ToListAsync(token);
        reporterRequestsAvailable = user.RoleCode == UserRoleCode.Reporter &&
            await ReporterSupplementRequest.IsAvailableAsync(db, token);
        completedReports = [];
        if (user.RoleCode == UserRoleCode.Reporter)
        {
            var candidates = await (from notice in db.Notifications
                                    join report in db.Reports on notice.SourceEntityId equals report.Id
                                    where notice.RecipientUserId == actor && report.ReporterUserId == actor &&
                                        notice.SourceEntityType == "Report" && notice.EventType == ReporterRepairProgress.CompletionEvent
                                    select report.Id).Distinct().ToArrayAsync(token);
            var current = new List<Guid>();
            foreach (var report in candidates)
                if (await ReporterRepairProgress.PublishedAsync(db, report, token) is { Status: "ACCEPTED" })
                    current.Add(report);
            completedReports = current.ToArray();
        }
        return user.RoleCode;
    }
    private async Task<NotificationReadView[]> AuthorizedViewsAsync(Guid actor, IReadOnlyList<Notification> rows, CancellationToken token)
    {
        // Keep the request as the unique notification source. Reporter navigation opens its own report.
        var requestIds = rows.Where(row => row.Id == row.SourceEntityId && row.RecipientUserId == actor &&
            row.SourceEntityType == nameof(ReporterSupplementRequest) && row.EventType == ReporterSupplementRequest.NotificationEvent)
            .Select(row => row.Id).ToArray();
        Dictionary<Guid, Guid> reports = [];
        if (reporterRequestsAvailable && requestIds.Length > 0)
            reports = await (from request in db.Set<ReporterSupplementRequest>()
                             join report in db.Reports on request.ReportId equals report.Id
                             where requestIds.Contains(request.Id) && report.ReporterUserId == actor
                             select new { request.Id, request.ReportId }).ToDictionaryAsync(r => r.Id, r => r.ReportId, token);
        return rows.Select(row => new NotificationReadView(row.Id, row.Body, reports.GetValueOrDefault(row.Id, row.SourceEntityId),
            row.ReadAt != null, row.OccurredAtUtc, row.RowVersion)).ToArray();
    }
    // Preserve original internal JSON names so old readers can decode outcomes.
    private static string Serialize(NotificationMarkReadPersistenceStatus status, NotificationReadView? notification, Guid targetNotificationId)
        => JsonSerializer.Serialize(new StoredOutcome(status, notification, targetNotificationId));
    private sealed record StoredOutcome(NotificationMarkReadPersistenceStatus Status, NotificationReadView? Notification, Guid? TargetNotificationId = null);
    private sealed class AccessDenied(NotificationMarkReadPersistenceStatus status) : Exception
    { public NotificationMarkReadPersistenceStatus Status { get; } = status; }
}
