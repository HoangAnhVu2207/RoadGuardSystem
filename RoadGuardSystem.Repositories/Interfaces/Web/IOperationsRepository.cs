using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

namespace RoadGuardSystem.Repositories.Web;

public sealed record OperationsScope(Guid ActorId, UserRoleCode Role, Guid[] ProjectIds, DateTimeOffset AsOf);
public sealed record OperationsSlice<T>(T[] Items, OperationsCursor? Next, OperationsDayCount[]? DayCounts = null);
public sealed class OperationsReadException(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public partial interface IOperationsRepository
{
    Task<T> ReadScopedAsync<T>(Guid actor, UserRoleCode role, Guid[] requested, DateTimeOffset asOf,
        Func<OperationsScope, Task<T>> read, CancellationToken token);
    Task<OperationsSlice<OperationsTask>> TasksAsync(OperationsScope scope, OperationsTasksQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsDefect>> DefectsAsync(OperationsScope scope, OperationsDefectsQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsRoute>> RoutesAsync(OperationsScope scope, OperationsRoutesQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsPackage>> PackagesAsync(OperationsScope scope, OperationsPackagesQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsResult>> ResultsAsync(OperationsScope scope, OperationsResultsQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsScheduleItem>> ScheduleAsync(OperationsScope scope, OperationsScheduleQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSlice<OperationsPriorityItem>> PrioritiesAsync(OperationsScope scope, OperationsPrioritiesQuery query, OperationsCursor? after, CancellationToken token);
    Task<OperationsSummary> SummaryAsync(OperationsScope scope, DateTimeOffset? from, DateTimeOffset? until, CancellationToken token);
}
