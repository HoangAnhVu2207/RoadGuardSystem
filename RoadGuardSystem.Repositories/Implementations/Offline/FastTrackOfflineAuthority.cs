using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

// Server-owned immutable authorization facts. Operations bind to this record through their signed SnapshotId.
internal sealed record FastTrackOfflineAuthority(Guid AuthorityId, Guid ProjectId, Guid SnapshotId, Guid TaskId,
    Guid ItemId, Guid BindingId, Guid AssignmentId, Guid CrewId, Guid DeviceRegistrationId, Guid PolicyRevisionId,
    string PolicyContentHash, string ChecklistVersion, string LocationVersion, Guid CoverageMappingId,
    string CoverageSourceHash, DateTimeOffset IssuedAt, DateTimeOffset ExecutionExpiresAt, DateTimeOffset SyncDueAt)
{
    internal const string SnapshotProperty = "fastTrackOfflineAuthority";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static DateTimeOffset ExecutionDeadline(DateTimeOffset issuedAt, DateTimeOffset dueAt,
        DateTimeOffset entitlementEndsAt) => new[] { issuedAt.AddHours(24), dueAt, entitlementEndsAt }.Min();

    internal static DateTimeOffset SyncDeadline(DateTimeOffset executionExpiresAt) => executionExpiresAt.AddHours(72);

    internal static FastTrackOfflineAuthority? Read(OfflineTaskSnapshot snapshot)
    {
        using var payload = JsonDocument.Parse(snapshot.SnapshotJson);
        if (!payload.RootElement.TryGetProperty(SnapshotProperty, out var value)) return null;
        var authority = value.Deserialize<FastTrackOfflineAuthority>(Json);
        if (authority is null || authority.ProjectId != snapshot.ProjectId || authority.SnapshotId != snapshot.Id ||
            authority.TaskId != snapshot.TaskId || authority.AssignmentId != snapshot.AssignmentId ||
            authority.CrewId != snapshot.OriginalActorId || authority.DeviceRegistrationId != snapshot.DeviceRegistrationId ||
            authority.IssuedAt != snapshot.DownloadedAt || authority.ExecutionExpiresAt <= authority.IssuedAt ||
            authority.SyncDueAt != SyncDeadline(authority.ExecutionExpiresAt))
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_authority_invalid");
        return authority;
    }

    internal static async Task<FastTrackOfflineAuthority?> ReadAsync(RoadGuardDbContext db, Guid projectId,
        Guid snapshotId, CancellationToken token)
    {
        var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleOrDefaultAsync(
            row => row.ProjectId == projectId && row.Id == snapshotId, token);
        return snapshot is null ? null : Read(snapshot);
    }
}
