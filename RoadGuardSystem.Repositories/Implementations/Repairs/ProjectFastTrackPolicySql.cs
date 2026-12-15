using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal static class ProjectFastTrackPolicySql
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record State(Guid? HeadId, ProjectFastTrackPolicyRevision? Policy, string[] Missing);

    internal sealed class DraftRow
    {
        public Guid Id { get; set; }
        public Guid? BaseRevisionId { get; set; }
        public string Definition { get; set; } = null!;
        public byte[] Version { get; set; } = null!;
    }

    internal sealed class RevisionRow
    {
        public Guid Id { get; set; }
        public int RevisionNo { get; set; }
        public DateTimeOffset EffectiveAt { get; set; }
        public DateTimeOffset? ValidUntil { get; set; }
        public string Methods { get; set; } = null!;
        public byte[] Version { get; set; } = null!;
    }

    internal static T Decode<T>(string value) =>
        JsonSerializer.Deserialize<T>(value, Json) ?? throw new InvalidOperationException("Missing policy definition.");

    internal static async Task<bool> HasSchemaAsync(RoadGuardDbContext db, CancellationToken token) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.ProjectFastTrackPolicyPins', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
            """).SingleAsync(token) == 1;

    internal static async Task<bool> IsHeldAsync(RoadGuardDbContext db, Guid project, CancellationToken token) =>
        await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM dbo.ProjectFastTrackPolicyPins WHERE ProjectId = {project} AND ReleasedAt IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(token) == 1;

    internal static Task<DraftRow?> DraftAsync(RoadGuardDbContext db, Guid project, Guid id, CancellationToken token) =>
        db.Database.SqlQuery<DraftRow>($"""
            SELECT Id, BaseRevisionId, Definition, [Version]
            FROM dbo.ProjectFastTrackPolicyDrafts WHERE ProjectId = {project} AND Id = {id}
            """).SingleOrDefaultAsync(token);

    internal static Task<RevisionRow?> HeadAsync(RoadGuardDbContext db, Guid project, CancellationToken token) =>
        db.Database.SqlQuery<RevisionRow>($"""
            SELECT r.Id, r.RevisionNo, r.EffectiveAt, r.ValidUntil, r.Methods, r.[Version]
            FROM dbo.ProjectFastTrackPolicyHeads h JOIN dbo.ProjectFastTrackPolicyRevisions r
                ON h.RevisionId = r.Id AND h.ProjectId = r.ProjectId
            WHERE h.ProjectId = {project}
            """).SingleOrDefaultAsync(token);

    internal static Task<RevisionRow?> RevisionAsync(RoadGuardDbContext db, Guid project, Guid id, CancellationToken token) =>
        db.Database.SqlQuery<RevisionRow>($"""
            SELECT Id, RevisionNo, EffectiveAt, ValidUntil, Methods, [Version]
            FROM dbo.ProjectFastTrackPolicyRevisions WHERE ProjectId = {project} AND Id = {id}
            """).SingleOrDefaultAsync(token);

    internal static Task<Guid?> LatestDraftAsync(RoadGuardDbContext db, Guid project, Guid? basis, CancellationToken token)
    {
        var parameter = new SqlParameter("@basis", SqlDbType.UniqueIdentifier) { Value = (object?)basis ?? DBNull.Value };
        return db.Database.SqlQuery<Guid?>($"""
            SELECT TOP (1) d.Id AS [Value]
            FROM dbo.ProjectFastTrackPolicyDrafts d
            WHERE d.ProjectId = {project}
                AND (d.BaseRevisionId = {parameter} OR (d.BaseRevisionId IS NULL AND @basis IS NULL))
                AND NOT EXISTS (
                    SELECT 1 FROM dbo.ProjectFastTrackPolicyRevisions r WHERE r.ProjectId = d.ProjectId AND r.DraftId = d.Id
                )
            ORDER BY d.CreatedAt DESC, d.Id DESC
            """).SingleOrDefaultAsync(token);
    }

    internal static Task<string[]> ActiveCodesAsync(RoadGuardDbContext db, CancellationToken token)
    {
        var expected = FixedDefectCatalog.Codes.ToArray();
        return db.DefectTypes.AsNoTracking().Where(row => row.IsActive && expected.Contains(row.Code))
            .Select(row => row.Code).ToArrayAsync(token);
    }

    internal static async Task<State> StateAsync(RoadGuardDbContext db, Guid project, DateTimeOffset now, CancellationToken token)
    {
        var head = await HeadAsync(db, project, token);
        var codes = await ActiveCodesAsync(db, token);
        var view = head is null ? null : await ViewAsync(db, head, token);
        IEnumerable<string> activeAndCovered = view is null ? [] : codes.Intersect(view.Rules.Select(rule => rule.Code), StringComparer.Ordinal);
        var missing = ProjectFastTrackPolicyRules.MissingCodes(activeAndCovered);
        var ready = view is not null && missing.Length == 0 && view.EffectiveAt <= now &&
            (view.ValidUntil is null || view.ValidUntil > now) &&
            await db.Projects.AnyAsync(row => row.Id == project &&
                row.Status == ProjectStatus.Active, token);
        return new(head?.Id, ready ? view : null, missing);
    }

    internal static async Task<ProjectFastTrackPolicyRevision> ViewAsync(RoadGuardDbContext db, RevisionRow revision,
        CancellationToken token)
    {
        var values = await db.Database.SqlQuery<string>($"""
            SELECT Definition AS [Value] FROM dbo.ProjectFastTrackPolicyRules
            WHERE RevisionId = {revision.Id} ORDER BY Code OFFSET 0 ROWS
            """).ToListAsync(token);
        return new(revision.Id, revision.RevisionNo, revision.EffectiveAt,
            values.Select(Decode<ProjectFastTrackPolicyRule>).ToArray(),
            Decode<ProjectFastTrackPolicyMethod[]>(revision.Methods), revision.ValidUntil);
    }

    internal static async Task<string> InsertDraftAsync(RoadGuardDbContext db, Guid project, Guid id, Guid actor,
        ProjectFastTrackPolicyDefinition definition, DateTimeOffset now, CancellationToken token)
    {
        var basis = new SqlParameter("@baseRevision", SqlDbType.UniqueIdentifier) { Value = (object?)definition.BaseRevisionId ?? DBNull.Value };
        var body = JsonSerializer.Serialize(definition, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.ProjectFastTrackPolicyDrafts (Id, ProjectId, BaseRevisionId, CreatedAt, CreatedBy, Definition)
            VALUES ({id}, {project}, {basis}, {now}, {actor}, {body})
            """, token);
        var row = await DraftAsync(db, project, id, token);
        return Convert.ToBase64String(row!.Version);
    }

    internal static async Task<string> InsertRevisionAsync(RoadGuardDbContext db, Guid project, Guid id, Guid draft,
        Guid actor, int sequence, ProjectFastTrackPolicyDefinition definition, DateTimeOffset now, bool hasHead,
        CancellationToken token)
    {
        var until = new SqlParameter("@validUntil", SqlDbType.DateTimeOffset) { Value = (object?)definition.ValidUntil ?? DBNull.Value };
        var methods = JsonSerializer.Serialize(definition.Methods, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.ProjectFastTrackPolicyRevisions (Id, ProjectId, DraftId, RevisionNo, EffectiveAt, ValidUntil, PublishedBy, Methods)
            VALUES ({id}, {project}, {draft}, {sequence}, {now}, {until}, {actor}, {methods})
            """, token);
        foreach (var rule in definition.Rules)
        {
            var json = JsonSerializer.Serialize(rule, Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ProjectFastTrackPolicyRules (RevisionId, Code, Definition) VALUES ({id}, {rule.Code}, {json})
                """, token);
        }

        if (hasHead)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.ProjectFastTrackPolicyHeads SET RevisionId = {id} WHERE ProjectId = {project}
                """, token);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.ProjectFastTrackPolicyHeads (ProjectId, RevisionId) VALUES ({project}, {id})
                """, token);
        var row = await RevisionAsync(db, project, id, token);
        return Convert.ToBase64String(row!.Version);
    }
}

