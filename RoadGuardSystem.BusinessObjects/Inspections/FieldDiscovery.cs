namespace RoadGuardSystem.BusinessObjects.Inspections;

public sealed class FieldDiscovery(Guid id, Guid projectId, Guid parentTaskId, Guid parentAssignmentId,
    Guid crewId, Guid clientObservationId, DateTimeOffset createdAt)
{
    public const string PhotoPurpose = "FIELD_OBSERVATION_BEFORE";
    public const string MeasurementPhotoPurpose = "FIELD_POINT_MEASUREMENT";
    public const string AfterPhotoPurpose = "FIELD_POINT_AFTER";
    public static bool IsPhotoPurpose(string? purpose) => purpose?.Trim().ToUpperInvariant() is
        PhotoPurpose or MeasurementPhotoPurpose or AfterPhotoPurpose;
    public const string SourceKind = "FIELD_OBSERVATION";

    public Guid Id { get; private set; } = id;
    public Guid ProjectId { get; private set; } = projectId;
    public Guid ParentTaskId { get; private set; } = parentTaskId;
    public Guid ParentAssignmentId { get; private set; } = parentAssignmentId;
    public Guid CrewId { get; private set; } = crewId;
    public Guid ClientObservationId { get; private set; } = clientObservationId;
    public DateTimeOffset CreatedAt { get; private set; } = createdAt;
    public string State { get; private set; } = "DRAFT";
    public Guid? LatestSubmissionId { get; private set; }
    public Guid? DefectId { get; private set; }
    public Guid? GrantId { get; private set; }
    public Guid? RepairItemId { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void RecordSubmission(Guid submission, bool canOpenFastTrack)
    {
        if (State is not ("DRAFT" or "SUPPLEMENT_REQUIRED")) throw new InvalidOperationException("Observation cannot be submitted in this state.");
        LatestSubmissionId = submission;
        State = canOpenFastTrack ? "FAST_TRACK_READY" : "PENDING_PM";
    }

    public void RecordReview(string decision, Guid? defect)
    {
        if (State != "PENDING_PM") throw new InvalidOperationException("Observation is not pending project manager review.");
        State = decision switch
        {
            "REQUEST_SUPPLEMENT" when defect is null => "SUPPLEMENT_REQUIRED",
            "KEEP_NEW" or "LINK_EXISTING" when defect is not null => decision,
            "REJECT" when defect is null => decision,
            _ => throw new ArgumentException("Invalid decision or defect.")
        };
        DefectId = defect;
    }

    public void RejectUnavailableSupplement()
    {
        if (State != "SUPPLEMENT_REQUIRED" || LatestSubmissionId is null || DefectId is not null)
            throw new InvalidOperationException("Only an unaccepted source awaiting supplement may be rejected.");
        State = "REJECT";
    }

    public void CorrectAcceptedSource(string action, Guid? target)
    {
        if (State is not ("KEEP_NEW" or "LINK_EXISTING") || DefectId is null || RepairItemId is not null)
            throw new InvalidOperationException("Only a separate accepted point source may be corrected.");
        State = action switch
        {
            "UNLINK" when target is null => "PENDING_PM",
            "RELINK" when target is not null && target != Guid.Empty => "LINK_EXISTING",
            "REJECT" when target is null => "REJECT",
            _ => throw new ArgumentException("An explicit finite source correction is required.")
        };
        DefectId = target;
    }

    public void ReserveFastTrack(Guid defect, Guid grant)
    {
        if (State != "FAST_TRACK_READY" || RepairItemId is not null)
            throw new InvalidOperationException("Observation cannot be bound to a repair.");
        DefectId = defect;
        GrantId = grant;
    }

    public void AttachFastTrack(Guid item)
    {
        if (State != "FAST_TRACK_READY" || DefectId is null || GrantId is null || RepairItemId is not null)
            throw new InvalidOperationException("Observation has no available repair reservation.");
        RepairItemId = item;
    }
}

public sealed class FieldDiscoveryGrant(Guid id, Guid projectId, Guid parentTaskId, Guid parentAssignmentId, Guid crewId,
    Guid grantedBy, Guid policyRevisionId, string defectTypeCode, string scopeJson, Guid segmentId, string repairPlan,
    DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset createdAt)
{
    public Guid Id { get; private set; } = id;
    public Guid ProjectId { get; private set; } = projectId;
    public Guid ParentTaskId { get; private set; } = parentTaskId;
    public Guid ParentAssignmentId { get; private set; } = parentAssignmentId;
    public Guid CrewId { get; private set; } = crewId;
    public Guid GrantedBy { get; private set; } = grantedBy;
    public Guid PolicyRevisionId { get; private set; } = policyRevisionId;
    public string DefectTypeCode { get; private set; } = defectTypeCode;
    public string ScopeJson { get; private set; } = scopeJson;
    public Guid SegmentId { get; private set; } = segmentId;
    public string RepairPlan { get; private set; } = repairPlan;
    public DateTimeOffset StartsAt { get; private set; } = startsAt;
    public DateTimeOffset EndsAt { get; private set; } = endsAt;
    public DateTimeOffset CreatedAt { get; private set; } = createdAt;
    public Guid? RevokedBy { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevocationReason { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public void Revoke(Guid actor, DateTimeOffset at, string reason)
    {
        if (RevokedAt is not null) throw new InvalidOperationException("Observation grant already revoked.");
        RevokedBy = actor;
        RevokedAt = at;
        RevocationReason = reason;
    }
}

public sealed class FieldDiscoveryEntry(Guid id, Guid projectId, Guid observationId, Guid actorId, Guid originId,
    string kind, string payloadJson, string contentHash, string reasonsJson, DateTimeOffset recordedAt)
{
    public Guid Id { get; private set; } = id;
    public Guid ProjectId { get; private set; } = projectId;
    public Guid ObservationId { get; private set; } = observationId;
    public Guid ActorId { get; private set; } = actorId;
    public Guid OriginId { get; private set; } = originId;
    public string Kind { get; private set; } = kind;
    public string PayloadJson { get; private set; } = payloadJson;
    public string ContentHash { get; private set; } = contentHash;
    public string ReasonsJson { get; private set; } = reasonsJson;
    public DateTimeOffset RecordedAt { get; private set; } = recordedAt;
    public string? OutcomeJson { get; private set; }

    public void RecordOutcome(string outcomeJson)
    {
        if (OutcomeJson is not null) throw new InvalidOperationException("Outcome is already recorded.");
        OutcomeJson = outcomeJson;
    }
}

public sealed class FieldDiscoveryEvidence(Guid entryId, Guid fileId, string checksum, string version)
{
    public Guid EntryId { get; private set; } = entryId;
    public Guid FileId { get; private set; } = fileId;
    public string Checksum { get; private set; } = checksum;
    public string Version { get; private set; } = version;
}
