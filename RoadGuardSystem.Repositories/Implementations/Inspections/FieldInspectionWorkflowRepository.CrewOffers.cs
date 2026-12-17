using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<CrewTaskResponse> CreateCrewTaskAsync(CrewTaskCommand command, CrewTaskDraftInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        if (input.Kind == "MEASURE")
        {
            if (input.DefectIds is not { Length: > 0 })
                throw new CrewTaskValidation(422, "validation_error", [new("defects", "defectIds", "empty")]);
            var duplicates = input.DefectIds.GroupBy(id => id).Where(group => group.Count() > 1)
                .Select(group => group.Key).Order().Select(id => DefectIssue(id, "duplicate")).ToArray();
            if (duplicates.Length != 0) throw new CrewTaskValidation(422, "validation_error", duplicates);
            if (input.DefectIds.Contains(Guid.Empty))
                throw new CrewTaskValidation(422, "validation_error", [new("defects", "defectIds", "out_of_scope")]);
        }

        var correctScope = input.Kind switch
        {
            "SURVEY" or "MEASURE" => input.DefectIds is not null && (input.Kind == "MEASURE" || input.DefectIds.Length == 0) &&
                input.VerificationTargets is { Length: 0 },
            "FIELD" => input.DefectIds is { Length: 0 } && input.VerificationTargets is { Length: > 0 },
            _ => false
        };
        if (!correctScope || input.VerificationTargets.Any(t => t is null || t.PointId == Guid.Empty) ||
            input.VerificationTargets.Select(t => t.PointId).Distinct().Count() != input.VerificationTargets.Length)
            Deny(422, "validation_error");
        if (input.EndsAt <= now)
            throw new CrewTaskValidation(422, "validation_error", [new("schedule", "endsAt", "deadline_elapsed")]);
        if (input.RouteId == Guid.Empty)
            throw new CrewTaskValidation(422, "validation_error", [new("route", "routeId", "route_unavailable")]);

        var project = command.ProjectId!.Value;
        if (!await ProjectFastTrackPolicySql.HasSchemaAsync(db, ct)) Deny(503, "service_unavailable");
        if ((await ProjectFastTrackPolicySql.StateAsync(db, project, now, ct)).Policy is null)
            throw new CrewTaskValidation(409, "policy_incomplete", [new("policy", "expectedRevisionId", "policy_incomplete")]);
        var route = await CrewTaskRouteResolver.ReadAsync(db, project, input.RouteId, ct);
        if (route is null)
            throw new CrewTaskValidation(422, "invalid_scope", [new("route", "routeId", "route_unavailable")]);
        if (!route.SourceCurrent)
            throw new CrewTaskValidation(409, "geometry_version_mismatch", [new("route", "geometryVersion", "geometry_changed")]);
        var scope = await ResolveCrewScopeAsync(project, route, input, ct, now);

        var task = new CrewTaskRow
        {
            Id = Guid.NewGuid(),
            ProjectId = project,
            RouteId = input.RouteId,
            Kind = input.Kind,
            State = "DRAFT",
            EndsAt = input.EndsAt,
            CreatedAt = now,
            CreatedBy = command.ActorId,
            Version = 1,
            RouteSnapshot = JsonSerializer.Serialize(route, Json),
            WorkScope = JsonSerializer.Serialize(scope, Json)
        };

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTasks (Id, ProjectId, RouteId, Kind, State, EndsAt, CreatedAt, CreatedBy, RouteSnapshot, WorkScope)
            VALUES ({task.Id}, {project}, {task.RouteId}, {task.Kind}, {task.State}, {task.EndsAt},
                {now}, {command.ActorId}, {task.RouteSnapshot}, {task.WorkScope})
            """, ct);
        await WriteCrewEventAsync(task, command, now, null, ct);
        return new(201, Value: new { TaskId = task.Id, task.State, Version = task.Tag }, Version: task.Tag, ResourceId: task.Id);
    }

    private async Task<CrewTaskResponse> UpdateCrewOfferAsync(CrewTaskCommand command, CrewTaskRow task,
        DateTimeOffset now, CancellationToken ct)
    {
        RequireCrewVersion(command, task.Tag);
        string? detail = null;
        object? output = null;
        task.Version++;
        switch (command.Input)
        {
            case CrewTaskAssignInput assignment:
                await OfferToCrewAsync(task, assignment, now, ct);
                break;

            case CrewTaskReassignInput replacement:
                if (!replacement.ContactConfirmed) Deny(422, "validation_error");
                if (task.AcceptedAt.HasValue) Deny(409, "already_accepted");
                if (task.TransferCount != 0) Deny(409, "transfer_exhausted");
                if (task.Status is not (CrewTaskState.Offered or CrewTaskState.AwaitingReplacement))
                    Deny(422, "invalid_crew");
                if (task.CrewId == replacement.NewCrewId ||
                    !await IsEligibleCrewAsync(task.ProjectId, replacement.NewCrewId, now, ct))
                    Deny(422, "invalid_crew");
                task.State = "OFFERED";
                task.CrewId = replacement.NewCrewId;
                task.AssignmentId = Guid.NewGuid();
                task.TransferCount++;
                detail = "contact_confirmed";
                break;

            case CrewTaskAcceptInput accept:
                if (task.Status != CrewTaskState.Offered) Deny(409, "already_accepted");
                var registration = await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, accept.DeviceId, ct);
                if (registration is null || (task.Kind != "NORMAL" && task.EndsAt <= now))
                    Deny(422, "validation_error");
                await ValidatePreparationAsync(task, command, accept, registration.Id, ct);
                task.State = "ACCEPTED";
                task.AcceptedAt = now;
                task.DeviceRegistrationId = registration.Id;
                task.DeviceId = registration.DeviceId;
                task.SnapshotId = Guid.NewGuid();
                task.TimeAnchorId = Guid.NewGuid();
                var activation = CrewTaskView(task, command.Role);
                activation["deviceId"] = task.DeviceId;
                activation["snapshotId"] = task.SnapshotId;
                activation["timeAnchorId"] = task.TimeAnchorId;
                activation["serverTime"] = task.AcceptedAt;
                activation["round"] = task.Round;
                output = activation;
                break;

            case CrewTaskDeclineInput decline:
                if (task.Status != CrewTaskState.Offered) Deny(409, "already_accepted");
                if (task.TransferCount != 0) Deny(409, "replacement_accept_only");
                detail = RequireCrewReason(decline.Reason, "validation_error");
                task.State = "AWAITING_REPLACEMENT";
                output = new { TaskId = task.Id, task.State, Version = task.Tag };
                break;

            case CrewTaskDeadlineInput deadline:
                if (task.Status is not (CrewTaskState.Offered or CrewTaskState.AwaitingReplacement) ||
                    task.EndsAt >= now || deadline.EndsAt <= now)
                    Deny(422, "invalid_scope");
                var reason = RequireCrewReason(deadline.Reason, "reason_required");
                var previousEndsAt = task.EndsAt;
                task.EndsAt = deadline.EndsAt;
                if (task.Kind == "NORMAL" && task.PackageId.HasValue &&
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE dbo.NormalRepairRounds SET DueAt={task.EndsAt}
                        WHERE TaskId={task.Id} AND Round={task.Round} AND SubmittedAt IS NULL AND DueAt={previousEndsAt}
                        """, ct) != 1)
                    Deny(409, "round_deadline_conflict");
                detail = JsonSerializer.Serialize(new { previousEndsAt, task.EndsAt, reason }, Json);
                output = new
                {
                    TaskId = task.Id,
                    task.EndsAt,
                    PreviousEndsAt = previousEndsAt,
                    task.TransferCount,
                    task.RevisionId,
                    RouteReleased = false,
                    Version = task.Tag
                };
                break;

            default: Deny(422, "validation_error"); break;
        }

        if (task.Kind == "FIELD" && command.Input is CrewTaskAssignInput or CrewTaskReassignInput)
            await PinFieldTargetsAsync(task, ct);
        await SaveCrewTaskAsync(task, ct);
        await WriteCrewEventAsync(task, command, now, detail, ct);
        return new(200, Value: output ?? CrewTaskView(task, command.Role), Version: task.Tag, ResourceId: task.Id);
    }

    private async Task OfferToCrewAsync(CrewTaskRow task, CrewTaskAssignInput assignment, DateTimeOffset now, CancellationToken ct)
    {
        if (task.Status != CrewTaskState.Draft)
            throw new CrewTaskValidation(422, "validation_error", [new("task", "taskId", "not_draft")]);
        if (task.EndsAt <= now)
            throw new CrewTaskValidation(422, "validation_error", [new("schedule", "endsAt", "deadline_elapsed")]);
        if (assignment.ExpectedRevisionId == Guid.Empty)
            throw new CrewTaskValidation(422, "validation_error", [new("policy", "expectedRevisionId", "required")]);
        if (!await IsEligibleCrewAsync(task.ProjectId, assignment.CrewId, now, ct))
            throw new CrewTaskValidation(422, "validation_error", [new("crew", "crewId", "crew_ineligible")]);

        var route = await CrewTaskRouteResolver.ReadAsync(db, task.ProjectId, task.RouteId, ct);
        if (route is null)
            throw new CrewTaskValidation(422, "validation_error", [new("route", "routeId", "route_unavailable")]);
        if (route.WarrantyEndsAt <= now || route.Sections.All(section => section.WarrantyEndsAt <= now))
            throw new CrewTaskValidation(422, "validation_error", [new("route", "routeId", "warranty_expired")]);
        if (!route.SourceCurrent)
            throw new CrewTaskValidation(409, "geometry_version_mismatch", [new("route", "geometryVersion", "geometry_changed")]);

        var isMeasurement = task.Kind == "MEASURE";
        var currentRoute = JsonSerializer.Serialize(route, Json);
        var geometryChanged = isMeasurement
            ? CrewRouteWithoutWarranty(route) != CrewRouteWithoutWarranty(Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot))
            : currentRoute != task.RouteSnapshot;
        if (geometryChanged)
            throw new CrewTaskValidation(422, "validation_error", [new("route", "geometryVersion", "geometry_changed")]);
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        if (isMeasurement)
            await RevalidateMeasurementScopeAsync(task, scope, route, now, ct);
        if (await CrewRouteHolderAsync(task.ProjectId, task.RouteId, ct) is Guid holder)
            throw new CrewRouteBusy(holder, await DisplayCodes.GetAsync(db, "TASK", holder, ct));

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskRouteHolds (ProjectId, RouteId, TaskId) VALUES ({task.ProjectId}, {task.RouteId}, {task.Id})
            """, ct);
        var pin = await ProjectFastTrackPolicyPins.AssignAsync(db, task.ProjectId, task.Id, assignment.ExpectedRevisionId, now, ct);
        if (pin.Code is "policy_incomplete" or "stale_policy")
            throw new CrewTaskValidation(409, pin.Code, [new("policy", "expectedRevisionId", pin.Code)]);
        if (pin.Code is not null) Deny(pin.Code == "service_unavailable" ? 503 : 409, pin.Code);
        task.RouteSnapshot = currentRoute;
        task.WorkScope = JsonSerializer.Serialize(scope with { MeasurementRules = CrewMeasurementRules.VersionOne() }, Json);
        task.State = "OFFERED";
        task.AssignmentId = Guid.NewGuid();
        task.CrewId = assignment.CrewId;
        task.RevisionId = assignment.ExpectedRevisionId;
        task.AssignedAt = now;
    }

    private static string CrewRouteWithoutWarranty(CrewTaskRouteSnapshot route) =>
        JsonSerializer.Serialize(route with
        {
            WarrantyEndsAt = default,
            Sections = route.Sections.Select(s => s with { WarrantyEndsAt = default }).ToArray()
        }, Json);

    private Task<bool> IsEligibleCrewAsync(Guid project, Guid crew, DateTimeOffset now, CancellationToken ct) =>
        CrewTaskRouteResolver.EligibleAssignees(db, project, UserRoleCode.RepairCrew, now).AnyAsync(x => x.Id == crew, ct);

    private async Task<OfflineDeviceRegistration?> CurrentCrewDeviceAsync(Guid project, Guid actor, Guid device, CancellationToken ct)
    {
        var registration = await db.Set<OfflineDeviceRegistration>().AsNoTracking().Where(x => x.ProjectId == project &&
            x.ActorId == actor && x.DeviceId == device && x.RoleSnapshot == UserRoleCode.RepairCrew)
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        return registration is not null && !await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.ProjectId == project &&
            x.DeviceRegistrationId == registration.Id, ct) ? registration : null;
    }

    private async Task SaveCrewTaskAsync(CrewTaskRow task, CancellationToken ct)
    {
        var previousVersion = task.Version - 1;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET State={task.State}, EndsAt={task.EndsAt}, CrewId={task.CrewId},
                AssignmentId={task.AssignmentId}, RevisionId={task.RevisionId}, AssignedAt={task.AssignedAt},
                AcceptedAt={task.AcceptedAt}, DeviceRegistrationId={task.DeviceRegistrationId}, DeviceId={task.DeviceId},
                SnapshotId={task.SnapshotId}, TimeAnchorId={task.TimeAnchorId}, TransferCount={task.TransferCount},
                Round={task.Round}, Timing={task.Timing}, RouteSnapshot={task.RouteSnapshot}, WorkScope={task.WorkScope}, [Version]={task.Version}
            WHERE ProjectId={task.ProjectId} AND Id={task.Id} AND [Version]={previousVersion}
            """, ct) != 1)
            Deny(412, "concurrency_conflict");
    }

    private static string RequireCrewReason(string? reason, string code)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500) Deny(422, code);
        return reason.Trim();
    }
}
