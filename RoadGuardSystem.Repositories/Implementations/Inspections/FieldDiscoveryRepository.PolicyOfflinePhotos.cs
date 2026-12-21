using RoadGuardSystem.BusinessObjects.Inspections;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<NativePointPhoto?> VerifiedPolicyNativePhotoAsync(FieldPolicyPointExecution point, Guid fileId,
        FieldPointEvidencePurpose purpose, CancellationToken token)
    {
        var row = await (from capture in db.Set<OfflineEvidenceCaptureReference>().AsNoTracking()
                         join binding in db.Set<OfflineOperationBinding>().AsNoTracking() on capture.BindingId equals binding.Id
                         join file in db.Files.AsNoTracking() on capture.FileId equals file.Id
                         join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                         join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                         where capture.ProjectId == point.ProjectId && binding.ProjectId == point.ProjectId &&
                             capture.TaskId == point.ParentTaskId && binding.TaskId == point.ParentTaskId &&
                             binding.AssignmentId == point.AssignmentId && capture.OriginalActorId == point.CrewId &&
                             binding.OriginalActorId == point.CrewId && file.Id == fileId &&
                             file.UploadedByUserId == capture.ActualUploaderId && scope.OwnerUserId == capture.ActualUploaderId &&
                             upload.OwnerUserId == capture.ActualUploaderId && scope.ProjectId == point.ProjectId && scope.TargetId == point.ParentTaskId &&
                             scope.Purpose == capture.Purpose && upload.Purpose == capture.Purpose &&
                             upload.Status == UploadSessionStatus.Verified && upload.SupersededByUploadId == null &&
                             file.Checksum == capture.Checksum && upload.ExpectedChecksumSha256 == capture.Checksum && file.MimeType == capture.MediaType
                         select new { Capture = capture, Binding = binding, file.MimeType, file.SizeBytes, upload.RowVersion }).SingleOrDefaultAsync(token);
        if (row is null) return null;
        var operation = JsonSerializer.Deserialize<OfflineOperationData>(row.Binding.EnvelopeJson, Json);
        var payload = operation?.Point;
        if (operation?.SchemaVersion != 4 || payload?.PointId != point.Id) return null;
        var declared = payload.Captures.SingleOrDefault(x => x.CaptureOriginId == row.Capture.CaptureOriginId);
        var expected = purpose switch { FieldPointEvidencePurpose.Before => "BEFORE", FieldPointEvidencePurpose.Measurement => "MEASUREMENT", _ => "AFTER" };
        if (declared is null || declared.Purpose != expected || declared.Purpose != row.Capture.Purpose ||
            declared.ChecksumSha256 != row.Capture.Checksum || declared.MediaType != row.MimeType || declared.SizeBytes != row.SizeBytes ||
            declared.CapturedAt != row.Capture.DeclaredCapturedAt) return null;
        return new(fileId, row.Capture.ActualUploaderId, row.MimeType, row.Capture.Checksum, Version(row.RowVersion), declared);
    }
    private async Task<FieldDiscoveryEvidence[]> PolicyOfflineSourceEvidenceAsync(FieldPolicyPointExecution point, Guid entry,
        FieldDiscoveryPhotoInput[] photos, CancellationToken token)
    {
        var result = new List<FieldDiscoveryEvidence>();
        foreach (var photo in photos)
        {
            var actual = await VerifiedPolicyNativePhotoAsync(point, photo.FileId, FieldPointEvidencePurpose.Before, token);
            if (actual is null || actual.Checksum != photo.ChecksumSha256 || actual.Capture.CapturedAt != photo.CapturedAt ||
                photo.Longitude is not null || photo.Latitude is not null) Deny(409, "evidence_scope_mismatch");
            result.Add(new(entry, photo.FileId, actual.Checksum, actual.Version));
        }
        return result.ToArray();
    }
}
