namespace RoadGuardSystem.BusinessObjects.Repairs;

// One proposal per revision. Prior revisions and the submitted bytes are never replaced.
public sealed class NormalRepairLot
{
    public Guid Id { get; init; }
    public Guid LotId { get; init; }
    public int Revision { get; init; }
    public Guid ProjectId { get; init; }
    public Guid BatchId { get; init; }
    public Guid SubmittedBy { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public string Snapshot { get; init; } = "";
    public string State { get; private set; } = "PENDING_APPROVAL";
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? Decision { get; private set; }
    public Guid? GroupId { get; private set; }
    public Guid? IntentId { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public void Decide(Guid reviewer, DateTimeOffset now, string decision, Guid? group)
    {
        if (State != "PENDING_APPROVAL" || now < SubmittedAt || reviewer == Guid.Empty || group == Guid.Empty)
            throw new InvalidOperationException("Only pending revisions can be decided.");
        ReviewedBy = reviewer;
        ReviewedAt = now;
        Decision = decision;
        GroupId = group;
        State = group.HasValue ? "READY_TO_DISPATCH" : "REVISION_REQUIRED";
    }
    public void Dispatch(Guid intent)
    {
        if (State != "READY_TO_DISPATCH" || intent == Guid.Empty)
            throw new InvalidOperationException("Approved group required.");
        IntentId = intent;
        State = "DISPATCHED";
    }
}
public sealed class NormalRepairLotMember
{
    public Guid RevisionId { get; init; }
    public Guid BatchItemId { get; init; }
    public Guid DefectId { get; init; }
    public Guid? ItemId { get; set; }
    public bool Reserved { get; set; } = true;
}
