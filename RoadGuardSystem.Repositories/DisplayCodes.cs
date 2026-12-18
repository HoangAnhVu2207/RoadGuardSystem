using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories;

public sealed record DisplayCode(Guid ObjectId, string Code, Guid? ProjectId);

public static class DisplayCodes
{
    public static bool IsValid(string? text) =>
        text is { Length: 5 or 6 } && text.ToUpperInvariant().All("ABCDEFGHJKLMNPQRSTUVWXYZ23456789".Contains);

    // Routes are scoped by project, legs by mission. Mirrors RC4-PM13-CodesSix.sql.
    public static Guid ChildKey(Guid parent, Guid child)
    {
        Span<byte> pair = stackalloc byte[32];
        parent.TryWriteBytes(pair);
        child.TryWriteBytes(pair[16..]);
        return new Guid(System.Security.Cryptography.SHA256.HashData(pair).AsSpan(0, 16));
    }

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
        if (!IsValid(code) ||
            !await InstalledAsync(db, ct)) return null;
        return await Query(db, kind).Where(row => row.ProjectId == projectId && row.Code == code)
            .Select(row => (Guid?)row.ObjectId).SingleOrDefaultAsync(ct);
    }
}
