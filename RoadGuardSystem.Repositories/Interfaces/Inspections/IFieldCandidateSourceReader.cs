namespace RoadGuardSystem.Repositories.Inspections;

public sealed record FieldCandidateSourceFacts(Guid ObservationId, string Version, Guid RouteVersionId,
    Guid SegmentSetId, string GeometryVersion, Guid? SegmentId, string DefectTypeCode, DateTimeOffset ObservedAt, Guid? CurrentDefectId,
    string LocationStatus, Guid[] EvidenceFileIds);
public sealed record FieldCandidateSourceRead(int Status, string? Code = null, FieldCandidateSourceFacts? Facts = null);

public interface IFieldCandidateSourceReader
{
    // Uses the caller's consistent matching transaction and actual current PM/project authority.
    Task<FieldCandidateSourceRead> ReadForMatchingInTransactionAsync(Guid actor, Guid project, Guid observation, CancellationToken token);
}
