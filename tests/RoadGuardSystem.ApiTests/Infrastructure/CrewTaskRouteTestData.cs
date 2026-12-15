using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;

namespace RoadGuardSystem.ApiTests.Infrastructure;

internal static class CrewTaskRouteTestData
{
    internal static readonly DateTimeOffset Warranty = new(2030, 12, 16, 0, 0, 0, TimeSpan.Zero);

    internal static async Task InstallSchema(RoadGuardDbContext db)
    {
        if (await db.Database.SqlQueryRaw<int>(
                "SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskRouteSections', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]").SingleAsync() == 0)
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(SchemaPath("RC4-BE-B2.routes.sql")));
    }

    internal static async Task<(Guid Id, Guid VersionId)[]> SeedSections(RoadGuardDbContext db, Guid project)
    {
        var factory = new GeometryFactory(new PrecisionModel(), 32648);
        var sections = new (Guid Id, Guid VersionId)[2];
        for (var i = 0; i < sections.Length; i++)
        {
            var road = RoadSection.Create(Guid.NewGuid(), project, Guid.NewGuid().ToString("N"));
            var line = factory.CreateLineString([new(i * 100, 0), new((i + 1) * 100, 0)]);
            var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true, line, DateTimeOffset.UtcNow, "Route test");
            db.AddRange(road, version);
            sections[i] = (road.Id, version.Id);
        }
        await db.SaveChangesAsync();
        return sections;
    }

    internal static async Task SeedRoute(RoadGuardDbContext db, Guid project, Guid route, string geometryVersion,
        (Guid Id, Guid VersionId)[] sections, string centerline = "[[106.7,10.77],[106.701,10.77],[106.702,10.77]]")
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskRoutes (ProjectId, Id, GeometryVersion, Centerline, WarrantyEndsAt)
            VALUES ({project}, {route}, {geometryVersion}, {centerline}, {Warranty})
            """);
        for (var i = sections.Length - 1; i >= 0; i--)
            await InsertSection(db, project, route, i, sections[i]);
    }

    internal static Task<int> InsertSection(RoadGuardDbContext db, Guid project, Guid route, int ordinal,
        (Guid Id, Guid VersionId) section) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskRouteSections
                (ProjectId, RouteId, Ordinal, RoadSectionId, RoadSectionVersionId, FromM, ToM, WidthM, WarrantyEndsAt)
            VALUES ({project}, {route}, {ordinal}, {section.Id}, {section.VersionId},
                {ordinal * 100d}, {(ordinal + 1) * 100d}, {6d + ordinal}, {Warranty.AddDays(ordinal)})
            """);

    internal static string SchemaPath(string file, [CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../planning/development", file));
}
