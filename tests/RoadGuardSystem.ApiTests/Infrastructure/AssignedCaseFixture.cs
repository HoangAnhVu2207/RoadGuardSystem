using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Cases;

namespace RoadGuardSystem.ApiTests.Infrastructure;

/// <summary>Pre-existing assigned Cases for downstream tests. New assignments are tested through W08.</summary>
internal static class AssignedCaseFixture
{
    internal static async Task SeedAsync(AuthenticationSqlServerFixture sql, Guid caseId, Guid project,
        Guid? route = null, Guid? segmentSet = null)
    {
        _ = sql.GetOwnedSeedDatabaseIdentity();
        await using var db = sql.CreateDbContext();
        var incident = await db.IncidentCases.SingleAsync(x => x.Id == caseId);
        incident.Triage(project, CaseVerificationMethod.ExistingEvidence, "Historical assigned Case fixture", DateTimeOffset.UtcNow);
        db.Entry(incident).Property<Guid?>("GeometryRouteVersionId").CurrentValue = route;
        db.Entry(incident).Property<Guid?>("GeometrySegmentSetId").CurrentValue = segmentSet;
        db.Entry(incident).Property<long>("Revision").CurrentValue++;
        await db.SaveChangesAsync();
    }
}
