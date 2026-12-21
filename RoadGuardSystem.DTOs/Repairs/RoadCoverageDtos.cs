using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.DTOs.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RoadCoverageInputDto(Guid ScopeObligationId, string ExpectedScopeHash,
    Guid HandoverDocumentId, string HandoverVersion, string SourceKind, Guid SourceId, string SourceVersion,
    DateTimeOffset ApplicableFromUtc, DateTimeOffset ApplicableToUtc, string Provenance, string Reason,
    Guid? SupersedesId = null)
{
    public RoadCoverageInputFact ToFact() => new(ScopeObligationId, ExpectedScopeHash, HandoverDocumentId, HandoverVersion,
        SourceKind, SourceId, SourceVersion, ApplicableFromUtc, ApplicableToUtc, Provenance, Reason, SupersedesId);
}
public sealed record RoadCoverageServiceResult(int Status, string? Code = null, RoadCoverageReadFact? Value = null, RoadCoverageReadView? ReadView = null);
public sealed record HandoverDocumentsServiceResult(int Status, string? Code = null,
    RoadGuardSystem.BusinessObjects.Projects.HandoverDocumentsReadFact? Value = null);

// Read-only display projection; never used in coverage hashes, preconditions or persisted receipts.
public sealed record RoadCoverageReadView(Guid ProjectId, RoadCoverageScopeView[] Scopes,
    RoadCoverageSourceView[] Sources, RoadCoverageHistoryView[] History, string Version)
{
    public static RoadCoverageReadView From(RoadCoverageReadFact value, IReadOnlyDictionary<Guid, CoverageActorDisplay> actors,
        IReadOnlyDictionary<Guid, CoverageScopeDisplay> scopes, IReadOnlyDictionary<Guid, CoverageWarrantyDisplay> warranties)
        => new(value.ProjectId, value.Scopes.Select(row =>
        {
            var scope = scopes.GetValueOrDefault(row.ObligationId);
            return new RoadCoverageScopeView(row.ObligationId, row.RoadSectionId, row.LocationVersion, row.From, row.To,
                row.OffsetFrom, row.OffsetTo, row.ScopeHash, scope?.PackageId, scope?.PackageName, scope?.DefectId, scope?.DefectTypeCode);
        }).ToArray(),
        value.Sources.Select(row => new RoadCoverageSourceView(row.Kind, row.Id, row.FileId, row.Version, row.From, row.To, row.Provenance,
            row.Kind == "WARRANTY" ? warranties.GetValueOrDefault(row.Id) : null)).ToArray(),
        value.History.Select(row => RoadCoverageHistoryView.Project(row, actors.GetValueOrDefault(row.ActorId))).ToArray(), value.Version);
}
public sealed record CoverageActorDisplay(string? Display, string? Semantics, string? UnavailableReason);
public sealed record CoverageScopeDisplay(Guid PackageId, string? PackageName, Guid DefectId, string DefectTypeCode);
public sealed record CoverageWarrantyDisplay(Guid? RoadSectionId, Guid? HandoverDocumentId, DateOnly HandoverDate, string Scope, string Status);
public sealed record RoadCoverageScopeView(Guid ObligationId, Guid RoadSectionId, string LocationVersion, decimal From, decimal To,
    decimal OffsetFrom, decimal OffsetTo, string ScopeHash, Guid? PackageId, string? PackageName, Guid? DefectId, string? DefectTypeCode);
public sealed record RoadCoverageSourceView(string Kind, Guid Id, Guid FileId, string Version, DateOnly? From, DateOnly? To,
    string Provenance, CoverageWarrantyDisplay? Warranty);
public sealed record RoadCoverageHistoryView(Guid Id, Guid ProjectId, Guid ScopeObligationId, Guid RoadSectionId, string LocationVersion, decimal From, decimal To, decimal OffsetFrom, decimal OffsetTo, DateTimeOffset ApplicableFromUtc, DateTimeOffset ApplicableToUtc, Guid HandoverDocumentId, string HandoverVersion, string SourceKind, Guid SourceId, string SourceVersion, Guid HandoverFileId, Guid CoverageFileId, string SourceFactsJson, string Provenance, Guid ActorId, DateTimeOffset ConfirmedAtUtc, string Reason, Guid? SupersedesId, string? ActorDisplay, string? ActorDisplaySemantics, string? ActorUnavailableReason)
{
    public static RoadCoverageHistoryView Project(RoadCoverageMapping row, CoverageActorDisplay? actor)
        => new(row.Id, row.ProjectId, row.ScopeObligationId, row.RoadSectionId, row.LocationVersion, row.From, row.To, row.OffsetFrom, row.OffsetTo, row.ApplicableFromUtc, row.ApplicableToUtc, row.HandoverDocumentId, row.HandoverVersion, row.SourceKind, row.SourceId, row.SourceVersion, row.HandoverFileId, row.CoverageFileId, row.SourceFactsJson, row.Provenance, row.ActorId, row.ConfirmedAtUtc, row.Reason, row.SupersedesId, actor?.Display, actor?.Semantics, actor is null ? "ACCOUNT_UNAVAILABLE" : actor.UnavailableReason);
}
