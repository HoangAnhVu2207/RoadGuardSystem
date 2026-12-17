using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class NormalPlanRevisionRow
    {
        public string GeometryVersion { get; set; } = "";
        public string FastTrackResultIds { get; set; } = "[]";
        public string ScopeSnapshot { get; set; } = "";
        public string State { get; set; } = "";
    }

    private sealed class NormalPlanItemRow
    {
        public Guid DefectId { get; set; }
        public Guid RoadSectionVersionId { get; set; }
        public string Method { get; set; } = "";
        public string CheckIds { get; set; } = "[]";
        public string? Decision { get; set; }
        public NormalPlanItemInput View => new(DefectId, Method, true, Decode<string[]>(CheckIds));
    }

    private sealed class NormalPlanComment
    {
        public Guid PlanRevisionId { get; set; }
        public Guid DefectId { get; set; }
        public string Reason { get; set; } = "";
    }

    private async Task<CrewTaskResponse> ReadNormalPlansAsync(CrewTaskCommand command, CancellationToken ct)
    {
        var project = command.ProjectId!.Value;
        if (command.Action == CrewTaskAction.ListNormalPackages)
        {
            var input = (NormalPlanListQuery)command.Input!;
            Guid after = default;
            if (input.Limit is < 1 or > 100 || input.Cursor is not null &&
                (!Guid.TryParseExact(input.Cursor, "D", out after) || after == Guid.Empty))
                Deny(400, "bad_request");
            var rows = NormalPackagesQuery(project);
            if (input.Cursor is not null) rows = rows.Where(p => p.Id.CompareTo(after) > 0);
            var page = await rows.OrderBy(p => p.Id).Take(input.Limit + 1).ToArrayAsync(ct);
            var codes = await DisplayCodes.MapAsync(db, "PACKAGE", page.Take(input.Limit).Select(p => p.Id), ct);
            return new(200, Value: new
            {
                Items = page.Take(input.Limit).Select(p => NormalPlanHead(p, codes.GetValueOrDefault(p.Id))).ToArray(),
                NextCursor = page.Length > input.Limit ? page[input.Limit - 1].Id.ToString("D") : null
            });
        }

        var package = await LoadNormalPackageAsync(project, command.TaskId!.Value, ct);
        var revision = await ReadNormalPlanRevisionAsync(package, ct);
        var items = await ReadNormalPlanItemsAsync(package, ct);
        var comments = await db.Database.SqlQuery<NormalPlanComment>($"""
            SELECT item.RevisionId AS PlanRevisionId, item.DefectId, item.Reason
            FROM dbo.NormalRepairPlanItems item JOIN dbo.NormalRepairPlanRevisions revision ON item.RevisionId=revision.Id
            WHERE item.PackageId={package.Id} AND item.Decision='RETURN'
            ORDER BY revision.SubmittedAt, revision.Id, item.DefectId OFFSET 0 ROWS
            """).ToArrayAsync(ct);
        var scope = Decode<CrewTaskScope>(revision.ScopeSnapshot);
        var fastTrackIds = Decode<Guid[]>(revision.FastTrackResultIds);
        var fastTrack = await ReadNormalFastTrackAsync(project, package.RouteId, fastTrackIds, ct);
        var fastTrackSummary = fastTrack.Select(row => new
        {
            ResultId = row.Id,
            row.State,
            row.DefectId,
            Point = Decode<CrewReviewEvidence>(row.ResultJson).Point,
            EvidenceRefs = Decode<CrewReviewEvidence>(row.ResultJson).EvidenceRefs ?? []
        }).ToArray();
        return new(200, Value: new
        {
            package.RouteId,
            Items = items.Select(item => item.View),
            FastTrackResultIds = fastTrackIds,
            PackageId = package.Id,
            PackageCode = await DisplayCodes.GetAsync(db, "PACKAGE", package.Id, ct),
            PlanRevisionId = package.CurrentRevisionId,
            package.State,
            Version = package.Tag,
            Kind = NormalPackageKind(package),
            CanConfirm = command.Role == UserRoleCode.Supervisor && package.FastTrackOnly && package.State == "SUBMITTED" &&
                fastTrack.Length == fastTrackIds.Length,
            package.ClosedAt,
            package.ClosedBy,
            Withdrawal = package.State == "WITHDRAWN" ? await db.Database.SqlQuery<NormalWithdrawal>($"""
                SELECT ActorId,WithdrawnAt,Reason FROM dbo.NormalRepairWithdrawals WHERE PackageId={package.Id}
                """).SingleAsync(ct) : null,
            scope.Defects,
            FastTrackSummary = fastTrackSummary,
            Comments = comments,
            EvidenceRefs = scope.Evidence.Concat(fastTrackSummary.SelectMany(row => row.EvidenceRefs)).Distinct().ToArray()
        }, Version: package.Tag);
    }

    private Task<CrewTaskResponse> WriteNormalPlanAsync(CrewTaskCommand command, DateTimeOffset now, CancellationToken ct) =>
        command.Action switch
        {
            CrewTaskAction.SubmitNormalPackage => SubmitNormalPlanAsync(command, (NormalPlanSubmitInput)command.Input!, now, ct),
            CrewTaskAction.WithdrawNormalPackage => WithdrawNormalAsync(command, (NormalWithdrawalInput)command.Input!, now, ct),
            CrewTaskAction.LinkNormalRecurrence => LinkNormalRecurrenceAsync(command, (NormalRecurrenceInput)command.Input!, now, ct),
            CrewTaskAction.DecideNormalPackage => DecideNormalPlanAsync(command, (NormalPlanDecisionInput)command.Input!, ct),
            CrewTaskAction.DispatchNormalPackage => DispatchNormalPlanAsync(command, (NormalPlanDispatchInput)command.Input!, now, ct),
            _ => throw new InvalidOperationException("Unsupported NORMAL plan action.")
        };

    private async Task<CrewTaskResponse> SubmitNormalPlanAsync(CrewTaskCommand command, NormalPlanSubmitInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        if (input.RouteId == Guid.Empty || input.PreviousRevisionId == Guid.Empty || input.Items is null ||
            input.FastTrackResultIds is null || input.FastTrackResultIds.Contains(Guid.Empty) ||
            (input.Items.Length == 0 && (input.FastTrackResultIds.Length == 0 || input.PreviousRevisionId.HasValue)) ||
            input.FastTrackResultIds.Distinct().Count() != input.FastTrackResultIds.Length ||
            input.Items.Any(item => item is null || item.DefectId == Guid.Empty || !item.Feasible ||
                string.IsNullOrWhiteSpace(item.Method) || item.Method.Length > 2000 ||
                item.CheckIds is not { Length: > 0 } || item.CheckIds.Any(string.IsNullOrWhiteSpace) ||
                item.CheckIds.Select(check => check.Trim()).Distinct(StringComparer.Ordinal).Count() != item.CheckIds.Length) ||
            input.Items.Select(item => item.DefectId).Distinct().Count() != input.Items.Length)
            Deny(422, "plan_invalid");

        var project = command.ProjectId!.Value;
        if (!await db.Projects.AnyAsync(p => p.Id == project && p.Status == ProjectStatus.Active, ct))
            Deny(422, "invalid_scope");

        var items = input.Items.Select(item => item with
        {
            Method = item.Method.Trim(),
            CheckIds = item.CheckIds.Select(check => check.Trim()).ToArray()
        }).OrderBy(item => item.DefectId).ToArray();
        var defects = items.Select(item => item.DefectId).ToArray();
        NormalPackageRow? existing = null;
        if (input.PreviousRevisionId is Guid previousRevisionId)
        {
            var packageId = await db.Database.SqlQuery<Guid?>($"""
                SELECT p.Id AS [Value] FROM dbo.NormalRepairPlanRevisions r
                JOIN dbo.NormalRepairPackages p ON r.PackageId=p.Id
                WHERE p.ProjectId={project} AND r.Id={previousRevisionId}
                """).SingleOrDefaultAsync(ct);
            if (!packageId.HasValue) Deny(409, "plan_revision_conflict");
            existing = await LoadNormalPackageAsync(project, packageId.Value, ct);
            if (existing.CurrentRevisionId != previousRevisionId || existing.State != "RETURNED")
                Deny(409, "plan_revision_conflict");
            if (existing.RouteId != input.RouteId ||
                !defects.ToHashSet().SetEquals((await ReadNormalPlanItemsAsync(existing, ct)).Select(item => item.DefectId)))
                Deny(422, "plan_invalid");
        }

        var route = await CrewTaskRouteResolver.ReadAsync(db, project, input.RouteId, ct);
        if (route is { SourceCurrent: false }) Deny(409, "geometry_version_mismatch");
        if (route is null) Deny(422, "plan_invalid");
        var fastTrackOnly = defects.Length == 0;
        var anchors = fastTrackOnly ? new Dictionary<Guid, Defect>() :
            await ReadNormalPlanAnchorsAsync(project, route, defects, "plan_invalid", 422, ct);
        var obligations = fastTrackOnly ? [] : await ReadNormalPlanObligationsAsync(project, route, anchors, ct);
        if (!fastTrackOnly) await RequireNormalDefectsAvailableAsync(project, defects, existing?.Id, ct);
        var fastTrackIds = input.FastTrackResultIds.Order().ToArray();
        await RequireNormalFastTrackAsync(project, route.RouteId, fastTrackIds, defects, existing?.Id, ct);
        var scope = fastTrackOnly ? new CrewTaskScope([], [], []) : await ResolveNormalPlanScopeAsync(project, route, defects, now, ct);
        var package = existing ?? new NormalPackageRow
        {
            Id = Guid.NewGuid(),
            ProjectId = project,
            RouteId = route.RouteId,
            CreatedAt = now,
            FastTrackOnly = fastTrackOnly
        };
        var revision = Guid.NewGuid();
        if (existing is null)
        {
            if (fastTrackOnly)
            {
                if (!await db.Database.SqlQueryRaw<bool>("""
                    SELECT CAST(CASE WHEN COL_LENGTH(N'dbo.NormalRepairPackages',N'FastTrackOnly') IS NOT NULL
                        THEN 1 ELSE 0 END AS bit) AS [Value]
                    """).SingleAsync(ct)) Deny(503, "service_unavailable");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dbo.NormalRepairPackages (Id,ProjectId,RouteId,State,CreatedAt,FastTrackOnly)
                    VALUES ({package.Id},{project},{route.RouteId},'SUBMITTED',{now},1)
                    """, ct);
            }
            else
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dbo.NormalRepairPackages (Id,ProjectId,RouteId,State,CreatedAt)
                    VALUES ({package.Id},{project},{route.RouteId},'SUBMITTED',{now})
                    """, ct);
            package.Version = 1;
        }
        else
        {
            await RequireNormalObligationLinksAsync(package.Id, obligations, ct);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.NormalRepairPlanRevisions (Id,PackageId,PreviousRevisionId,State,GeometryVersion,
                FastTrackResultIds,ScopeSnapshot,SubmittedBy,SubmittedAt)
            VALUES ({revision},{package.Id},{input.PreviousRevisionId},'SUBMITTED',{route.GeometryVersion},
                {JsonSerializer.Serialize(fastTrackIds, Json)},{JsonSerializer.Serialize(scope, Json)},{command.ActorId},{now})
            """, ct);
        foreach (var item in items)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.NormalRepairPlanItems (RevisionId,PackageId,DefectId,RoadSectionVersionId,Method,CheckIds)
                VALUES ({revision},{package.Id},{item.DefectId},{anchors[item.DefectId].RoadSectionVersionId},
                    {item.Method},{JsonSerializer.Serialize(item.CheckIds, Json)})
                """, ct);
            if (existing is null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({project},{item.DefectId},{package.Id})
                    """, ct);
        }
        if (existing is null)
        {
            foreach (var obligation in obligations)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO dbo.NormalRepairObligationLinks (ObligationId,PackageId,DefectId)
                    VALUES ({obligation.Id},{package.Id},{obligation.DefectId})
                    """, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={revision}
                WHERE ProjectId={project} AND Id={package.Id} AND CurrentRevisionId IS NULL
                """, ct);
        }
        else
        {
            await UpdateNormalPackageAsync(package, revision, "SUBMITTED", null, ct);
        }
        package.CurrentRevisionId = revision;
        package.State = "SUBMITTED";
        return new(201, Value: new
        {
            package.RouteId,
            Items = items,
            FastTrackResultIds = fastTrackIds,
            PackageId = package.Id,
            PlanRevisionId = revision,
            package.State,
            Kind = NormalPackageKind(package),
            Version = package.Tag
        }, Version: package.Tag, ResourceId: package.Id);
    }

    private async Task<CrewTaskResponse> DecideNormalPlanAsync(CrewTaskCommand command, NormalPlanDecisionInput input,
        CancellationToken ct)
    {
        var package = await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
        RequireCrewVersion(command, package.Tag);
        if (package.FastTrackOnly || package.CurrentRevisionId != input.PlanRevisionId || package.State != "SUBMITTED")
            Deny(409, "plan_revision_conflict");
        var items = await ReadNormalPlanItemsAsync(package, ct);
        if (input.Items is null || input.Items.Length != items.Length ||
            input.Items.Any(item => item is null || item.Decision is not ("PASS" or "RETURN") ||
                item.Decision == "PASS" && item.Reason is not null || item.Reason is { Length: > 2000 }) ||
            !items.Select(item => item.DefectId).ToHashSet().SetEquals(input.Items.Select(item => item.DefectId)))
            Deny(422, "plan_invalid");
        if (input.Items.Any(item => item.Decision == "RETURN" && string.IsNullOrWhiteSpace(item.Reason)))
            Deny(422, "reason_required");
        foreach (var item in input.Items.OrderBy(i => i.DefectId))
        {
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.NormalRepairPlanItems SET Decision={item.Decision}, Reason={item.Reason?.Trim()}
                WHERE PackageId={package.Id} AND RevisionId={package.CurrentRevisionId} AND DefectId={item.DefectId}
                    AND Decision IS NULL
                """, ct) != 1) Deny(409, "plan_revision_conflict");
        }
        var state = input.Items.Any(item => item.Decision == "RETURN") ? "RETURNED" : "APPROVED";
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPlanRevisions SET State={state}
            WHERE PackageId={package.Id} AND Id={package.CurrentRevisionId} AND State='SUBMITTED'
            """, ct) != 1) Deny(409, "plan_revision_conflict");
        await UpdateNormalPackageAsync(package, package.CurrentRevisionId, state, null, ct);
        return new(200, Value: NormalPlanHead(package), Version: package.Tag, ResourceId: package.Id);
    }

    private async Task UpdateNormalPackageAsync(NormalPackageRow package, Guid revision, string state, Guid? taskId,
        CancellationToken ct)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={revision}, State={state}, TaskId={taskId}, [Version]=[Version]+1
            WHERE ProjectId={package.ProjectId} AND Id={package.Id} AND CurrentRevisionId={package.CurrentRevisionId}
                AND [Version]={package.Version} AND State={package.State}
            """, ct) != 1) Deny(412, "concurrency_conflict");
        package.Version++;
        package.State = state;
        package.CurrentRevisionId = revision;
        package.TaskId = taskId;
    }

    private Task<NormalPlanRevisionRow> ReadNormalPlanRevisionAsync(NormalPackageRow package, CancellationToken ct) =>
        db.Database.SqlQuery<NormalPlanRevisionRow>($"""
            SELECT GeometryVersion, FastTrackResultIds, ScopeSnapshot, State FROM dbo.NormalRepairPlanRevisions
            WHERE PackageId={package.Id} AND Id={package.CurrentRevisionId}
            """).SingleAsync(ct);

    private Task<NormalPlanItemRow[]> ReadNormalPlanItemsAsync(NormalPackageRow package, CancellationToken ct) =>
        db.Database.SqlQuery<NormalPlanItemRow>($"""
            SELECT DefectId, RoadSectionVersionId, Method, CheckIds, Decision FROM dbo.NormalRepairPlanItems
            WHERE PackageId={package.Id} AND RevisionId={package.CurrentRevisionId}
            """).OrderBy(item => item.DefectId).ToArrayAsync(ct);

    private async Task<CrewReviewRow[]> ReadNormalFastTrackAsync(Guid project, Guid route, Guid[] resultIds, CancellationToken ct)
    {
        if (resultIds.Length == 0) return [];
        await RequireCrewResultSchemaAsync(ct);
        return await db.Database.SqlQuery<CrewReviewRow>($"""
            SELECT r.Id,r.DefectId,r.PointId,r.Kind,r.State,r.Severity,r.ResultJson,r.[Version]
            FROM dbo.CrewTaskResults r JOIN dbo.CrewTasks t ON t.Id=r.TaskId AND t.ProjectId=r.ProjectId
            WHERE r.ProjectId={project} AND t.RouteId={route} AND r.Kind='FAST_TRACK' AND r.State='ACCEPTED'
            """).Where(row => resultIds.Contains(row.Id)).OrderBy(row => row.Id).ToArrayAsync(ct);
    }

    private async Task<CrewReviewRow[]> RequireNormalFastTrackAsync(Guid project, Guid route, Guid[] resultIds,
        Guid[] normalDefectIds, Guid? packageId, CancellationToken ct)
    {
        if (resultIds.Length == 0 && normalDefectIds.Length == 0) return [];
        await RequireCrewResultSchemaAsync(ct);
        if (resultIds.Length > 0)
        {
            var locked = await db.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM dbo.CrewTaskResults WITH (UPDLOCK,HOLDLOCK) WHERE ProjectId={project}
                """).Where(id => resultIds.Contains(id)).OrderBy(id => id).ToArrayAsync(ct);
            if (locked.Length != resultIds.Length) Deny(409, "result_not_ready");
        }

        var results = await ReadNormalFastTrackAsync(project, route, resultIds, ct);
        var links = await ReporterVerificationPoint.IsAvailableAsync(db, ct)
            ? db.Set<PointDefectLink>().Where(link => link.ProjectId == project && link.EndedAt == null)
            : null;
        var mappedRows = links is null || resultIds.Length == 0 ? [] :
            await links.Where(link => resultIds.Contains(link.ResultId))
                .Select(link => new NormalFastTrackDefect(link.ResultId, link.DefectId)).Distinct().ToArrayAsync(ct);
        if (mappedRows.Select(row => row.Id).Distinct().Count() != mappedRows.Length)
            Deny(409, "result_not_ready");
        var mapped = mappedRows.ToDictionary(row => row.Id, row => row.DefectId);
        var defects = results.Select(row => mapped.TryGetValue(row.Id, out var id) ? id : row.DefectId)
            .OfType<Guid>().ToArray();
        if (results.Length != resultIds.Length || defects.Distinct().Count() != defects.Length ||
            defects.Intersect(normalDefectIds).Any())
            Deny(409, "result_not_ready");

        var used = db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT TRY_CONVERT(uniqueidentifier,j.[value]) AS [Value]
            FROM dbo.NormalRepairPackages p
            JOIN dbo.NormalRepairPlanRevisions r ON r.Id=p.CurrentRevisionId AND r.PackageId=p.Id
            CROSS APPLY OPENJSON(r.FastTrackResultIds) j
            WHERE p.ProjectId={project} AND p.State NOT IN ('WITHDRAWN','RETURNED')
                AND ({packageId} IS NULL OR p.Id<>{packageId})
                AND TRY_CONVERT(uniqueidentifier,j.[value]) IS NOT NULL
            """);
        if (resultIds.Length > 0 && await used.AnyAsync(id => resultIds.Contains(id), ct))
            Deny(409, "result_not_ready");

        var requestedDefects = defects.Concat(normalDefectIds).Distinct().ToArray();
        if (requestedDefects.Length == 0) return results;
        var existingResults = db.Database.SqlQuery<NormalFastTrackDefect>($"""
            SELECT r.Id, r.DefectId FROM dbo.CrewTaskResults r WHERE r.ProjectId={project} AND r.DefectId IS NOT NULL
            """).Where(r => used.Contains(r.Id) && requestedDefects.Contains(r.DefectId));
        if (links is null ? await existingResults.AnyAsync(ct) :
            await existingResults.AnyAsync(r => !links.Any(link => link.ResultId == r.Id), ct) ||
            await links.AnyAsync(link => requestedDefects.Contains(link.DefectId) && used.Contains(link.ResultId), ct))
            Deny(409, "result_not_ready");

        if (defects.Length > 0 && await db.Database.SqlQuery<Guid>($"""
            SELECT claim.DefectId AS [Value] FROM dbo.NormalRepairClaims claim
            JOIN dbo.NormalRepairPackages p ON p.Id=claim.PackageId AND p.ProjectId=claim.ProjectId
            WHERE claim.ProjectId={project} AND ({packageId} IS NULL OR p.Id<>{packageId})
                AND (claim.ReleasedAt IS NULL OR p.State='CLOSED')
            """).AnyAsync(defectId => defects.Contains(defectId), ct))
            Deny(409, "result_not_ready");
        return results;
    }

    private sealed record NormalFastTrackDefect(Guid Id, Guid DefectId);

    private async Task<CrewTaskScope> ResolveNormalPlanScopeAsync(Guid project, CrewTaskRouteSnapshot route,
        Guid[] defectIds, DateTimeOffset now, CancellationToken ct)
    {
        var scope = await ResolveCrewScopeAsync(project, route, new CrewTaskDraftInput("NORMAL", route.RouteId, defectIds, [], now), ct);
        var frames = new List<AcceptedAiFrame>();
        foreach (var section in route.Sections.Select(section => section.RoadSectionVersionId).Distinct())
            frames.AddRange((await CandidateDecisionRepository.AcceptedMissionFramesAsync(db, project, section, ct))
                .Where(frame => defectIds.Contains(frame.DefectId)));
        var grouped = frames.ToLookup(frame => frame.DefectId);
        var fastTrack = await NormalFastTrackSources.ReadAsync(db, project, route.RouteId, defectIds, ct);
        var fastTrackByDefect = fastTrack.ToLookup(source => source.DefectId);
        return scope with
        {
            Defects = scope.Defects.Select(defect => defect with
            {
                PhotoFileIds = defect.PhotoFileIds.Concat(grouped[defect.DefectId].Select(frame => frame.FrameFileId))
                        .Concat(fastTrackByDefect[defect.DefectId].Select(source => source.FileId)).Distinct().Order().ToArray()
            }).OrderBy(defect => defect.DefectId).ToArray(),
            Evidence = scope.Evidence.Concat(frames.Select(frame => new CrewTaskEvidence(frame.FrameFileId, frame.SourceId)))
                .Concat(fastTrack.Select(source => new CrewTaskEvidence(source.FileId, source.SourceId)))
                .Distinct().OrderBy(e => e.SourceId).ThenBy(e => e.FileId).ToArray()
        };
    }

    private static object NormalPlanHead(NormalPackageRow package, string? packageCode = null) => new
    {
        PackageCode = packageCode,
        PackageId = package.Id,
        PlanRevisionId = package.CurrentRevisionId,
        package.State,
        Kind = NormalPackageKind(package),
        Version = package.Tag
    };

    private static string NormalPackageKind(NormalPackageRow package) =>
        package.FastTrackOnly ? "FAST_TRACK_ONLY" : "NORMAL";
}
