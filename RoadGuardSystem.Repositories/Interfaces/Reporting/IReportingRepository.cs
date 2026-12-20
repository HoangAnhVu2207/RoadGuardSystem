using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reporting;

namespace RoadGuardSystem.Repositories.Reporting;

public sealed record ReportingTaskFact(Guid Id, string Status, Guid? ParentTaskId, string Version, bool Legacy);
public sealed record ReportingSegmentFact(Guid RouteVersionId, Guid SegmentSetId, Guid SegmentId);
public sealed record ReportingPublishedSetFact(Guid RouteVersionId, Guid SegmentSetId);
public sealed record ReportingBaselineFact(Guid Id, Guid RouteVersionId, Guid SegmentSetId, Guid SegmentId, string Band, Guid DatasetId, Guid AssessmentId);
public sealed record ReportingReportFact(Guid Id, string Version, Guid CaseId, string CaseVersion);
public sealed record ReportingCaseFact(Guid Id, string Version, string Status);
// Materialized current SQL intake facts, not a Huy lifecycle/defect reader.
public sealed record ReportingIntakeFacts(ReportingReportFact[] Reports, ReportingCaseFact[] Cases);
public sealed record ReportingFacts(ReportingTaskFact[] Tasks, ReportingSegmentFact[] Segments, ReportingBaselineFact[] Baselines,
    ReportingFileFact[] Files, ReportingItemFact[] Validations, ReportingTimelineItemFact[] Timeline, ReportingSourceRefFact[] Sources,
    string[] Warnings, ReportingPublishedSetFact[] PublishedSets, string Isolation = "SERIALIZABLE", ReportingIntakeFacts? Intake = null);
public sealed record ReportingReadResult(string Code, ReportingFacts? Facts = null);

public interface IReportingRepository
{
    Task<ReportingTimelineItemFact[]> OperationalTimelineAsync(Guid project, ReportingFiltersFact filters, CancellationToken token);
    Task<ReportingTimelineItemFact[]> OperationalTimelineAsync(Guid project, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode role,
        ReportingFiltersFact filters, CancellationToken token) => OperationalTimelineAsync(project, filters, token);
    // Reuses an existing SERIALIZABLE/SNAPSHOT admission transaction on this scoped DbContext.
    // Otherwise owns a SERIALIZABLE read transaction, including authorization performed by the callback.
    Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token);
    Task<CaseDefectSnapshotV1Fact?> CaptureCaseDefectAsync(Guid actorId, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode role, Guid projectId, ReportingFiltersFact filters, CancellationToken cancellationToken);
    Task<ReportingReadResult> CaptureAsync(Guid project, ReportingFiltersFact filters, CancellationToken token);
    Task<bool> AggregateBelongsAsync(Guid project, string type, Guid id, CancellationToken token);
    Task<ReportingTimelineItemFact[]> TimelineAsync(string type, Guid id, ReportingFiltersFact filters,
        DateTimeOffset? afterTime, Guid? afterId, int take, CancellationToken token);
}
