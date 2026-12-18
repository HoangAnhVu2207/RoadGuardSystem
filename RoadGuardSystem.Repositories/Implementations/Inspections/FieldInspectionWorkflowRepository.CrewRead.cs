using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<CrewTaskResponse> ReadCrewTaskAsync(CrewTaskCommand command, CrewTaskRow? task,
        DateTimeOffset now, CancellationToken ct)
    {
        if (command.Action is CrewTaskAction.List or CrewTaskAction.Inbox)
            return await ListCrewTasksAsync(command, (CrewTaskListQuery)command.Input!, now, ct);

        var scope = Decode<CrewTaskScope>(task!.WorkScope);
        switch (command.Action)
        {
            case CrewTaskAction.Bundle:
                var query = (CrewBundleQuery)command.Input!;
                var preparing = task.Status == CrewTaskState.Offered;
                var deviceId = preparing ? query.DeviceId : task.DeviceId;
                if (task.Status is not (CrewTaskState.Offered or CrewTaskState.Accepted or CrewTaskState.Submitted) ||
                    deviceId is null || query.DeviceId.HasValue && deviceId != query.DeviceId)
                    Deny(409, "assignment_revoked");
                var device = await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, deviceId.Value, ct);
                if (device is null || !preparing && device.Id != task.DeviceRegistrationId)
                    Deny(409, "assignment_revoked");
                var policy = await ProjectFastTrackPolicyPins.ReadAsync(db, task.ProjectId, task.Id, ct);
                if (policy is null || policy.RevisionId != task.RevisionId) Deny(409, "policy_mismatch");
                var route = Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot);
                var normalRound = await ReadCrewNormalRoundAsync(task, task.Round, ct);
                var normalTargets = normalRound is null ? [] : CrewNormalTargets(scope, normalRound);
                var normalEvidence = normalTargets.Length == 0 ? [] : await ReadCrewNormalSourceEvidenceAsync(task, ct);
                var windows = route.Sections.Select(s => new
                {
                    s.SectionId,
                    StartBefore =
                    new[] { task.EndsAt, s.WarrantyEndsAt, policy.ValidUntil ?? DateTimeOffset.MaxValue }.Min()
                }).ToArray();
                var preparation = preparing ? await BuildPreparationAsync(task, device.DeviceId, device.Id, task.Tag,
                    scope, normalRound, normalEvidence, ct) : null;
                return new(200, Value: new
                {
                    Task = CrewTaskView(task, command.Role, await DisplayCodes.GetAsync(db, "TASK", task.Id, ct)),
                    Route = new
                    {
                        route.RouteId,
                        route.GeometryVersion,
                        route.Centerline,
                        route.WarrantyEndsAt,
                        Sections = route.DisplaySections().Select(s => new { s.SectionId, s.FromM, s.ToM, s.WidthM, s.WarrantyEndsAt })
                    },
                    Policy = policy,
                    scope.Defects,
                    VerificationTargets = normalRound is null
                        ? scope.Targets.Select(t => (object)new { t.PointId, t.SourceResultId, t.Point }).ToArray()
                        : normalTargets,
                    ApprovedItems = normalRound?.Items.Where(item => item.Kind == "NORMAL").Select(item =>
                        new CrewNormalApprovedItem(item.DefectId, item.Method!, true, Decode<string[]>(item.CheckIds!), item.Kind, item.Reason))
                        .ToArray() ?? [],
                    ValidUntil = task.EndsAt,
                    DeviceId = deviceId,
                    task.SnapshotId,
                    task.TimeAnchorId,
                    ServerTime = task.AcceptedAt,
                    EvidenceRefs = scope.Evidence.Concat(normalEvidence).Distinct().ToArray(),
                    scope.MeasurementRules,
                    PhotoRules = new
                    {
                        ObservationMin = 3,
                        MeasurementMin = 3,
                        RepairBeforeMin = 3,
                        RepairAfterMin = 3,
                        ObservationMax = 5,
                        MeasurementMax = 5,
                        RepairBeforeMax = 5,
                        RepairAfterMax = 5,
                        SameVisitBeforeReuse = true,
                        AllowPostSealAdditions = false
                    },
                    RoundDueAt = task.EndsAt,
                    NormalContinuation = task.Kind == "NORMAL",
                    FastTrackWindows = windows,
                    task.Round
                }, Version: task.Tag, Preparation: preparation);

            case CrewTaskAction.Evidence:
                var fileId = (Guid)command.Input!;
                if (command.Role == UserRoleCode.RepairCrew)
                {
                    if (command.Preparation is { } ticket)
                    {
                        if (task.Status != CrewTaskState.Offered || ticket.AssignmentId != task.AssignmentId ||
                            ticket.Round != task.Round || ticket.Version != task.Tag ||
                            (await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, ticket.DeviceId, ct))?.Id != ticket.RegistrationId)
                            Deny(409, "assignment_revoked");
                    }
                    else if (task.Status is not (CrewTaskState.Accepted or CrewTaskState.Submitted) ||
                        (await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, task.DeviceId!.Value, ct))?.Id != task.DeviceRegistrationId)
                        Deny(409, "assignment_revoked");
                    if (!scope.Evidence.Any(e => e.FileId == fileId) &&
                        (!IsB5NormalTask(task) || !(await ReadCrewNormalSourceEvidenceAsync(task, ct)).Any(e => e.FileId == fileId)))
                        Deny(404, "not_found");
                }
                else if (!await HasCrewResultEvidenceAsync(task, fileId, command.Role, ct) &&
                    !(command.Role == UserRoleCode.ProjectManager && await HasCrewIncidentEvidenceAsync(task, fileId, ct)))
                    Deny(404, "not_found");
                var file = await CrewEvidenceFiles(task.ProjectId).SingleOrDefaultAsync(x => x.FileId == fileId, ct);
                if (file is null) Deny(404, "not_found");
                return new(200, Value: new CrewTaskEvidenceContent(file.StorageUri, file.MediaType, file.Checksum,
                    file.SizeBytes, file.IsFrame));

            case CrewTaskAction.Get:
                var view = CrewTaskView(task, command.Role, await DisplayCodes.GetAsync(db, "TASK", task.Id, ct));
                view["defects"] = scope.Defects;
                if (command.Role == UserRoleCode.ProjectManager && task.Kind == "FIELD")
                {
                    // A follow-up can retain its original report privately. Return only the W19 source keys.
                    view["verificationTargets"] = scope.Targets.Select(t => t.SourceResultId.HasValue
                        ? (object)new { t.PointId, t.SourceResultId }
                        : new { t.PointId, t.CaseId, t.ReportId }).ToArray();
                }
                if (command.Role == UserRoleCode.RepairCrew)
                    await AddCrewCardCountsAsync([task], [view], ct);
                if (command.Role != UserRoleCode.RepairCrew)
                {
                    view["title"] = Web.OperationsRepository.TaskTitle(task.Kind, view["taskCode"] as string);
                    view["crewName"] = await db.Users.AsNoTracking().Where(u => u.Id == task.CrewId)
                        .Select(u => u.DisplayName).SingleOrDefaultAsync(ct);
                    view["policyRevisionNo"] = await db.Database.SqlQuery<int?>($"""
                        SELECT RevisionNo AS [Value] FROM dbo.ProjectFastTrackPolicyRevisions
                        WHERE ProjectId={task.ProjectId} AND Id={task.RevisionId}
                        """).SingleOrDefaultAsync(ct);
                    var holder = await CrewRouteHolderAsync(task.ProjectId, task.RouteId, ct);
                    AddCrewTaskProgress(view, task, now, holder);
                    view["heldByTaskId"] = holder;
                    view["heldByTaskCode"] = holder is Guid id ? await DisplayCodes.GetAsync(db, "TASK", id, ct) : null;
                    var rows = task.AssignmentId.HasValue && task.AcceptedAt.HasValue && await HasCrewResultSchemaAsync(ct)
                        ? await CrewResults(task, task.Round).ToArrayAsync(ct)
                        : [];
                    var activeRound = await ReadCrewNormalRoundAsync(task, task.Round, ct);
                    var incidents = await ReadCrewIncidentsAsync(task, task.Round, ct);
                    var concluded = incidents.Where(row => row.State == "CONCLUDED").ToArray();
                    var pendingIds = activeRound is null
                        ? MissingCrewDefects(scope, rows, concluded).Concat(MissingCrewTargets(scope, rows, concluded))
                        : activeRound.Items.Where(item => !rows.Any(row => MatchesCrewNormalReceipt(item, row)))
                            .Select(item => item.PointId ?? item.DefectId);
                    view["pendingCount"] = pendingIds.Concat(incidents.Where(row => row.Open)
                        .Select(row => row.VerificationTargetId ?? row.DefectId ?? row.Id)).Distinct().Count();
                    if (command.Role == UserRoleCode.ProjectManager)
                        view["incidents"] = await ReadCrewIncidentPmViewsAsync(task, incidents, ct);
                    view["history"] = await db.Database.SqlQuery<CrewEventRow>($"""
                        SELECT [Version], ActorId, CrewId, AssignmentId, Action, OccurredAt, Detail
                        FROM dbo.CrewTaskEvents WHERE ProjectId={task.ProjectId} AND TaskId={task.Id}
                        """).OrderBy(x => x.Version).ToArrayAsync(ct);
                }
                return new(200, Value: view, Version: task.Tag);

            case CrewTaskAction.Results:
                return await ReadCrewResultsAsync(command, task, ct);

            case CrewTaskAction.Progress:
                return await ReadCrewProgressAsync(command, task, ct);

            default: throw new InvalidOperationException("Unsupported Crew task read.");
        }
    }

    private async Task<bool> HasCrewResultEvidenceAsync(CrewTaskRow task, Guid fileId, UserRoleCode role, CancellationToken ct)
    {
        if (!await HasCrewCaptureSchemaAsync(ct)) return false;
        var package = IsB5NormalTask(task);
        if (package && await HasSubmittedCrewNormalEvidenceAsync(task, fileId, ct)) return true;
        var supervisor = role == UserRoleCode.Supervisor;
        return await db.Database.SqlQuery<Guid>($"""
            SELECT r.Id AS [Value] FROM dbo.CrewTaskResults r
            CROSS APPLY OPENJSON(r.ResultJson, '$.evidenceRefs') WITH (FileId uniqueidentifier '$.fileId') proof
            JOIN dbo.CrewTaskCaptureUploads u ON u.FileId=proof.FileId
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId
                AND s.ProjectId=r.ProjectId AND s.TaskId=r.TaskId AND s.AssignmentId=r.AssignmentId AND s.Round=r.Round
            WHERE r.ProjectId={task.ProjectId} AND r.TaskId={task.Id} AND u.FileId={fileId}
                AND ({package}=0 OR r.Kind NOT IN ('NORMAL','VERIFICATION'))
                AND ({supervisor}=0 AND (r.Kind<>'NORMAL' OR {task.State} IN ('SUBMITTED','COMPLETED'))
                    OR {supervisor}=1 AND r.Kind='FAST_TRACK' AND r.State='ACCEPTED')
            """).AnyAsync(ct);
    }

    private async Task<CrewTaskResponse> ListCrewTasksAsync(CrewTaskCommand command, CrewTaskListQuery input,
        DateTimeOffset now, CancellationToken ct)
    {
        var inbox = command.Action == CrewTaskAction.Inbox;
        if (input.Limit is < 1 or > 100 || input.CrewId == Guid.Empty || inbox && input.CrewId.HasValue)
            Deny(400, "validation_error");

        // Preserve the raw task-ID cursor for existing unfiltered readers and the mobile inbox.
        var search = input.Search?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(search)) search = null;
        if (search?.Length > 255) Deny(400, "validation_error");
        string? scope = null;
        var position = input.Cursor;
        if (input.CrewId.HasValue || search is not null)
        {
            if (crewCursors is null) Deny(503, "service_unavailable");
            scope = $"W17:v1:{command.ActorId:D}:{command.Role}:{command.ProjectId:D}:{input.RouteId:D}:{input.CrewId:D}:{input.Limit}:";
            if (search is not null) scope += $"code:{search}:";
            if (position is not null)
            {
                try { position = crewCursors.Unprotect(position); }
                catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
                { Deny(400, "validation_error"); }
                if (!position.StartsWith(scope, StringComparison.Ordinal)) Deny(400, "validation_error");
                position = position[scope.Length..];
            }
        }
        Guid after = default;
        if (position is not null && !Guid.TryParseExact(position, "D", out after)) Deny(400, "validation_error");

        Guid? holder = null;
        IQueryable<CrewTaskRow> query;
        if (inbox)
        {
            var today = VietnamBusinessDate.From(now);
            query = db.Database.SqlQuery<CrewTaskRow>($"""
                SELECT t.* FROM dbo.CrewTasks t WHERE t.CrewId={command.ActorId}
                    AND t.State IN ('OFFERED','ACCEPTED','SUBMITTED')
                    AND EXISTS (SELECT 1 FROM dbo.ProjectMembers m WHERE m.ProjectId=t.ProjectId AND m.UserId=t.CrewId
                        AND m.RoleCode='REPAIR_CREW' AND m.Status={(byte)ProjectMemberStatus.Active}
                        AND m.ValidFrom<={today} AND (m.ValidTo IS NULL OR m.ValidTo>={today}))
                """);
        }
        else
        {
            if (input.RouteId is not { } route || route == Guid.Empty) Deny(400, "validation_error");
            var project = command.ProjectId!.Value;
            if (await CrewTaskRouteResolver.ReadAsync(db, project, input.RouteId!.Value, ct) is null) Deny(404, "not_found");
            holder = await CrewRouteHolderAsync(project, input.RouteId.Value, ct);
            query = db.Database.SqlQuery<CrewTaskRow>($"""
                SELECT * FROM dbo.CrewTasks WHERE ProjectId={project} AND RouteId={input.RouteId}
                """);
            if (input.CrewId is Guid crewId) query = query.Where(task => task.CrewId == crewId);
        }
        if (search is not null)
        {
            if (Guid.TryParse(search, out var exact)) query = query.Where(task => task.Id == exact);
            else if (DisplayCodes.IsValid(search) && await DisplayCodes.InstalledAsync(db, ct))
            {
                var matching = DisplayCodes.Query(db, "TASK").Where(code => code.Code == search);
                query = query.Where(task => matching.Any(code => code.ProjectId == task.ProjectId && code.ObjectId == task.Id));
            }
            else query = query.Where(task => false);
        }
        if (input.Cursor is not null) query = query.Where(task => task.Id.CompareTo(after) > 0);
        var rows = await query.OrderBy(task => task.Id).Take(input.Limit + 1).ToArrayAsync(ct);
        var ids = rows.Take(input.Limit).Select(task => task.Id);
        var codes = await DisplayCodes.MapAsync(db, "TASK", holder.HasValue ? ids.Append(holder.Value) : ids, ct);
        var items = rows.Take(input.Limit).Select(task =>
        {
            var view = CrewTaskView(task, command.Role, codes.GetValueOrDefault(task.Id));
            if (!inbox) AddCrewTaskProgress(view, task, now, holder);
            return view;
        }).ToArray();
        if (inbox) await AddCrewCardCountsAsync(rows[..items.Length], items, ct);
        var cursor = rows.Length > input.Limit ? rows[input.Limit - 1].Id.ToString("D") : null;
        if (cursor is not null && scope is not null) cursor = crewCursors!.Protect(scope + cursor);
        return new(200, Value: inbox ? new { Items = items, NextCursor = cursor } :
            (object)new
            {
                Items = items,
                HeldByTaskId = holder,
                HeldByTaskCode = holder is Guid id ? codes.GetValueOrDefault(id) : null,
                NextCursor = cursor
            });
    }

    private sealed record RoundCounts(Guid TaskId, int Repairs, int Verifications);

    // Inbox cards count work assigned in the current round, never photos or completed history.
    private async Task AddCrewCardCountsAsync(CrewTaskRow[] tasks, Dictionary<string, object?>[] views, CancellationToken ct)
    {
        var ids = tasks.Where(IsB5NormalTask).Select(t => t.Id).ToArray();
        Dictionary<Guid, RoundCounts> rounds = [];
        if (ids.Length != 0 && await NormalRepairSchema.IsAvailableAsync(db, ct))
        {
            var page = JsonSerializer.Serialize(ids);
            rounds = await db.Database.SqlQuery<RoundCounts>($"""
                SELECT t.Id AS TaskId,
                    SUM(CASE WHEN i.Kind='NORMAL' THEN 1 ELSE 0 END) AS Repairs,
                    SUM(CASE WHEN i.Kind='VERIFICATION' THEN 1 ELSE 0 END) AS Verifications
                FROM OPENJSON({page}) WITH (Id uniqueidentifier '$') ids
                JOIN dbo.CrewTasks t ON t.Id=ids.Id
                JOIN dbo.NormalRepairRoundItems i ON i.TaskId=t.Id AND i.Round=t.Round
                GROUP BY t.Id
                """).ToDictionaryAsync(row => row.TaskId, ct);
        }

        for (var index = 0; index < tasks.Length; index++)
        {
            var task = tasks[index];
            var view = views[index];
            view["round"] = task.Round;
            if (IsB5NormalTask(task))
            {
                var counts = rounds.GetValueOrDefault(task.Id);
                view["defectCount"] = counts?.Repairs;
                view["verificationTargetCount"] = counts?.Verifications;
                continue;
            }
            var scope = Decode<CrewTaskScope>(task.WorkScope);
            view["defectCount"] = task.Kind is "SURVEY" or "FIELD" ? null : scope.Defects.Length;
            view["verificationTargetCount"] = scope.Targets.Length;
        }
    }

    private static void AddCrewTaskProgress(Dictionary<string, object?> view, CrewTaskRow task, DateTimeOffset now, Guid? holder)
    {
        view["overdue"] = task.Timing is null && task.EndsAt < now &&
            task.Status is CrewTaskState.Offered or CrewTaskState.AwaitingReplacement or CrewTaskState.Accepted;
        view["routeReleased"] = task.Status == CrewTaskState.Completed && holder != task.Id;
        view["timing"] = task.Timing is null
            ? new
            {
                DueAt = task.EndsAt,
                FinishedAt = (DateTimeOffset?)null,
                ReceivedAt = (DateTimeOffset?)null,
                WorkLate = (bool?)null,
                SyncLate = (bool?)null,
                LateReason = (string?)null
            }
            : Decode<JsonElement>(task.Timing);
    }

    private async Task<CrewTaskScope> ResolveCrewScopeAsync(Guid project, CrewTaskRouteSnapshot route, CrewTaskDraftInput input,
        CancellationToken ct, DateTimeOffset? checkedAt = null)
    {
        var sections = route.Sections.Select(s => s.RoadSectionVersionId).ToArray();
        if (input.DefectIds.Length != 0)
        {
            var ids = input.DefectIds.Order().ToArray();
            var measuring = input.Kind == "MEASURE";
            Dictionary<Guid, Defect> rows;
            if (measuring)
            {
                var eligible = await ReadMeasurementDefectsAsync(project, route, ids, checkedAt ?? clock.GetUtcNow(), null, ct);
                if (eligible.Issues.Length != 0) throw new CrewTaskValidation(422, "invalid_scope", eligible.Issues);
                rows = eligible.Rows;
            }
            else
            {
                rows = await db.Defects.AsNoTracking().Where(d => d.ProjectId == project && ids.Contains(d.Id) &&
                        d.RoadSectionVersionId.HasValue && sections.Contains(d.RoadSectionVersionId.Value) &&
                        (d.Status == DefectStatus.Open || d.Status == DefectStatus.Verified)).ToDictionaryAsync(d => d.Id, ct);
                if (rows.Count != ids.Length || rows.Values.Any(row => CrewMeasurementScopeReader.Point(row) is null))
                    Deny(422, "invalid_scope");
            }

            var photos = await ReadScopedDefectEvidenceAsync(project, route, ids, measuring, ct);
            var defects = ids.Select(id =>
            {
                var row = rows[id];
                return new CrewTaskDefect(id, row.DefectTypeCode, CrewMeasurementScopeReader.Point(row)!,
                    photos[id].Select(p => p.FileId).Distinct().Order().ToArray(), row.Severity.ToString().ToUpperInvariant());
            }).ToArray();
            var stamp = measuring ? defects.Select(d => new CrewMeasurementDefectStamp(
                d.DefectId, rows[d.DefectId].RoadSectionVersionId!.Value, rows[d.DefectId].Status, d.Code, d.Point,
                d.Severity, d.PhotoFileIds)).ToArray() : null;
            return new(defects, [], photos.SelectMany(group => group).DistinctBy(e => e.FileId).ToArray(), stamp);
        }

        var evidence = new List<CrewTaskEvidence>();
        var targets = new List<CrewTaskTarget>();
        var centerline = route.Centerline.Select(p => new CrewResultCoordinate(p[1], p[0])).ToArray();
        foreach (var target in input.VerificationTargets)
        {
            if (target.SourceResultId is Guid source && source != Guid.Empty && target.CaseId is null && target.ReportId is null)
            {
                var previous = await ReadCrewVerificationSourceAsync(project, route.RouteId, source, target.PointId, ct);
                if (!CrewResultRules.WithinPinnedRoute(new(previous.Target.Point.Latitude, previous.Target.Point.Longitude,
                    previous.Target.Point.AccuracyMeters), centerline)) Deny(422, "invalid_scope");
                targets.Add(previous.Target);
                evidence.AddRange(previous.Evidence);
                continue;
            }

            if (target.CaseId is not Guid caseId || target.ReportId is not Guid reportId || target.SourceResultId.HasValue)
                throw new Denied(422, "invalid_scope");
            var anchor = await ReadReporterPointAsync(project, sections, caseId, reportId, target.PointId, ct);
            if (!CrewResultRules.WithinPinnedRoute(new(anchor.Target.Point.Latitude, anchor.Target.Point.Longitude,
                    anchor.Target.Point.AccuracyMeters), centerline)) Deny(422, "invalid_scope");
            targets.Add(anchor.Target);
            evidence.AddRange(anchor.Evidence);
        }

        return new([], targets.ToArray(), evidence.DistinctBy(e => e.FileId).ToArray());
    }
}
