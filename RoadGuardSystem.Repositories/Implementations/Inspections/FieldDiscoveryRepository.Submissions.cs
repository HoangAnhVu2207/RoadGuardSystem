using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    public Task<RepairWorkflowResult> SubmitAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoverySubmitInput input, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "submission", key,
            new { observation, input, version }, ct => GuardObservationAsync(actor, role, project, observation, ct),
            async ct =>
            {
                // Point flow owns its assessment/execution/evidence. The legacy command creates a child task.
                // Reject before origin replay as well: a point may never enter that different workflow.
                if (await db.Set<FieldRepairPoint>().AnyAsync(x => x.Id == observation && x.ProjectId == project, ct) ||
                    await PolicyPoints.AnyAsync(x => x.Id == observation && x.ProjectId == project, ct))
                    Deny(409, "field_point_requires_point_workflow");
                var hash = RoadCoverageResolver.Hash(new { kind = "SUBMISSION", actor, observation, input });
                if (await OriginAsync(project, input.OriginId, hash, ct) is { } original) return original;
                var row = (await FindAsync(project, observation, true, ct))!;
                RequireVersion(version, row.RowVersion);
                if (row.State is not ("DRAFT" or "SUPPLEMENT_REQUIRED")) Deny(409, "invalid_state_transition");
                var (parent, assignment) = await CrewParentAsync(actor, project, row.ParentTaskId, row.ParentAssignmentId, ct);
                var now = clock.GetUtcNow();
                ValidateSubmission(input, now);
                if (input.ObservedAt < assignment.AssignedAt || input.ObservedAt > now)
                    Deny(400, "field_observed_at_invalid");
                if (!await db.DefectTypes.AnyAsync(x => x.Code == input.DefectTypeCode && x.IsActive, ct))
                    Deny(400, "defect_type_invalid");
                var entryId = Guid.NewGuid();
                var evidence = await VerifiedEvidenceAsync(row, entryId, input.Evidence ?? [], ct);
                var admission = await EvaluateAsync(row, parent, input, evidence.Length > 0, now, ct);
                var entry = new FieldDiscoveryEntry(entryId, project, row.Id, actor, input.OriginId, "SUBMISSION",
                    JsonSerializer.Serialize(input, Json), hash, JsonSerializer.Serialize(admission.Missing, Json), now);
                Entries.Add(entry);
                db.Set<FieldDiscoveryEvidence>().AddRange(evidence);
                var ready = admission.Missing.Length == 0;
                row.RecordSubmission(entryId, ready);

                if (ready)
                {
                    var defect = RoadGuardSystem.BusinessObjects.Defects.Defect.CreateFromFieldObservation(Guid.NewGuid(),
                        project, parent.RoadSectionVersionId, input.DefectTypeCode, input.Severity, null, input.ObservedAt);
                    db.Defects.Add(defect);
                    row.ReserveFastTrack(defect.Id, admission.Grant!.Id);
                    await db.SaveChangesAsync(ct);
                    var repair = await repairs.CreateDiscoveryRepairAsync(row, admission.Grant, defect, admission.Scope!,
                        input.Scope!, admission.Policy!, ct);
                    row.AttachFastTrack(repair.ItemId);
                }
                else
                {
                    db.OutboxMessages.Add(OutboxMessage.Create(entry.Id, "field.observation.submitted.v1", now, null,
                        JsonSerializer.Serialize(new H6StoredEvent(1, entry.Id, "SUBMITTED", project, "FieldObservation",
                            observation, entry.Id, now, entry.Id), Json)));
                }
                Audit(actor, now, "field_observation_submitted", "FieldDiscovery", row.Id, "Field observation submitted",
                    new { entryId, row.State, row.DefectId, admission.Missing });
                await db.SaveChangesAsync(ct);
                return await SaveOutcomeAsync(row, entry, ct);
            }, token);

    public Task<RepairWorkflowResult> DecideAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoveryDecisionInput input, string key, string version, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "decision", key,
            new { observation, input, version }, ct => GuardObservationAsync(actor, role, project, observation, ct),
            async ct =>
            {
                await GuardPointOnlineOriginAsync(project, input.OriginId, ct);
                var hash = RoadCoverageResolver.Hash(new { kind = "DECISION", actor, observation, input });
                if (await OriginAsync(project, input.OriginId, hash, ct) is { } original) return original;
                var row = (await FindAsync(project, observation, true, ct))!;
                RequireVersion(version, row.RowVersion);
                var rejectStoppedSupplement = row.State == "SUPPLEMENT_REQUIRED" && input.Decision == "REJECT" &&
                    await Points.AnyAsync(x => x.Id == observation && x.ProjectId == project && x.State == "INCIDENT_REVIEW", ct) &&
                    await db.Set<FieldRepairPointEntry>().AnyAsync(x => x.PointId == observation && x.ProjectId == project && x.Kind == "STOP_ORDER", ct);
                if (row.State != "PENDING_PM" && !rejectStoppedSupplement) Deny(409, "invalid_state_transition");
                if (!HasText(input.Reason, 1000) || input.Decision is not ("KEEP_NEW" or "LINK_EXISTING" or "REJECT" or "REQUEST_SUPPLEMENT") ||
                    (input.Decision == "LINK_EXISTING" ? input.DefectId is null || input.DefectId == Guid.Empty : input.DefectId is not null))
                    Deny(400, "validation_error");
                Guid? defectId = input.DefectId;
                if (input.PreviousPointConfirmationId is Guid previousConfirmation)
                {
                    if (input.Decision != "KEEP_NEW") Deny(400, "validation_error");
                    await ValidatePreviousPointConfirmationAsync(row, previousConfirmation, ct);
                }
                if (input.Decision == "LINK_EXISTING")
                {
                    var defect = await db.Defects.FromSqlInterpolated(
                        $"SELECT * FROM [Defects] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={defectId}")
                        .AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == project, ct);
                    if (defect is null) Deny(404, "not_found");
                    var isPoint = await Points.AnyAsync(x => x.ProjectId == project && x.Id == observation, ct) ||
                        await PolicyPoints.AnyAsync(x => x.ProjectId == project && x.Id == observation, ct);
                    if (isPoint && string.IsNullOrWhiteSpace(input.DefectVersion)) Deny(428, "target_version_required");
                    if (input.DefectVersion is { } expected)
                    {
                        var actual = await db.Defects.Where(x => x.Id == defectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync(ct);
                        if (expected != Version(actual)) Deny(409, "concurrency_conflict");
                    }
                    if (defect.Status is DefectStatus.Rejected or DefectStatus.Unknown)
                        Deny(409, "defect_not_linkable");
                }
                if (input.Decision == "KEEP_NEW")
                {
                    var submission = await Entries.AsNoTracking().SingleAsync(x => x.Id == row.LatestSubmissionId, ct);
                    var hasBeforePhoto = await (from evidence in db.Set<FieldDiscoveryEvidence>().AsNoTracking()
                                                join upload in VerifiedPhotos(row) on evidence.FileId equals upload.FileId
                                                where evidence.EntryId == submission.Id && evidence.Checksum == upload.ExpectedChecksumSha256
                                                select evidence.FileId).AnyAsync(ct);
                    if (!hasBeforePhoto && await Points.AsNoTracking().SingleOrDefaultAsync(x => x.Id == observation && x.ProjectId == project, ct) is { } sourcePoint)
                    {
                        var retainedPhotos = await db.Set<FieldDiscoveryEvidence>().AsNoTracking().Where(x => x.EntryId == submission.Id).ToArrayAsync(ct);
                        foreach (var photo in retainedPhotos)
                        {
                            var native = await VerifiedNativePointPhotoAsync(sourcePoint, photo.FileId, FieldPointEvidencePurpose.Before, ct);
                            if (native is not null && native.Checksum == photo.Checksum && native.Version == photo.Version) { hasBeforePhoto = true; break; }
                        }
                    }
                    if (!hasBeforePhoto && await PolicyPoints.AsNoTracking().SingleOrDefaultAsync(x => x.Id == observation && x.ProjectId == project, ct) is { } policySource)
                    {
                        var retained = await db.Set<FieldDiscoveryEvidence>().AsNoTracking().Where(x => x.EntryId == submission.Id).ToArrayAsync(ct);
                        foreach (var photo in retained)
                        {
                            var native = await VerifiedPolicyNativePhotoAsync(policySource, photo.FileId, FieldPointEvidencePurpose.Before, ct);
                            if (native is not null && native.Checksum == photo.Checksum && native.Version == photo.Version)
                            { hasBeforePhoto = true; break; }
                        }
                    }
                    if (!hasBeforePhoto) Deny(409, "field_observation_before_photo_required");
                    var submitted = JsonSerializer.Deserialize<FieldDiscoverySubmitInput>(submission.PayloadJson, Json)!;
                    if (!await db.DefectTypes.AnyAsync(x => x.Code == submitted.DefectTypeCode && x.IsActive, ct))
                        Deny(409, "defect_type_invalid");
                    var route = await db.FieldInspectionTasks.Where(x => x.Id == row.ParentTaskId && x.ProjectId == project)
                        .Select(x => x.RoadSectionVersionId).SingleAsync(ct);
                    var defect = RoadGuardSystem.BusinessObjects.Defects.Defect.CreateFromFieldObservation(Guid.NewGuid(), project,
                        route, submitted.DefectTypeCode, submitted.Severity, null, submitted.ObservedAt);
                    db.Defects.Add(defect);
                    defectId = defect.Id;
                }
                var now = clock.GetUtcNow();
                if (rejectStoppedSupplement) row.RejectUnavailableSupplement();
                else row.RecordReview(input.Decision, defectId);
                await TouchSourcePointAsync(project, observation, ct);
                var entry = new FieldDiscoveryEntry(Guid.NewGuid(), project, row.Id, actor, input.OriginId, "DECISION",
                    JsonSerializer.Serialize(input with { Reason = input.Reason.Trim() }, Json), hash, "[]", now);
                Entries.Add(entry);
                await QueueSourceReviewedAsync(row, entry, "REVIEWED", ct);
                Audit(actor, now, "field_observation_reviewed", "FieldDiscovery", row.Id, input.Reason.Trim(),
                    new { entry.Id, row.State, row.DefectId });
                await db.SaveChangesAsync(ct);
                return await SaveOutcomeAsync(row, entry, ct);
            }, token);

    private async Task<Mutation> SaveOutcomeAsync(FieldDiscovery row, FieldDiscoveryEntry entry, CancellationToken token)
    {
        var view = await ViewAsync(row, token);
        var outcome = Outcome(entry.Id, 201, view.Version, view);
        entry.RecordOutcome(JsonSerializer.Serialize(outcome, Json));
        return outcome;
    }

    private static void ValidateSubmission(FieldDiscoverySubmitInput input, DateTimeOffset now)
    {
        if (!HasText(input.Description, 2000) || !HasText(input.DefectTypeCode, 80) ||
            !Enum.IsDefined(input.Severity) || input.Severity == DefectSeverity.Unknown ||
            input.Evidence is { Length: > 20 } || input.Measurements is { Length: > 100 } ||
            input.StopConditions is { Count: > 100 } ||
            input.StopConditions is { } stops && stops.Keys.Any(x => !HasText(x, 200)) ||
            input.ChecklistVersion is { } checklist && !HasText(checklist, 200))
            Deny(400, "validation_error");
        if (input.LocationProof is { } proof &&
            (proof.Kind is not ("UNKNOWN" or "GPS_CAPTURE" or "POSITION_CHECKLIST") ||
             !CoordinatesValid(proof.Longitude, proof.Latitude) ||
             proof.Kind == "GPS_CAPTURE" && proof.Longitude is null ||
             proof.ObservedChainageMeters is double chainage && (!double.IsFinite(chainage) || chainage < 0)))
            Deny(400, "validation_error");
        var evidence = input.Evidence ?? [];
        if (evidence.Any(x => x is null || x.FileId == Guid.Empty || x.ChecksumSha256 is not { Length: 64 } ||
            !x.ChecksumSha256.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            !CoordinatesValid(x.Longitude, x.Latitude) || x.CapturedAt > now) ||
            evidence.Select(x => x.FileId).Distinct().Count() != evidence.Length)
            Deny(400, "validation_error");
        var measurements = input.Measurements ?? [];
        if (measurements.Any(x => x is null || !HasText(x.SampleId, 120) || !HasText(x.Type, 200) ||
            !HasText(x.Dimension, 120) || !HasText(x.Unit, 120) || !HasText(x.Instrument, 260) || !HasText(x.Method, 260) ||
            !CoordinatesValid(x.Longitude, x.Latitude) || !MeasurementTypeAndUnitValid(x) ||
            x.State is not ("KNOWN" or "UNKNOWN") ||
            (x.State == "KNOWN" ? x.Value is not decimal value || value is < 0 or > 9999999999999.999999m ||
                decimal.Round(value, 6) != value || x.UnknownReason is not null :
                x.Value is not null || !HasText(x.UnknownReason, 500))) ||
            measurements.Select(x => x.SampleId).Distinct(StringComparer.Ordinal).Count() != measurements.Length)
            Deny(400, "validation_error");
    }

    private static bool MeasurementTypeAndUnitValid(RepairFieldMeasurementData measurement)
    {
        if (!Enum.TryParse<MeasurementType>(measurement.Type, ignoreCase: true, out var type) ||
            !Enum.IsDefined(type) || type == MeasurementType.Unknown)
            return false;
        var unit = measurement.Unit.Trim().ToLowerInvariant();
        return type == MeasurementType.Area
            ? measurement.Dimension == "AREA" && unit == "m²"
            : measurement.Dimension == "LENGTH" && unit is "mm" or "cm" or "m";
    }

    private static bool CoordinatesValid(double? longitude, double? latitude)
        => longitude is null && latitude is null ||
           longitude is >= -180 and <= 180 && latitude is >= -90 and <= 90;

    private async Task<FieldDiscoveryEvidence[]> VerifiedEvidenceAsync(FieldDiscovery row, Guid entry,
        FieldDiscoveryPhotoInput[] input, CancellationToken token)
    {
        var ids = input.Select(x => x.FileId).ToArray();
        if (ids.Length == 0) return [];
        var photos = await VerifiedPhotos(row).Where(upload => ids.Contains(upload.FileId))
            .Select(upload => new { upload.FileId, Checksum = upload.ExpectedChecksumSha256, upload.RowVersion })
            .ToDictionaryAsync(upload => upload.FileId, token);
        var result = new List<FieldDiscoveryEvidence>();
        var point = input.Any(x => !photos.ContainsKey(x.FileId))
            ? await Points.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.Id && x.ProjectId == row.ProjectId, token) : null;
        foreach (var item in input)
        {
            if (photos.TryGetValue(item.FileId, out var file) && file.Checksum == item.ChecksumSha256)
                result.Add(new FieldDiscoveryEvidence(entry, file.FileId, file.Checksum, Version(file.RowVersion)));
            else
            {
                var native = point is null ? null : await VerifiedNativePointPhotoAsync(point, item.FileId, FieldPointEvidencePurpose.Before, token);
                if (native is null || native.Checksum != item.ChecksumSha256 || native.Capture.CapturedAt != item.CapturedAt)
                    Deny(409, "evidence_scope_mismatch");
                result.Add(new FieldDiscoveryEvidence(entry, native.FileId, native.Checksum, native.Version));
            }
        }
        return result.ToArray();
    }

    private IQueryable<UploadSession> VerifiedPhotos(FieldDiscovery row)
        => from file in db.Files.AsNoTracking()
           join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
           join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
           where file.UploadedByUserId == row.CrewId &&
               scope.ProjectId == row.ProjectId && scope.TargetId == row.Id && scope.OwnerUserId == row.CrewId &&
               scope.Purpose == FieldDiscovery.PhotoPurpose && upload.Purpose == FieldDiscovery.PhotoPurpose &&
               upload.OwnerUserId == row.CrewId && upload.Status == UploadSessionStatus.Verified &&
               file.MimeType.StartsWith("image/") && file.Checksum == upload.ExpectedChecksumSha256
           select upload;

    private sealed record Admission(FieldDiscoveryGrant? Grant, RepairPolicyRevision? Policy, RepairActualScope? Scope,
        string[] Missing);

    private async Task<Admission> EvaluateAsync(FieldDiscovery row, FieldInspectionTask task, FieldDiscoverySubmitInput input,
        bool hasEvidence, DateTimeOffset now, CancellationToken token)
    {
        var grant = input.GrantId is Guid id ? await FindGrantAsync(row.ProjectId, row.ParentTaskId, id, token) : null;
        var policy = grant is null ? null : await PolicyAsync(row.ProjectId, grant.PolicyRevisionId, token);
        var grantedBounds = grant is null ? null : JsonSerializer.Deserialize<RepairActualScopeData>(grant.ScopeJson, Json);
        var grantedScope = grant is null || grantedBounds is null ? null :
            await PinnedScopeAsync(row.ProjectId, task, grant.SegmentId, grantedBounds, token);
        var scope = input.Scope is null || grant is null ? null :
            await PinnedScopeAsync(row.ProjectId, task, grant.SegmentId, input.Scope, token);
        var observed = input.LocationProof;
        var located = scope is not null && observed is
        {
            Kind: "POSITION_CHECKLIST", Checklist: "SEGMENT_MARKINGS_CONFIRMED",
            Longitude: null, Latitude: null, ObservedSlabId: null, ObservedChainageMeters: double chainage
        } && observed.ObservedSegmentId == grant!.SegmentId && observed.ObservedRouteVersionId == task.RoadSectionVersionId &&
            chainage >= (double)scope.From && chainage <= (double)scope.To;
        var covered = false;
        var conflict = false;
        if (scope is not null && located && grantedScope is not null && FieldDiscoveryAdmission.Contains(grantedScope, scope))
        {
            await RepairWorkflowRepository.LockDiscoveryRoadAsync(db, row.ProjectId, scope.PhysicalRoadId, token);
            covered = (await RoadCoverageResolver.Resolve(db, row.ProjectId, scope, now, token)).State == "CONFIRMED";
            conflict = await RepairWorkflowRepository.HasDiscoveryScopeConflictAsync(db, row.ProjectId, scope, input.Scope!,
                null, token, row.Id);
        }
        var terms = grant is null || grantedScope is null || policy is null ? null : new FieldDiscoveryGrantTerms(
            grant.ProjectId, grant.ParentTaskId, grant.ParentAssignmentId, grant.CrewId, grant.PolicyRevisionId,
            grant.DefectTypeCode, policy.ChecklistVersion, grantedScope, grant.StartsAt, grant.EndsAt, grant.RevokedAt is not null);
        var facts = new FieldDiscoveryAdmissionFacts(row.ProjectId, task.Id, row.ParentAssignmentId, row.CrewId,
            input.DefectTypeCode, scope, CanReport(task.Status) && now < task.DueAt,
            covered, located, hasEvidence, conflict, PolicyMeasurements(input.Measurements), input.StopConditions ?? []);
        var missing = FieldDiscoveryAdmission.Missing(terms, facts, policy, now).ToList();
        if (grant is not null && await db.Set<FieldPointGrantCapability>().AnyAsync(x => x.GrantId == grant.Id, token) &&
            !await Points.AnyAsync(x => x.Id == row.Id && x.ProjectId == row.ProjectId, token))
            missing.Add("FIELD_POINT_WORKFLOW_REQUIRED");
        if (grant is not null && grantedScope is null) missing.Add("FIELD_GRANT_SCOPE_MISMATCH");
        if (policy is not null && input.ChecklistVersion != policy.ChecklistVersion) missing.Add("FIELD_CHECKLIST_VERSION_MISMATCH");
        return new(grant, policy, scope, missing.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static RepairMeasurementFact[] PolicyMeasurements(RepairFieldMeasurementData[]? measurements)
        => (measurements ?? []).GroupBy(x => x.Type, StringComparer.Ordinal)
            .Select(group => group.Count() == 1
                ? new RepairMeasurementFact(group.Key, group.Single().Value, group.Single().Unit)
                : new RepairMeasurementFact(group.Key, null, group.First().Unit))
            .ToArray();

    private async Task<RepairActualScope?> PinnedScopeAsync(Guid project, FieldInspectionTask task, Guid segmentId,
        RepairActualScopeData physical, CancellationToken token)
    {
        // The initial contract uses surveyed segment markings. A slab scope requires separate slab position proof.
        if (physical.RouteVersionId != task.RoadSectionVersionId || physical.SegmentSetId is not Guid set ||
            task.SegmentSetId is Guid parentSet && parentSet != set || task.SlabId is not null ||
            physical.SlabId is not null || physical.LayoutRevisionId != task.LayoutRevisionId)
            return null;
        var route = await (from version in db.RoadSectionVersions.AsNoTracking()
                           join road in db.RoadSections.AsNoTracking() on version.RoadSectionId equals road.Id
                           where version.Id == physical.RouteVersionId && version.IsCurrent &&
                               road.ProjectId == project && road.Id == physical.PhysicalRoadId
                           select new { version.Id, Road = road.Id, road.Code }).SingleOrDefaultAsync(token);
        var segment = await db.RoadSegments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == segmentId &&
            x.SegmentSetId == set && x.RoadSectionVersionId == physical.RouteVersionId, token);
        if (route is null || segment?.FromOffsetMeters is not double from || segment.ToOffsetMeters is not double to ||
            (double)physical.FromMeters < from || (double)physical.ToMeters > to)
            return null;
        var native = await db.Set<NativeRouteVersionFacts>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.RoadSectionVersionId == route.Id, token);
        var pins = new RepairFieldTaskData(task.DefectId, "", null, FieldDiscovery.SourceKind,
            route.Id, set, physical.LayoutRevisionId, null, "POST_REPAIR", 1, "{}", null, Guid.Empty, task.DueAt,
            task.MapPublicationId, native?.CrsProfileRevisionId);
        if ((await new FieldInspectionWorkflowRepository(db, receipts, clock)
            .ValidateRepairLocationPinsInTransactionAsync(project, pins, token)).Code is not null)
            return null;
        var frame = "h4-frame-v1:" + RoadCoverageResolver.Hash(new
        {
            routeVersionId = route.Id,
            physical.SegmentSetId,
            physical.LayoutRevisionId,
            physical.SlabId,
            crsProfileRevisionId = native?.CrsProfileRevisionId
        });
        try
        {
            return RepairActualScope.Create(Guid.NewGuid(), route.Road, frame, route.Code, physical.FromMeters,
                physical.ToMeters, physical.OffsetFromMeters, physical.OffsetToMeters);
        }
        catch (ArgumentException) { return null; }
    }
}
