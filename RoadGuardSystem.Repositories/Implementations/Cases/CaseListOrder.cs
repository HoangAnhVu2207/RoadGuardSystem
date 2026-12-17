using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

internal sealed class CaseListOrder
{
    public Guid Id { get; init; }
    public Guid CaseId { get; init; }
    public Guid ReportId { get; init; }
    public DateTimeOffset At { get; init; }

    // Apply the selected key and the stable UUID tie-breaker to the entire authorized query.
    public static async Task<CaseListOrder[]> PageAsync(RoadGuardDbContext db, IQueryable<CaseListOrder> rows,
        string? sort, string timeKey, Guid? afterId, DateTimeOffset? afterTime, int take, CancellationToken ct)
    {
        sort ??= timeKey + (timeKey == "queuedAt" ? "Asc" : "Desc");
        bool ascending = sort.EndsWith("Asc", StringComparison.Ordinal);
        if (!ascending && !sort.EndsWith("Desc", StringComparison.Ordinal))
            throw new CaseWorkflowException(400, "validation_error");
        var key = sort[..(ascending ? ^3 : ^4)];
        if (key == timeKey)
        {
            if (afterId is Guid id && afterTime is DateTimeOffset at)
                rows = ascending ? rows.Where(x => x.At > at || x.At == at && x.Id.CompareTo(id) > 0)
                    : rows.Where(x => x.At < at || x.At == at && x.Id.CompareTo(id) < 0);
            return await (ascending ? rows.OrderBy(x => x.At).ThenBy(x => x.Id)
                : rows.OrderByDescending(x => x.At).ThenByDescending(x => x.Id)).Take(take).ToArrayAsync(ct);
        }
        if (key == "reportCount" && timeKey != "receivedAt")
        {
            var links = db.Set<HuyCaseReportLink>().Where(l => l.EndedAt == null);
            var counts = rows.Select(x => new { Row = x, Count = links.Count(l => l.CaseId == x.CaseId) });
            if (afterId is Guid id)
            {
                var anchor = await counts.SingleOrDefaultAsync(x => x.Row.Id == id, ct)
                    ?? throw new CaseWorkflowException(400, "invalid_cursor");
                counts = counts.Where(x => (ascending ? x.Count > anchor.Count : x.Count < anchor.Count)
                    || x.Count == anchor.Count && x.Row.Id.CompareTo(id) > 0);
            }
            return await (ascending ? counts.OrderBy(x => x.Count) : counts.OrderByDescending(x => x.Count))
                .ThenBy(x => x.Row.Id).Take(take).Select(x => x.Row).ToArrayAsync(ct);
        }
        if (!(key == "caseCode" && timeKey != "receivedAt" || key == "reportCode" && timeKey != "createdAt"))
            throw new CaseWorkflowException(400, "validation_error");
        if (!await DisplayCodes.InstalledAsync(db, ct)) throw new CaseWorkflowException(503, "service_unavailable");
        var codes = DisplayCodes.Query(db, key == "caseCode" ? "CASE" : "REPORT");
        var coded = from row in rows
                    join code in codes on (key == "caseCode" ? row.CaseId : row.ReportId) equals code.ObjectId into matches
                    from code in matches.DefaultIfEmpty()
                    select new { Row = row, Code = code.Code ?? "" };
        if (afterId is Guid previous)
        {
            var anchor = await coded.SingleOrDefaultAsync(x => x.Row.Id == previous, ct)
                ?? throw new CaseWorkflowException(400, "invalid_cursor");
            coded = coded.Where(x => (ascending ? x.Code!.CompareTo(anchor.Code) > 0 : x.Code!.CompareTo(anchor.Code) < 0)
                || x.Code == anchor.Code && x.Row.Id.CompareTo(previous) > 0);
        }
        return await (ascending ? coded.OrderBy(x => x.Code) : coded.OrderByDescending(x => x.Code))
            .ThenBy(x => x.Row.Id).Take(take).Select(x => x.Row).ToArrayAsync(ct);
    }
}
