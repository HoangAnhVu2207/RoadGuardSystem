using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.ApiTests.Infrastructure;

internal static class B4VerificationSchema
{
    internal static async Task EnsureAsync(AuthenticationSqlServerFixture sql)
    {
        _ = sql.GetOwnedSeedDatabaseIdentity();
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(
            CrewTaskRouteTestData.SchemaPath("RC4-BE-B4.schema.sql")));
    }

    internal static async Task<Guid> SeedFieldAsync(AuthenticationSqlServerFixture sql, Guid projectId, Guid routeId,
        Guid sectionVersionId, Guid caseId, Guid reportId, Guid evidenceId, Guid[] fileIds, decimal latitude, decimal longitude)
    {
        await EnsureAsync(sql);
        await using var db = sql.CreateDbContext();
        var version = await db.Reports.Where(r => r.Id == reportId).Select(r => EF.Property<byte[]>(r, "RowVersion")).SingleAsync();
        var point = await db.Set<ReporterVerificationPoint>().SingleOrDefaultAsync(p => p.CaseId == caseId &&
            p.ReportId == reportId && p.EvidenceId == evidenceId);
        if (point is null)
        {
            point = new ReporterVerificationPoint
            {
                Id = Guid.NewGuid(),
                CaseId = caseId,
                ProjectId = projectId,
                ReportId = reportId,
                EvidenceId = evidenceId,
                RoadSectionVersionId = sectionVersionId,
                Latitude = latitude,
                Longitude = longitude,
                AccuracyMeters = 10,
                ReportVersion = Convert.ToBase64String(version),
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Add(point);
        }
        var task = await db.FileScopes.Where(s => fileIds.Contains(s.FileId) && s.ProjectId == projectId)
            .Select(s => s.TargetId).Distinct().SingleAsync();
        var uploads = await db.UploadSessions.Where(u => fileIds.Contains(u.FileId) && u.SupersededByUploadId == null)
            .ToArrayAsync();
        db.Add(new ReporterFieldSource
        {
            Id = Guid.NewGuid(),
            PointId = point.Id,
            TaskId = task!.Value,
            RouteId = routeId,
            AssignmentId = Guid.NewGuid(),
            Round = 1,
            ResultId = Guid.NewGuid(),
            Outcome = "CONFIRMED",
            State = "ACCEPTED",
            EvidenceJson = System.Text.Json.JsonSerializer.Serialize(uploads.Select(u =>
                new RoadGuardSystem.Repositories.Implementations.Cases.FieldEvidencePin(Guid.NewGuid(), u.FileId,
                    Convert.ToBase64String(u.RowVersion))))
        });
        await db.SaveChangesAsync();
        return point.Id;
    }
}
