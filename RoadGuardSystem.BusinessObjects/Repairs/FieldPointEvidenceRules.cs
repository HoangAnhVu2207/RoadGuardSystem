namespace RoadGuardSystem.BusinessObjects.Repairs;

// This is an additive point contract, not a renumbering of the existing H4 evidence enum.
public enum FieldPointEvidencePurpose : byte { Before = 1, Measurement = 2, After = 3 }
public sealed record FieldPointEvidenceContext(Guid ProjectId, Guid ParentTaskId, Guid AssignmentId,
    Guid PointId, Guid CrewId);
public sealed record FieldPointEvidenceFacts(Guid FileId, Guid CaptureOriginId, Guid ProjectId,
    Guid ParentTaskId, Guid AssignmentId, Guid PointId, Guid ActualUploaderId, FieldPointEvidencePurpose Purpose,
    string ChecksumSha256, string FileVersion, bool Verified, Guid? AdmittedOriginalActorId = null);

/// <summary>Checks a selected set of trusted file facts, not the whole append-only evidence history.
/// It does not establish physical capture time or replace signed dependency/authority admission.</summary>
public static class FieldPointEvidenceRules
{
    public static string[] MissingForStart(FieldPointEvidenceContext context, IReadOnlyList<FieldPointEvidenceFacts> evidence)
        => Missing(context, evidence, false);

    public static string[] MissingForReview(FieldPointEvidenceContext context, IReadOnlyList<FieldPointEvidenceFacts> evidence)
        => Missing(context, evidence, true);

    private static string[] Missing(FieldPointEvidenceContext context, IReadOnlyList<FieldPointEvidenceFacts> evidence,
        bool review)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(evidence);
        RepairGuards.Id(context.ProjectId); RepairGuards.Id(context.ParentTaskId); RepairGuards.Id(context.AssignmentId);
        RepairGuards.Id(context.PointId); RepairGuards.Id(context.CrewId);
        if (evidence.Count > 15) throw new ArgumentException("Only the current selection, at most fifteen files, may be checked.");
        var reasons = new HashSet<string>(StringComparer.Ordinal);
        var files = new HashSet<Guid>(); var captures = new HashSet<Guid>();
        var checksums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in evidence)
        {
            if (row is null || row.FileId == Guid.Empty || row.CaptureOriginId == Guid.Empty ||
                !Enum.IsDefined(row.Purpose) || string.IsNullOrWhiteSpace(row.ChecksumSha256) ||
                row.ChecksumSha256.Length != 64 || row.ChecksumSha256.Any(c => !Uri.IsHexDigit(c)) ||
                string.IsNullOrWhiteSpace(row.FileVersion)) throw new ArgumentException("Verified file identity and purpose facts are required.");
            if (!files.Add(row.FileId) || !captures.Add(row.CaptureOriginId) || !checksums.Add(row.ChecksumSha256))
                reasons.Add("POINT_EVIDENCE_DUPLICATE");
            if (row.ProjectId != context.ProjectId || row.ParentTaskId != context.ParentTaskId ||
                row.AssignmentId != context.AssignmentId || row.PointId != context.PointId || (row.AdmittedOriginalActorId ?? row.ActualUploaderId) != context.CrewId)
                reasons.Add("POINT_EVIDENCE_SCOPE_MISMATCH");
            if (!row.Verified) reasons.Add("POINT_EVIDENCE_PENDING");
        }
        CheckCount(FieldPointEvidencePurpose.Before, "BEFORE");
        CheckCount(FieldPointEvidencePurpose.Measurement, "MEASUREMENT");
        if (review) CheckCount(FieldPointEvidencePurpose.After, "AFTER");
        else if (evidence.Any(row => row.Purpose == FieldPointEvidencePurpose.After)) reasons.Add("POINT_AFTER_BEFORE_START");
        return reasons.Order(StringComparer.Ordinal).ToArray();

        void CheckCount(FieldPointEvidencePurpose purpose, string code)
        {
            var count = evidence.Count(row => row.Purpose == purpose);
            if (count is < 3 or > 5) reasons.Add("POINT_" + code + "_COUNT_INVALID");
        }
    }
}
