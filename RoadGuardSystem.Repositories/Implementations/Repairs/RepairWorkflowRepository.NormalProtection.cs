using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Implementations.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    private async Task GuardLegacyNormalMutationAsync(Guid project, Guid defect, Guid? obligation, CancellationToken ct)
    {
        if (!await NormalRepairSchema.IsAvailableAsync(db, ct)) return;

        var managed = await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM dbo.NormalRepairClaims
                WHERE ProjectId={project} AND DefectId={defect} AND ReleasedAt IS NULL
            ) OR EXISTS (
                SELECT 1 FROM dbo.NormalRepairObligationLinks link
                JOIN dbo.NormalRepairPackages package ON package.Id=link.PackageId
                WHERE package.ProjectId={project} AND link.DefectId={defect} AND link.ObligationId={obligation}
                    AND package.State='CLOSED'
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);
        if (managed == 1) Deny(409, "normal_package_managed");
    }
}
