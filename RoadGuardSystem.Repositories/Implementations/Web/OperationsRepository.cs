using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository(RoadGuardDbContext db, TimeProvider clock) : IOperationsRepository
{
    public Task<T> ReadScopedAsync<T>(Guid actor, UserRoleCode role, Guid[] requested, DateTimeOffset asOf,
        Func<OperationsScope, Task<T>> read, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
                !await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, role, token))
                throw new OperationsReadException(403, "access_forbidden");

            var projects = db.Projects.AsNoTracking();
            if (role == UserRoleCode.ProjectManager)
            {
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                projects = projects.Where(project => db.ProjectMembers.Any(member =>
                    member.ProjectId == project.Id && member.UserId == actor && member.RoleCode == role &&
                    member.Status == ProjectMemberStatus.Active && member.ValidFrom <= today &&
                    (member.ValidTo == null || member.ValidTo >= today)));
            }
            if (requested.Length != 0)
                projects = projects.Where(project => requested.Contains(project.Id));

            var visible = await projects.Select(project => project.Id).OrderBy(id => id).ToArrayAsync(token);
            if (requested.Length != 0 && visible.Length != requested.Length)
                throw new OperationsReadException(role == UserRoleCode.Supervisor ? 404 : 403,
                    role == UserRoleCode.Supervisor ? "not_found" : "access_forbidden");

            var result = await read(new OperationsScope(actor, role, visible, asOf));
            await transaction.CommitAsync(token);
            return result;
        });

    private async Task RequireTablesAsync(CancellationToken token, params string[] tables)
    {
        var required = JsonSerializer.Serialize(tables);
        var missing = await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM OPENJSON({required}) AS source
                WHERE OBJECT_ID(CONCAT(N'dbo.', source.[value]), N'U') IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(token);
        if (missing != 0)
            throw new OperationsReadException(503, "service_unavailable");
    }

    private static string? SearchPattern(string? search)
    {
        if (search is null)
            return null;

        var normalized = search.Replace('Đ', 'D').Replace('đ', 'd');
        var literal = normalized.Replace("~", "~~").Replace("[", "~[").Replace("%", "~%").Replace("_", "~_");
        return $"%{literal}%";
    }

    private static Guid? SearchId(string? search) => Guid.TryParse(search, out var id) ? id : null;

    private abstract class RankedRow
    {
        public Guid Id { get; set; }
        public int SortRank { get; set; }
        public int SourceOrder { get; set; }
        public DateTimeOffset SortAt { get; set; }
    }

    private static async Task<(TRow[] Rows, OperationsCursor? Next)> PageAsync<TRow>(IQueryable<TRow> query,
        OperationsScope scope, int limit, OperationsCursor? after, CancellationToken token) where TRow : RankedRow
    {
        if (after is not null)
        {
            var rank = after.Rank;
            var time = after.SortAt;
            var source = after.SourceOrder;
            var id = after.Id;
            query = query.Where(row => row.SortRank > rank || row.SortRank == rank &&
                (row.SortAt > time || row.SortAt == time &&
                    (row.SourceOrder > source || row.SourceOrder == source && row.Id.CompareTo(id) > 0)));
        }
        var rows = await query.OrderBy(row => row.SortRank).ThenBy(row => row.SortAt)
            .ThenBy(row => row.SourceOrder).ThenBy(row => row.Id).Take(limit + 1).ToArrayAsync(token);
        if (rows.Length <= limit)
            return (rows, null);

        var last = rows[limit - 1];
        return (rows[..limit], new OperationsCursor(last.SortRank, last.SortAt, last.SourceOrder, last.Id, scope.AsOf));
    }

    private static OperationsSlice<T> Empty<T>() => new([], null);
}
