using System.Text.Json;
using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Projects;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.DirectoryQueries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Identity;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed record CrewTaskRouteSnapshot(Guid RouteId, string GeometryVersion, double[][] Centerline,
    CrewTaskRouteSectionSnapshot[] Sections, DateTimeOffset WarrantyEndsAt)
{
    [JsonIgnore] public bool SourceCurrent { get; init; } = true;
    [JsonIgnore] public ProjectRouteVertex[]? MeasuredVertices { get; init; }
    [JsonIgnore] public int? EngineeringUtmSrid { get; init; }

    public IEnumerable<CrewTaskRouteSectionSnapshot> DisplaySections() =>
        Sections.SelectMany(section => section.WidthIntervals is null
            ? [section]
            : section.WidthIntervals.Select(interval => section with
                { FromM = (double)interval.FromM, ToM = (double)interval.ToM, WidthM = (double)interval.WidthM }));
}

public sealed record CrewTaskRouteSectionSnapshot(Guid SectionId, Guid RoadSectionVersionId, double FromM, double ToM,
    double WidthM, DateTimeOffset WarrantyEndsAt)
{
    [JsonIgnore] public Guid? SegmentSetId { get; init; }
    [JsonIgnore] public bool? ReverseSection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectRouteWidth[]? WidthIntervals { get; init; }
}

public static class CrewTaskRouteResolver
{
    internal const string ManagedVersionPrefix = "r4-";
    internal static async Task<bool> HasSetupSchemaAsync(RoadGuardDbContext db, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskRoutes', N'U') IS NOT NULL
                             AND OBJECT_ID(N'dbo.CrewTaskRouteSections', N'U') IS NOT NULL
                             AND OBJECT_ID(N'dbo.ProjectRouteRevisions', N'U') IS NOT NULL
                             AND OBJECT_ID(N'dbo.ProjectRouteRevisionSections', N'U') IS NOT NULL
                        THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;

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

        var snapshot = Resolve(routeId, rows);
        if (snapshot is null || !snapshot.GeometryVersion.StartsWith(ManagedVersionPrefix, StringComparison.Ordinal))
            return snapshot;
        if (!await HasSetupSchemaAsync(db, ct))
            return null;

        var metadata = await db.Database.SqlQuery<RevisionMetadata>($"""
            SELECT EngineeringUtmSrid, MeasuredVertices FROM dbo.ProjectRouteRevisions WITH (HOLDLOCK)
            WHERE ProjectId={projectId} AND RouteId={routeId} AND GeometryVersion={snapshot.GeometryVersion}
            """).SingleOrDefaultAsync(ct);
        var sources = await db.Database.SqlQuery<RevisionSection>($"""
            SELECT s.Ordinal, s.RoadSectionId, s.RoadSectionVersionId, s.SegmentSetId, s.ReverseSection, s.WidthIntervals,
                CASE WHEN v.IsCurrent=1 AND p.Status='PUBLISHED' THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END AS SourceCurrent
            FROM dbo.ProjectRouteRevisionSections s WITH (HOLDLOCK)
            JOIN dbo.RoadSectionVersions v WITH (HOLDLOCK) ON v.Id=s.RoadSectionVersionId
            LEFT JOIN dbo.RoadSegmentSets p WITH (HOLDLOCK) ON p.Id=s.SegmentSetId AND p.RoadSectionVersionId=s.RoadSectionVersionId
            WHERE s.ProjectId={projectId} AND s.RouteId={routeId} AND s.GeometryVersion={snapshot.GeometryVersion}
            """).OrderBy(source => source.Ordinal).ToArrayAsync(ct);
        var vertices = Deserialize<ProjectRouteVertex[]>(metadata?.MeasuredVertices);
        if (metadata?.EngineeringUtmSrid is null || vertices is not { Length: >= 2 } ||
            sources.Length != snapshot.Sections.Length)
            return null;

        for (var i = 0; i < sources.Length; i++)
        {
            var (source, section) = (sources[i], snapshot.Sections[i]);
            var widths = Deserialize<ProjectRouteWidth[]>(source.WidthIntervals);
            if (source.Ordinal != i || source.RoadSectionId != section.SectionId ||
                source.RoadSectionVersionId != section.RoadSectionVersionId ||
                source.SegmentSetId is null || !source.ReverseSection.HasValue || widths is not { Length: > 0 })
                return null;

            snapshot.Sections[i] = section with
                { SegmentSetId = source.SegmentSetId, ReverseSection = source.ReverseSection, WidthIntervals = widths };
        }

        return snapshot with
        {
            MeasuredVertices = vertices,
            EngineeringUtmSrid = metadata.EngineeringUtmSrid,
            SourceCurrent = sources.All(source => source.SourceCurrent)
        };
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

    public static IQueryable<ApplicationUser> AssigneesByName(IQueryable<ApplicationUser> users,
        string? search, DirectoryNamePosition? after)
    {
        if (search is not null)
        {
            var id = DirectorySearch.ExactId(search);
            var pattern = DirectorySearch.FoldStroke(search)!;
            users = users.Where(user => user.Id == id ||
                EF.Functions.Collate(EF.Functions.Collate(user.DisplayName, DirectorySearch.Binary)
                    .Replace("\u0110", "D").Replace("\u0111", "d"), DirectorySearch.Search).Contains(pattern));
        }
        if (after is not null)
        {
            users = users.Where(user => string.Compare(EF.Functions.Collate(user.DisplayName, DirectorySearch.NameOrder), after.Name) > 0 ||
                EF.Functions.Collate(user.DisplayName, DirectorySearch.NameOrder) == after.Name && user.Id.CompareTo(after.Id) > 0);
        }
        return users.OrderBy(user => EF.Functions.Collate(user.DisplayName, DirectorySearch.NameOrder)).ThenBy(user => user.Id);
    }

    internal static async Task<bool> HasSchemaAsync(RoadGuardDbContext db, CancellationToken ct)
    {
        return await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskRoutes', N'U') IS NOT NULL
                             AND OBJECT_ID(N'dbo.CrewTaskRouteSections', N'U') IS NOT NULL
                        THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;
    }

    private static T? Deserialize<T>(string? json) where T : class
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    private sealed class RevisionMetadata
    {
        public int? EngineeringUtmSrid { get; set; }
        public string? MeasuredVertices { get; set; }
    }

    private sealed class RevisionSection
    {
        public int Ordinal { get; set; }
        public Guid RoadSectionId { get; set; }
        public Guid RoadSectionVersionId { get; set; }
        public Guid? SegmentSetId { get; set; }
        public bool? ReverseSection { get; set; }
        public string? WidthIntervals { get; set; }
        public bool SourceCurrent { get; set; }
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
