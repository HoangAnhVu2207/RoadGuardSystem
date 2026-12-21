using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>New flow: one observation/point under an existing assignment, never a new Crew task.</summary>
public sealed class FieldRepairPoint
{
    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ParentTaskId { get; private set; }
    public Guid ParentAssignmentId { get; private set; }
    public Guid CrewId { get; private set; }
    public int RuleVersion { get; private set; } = 2;
    public string State { get; private set; } = "RECORDED";
    public Guid? LatestAssessmentId { get; private set; }
    public Guid? LatestSubmissionId { get; private set; }
    public Guid? StartOriginId { get; private set; }
    public Guid? FinishOriginId { get; private set; }
    public Guid? ParentStartOriginId { get; private set; }
    public DateTimeOffset? OriginalWindowStartedAt { get; private set; }
    public DateTimeOffset? OriginalWindowExpiresAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public Guid? ConfirmedDefectId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    private FieldRepairPoint() { }

    public static FieldRepairPoint Record(Guid observation, Guid project, Guid parentTask, Guid assignment,
        Guid crew, DateTimeOffset at)
    {
        RepairGuards.Id(observation); RepairGuards.Id(project); RepairGuards.Id(parentTask);
        RepairGuards.Id(assignment); RepairGuards.Id(crew);
        return new()
        {
            Id = observation,
            ProjectId = project,
            ParentTaskId = parentTask,
            ParentAssignmentId = assignment,
            CrewId = crew,
            CreatedAt = RepairGuards.Time(at)
        };
    }

    public void Assess(Guid assessment, Guid actor)
    {
        RequireCrew(actor); RepairGuards.Id(assessment);
        if (State is not ("RECORDED" or "ASSESSED")) throw new InvalidOperationException("Started assessment cannot be overwritten.");
        LatestAssessmentId = assessment; State = "ASSESSED";
    }

    public void Start(Guid origin, Guid assessment, Guid actor, FieldPointWindow window, DateTimeOffset authoritativeAt)
    {
        RequireCrew(actor); RepairGuards.Id(origin); ArgumentNullException.ThrowIfNull(window);
        if (State != "ASSESSED" || assessment != LatestAssessmentId || StartOriginId is not null)
            throw new InvalidOperationException("The latest unstarted assessment must be pinned.");
        var at = RepairGuards.Time(authoritativeAt);
        if (!window.Allows(at)) throw new InvalidOperationException("The original parent/grant window has expired or has not begun.");
        StartOriginId = origin; ParentStartOriginId = window.ParentStartOriginId;
        OriginalWindowStartedAt = window.OriginalStartAt; OriginalWindowExpiresAt = window.ExpiresAt;
        StartedAt = at; State = "IN_PROGRESS";
    }

    // Recording actual completion after expiry does not renew permission or automatically approve the result.
    public void Finish(Guid origin, Guid startOrigin, Guid actor, DateTimeOffset authoritativeAt)
    {
        RequireCrew(actor); RepairGuards.Id(origin);
        var at = RepairGuards.Time(authoritativeAt);
        if (State != "IN_PROGRESS" || StartOriginId != startOrigin || FinishedAt is not null || at < StartedAt)
            throw new InvalidOperationException("Finish requires this point's current start.");
        FinishOriginId = origin; FinishedAt = at; State = "FINISHED";
    }

    public void Submit(Guid submission, Guid actor)
    {
        RequireCrew(actor); RepairGuards.Id(submission);
        if (State is not ("FINISHED" or "SUPPLEMENT_REQUIRED"))
            throw new InvalidOperationException("A performed finish or explicit supplement request is required.");
        LatestSubmissionId = submission; State = "PENDING_REVIEW";
    }

    public void RequestSupplement(Guid actor, UserRoleCode role, Guid submission)
    {
        RepairGuards.Actor(actor, role, UserRoleCode.ProjectManager);
        if (State != "PENDING_REVIEW" || submission != LatestSubmissionId)
            throw new InvalidOperationException("Only the current submitted point may be reviewed.");
        State = "SUPPLEMENT_REQUIRED";
    }

    public void Confirm(Guid actor, UserRoleCode role, Guid submission, Guid confirmedDefect, DateTimeOffset at)
    {
        RepairGuards.Actor(actor, role, UserRoleCode.ProjectManager); RepairGuards.Id(confirmedDefect);
        var now = RepairGuards.Time(at);
        if (State != "PENDING_REVIEW" || LatestSubmissionId != submission || FinishedAt is null || now < FinishedAt)
            throw new InvalidOperationException("A current performed submission is required.");
        ConfirmedBy = actor; ConfirmedDefectId = confirmedDefect; ConfirmedAt = now; State = "CONFIRMED";
    }

    public void ReportIncident(Guid actor)
    {
        RequireCrew(actor);
        if (StartOriginId is null || State is not ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
            throw new InvalidOperationException("Only existing performed work can enter incident review.");
        State = "INCIDENT_REVIEW";
    }

    public void StopByProjectManager(Guid actor, UserRoleCode role)
    {
        RepairGuards.Actor(actor, role, UserRoleCode.ProjectManager);
        if (StartOriginId is null || State is not ("IN_PROGRESS" or "FINISHED" or "PENDING_REVIEW" or "SUPPLEMENT_REQUIRED"))
            throw new InvalidOperationException("A stop order requires this point's actual started work.");
        State = "INCIDENT_REVIEW";
    }

    public void RejectResult(Guid actor, UserRoleCode role, Guid submission)
    {
        RepairGuards.Actor(actor, role, UserRoleCode.ProjectManager);
        if (State != "PENDING_REVIEW" || LatestSubmissionId != submission)
            throw new InvalidOperationException("Only the current result may be rejected.");
        State = "INCIDENT_REVIEW";
    }

    // This ends this execution, not the Defect/Case or the remaining NORMAL obligation.
    public void ResolveIncident(Guid actor, UserRoleCode role, string disposition)
    {
        RepairGuards.Actor(actor, role, UserRoleCode.ProjectManager);
        if (State != "INCIDENT_REVIEW" || disposition is not ("NORMAL_REQUIRED" or "SOURCE_REJECTED"))
            throw new InvalidOperationException("An explicit non-success disposition is required.");
        State = disposition;
    }

    private void RequireCrew(Guid actor)
    {
        RepairGuards.Id(actor);
        if (actor != CrewId) throw new InvalidOperationException("The original assigned Crew owns this point.");
    }
}

/// <summary>Append-only assessment, execution, submission and decision facts. Payload excludes credentials.</summary>
public sealed class FieldRepairPointEntry
{
    public Guid Id { get; private set; }
    public Guid PointId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid OriginId { get; private set; }
    public Guid ActorId { get; private set; }
    public string Kind { get; private set; } = "";
    public string PayloadJson { get; private set; } = "{}";
    public string ContentHash { get; private set; } = "";
    public DateTimeOffset RecordedAt { get; private set; }
    private FieldRepairPointEntry() { }
    public static FieldRepairPointEntry Create(Guid id, FieldRepairPoint point, Guid origin, Guid actor,
        string kind, string payloadJson, string hash, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(point); RepairGuards.Id(id); RepairGuards.Id(origin); RepairGuards.Id(actor);
        if (kind is not ("ASSESSMENT" or "START" or "FINISH" or "SUBMISSION" or "REVIEWED" or "SUPPLEMENT_REQUIRED" or "CONFIRMED" or "INCIDENT" or "STOP_ORDER" or "RESULT_REJECTED" or "DISPOSITION") ||
            string.IsNullOrEmpty(hash) || hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)) ||
            string.IsNullOrEmpty(payloadJson) || payloadJson.Length > 131072) throw new ArgumentException("Bounded typed point facts required.");
        using var json = JsonDocument.Parse(payloadJson);
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("An object payload is required.");
        return new()
        {
            Id = id,
            PointId = point.Id,
            ProjectId = point.ProjectId,
            OriginId = origin,
            ActorId = actor,
            Kind = kind,
            PayloadJson = payloadJson,
            ContentHash = hash.ToLowerInvariant(),
            RecordedAt = RepairGuards.Time(at)
        };
    }
}
