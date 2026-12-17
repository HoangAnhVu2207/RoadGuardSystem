using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;

namespace RoadGuardSystem.Repositories.Defects;

public sealed record CandidateTargetMatchFact(Guid DefectId, Guid ProjectId, Guid? RouteVersionId,
    Guid? SegmentId, string Version, IReadOnlyList<Guid> LinkedReportIds);

// A measured ground point and its frame identity come from the mission producer, never drone GPS.
public sealed record AiMissionFrame(Guid ProjectId, Guid MissionId, Guid CandidateId, Guid SourceId,
    Guid RouteVersionId, Guid FrameFileId, Guid EvidenceId, string FrameFileVersion, decimal? Latitude, decimal? Longitude,
    decimal? AccuracyMeters, byte[] RowVersion);
public sealed record AiMissionClipPin(Guid ClipId, Guid LegId, int Generation, bool IsCurrent, string? MissionGeometryVersion);
public sealed record AcceptedAiFrame(Guid DefectId, Guid CandidateId, Guid SourceId, Guid FrameFileId,
    string FrameFileVersion, decimal? Latitude, decimal? Longitude, decimal? AccuracyMeters, byte[] RowVersion, bool IsOrigin);
public sealed record AiLinkTarget(string Version, RoadGuardSystem.aBusinessObjects.Commons.DefectSeverity Severity);

public interface ICandidateDecisionRepository
{
    Task<T?> ReadSnapshotConsistentlyAsync<T>(Func<CancellationToken, Task<T?>> read, CancellationToken ct) where T : class;
    Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct);
    Task<IReadOnlyList<CandidateTargetMatchFact>> MatchTargetsAsync(Guid projectId, CancellationToken ct);
    Task<SourceDecisionView?> CurrentBySourceAsync(Guid project, CandidateSourceKind kind, Guid source, CancellationToken ct);
    Task<DefectSourcePage?> SourcesAsync(Guid project, Guid id, int limit, int afterKind, Guid afterId, CancellationToken ct);
    Task LockSourceAsync(Guid reportId, Guid expectedCase, CancellationToken ct);
    Task LockAiSourceAsync(Guid detectionId, CancellationToken ct);
    Task<AiMissionFrame[]> PendingFramesAsync(Guid project, Guid mission, Guid? after, int limit, CancellationToken ct);
    Task<AiMissionFrame[]> SearchMissionFramesAsync(Guid project, Guid? mission, string? search, Guid? after, int limit, CancellationToken ct);
    Task<AiMissionClipPin?> ReadMissionClipAsync(Guid project, Guid mission, Guid sourceVideoFileId, Guid sectionVersionId, CancellationToken ct);
    Task<AiMissionFrame> LockMissionFrameAsync(Guid project, Guid candidate, CancellationToken ct);
    Task<AiLinkTarget> LockAiTargetAsync(Guid project, Guid route, Guid target, CancellationToken ct);
    Task ConfirmAiDefectAsync(Guid actor, Guid defectId, AiMissionFrame frame, string reason, Guid? correlation, CancellationToken ct);
    Task<CandidateDecisionResponseFact> SaveRejectAsync(Guid actor, CandidateSourceFacts facts, CandidateCorrection? correction,
        string reason, Guid? correlation, CancellationToken ct);
    Task<CandidateDecisionResponseFact> SaveAcceptedAsync(Guid actor, CandidateSourceFacts facts,
        CandidateDecisionKind kind, CandidateClassification? classification, Guid? targetDefectId,
        string? targetVersion, CandidateCorrection? correction, string reason, Guid? correlation, CancellationToken ct);
    Task<CandidateDecisionResponseFact?> ReadAsync(Guid projectId, Guid decisionId, Func<CancellationToken, Task> guard, CancellationToken ct);
}
