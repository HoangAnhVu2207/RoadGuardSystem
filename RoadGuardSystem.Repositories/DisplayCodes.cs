using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories;

public sealed record DisplayCode(Guid ObjectId, string Code, Guid? ProjectId);

public static class DisplayCodes
{
    public static Task<bool> InstalledAsync(RoadGuardDbContext db, CancellationToken ct) =>
        db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DisplayCodes',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(ct);

    public static IQueryable<DisplayCode> Query(RoadGuardDbContext db, string kind) =>
        db.Database.SqlQuery<DisplayCode>($"SELECT ObjectId, Code, ProjectId FROM dbo.DisplayCodes WHERE Kind={kind}");

    public static async Task<string?> GetAsync(RoadGuardDbContext db, string kind, Guid id, CancellationToken ct) =>
        await InstalledAsync(db, ct)
            ? await Query(db, kind).Where(row => row.ObjectId == id).Select(row => row.Code).SingleOrDefaultAsync(ct)
            : null;

    public static async Task<Dictionary<Guid, string>> MapAsync(RoadGuardDbContext db, string kind,
        IEnumerable<Guid> ids, CancellationToken ct)
    {
        var keys = ids.Distinct().ToArray();
        if (keys.Length == 0 || !await InstalledAsync(db, ct)) return [];
        return await Query(db, kind).Where(row => keys.Contains(row.ObjectId))
            .ToDictionaryAsync(row => row.ObjectId, row => row.Code, ct);
    }

    public static async Task<Guid?> FindAsync(RoadGuardDbContext db, string kind, Guid projectId,
        string? search, CancellationToken ct)
    {
        var code = search?.Trim().ToUpperInvariant();
        if (code is not { Length: 5 } || !code.All("ABCDEFGHJKLMNPQRSTUVWXYZ23456789".Contains) ||
            !await InstalledAsync(db, ct)) return null;
        return await Query(db, kind).Where(row => row.ProjectId == projectId && row.Code == code)
            .Select(row => (Guid?)row.ObjectId).SingleOrDefaultAsync(ct);
    }
}
