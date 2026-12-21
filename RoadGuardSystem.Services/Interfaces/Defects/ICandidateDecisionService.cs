using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;

namespace RoadGuardSystem.Services.Defects;

public sealed record CandidateDecisionResult(int Status, string? Code = null, CandidateDecisionResponseDto? Decision = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);
public sealed record SourceReadResult<T>(int Status, string? Code = null, T? Value = null) where T : class;
public interface ICandidateDecisionService
{
    Task<SourceReadResult<SourceDecisionView>> CurrentBySourceAsync(Guid actor, UserRoleCode role, Guid project, string? kind, Guid source, CancellationToken ct);
    Task<SourceReadResult<DefectSourcePage>> SourcesAsync(Guid actor, UserRoleCode role, Guid project, Guid defect, int limit, string? cursor, CancellationToken ct);
    Task<CandidateDecisionResult> DecideAsync(Guid actor, UserRoleCode role, Guid projectId, CandidateDecisionRequestDto request, string key, Guid? correlation, CancellationToken ct);
    Task<CandidateDecisionResult> ReadAsync(Guid actor, UserRoleCode role, Guid projectId, Guid decisionId, CancellationToken ct);
}
