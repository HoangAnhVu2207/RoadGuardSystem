using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Repairs;

public sealed record RoadCoverageCommand(Guid ActorId, UserRoleCode Role, Guid ProjectId,
    RoadCoverageInputFact Input, string Key, string ExpectedVersion);
public sealed record HandoverAttachmentCommand(Guid ActorId, UserRoleCode Role, Guid ProjectId, Guid FileId,
    Guid? HandoverDocumentId, string? DocumentNo, DateOnly? HandoverDate, string Key, string ExpectedVersion);
public sealed record RoadCoverageResult(int Status, string? Code = null, RoadCoverageReadFact? Value = null, RoadCoverageActorFact[]? Actors = null,
    RoadCoverageScopeDetails[]? ScopeDetails = null, RoadCoverageWarrantyDetails[]? WarrantyDetails = null);
public sealed record HandoverDocumentsResult(int Status, string? Code = null,
    RoadGuardSystem.BusinessObjects.Projects.HandoverDocumentsReadFact? Value = null);
public interface IRoadCoverageRepository
{
    Task<RoadCoverageResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token);
    Task<HandoverDocumentsResult> ReadHandoverDocumentsAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token);
    Task<RoadCoverageResult> AttachHandoverAsync(HandoverAttachmentCommand command, CancellationToken token);
    Task<RoadCoverageResult> ConfirmAsync(RoadCoverageCommand command, CancellationToken token);
}

public sealed record RoadCoverageActorFact(Guid ActorId, string? Display, string? Semantics, string? UnavailableReason);
public sealed record RoadCoverageScopeDetails(Guid ObligationId, Guid PackageId, string? PackageName, Guid DefectId, string DefectTypeCode);
public sealed record RoadCoverageWarrantyDetails(Guid Id, Guid? RoadSectionId, Guid? HandoverDocumentId, DateOnly HandoverDate,
    WarrantyScope Scope, WarrantyStatus Status);
