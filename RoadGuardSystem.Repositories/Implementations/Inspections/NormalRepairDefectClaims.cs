using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal static class NormalRepairDefectClaims
{
    internal static async Task<bool> IsClosedAsync(RoadGuardDbContext db, Guid project, Guid defect, CancellationToken ct) =>
        await NormalRepairSchema.IsAvailableAsync(db, ct) &&
        await LockActiveOrClosed(db, project).AnyAsync(row => row.DefectId == defect && row.Closed, ct);

    internal sealed class Claim
    {
        public Guid DefectId { get; set; }
        public Guid PackageId { get; set; }
        public bool Closed { get; set; }
    }

    // Both callers keep these locks until the plan or source mutation commits.
    public static IQueryable<Claim> LockActiveOrClosed(RoadGuardDbContext db, Guid project) =>
        db.Database.SqlQuery<Claim>($"""
            SELECT claim.DefectId, claim.PackageId,
                CONVERT(bit, CASE WHEN package.State='CLOSED' THEN 1 ELSE 0 END) AS Closed
            FROM dbo.NormalRepairClaims claim WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.NormalRepairPackages package ON package.Id=claim.PackageId AND package.ProjectId=claim.ProjectId
            WHERE claim.ProjectId={project} AND (claim.ReleasedAt IS NULL OR
                (package.State='CLOSED' AND claim.ReleasedAt=package.ClosedAt))
            """);
}
