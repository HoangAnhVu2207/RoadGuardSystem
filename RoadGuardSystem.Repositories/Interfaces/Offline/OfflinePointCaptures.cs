using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Offline;

internal static class OfflinePointCaptures
{
    internal static RepairFieldEvidenceData[] Declarations(OfflineOperationData operation)
        => operation.Point?.Captures.Select(x => new RepairFieldEvidenceData(x.CaptureOriginId, null, x.Purpose,
            x.ChecksumSha256, x.MediaType, x.CapturedAt, null, x.SizeBytes)).ToArray() ?? [];
}
