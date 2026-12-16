using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Identity;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed record CrewTaskRouteSnapshot(Guid RouteId, string GeometryVersion, double[][] Centerline,
    CrewTaskRouteSectionSnapshot[] Sections, DateTimeOffset WarrantyEndsAt);

public sealed record CrewTaskRouteSectionSnapshot(Guid SectionId, Guid RoadSectionVersionId, double FromM, double ToM,
    double WidthM, DateTimeOffset WarrantyEndsAt);

public static class CrewTaskRouteResolver
{
    public static async Task<(Guid RouteId, string GeometryVersion)[]> ListAsync(
        RoadGuardDbContext db, Guid projectId, Guid after, int take, CancellationToken ct)
    {
        if (!await HasSchemaAsync(db, ct))
            return [];

        // Page routes before joining their sections. Keep looking past malformed configurations
        // so every advertised route passes the same mapping checks as the detail endpoint.
        var items = new List<(Guid, string)>();
        while (items.Count < take)
        {
            var rows = await db.Database.SqlQuery<MappingRow>($"""
                SELECT r.Id AS RouteId, r.GeometryVersion, r.WarrantyEndsAt AS RouteWarrantyEndsAt,
                    CASE WHEN s.Ordinal = 0 THEN r.Centerline ELSE N'' END AS Centerline,
                    s.Ordinal, s.RoadSectionId, s.RoadSectionVersionId, s.FromM, s.ToM, s.WidthM, s.WarrantyEndsAt
                FROM (
                    SELECT TOP ({take}) Id, ProjectId, GeometryVersion, WarrantyEndsAt, Centerline
                    FROM dbo.CrewTaskRoutes AS candidate WITH (HOLDLOCK)
                    WHERE ProjectId = {projectId} AND Id > {after}
                      AND EXISTS (SELECT 1 FROM dbo.CrewTaskRouteSections AS firstSection WITH (HOLDLOCK)
                                  WHERE firstSection.ProjectId = candidate.ProjectId AND firstSection.RouteId = candidate.Id
                                    AND firstSection.Ordinal = 0)
                    ORDER BY Id
                ) AS r
                JOIN dbo.CrewTaskRouteSections AS s WITH (HOLDLOCK) ON s.ProjectId = r.ProjectId AND s.RouteId = r.Id
                """).OrderBy(row => row.RouteId).ThenBy(row => row.Ordinal).ToListAsync(ct);

            var groups = rows.GroupBy(row => row.RouteId).ToArray();
            foreach (var group in groups)
            {
                if (Resolve(group.Key, group.ToArray()) is { } route)
                    items.Add((route.RouteId, route.GeometryVersion));
                if (items.Count == take)
                    break;
            }
            if (groups.Length < take)
                break;
            after = groups[^1].Key;
        }
        return items.ToArray();
    }

    public static async Task<CrewTaskRouteSnapshot?> ReadAsync(RoadGuardDbContext db, Guid projectId, Guid routeId,
        CancellationToken ct)
    {
        if (!await HasSchemaAsync(db, ct))
            return null;

        var rows = await db.Database.SqlQuery<MappingRow>($"""
            SELECT r.Id AS RouteId, r.GeometryVersion, r.Centerline, r.WarrantyEndsAt AS RouteWarrantyEndsAt,
                s.Ordinal, s.RoadSectionId, s.RoadSectionVersionId, s.FromM, s.ToM, s.WidthM, s.WarrantyEndsAt
            FROM dbo.CrewTaskRoutes AS r WITH (HOLDLOCK)
            JOIN dbo.CrewTaskRouteSections AS s WITH (HOLDLOCK) ON s.ProjectId = r.ProjectId AND s.RouteId = r.Id
            WHERE r.ProjectId = {projectId} AND r.Id = {routeId}
            """).OrderBy(row => row.Ordinal).ToListAsync(ct);

        return Resolve(routeId, rows);
    }

    private static CrewTaskRouteSnapshot? Resolve(Guid routeId, IReadOnlyList<MappingRow> rows)
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(rows[0].GeometryVersion))
            return null;

        var centerline = ParseCenterline(rows[0].Centerline);
        if (centerline is null)
            return null;

        var sections = new CrewTaskRouteSectionSnapshot[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Ordinal != i || (i > 0 && row.FromM < rows[i - 1].ToM))
                return null;

            sections[i] = new(row.RoadSectionId, row.RoadSectionVersionId, row.FromM, row.ToM, row.WidthM,
                row.WarrantyEndsAt.ToUniversalTime());
        }

        return new(routeId, rows[0].GeometryVersion, centerline, sections, rows[0].RouteWarrantyEndsAt.ToUniversalTime());
    }

    public static IQueryable<ApplicationUser> EligibleAssignees(RoadGuardDbContext db, Guid projectId, UserRoleCode role,
        DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        return db.Users.AsNoTracking().Where(user => user.Status == UserStatus.Active &&
            user.RoleCode == role && !user.MustChangePassword &&
            db.Roles.Any(entry => entry.Code == role && entry.IsActive) &&
            db.ProjectMembers.Any(member => member.ProjectId == projectId && member.UserId == user.Id &&
                member.RoleCode == role && member.Status == ProjectMemberStatus.Active && member.ValidFrom <= today &&
                (member.ValidTo == null || member.ValidTo >= today)));
    }

    internal static async Task<bool> HasSchemaAsync(RoadGuardDbContext db, CancellationToken ct)
    {
        return await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskRoutes', N'U') IS NOT NULL
                             AND OBJECT_ID(N'dbo.CrewTaskRouteSections', N'U') IS NOT NULL
                        THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;
    }

    private static double[][]? ParseCenterline(string json)
    {
        double[][]? positions;
        try
        {
            positions = JsonSerializer.Deserialize<double[][]>(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (positions is not { Length: >= 2 } || positions.Any(point => point is not { Length: 2 } ||
                !double.IsFinite(point[0]) || point[0] is < -180 or > 180 ||
                !double.IsFinite(point[1]) || point[1] is < -90 or > 90))
            return null;

        var first = positions[0];
        return positions.Skip(1).Any(point => point[0] != first[0] || point[1] != first[1]) ? positions : null;
    }

    private sealed class MappingRow
    {
        public Guid RouteId { get; set; }
        public string GeometryVersion { get; set; } = null!;
        public string Centerline { get; set; } = null!;
        public DateTimeOffset RouteWarrantyEndsAt { get; set; }
        public int Ordinal { get; set; }
        public Guid RoadSectionId { get; set; }
        public Guid RoadSectionVersionId { get; set; }
        public double FromM { get; set; }
        public double ToM { get; set; }
        public double WidthM { get; set; }
        public DateTimeOffset WarrantyEndsAt { get; set; }
    }
}
