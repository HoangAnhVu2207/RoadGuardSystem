namespace RoadGuardSystem.BusinessObjects.Repairs;

// A disposition of a late declaration, never an execution authorization or formal repair decision.
public sealed class RepairLateClaim(Guid id, Guid projectId, Guid packageId, Guid itemId, Guid bindingId,
    Guid taskId, Guid assignmentId, Guid crewId, Guid startOriginId, Guid sourceBindingId, Guid sourceBatchId, Guid sourceAdmissionId, DateTimeOffset createdAt)
{
    public Guid Id { get; private set; } = id;
    public Guid ProjectId { get; private set; } = projectId;
    public Guid PackageId { get; private set; } = packageId;
    public Guid ItemId { get; private set; } = itemId;
    public Guid BindingId { get; private set; } = bindingId;
    public Guid TaskId { get; private set; } = taskId;
    public Guid AssignmentId { get; private set; } = assignmentId;
    public Guid CrewId { get; private set; } = crewId;
    public Guid StartOriginId { get; private set; } = startOriginId;
    public Guid SourceBindingId { get; private set; } = sourceBindingId;
    public Guid SourceBatchId { get; private set; } = sourceBatchId;
    public Guid SourceAdmissionId { get; private set; } = sourceAdmissionId;
    public DateTimeOffset CreatedAt { get; private set; } = createdAt;
    public string State { get; private set; } = "DRAFT";
    public Guid? LatestEntryId { get; private set; }
    public Guid? LatestSubmissionId { get; private set; }
    public int Revision { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void Append(Guid entryId, string kind)
    {
        if (entryId == Guid.Empty) throw new ArgumentException("An entry identity is required.");
        State = kind switch
        {
            "CREATED" when State == "DRAFT" && LatestEntryId is null => "DRAFT",
            "SUBMITTED" when LatestEntryId is not null && State is "DRAFT" or "SUPPLEMENT_REQUIRED" => "PENDING_PM",
            "REQUEST_SUPPLEMENT" when State == "PENDING_PM" => "SUPPLEMENT_REQUIRED",
            "REJECT" when State == "PENDING_PM" => "REJECTED",
            "ACCEPT_RESULT" when State == "PENDING_PM" => "ACCEPTED_RESULT_ONLY",
            _ => throw new InvalidOperationException("The late claim cannot transition from its current state.")
        };
        LatestEntryId = entryId;
        if (kind == "SUBMITTED") LatestSubmissionId = entryId;
        Revision++;
    }
}

public sealed record RepairLateClaimEntry(Guid Id, Guid ClaimId, Guid ProjectId, Guid ActorId, Guid? PreviousEntryId,
    string Kind, string Reason, string PayloadJson, string SourceFactsJson, string ContentHash, DateTimeOffset RecordedAt,
    Guid? FinishBindingId = null, Guid? FinishBatchId = null, Guid? FinishAdmissionId = null);
