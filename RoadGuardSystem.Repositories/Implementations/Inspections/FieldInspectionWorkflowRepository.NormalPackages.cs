using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class NormalPackageRow
    {
        public Guid Id { get; set; }
        public Guid ProjectId { get; set; }
        public Guid RouteId { get; set; }
        public Guid CurrentRevisionId { get; set; }
        public Guid? TaskId { get; set; }
        public bool FastTrackOnly { get; set; }
        public string State { get; set; } = "";
        public long Version { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? ClosedAt { get; set; }
        public Guid? ClosedBy { get; set; }
        public string Tag => CrewVersionTag(Version);
    }

    private static bool IsNormalPackageAction(CrewTaskAction action) => action is
        CrewTaskAction.ListNormalPackages or CrewTaskAction.GetNormalPackage or CrewTaskAction.SubmitNormalPackage or
        CrewTaskAction.DecideNormalPackage or CrewTaskAction.DispatchNormalPackage or CrewTaskAction.GetNormalExecution or
        CrewTaskAction.ReviewNormalAttempt or CrewTaskAction.ConfirmNormalPackage or
        CrewTaskAction.WithdrawNormalPackage or CrewTaskAction.LinkNormalRecurrence;

    private IQueryable<NormalPackageRow> NormalPackagesQuery(Guid projectId) =>
        db.Database.SqlQuery<NormalPackageRow>($"""
            SELECT Id, ProjectId, RouteId, CurrentRevisionId, TaskId, State, [Version], CreatedAt, ClosedAt, ClosedBy,
                CAST(CASE WHEN NOT EXISTS (SELECT 1 FROM dbo.NormalRepairPlanItems i
                    WHERE i.PackageId=p.Id AND i.RevisionId=p.CurrentRevisionId) AND EXISTS (
                    SELECT 1 FROM dbo.NormalRepairPlanRevisions r CROSS APPLY OPENJSON(r.FastTrackResultIds)
                    WHERE r.Id=p.CurrentRevisionId) THEN 1 ELSE 0 END AS bit) AS FastTrackOnly
            FROM dbo.NormalRepairPackages p WHERE ProjectId = {projectId} AND CurrentRevisionId IS NOT NULL
            """);

    private async Task<NormalPackageRow> LoadNormalPackageAsync(Guid projectId, Guid packageId, CancellationToken ct)
    {
        var package = await NormalPackagesQuery(projectId).SingleOrDefaultAsync(row => row.Id == packageId, ct);
        if (package is null) Deny(404, "not_found");
        return package;
    }
}
