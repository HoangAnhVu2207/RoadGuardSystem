namespace RoadGuardSystem.BusinessObjects.Defects;

/// <summary>A decision about one reviewed point. Reassignment closes the old decision in place.</summary>
public sealed class PointDefectLink
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid RouteId { get; init; }
    public Guid PointId { get; init; }
    public Guid CaseId { get; init; }
    public Guid ReportId { get; init; }
    public Guid ResultId { get; init; }
    public Guid DefectId { get; init; }
    public Guid ActorId { get; init; }
    public string SourceVersion { get; init; } = null!;
    public string Action { get; init; } = null!;
    public string Reason { get; init; } = null!;
    public string EvidenceFileIdsJson { get; init; } = null!;
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EndedAt { get; set; }
    public byte[] RowVersion { get; private set; } = [];
}
