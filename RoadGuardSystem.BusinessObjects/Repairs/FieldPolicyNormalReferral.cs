namespace RoadGuardSystem.BusinessObjects.Repairs;

public sealed class FieldPolicyNormalReferral
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid PointId { get; private set; }
    public Guid AssessmentId { get; private set; }
    public Guid OriginId { get; private set; }
    public Guid SubmittedBy { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }
    public string SubjectVersion { get; private set; } = "";
    public string ContentHash { get; private set; } = "";
    public string State { get; private set; } = "PENDING_REVIEW";
    public Guid? DefectId { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? ReviewReason { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    private FieldPolicyNormalReferral() { }
    public static FieldPolicyNormalReferral Submit(Guid id, Guid project, Guid point, Guid assessment,
        Guid origin, Guid actor, Guid? defect, string subjectVersion, string hash, DateTimeOffset at)
    {
        foreach (var value in new[] { id, project, point, assessment, origin, actor }) RepairGuards.Id(value);
        if (defect == Guid.Empty || hash.Length != 64 || hash.Any(x => !Uri.IsHexDigit(x)))
            throw new ArgumentException("Actual measurement content hash required.");
        return new()
        {
            Id = id,
            ProjectId = project,
            PointId = point,
            AssessmentId = assessment,
            OriginId = origin,
            SubmittedBy = actor,
            DefectId = defect,
            SubjectVersion = RepairGuards.Text(subjectVersion),
            ContentHash = hash,
            SubmittedAt = RepairGuards.Time(at)
        };
    }
    public void Review(Guid actor, Guid? acceptedDefect, string decision, string reason, DateTimeOffset at)
    {
        RepairGuards.Id(actor);
        if (State != "PENDING_REVIEW" || at < SubmittedAt ||
            decision is not ("CONFIRM" or "REQUEST_SUPPLEMENT" or "REJECT") ||
            decision == "CONFIRM" && (acceptedDefect is null || acceptedDefect == Guid.Empty))
            throw new InvalidOperationException("A current measurement and real accepted source are required.");
        if (decision == "CONFIRM") DefectId = acceptedDefect;
        State = decision switch { "CONFIRM" => "ACCEPTED", "REQUEST_SUPPLEMENT" => "SUPPLEMENT_REQUIRED", _ => "REJECTED" };
        ReviewedBy = actor; ReviewedAt = RepairGuards.Time(at); ReviewReason = RepairGuards.Text(reason);
    }
}

// Immutable optional source pin on a genuine native NORMAL proposal.
public sealed record FieldPolicyNormalPlanSource(Guid ItemId, Guid ProjectId, Guid DefectId,
    Guid MeasuredSourceId, string MeasuredSourceVersion, string ContentHash, Guid ProposedBy, DateTimeOffset ProposedAt);
