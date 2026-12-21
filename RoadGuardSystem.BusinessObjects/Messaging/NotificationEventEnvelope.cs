namespace RoadGuardSystem.BusinessObjects.Messaging;

// This finite domain catalog is a producer seam, not a registered dispatcher or adopted public wire contract.
public enum NotificationEventKind : byte
{
    FieldAssigned = 1, FieldSubmitted = 2, FieldSupplementRequested = 3,
    RepairAssigned = 4, RepairSubmitted = 5, RepairReworkRequested = 6,
    SupervisorApprovalRequired = 7, DeadlineBreached = 8, SafetyWarning = 9,
    SafetyInspectionDue = 10, WeeklyReviewPending = 11,
    ProjectObligationTransferred = 12, ProjectHandlingRenewed = 13, FastTrackConfirmedInformation = 14,
    SafetyMeasureAssigned = 15, SurveyAssigned = 16, SurveySubmitted = 17, SurveySupplementRequested = 18, SurveyAssessed = 19,
    FieldAssignmentEnded = 20, FieldObservationSubmitted = 21,
    FieldPointSubmitted = 22, FieldPointSupplementRequested = 23, FieldPointConfirmed = 24, FieldPointIncident = 25, FieldPointResultRejected = 26, FieldPointDisposition = 27, FieldPointStopped = 28, FieldObservationReviewed = 29
}

public enum NotificationSourceKind : byte
{
    FieldTask = 1, RepairWork = 2, DeadlineClock = 3, TemporarySafetyMeasure = 4,
    ReviewObligation = 5, ProjectLifecycle = 6, ReviewDigest = 7, SurveyTask = 8, FieldObservation = 9, FieldRepairPoint = 10
}

public enum NotificationRecipientStrategy : byte
{
    AssignedCrew = 1, ProjectManager = 2, Supervisor = 3, ResponsibleActorAndSupervisor = 4,
    ResponsibleReviewer = 5, ExplicitResponsibleActors = 6
}

public sealed class NotificationEventEnvelope
{
    private NotificationEventEnvelope() { }
    public int SchemaVersion { get; private set; } = 1;
    public Guid EventId { get; private set; }
    public NotificationEventKind Kind { get; private set; }
    public Guid ProjectId { get; private set; }
    public NotificationSourceKind SourceKind { get; private set; }
    public Guid SourceId { get; private set; }
    public Guid OriginEventId { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }
    public Guid? SourceRevisionId { get; private set; }
    public Guid? ResponsibleUserId { get; private set; }
    public string MessageType => Kind switch
    {
        NotificationEventKind.SurveyAssessed => "survey.dataset.assessed.v1",
        NotificationEventKind.SurveyAssigned => "survey.task.assigned.v1",
        NotificationEventKind.SurveySubmitted => "survey.task.submitted.v1",
        NotificationEventKind.SurveySupplementRequested => "survey.task.supplement_requested.v1",
        NotificationEventKind.FieldAssigned => "field.task.assigned.v1",
        NotificationEventKind.FieldAssignmentEnded => "field.task.assignment_ended.v1",
        NotificationEventKind.FieldSubmitted => "field.task.submitted.v1",
        NotificationEventKind.FieldObservationSubmitted => "field.observation.submitted.v1",
        NotificationEventKind.FieldObservationReviewed => "field.observation.reviewed.v1",
        NotificationEventKind.FieldPointSubmitted => "field.point.submitted.v1",
        NotificationEventKind.FieldPointSupplementRequested => "field.point.supplement_requested.v1",
        NotificationEventKind.FieldPointConfirmed => "field.point.confirmed.v1",
        NotificationEventKind.FieldPointStopped => "field.point.stopped.v1",
        NotificationEventKind.FieldPointIncident => "field.point.incident.v1",
        NotificationEventKind.FieldPointResultRejected => "field.point.result_rejected.v1",
        NotificationEventKind.FieldPointDisposition => "field.point.disposition.v1",
        NotificationEventKind.FieldSupplementRequested => "field.task.supplement_requested.v1",
        NotificationEventKind.RepairAssigned => "repair.work.assigned.v1",
        NotificationEventKind.RepairSubmitted => "repair.work.submitted.v1",
        NotificationEventKind.RepairReworkRequested => "repair.work.rework_requested.v1",
        NotificationEventKind.FastTrackConfirmedInformation => "repair.work.fast_track_confirmed.v1",
        NotificationEventKind.SupervisorApprovalRequired => "review.supervisor_required.v1",
        NotificationEventKind.DeadlineBreached => "deadline.breached.v1",
        NotificationEventKind.SafetyWarning => "safety.warning.v1",
        NotificationEventKind.SafetyMeasureAssigned => "safety.measure_assigned.v1",
        NotificationEventKind.SafetyInspectionDue => "safety.inspection_due.v1",
        NotificationEventKind.WeeklyReviewPending => "review.weekly_pending.v1",
        NotificationEventKind.ProjectObligationTransferred => "project.obligation_transferred.v1",
        NotificationEventKind.ProjectHandlingRenewed => "project.handling_renewed.v1",
        _ => throw new InvalidOperationException("Unknown notification event kind.")
    };
    public NotificationRecipientStrategy RecipientStrategy => Kind switch
    {
        NotificationEventKind.SurveyAssessed or NotificationEventKind.SurveyAssigned or NotificationEventKind.SurveySupplementRequested
            or NotificationEventKind.FieldAssignmentEnded => NotificationRecipientStrategy.ExplicitResponsibleActors,
        NotificationEventKind.SurveySubmitted => NotificationRecipientStrategy.ProjectManager,
        NotificationEventKind.FieldObservationReviewed or NotificationEventKind.FieldAssigned or NotificationEventKind.FieldSupplementRequested or NotificationEventKind.FieldPointSupplementRequested or NotificationEventKind.FieldPointResultRejected or NotificationEventKind.FieldPointDisposition or NotificationEventKind.FieldPointStopped
            or NotificationEventKind.RepairAssigned or NotificationEventKind.RepairReworkRequested => NotificationRecipientStrategy.AssignedCrew,
        NotificationEventKind.FieldSubmitted or NotificationEventKind.RepairSubmitted or NotificationEventKind.FieldObservationSubmitted or NotificationEventKind.FieldPointSubmitted or NotificationEventKind.FieldPointIncident
            => NotificationRecipientStrategy.ProjectManager,
        NotificationEventKind.SupervisorApprovalRequired or NotificationEventKind.FastTrackConfirmedInformation or NotificationEventKind.FieldPointConfirmed or
            NotificationEventKind.SafetyMeasureAssigned => NotificationRecipientStrategy.Supervisor,
        NotificationEventKind.DeadlineBreached or NotificationEventKind.SafetyWarning or NotificationEventKind.SafetyInspectionDue
            => NotificationRecipientStrategy.ResponsibleActorAndSupervisor,
        NotificationEventKind.WeeklyReviewPending => NotificationRecipientStrategy.ResponsibleReviewer,
        NotificationEventKind.ProjectObligationTransferred or NotificationEventKind.ProjectHandlingRenewed => NotificationRecipientStrategy.ExplicitResponsibleActors,
        _ => throw new InvalidOperationException("Unknown notification event kind.")
    };
    public static NotificationEventEnvelope Create(Guid eventId, NotificationEventKind kind, Guid projectId,
        NotificationSourceKind sourceKind, Guid sourceId, Guid originEventId, DateTimeOffset occurredAtUtc,
        Guid? sourceRevisionId = null, Guid? responsibleUserId = null)
    {
        NotificationDomainGuard.Id(eventId); NotificationDomainGuard.Id(projectId);
        NotificationDomainGuard.Id(sourceId); NotificationDomainGuard.Id(originEventId);
        NotificationDomainGuard.OptionalId(sourceRevisionId); NotificationDomainGuard.OptionalId(responsibleUserId);
        NotificationDomainGuard.Timestamp(occurredAtUtc);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (!Enum.IsDefined(sourceKind)) throw new ArgumentOutOfRangeException(nameof(sourceKind));
        var allowed = kind switch
        {
            NotificationEventKind.SurveyAssessed or NotificationEventKind.SurveyAssigned or NotificationEventKind.SurveySubmitted or NotificationEventKind.SurveySupplementRequested => sourceKind == NotificationSourceKind.SurveyTask,
            NotificationEventKind.FieldAssigned or NotificationEventKind.FieldAssignmentEnded or NotificationEventKind.FieldSubmitted or NotificationEventKind.FieldSupplementRequested
                => sourceKind == NotificationSourceKind.FieldTask,
            NotificationEventKind.FieldObservationSubmitted or NotificationEventKind.FieldObservationReviewed => sourceKind == NotificationSourceKind.FieldObservation,
            NotificationEventKind.FieldPointSubmitted or NotificationEventKind.FieldPointSupplementRequested or NotificationEventKind.FieldPointConfirmed
                or NotificationEventKind.FieldPointIncident or NotificationEventKind.FieldPointResultRejected or NotificationEventKind.FieldPointDisposition or NotificationEventKind.FieldPointStopped
                => sourceKind == NotificationSourceKind.FieldRepairPoint,
            NotificationEventKind.RepairAssigned or NotificationEventKind.RepairSubmitted or NotificationEventKind.RepairReworkRequested or NotificationEventKind.FastTrackConfirmedInformation
                => sourceKind == NotificationSourceKind.RepairWork,
            NotificationEventKind.SupervisorApprovalRequired => sourceKind is NotificationSourceKind.FieldTask or NotificationSourceKind.RepairWork or NotificationSourceKind.ReviewObligation,
            NotificationEventKind.DeadlineBreached => sourceKind == NotificationSourceKind.DeadlineClock,
            NotificationEventKind.SafetyWarning or NotificationEventKind.SafetyInspectionDue or
                NotificationEventKind.SafetyMeasureAssigned => sourceKind == NotificationSourceKind.TemporarySafetyMeasure,
            NotificationEventKind.WeeklyReviewPending => sourceKind is NotificationSourceKind.ReviewObligation or NotificationSourceKind.ReviewDigest,
            NotificationEventKind.ProjectObligationTransferred or NotificationEventKind.ProjectHandlingRenewed => sourceKind == NotificationSourceKind.ProjectLifecycle,
            _ => false
        };
        if (!allowed) throw new ArgumentException("The event has no resolver for this source kind.", nameof(sourceKind));
        if (kind == NotificationEventKind.FieldObservationSubmitted &&
            (sourceRevisionId != eventId || originEventId != eventId || responsibleUserId is not null))
            throw new ArgumentException("Observation notification requires the immutable submission identity and current PM resolution.");
        if (kind == NotificationEventKind.FieldObservationReviewed &&
            (sourceRevisionId != eventId || originEventId != eventId || responsibleUserId is null))
            throw new ArgumentException("Source review requires the actual immutable entry and original Crew recipient.");
        if (kind == NotificationEventKind.FieldAssignmentEnded && responsibleUserId is null)
            throw new ArgumentException("Assignment end requires the former assignee.", nameof(responsibleUserId));
        if (sourceKind == NotificationSourceKind.FieldRepairPoint &&
            (eventId != originEventId || sourceRevisionId != eventId ||
                (kind is NotificationEventKind.FieldPointSupplementRequested or NotificationEventKind.FieldPointResultRejected or NotificationEventKind.FieldPointDisposition or NotificationEventKind.FieldPointStopped ? responsibleUserId is null : responsibleUserId is not null)))
            throw new ArgumentException("Point notifications require their immutable actual entry and recipient relation.");
        if (kind is NotificationEventKind.SurveyAssessed or NotificationEventKind.FieldSubmitted or NotificationEventKind.FieldSupplementRequested
            or NotificationEventKind.RepairSubmitted or NotificationEventKind.RepairReworkRequested or NotificationEventKind.FastTrackConfirmedInformation
            && sourceRevisionId is null)
            throw new ArgumentException("Submission and review-request events require an immutable source revision.", nameof(sourceRevisionId));
        return new NotificationEventEnvelope
        {
            EventId = eventId,
            Kind = kind,
            ProjectId = projectId,
            SourceKind = sourceKind,
            SourceId = sourceId,
            OriginEventId = originEventId,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            SourceRevisionId = sourceRevisionId,
            ResponsibleUserId = responsibleUserId
        };
    }
}
