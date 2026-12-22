using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal sealed record PolicyAssessmentStored(FieldPolicyAssessmentFacts Facts, FieldPointPhotoInput[] Photos,
    JsonElement Evaluation, Guid? PolicyRevisionId, Guid? PolicySetId, FieldPolicySubjectVersion SubjectVersion,
    string ScopeHash, string[] AdmissionReasons);

public sealed partial class FieldDiscoveryRepository
{
    private enum PolicyAdmissionPath { SignedOffline, DirectOnline }

    private async Task<FieldPointPhotoInput[]> PolicyPhotosAsync(FieldPolicyPointExecution point,
        FieldPointPhotoInput[] photos, CancellationToken token)
    {
        if (photos is null || photos.Length > 15 || photos.Any(x => x is null) ||
            photos.Select(x => x.FileId).Distinct().Count() != photos.Length ||
            photos.Select(x => x.CaptureOriginId).Distinct().Count() != photos.Length ||
            photos.Select(x => x.ChecksumSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() != photos.Length)
            Deny(400, "point_evidence_duplicate_or_invalid");
        var ids = photos.Select(x => x.FileId).ToArray();
        var files = await (from file in db.Files.AsNoTracking()
                           join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                           join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                           where ids.Contains(file.Id) && scope.ProjectId == point.ProjectId &&
                               // A signed capture always needs its original point binding, even for a direct Crew upload.
                               !db.Set<OfflineEvidenceCaptureReference>().Any(c => c.FileId == file.Id) &&
                               scope.OwnerUserId == point.CrewId && file.UploadedByUserId == point.CrewId &&
                               upload.OwnerUserId == point.CrewId && upload.Status == UploadSessionStatus.Verified &&
                               upload.SupersededByUploadId == null && upload.Purpose == scope.Purpose &&
                               upload.ExpectedChecksumSha256 == file.Checksum &&
                               (file.MimeType == "image/jpeg" || file.MimeType == "image/png")
                           select new { file.Id, file.Checksum, upload.RowVersion, scope.TargetId, scope.Purpose }).ToArrayAsync(token);
        foreach (var photo in photos)
        {
            if (photo.FileId == Guid.Empty || photo.CaptureOriginId == Guid.Empty ||
                photo.ChecksumSha256 is not { Length: 64 } || photo.ChecksumSha256.Any(x => !Uri.IsHexDigit(x)) ||
                photo.CapturedAt > clock.GetUtcNow() || photo.CaptureFacts is { ValueKind: not JsonValueKind.Object } ||
                (photo.CaptureFacts?.GetRawText().Length ?? 0) > 8192 ||
                photo.Purpose is not ("BEFORE" or "MEASUREMENT" or "AFTER")) Deny(400, "validation_error");
            var actual = files.SingleOrDefault(x => x.Id == photo.FileId);
            if (actual is null)
            {
                var purpose = photo.Purpose switch
                {
                    "BEFORE" => FieldPointEvidencePurpose.Before,
                    "MEASUREMENT" => FieldPointEvidencePurpose.Measurement,
                    _ => FieldPointEvidencePurpose.After
                };
                var native = await VerifiedPolicyNativePhotoAsync(point, photo.FileId, purpose, token);
                if (native is null || native.Checksum != photo.ChecksumSha256 || native.Version != photo.FileVersion ||
                    native.Capture.CaptureOriginId != photo.CaptureOriginId || native.Capture.CapturedAt != photo.CapturedAt ||
                    JsonSerializer.Serialize(native.Capture.Facts, Json) != JsonSerializer.Serialize(photo.CaptureFacts, Json))
                    Deny(409, "evidence_scope_mismatch");
                continue;
            }
            if (actual.Checksum != photo.ChecksumSha256 || Version(actual.RowVersion) != photo.FileVersion)
                Deny(409, "evidence_scope_mismatch");
            var pointPurpose = photo.Purpose switch
            {
                "BEFORE" => FieldDiscovery.PhotoPurpose,
                "MEASUREMENT" => FieldDiscovery.MeasurementPhotoPurpose,
                _ => FieldDiscovery.AfterPhotoPurpose
            };
            if (!(actual.TargetId == point.Id && actual.Purpose == pointPurpose) &&
                !(point.SubjectKind == FieldPolicyPointRules.AssignedDefect && actual.TargetId == point.ParentTaskId &&
                  actual.Purpose == photo.Purpose && photo.Purpose != "AFTER"))
            {
                var nativePurpose = photo.Purpose switch
                {
                    "BEFORE" => FieldPointEvidencePurpose.Before,
                    "MEASUREMENT" => FieldPointEvidencePurpose.Measurement,
                    _ => FieldPointEvidencePurpose.After
                };
                var native = await VerifiedPolicyNativePhotoAsync(point, photo.FileId, nativePurpose, token);
                if (native is null || native.Checksum != photo.ChecksumSha256 || native.Version != photo.FileVersion ||
                    native.Capture.CaptureOriginId != photo.CaptureOriginId || native.Capture.CapturedAt != photo.CapturedAt ||
                    JsonSerializer.Serialize(native.Capture.Facts, Json) != JsonSerializer.Serialize(photo.CaptureFacts, Json))
                    Deny(409, "evidence_scope_mismatch");
            }
        }
        return photos;
    }

    private static string[] PolicyPhotoCounts(FieldPointPhotoInput[] photos, bool after)
    {
        var missing = new List<string>();
        foreach (var purpose in after ? new[] { "BEFORE", "MEASUREMENT", "AFTER" } : ["BEFORE", "MEASUREMENT"])
            if (photos.Count(x => x.Purpose == purpose) is < 3 or > 5) missing.Add("POINT_" + purpose + "_COUNT_INVALID");
        if (!after && photos.Any(x => x.Purpose == "AFTER")) missing.Add("POINT_AFTER_BEFORE_START");
        return missing.ToArray();
    }

    private async Task<PolicyAssessmentStored> EvaluatePolicyPointAsync(FieldPolicyPointExecution point,
        FieldPolicyAssessmentFacts facts, FieldPointPhotoInput[] inputPhotos,
        PolicyAdmissionPath admissionPath, bool retainedMeasurementReview, CancellationToken token)
    {
        var parent = await ParentAsync(db, point.ProjectId, point.ParentTaskId, token);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.AssignmentId &&
            x.FieldInspectionTaskId == point.ParentTaskId && x.AssignedToUserId == point.CrewId, token);
        if (parent is null || assignment is null) Deny(409, "point_parent_unavailable");
        if (!retainedMeasurementReview) await CrewParentAsync(point.CrewId, point.ProjectId, point.ParentTaskId, point.AssignmentId, token);
        var now = clock.GetUtcNow();
        if (facts is null || facts.Scope is null || facts.LocationProof is null || facts.Measurements is null ||
            facts.StopConditions is null) Deny(400, "validation_error");
        // Reuse existing physical measurement validation, without creating/submitting a source for assigned Defects.
        ValidateSubmission(new(Guid.NewGuid(), null, "Policy measurement validation", facts.DefectTypeCode, facts.Severity,
            facts.ObservedAt, facts.LocationProof, facts.Scope, facts.Measurements, facts.StopConditions, [], facts.ChecklistVersion), now);
        if (facts.ObservedAt < assignment.AssignedAt || !retainedMeasurementReview && !CanReport(parent.Status)) Deny(409, "point_parent_unavailable");
        if (!await db.DefectTypes.AnyAsync(x => x.Code == facts.DefectTypeCode && x.IsActive, token))
            Deny(400, "defect_type_invalid");
        var assignedDefect = await db.Defects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == parent.DefectId &&
            x.ProjectId == point.ProjectId, token);
        if (point.SubjectKind == FieldPolicyPointRules.AssignedDefect &&
            (assignedDefect is null || assignedDefect.DefectTypeCode != facts.DefectTypeCode ||
             assignedDefect.Status is DefectStatus.Unknown or DefectStatus.Rejected))
            Deny(409, "point_subject_changed");
        var photos = await PolicyPhotosAsync(point, inputPhotos, token);
        var reasons = new List<string>();
        if (!CanReport(parent.Status) || now >= parent.DueAt) reasons.Add("POINT_PARENT_UNAVAILABLE");
        var proof = facts.LocationProof;
        var physical = proof.ObservedSegmentId is Guid segment
            ? await PinnedScopeAsync(point.ProjectId, parent, segment, facts.Scope, token) : null;
        var located = physical is not null && proof is
        {
            Kind: "POSITION_CHECKLIST", Checklist: "SEGMENT_MARKINGS_CONFIRMED", Longitude: null,
            Latitude: null, ObservedSlabId: null, ObservedChainageMeters: double chainage
        } && proof.ObservedRouteVersionId == parent.RoadSectionVersionId && double.IsFinite(chainage) &&
            chainage >= (double)facts.Scope.FromMeters && chainage <= (double)facts.Scope.ToMeters;
        if (!located) reasons.Add("FIELD_LOCATION_UNVERIFIED");
        var parentScope = FieldPolicyAssignmentAdmission.ParseScope(parent.MeasurementScope);
        if (point.AssignmentMode == FieldPolicyPointRules.ConditionalRepair && parent.TaskMode != "NORMAL" &&
            (parentScope is null || parentScope.PhysicalRoadId != facts.Scope.PhysicalRoadId ||
             parentScope.RouteVersionId != facts.Scope.RouteVersionId || parentScope.SegmentSetId != facts.Scope.SegmentSetId ||
             parentScope.SegmentId != proof.ObservedSegmentId || facts.Scope.FromMeters < parentScope.FromMeters ||
             facts.Scope.ToMeters > parentScope.ToMeters || facts.Scope.OffsetFromMeters < parentScope.OffsetFromMeters ||
             facts.Scope.OffsetToMeters > parentScope.OffsetToMeters))
            reasons.Add("POINT_ASSIGNMENT_SCOPE_MISMATCH");
        var set = point.PolicySetId is Guid setId
            ? await PolicySets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == setId && x.ProjectId == point.ProjectId, token) : null;
        if (point.PolicySetId is not null && (set is null || set.RevokedAt is not null || set.PublishedAt > now ||
            set.EffectiveFrom > now || set.EffectiveTo <= now)) reasons.Add("POLICY_SET_NOT_ACTIVE");
        var bindings = set?.Rules().Where(x => x.RouteVersionId == facts.Scope.RouteVersionId &&
            x.SegmentId == proof.ObservedSegmentId && x.FromMeters <= facts.Scope.FromMeters &&
            x.ToMeters >= facts.Scope.ToMeters && x.OffsetFromMeters <= facts.Scope.OffsetFromMeters &&
            x.OffsetToMeters >= facts.Scope.OffsetToMeters).ToArray() ?? [];
        var allIds = set?.Rules().Select(x => x.PolicyRevisionId).Distinct().ToArray() ?? [];
        var policies = await db.Set<RepairPolicyRevision>().AsNoTracking().Where(x => allIds.Contains(x.Id) &&
            x.ProjectId == point.ProjectId && x.DefectTypeCode == facts.DefectTypeCode && x.PublishedAt <= now)
            .Include(x => x.Measurements).Include(x => x.Revocations).ToArrayAsync(token);
        var matches = bindings.Select(x => policies.SingleOrDefault(p => p.Id == x.PolicyRevisionId))
            .Where(x => x is not null).Cast<RepairPolicyRevision>().ToArray();
        if (matches.Length > 1) reasons.Add("POLICY_APPLICATION_AMBIGUOUS");
        var policy = matches.Length == 1 ? matches[0] : null;
        if (policy?.IsRevoked == true) reasons.Add("POLICY_REVOKED");
        if (policy is not null && facts.ChecklistVersion != policy.ChecklistVersion) reasons.Add("FIELD_CHECKLIST_VERSION_MISMATCH");
        var schemaPolicies = policy is null ? policies : [policy];
        var schema = schemaPolicies.SelectMany(x => x.Measurements)
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .Select(x => new RepairMeasurementRule(x.Key, x.First().Unit, 0, 99999999999999.999999m)).ToArray();
        if (schema.Length == 0 && assignedDefect?.DefectTypeCode == facts.DefectTypeCode &&
            Enum.IsDefined((MeasurementType)parent.RequiredMeasurementType) && parent.RequiredMeasurementType is >= 1 and <= 6)
            schema = [new(((MeasurementType)parent.RequiredMeasurementType).ToString(),
                (MeasurementType)parent.RequiredMeasurementType == MeasurementType.Area ? "m²" : "mm", 0, 99999999999999.999999m)];
        var measurements = facts.Measurements.GroupBy(x => x.Type, StringComparer.Ordinal)
            .Select(x => new PolicyPointMeasurement(x.Key, x.Count() == 1 && x.First().State == "KNOWN" ? x.First().Value : null,
                x.First().Unit)).ToArray();
        var evaluation = FieldPolicyPointRules.Evaluate(schema, measurements, policy?.Measurements,
            policy?.StopConditions ?? [], facts.StopConditions);
        var photoReasons = PolicyPhotoCounts(photos, false);
        if (photoReasons.Length != 0)
            evaluation = evaluation with
            {
                MeasurementReadiness = "NEEDS_SUPPLEMENT",
                FastTrackDisposition = "BLOCKED",
                ReasonCodes = evaluation.ReasonCodes.Concat(photoReasons).Distinct(StringComparer.Ordinal).ToArray()
            };
        if (!located) evaluation = evaluation with { MeasurementReadiness = "NEEDS_SUPPLEMENT", FastTrackDisposition = "BLOCKED" };
        if (reasons.Contains("POLICY_APPLICATION_AMBIGUOUS", StringComparer.Ordinal))
            evaluation = evaluation with { MeasurementReadiness = "CONFIGURATION_BLOCKED", FastTrackDisposition = "BLOCKED" };
        if (physical is not null && located)
        {
            await RepairWorkflowRepository.LockDiscoveryRoadAsync(db, point.ProjectId, physical.PhysicalRoadId, token);
            Guid? resolvedDefectId = point.SubjectKind == FieldPolicyPointRules.AssignedDefect
                ? assignedDefect?.Id
                : null;
            if (admissionPath == PolicyAdmissionPath.DirectOnline && point.SourceId is Guid currentSourceId)
            {
                var currentSource = await FindAsync(point.ProjectId, currentSourceId, false, token);
                if (currentSource?.State is "KEEP_NEW" or "LINK_EXISTING")
                {
                    if (currentSource.DefectId is Guid linkedDefect &&
                        await db.Defects.AsNoTracking().AnyAsync(x => x.Id == linkedDefect &&
                            x.ProjectId == point.ProjectId && x.Status != DefectStatus.Unknown &&
                            x.Status != DefectStatus.Rejected, token))
                        resolvedDefectId = linkedDefect;
                    else
                        reasons.Add("POINT_SOURCE_PUBLICATION_REQUIRED");
                }
            }
            if (admissionPath == PolicyAdmissionPath.SignedOffline &&
                (await RoadCoverageResolver.Resolve(db, point.ProjectId, physical, now, token)).State != "CONFIRMED")
                reasons.Add("FIELD_COVERAGE_UNVERIFIED");
            var sameWorkConflict = admissionPath == PolicyAdmissionPath.DirectOnline
                ? await RepairWorkflowRepository.SameWorkScopeConflictAsync(db, point.ProjectId, physical,
                    resolvedDefectId,
                    point.SourceId, point.Id, token)
                : await RepairWorkflowRepository.HasDiscoveryScopeConflictAsync(db, point.ProjectId, physical,
                    facts.Scope, null, token, point.Id);
            if (sameWorkConflict) reasons.Add("FIELD_SCOPE_CONFLICT");
            if (admissionPath == PolicyAdmissionPath.SignedOffline && point.SubjectKind == FieldPolicyPointRules.AssignedDefect)
            {
                var formal = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).Where(x =>
                    x.ProjectId == point.ProjectId && x.DefectId == point.DefectId && x.Kind == RepairObligationKind.FormalRepair)
                    .ToArrayAsync(token);
                if (FormalRepairScopeAdmission.Evaluate(physical, formal) is not null)
                    reasons.Add("FIELD_SCOPE_CONFLICT");
            }
        }
        if (point.AssignmentMode != FieldPolicyPointRules.ConditionalRepair) reasons.Add("POINT_MEASURE_ONLY");
        if (point.SourceId is Guid sourceId)
        {
            var source = await FindAsync(point.ProjectId, sourceId, false, token);
            if (source?.State is not ("PENDING_PM" or "KEEP_NEW" or "LINK_EXISTING"))
                reasons.Add("POINT_SOURCE_PUBLICATION_REQUIRED");
        }
        return new(facts, photos, JsonSerializer.SerializeToElement(evaluation, Json), policy?.Id, set?.Id,
            await PolicySubjectAsync(point, token), RoadCoverageResolver.Hash(facts.Scope),
            reasons.Concat(evaluation.ReasonCodes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }

    private async Task<FieldPointWindow> PolicyWindowAsync(FieldPolicyPointExecution point, CancellationToken token)
    {
        var first = await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == point.ProjectId && x.TaskId == point.ParentTaskId, token);
        if (first is null || first.AssignmentId != point.AssignmentId || first.OriginalActorId != point.CrewId ||
            first.VerifiedOriginalAt is null || first.TimeProvenance == "CLAIMED_OFFLINE")
            Deny(409, "POINT_PARENT_TIME_UNVERIFIED");
        var parent = await ParentAsync(db, point.ProjectId, point.ParentTaskId, token);
        var set = await PolicySets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.PolicySetId &&
            x.ProjectId == point.ProjectId, token);
        var now = clock.GetUtcNow();
        if (set is null || set.RevokedAt is not null || set.PublishedAt > now || set.EffectiveFrom > now || set.EffectiveTo <= now ||
            parent is null) Deny(409, "policy_set_not_active");
        var end = first.VerifiedOriginalAt.Value.AddHours(24);
        if (parent.DueAt < end) end = parent.DueAt;
        var native = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == point.ProjectId && x.TaskId == point.ParentTaskId && x.AssignmentId == point.AssignmentId, token);
        if (native is not null)
        {
            if (native.CrewId != point.CrewId || native.FirstStartOriginId != first.Id || native.FirstStartPayloadHash != first.ContentHash ||
                native.TimeProvenance == RepairTimeProvenance.Uncertain || native.VerifiedStartedAt != first.VerifiedOriginalAt ||
                native.ExpiresAt is null) Deny(409, "POINT_PARENT_TIME_SOURCE_MISMATCH");
            if (native.ExpiresAt.Value < end) end = native.ExpiresAt.Value;
        }
        if (end <= first.VerifiedOriginalAt.Value) Deny(409, "POINT_ORIGINAL_WINDOW_NOT_ACTIVE");
        var window = FieldPointWindow.Inherit(first.Id, first.VerifiedOriginalAt.Value, end, set.EffectiveFrom, set.EffectiveTo);
        if (!window.Allows(now)) Deny(409, "POINT_ORIGINAL_WINDOW_NOT_ACTIVE");
        return window;
    }
}
