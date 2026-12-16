using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Repairs;

public sealed class B5NormalIntegritySqlTests(IdentitySqlServerFixture fixture) : IClassFixture<IdentitySqlServerFixture>
{
    private static string SchemaPath(string file, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../planning/development", file));

    [Fact]
    public async Task MultiDefectSchemaPreservesScopedClaimsAndOneSuccessorPerRevision()
    {
        await using var db = fixture.CreateDbContext();
        foreach (var file in new[] { "RC4-BE-B1.schema.sql", "RC4-BE-B2.routes.sql", "RC4-BE-B2.schema.sql",
                     "RC4-BE-B3.schema.sql", "RC4-BE-B5.schema.sql" })
        {
            var path = SchemaPath(file);
            Assert.True(File.Exists(path), $"Missing additive schema for isolated verification: {file}");
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(path));
        }

        Assert.Equal(7, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name IN
            ('NormalRepairPackages','NormalRepairPlanRevisions','NormalRepairPlanItems','NormalRepairClaims',
             'NormalRepairRounds','NormalRepairRoundItems','NormalRepairObligationLinks')
            """).SingleAsync());
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.NormalRepairClaims')
                AND is_unique=1 AND has_filter=1
            ) THEN 1 ELSE 0 END) AS [Value]
            """).SingleAsync());

        await fixture.SeedRolesAsync(db);
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(Guid.NewGuid(), "B5-1", "B5 claim scope", null, null, null, null, now);
        var otherProject = Project.Create(Guid.NewGuid(), "B5-2", "B5 claim scope", null, null, null, null, now);
        var actor = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = "b5-plan-pm",
            DisplayName = "B5 plan PM",
            PasswordHash = "fixture-test-user",
            RoleCode = UserRoleCode.ProjectManager,
            Status = UserStatus.Active,
            CreatedAt = now
        };
        var road = RoadSection.Create(Guid.NewGuid(), project.Id, "B5 road");
        var geometry = new GeometryFactory(new PrecisionModel(), 32648);
        var section = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
            geometry.CreateLineString([new(600000, 1100000), new(600100, 1100000)]), now, "B5 section");
        var type = DefectType.Create("B5-FIXTURE", "B5 fixture defect");
        var rows = Enumerable.Range(1, 2).Select(offset => Defect.Create(Guid.NewGuid(), project.Id, section.Id,
            null, type.Code, null, DefectSeverity.Low, DefectStatus.Verified,
            geometry.CreatePoint(new Coordinate(600000 + offset, 1100000)), now)).ToArray();
        var repair = RepairObligation.Create(Guid.NewGuid(), project.Id, rows[0].Id,
            RepairObligationKind.FormalRepair, true,
            RepairActualScope.Create(Guid.NewGuid(), road.Id, "v1", "B5 track", 0, 100, -1, 1));
        var safety = RepairObligation.Create(Guid.NewGuid(), project.Id, rows[0].Id,
            RepairObligationKind.TemporarySafety, true,
            RepairActualScope.Create(Guid.NewGuid(), road.Id, "v1", "B5 track", 0, 100, -1, 1));
        db.AddRange(project, otherProject, actor, road, section, type, repair, safety);
        db.AddRange(rows);
        await db.SaveChangesAsync();

        var route = Guid.NewGuid();
        var firstPackage = Guid.NewGuid();
        var secondPackage = Guid.NewGuid();
        var otherPackage = Guid.NewGuid();
        var centerline = "[[105,10],[105.001,10]]";
        var expiry = now.AddDays(3);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskRoutes (ProjectId,Id,GeometryVersion,Centerline,WarrantyEndsAt)
            VALUES ({project.Id},{route},'v1',{centerline},{expiry}), ({otherProject.Id},{route},'v1',{centerline},{expiry});
            INSERT dbo.CrewTaskRouteSections (ProjectId,RouteId,Ordinal,RoadSectionId,RoadSectionVersionId,FromM,ToM,WidthM,WarrantyEndsAt)
            VALUES ({project.Id},{route},0,{road.Id},{section.Id},0,100,6,{expiry});
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,State,CreatedAt)
            VALUES ({firstPackage},{project.Id},{route},'SUBMITTED',{now}),
                ({secondPackage},{project.Id},{route},'SUBMITTED',{now}), ({otherPackage},{otherProject.Id},{route},'SUBMITTED',{now});
            """);
        foreach (var defect in rows) await ClaimAsync(project.Id, defect.Id, firstPackage);
        Assert.Contains((await Assert.ThrowsAsync<SqlException>(() => ClaimAsync(project.Id, rows[0].Id, secondPackage))).Number,
            new[] { 2601, 2627 });
        Assert.Equal(51081, (await Assert.ThrowsAsync<SqlException>(() => ClaimAsync(otherProject.Id, rows[0].Id, otherPackage))).Number);
        var root = Guid.NewGuid();
        var child = Guid.NewGuid();
        await ReviseAsync(root, null);
        await ReviseAsync(child, root);
        Assert.Contains((await Assert.ThrowsAsync<SqlException>(() => ReviseAsync(Guid.NewGuid(), root))).Number,
            new[] { 2601, 2627 });
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.NormalRepairClaims WHERE PackageId={firstPackage}
            """).SingleAsync());

        await AddPlanItemAsync(rows[0].Id, null, null);
        await AddObligationLinkAsync(repair.Id);
        var malformedDecision = await Record.ExceptionAsync(() => AddPlanItemAsync(rows[1].Id, null, "No decision was made"));
        var unrelatedSafety = await Record.ExceptionAsync(() => AddObligationLinkAsync(safety.Id));
        Assert.Equal((547, 51082), ((malformedDecision as SqlException)?.Number, (unrelatedSafety as SqlException)?.Number));

        Task ClaimAsync(Guid projectId, Guid defectId, Guid packageId) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({projectId},{defectId},{packageId})
            """);

        Task ReviseAsync(Guid revision, Guid? previous) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairPlanRevisions (Id,PackageId,PreviousRevisionId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
            VALUES ({revision},{firstPackage},{previous},'SUBMITTED','v1','[]',{actor.Id},{now})
            """);

        Task AddPlanItemAsync(Guid defect, string? decision, string? reason) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairPlanItems (PackageId,RevisionId,DefectId,RoadSectionVersionId,Method,CheckIds,Decision,Reason)
            VALUES ({firstPackage},{root},{defect},{section.Id},'Patch','["CLEAN"]',{decision},{reason})
            """);

        Task AddObligationLinkAsync(Guid obligation) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairObligationLinks (ObligationId,PackageId,DefectId)
            VALUES ({obligation},{firstPackage},{rows[0].Id})
            """);
    }
}

