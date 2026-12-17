using System.Data;
using System.Buffers.Binary;
using System.Text.Json;
using RoadGuardSystem.Repositories.Projects;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Integration;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private enum CrewTaskState { Draft, Offered, AwaitingReplacement, Accepted, Completed, Submitted }

    private sealed class CrewTaskRow
    {
        public Guid Id { get; set; }
        public Guid ProjectId { get; set; }
        public Guid RouteId { get; set; }
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
        public DateTimeOffset EndsAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public string RouteSnapshot { get; set; } = "";
        public string WorkScope { get; set; } = "";
        public Guid? AssignmentId { get; set; }
        public Guid? CrewId { get; set; }
        public Guid? RevisionId { get; set; }
        public DateTimeOffset? AssignedAt { get; set; }
        public DateTimeOffset? AcceptedAt { get; set; }
        public Guid? DeviceRegistrationId { get; set; }
        public Guid? DeviceId { get; set; }
        public Guid? SnapshotId { get; set; }
        public Guid? TimeAnchorId { get; set; }
        public int TransferCount { get; set; }
        public int Round { get; set; }
        public Guid? PackageId { get; set; }
        public string? Timing { get; set; }
        public long Version { get; set; }

        public string Tag => CrewVersionTag(Version);
        public CrewTaskState Status => State switch
        {
            "DRAFT" => CrewTaskState.Draft,
            "OFFERED" => CrewTaskState.Offered,
            "AWAITING_REPLACEMENT" => CrewTaskState.AwaitingReplacement,
            "ACCEPTED" => CrewTaskState.Accepted,
            "COMPLETED" => CrewTaskState.Completed,
            "SUBMITTED" => CrewTaskState.Submitted,
            _ => throw new InvalidOperationException("Unknown Crew task state.")
        };
    }

    private sealed record CrewTaskScope(CrewTaskDefect[] Defects, CrewTaskTarget[] Targets, CrewTaskEvidence[] Evidence,
        CrewMeasurementDefectStamp[]? MeasurementStamp = null, CrewMeasurementRule[]? MeasurementRules = null);
    private sealed class CrewTaskValidation(int status, string code, CrewTaskIssue[] issues) : Exception
    {
        public CrewTaskResponse Result { get; } = new(status, code, Issues: issues);
    }
    private sealed class CrewRouteBusy(Guid heldByTaskId, string? code) : Exception
    {
        public Guid HeldByTaskId { get; } = heldByTaskId;
        public string? HeldByTaskCode { get; } = code;
    }
    private sealed record CrewTaskPayload(int Status, JsonElement Value, string? Version);
    private sealed class CrewEventRow
    {
        public long Version { get; set; }
        public Guid ActorId { get; set; }
        public Guid? CrewId { get; set; }
        public Guid? AssignmentId { get; set; }
        public string Action { get; set; } = "";
        public DateTimeOffset OccurredAt { get; set; }
        public string? Detail { get; set; }
    }

    public async Task<CrewTaskResponse> ExecuteCrewTaskAsync(CrewTaskCommand command, CancellationToken cancellationToken)
    {
        var token = cancellationToken;
        try
        {
            if (command.Action is CrewTaskAction.List or CrewTaskAction.Inbox or CrewTaskAction.Get or CrewTaskAction.Bundle or
                CrewTaskAction.Evidence or CrewTaskAction.Progress or CrewTaskAction.Results or
                CrewTaskAction.ListNormalPackages or CrewTaskAction.GetNormalPackage or CrewTaskAction.GetNormalExecution)
            {
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    var task = await GuardCrewTaskAsync(command, readOnly: true, token);
                    var response = command.Action switch
                    {
                        CrewTaskAction.ListNormalPackages or CrewTaskAction.GetNormalPackage => await ReadNormalPlansAsync(command, token),
                        CrewTaskAction.GetNormalExecution => await ReadNormalExecutionAsync(command, token),
                        _ => await ReadCrewTaskAsync(command, task, clock.GetUtcNow(), token)
                    };
                    await tx.CommitAsync(token);
                    return response;
                });
            }

            var operation = "rc4.crew-task." + command.Action;
            var project = command.ProjectId!.Value;
            var key = command.Key!;
            var fingerprint = Hash(new { command.TaskId, command.Input, command.ExpectedVersion });
            async Task Guard(CancellationToken ct) => await GuardCrewTaskAsync(command, readOnly: false, ct);

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var receipt = await receipts.ExecuteSerializableAsync(command.ActorId, project, operation, key, fingerprint,
                        async ct =>
                        {
                            if (await CrewTaskRouteResolver.HasSetupSchemaAsync(db, ct))
                                await GeometryWorkflowPersistenceService.LockProjectAsync(db, project, ct);
                            var task = await GuardCrewTaskAsync(command, readOnly: false, ct);
                            if (await db.IdempotencyRecords.AsNoTracking().AnyAsync(x => x.ProjectId == project &&
                                x.ActorUserId == command.ActorId && x.Operation == operation && x.IdempotencyKey == key, ct))
                                throw new ExistingReceipt();

                            if (!await db.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, ct) &&
                                command.Action is CrewTaskAction.Create or CrewTaskAction.Assign or CrewTaskAction.Reassign or
                                    CrewTaskAction.SubmitNormalPackage or CrewTaskAction.DispatchNormalPackage)
                                Deny(422, "invalid_scope");

                            var result = await WriteCrewTaskAsync(command, task, clock.GetUtcNow(), ct);
                            return (result.ResourceId!.Value, JsonSerializer.Serialize(new CrewTaskPayload(result.Status,
                                JsonSerializer.SerializeToElement(result.Value, Json), result.Version), Json));
                        }, token, receiptAccessGuard: Guard);
                    if (receipt.Status == IdempotencyOperationStatus.Conflict) return new(409, "idempotency_conflict");
                    var stored = Decode<CrewTaskPayload>(receipt.OutcomeJson);
                    // Enrich the authorized response on both first execution and replay, including older receipts.
                    var payload = await AddDisplayCodesAsync(stored.Value, token);
                    return new(stored.Status, Value: payload, Version: stored.Version,
                        ResourceId: receipt.OperationId, Replayed: receipt.Status == IdempotencyOperationStatus.Replayed);
                }
                catch (ExistingReceipt) when (attempt == 0) { db.ChangeTracker.Clear(); }
            }
        }
        catch (CrewTaskValidation exception)
        {
            db.ChangeTracker.Clear();
            return exception.Result;
        }
        catch (Denied exception)
        {
            db.ChangeTracker.Clear();
            return new(exception.Result.Status, exception.Result.Code);
        }
        catch (CrewRouteBusy exception)
        {
            db.ChangeTracker.Clear();
            return new(409, "route_busy", HeldByTaskId: exception.HeldByTaskId, HeldByTaskCode: exception.HeldByTaskCode,
                Issues: command.Action == CrewTaskAction.Assign ? [new("route", "routeId", "route_busy")] : null);
        }
    }

    private async Task<object> AddDisplayCodesAsync(JsonElement value, CancellationToken ct)
    {
        if (value.ValueKind != JsonValueKind.Object) return value;
        Dictionary<string, JsonElement>? fields = null;
        foreach (var (key, kind) in new[] { ("task", "TASK"), ("package", "PACKAGE"), ("result", "RESULT"), ("defect", "DEFECT") })
        {
            if (!value.TryGetProperty(key + "Id", out var id) || id.ValueKind != JsonValueKind.String ||
                !id.TryGetGuid(out var guid) || await DisplayCodes.GetAsync(db, kind, guid, ct) is not { } code) continue;
            fields ??= value.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);
            fields[key + "Code"] = JsonSerializer.SerializeToElement(code);
        }
        return fields is null ? value : fields;
    }

    private async Task<CrewTaskRow?> GuardCrewTaskAsync(CrewTaskCommand command, bool readOnly, CancellationToken ct)
    {
        await Anh02ReceiptAuthority.LockAsync(db, command.ActorId, command.ProjectId, ct, readOnly);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(command.ActorId, command.Role, ct))
            Deny(403, "access_forbidden");

        if (command.ProjectId is Guid project)
        {
            var today = VietnamBusinessDate.From(clock.GetUtcNow());
            if (command.Role != UserRoleCode.Supervisor && !await db.ProjectMembers.AnyAsync(x => x.ProjectId == project &&
                x.UserId == command.ActorId && x.RoleCode == command.Role && x.Status == ProjectMemberStatus.Active &&
                x.ValidFrom <= today && (x.ValidTo == null || x.ValidTo >= today), ct))
                Deny(403, "access_forbidden");
            if (!await db.Projects.AnyAsync(x => x.Id == project, ct)) Deny(404, "not_found");
        }

        if (await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTasks', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
            """).SingleAsync(ct) == 0)
            Deny(503, "service_unavailable");

        if (IsNormalPackageAction(command.Action))
        {
            if (!await NormalRepairSchema.IsAvailableAsync(db, ct)) Deny(503, "service_unavailable");
            if (command.Action is CrewTaskAction.WithdrawNormalPackage or CrewTaskAction.LinkNormalRecurrence &&
                !await NormalRepairSchema.HasFollowUpAsync(db, ct)) Deny(503, "service_unavailable");
            if (command.Action is not (CrewTaskAction.ListNormalPackages or CrewTaskAction.SubmitNormalPackage))
            {
                if (command.TaskId is null) Deny(400, "validation_error");
                await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
            }
            return null;
        }

        if (command.TaskId is not Guid id || command.Action == CrewTaskAction.Review) return null;

        var task = await db.Database.SqlQuery<CrewTaskRow>($"""
            SELECT * FROM dbo.CrewTasks WHERE ProjectId = {command.ProjectId} AND Id = {id}
            """).SingleOrDefaultAsync(ct);
        if (task is null) Deny(404, "not_found");
        if (command.Role == UserRoleCode.RepairCrew && (task.CrewId != command.ActorId))
        {
            if (await db.Database.SqlQuery<int>($"""
                SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.CrewTaskEvents WHERE ProjectId={task.ProjectId}
                    AND TaskId={task.Id} AND CrewId={command.ActorId}) THEN 1 ELSE 0 END AS [Value]
                """).SingleAsync(ct) == 1)
                Deny(409, "assignment_revoked");
            Deny(404, "not_found");
        }

        var assignment = command.Input switch
        {
            CrewTaskAcceptInput accept => (Guid?)accept.AssignmentId,
            CrewTaskDeclineInput decline => decline.AssignmentId,
            CrewBundleQuery bundle => bundle.AssignmentId,
            CrewResultBatchInput batch => batch.AssignmentId,
            CrewTaskCompleteInput complete => complete.AssignmentId,
            CrewTaskSubmitNormalInput normal => normal.AssignmentId,
            CrewTaskProgressQuery progress => progress.AssignmentId,
            _ => null
        };
        if (assignment.HasValue && task.AssignmentId != assignment) Deny(409, "assignment_revoked");
        if (command.Input is CrewTaskAcceptInput acceptReplay && task.AcceptedAt.HasValue &&
            (task.DeviceId != acceptReplay.DeviceId ||
             (await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, acceptReplay.DeviceId, ct))?.Id != task.DeviceRegistrationId))
            Deny(409, "assignment_revoked");
        if (command.Action is CrewTaskAction.Complete or CrewTaskAction.SubmitNormal &&
            (task.DeviceId is not Guid deviceId ||
             (await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, deviceId, ct))?.Id != task.DeviceRegistrationId))
            Deny(409, "assignment_revoked");
        if (command.Action == CrewTaskAction.ResultBatch)
            await GuardCrewResultBatchAsync(task, (CrewResultBatchInput)command.Input!, ct);
        if (command.Action == CrewTaskAction.CaptureAdmission)
            await GuardCrewCaptureAsync(command, task, ct);
        var incidentDevice = command.Input as ICrewIncidentDeviceInput ??
            (command.Input as CrewIncidentAction)?.Input as ICrewIncidentDeviceInput;
        if (incidentDevice is not null &&
            (task.AssignmentId != incidentDevice.AssignmentId || task.DeviceId != incidentDevice.DeviceId ||
             (await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, incidentDevice.DeviceId, ct))?.Id != task.DeviceRegistrationId))
            Deny(409, "assignment_revoked");
        return task;
    }

    private Task<CrewTaskResponse> WriteCrewTaskAsync(CrewTaskCommand command, CrewTaskRow? task, DateTimeOffset now, CancellationToken ct) =>
        command.Action switch
        {
            CrewTaskAction.Create => CreateCrewTaskAsync(command, (CrewTaskDraftInput)command.Input!, now, ct),
            CrewTaskAction.Assign or CrewTaskAction.Reassign or CrewTaskAction.Accept or CrewTaskAction.Decline or CrewTaskAction.Deadline =>
                UpdateCrewOfferAsync(command, task!, now, ct),
            CrewTaskAction.ResultBatch => SubmitCrewResultBatchAsync(task!, (CrewResultBatchInput)command.Input!, now, ct),
            CrewTaskAction.CaptureAdmission => AdmitCrewCaptureAsync(command, task!, now, ct),
            CrewTaskAction.ReportIncident or CrewTaskAction.RequestIncidentVerification or CrewTaskAction.SubmitIncidentVerification or
                CrewTaskAction.ConcludeIncident => WriteCrewIncidentAsync(command, task!, now, ct),
            CrewTaskAction.Complete or CrewTaskAction.SubmitNormal => FinishCrewTaskAsync(command, task!, now, ct),
            CrewTaskAction.Review => ReviewCrewResultAsync(command, now, ct),
            CrewTaskAction.WithdrawNormalPackage or CrewTaskAction.LinkNormalRecurrence or
            CrewTaskAction.SubmitNormalPackage or CrewTaskAction.DecideNormalPackage or CrewTaskAction.DispatchNormalPackage =>
                WriteNormalPlanAsync(command, now, ct),
            CrewTaskAction.ReviewNormalAttempt or CrewTaskAction.ConfirmNormalPackage => WriteNormalExecutionAsync(command, now, ct),
            _ => throw new InvalidOperationException("Unsupported Crew task write.")
        };

    private async Task WriteCrewEventAsync(CrewTaskRow task, CrewTaskCommand command, DateTimeOffset now, string? detail, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskEvents (ProjectId, TaskId, [Version], ActorId, CrewId, AssignmentId, Action, OccurredAt, Detail)
            VALUES ({task.ProjectId}, {task.Id}, {task.Version}, {command.ActorId}, {task.CrewId}, {task.AssignmentId},
                {command.Action.ToString()}, {now}, {detail})
            """, ct);
    }

    private static void RequireCrewVersion(CrewTaskCommand command, string tag)
    {
        if (command.ExpectedVersion != tag) Deny(412, "concurrency_conflict");
    }

    private static string CrewVersionTag(long version)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(bytes, version);
        return Convert.ToBase64String(bytes);
    }

    private Task<Guid?> CrewRouteHolderAsync(Guid project, Guid route, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT TOP (1) hold.TaskId AS [Value]
            FROM dbo.CrewTaskRouteHolds hold WITH (HOLDLOCK)
            JOIN dbo.CrewTaskRoutes activeRoute WITH (HOLDLOCK)
                ON activeRoute.ProjectId=hold.ProjectId AND activeRoute.Id=hold.RouteId
            JOIN dbo.CrewTaskRoutes requested WITH (HOLDLOCK)
                ON requested.ProjectId=hold.ProjectId AND requested.Id={route}
            WHERE hold.ProjectId={project}
                AND (hold.RouteId={route} OR (
                    (requested.GeometryVersion LIKE 'r4-%' OR activeRoute.GeometryVersion LIKE 'r4-%')
                    AND EXISTS (
                        SELECT 1 FROM dbo.CrewTaskRouteSections a WITH (HOLDLOCK)
                        JOIN dbo.CrewTaskRouteSections b WITH (HOLDLOCK)
                            ON a.ProjectId=b.ProjectId AND a.RoadSectionId=b.RoadSectionId
                        WHERE a.ProjectId={project} AND a.RouteId=hold.RouteId AND b.RouteId={route}
                    )))
            ORDER BY CASE WHEN hold.RouteId={route} THEN 0 ELSE 1 END, hold.TaskId
            """).SingleOrDefaultAsync(ct);

    private static string[] CrewActions(CrewTaskRow task, UserRoleCode role) => (role, task.Status) switch
    {
        (UserRoleCode.ProjectManager, CrewTaskState.Draft) => ["ASSIGN"],
        (UserRoleCode.ProjectManager, CrewTaskState.Offered) when task.TransferCount == 0 => ["REASSIGN"],
        (UserRoleCode.ProjectManager, CrewTaskState.AwaitingReplacement) => ["REASSIGN"],
        (UserRoleCode.RepairCrew, CrewTaskState.Offered) when task.TransferCount == 0 => ["ACCEPT", "DECLINE"],
        (UserRoleCode.RepairCrew, CrewTaskState.Offered) => ["ACCEPT"],
        (UserRoleCode.RepairCrew, CrewTaskState.Accepted) => ["DOWNLOAD", "WORK"],
        _ => []
    };

    private static Dictionary<string, object?> CrewTaskView(CrewTaskRow task, UserRoleCode role, string? taskCode = null) => new()
    {
        ["taskId"] = task.Id,
        ["taskCode"] = taskCode,
        ["projectId"] = task.ProjectId,
        ["routeId"] = task.RouteId,
        ["kind"] = task.Kind,
        ["state"] = task.State,
        ["assignmentId"] = task.AssignmentId,
        ["crewId"] = task.CrewId,
        ["revisionId"] = task.RevisionId,
        ["assignedAt"] = task.AssignedAt,
        ["endsAt"] = task.EndsAt,
        ["transferCount"] = task.TransferCount,
        ["version"] = task.Tag,
        ["actions"] = CrewActions(task, role),
        ["packageId"] = task.PackageId
    };
}
