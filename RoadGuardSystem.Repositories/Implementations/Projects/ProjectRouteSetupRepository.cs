using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Projects;

public sealed record ProjectRouteCandidate(Guid RoadSectionId, Guid? RoadSectionVersionId, Guid? SegmentSetId,
    double[]? Start, double[]? End, decimal? LengthM, ProjectRouteWidth[] WidthProfile,
    DateTimeOffset? WarrantyEndsAt, string[] Warnings, Guid[] RouteIds);

public sealed record ProjectRouteCandidatePage(ProjectRouteCandidate[] Items, Guid? NextCursor);
public sealed record ProjectRouteWriteResult(Guid RouteId, string GeometryVersion);
public sealed class ProjectRouteSetupException(int status, string code, int? ordinal = null) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public int? Ordinal { get; } = ordinal;
}

public interface IProjectRouteSetupRepository
{
    Task<ProjectRouteCandidatePage> CandidatesAsync(Guid project, Guid after, int limit, CancellationToken ct);
    Task<ProjectRouteWriteResult> WriteAsync(Guid project, Guid actor, Guid? route, ProjectRouteSelection[] selections,
        string key, string? ifMatch, Func<CancellationToken, Task<bool>> authorized, CancellationToken ct);
}

public sealed partial class ProjectRouteSetupRepository(RoadGuardDbContext db, IdempotencyOperationService receipts, TimeProvider clock)
    : IProjectRouteSetupRepository
{
    public static string EntityTag(string version)
    {
        var value = version.All(character => character is >= '!' and <= '~' and not '"')
            ? version
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version))).ToLowerInvariant();
        return '"' + value + '"';
    }

    public async Task<ProjectRouteCandidatePage> CandidatesAsync(Guid project, Guid after, int limit, CancellationToken ct)
    {
        if (!await CrewTaskRouteResolver.HasSetupSchemaAsync(db, ct))
            throw new ProjectRouteSetupException(503, "route_setup_schema_unavailable");

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var srid = await db.Projects.Where(row => row.Id == project).Select(row => row.EngineeringUtmSrid).SingleAsync(ct);
            var ids = await db.RoadSections.AsNoTracking().Where(row => row.ProjectId == project && row.Id.CompareTo(after) > 0)
                .OrderBy(row => row.Id).Select(row => row.Id).Take(limit + 1).ToArrayAsync(ct);
            var page = ids.Take(limit).ToArray();
            var sources = await ReadSourcesAsync(db, project, srid, page, ct);
            var mappings = await MappingsAsync(db, project, ct);
            var items = page.Select(id => sources[id].Candidate with
            {
                RouteIds = mappings.Where(row => row.RoadSectionId == id).Select(row => row.RouteId).Distinct().ToArray()
            }).ToArray();
            await transaction.CommitAsync(ct);
            return new ProjectRouteCandidatePage(items, ids.Length > limit ? page[^1] : null);
        });
    }

    internal static async Task CreateAutomaticInTransactionAsync(RoadGuardDbContext context, Guid project,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        // Geometry publish already holds the same per-project lock. Existing registry heads are never auto-replaced.
        if (!await CrewTaskRouteResolver.HasSetupSchemaAsync(context, ct) || await AnyRoutesAsync(context, project, ct))
            return;

        var row = await context.Projects.AsNoTracking().SingleAsync(item => item.Id == project, ct);
        if (row.Status == ProjectStatus.Closed || row.EngineeringUtmSrid is not int srid)
            return;

        var sources = await ReadSourcesAsync(context, project, srid, null, ct);
        if (sources.Count == 0 || sources.Values.Any(item => item.Source is null))
            return;

        var layout = ProjectRouteBuilder.FindUniqueFullPath(sources.Values.Select(item => item.Source!).ToArray());
        if (layout is null) return;

        var id = Guid.NewGuid();
        await PersistAsync(context, project, id, null, layout, srid, actor, now, ct);
        await context.SaveChangesAsync(ct);
    }

    public async Task<ProjectRouteWriteResult> WriteAsync(Guid project, Guid actor, Guid? route,
        ProjectRouteSelection[] selections, string key, string? ifMatch, Func<CancellationToken, Task<bool>> authorized,
        CancellationToken ct)
    {
        var operation = route.HasValue ? "rc4.route.replace" : "rc4.route.create";
        async Task Guard(CancellationToken token)
        {
            await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
            if (!await authorized(token)) throw new ProjectRouteSetupException(403, "access_forbidden");
        }

        var fingerprint = Hash(new { route, selections, ifMatch });
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var receipt = await receipts.ExecuteSerializableAsync(actor, project, operation, key, fingerprint, async token =>
                {
                    await GeometryWorkflowPersistenceService.LockProjectAsync(db, project, token);
                    await Guard(token);
                    if (await db.IdempotencyRecords.AsNoTracking().AnyAsync(row => row.ActorUserId == actor &&
                        row.ProjectId == project && row.Operation == operation && row.IdempotencyKey == key, token))
                        throw new ExistingReceipt();

                    var result = await WriteInTransactionAsync(project, actor, route, selections, ifMatch, token);
                    return (result.RouteId, JsonSerializer.Serialize(result));
                }, ct, receiptAccessGuard: Guard);
                if (receipt.Status == IdempotencyOperationStatus.Conflict)
                    throw new ProjectRouteSetupException(409, "idempotency_conflict");
                return JsonSerializer.Deserialize<ProjectRouteWriteResult>(receipt.OutcomeJson)!;
            }
            catch (ExistingReceipt) when (attempt == 0) { db.ChangeTracker.Clear(); }
        }
    }

    private async Task<ProjectRouteWriteResult> WriteInTransactionAsync(Guid project, Guid actor, Guid? route,
        ProjectRouteSelection[] selections, string? ifMatch, CancellationToken ct)
    {
        if (!await CrewTaskRouteResolver.HasSetupSchemaAsync(db, ct))
            throw new ProjectRouteSetupException(503, "route_setup_schema_unavailable");

        var row = await db.Projects.AsNoTracking().SingleAsync(item => item.Id == project, ct);
        if (row.Status == ProjectStatus.Closed) throw new ProjectRouteSetupException(409, "project_closed");

        var old = route.HasValue
            ? await CrewTaskRouteResolver.ReadAsync(db, project, route.Value, ct)
                ?? throw new ProjectRouteSetupException(404, "not_found")
            : null;
        if (old is not null && !string.Equals(ifMatch, EntityTag(old.GeometryVersion), StringComparison.Ordinal))
            throw new ProjectRouteSetupException(412, "concurrency_conflict");

        var sectionIds = selections.Select(item => item.RoadSectionId).ToArray();
        var sources = await ReadSourcesAsync(db, project, row.EngineeringUtmSrid, sectionIds, ct);
        var selected = new List<(ProjectRouteSource Source, bool Reverse)>(selections.Length);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < selections.Length; i++)
        {
            var input = selections[i];
            if (!seen.Add(input.RoadSectionId))
                throw new ProjectRouteSetupException(422, "route_section_repeated", i);

            var option = sources.GetValueOrDefault(input.RoadSectionId);
            if (option?.Candidate.RoadSectionVersionId != input.RoadSectionVersionId ||
                option.Candidate.SegmentSetId != input.SegmentSetId)
                throw new ProjectRouteSetupException(409, "route_source_changed", i);
            if (option.Source is null)
                throw new ProjectRouteSetupException(422, option.Candidate.Warnings[0], i);
            selected.Add((option.Source, input.ReverseSection));
        }

        var layout = ProjectRouteBuilder.Build(selected, out var invalid);
        if (layout is null || row.EngineeringUtmSrid is not int srid)
            throw new ProjectRouteSetupException(422, "route_geometry_disconnected_or_ambiguous", invalid);

        var contentHash = ContentHash(layout, srid);
        if (old is not null && await db.Database.SqlQuery<string>($"""
            SELECT ContentHash AS [Value] FROM dbo.ProjectRouteRevisions
            WHERE ProjectId={project} AND RouteId={route} AND GeometryVersion={old.GeometryVersion}
            """).AnyAsync(hash => hash == contentHash, ct))
            return new(old.RouteId, old.GeometryVersion);

        var mappings = await MappingsAsync(db, project, ct);
        var otherRoutes = mappings.Where(item => item.RouteId != route).GroupBy(item => item.RouteId).ToArray();
        if (otherRoutes.Any(group =>
        {
            var ordered = group.OrderBy(item => item.Ordinal).Select(item => item.RoadSectionId).ToArray();
            return sectionIds.SequenceEqual(ordered) || sectionIds.SequenceEqual(ordered.Reverse());
        }))
            throw new ProjectRouteSetupException(409, "route_mapping_exists");

        var touched = sectionIds.Concat(old?.Sections.Select(section => section.SectionId) ?? []).ToHashSet();
        var overlappingRoutes = otherRoutes.Where(group => group.Any(item => touched.Contains(item.RoadSectionId)))
            .Select(group => group.Key).ToArray();
        if (await HasInUseRouteAsync(project, route, overlappingRoutes, ct))
            throw new ProjectRouteSetupException(409, "route_mapping_in_use");
        if (old is not null)
        {
            var affectedVersions = old.Sections.Select(section => section.RoadSectionVersionId)
                .Concat(selected.Select(item => item.Source.RoadSectionVersionId)).Distinct().ToArray();
            if (await HasDependentCaseAsync(project, affectedVersions, ct))
                throw new ProjectRouteSetupException(409, "route_mapping_in_use");

            await ArchiveLegacyAsync(project, old, ct);
        }

        return await PersistAsync(db, project, route ?? Guid.NewGuid(), old, layout, srid, actor, clock.GetUtcNow(), ct);
    }

    private async Task<bool> HasInUseRouteAsync(Guid project, Guid? current, Guid[] overlaps, CancellationToken ct)
    {
        var affectedRoutes = current is Guid route ? overlaps.Append(route).ToArray() : overlaps;
        if (affectedRoutes.Length == 0) return false;
        if (await TableExistsAsync("dbo.CrewTaskRouteHolds", ct) &&
            await db.Database.SqlQuery<Guid>($"""
                SELECT RouteId AS [Value] FROM dbo.CrewTaskRouteHolds WITH (HOLDLOCK) WHERE ProjectId={project}
                """).AnyAsync(routeId => affectedRoutes.Contains(routeId), ct))
            return true;
        var missions = new DroneMissionRepository(db, clock);
        foreach (var routeId in affectedRoutes)
        {
            if (await missions.HasOpenMissionForRouteAsync(project, routeId, ct))
                return true;
        }

        return current is not null && await TableExistsAsync("dbo.NormalRepairPackages", ct) &&
            await db.Database.SqlQuery<int>($"""
                SELECT 1 AS [Value] FROM dbo.NormalRepairPackages WITH (HOLDLOCK)
                WHERE ProjectId={project} AND RouteId={current} AND State IN ('SUBMITTED','RETURNED','APPROVED','DISPATCHED')
                """).AnyAsync(ct);
    }

    private async Task<bool> HasDependentCaseAsync(Guid project, Guid[] affectedVersions, CancellationToken ct)
    {
        if (!await TableExistsAsync("dbo.ReporterVerificationPoints", ct)) return false;

        return await (from point in db.Set<ReporterVerificationPoint>()
                      join incident in db.IncidentCases on point.CaseId equals incident.Id
                      where point.ProjectId == project && incident.ProjectId == project &&
                          affectedVersions.Contains(point.RoadSectionVersionId) &&
                          (incident.Status == IncidentCaseStatus.Open || incident.Status == IncidentCaseStatus.AwaitingEvidence)
                      select point.Id).AnyAsync(ct);
    }

    private Task<bool> TableExistsAsync(string name, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""SELECT ISNULL(OBJECT_ID({name}, N'U'), 0) AS [Value]""").AnyAsync(id => id != 0, ct);

    private async Task ArchiveLegacyAsync(Guid project, CrewTaskRouteSnapshot route, CancellationToken ct)
    {
        if (route.MeasuredVertices is not null) return;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.ProjectRouteRevisions(ProjectId, RouteId, GeometryVersion, Centerline, WarrantyEndsAt)
            SELECT ProjectId, Id, GeometryVersion, Centerline, WarrantyEndsAt
            FROM dbo.CrewTaskRoutes WHERE ProjectId={project} AND Id={route.RouteId};
            INSERT INTO dbo.ProjectRouteRevisionSections
                (ProjectId, RouteId, GeometryVersion, Ordinal, RoadSectionId, RoadSectionVersionId, FromM, ToM, WidthM, WarrantyEndsAt)
            SELECT ProjectId, RouteId, {route.GeometryVersion}, Ordinal, RoadSectionId, RoadSectionVersionId, FromM, ToM, WidthM, WarrantyEndsAt
            FROM dbo.CrewTaskRouteSections WHERE ProjectId={project} AND RouteId={route.RouteId};
            """, ct);
    }

    private static async Task<ProjectRouteWriteResult> PersistAsync(RoadGuardDbContext context, Guid project, Guid route,
        CrewTaskRouteSnapshot? previous, ProjectRouteLayout layout, int srid, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var version = CrewTaskRouteResolver.ManagedVersionPrefix + Guid.NewGuid().ToString("N");
        var centerline = JsonSerializer.Serialize(layout.Vertices.Select(vertex => new[] { vertex.Longitude, vertex.Latitude }));
        if (previous is null)
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.CrewTaskRoutes(ProjectId, Id, GeometryVersion, Centerline, WarrantyEndsAt)
                VALUES({project}, {route}, {version}, {centerline}, {layout.WarrantyEndsAt})
                """, ct);
        else
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.CrewTaskRoutes SET GeometryVersion={version}, Centerline={centerline}, WarrantyEndsAt={layout.WarrantyEndsAt}
                WHERE ProjectId={project} AND Id={route};
                DELETE FROM dbo.CrewTaskRouteSections WHERE ProjectId={project} AND RouteId={route};
                """, ct);

        var vertices = JsonSerializer.Serialize(layout.Vertices);
        var hash = ContentHash(layout, srid);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.ProjectRouteRevisions
                (ProjectId, RouteId, GeometryVersion, Centerline, WarrantyEndsAt, EngineeringUtmSrid, MeasuredVertices, ContentHash)
            VALUES({project}, {route}, {version}, {centerline}, {layout.WarrantyEndsAt}, {srid}, {vertices}, {hash})
            """, ct);
        for (var ordinal = 0; ordinal < layout.Sections.Length; ordinal++)
        {
            var section = layout.Sections[ordinal];
            var source = section.Source;
            // The compatibility projection needs one width per section; use its leading width, while the
            // immutable revision retains every interval without changing the logical section's identity.
            var from = (double)section.FromM;
            var to = (double)section.ToM;
            var width = (double)section.Widths[0].WidthM;
            var widths = JsonSerializer.Serialize(section.Widths);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.CrewTaskRouteSections
                    (ProjectId, RouteId, Ordinal, RoadSectionId, RoadSectionVersionId, FromM, ToM, WidthM, WarrantyEndsAt)
                VALUES({project}, {route}, {ordinal}, {source.RoadSectionId}, {source.RoadSectionVersionId},
                    {from}, {to}, {width}, {source.WarrantyEndsAt});
                INSERT INTO dbo.ProjectRouteRevisionSections
                    (ProjectId, RouteId, GeometryVersion, Ordinal, RoadSectionId, RoadSectionVersionId, SegmentSetId,
                     ReverseSection, FromM, ToM, WidthM, WidthIntervals, WarrantyEndsAt)
                VALUES({project}, {route}, {version}, {ordinal}, {source.RoadSectionId}, {source.RoadSectionVersionId},
                    {source.SegmentSetId}, {section.ReverseSection}, {from}, {to}, {width}, {widths}, {source.WarrantyEndsAt});
                """, ct);
        }

        context.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, now, previous is null ? "project_route_create" : "project_route_replace",
            "ProjectRoute", route, null, JsonSerializer.Serialize(new { project_id = project, geometry_version = version }),
            "PROJECT_ROUTE_SETUP", "PROJECT_API", null, snapshotAllowedPropertyNames: ["project_id", "geometry_version"]));
        return new(route, version);
    }

    private static string ContentHash(ProjectRouteLayout layout, int srid) => Hash(new
    {
        srid,
        layout.Vertices,
        Sections = layout.Sections.Select(section => new
        {
            section.Source.RoadSectionId,
            section.Source.RoadSectionVersionId,
            section.Source.SegmentSetId,
            section.Source.WarrantyEndsAt,
            section.ReverseSection,
            section.FromM,
            section.ToM,
            section.Widths
        })
    });

    private static string Hash(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();

    private static Task<bool> AnyRoutesAsync(RoadGuardDbContext context, Guid project, CancellationToken ct) =>
        context.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value] FROM dbo.CrewTaskRoutes WITH (HOLDLOCK) WHERE ProjectId={project}
            """).AnyAsync(ct);

    private sealed record Mapping(Guid RouteId, Guid RoadSectionId, int Ordinal);
    private static Task<Mapping[]> MappingsAsync(RoadGuardDbContext context, Guid project, CancellationToken ct) =>
        context.Database.SqlQuery<Mapping>($"""
            SELECT RouteId, RoadSectionId, Ordinal FROM dbo.CrewTaskRouteSections WITH (HOLDLOCK)
            WHERE ProjectId={project}
            """).ToArrayAsync(ct);

    private sealed class ExistingReceipt : Exception;
}
