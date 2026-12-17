using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Defects;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Defects;

public sealed partial class DefectWorkflowRepository
{
    private sealed record DefectPackagePair(Guid DefectId, Guid PackageId);
    private sealed record RecurrenceRow(Guid NewDefectId, Guid PreviousDefectId, Guid PackageId, Guid PriorAttemptId);
    private sealed record Snapshot(RouteInventory Inventory, B4FieldSource[] Fields);

    private static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private Task<T> GuardedRead<T>(Func<CancellationToken, Task> guard, Func<Task<T>> read, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            await guard(token);
            var value = await read();
            await transaction.CommitAsync(token);
            return value;
        });

    public Task<RouteInventory> InventoryAsync(Guid project, Guid route, Func<CancellationToken, Task> guard, CancellationToken token)
        => GuardedRead(guard, async () => (await SnapshotAsync(project, route, token)).Inventory, token);

    // W14 and W15 deliberately hash the entire route, including reviewed points without a defect.
    private async Task<Snapshot> SnapshotAsync(Guid project, Guid route, CancellationToken token)
    {
        var mapping = await CrewTaskRouteResolver.ReadAsync(db, project, route, token)
            ?? throw new CaseWorkflowException(404, "not_found");
        var sections = mapping.Sections.Select(s => s.RoadSectionVersionId).Distinct().ToArray();
        var fields = (await B4FieldSources.ReadAsync(db, project, [], token))
            .Where(f => f.RouteId == route && sections.Contains(f.RoadSectionVersionId))
            .OrderBy(f => f.SourceId).ToArray();
        var defects = await db.Defects.AsNoTracking().Where(d => d.ProjectId == project && d.RoadSectionVersionId.HasValue &&
                sections.Contains(d.RoadSectionVersionId.Value) && d.DefectTypeCode != "REPAIR_PATCH" && (d.Status == DefectStatus.Verified ||
                d.Status == DefectStatus.Resolved || d.Status == DefectStatus.Closed))
            .OrderBy(d => d.Id).Select(d => new { Defect = d, Version = EF.Property<byte[]>(d, "RowVersion") }).ToArrayAsync(token);
        var ids = defects.Select(d => d.Defect.Id).ToArray();
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var activeCodes = await CrewMeasurementScopeReader.ActiveCodesAsync(db, token);
        var pendingReview = await CrewMeasurementScopeReader.PendingReviewAsync(db, project, ids, token);
        var dates = await db.AuditLogs.AsNoTracking().Where(a => ids.Contains(a.EntityId) && a.EntityType == "Defect" &&
                (a.EventType == "defect_verified" || a.EventType == "defect_verified_field"))
            .GroupBy(a => a.EntityId).Select(g => new { Id = g.Key, At = g.Min(a => a.OccurredAtUtc) })
            .ToDictionaryAsync(a => a.Id, a => a.At, token);
        var frames = await CandidateDecisionRepository.AcceptedMissionFramesAsync(db, project, sections, token);
        var fieldGroups = fields.Where(f => f.BlockedReason is null && f.DefectId.HasValue).ToLookup(f => f.DefectId!.Value);
        var frameGroups = frames.OrderBy(f => f.SourceId).ToLookup(f => f.DefectId);
        var fastTrackGroups = (await NormalFastTrackSources.ReadAsync(db, project, route, ids, token)).ToLookup(source => source.DefectId);
        var hasNormal = await NormalRepairSchema.IsAvailableAsync(db, token);
        var closed = hasNormal ? await db.Database.SqlQuery<DefectPackagePair>($"""
            SELECT c.DefectId,c.PackageId FROM dbo.NormalRepairClaims c
            JOIN dbo.NormalRepairPackages p ON p.Id=c.PackageId AND p.ProjectId=c.ProjectId
            WHERE p.ProjectId={project} AND p.State='CLOSED' AND c.ReleasedAt=p.ClosedAt
            """).ToDictionaryAsync(c => c.DefectId, c => c.PackageId, token) : [];
        var recurrences = hasNormal && await NormalRepairSchema.HasFollowUpAsync(db, token)
            ? await db.Database.SqlQuery<RecurrenceRow>($"""
                SELECT r.NewDefectId,r.PreviousDefectId,r.PackageId,r.PriorAttemptId FROM dbo.NormalRepairRecurrences r
                JOIN dbo.NormalRepairPackages p ON p.Id=r.PackageId WHERE p.ProjectId={project}
                """).ToDictionaryAsync(r => r.NewDefectId, token) : [];
        var rows = new List<RouteDefectRow>();
        foreach (var record in defects)
        {
            var d = record.Defect;
            var linked = fieldGroups[d.Id];
            var accepted = frameGroups[d.Id];
            var refs = linked.SelectMany(f => f.Evidence.Select(e => new SourceFilePair(f.SourceId, e.FileId)))
                .Concat(accepted.Select(a => new SourceFilePair(a.SourceId, a.FrameFileId)))
                .Concat(fastTrackGroups[d.Id].Select(source => new SourceFilePair(source.SourceId, source.FileId)))
                .Distinct().OrderBy(e => e.SourceId).ThenBy(e => e.FileId).ToArray();
            var location = GroundPoint(d, linked, accepted);
            var prior = recurrences.GetValueOrDefault(d.Id);
            Guid? acceptedPackageId = closed.TryGetValue(d.Id, out var packageId) ? packageId : null;
            var version = Digest(new
            {
                record.Version,
                refs,
                location,
                prior,
                acceptedPackageId,
                links = linked.Select(f => f.Version),
                frames = accepted.Select(f => f.RowVersion)
            });
            var confirmed = dates.TryGetValue(d.Id, out var auditDate) ? auditDate : d.ReportedAt;
            rows.Add(new(d.Id, d.DefectTypeCode, d.Severity, d.Status, confirmed, location,
                refs.Select(x => x.SourceId).Distinct().ToArray(), refs, version,
                acceptedPackageId, prior?.PreviousDefectId, prior?.PackageId, prior?.PriorAttemptId,
                CrewMeasurementScopeReader.BlockReason(d, mapping, now, activeCodes, pendingReview)));
        }
        var etag = Digest(new { project, route, mapping.GeometryVersion, sections, fields, rows });
        return new(new(etag, rows.ToArray(), mapping.GeometryVersion), fields);
    }

    private static RouteDefectLocation? GroundPoint(Defect defect, IEnumerable<B4FieldSource> fields,
        IEnumerable<AcceptedAiFrame> frames)
    {
        if (defect.Geometry is Point { IsEmpty: false } point &&
            Wgs84DisplayProjection.Coordinates(point.Coordinate, point.SRID) is { } gps)
        {
            var anchor = fields.FirstOrDefault(f => Math.Abs((double)f.Longitude - gps[0]) < 1e-7 &&
                Math.Abs((double)f.Latitude - gps[1]) < 1e-7);
            return anchor is null ? new((decimal)gps[1], (decimal)gps[0], null) :
                new(anchor.Latitude, anchor.Longitude, anchor.AccuracyMeters);
        }
        if (frames.FirstOrDefault(f => f.IsOrigin) is { Latitude: decimal lat, Longitude: decimal lon } frame)
            return new(lat, lon, frame.AccuracyMeters);
        if (fields.FirstOrDefault() is { } field) return new(field.Latitude, field.Longitude, field.AccuracyMeters);
        return null;
    }

    public async Task<PointDecisionReceipt> DecideSourcesAsync(PointSourceCommand command, CancellationToken token)
    {
        var current = await SnapshotAsync(command.Project, command.Route, token);
        if (current.Inventory.Version != command.Expected) throw new CaseWorkflowException(412, "concurrency_conflict");
        var selected = current.Fields.Where(f => command.SourceIds.Contains(f.SourceId)).ToArray();
        if (selected.Length != command.SourceIds.Length || selected.Any(f => f.Outcome != "CONFIRMED" ||
                f.BlockedReason is not null || f.ResultId == Guid.Empty ||
                !f.Evidence.Any(e => command.Evidence.Contains(e.FileId))) ||
            command.Evidence.Except(selected.SelectMany(f => f.Evidence.Select(e => e.FileId))).Any())
            throw Conflict();
        var reports = selected.Select(f => f.ReportId).Distinct().Order().ToArray();
        var cases = selected.Select(f => f.CaseId).Distinct().ToArray();
        var points = selected.Select(f => f.PointId).ToArray();
        var incidents = await db.IncidentCases.Where(c => cases.Contains(c.Id) && c.ProjectId == command.Project)
            .OrderBy(c => c.Id).ToArrayAsync(token);
        if (incidents.Length != cases.Length || incidents.Any(c => c.Status is IncidentCaseStatus.Concluded or IncidentCaseStatus.Linked) ||
            await db.Set<HuyDefectSourceLink>().AnyAsync(l => l.ReportSourceId.HasValue &&
                reports.Contains(l.ReportSourceId.Value) && l.EndedAt == null, token))
            throw Conflict();
        var active = await db.Set<PointDefectLink>().Where(l => points.Contains(l.PointId) && l.EndedAt == null).ToArrayAsync(token);
        if (active.Length != selected.Count(f => f.DefectId.HasValue) ||
            command.Action == "CREATE" && active.Length != 0 ||
            command.Action == "SPLIT" && active.Length != points.Length ||
            active.Any(l => l.DefectId == command.Target)) throw Conflict();

        var previous = active.Select(l => l.DefectId).Distinct().ToArray();
        // SERIALIZABLE holds this range until the source transition and receipt commit.
        if (previous.Length > 0 && (await db.RepairItems.AnyAsync(item => previous.Contains(item.DefectId) &&
                (item.StartedAt.HasValue || item.CurrentExecutionStartId.HasValue || item.State == RepairItemState.InProgress ||
                    item.CurrentAttemptId.HasValue || item.EffectiveDecisionId.HasValue), token) ||
            await db.Set<HuyPublicationDefect>().AnyAsync(p => previous.Contains(p.DefectId), token) ||
            current.Inventory.Rows.Any(d => previous.Contains(d.Id) && d.Status != DefectStatus.Verified) ||
            (await NormalRepairSchema.IsAvailableAsync(db, token) &&
                await NormalRepairDefectClaims.LockActiveOrClosed(db, command.Project)
                    .AnyAsync(claim => previous.Contains(claim.DefectId), token))))
            throw Conflict();

        var now = DateTimeOffset.UtcNow;
        var defectId = command.Target ?? Guid.NewGuid();
        if (command.Target.HasValue)
        {
            if (!current.Inventory.Rows.Any(d => d.Id == defectId)) throw Conflict();
            if (await NormalRepairDefectClaims.IsClosedAsync(db, command.Project, defectId, token) ||
                await ReporterRepairProgress.HasAcceptedRepairAsync(db, command.Project, defectId, token))
                throw new CaseWorkflowException(409, "repaired_defect_requires_recurrence_review");
        }
        else
        {
            if (!await db.DefectTypes.AnyAsync(t => t.Code == command.Type && t.IsActive, token))
                throw new CaseWorkflowException(422, "validation_error");
            var anchor = selected[0];
            var srid = await db.Projects.Where(p => p.Id == command.Project).Select(p => p.EngineeringUtmSrid).SingleAsync(token);
            var coordinate = srid.HasValue ? Wgs84MetricProjection.Project((double)anchor.Longitude,
                (double)anchor.Latitude, srid.Value) : null;
            var point = coordinate is null ? null : new Point(coordinate) { SRID = srid!.Value };
            db.Defects.Add(Defect.CreateFromFieldObservation(defectId, command.Project, anchor.RoadSectionVersionId,
                command.Type!, command.Severity, point, now, DefectStatus.Verified));
            db.DefectVerificationLogs.Add(DefectVerificationLog.Create(Guid.NewGuid(), defectId, null,
                DefectVerificationAction.Confirm, null, JsonSerializer.Serialize(new { command.SourceIds, command.Evidence }),
                null, null, command.Actor, command.Reason));
        }
        foreach (var link in active) link.EndedAt = now;
        if (active.Length > 0) await db.SaveChangesAsync(token);
        foreach (var source in selected)
        {
            db.Add(new PointDefectLink
            {
                Id = Guid.NewGuid(),
                ActorId = command.Actor,
                ProjectId = command.Project,
                RouteId = command.Route,
                CaseId = source.CaseId,
                ReportId = source.ReportId,
                PointId = source.PointId,
                ResultId = source.ResultId,
                DefectId = defectId,
                Action = command.Action,
                Reason = command.Reason,
                CreatedAt = now,
                SourceVersion = source.Version,
                EvidenceFileIdsJson = JsonSerializer.Serialize(command.Evidence.Intersect(source.Evidence.Select(e => e.FileId)))
            });
        }
        foreach (var incident in incidents) db.Entry(incident).Property<long>("Revision").CurrentValue++;
        Audit(command.Actor, defectId, "point_source_decided", command.Reason, command.Correlation);
        await db.SaveChangesAsync(token);
        var refreshed = await SnapshotAsync(command.Project, command.Route, token);
        if (refreshed.Fields.Count(f => points.Contains(f.PointId) && f.DefectId == defectId && f.BlockedReason is null)
                != points.Length) throw Conflict();
        return new(defectId, reports, refreshed.Inventory.Version);
    }

    // W22 exposes the capture OriginId, not the point id or the task id. Retain the review visibility rule.
    private sealed record CrewPhoto(Guid ResultId, long Version, Guid TaskId, Guid CrewId, string Purpose,
        string ChecksumSha256, string MediaType, long SizeBytes, bool NormalPackageResult, bool FastTrackToNormal, Guid? DefectId);

    private async Task<string?> CrewBindingAsync(UserRoleCode role, Guid project, Guid source, Guid file, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureAdmissions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureUploads', N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit) AS [Value]
            """).SingleAsync(token)) return null;
        var supervisor = role == UserRoleCode.Supervisor;
        var matches = await db.Database.SqlQuery<CrewPhoto>($"""
            SELECT r.Id AS ResultId, r.[Version], s.TaskId, s.CrewId, s.Purpose, s.ChecksumSha256, s.MediaType, s.SizeBytes,
                CONVERT(bit, CASE WHEN task.Kind='NORMAL' AND task.PackageId IS NOT NULL
                    AND r.Kind IN ('NORMAL','VERIFICATION') THEN 1 ELSE 0 END) AS NormalPackageResult,
                CONVERT(bit, CASE WHEN r.Kind='FAST_TRACK' AND r.State='TO_NORMAL' THEN 1 ELSE 0 END) AS FastTrackToNormal,
                r.DefectId
            FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks task ON task.Id=r.TaskId AND task.ProjectId=r.ProjectId
            CROSS APPLY OPENJSON(r.ResultJson, '$.evidenceRefs')
                WITH (FileId uniqueidentifier '$.fileId', SourceId uniqueidentifier '$.sourceId') proof
            JOIN dbo.CrewTaskCaptureUploads u ON u.FileId=proof.FileId
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId AND s.OriginId=proof.SourceId
                AND s.ProjectId=r.ProjectId AND s.TaskId=r.TaskId AND s.AssignmentId=r.AssignmentId AND s.Round=r.Round
            WHERE r.ProjectId={project} AND proof.SourceId={source} AND proof.FileId={file}
                AND ((task.Kind='NORMAL' AND task.PackageId IS NOT NULL AND r.Kind IN ('NORMAL','VERIFICATION'))
                    OR (r.Kind<>'NORMAL' AND ({supervisor}=0 OR (r.Kind='FAST_TRACK' AND r.State IN ('ACCEPTED','TO_NORMAL')))))
            """).OrderBy(x => x.ResultId).ToArrayAsync(token);
        if (matches.Any(match => match.NormalPackageResult))
        {
            Guid[] submitted = [];
            if (await NormalRepairSchema.IsAvailableAsync(db, token))
            {
                submitted = await db.Database.SqlQuery<Guid>($"""
                    SELECT r.Id AS [Value]
                    FROM dbo.CrewTaskResults r
                    JOIN dbo.NormalRepairRoundItems item ON item.ResultId=r.Id AND item.TaskId=r.TaskId
                        AND item.Round=r.Round AND item.DefectId=r.DefectId AND item.Kind=r.Kind
                    JOIN dbo.NormalRepairRounds rnd ON rnd.TaskId=item.TaskId AND rnd.Round=item.Round
                    JOIN dbo.NormalRepairPackages package ON package.TaskId=r.TaskId AND package.ProjectId=r.ProjectId
                    JOIN dbo.CrewTasks task ON task.Id=package.TaskId AND task.PackageId=package.Id
                        AND task.AssignmentId=r.AssignmentId AND task.RouteId=package.RouteId
                    WHERE r.ProjectId={project} AND rnd.SubmittedAt IS NOT NULL AND r.Id IN (
                        SELECT Id FROM OPENJSON({JsonSerializer.Serialize(matches.Select(match => match.ResultId))})
                        WITH (Id uniqueidentifier '$'))
                    """).ToArrayAsync(token);
            }
            matches = matches.Where(match => !match.NormalPackageResult || submitted.Contains(match.ResultId)).ToArray();
        }
        if (supervisor && matches.Any(match => match.FastTrackToNormal))
        {
            var defects = await ReadNormalPlanEvidenceDefectsAsync(project, source, file, token);
            matches = matches.Where(match => !match.FastTrackToNormal ||
                match.DefectId is Guid defect && defects.Contains(defect)).ToArray();
        }
        if (matches.Length == 0) return null;
        var photo = matches[0];
        var upload = await (from stored in db.Files.AsNoTracking()
                            join scope in db.FileScopes on stored.Id equals scope.FileId
                            join session in db.UploadSessions on stored.Id equals session.FileId
                            where stored.Id == file && stored.UploadedByUserId == photo.CrewId &&
                                scope.ProjectId == project && scope.TargetId == photo.TaskId &&
                                scope.OwnerUserId == photo.CrewId && session.OwnerUserId == photo.CrewId &&
                                scope.Purpose == photo.Purpose && session.Purpose == photo.Purpose &&
                                stored.Checksum == photo.ChecksumSha256 && session.ExpectedChecksumSha256 == photo.ChecksumSha256 &&
                                stored.MimeType == photo.MediaType && session.MediaType == photo.MediaType &&
                                stored.SizeBytes == photo.SizeBytes && session.ExpectedSizeBytes == photo.SizeBytes &&
                                session.SupersededByUploadId == null && session.Status == UploadSessionStatus.Verified
                            select session).SingleOrDefaultAsync(token);
        return upload?.HasOwnedMultipartKey() == true ? Digest(new { matches, upload.RowVersion }) : null;
    }

    private async Task<Guid[]> ReadNormalPlanEvidenceDefectsAsync(Guid project, Guid source, Guid file, CancellationToken token)
    {
        if (!await NormalRepairSchema.IsAvailableAsync(db, token)) return [];
        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT item.DefectId AS [Value]
            FROM dbo.NormalRepairPackages package
            JOIN dbo.NormalRepairPlanRevisions revision ON revision.PackageId=package.Id AND revision.Id=package.CurrentRevisionId
            CROSS APPLY OPENJSON(revision.ScopeSnapshot, '$.defects')
                WITH (DefectId uniqueidentifier '$.defectId', FileIds nvarchar(max) '$.photoFileIds' AS JSON) item
            CROSS APPLY OPENJSON(revision.ScopeSnapshot, '$.evidence')
                WITH (SourceId uniqueidentifier '$.sourceId', FileId uniqueidentifier '$.fileId') photo
            WHERE package.ProjectId={project} AND photo.SourceId={source} AND photo.FileId={file}
                AND EXISTS (SELECT 1 FROM OPENJSON(item.FileIds) WITH (FileId uniqueidentifier '$') f WHERE f.FileId={file})
            """).ToArrayAsync(token);
    }

    private async Task<string?> NormalReporterBindingAsync(Guid project, Guid source, Guid file, CancellationToken token)
    {
        var defects = await ReadNormalPlanEvidenceDefectsAsync(project, source, file, token);
        if (defects.Length == 0) return null;
        var reports = db.SourceDecisions.AsNoTracking().Where(d => d.ProjectId == project &&
            d.TargetDefectId.HasValue && defects.Contains(d.TargetDefectId.Value) && d.Source.Kind == CandidateSourceKind.Report &&
            !db.SourceDecisions.Any(next => next.SupersedesDecisionId == d.Id)).Select(d => d.Source.Id);
        var originals = db.Reports.Where(r => reports.Contains(r.Id))
            .SelectMany(r => r.OriginalEvidence, (report, proof) => new { ReportId = report.Id, Proof = proof });
        var supplements = db.Set<ReportSupplement>().Where(s => reports.Contains(s.ReportId))
            .SelectMany(s => s.Evidence, (supplement, proof) => new { supplement.ReportId, Proof = proof });
        var originalPins = originals.Where(e => e.Proof.Id == source && e.Proof.FileId == file &&
                e.Proof.VerificationState == EvidenceVerificationState.Verified).Select(e => new { e.ReportId, e.Proof.FileVersion });
        var supplementPins = supplements.Where(e => e.Proof.Id == source && e.Proof.FileId == file &&
                e.Proof.VerificationState == EvidenceVerificationState.Verified).Select(e => new { e.ReportId, e.Proof.FileVersion });
        var pin = await originalPins.Concat(supplementPins).SingleOrDefaultAsync(token);
        if (pin is null) return null;
        var verified = await (from report in db.Reports.AsNoTracking()
                              join stored in db.Files on file equals stored.Id
                              join scope in db.FileScopes on stored.Id equals scope.FileId
                              join upload in db.UploadSessions on stored.Id equals upload.FileId
                              where report.Id == pin.ReportId && stored.UploadedByUserId == report.ReporterUserId
                                && scope.OwnerUserId == report.ReporterUserId && upload.OwnerUserId == report.ReporterUserId
                                && scope.ProjectId == null && scope.TargetId == null && scope.Purpose == "REPORT_PHOTO"
                                && upload.Purpose == "REPORT_PHOTO" && upload.Status == UploadSessionStatus.Verified
                                && upload.SupersededByUploadId == null && stored.StorageUri == upload.ObjectKey
                                && stored.MimeType == upload.MediaType && stored.Checksum == upload.ExpectedChecksumSha256
                                && stored.SizeBytes == upload.ExpectedSizeBytes
                              select upload.RowVersion).SingleOrDefaultAsync(token);
        return verified is not null && Convert.ToBase64String(verified) == pin.FileVersion
            ? Digest(new { pin.ReportId, pin.FileVersion, source })
            : null;
    }

    private static CaseWorkflowException Conflict() => new(409, "source_conflict");

    public Task<ProjectEvidenceFile> ProjectEvidenceAsync(UserRoleCode role, Guid project, Guid source, Guid file,
        Func<CancellationToken, Task> guard, Func<Guid, Guid, string, CancellationToken, Task<bool>> checkAi,
        CancellationToken token) => GuardedRead<ProjectEvidenceFile>(guard, async () =>
    {
        var field = (await B4FieldSources.ReadAsync(db, project, [source], token)).SingleOrDefault();
        string binding;
        if (field is not null)
        {
            if (field.BlockedReason is not null || !field.Evidence.Any(e => e.FileId == file))
                throw new CaseWorkflowException(403, "evidence_forbidden");
            binding = Digest(new { field.ResultId, field.Version, field.CaseId, field.ReportId });
        }
        else
        {
            var frame = await CandidateDecisionRepository.FindMissionFrameAsync(db, project, source, file, token);
            if (frame is not null)
            {
                if (!await checkAi(frame.CandidateId, frame.RouteVersionId, frame.FrameFileVersion, token))
                    throw new CaseWorkflowException(403, "evidence_forbidden");
                binding = Digest(new { frame.CandidateId, frame.RowVersion, frame.FrameFileVersion });
            }
            else
            {
                binding = await CrewBindingAsync(role, project, source, file, token)
                    ?? await NormalReporterBindingAsync(project, source, file, token)
                    ?? throw new CaseWorkflowException(403, "evidence_forbidden");
            }
        }
        var stored = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == file, token);
        if (stored is null || stored.MimeType is not ("image/jpeg" or "image/png"))
            throw new CaseWorkflowException(403, "evidence_forbidden");
        return new ProjectEvidenceFile(stored.StorageUri, stored.MimeType,
            Digest(new { binding, stored.Checksum, stored.MimeType, stored.SizeBytes }), stored.Checksum, stored.SizeBytes);
    }, token);
}
