namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

public class OperationsPageQuery
{
    public int Limit { get; set; } = 25;
    public string? Cursor { get; set; }
}

public class OperationsSearchQuery : OperationsPageQuery
{
    public string? Search { get; set; }
}

public sealed class OperationsTasksQuery : OperationsSearchQuery
{
    public Guid? RouteId { get; set; }
    public Guid? CrewId { get; set; }
    public string? Kind { get; set; }
    public string? State { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
    public string? Priority { get; set; }
}

public sealed class OperationsDefectsQuery : OperationsSearchQuery
{
    public Guid? RouteId { get; set; }
    public Guid? RoadSectionId { get; set; }
    public Guid? SegmentId { get; set; }
    public string? TypeCode { get; set; }
    public string? Severity { get; set; }
    public string? Status { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
}

public sealed class OperationsRoutesQuery : OperationsSearchQuery
{
    public Guid? HoldingTaskId { get; set; }
    public bool? Locked { get; set; }
}

public sealed class OperationsPackagesQuery : OperationsSearchQuery
{
    public Guid? RouteId { get; set; }
    public Guid? CaseId { get; set; }
    public Guid? DefectId { get; set; }
    public string? Kind { get; set; }
    public string? State { get; set; }
    public double? FromM { get; set; }
    public double? ToM { get; set; }
}

public sealed class OperationsResultsQuery : OperationsSearchQuery
{
    public Guid? TaskId { get; set; }
    public Guid? DefectId { get; set; }
    public Guid? CrewId { get; set; }
    public Guid? RouteId { get; set; }
    public string? Kind { get; set; }
    public bool? CanReview { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
}

public sealed class OperationsScheduleQuery : OperationsPageQuery
{
    public Guid[] ProjectIds { get; set; } = [];
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
}

public sealed class OperationsPrioritiesQuery : OperationsPageQuery
{
    public Guid[] ProjectIds { get; set; } = [];
}

public sealed record OperationsCursor(int Rank, DateTimeOffset SortAt, int SourceOrder, Guid Id, DateTimeOffset AsOf);
public sealed record OperationsPage<T>(T[] Items, string? NextCursor, DateTimeOffset AsOf);

public sealed record OperationsTask(Guid TaskId, Guid ProjectId, Guid RouteId, Guid? CrewId, string? CrewName,
    string Kind, string State, DateTimeOffset DueAt, int Round, Guid? PackageId, string Priority);

public sealed record OperationsDefect(Guid DefectId, Guid ProjectId, Guid? RoadSectionId, Guid? RoadSectionVersionId,
    Guid[] RouteIds, Guid[] SegmentIds, string TypeCode, string? TypeName, string Severity, string Status, DateTimeOffset? ReportedAt,
    double[]? Coordinates);

public sealed record OperationsRouteSection(int Ordinal, Guid RoadSectionId, Guid RoadSectionVersionId,
    string Code, string? Name, double FromM, double ToM);
public sealed record OperationsRouteHold(Guid TaskId, Guid HoldingRouteId, Guid[] SharedRoadSectionIds);
public sealed record OperationsRoute(Guid RouteId, Guid ProjectId, string GeometryVersion, DateTimeOffset WarrantyEndsAt,
    bool Locked, Guid? HeldByTaskId, OperationsRouteSection[] Sections, OperationsRouteHold[] Holds);

public sealed record OperationsPackageSection(Guid RoadSectionId, Guid RoadSectionVersionId, double FromM, double ToM);
public sealed record OperationsPackage(Guid PackageId, Guid ProjectId, Guid RouteId, Guid PlanRevisionId, int Revision,
    DateTimeOffset SubmittedAt, Guid? TaskId, int? Round, string Kind, string State, string? WaitingFor,
    Guid[] DefectIds, Guid[] CaseIds, OperationsPackageSection[] Sections);

public sealed record OperationsResult(Guid ResultId, Guid ProjectId, Guid TaskId, Guid RouteId, Guid? DefectId, Guid? CrewId,
    string? CrewName, string? Code, string Kind, string State, int Round, DateTimeOffset ReceivedAt, bool CanReview);

public sealed record OperationsScheduleItem(Guid Id, Guid ProjectId, Guid TargetId, string SourceKind,
    string Kind, string? State, Guid? RouteId, DateTimeOffset DueAt);
public sealed record OperationsPriorityItem(Guid Id, Guid ProjectId, Guid TargetId, string SourceKind,
    string Kind, string State, Guid? RouteId, DateTimeOffset? DueAt, bool Overdue);
public sealed record OperationsProjectTotals(Guid ProjectId, string ProjectCode, string Name, long Routes,
    long OpenCrewTasks, long OpenDefects, long OpenPackages);
public sealed record OperationsTotals(long Projects, long Routes, long OpenCrewTasks, long OpenDefects, long OpenPackages);
public sealed record OperationsSummary(DateTimeOffset AsOf, OperationsTotals Totals, OperationsProjectTotals[] Projects);
