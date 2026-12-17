using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

public sealed partial record OperationsResult
{
    public string? TaskCode { get; init; }
    public string? DefectCode { get; init; }
    public string? Severity { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }
    public string? ResultCode { get; init; }
    public Guid? RevisionId { get; init; }
    public ProjectFastTrackMeasurements? Measurements { get; init; }
    public CrewTaskEvidence[] Before { get; init; } = [];
    public CrewTaskEvidence[] After { get; init; } = [];
}
