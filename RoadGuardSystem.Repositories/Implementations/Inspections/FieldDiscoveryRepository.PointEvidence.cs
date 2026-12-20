using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<FieldRepairPointEvidence[]> PointPhotosAsync(FieldRepairPoint point, Guid entry,
        FieldPointPhotoInput[] input, CancellationToken token)
    {
        if (input is null || input.Length > 15 || input.Any(x => x is null) ||
            input.Select(x => x.FileId).Distinct().Count() != input.Length ||
            input.Select(x => x.CaptureOriginId).Distinct().Count() != input.Length) Deny(400, "validation_error");
        var ids = input.Select(x => x.FileId).ToArray();
        var files = await (from file in db.Files.AsNoTracking()
                           join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                           join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                           where ids.Contains(file.Id) && file.UploadedByUserId == point.CrewId &&
                               scope.ProjectId == point.ProjectId && scope.TargetId == point.Id && scope.OwnerUserId == point.CrewId &&
                               upload.OwnerUserId == point.CrewId && upload.Status == UploadSessionStatus.Verified &&
                               upload.Purpose == scope.Purpose && file.Checksum == upload.ExpectedChecksumSha256 &&
                               upload.SupersededByUploadId == null && (file.MimeType == "image/jpeg" || file.MimeType == "image/png")
                           select new { file.Id, file.MimeType, file.Checksum, upload.RowVersion, scope.Purpose }).ToArrayAsync(token);
        var result = new List<FieldRepairPointEvidence>();
        foreach (var requested in input)
        {
            var purpose = requested.Purpose switch
            {
                "BEFORE" => FieldPointEvidencePurpose.Before,
                "MEASUREMENT" => FieldPointEvidencePurpose.Measurement,
                "AFTER" => FieldPointEvidencePurpose.After,
                _ => (FieldPointEvidencePurpose)0
            };
            if (purpose == 0 || requested.FileId == Guid.Empty || requested.CaptureOriginId == Guid.Empty ||
                requested.CapturedAt > clock.GetUtcNow() || requested.ChecksumSha256 is not { Length: 64 } ||
                requested.CaptureFacts is { ValueKind: not JsonValueKind.Object }) Deny(400, "validation_error");
            var actual = files.SingleOrDefault(x => x.Id == requested.FileId);
            var expectedPurpose = purpose switch
            {
                FieldPointEvidencePurpose.Before => FieldDiscovery.PhotoPurpose,
                FieldPointEvidencePurpose.Measurement => FieldDiscovery.MeasurementPhotoPurpose,
                _ => FieldDiscovery.AfterPhotoPurpose
            };
            var native = actual is null ? await VerifiedNativePointPhotoAsync(point, requested.FileId, purpose, token) : null;
            if (actual is null && native is null || actual is not null && (actual.Purpose != expectedPurpose ||
                actual.Checksum != requested.ChecksumSha256 || Version(actual.RowVersion) != requested.FileVersion) ||
                native is not null && (native.Checksum != requested.ChecksumSha256 || native.Version != requested.FileVersion ||
                    native.Capture.CaptureOriginId != requested.CaptureOriginId || native.Capture.CapturedAt != requested.CapturedAt ||
                    (native.Capture.Facts?.GetRawText() ?? "{}") != (requested.CaptureFacts?.GetRawText() ?? "{}")))
                Deny(409, "evidence_scope_mismatch");
            var facts = requested.CaptureFacts?.GetRawText() ?? "{}";
            if (facts.Length > 8192) Deny(400, "validation_error");
            result.Add(new(entry, point.Id, point.ProjectId, requested.FileId, requested.CaptureOriginId, purpose,
                requested.ChecksumSha256, requested.FileVersion, native?.UploaderId ?? point.CrewId,
                native?.MediaType ?? actual!.MimeType, requested.CapturedAt, facts));
        }
        return result.ToArray();
    }
    private static FieldPointEvidenceFacts[] PhotoFacts(FieldRepairPoint point, IEnumerable<FieldRepairPointEvidence> files)
        => files.Select(x => new FieldPointEvidenceFacts(x.FileId, x.CaptureOriginId, x.ProjectId,
            point.ParentTaskId, point.ParentAssignmentId, x.PointId, x.ActualUploaderId, x.Purpose,
            x.ChecksumSha256, x.FileVersion, true, point.CrewId)).ToArray();

    private static FieldPointEvidenceContext PhotoContext(FieldRepairPoint point)
        => new(point.ProjectId, point.ParentTaskId, point.ParentAssignmentId, point.Id, point.CrewId);

    private static FieldPointPhotoInput[] PhotoInputs(IEnumerable<FieldRepairPointEvidence> rows)
        => rows.Select(x => new FieldPointPhotoInput(x.FileId, x.CaptureOriginId, x.Purpose switch
        {
            FieldPointEvidencePurpose.Before => "BEFORE",
            FieldPointEvidencePurpose.Measurement => "MEASUREMENT",
            _ => "AFTER"
        }, x.ChecksumSha256, x.FileVersion, x.ClaimedCapturedAt, JsonSerializer.Deserialize<JsonElement>(x.CaptureFactsJson))).ToArray();
}
