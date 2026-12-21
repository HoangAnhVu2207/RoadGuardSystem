using System.Text.Json;
namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>Separate context for policy-based execution; never changes a historical grant-point row.</summary>
public sealed class FieldPolicyPointExecution
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ParentTaskId { get; private set; }
    public Guid AssignmentId { get; private set; }
    public Guid CrewId { get; private set; }
    public string SubjectKind { get; private set; } = "";
    public Guid? DefectId { get; private set; }
    public Guid? SourceId { get; private set; }
    public Guid? PolicySetId { get; private set; }
    public string AssignmentMode { get; private set; } = "";
    public string State { get; private set; } = "RECORDED";
    public Guid? LatestAssessmentId { get; private set; }
    public Guid? LatestSubmissionId { get; private set; }
    public Guid? LatestReviewId { get; private set; }
    public Guid? StartOriginId { get; private set; }
    public Guid? FinishOriginId { get; private set; }
    public Guid? ParentStartOriginId { get; private set; }
    public DateTimeOffset? OriginalStartedAt { get; private set; }
    public DateTimeOffset? WindowExpiresAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    private FieldPolicyPointExecution() { }
    public static FieldPolicyPointExecution Record(Guid id, Guid project, Guid task, Guid assignment, Guid crew,
        string subjectKind, Guid? defect, Guid? source, string mode, Guid? policySet, DateTimeOffset at)
    {
        foreach (var value in new[] { id, project, task, assignment, crew }) RepairGuards.Id(value);
        if (!FieldPolicyPointRules.ValidMode(mode) || policySet == Guid.Empty ||
            subjectKind is not (FieldPolicyPointRules.AssignedDefect or FieldPolicyPointRules.DiscoveredSource) ||
            subjectKind == FieldPolicyPointRules.AssignedDefect && (defect is null || defect == Guid.Empty || source is not null) ||
            subjectKind == FieldPolicyPointRules.DiscoveredSource && (source != id || defect is not null) ||
            mode == FieldPolicyPointRules.ConditionalRepair && policySet is null ||
            mode == FieldPolicyPointRules.MeasureOnly && policySet is not null)
            throw new ArgumentException("Explicit subject, assignment intent and policy set are required.");
        return new()
        {
            Id = id,
            ProjectId = project,
            ParentTaskId = task,
            AssignmentId = assignment,
            CrewId = crew,
            SubjectKind = subjectKind,
            DefectId = defect,
            SourceId = source,
            AssignmentMode = mode,
            PolicySetId = policySet,
            CreatedAt = RepairGuards.Time(at)
        };
    }
    public void Assess(Guid entry)
    {
        RepairGuards.Id(entry);
        if (State is not ("RECORDED" or "ASSESSED" or "NORMAL_REFERRED")) throw new InvalidOperationException("Assessment state invalid.");
        LatestAssessmentId = entry;
        if (State != "NORMAL_REFERRED") State = "ASSESSED";
    }
    public void Start(Guid origin, Guid assessment, FieldPointWindow window, DateTimeOffset at)
    {
        RepairGuards.Id(origin); ArgumentNullException.ThrowIfNull(window);
        if (State != "ASSESSED" || AssignmentMode != FieldPolicyPointRules.ConditionalRepair ||
            LatestAssessmentId != assessment || !window.Allows(at)) throw new InvalidOperationException("Original window or assessment is unavailable.");
        StartOriginId = origin; ParentStartOriginId = window.ParentStartOriginId;
        OriginalStartedAt = window.OriginalStartAt; WindowExpiresAt = window.ExpiresAt;
        StartedAt = RepairGuards.Time(at); State = "IN_PROGRESS";
    }
    public void Finish(Guid origin, Guid startOrigin, DateTimeOffset at)
    {
        RepairGuards.Id(origin);
        if (State != "IN_PROGRESS" || startOrigin != StartOriginId || at < StartedAt)
            throw new InvalidOperationException("Actual START required.");
        FinishOriginId = origin; FinishedAt = RepairGuards.Time(at); State = "FINISHED";
    }
    public void Submit(Guid entry)
    {
        RepairGuards.Id(entry);
        if (State is not ("FINISHED" or "SUPPLEMENT_REQUIRED")) throw new InvalidOperationException("Actual FINISH required.");
        LatestSubmissionId = entry; LatestReviewId = null; State = "PENDING_REVIEW";
    }
    public void Review(Guid entry, Guid submission, string decision)
    {
        RepairGuards.Id(entry);
        if (State != "PENDING_REVIEW" || submission != LatestSubmissionId ||
            decision is not ("ACCEPT" or "REQUEST_SUPPLEMENT" or "REJECT")) throw new InvalidOperationException("Current submission required.");
        LatestReviewId = decision == "ACCEPT" ? entry : null;
        State = decision switch { "REQUEST_SUPPLEMENT" => "SUPPLEMENT_REQUIRED", "REJECT" => "INCIDENT_REVIEW", _ => State };
    }
    public void Confirm(Guid review, Guid acceptedDefect, DateTimeOffset at)
    {
        RepairGuards.Id(acceptedDefect);
        if (State != "PENDING_REVIEW" || LatestReviewId != review || at < FinishedAt)
            throw new InvalidOperationException("Current accepted result required.");
        DefectId = acceptedDefect; ConfirmedAt = RepairGuards.Time(at); State = "CONFIRMED";
    }
    public void ReferNormal(Guid assessment)
    {
        if (StartOriginId is not null || LatestAssessmentId != assessment ||
            State is not ("ASSESSED" or "NORMAL_REFERRED")) throw new InvalidOperationException("Unstarted measured point required.");
        State = "NORMAL_REFERRED";
    }
    public void Incident(Guid start)
    {
        if (StartOriginId != start || State is not ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
            throw new InvalidOperationException("Performed point required.");
        LatestReviewId = null; State = "INCIDENT_REVIEW";
    }
    public void Dispose(string disposition)
    {
        if (State != "INCIDENT_REVIEW" || disposition is not ("NORMAL_REQUIRED" or "SOURCE_REJECTED"))
            throw new InvalidOperationException("Explicit incident disposition required.");
        State = disposition;
    }
}
public sealed class FieldPolicyPointEntry
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid PointId { get; private set; }
    public Guid ActorId { get; private set; }
    public Guid OriginId { get; private set; }
    public string Kind { get; private set; } = "";
    public string PayloadJson { get; private set; } = "";
    public string ContentHash { get; private set; } = "";
    public DateTimeOffset RecordedAt { get; private set; }
    private FieldPolicyPointEntry() { }
    public static FieldPolicyPointEntry Create(Guid id, Guid project, Guid point, Guid actor, Guid origin,
        string kind, string payloadJson, string contentHash, DateTimeOffset at)
    {
        foreach (var value in new[] { id, project, point, actor, origin }) RepairGuards.Id(value);
        using var document = JsonDocument.Parse(payloadJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object || contentHash.Length != 64 ||
            contentHash.Any(x => !Uri.IsHexDigit(x))) throw new ArgumentException("Immutable typed payload/hash required.");
        return new()
        {
            Id = id,
            ProjectId = project,
            PointId = point,
            ActorId = actor,
            OriginId = origin,
            Kind = RepairGuards.Text(kind),
            PayloadJson = payloadJson,
            ContentHash = contentHash,
            RecordedAt = RepairGuards.Time(at)
        };
    }
}
public sealed class FieldPolicyTaskIntent
{
    public Guid TaskId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Mode { get; private set; } = "";
    public Guid? PolicySetId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    private FieldPolicyTaskIntent() { }
    public static FieldPolicyTaskIntent Create(Guid task, Guid project, string mode, Guid? policySet, DateTimeOffset at)
    {
        RepairGuards.Id(task); RepairGuards.Id(project);
        if (!FieldPolicyPointRules.ValidMode(mode) || policySet == Guid.Empty ||
            mode == FieldPolicyPointRules.ConditionalRepair && policySet is null ||
            mode == FieldPolicyPointRules.MeasureOnly && policySet is not null)
            throw new ArgumentException("Intent and policy set must agree.");
        return new() { TaskId = task, ProjectId = project, Mode = mode, PolicySetId = policySet, CreatedAt = RepairGuards.Time(at) };
    }
}
