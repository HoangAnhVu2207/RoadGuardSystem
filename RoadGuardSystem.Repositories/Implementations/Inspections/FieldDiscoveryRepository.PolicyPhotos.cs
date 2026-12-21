using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private static async Task<bool?> CanAccessPolicyPhotoAsync(RoadGuardDbContext context, Guid actor, UserRoleCode role,
        Guid project, Guid pointId, string purpose, bool mutation, DateTimeOffset at, CancellationToken token)
    {
        var point = await context.Set<FieldPolicyPointExecution>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == pointId && x.ProjectId == project, token);
        if (point is null) return null;
        if (role is not (UserRoleCode.RepairCrew or UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
            !await HasAuthorityAsync(context, actor, role, project, at, token)) return false;
        if (role == UserRoleCode.Supervisor) return !mutation && point.State == "CONFIRMED";
        if (role == UserRoleCode.ProjectManager)
            return !mutation && (point.SubjectKind == FieldPolicyPointRules.AssignedDefect ||
                await context.Set<FieldDiscovery>().AnyAsync(x => x.Id == point.SourceId && x.State != "DRAFT", token));
        if (point.CrewId != actor) return false;
        var parent = await ParentAsync(context, project, point.ParentTaskId, token);
        var assignment = await ActiveAssignmentAsync(context, point.ParentTaskId, token);
        if (parent is null || assignment?.Id != point.AssignmentId || assignment.AssignedToUserId != actor) return false;
        if (!mutation) return true;
        if (!CanReport(parent.Status) || !await context.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, token))
            return false;
        return purpose == FieldDiscovery.AfterPhotoPurpose
            ? point.State is "FINISHED" or "SUPPLEMENT_REQUIRED"
            : point.State is "RECORDED" or "ASSESSED" or "NORMAL_REFERRED";
    }
    private async Task<bool?> IsPolicyPhotoSubmittedAsync(UserRoleCode role, Guid project, Guid pointId, Guid file, CancellationToken token)
    {
        var point = await PolicyPoints.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pointId && x.ProjectId == project, token);
        if (point is null) return null;
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor)) return false;
        var entries = await PolicyEntries.AsNoTracking().Where(x => x.PointId == pointId && x.ProjectId == project &&
            (role == UserRoleCode.ProjectManager && (x.Kind == "ASSESSMENT" || x.Kind == "SUBMISSION" || x.Kind == "INCIDENT") ||
             role == UserRoleCode.Supervisor && point.State == "CONFIRMED" && x.Id == point.LatestSubmissionId && x.Kind == "SUBMISSION"))
            .Select(x => x.PayloadJson).ToArrayAsync(token);
        foreach (var payload in entries)
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("photos", out var photos) && photos.ValueKind == JsonValueKind.Array &&
                photos.EnumerateArray().Any(x => x.GetProperty("fileId").GetGuid() == file)) return true;
        }
        return role == UserRoleCode.ProjectManager && point.SourceId is Guid sid &&
            await (from entry in Entries.AsNoTracking()
                   join photo in db.Set<FieldDiscoveryEvidence>().AsNoTracking() on entry.Id equals photo.EntryId
                   where entry.ProjectId == project && entry.ObservationId == sid && photo.FileId == file
                   select photo.FileId).AnyAsync(token);
    }
}
