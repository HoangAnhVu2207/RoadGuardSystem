using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed partial class H6ProtectedNotificationRepository
{
    // Set by PrincipalAsync in the current scoped repository before each visibility query.
    private bool reporterRequestsAvailable;
    private Guid[] completedReports = [];
    private const string ExactNames = "Latin1_General_100_BIN2";
    // Source joins and current scope are applied in SQL before cursor/order/limit. A sidecar is
    // never an independent permission grant; legacy null/unknown sources do not become non-project.
    private IQueryable<Guid> VisibleProjects(Guid actor, UserRoleCode role)
    {
        var day = VietnamBusinessDate.From(clock.GetUtcNow());
        return role == UserRoleCode.Supervisor ? db.Projects.Select(project => project.Id) : db.ProjectMembers.Where(member => member.UserId == actor && member.RoleCode == role &&
            member.Status == ProjectMemberStatus.Active && member.ValidFrom <= day && (!member.ValidTo.HasValue || member.ValidTo >= day))
            .Select(member => member.ProjectId);
    }

    private IQueryable<Notification> Visible(Guid actor, UserRoleCode role, IQueryable<Guid>? projectSelection = null)
    {
        var day = VietnamBusinessDate.From(clock.GetUtcNow());
        var projects = VisibleProjects(actor, role);
        var restrictProjects = projectSelection is not null;
        var selectedProjects = projectSelection ?? db.Projects.Select(project => project.Id);
        if (restrictProjects) projects = projects.Where(project => selectedProjects.Contains(project));
        var generic = role is UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.DroneOperator;
        var taskIds = db.FieldInspectionTasks.Where(task => projects.Contains(task.ProjectId) &&
            (generic || role == UserRoleCode.RepairCrew && db.FieldInspectionAssignments.Any(assignment =>
                assignment.FieldInspectionTaskId == task.Id && assignment.AssignedToUserId == actor &&
                assignment.Status == FieldInspectionAssignmentStatus.Active && assignment.EndedAt == null))).Select(task => task.Id);
        var owned = db.Notifications.Where(row => row.RecipientUserId == actor);
        if (role == UserRoleCode.Reporter)
        {
            if (projectSelection is not null) return owned.Where(row => false);
            var completions = owned.Where(row => EF.Functions.Collate(row.SourceEntityType, ExactNames) == "Report" &&
                EF.Functions.Collate(row.EventType, ExactNames) == ReporterRepairProgress.CompletionEvent &&
                completedReports.Contains(row.SourceEntityId));
            if (!reporterRequestsAvailable) return completions;
            var requests = owned.Where(row => row.Id == row.SourceEntityId &&
                EF.Functions.Collate(row.SourceEntityType, ExactNames) == nameof(ReporterSupplementRequest) &&
                EF.Functions.Collate(row.EventType, ExactNames) == ReporterSupplementRequest.NotificationEvent &&
                db.Set<ReporterSupplementRequest>().Any(request => request.Id == row.SourceEntityId &&
                    db.Reports.Any(report => report.Id == request.ReportId && report.ReporterUserId == actor)));
            return requests.Concat(completions);
        }
        var ids = owned.Where(row =>
            generic && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "Project" && projects.Contains(row.SourceEntityId) ||
            (EF.Functions.Collate(row.SourceEntityType, ExactNames) == "FieldTask" || EF.Functions.Collate(row.SourceEntityType, ExactNames) == "FieldInspectionTask") && taskIds.Contains(row.SourceEntityId) ||
            generic && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "Defect" && db.Defects.Any(source => source.Id == row.SourceEntityId && source.ProjectId.HasValue && projects.Contains(source.ProjectId.Value)) ||
            generic && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "SurveyRequest" && db.SurveyRequests.Any(source => source.Id == row.SourceEntityId && projects.Contains(source.ProjectId)) ||
            generic && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "Survey" && db.Surveys.Any(source => source.Id == row.SourceEntityId && projects.Contains(source.ProjectId)) ||
            generic && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "RoadSectionVersion" && db.RoadSectionVersions.Any(source => source.Id == row.SourceEntityId && db.RoadSections.Any(road => road.Id == source.RoadSectionId && projects.Contains(road.ProjectId))) ||
            generic && (EF.Functions.Collate(row.SourceEntityType, ExactNames) == "Case" || EF.Functions.Collate(row.SourceEntityType, ExactNames) == "IncidentCase") && db.IncidentCases.Any(source => source.Id == row.SourceEntityId && source.ProjectId.HasValue && projects.Contains(source.ProjectId.Value)) ||
            !restrictProjects && role == UserRoleCode.Supervisor && EF.Functions.Collate(row.SourceEntityType, ExactNames) == "PasswordRecoveryRequest" &&
                EF.Functions.Collate(row.EventType, ExactNames) == "password_recovery_requested" && db.PasswordRecoveryRequests.Any(source => source.Id == row.SourceEntityId && source.TargetUserId.HasValue))
            .Select(row => row.Id);
        if (role == UserRoleCode.ProjectManager)
        {
            var observationNotices =
                from scope in db.Set<H6NotificationScopeRow>()
                join occurrence in db.Set<H6NotificationOccurrenceRow>() on scope.OccurrenceId equals (Guid?)occurrence.Id
                join observation in db.Set<FieldDiscovery>() on scope.SourceId equals observation.Id
                join entry in db.Set<FieldDiscoveryEntry>() on occurrence.OriginEventId equals entry.Id
                where scope.SourceKind == "FieldObservation" && scope.EventType == "field.observation.submitted.v1" &&
                    scope.ProjectId == observation.ProjectId && projects.Contains(observation.ProjectId) &&
                    occurrence.SourceKind == scope.SourceKind && occurrence.SourceId == observation.Id &&
                    occurrence.EventType == scope.EventType && occurrence.ProjectId == observation.ProjectId &&
                    entry.ObservationId == observation.Id && entry.ProjectId == observation.ProjectId &&
                    entry.Kind == "SUBMISSION" && entry.ActorId == observation.CrewId &&
                    observation.LatestSubmissionId != null && observation.State != "DRAFT"
                select new { scope.NotificationId, scope.SourceId, occurrence.OccurrenceKey };
            ids = ids.Union(owned.Where(row => EF.Functions.Collate(row.SourceEntityType, ExactNames) == "FieldObservation" &&
                observationNotices.Any(scope => scope.NotificationId == row.Id && scope.SourceId == row.SourceEntityId &&
                    scope.OccurrenceKey == row.EventType)).Select(row => row.Id));
        }
        if (role == UserRoleCode.RepairCrew)
        {
            // The former assignee can read the notice while their project membership is active.
            // Task details and other notifications still depend on current assignment authority.
            var formerAssignments =
                from scope in db.Set<H6NotificationScopeRow>()
                join occurrence in db.Set<H6NotificationOccurrenceRow>() on scope.OccurrenceId equals occurrence.Id
                join ended in db.FieldInspectionTaskEvents on occurrence.OriginEventId equals ended.Id
                join assignment in db.FieldInspectionAssignments on ended.AssignmentId equals (Guid?)assignment.Id
                where scope.SourceKind == "FieldTask" && scope.EventType == "field.task.assignment_ended.v1" &&
                    ended.Kind == "ASSIGNMENT_ENDED" && ended.TaskId == scope.SourceId && ended.ProjectId == scope.ProjectId &&
                    assignment.AssignedToUserId == actor && assignment.FieldInspectionTaskId == ended.TaskId &&
                    assignment.Status == FieldInspectionAssignmentStatus.Ended && assignment.EndedAt == ended.OccurredAt &&
                    scope.ProjectId.HasValue && projects.Contains(scope.ProjectId.Value)
                select new { scope.NotificationId, scope.SourceId };
            ids = ids.Union(owned.Where(row => EF.Functions.Collate(row.SourceEntityType, ExactNames) == "FieldTask" &&
                formerAssignments.Any(scope => scope.NotificationId == row.Id && scope.SourceId == row.SourceEntityId))
                .Select(row => row.Id));
        }
        foreach (var adapter in sources)
        {
            var actual = adapter.ScopeQuery();
            ids = ids.Union(owned.Where(row => actual.Any(source => source.SourceId == row.SourceEntityId &&
                source.SourceKind == EF.Functions.Collate(row.SourceEntityType, ExactNames) && (generic && (role != UserRoleCode.DroneOperator || source.SourceKind != "SurveyTask") &&
                    (source.SourceKind == "ReviewDigest" ? source.ProjectAuthorityVerified && source.AssignedUserId == actor &&
                        (!restrictProjects || selectedProjects.Contains(source.ProjectId)) : projects.Contains(source.ProjectId)) || (role == UserRoleCode.RepairCrew && source.SourceKind != "SurveyTask" || role == UserRoleCode.DroneOperator && source.SourceKind == "SurveyTask") &&
                    projects.Contains(source.AssignedProjectId ?? source.ProjectId) && source.AssignedUserId == actor))).Select(row => row.Id));
        }
        return owned.Where(row => ids.Contains(row.Id) &&
            !db.Set<H6NotificationScopeRow>().Any(scope => scope.NotificationId == row.Id && scope.NotificationAssignmentId != null &&
                !(role == UserRoleCode.Supervisor && scope.SourceKind == "RepairWork" &&
                  (scope.EventType == "repair.work.submitted.v1" || scope.EventType == "repair.work.fast_track_confirmed.v1") &&
                  db.Set<NotificationSupervisorHead>().Any(head => head.ItemId == scope.SourceId && head.ProjectId == scope.ProjectId &&
                    head.AssignmentId == scope.NotificationAssignmentId && head.SupervisorId == actor && head.RevokedAt == null &&
                    db.Set<NotificationSupervisorGeneration>().Any(generation => generation.Id == head.AssignmentId &&
                        generation.ItemId == head.ItemId && generation.SupervisorId == actor && generation.Version == scope.NotificationAssignmentVersion) &&
                    db.RepairItems.Any(item => item.Id == head.ItemId && item.ProjectId == head.ProjectId &&
                        item.Mode == RoadGuardSystem.BusinessObjects.Repairs.RepairMode.FastTrack && item.SupersededByItemId == null &&
                        db.RepairObligations.Any(obligation => obligation.Id == item.ObligationId && obligation.CurrentRepairItemId == item.Id) &&
                        !db.Set<RoadGuardSystem.BusinessObjects.Projects.ObligationResponsibility>().Any(owner => owner.ObligationId == item.ObligationId &&
                            owner.OriginProjectId == item.ProjectId && owner.CurrentProjectId != head.ProjectId))))));
    }
}
