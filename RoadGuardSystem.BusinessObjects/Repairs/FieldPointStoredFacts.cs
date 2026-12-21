using System.Text.Json;

namespace RoadGuardSystem.BusinessObjects.Repairs;

// Immutable, typed file links. Client claims are retained separately from server-verified file facts.
public sealed record FieldRepairPointEvidence(Guid EntryId, Guid PointId, Guid ProjectId, Guid FileId,
    Guid CaptureOriginId, FieldPointEvidencePurpose Purpose, string ChecksumSha256, string FileVersion,
    Guid ActualUploaderId, string MediaType, DateTimeOffset? ClaimedCapturedAt, string CaptureFactsJson);

// Created after obtaining the actual committed rowversion, in the same transaction as the immutable entry.
public sealed class FieldRepairPointReceipt
{
    public Guid EntryId { get; private set; }
    public string OutcomeJson { get; private set; } = "";
    private FieldRepairPointReceipt() { }
    public static FieldRepairPointReceipt Create(Guid entry, string outcome)
    {
        RepairGuards.Id(entry);
        if (string.IsNullOrEmpty(outcome) || outcome.Length > 262144) throw new ArgumentException("Bounded point outcome required.");
        using var parsed = JsonDocument.Parse(outcome);
        if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Object receipt required.");
        return new() { EntryId = entry, OutcomeJson = outcome };
    }
}
