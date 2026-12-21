using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal sealed record AcceptedPointMeasurement(FieldPolicyNormalReferral Referral, PolicyAssessmentStored Assessment,
    Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId, Guid? CrsProfileRevisionId);
internal static class AcceptedPointMeasurementSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static async Task<AcceptedPointMeasurement?> ReadAsync(RoadGuardDbContext db, Guid project, Guid defect,
        PointMeasuredSource reference, CancellationToken token)
    {
        if (reference.Kind != "POINT_MEASUREMENT" || reference.Id == Guid.Empty || reference.ContentHash is not { Length: 64 })
            return null;
        var referral = await db.Set<FieldPolicyNormalReferral>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == reference.Id &&
            x.ProjectId == project && x.DefectId == defect && x.State == "ACCEPTED" && x.ContentHash == reference.ContentHash, token);
        if (referral is null || Convert.ToBase64String(referral.RowVersion) != reference.Version) return null;
        var point = await db.Set<FieldPolicyPointExecution>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == referral.PointId &&
            x.ProjectId == project && x.LatestAssessmentId == referral.AssessmentId && x.StartOriginId == null, token);
        if (point is null) return null;
        if (point.SourceId is Guid sourceId && !await db.Set<RoadGuardSystem.BusinessObjects.Inspections.FieldDiscovery>().AnyAsync(x =>
            x.Id == sourceId && x.ProjectId == project && x.DefectId == defect &&
            (x.State == "KEEP_NEW" || x.State == "LINK_EXISTING"), token)) return null;
        if (point.SourceId is null && point.DefectId != defect) return null;
        var entry = await db.Set<FieldPolicyPointEntry>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == referral.AssessmentId &&
            x.ProjectId == project && x.PointId == point.Id && x.Kind == "ASSESSMENT" && x.ContentHash == reference.ContentHash, token);
        if (entry is null) return null;
        var assessment = JsonSerializer.Deserialize<PolicyAssessmentStored>(entry.PayloadJson, Json)!;
        if (assessment.Evaluation.Deserialize<PolicyPointEvaluation>(Json)?.MeasurementReadiness != "READY") return null;
        var parent = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.Id == point.ParentTaskId && x.ProjectId == project, token);
        if (!await db.RoadSectionVersions.AnyAsync(x => x.Id == assessment.Facts.Scope.RouteVersionId && x.IsCurrent, token) ||
            parent.RoadSectionVersionId != assessment.Facts.Scope.RouteVersionId || parent.SegmentSetId != assessment.Facts.Scope.SegmentSetId)
            return null;
        if (!await db.Defects.AnyAsync(x => x.Id == defect && x.ProjectId == project &&
            x.DefectTypeCode == assessment.Facts.DefectTypeCode && x.RoadSectionVersionId == assessment.Facts.Scope.RouteVersionId &&
            x.Status != DefectStatus.Rejected && x.Status != DefectStatus.Unknown, token)) return null;
        foreach (var photo in assessment.Photos)
        {
            var expectedPurpose = photo.Purpose == "BEFORE" ? FieldDiscovery.PhotoPurpose : FieldDiscovery.MeasurementPhotoPurpose;
            var file = await (from upload in db.UploadSessions.AsNoTracking()
                              join stored in db.Files.AsNoTracking() on upload.FileId equals stored.Id
                              join scope in db.FileScopes.AsNoTracking() on stored.Id equals scope.FileId
                              where stored.Id == photo.FileId && upload.Status == UploadSessionStatus.Verified &&
                                  !db.Set<OfflineEvidenceCaptureReference>().Any(c => c.FileId == stored.Id) &&
                                  upload.Purpose == scope.Purpose &&
                                  ((scope.TargetId == point.Id && scope.Purpose == expectedPurpose) ||
                                   (point.SubjectKind == FieldPolicyPointRules.AssignedDefect &&
                                    scope.TargetId == point.ParentTaskId && scope.Purpose == photo.Purpose)) &&
                                  upload.SupersededByUploadId == null && scope.ProjectId == project &&
                                  scope.OwnerUserId == point.CrewId && upload.OwnerUserId == point.CrewId &&
                                  stored.UploadedByUserId == point.CrewId && stored.Checksum == photo.ChecksumSha256 &&
                                  upload.ExpectedChecksumSha256 == photo.ChecksumSha256
                              select new { upload.RowVersion }).SingleOrDefaultAsync(token);
            if (file is null)
            {
                var retained = await (from capture in db.Set<OfflineEvidenceCaptureReference>().AsNoTracking()
                                      join binding in db.Set<OfflineOperationBinding>().AsNoTracking() on capture.BindingId equals binding.Id
                                      join upload in db.UploadSessions.AsNoTracking() on capture.FileId equals upload.FileId
                                      join stored in db.Files.AsNoTracking() on capture.FileId equals stored.Id
                                      join scope in db.FileScopes.AsNoTracking() on stored.Id equals scope.FileId
                                      where capture.ProjectId == project && binding.ProjectId == project &&
                                          capture.TaskId == point.ParentTaskId && binding.TaskId == point.ParentTaskId &&
                                          binding.AssignmentId == point.AssignmentId && capture.OriginalActorId == point.CrewId &&
                                          binding.OriginalActorId == point.CrewId && capture.FileId == photo.FileId &&
                                          capture.CaptureOriginId == photo.CaptureOriginId && capture.Checksum == photo.ChecksumSha256 &&
                                          stored.UploadedByUserId == capture.ActualUploaderId && upload.OwnerUserId == capture.ActualUploaderId &&
                                          scope.OwnerUserId == capture.ActualUploaderId && scope.ProjectId == project &&
                                          scope.TargetId == point.ParentTaskId && scope.Purpose == photo.Purpose &&
                                          upload.Purpose == photo.Purpose && upload.Status == UploadSessionStatus.Verified &&
                                          upload.SupersededByUploadId == null && stored.Checksum == photo.ChecksumSha256 &&
                                          upload.ExpectedChecksumSha256 == photo.ChecksumSha256
                                      select new { binding.EnvelopeJson, upload.RowVersion }).SingleOrDefaultAsync(token);
                if (retained is null || Convert.ToBase64String(retained.RowVersion) != photo.FileVersion) return null;
                var signed = JsonSerializer.Deserialize<OfflineOperationData>(retained.EnvelopeJson, Json);
                var declaration = signed?.Point?.Captures.SingleOrDefault(x => x.CaptureOriginId == photo.CaptureOriginId);
                if (signed?.SchemaVersion != 4 || signed.Point?.PointId != point.Id || declaration is null ||
                    declaration.Purpose != photo.Purpose || declaration.ChecksumSha256 != photo.ChecksumSha256 ||
                    declaration.CapturedAt != photo.CapturedAt) return null;
            }
            else if (Convert.ToBase64String(file.RowVersion) != photo.FileVersion) return null;
        }
        return new(referral, assessment, parent.RoadSectionVersionId, parent.SegmentSetId,
            parent.LayoutRevisionId, parent.SlabId, parent.CrsProfileRevisionId);
    }
}
