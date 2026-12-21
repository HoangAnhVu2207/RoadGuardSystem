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
    private sealed record NativePointPhoto(Guid FileId, Guid UploaderId, string MediaType, string Checksum,
        string Version, OfflineFieldPointCapture Capture);

    private async Task<NativePointPhoto?> VerifiedNativePointPhotoAsync(FieldRepairPoint point, Guid fileId,
        FieldPointEvidencePurpose purpose, CancellationToken token)
    {
        var row = await (from capture in db.Set<OfflineEvidenceCaptureReference>().AsNoTracking()
                         join binding in db.Set<OfflineOperationBinding>().AsNoTracking() on capture.BindingId equals binding.Id
                         join file in db.Files.AsNoTracking() on capture.FileId equals file.Id
                         join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                         join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                         where capture.ProjectId == point.ProjectId && binding.ProjectId == point.ProjectId &&
                             capture.TaskId == point.ParentTaskId && binding.TaskId == point.ParentTaskId &&
                             binding.AssignmentId == point.ParentAssignmentId && capture.OriginalActorId == point.CrewId &&
                             binding.OriginalActorId == point.CrewId && file.Id == fileId &&
                             file.UploadedByUserId == capture.ActualUploaderId && scope.OwnerUserId == capture.ActualUploaderId &&
                             upload.OwnerUserId == capture.ActualUploaderId && scope.ProjectId == point.ProjectId && scope.TargetId == point.ParentTaskId &&
                             scope.Purpose == capture.Purpose && upload.Purpose == capture.Purpose &&
                             upload.Status == UploadSessionStatus.Verified && upload.SupersededByUploadId == null &&
                             file.Checksum == capture.Checksum && upload.ExpectedChecksumSha256 == capture.Checksum && file.MimeType == capture.MediaType
                         select new { Capture = capture, Binding = binding, file.MimeType, file.SizeBytes, upload.RowVersion }).SingleOrDefaultAsync(token);
        if (row is null) return null;
        var payload = JsonSerializer.Deserialize<RoadGuardSystem.Repositories.Offline.OfflineOperationData>(row.Binding.EnvelopeJson, Json)?.Point;
        if (payload?.PointId != point.Id) return null;
        var declared = payload.Captures.SingleOrDefault(x => x.CaptureOriginId == row.Capture.CaptureOriginId);
        var expected = purpose switch { FieldPointEvidencePurpose.Before => "BEFORE", FieldPointEvidencePurpose.Measurement => "MEASUREMENT", _ => "AFTER" };
        if (declared is null || declared.Purpose != expected || declared.Purpose != row.Capture.Purpose ||
            declared.ChecksumSha256 != row.Capture.Checksum || declared.MediaType != row.MimeType || declared.SizeBytes != row.SizeBytes ||
            declared.CapturedAt != row.Capture.DeclaredCapturedAt) return null;
        return new(fileId, row.Capture.ActualUploaderId, row.MimeType, row.Capture.Checksum, Version(row.RowVersion), declared);
    }
    public async Task<OfflinePointFileContext?> OfflinePointFileContextAsync(Guid file, CancellationToken token)
    {
        var row = await (from capture in db.Set<OfflineEvidenceCaptureReference>().AsNoTracking()
                         join binding in db.Set<OfflineOperationBinding>().AsNoTracking() on capture.BindingId equals binding.Id
                         where capture.FileId == file && binding.Kind.StartsWith("POINT_")
                         select new { Capture = capture, Binding = binding }).SingleOrDefaultAsync(token);
        if (row is null) return null;
        var payload = JsonSerializer.Deserialize<OfflineOperationData>(row.Binding.EnvelopeJson, Json)?.Point;
        var id = payload?.PointId ?? Guid.Empty;
        var established = await Points.AsNoTracking().AnyAsync(x => x.Id == id && x.ProjectId == row.Capture.ProjectId &&
            x.ParentTaskId == row.Binding.TaskId && x.ParentAssignmentId == row.Binding.AssignmentId && x.CrewId == row.Binding.OriginalActorId, token);
        if (!established)
            established = await PolicyPoints.AsNoTracking().AnyAsync(x => x.Id == id && x.ProjectId == row.Capture.ProjectId &&
                x.ParentTaskId == row.Binding.TaskId && x.AssignmentId == row.Binding.AssignmentId &&
                x.CrewId == row.Binding.OriginalActorId, token);
        return new(row.Capture.ProjectId, id, row.Binding.OriginalActorId, row.Capture.Purpose, established);
    }

}
