using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Repairs;

namespace RoadGuardSystem.Services.Implementations.Repairs;

public sealed class RoadCoverageService(IRoadCoverageRepository repository) : IRoadCoverageService
{
    public async Task<HandoverDocumentsServiceResult> ReadHandoverDocumentsAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty) return new(400, "validation_error");
        var result = await repository.ReadHandoverDocumentsAsync(actor, role, project, token);
        return new(result.Status, result.Code, result.Value);
    }
    public async Task<RoadCoverageServiceResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty) return new(400, "validation_error");
        var result = await repository.ReadAsync(actor, role, project, token);
        var actors = (result.Actors ?? []).ToDictionary(x => x.ActorId, x => new CoverageActorDisplay(x.Display, x.Semantics, x.UnavailableReason));
        var scopes = (result.ScopeDetails ?? []).ToDictionary(row => row.ObligationId,
            row => new CoverageScopeDisplay(row.PackageId, row.PackageName, row.DefectId, row.DefectTypeCode));
        var warranties = (result.WarrantyDetails ?? []).ToDictionary(row => row.Id,
            row => new CoverageWarrantyDisplay(row.RoadSectionId, row.HandoverDocumentId, row.HandoverDate,
                row.Scope.ToApiCode(), row.Status.ToString().ToUpperInvariant()));
        return new(result.Status, result.Code, result.Value,
            result.Value is null ? null : RoadCoverageReadView.From(result.Value, actors, scopes, warranties));
    }
    public async Task<RoadCoverageServiceResult> AttachHandoverAsync(Guid actor, UserRoleCode role, Guid project,
        HandoverAttachmentDto input, string? key, string? version, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(version)) return new(428, "precondition_required");
        if (actor == Guid.Empty || project == Guid.Empty || input is null || input.FileId == Guid.Empty ||
            input.HandoverDocumentId == Guid.Empty || (input.DocumentNo is null) != (input.HandoverDate is null) ||
            input.DocumentNo is not null && (string.IsNullOrWhiteSpace(input.DocumentNo) || input.DocumentNo.Trim().Length > 80 ||
                input.HandoverDate == default(DateOnly) || input.HandoverDocumentId is not null) ||
            key.Length > 150 || key.Any(c => c < 33 || c > 126) || version.Length != 66 || version[0] != '"' || version[^1] != '"' ||
            version[1..^1].Any(c => !char.IsAsciiHexDigit(c) || char.IsUpper(c))) return new(400, "validation_error");
        var result = await repository.AttachHandoverAsync(new(actor, role, project, input.FileId,
            input.HandoverDocumentId, input.DocumentNo?.Trim(), input.HandoverDate, key, version[1..^1]), token);
        return new(result.Status, result.Code, result.Value);
    }

    public async Task<RoadCoverageServiceResult> ConfirmAsync(Guid actor, UserRoleCode role, Guid project, RoadCoverageInputDto input,
        string? key, string? version, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || input is null) return new(400, "validation_error");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(version)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c < 33 || c > 126) || version.Length != 66 || version[0] != '"' || version[^1] != '"' ||
            version[1..^1].Any(c => !char.IsAsciiHexDigit(c) || char.IsUpper(c))) return new(400, "validation_error");
        var result = await repository.ConfirmAsync(new(actor, role, project, input.ToFact(), key, version[1..^1]), token);
        return new(result.Status, result.Code, result.Value);
    }
}
