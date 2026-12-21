using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    public Task<bool> CanAccessPointPhotoAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        string purpose, bool mutation, CancellationToken token)
        => CanAccessPointPhotoAsync(db, actor, role, project, observation, purpose, mutation, clock.GetUtcNow(), token);

    internal static async Task<bool> CanAccessPointPhotoAsync(RoadGuardDbContext context, Guid actor, UserRoleCode role,
        Guid project, Guid observation, string purpose, bool mutation, DateTimeOffset at, CancellationToken token)
    {
        if (!FieldDiscovery.IsPhotoPurpose(purpose)) return false;
        var locked = mutation && context.Database.CurrentTransaction is not null;
        if (locked) await Anh02ReceiptAuthority.LockAsync(context, actor, project, token);
        if (await CanAccessPolicyPhotoAsync(context, actor, role, project, observation, purpose, mutation, at, token) is bool policyAllowed)
            return policyAllowed;
        var points = context.Set<FieldRepairPoint>();
        var point = await (locked ? points.FromSqlInterpolated(
            $"SELECT * FROM [FieldRepairPoints] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={observation}") : points).AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == observation && x.ProjectId == project, token);
        if (point is null) return purpose == FieldDiscovery.PhotoPurpose &&
            await CanAccessPhotoAsync(context, actor, role, project, observation, mutation, token, at);
        if (role == UserRoleCode.Supervisor)
            return !mutation && point.State == "CONFIRMED" && await HasAuthorityAsync(context, actor, role, project, at, token);
        if (!await CanAccessPhotoAsync(context, actor, role, project, observation, false, token, at)) return false;
        if (!mutation) return true;
        if (role != UserRoleCode.RepairCrew || point.CrewId != actor ||
            !await context.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, token)) return false;
        var parent = await ParentAsync(context, project, point.ParentTaskId, token);
        var assignment = await ActiveAssignmentAsync(context, point.ParentTaskId, token);
        if (parent is null || !CanReport(parent.Status) || assignment?.Id != point.ParentAssignmentId ||
            assignment.AssignedToUserId != actor) return false;
        return purpose == FieldDiscovery.AfterPhotoPurpose
            ? point.State is "FINISHED" or "SUPPLEMENT_REQUIRED"
            : point.State is "RECORDED" or "ASSESSED";
    }

    public Task<bool> CanAccessPhotoAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        bool mutation, CancellationToken token)
        => CanAccessPhotoAsync(db, actor, role, project, observation, mutation, token, clock.GetUtcNow());

    internal static async Task<bool> CanAccessPhotoAsync(RoadGuardDbContext context, Guid actor, UserRoleCode role,
        Guid project, Guid observation, bool mutation, CancellationToken token, DateTimeOffset? at = null)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew) ||
            mutation && role != UserRoleCode.RepairCrew) return false;
        var locked = mutation && context.Database.CurrentTransaction is not null;
        if (locked) await Anh02ReceiptAuthority.LockAsync(context, actor, project, token);
        if (!await HasAuthorityAsync(context, actor, role, project, at ?? DateTimeOffset.UtcNow, token)) return false;
        var query = context.Set<FieldDiscovery>();
        var row = await (locked ? query.FromSqlInterpolated(
            $"SELECT * FROM [FieldDiscoveries] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={observation}") : query)
            .AsNoTracking().SingleOrDefaultAsync(x => x.Id == observation && x.ProjectId == project, token);
        if (row is null) return false;
        if (role == UserRoleCode.ProjectManager) return row.State != "DRAFT";
        if (row.CrewId != actor) return false;
        if (!mutation) return true;
        if (row.State is not ("DRAFT" or "SUPPLEMENT_REQUIRED") ||
            !await context.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, token))
            return false;
        var parent = await ParentAsync(context, project, row.ParentTaskId, token);
        var assignment = await ActiveAssignmentAsync(context, row.ParentTaskId, token);
        return parent is not null && assignment?.Id == row.ParentAssignmentId && assignment.AssignedToUserId == actor;
    }

    // The protected file service checks current actor/project and source visibility first.
    // PM reviews retained point facts; SUP receives only the effective confirmed submission's files.
    public async Task<bool> IsSubmittedPhotoAsync(UserRoleCode role, Guid project, Guid observation, Guid file, CancellationToken token)
    {
        if (await IsPolicyPhotoSubmittedAsync(role, project, observation, file, token) is bool policyAllowed) return policyAllowed;
        var point = await Points.AsNoTracking().SingleOrDefaultAsync(x => x.Id == observation && x.ProjectId == project, token);
        if (point is null) return await IsSubmittedPhotoAsync(project, observation, file, token);
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor)) return false;
        return await (from entry in db.Set<FieldRepairPointEntry>().AsNoTracking()
                      join photo in db.Set<FieldRepairPointEvidence>().AsNoTracking() on entry.Id equals photo.EntryId
                      where entry.PointId == observation && entry.ProjectId == project && photo.FileId == file &&
                          (role == UserRoleCode.ProjectManager
                              ? entry.Kind == "ASSESSMENT" || entry.Kind == "SUBMISSION" || entry.Kind == "INCIDENT"
                              : point.State == "CONFIRMED" && entry.Kind == "SUBMISSION" && entry.Id == point.LatestSubmissionId)
                      select photo.FileId).AnyAsync(token) || role == UserRoleCode.ProjectManager &&
                          await IsSubmittedPhotoAsync(project, observation, file, token);
    }

    public Task<bool> IsSubmittedPhotoAsync(Guid project, Guid observation, Guid file, CancellationToken token)
        => (from entry in Entries.AsNoTracking()
            join photo in db.Set<FieldDiscoveryEvidence>().AsNoTracking() on entry.Id equals photo.EntryId
            where entry.ProjectId == project && entry.ObservationId == observation && entry.Kind == "SUBMISSION" &&
                  photo.FileId == file
            select photo.FileId).Union(
                from entry in db.Set<FieldRepairPointEntry>().AsNoTracking()
                join photo in db.Set<FieldRepairPointEvidence>().AsNoTracking() on entry.Id equals photo.EntryId
                where entry.ProjectId == project && entry.PointId == observation && entry.Kind == "SUBMISSION" && photo.FileId == file
                select photo.FileId).AnyAsync(token);

    public async Task<RepairWorkflowResult> ReadDiscoveryAsync(Guid actor, UserRoleCode role, Guid project,
        Guid? observation, Guid? afterId, int limit, string? state, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew) ||
            !await HasAuthorityAsync(db, actor, role, project, clock.GetUtcNow(), token))
            return new(403, "access_forbidden");
        if (limit is < 1 or > 100 || state is not null && !States.Contains(state, StringComparer.Ordinal))
            return new(400, "validation_error");
        var rows = Observations.AsNoTracking().Where(row => row.ProjectId == project);
        rows = role == UserRoleCode.RepairCrew ? rows.Where(x => x.CrewId == actor) : rows.Where(x => x.State != "DRAFT");
        if (observation is Guid id)
        {
            var row = await rows.SingleOrDefaultAsync(x => x.Id == id, token);
            return row is null ? new(404, "not_found") : new(200, Value: await ViewAsync(row, token),
                Version: Version(row.RowVersion));
        }
        if (state is not null) rows = rows.Where(x => x.State == state);
        if (afterId is Guid after) rows = rows.Where(x => x.Id.CompareTo(after) > 0);
        var page = await rows.OrderBy(x => x.Id).Take(limit + 1).ToArrayAsync(token);
        var items = page.Take(limit).Select(x => new FieldDiscoveryListItem(x.Id, x.ParentTaskId, x.CrewId, x.State,
            x.DefectId, x.CreatedAt, Version(x.RowVersion))).ToArray();
        return new(200, Value: new FieldDiscoveryPage(items, page.Length > limit ? items[^1].Id : null));
    }

    private async Task<FieldDiscoveryView> ViewAsync(FieldDiscovery row, CancellationToken token)
    {
        var entries = await Entries.AsNoTracking().Where(x => x.ProjectId == row.ProjectId && x.ObservationId == row.Id)
            .OrderBy(x => x.RecordedAt).ThenBy(x => x.Id).ToArrayAsync(token);
        var latest = entries.SingleOrDefault(x => x.Id == row.LatestSubmissionId);
        var reasons = latest is null ? [] : JsonSerializer.Deserialize<string[]>(latest.ReasonsJson, Json)!;
        FieldDiscoveryRepairView? repair = null;
        if (row.RepairItemId is Guid itemId)
        {
            var binding = await (from item in db.RepairItems.AsNoTracking()
                                 join current in db.Set<RepairFieldTaskBinding>().AsNoTracking() on item.CurrentBindingId equals (Guid?)current.Id
                                 where item.ProjectId == row.ProjectId && item.Id == itemId
                                 select new { PackageId = EF.Property<Guid>(item, "PackageId"), item.Id, RowVersion = EF.Property<byte[]>(item, "RowVersion"), current.TaskId, current.AssignmentId })
                .SingleOrDefaultAsync(token);
            if (binding is not null)
                repair = new(binding.PackageId, binding.Id, binding.TaskId, binding.AssignmentId, Version(binding.RowVersion));
        }
        return new(row.Id, row.ProjectId, row.ParentTaskId, row.ParentAssignmentId, row.CrewId, row.State, row.DefectId,
            row.CreatedAt, Version(row.RowVersion), reasons, repair,
            entries.Select(x => new FieldDiscoveryEntryView(x.Id, x.Kind, x.ActorId, x.RecordedAt,
                JsonSerializer.Deserialize<JsonElement>(x.PayloadJson, Json), JsonSerializer.Deserialize<string[]>(x.ReasonsJson, Json)!))
                .ToArray());
    }
}
