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
                var today = VietnamBusinessDate.From(clock.GetUtcNow());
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

    private sealed class SortRow<T> where T : RankedRow
    {
        public required T Row { get; init; }
        public string? Text { get; init; }
        public double? Number { get; init; }
        public DateTimeOffset? Date { get; init; }
    }

    private async Task<(T[] Rows, OperationsCursor? Next)> SearchPageAsync<T>(IQueryable<T> rows,
        OperationsScope scope, OperationsSearchQuery query, OperationsCursor? after, string kind,
        IQueryable<SortRow<T>> sorted, CancellationToken token) where T : RankedRow
    {
        if (query.Sort is null)
            return await PageAsync(rows, scope, query.Limit, after, token);
        var desc = query.Sort.EndsWith("DESC", StringComparison.Ordinal);
        var codeSort = query.Sort.StartsWith("CODE", StringComparison.Ordinal);
        if (codeSort)
        {
            await RequireTablesAsync(token, "DisplayCodes");
            sorted = from row in rows
                     join display in DisplayCodes.Query(db, kind).Where(c => c.ProjectId == scope.ProjectIds[0])
                        on row.Id equals display.ObjectId into codes
                     from display in codes.DefaultIfEmpty()
                     select new SortRow<T> { Row = row, Text = display.Code };
        }

        // Seek by the exact projected value, with missing values last and UUID ascending on ties.
        IOrderedQueryable<SortRow<T>> ordered;
        if (codeSort || kind == "ROUTE")
        {
            if (after is not null)
                sorted = sorted.Where(s => s.Text == after.Text && s.Row.Id.CompareTo(after.Id) > 0 ||
                    after.Text != null && (s.Text == null ||
                        (desc ? s.Text!.CompareTo(after.Text) < 0 : s.Text!.CompareTo(after.Text) > 0)));
            ordered = sorted.OrderBy(s => s.Text == null);
            ordered = desc ? ordered.ThenByDescending(s => s.Text) : ordered.ThenBy(s => s.Text);
        }
        else if (kind == "DEFECT")
        {
            if (after is not null)
                sorted = sorted.Where(s => s.Number == after.Number && s.Row.Id.CompareTo(after.Id) > 0 ||
                    after.Number != null && (s.Number == null || (desc ? s.Number < after.Number : s.Number > after.Number)));
            ordered = sorted.OrderBy(s => s.Number == null);
            ordered = desc ? ordered.ThenByDescending(s => s.Number) : ordered.ThenBy(s => s.Number);
        }
        else
        {
            if (after is not null)
                sorted = sorted.Where(s => s.Date == after.Date && s.Row.Id.CompareTo(after.Id) > 0 ||
                    after.Date != null && (s.Date == null || (desc ? s.Date < after.Date : s.Date > after.Date)));
            ordered = sorted.OrderBy(s => s.Date == null);
            ordered = desc ? ordered.ThenByDescending(s => s.Date) : ordered.ThenBy(s => s.Date);
        }
        var page = await ordered.ThenBy(s => s.Row.Id).Take(query.Limit + 1).ToArrayAsync(token);
        var items = page.Take(query.Limit).Select(s => s.Row).ToArray();
        if (page.Length <= query.Limit) return (items, null);
        var last = page[query.Limit - 1];
        return (items, new OperationsCursor(0, default, 0, last.Row.Id, scope.AsOf, last.Text, last.Number, last.Date));
    }

    private static OperationsSlice<T> Empty<T>() => new([], null);
}
