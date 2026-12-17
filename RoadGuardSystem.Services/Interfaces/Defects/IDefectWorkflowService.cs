using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.DTOs.Files;

namespace RoadGuardSystem.Services.Defects;

public interface IDefectWorkflowService
{
    Task<RouteRead<RouteDefectPageDto>> WorklistAsync(Guid actor, UserRoleCode role, Guid project, Guid route, int limit,
        string? cursor, CancellationToken token);
    Task<RouteRead<RouteDensityDto>> DensityAsync(Guid actor, UserRoleCode role, Guid project, Guid route,
        DateOnly from, DateOnly until, CancellationToken token);
    Task<RouteRead<PointDecisionResultDto>> DecideSourcesAsync(Guid actor, UserRoleCode role, Guid project, Guid route,
        PointSourceDecisionDto request, string key, string etag, Guid? correlation, CancellationToken token);
    Task<ProjectEvidenceRead> EvidenceAsync(Guid actor, UserRoleCode role, Guid project, Guid source, Guid file,
        ProjectPreviewGrant? grant, CancellationToken token, bool metadataOnly = false);
    Task<DefectTypeOptionDto[]> ListActiveTypesAsync(CancellationToken token);
    Task<DefectWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project,
        Guid defect, CancellationToken token);
    Task<DefectWorkflowResult> ListAsync(Guid actor, UserRoleCode role, Guid project,
        string? status, string? type, Guid? segment, int pageSize, string? cursor,
        CancellationToken token);
    Task<DefectWorkflowResult> AssessAsync(Guid actor, UserRoleCode role, Guid project, Guid defect,
        DefectAssessmentRequestDto request, string key, string? ifMatch, Guid? correlation,
        CancellationToken token);
    Task<DefectWorkflowResult> VerifyAsync(Guid actor, UserRoleCode role, Guid project, Guid defect,
        DefectVerificationRequestDto request, string key, string? ifMatch, Guid? correlation,
        CancellationToken token);
}

public sealed record RouteRead<T>(int Status, string? Code = null, T? Value = default);
public sealed record ProjectPreviewGrant(string Version, DateTimeOffset ExpiresAt);
public sealed record ProjectEvidenceRead(int Status, string? Code = null, string? Version = null,
    string? MediaType = null, Stream? Stream = null, FileMetadataResponseDto? Metadata = null);
