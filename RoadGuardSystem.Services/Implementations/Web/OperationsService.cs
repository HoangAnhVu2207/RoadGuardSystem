using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Services.Web;

public sealed partial class OperationsService(IOperationsRepository repository, TimeProvider clock)
{
    public Task<OperationsPage<OperationsTask>> TasksAsync(Guid actor, UserRoleCode role, Guid project,
        OperationsTasksQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateIds(query.RouteId, query.CrewId);
        ValidateRange(query.From, query.To);
        query.Kind = Code(query.Kind, "SURVEY", "MEASURE", "FIELD", "NORMAL");
        query.State = Code(query.State, "DRAFT", "OFFERED", "AWAITING_REPLACEMENT", "ACCEPTED", "COMPLETED", "SUBMITTED");
        query.Priority = Code(query.Priority, "OVERDUE", "DUE", "OTHER");
        return PageAsync(actor, role, [project], query, codec, repository.TasksAsync, token);
    }

    public Task<OperationsPage<OperationsDefect>> DefectsAsync(Guid actor, UserRoleCode role, Guid project,
        OperationsDefectsQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateIds(query.RouteId, query.RoadSectionId, query.SegmentId);
        ValidateRange(query.From, query.To);
        query.Severity = Code(query.Severity, "CRITICAL", "HIGH", "MEDIUM", "LOW", "UNKNOWN");
        query.Status = Code(query.Status, "VERIFIED", "RESOLVED", "CLOSED");
        query.TypeCode = Normalize(query.TypeCode, 80)?.ToUpperInvariant();
        return PageAsync(actor, role, [project], query, codec, repository.DefectsAsync, token);
    }

    public Task<OperationsPage<OperationsRoute>> RoutesAsync(Guid actor, UserRoleCode role, Guid project,
        OperationsRoutesQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateIds(query.HoldingTaskId);
        return PageAsync(actor, role, [project], query, codec, repository.RoutesAsync, token);
    }

    public Task<OperationsPage<OperationsPackage>> PackagesAsync(Guid actor, UserRoleCode role, Guid project,
        OperationsPackagesQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateIds(query.RouteId, query.CaseId, query.DefectId);
        query.Queue = Code(query.Queue, "PENDINGAPPROVAL", "NEWPLANS", "RESUBMITTEDPLANS", "PENDINGACCEPTANCE");
        query.Kind = Code(query.Kind, "NORMAL", "FAST_TRACK_ONLY");
        query.State = Code(query.State, "SUBMITTED", "RETURNED", "APPROVED", "DISPATCHED", "CLOSED", "WITHDRAWN");
        if ((query.FromM is double from && (!double.IsFinite(from) || from < 0)) ||
            (query.ToM is double to && (!double.IsFinite(to) || to <= 0)) ||
            query.FromM >= query.ToM || ((query.FromM.HasValue || query.ToM.HasValue) && query.RouteId is null))
            Invalid();
        return PageAsync(actor, role, [project], query, codec, repository.PackagesAsync, token);
    }

    public Task<OperationsPage<OperationsResult>> ResultsAsync(Guid actor, UserRoleCode role, Guid project,
        OperationsResultsQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateIds(query.TaskId, query.DefectId, query.CrewId, query.RouteId);
        ValidateRange(query.From, query.To);
        query.Kind = Code(query.Kind, "OBSERVATION", "VERIFICATION", "FAST_TRACK");
        return PageAsync(actor, role, [project], query, codec, repository.ResultsAsync, token);
    }

    public Task<OperationsPage<OperationsScheduleItem>> ScheduleAsync(Guid actor, UserRoleCode role, Guid? project,
        OperationsScheduleQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        ValidateRange(query.From, query.To);
        if (query.From is null || query.To is null || (project.HasValue && query.ProjectIds.Length != 0))
            Invalid();
        return PageAsync(actor, role, project is Guid id ? [id] : query.ProjectIds, query, codec, repository.ScheduleAsync, token);
    }

    public Task<OperationsPage<OperationsPriorityItem>> PrioritiesAsync(Guid actor, UserRoleCode role, Guid? project,
        OperationsPrioritiesQuery query, OperationsCursorCodec codec, CancellationToken token)
    {
        if (project.HasValue && query.ProjectIds.Length != 0)
            Invalid();
        return PageAsync(actor, role, project is Guid id ? [id] : query.ProjectIds, query, codec, repository.PrioritiesAsync, token);
    }

    public Task<OperationsSummary> SummaryAsync(Guid actor, UserRoleCode role, Guid[] projects,
        DateTimeOffset? from, DateTimeOffset? to, CancellationToken token)
    {
        ValidateRange(from, to);
        return repository.ReadScopedAsync(actor, role, ProjectIds(projects), clock.GetUtcNow(),
            scope => repository.SummaryAsync(scope, from, to, token), token);
    }

    private Task<OperationsPage<TItem>> PageAsync<TQuery, TItem>(Guid actor, UserRoleCode role,
        Guid[] projects, TQuery query, OperationsCursorCodec codec,
        Func<OperationsScope, TQuery, OperationsCursor?, CancellationToken, Task<OperationsSlice<TItem>>> read,
        CancellationToken token) where TQuery : OperationsPageQuery
    {
        if (query.Limit is < 1 or > 100 || query.Cursor?.Length > 2048)
            Invalid();
        if (query is OperationsSearchQuery search)
        {
            search.Search = Normalize(search.Search, 255);
            search.Sort = search switch
            {
                OperationsTasksQuery => Code(search.Sort, "CODEASC", "CODEDESC", "DUEATASC", "DUEATDESC"),
                OperationsResultsQuery => Code(search.Sort, "CODEASC", "CODEDESC", "RECEIVEDATASC", "RECEIVEDATDESC", "ACCEPTEDATASC", "ACCEPTEDATDESC"),
                OperationsPackagesQuery => Code(search.Sort, "CODEASC", "CODEDESC", "SUBMITTEDATASC", "SUBMITTEDATDESC"),
                OperationsRoutesQuery => Code(search.Sort, "NAMEASC", "NAMEDESC"),
                OperationsDefectsQuery => Code(search.Sort, "CODEASC", "CODEDESC", "SEVERITYASC", "SEVERITYDESC", "FROMMASC", "FROMMDESC"),
                _ => null
            };
            if (query is OperationsDefectsQuery { RouteId: null, Sort: "FROMMASC" or "FROMMDESC" })
                Invalid();
        }

        var cursor = query.Cursor;
        query.Cursor = null;
        var requested = ProjectIds(projects);
        if (query is OperationsScheduleQuery schedule)
            schedule.ProjectIds = requested;
        if (query is OperationsPrioritiesQuery priorities)
            priorities.ProjectIds = requested;

        var constraints = JsonSerializer.Serialize(new { requested, query });
        return repository.ReadScopedAsync(actor, role, requested, clock.GetUtcNow(), async scope =>
        {
            var binding = JsonSerializer.Serialize(new { scope.ActorId, scope.Role, scope.ProjectIds, constraints });
            var position = cursor is null ? null : codec.Read(binding, cursor);
            var pageScope = position is null ? scope : scope with { AsOf = position.AsOf };
            var page = await read(pageScope, query, position, token);
            return new OperationsPage<TItem>(page.Items, page.Next is null ? null : codec.Write(binding, page.Next), pageScope.AsOf)
            { DayCounts = page.DayCounts };
        }, token);
    }

    private static Guid[] ProjectIds(Guid[] ids)
    {
        if (ids.Length > 100 || ids.Contains(Guid.Empty))
            Invalid();
        return ids.Distinct().Order().ToArray();
    }

    private static void ValidateIds(params Guid?[] ids)
    {
        if (ids.Contains(Guid.Empty))
            Invalid();
    }

    private static void ValidateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from >= to)
            Invalid();
    }

    private static string? Code(string? input, params string[] allowed)
    {
        var code = Normalize(input, 80)?.ToUpperInvariant();
        if (code is not null && !allowed.Contains(code))
            Invalid();
        return code;
    }

    private static string? Normalize(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;
        var value = input.Trim();
        if (value.Length > maxLength || value.Any(char.IsControl))
            Invalid();
        return value;
    }

    private static void Invalid() => throw new OperationsReadException(400, "validation_error");
}

public sealed record OperationsCursorCodec(Func<string, string, OperationsCursor> Read, Func<string, OperationsCursor, string> Write);
