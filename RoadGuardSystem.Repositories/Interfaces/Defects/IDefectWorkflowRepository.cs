using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;

namespace RoadGuardSystem.Repositories.Defects;

public interface IDefectWorkflowRepository
{
    Task<RouteInventory> InventoryAsync(Guid project, Guid route, Func<CancellationToken, Task> guard, CancellationToken token);
    Task<PointDecisionReceipt> DecideSourcesAsync(PointSourceCommand command, CancellationToken token);
    Task<ProjectEvidenceFile> ProjectEvidenceAsync(UserRoleCode role, Guid project, Guid source, Guid file, Func<CancellationToken, Task> guard,
        Func<Guid, Guid, string, CancellationToken, Task<bool>> checkAi, CancellationToken token);
    Task<DefectTypeOptionFact[]> ListActiveTypesAsync(CancellationToken token);
    Task<DefectViewFact> ApplyFieldVerificationAsync(Guid actor, Guid project, Guid defect, string expectedVersion,
        DefectVerificationAction action, RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections.FieldVerificationSourceFactsFact source,
        IReadOnlyCollection<Guid> evidenceIds, string reason, Guid? correlation, CancellationToken token)
        => throw new NotSupportedException("FIELD persistence is not available in this adapter.");
    Task<DefectViewFact?> ReadAsync(Guid project, Guid defect,
        Func<CancellationToken, Task> guard, CancellationToken token);
    Task<DefectPageFact> ListAsync(Guid project, DefectStatus? status, string? type,
        Guid? segment, int pageSize, Guid? afterId,
        Func<CancellationToken, Task> guard, CancellationToken token);
    Task<IReadOnlyList<Guid>> LinkedReportsAsync(Guid project, Guid defect, CancellationToken token);
    Task LockTargetAsync(Guid project, Guid defect, CancellationToken token);
    Task<DefectViewFact> ApplyAssessmentAsync(Guid actor, Guid project, Guid defect,
        string expectedVersion, string type, string? cause, DefectSeverity severity,
        IReadOnlyCollection<Guid> evidenceIds, string reason, Guid? correlation, CancellationToken token);
    Task<DefectViewFact> ApplyVerificationAsync(Guid actor, Guid project, Guid defect,
        string expectedVersion, DefectVerificationAction action, IReadOnlyCollection<Guid> evidenceIds,
        IReadOnlyCollection<Guid> verifiedRelatedEvidenceIds, string reason, Guid? correlation,
        CancellationToken token);
}

public sealed record RouteInventory(string Version, RouteDefectRow[] Rows, string GeometryVersion);
public sealed record RouteDefectRow(Guid Id, string Code, DefectSeverity Severity, DefectStatus Status,
    DateTimeOffset? ConfirmedAt, RouteDefectLocation? Point, Guid[] SourceIds, SourceFilePair[] Evidence, string Version,
    Guid? AcceptedPackageId = null, Guid? PreviousDefectId = null, Guid? PriorPackageId = null, Guid? PriorAttemptId = null,
    string? MeasurementBlockReason = null);
public sealed record RouteDefectLocation(decimal Latitude, decimal Longitude, decimal? AccuracyMeters);
public sealed record SourceFilePair(Guid SourceId, Guid FileId);
public sealed record PointSourceCommand(Guid Actor, Guid Project, Guid Route, string Expected, string Action,
    Guid[] SourceIds, Guid? Target, string Reason, Guid[] Evidence, string? Type, DefectSeverity Severity, Guid? Correlation);
public sealed record PointDecisionReceipt(Guid DefectId, Guid[] AffectedReportIds, string Version);
public sealed record ProjectEvidenceFile(string ObjectKey, string MediaType, string Version, string Checksum, long SizeBytes);
