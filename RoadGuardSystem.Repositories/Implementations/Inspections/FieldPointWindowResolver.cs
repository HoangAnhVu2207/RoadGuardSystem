using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

// Resolves original durable parent facts. It never accepts a device timestamp, receipt timestamp or dueAt as the root.
internal static class FieldPointWindowResolver
{
    internal sealed record Result(FieldPointWindow? Window, string? MissingReason);

    internal static Task<Result> ResolveAsync(RoadGuardDbContext db, FieldDiscovery source,
        FieldDiscoveryGrant grant, CancellationToken token)
        => ResolveParentAsync(db, source.ProjectId, source.ParentTaskId, source.ParentAssignmentId, source.CrewId, grant, token);

    internal static async Task<Result> ResolveParentAsync(RoadGuardDbContext db, Guid project, Guid task, Guid assignment,
        Guid crew, FieldDiscoveryGrant grant, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Resolve the original window inside the admission transaction.");
        if (grant.ProjectId != project || grant.ParentTaskId != task ||
            grant.ParentAssignmentId != assignment || grant.CrewId != crew)
            return new(null, "FIELD_GRANT_SCOPE_MISMATCH");
        var first = await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.TaskId == task && x.ProjectId == project, token);
        if (first is null || first.AssignmentId != assignment || first.OriginalActorId != crew)
            return new(null, "POINT_PARENT_START_CONTEXT_UNAVAILABLE");
        if (first.VerifiedOriginalAt is not DateTimeOffset original || first.TimeProvenance == "CLAIMED_OFFLINE")
            return new(null, "POINT_PARENT_TIME_UNVERIFIED");
        var end = original.AddHours(24);
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == project && x.TaskId == task && x.AssignmentId == assignment &&
            x.CrewId == crew, token);
        if (authorization is not null)
        {
            if (authorization.FirstStartOriginId != first.Id || authorization.FirstStartPayloadHash != first.ContentHash ||
                authorization.TimeProvenance == RepairTimeProvenance.Uncertain || authorization.VerifiedStartedAt != original ||
                authorization.ExpiresAt is null || authorization.ExpiresAt > end)
                return new(null, "POINT_PARENT_TIME_SOURCE_MISMATCH");
            end = authorization.ExpiresAt.Value;
        }
        try { return new(FieldPointWindow.Inherit(first.Id, original, end, grant.StartsAt, grant.EndsAt), null); }
        catch (ArgumentException) { return new(null, "POINT_PARENT_GRANT_WINDOWS_DO_NOT_OVERLAP"); }
    }
}
